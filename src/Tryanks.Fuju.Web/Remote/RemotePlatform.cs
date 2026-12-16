using System.Collections.Concurrent;
using Fuju;
using Fuju.Imaging;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The platform of one page a desktop application serves: its windows, which paint into <see cref="DomPaintSink"/>s whose
/// frames go to the page, the page's input, and what the page is (Apple or not, its appearance). It never runs a loop:
/// its work runs on the application's UI thread through <see cref="RemoteHost.Post"/>.
/// </summary>
/// <remarks>
/// The connection's thread hands every message to <see cref="Receive"/>, which reads and checks it there and queues it
/// for the UI thread; a message that is not one of the protocol's ends the connection there, so nothing the page sends
/// can throw on the UI thread. What the page sent and the UI thread has not yet taken is bounded
/// (<see cref="MaxQueuedPageBytes"/>): past it the connection ends, as it does when the page does not take what the
/// application sends. When the page leaves (<see cref="Disconnected"/>) its windows are closed.
/// </remarks>
internal sealed partial class RemotePlatform : IPlatform, IPlatformLocale, IPlatformUriLauncher, IPlatformNotifications
{
    private static readonly Task<bool> s_refused = Task.FromResult(false);
    private static readonly object s_disconnect = new();

    /// <summary>
    /// The most bytes of the page's messages queued for the UI thread and not yet taken by it. A page sends a few hundred
    /// small messages a second; this many is a page that sends faster than the application acts on them.
    /// </summary>
    internal const long MaxQueuedPageBytes = 16L * 1024 * 1024;

    private readonly RemoteHost _host;
    private readonly IRemoteChannel _channel;
    private readonly ConcurrentQueue<(object Item, int Size)> _inbox = new();
    private readonly Dictionary<int, RemoteWindow> _windows = [];
    private readonly MessageWriter _writer = new();
    private readonly Action _drain;
    private readonly RemoteServices _services;
    private readonly RemoteClipboard _clipboard;
    private int _drainPosted;
    private long _queuedBytes;
    private int _nextWindowId;
    private volatile bool _failed;
    private PageHello _hello = new(0, RemoteProtocol.PageFlags.None, 0, 0, 0, 0, 1, UiLocale.System);
    private bool _opened;
    private bool _ended;
    private RemoteTextFields? _fields;

    internal RemotePlatform(RemoteHost host, IRemoteChannel channel)
    {
        _host = host;
        _channel = channel;
        _drain = Drain;
        _services = new RemoteServices(channel, Fail);
        _clipboard = new RemoteClipboard(_services);
    }

    /// <summary>Whether the page has said hello and its window was opened.</summary>
    public bool IsOpen => _opened && !_ended;

    /// <summary>Whether the connection has ended (the page left, or the application closed its window).</summary>
    public bool HasEnded => _ended;

    /// <summary>The page's native text fields.</summary>
    internal RemoteTextFields Fields => _fields ??= new RemoteTextFields(this);

    /// <summary>The windows open on this page.</summary>
    public IReadOnlyCollection<RemoteWindow> Windows => _windows.Values;

    /// <summary>The page's viewport, as its hello said.</summary>
    internal PageHello Hello => _hello;

    internal MessageWriter Writer => _writer;

    /// <summary>What the page's sinks do with the core's <c>contentChanged</c> hint, as the page asked.</summary>
    internal ContentHintMode ContentHint =>
        (_hello.Flags & RemoteProtocol.PageFlags.VerifyContentHint) != 0 ? ContentHintMode.Verify
        : (_hello.Flags & RemoteProtocol.PageFlags.IgnoreContentHint) != 0 ? ContentHintMode.Ignore
        : ContentHintMode.Use;

    /// <inheritdoc/>
    public ITextSystem TextSystem => _host.TextSystem;

    /// <inheritdoc/>
    public IImageDecoder? ImageDecoder => _host.ImageDecoder;

    /// <summary>The page's: Command on an Apple system, Control elsewhere, whatever system the application runs on.</summary>
    public KeyModifiers PrimaryModifier => (_hello.Flags & RemoteProtocol.PageFlags.ApplePlatform) != 0 ? KeyModifiers.Meta : KeyModifiers.Control;

    /// <inheritdoc/>
    public ScrollProfile WheelScrollProfile => PrimaryModifier == KeyModifiers.Meta ? ScrollProfile.MacOS : ScrollProfile.Windows;

    /// <summary>The language preferences and regional settings of this connection alone.</summary>
    public UiLocale Locale { get; private set; } = UiLocale.System;

    /// <summary>The page's appearance when it connected.</summary>
    public SystemAppearance Appearance => new(
        IsDark: (_hello.Flags & RemoteProtocol.PageFlags.Dark) != 0,
        IsHighContrast: (_hello.Flags & RemoteProtocol.PageFlags.HighContrast) != 0,
        ReducesMotion: (_hello.Flags & RemoteProtocol.PageFlags.ReducesMotion) != 0,
        AccentColor: null,
        HighContrastColors: null);

    /// <summary>What the page does for the application: its clipboard, file pickers and links.</summary>
    internal RemoteServices Services => _services;

    /// <summary>The clipboard of the page's browser (<see cref="RemoteClipboard"/>), not the application's computer's.</summary>
    public IClipboard? Clipboard => _clipboard;

    /// <summary>Links open in the page's browser, in a new tab.</summary>
    public bool CanOpenUris => true;

    /// <summary>
    /// Opens the link in a new tab of the page's browser: a web address with <c>window.open</c> (without an opener or a
    /// referrer), another scheme through the browser's handler for it. The browser opens a tab only for a short time
    /// after the user's click or key (its transient activation), which a round trip leaves; when it does not (its popup
    /// blocker, a link opened later), the result is <see langword="false"/>. Never on the application's computer.
    /// </summary>
    public Task<bool> OpenUriAsync(Uri uri, IPlatformWindow? owner)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (_ended || !uri.IsAbsoluteUri || string.Equals(uri.Scheme, "javascript", StringComparison.OrdinalIgnoreCase))
            return s_refused;
        return _services.OpenUri(uri.AbsoluteUri);
    }

    /// <summary>
    /// No notification is shown for a page, as in WebAssembly, whose platform shows none: the page's own Notification
    /// API is not offered, and the application's computer does not show one on the page's behalf, which it would were
    /// this platform not to answer (the core asks the application's platform for a service the window's lacks).
    /// </summary>
    public bool CanShowNotifications => false;

    /// <inheritdoc/>
    public IPlatformNotification? ShowNotification(string title, string? body, INotificationEvents events) => null;

    /// <inheritdoc/>
    public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        int id = ++_nextWindowId;
        var window = new RemoteWindow(this, id, options, events, isMain: id == 1);
        _windows.Add(id, window);
        return window;
    }

    /// <summary>Not called: the application's platform runs the loop.</summary>
    public void Run(Action onReady) => throw new NotSupportedException("A page served by a desktop application runs on the application's loop.");

    /// <summary>Does nothing: the application's platform ends the loop.</summary>
    public void Quit()
    {
    }

    /// <inheritdoc/>
    public void Post(Action action) => _host.Post(action);

    // ---- From the connection's thread ----

    /// <summary>Reads and checks a message from the page, and queues it for the UI thread. Any thread.</summary>
    public void Receive(ReadOnlySpan<byte> message)
    {
        if (_failed)
            return;
        if (message.Length > 0 && message.Length <= RemoteProtocol.MaxPageMessage && message[0] is >= 40 and <= 59)
        {
            _services.Receive(message); // Answers to the application's requests, read here (RemoteServices).
            return;
        }

        object item;
        try
        {
            item = PageMessageReader.Kind(message) switch
            {
                RemoteProtocol.Hello => PageMessageReader.ReadHello(message),
                RemoteProtocol.Locale => PageMessageReader.ReadLocale(message[1..]),
                RemoteProtocol.Callback => (object?)PageMessageReader.ReadCallback(message) ?? s_disconnect,
                RemoteProtocol.FrameRefused => new FrameRefusal(PageMessageReader.ReadFrameRefused(message)),
                RemoteProtocol.WindowViewport => ReadWindowViewport(message),
                RemoteProtocol.Sync => new SyncRequest(PageMessageReader.ReadSync(message)),
                _ => throw new RemoteProtocolException("A message of an unknown kind."),
            };
        }
        catch (RemoteProtocolException e)
        {
            Fail(e.Message);
            return;
        }

        if (ReferenceEquals(item, s_disconnect))
            return; // a callback this version does not act on (clipboard, files, accessibility)
        if (Interlocked.Add(ref _queuedBytes, message.Length) > MaxQueuedPageBytes)
        {
            Fail("The page sent more than the application has taken.");
            return;
        }

        Enqueue(item, message.Length);
    }

    /// <summary>The page left, or the connection broke: its windows close. Any thread.</summary>
    public void Disconnected() => Enqueue(s_disconnect);

    /// <summary>The page broke the protocol: the connection ends. Any thread.</summary>
    internal void Fail(string reason)
    {
        _failed = true;
        // Only the connection's own state from here: the UI thread closes the windows.
        Enqueue(new Failure(reason));
    }

    private void Enqueue(object item, int size = 0)
    {
        _inbox.Enqueue((item, size));
        if (Interlocked.Exchange(ref _drainPosted, 1) == 0)
            _host.Post(_drain);
    }

    // ---- On the UI thread ----

    private void Drain()
    {
        Volatile.Write(ref _drainPosted, 0);
        while (_inbox.TryDequeue(out (object Item, int Size) queued))
        {
            Interlocked.Add(ref _queuedBytes, -queued.Size);
            object item = queued.Item;
            // Once the connection has failed, only its end is acted on.
            if (_ended || _failed && item is not Failure)
                continue;
            switch (item)
            {
                case PageHello hello:
                    OnHello(hello);
                    break;
                case UiLocale locale when _opened:
                    Locale = locale;
                    foreach (RemoteWindow openWindow in _windows.Values.ToArray())
                        openWindow.OnLocaleChanged();
                    break;
                case PageCallback { Slot: Browser.Callbacks.TextField } field:
                    if (_opened)
                        Fields.Deliver(field);
                    break;
                case PageCallback callback:
                    if (_opened && _windows.TryGetValue(callback.Int(0), out RemoteWindow? window))
                        window.Deliver(callback);
                    else if (_opened)
                        DeliverToPopup(callback);
                    break;
                case FrameRefusal refusal:
                    if (_windows.TryGetValue(refusal.Surface, out RemoteWindow? refused))
                        refused.OnFrameRefused();
                    else
                        OnPopupFrameRefused(refusal.Surface);
                    break;
                case WindowViewport viewport:
                    if (_windows.TryGetValue(viewport.Window, out RemoteWindow? placed))
                        placed.OnViewport(viewport);
                    break;
                case SyncRequest sync:
                    // After the keys before it and what acting on them posted: the focus they moved has been sent.
                    _host.Post(sync.Answer(this));
                    break;
                case Failure failure:
                    End("The page sent a message this application does not understand: " + failure.Reason);
                    break;
                default:
                    End(null);
                    break;
            }
        }
    }

    private void OnHello(PageHello hello)
    {
        if (_opened)
        {
            End("The page said hello twice.");
            return;
        }

        if (hello.Version != RemoteProtocol.Version)
        {
            End($"This page speaks version {hello.Version} of the protocol and the application version {RemoteProtocol.Version}: reload the page.");
            return;
        }

        if (_host.HasApplicationEnded)
        {
            End(RemoteHost.EndedReason);
            return;
        }

        _hello = hello;
        Locale = hello.Locale;
        _opened = true;
        _writer.Start(RemoteProtocol.Welcome).U16(RemoteProtocol.Version).U16(_host.Fonts.Count);
        foreach (RemoteFont font in _host.Fonts)
            WriteFont(font);
        _channel.Send(_writer.Written);
        _host.OnOpened(this);
        _host.App.OpenMainWindow(this);
    }

    internal void SendFont(RemoteFont font)
    {
        if (!_opened || _ended)
            return;
        _writer.Start(RemoteProtocol.Font);
        WriteFont(font);
        _channel.Send(_writer.Written);
    }

    private void WriteFont(RemoteFont font)
    {
        FontFaceRegistration reg = font.Registration;
        _writer.String(reg.CssFamily).String(font.Url).U8(reg.IsVariable ? 1 : 0).F32(reg.MinWeight).F32(reg.MaxWeight)
            .U16(reg.Weight).U8(reg.Italic ? 1 : 0);
    }

    internal void RebuildWindows()
    {
        foreach (RemoteWindow window in _windows.Values.ToArray())
            window.RebuildPresentation();
        RebuildPopups();
    }

    internal void Send(ReadOnlySpan<byte> message)
    {
        if (!_ended)
            _channel.Send(message);
    }

    /// <summary>Logs a line in the page's console (level 1 a warning, 3 an error).</summary>
    internal void Log(int level, string text)
    {
        _writer.Start(RemoteProtocol.Log).U8(level).String(text);
        Send(_writer.Written);
    }

    /// <summary>
    /// The page's last window closed. When the application ends the page has been told so already
    /// (<see cref="EndApplication"/>), so a window that closes with the connection open was closed by the application's
    /// code.
    /// </summary>
    internal void OnWindowClosed(RemoteWindow window)
    {
        _windows.Remove(window.Id);
        if (_windows.Count == 0 && !_ended)
            End("The application closed this window.");
    }

    /// <summary>The application is ending (<see cref="App.Ending"/>): the page is told so, and its windows close.</summary>
    internal void EndApplication() => End(RemoteHost.EndedReason);

    /// <summary>Ends the connection: says why to the page (when it has a reason), and closes the windows.</summary>
    private void End(string? reason)
    {
        if (_ended)
            return;
        if (reason is not null)
        {
            _writer.Start(RemoteProtocol.Bye).String(reason);
            _channel.Send(_writer.Written);
        }

        _ended = true;
        _services.End();
        _channel.Close();
        _host.OnEnded(this);
        foreach (RemoteWindow window in _windows.Values.ToArray())
            window.Close();
        _windows.Clear();
    }

    private sealed class SyncRequest(int number)
    {
        public Action Answer(RemotePlatform platform) => () =>
        {
            platform._writer.Start(RemoteProtocol.Synced).I32(number);
            platform.Send(platform._writer.Written);
        };
    }

    private sealed class FrameRefusal(int surface)
    {
        public int Surface { get; } = surface;
    }

    private sealed class Failure(string reason)
    {
        public string Reason { get; } = reason;
    }
}
