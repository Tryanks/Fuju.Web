using Fuju.Imaging;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.Web.HarfRust;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The platform of an application that serves browsers and shows nothing itself (<see cref="RemoteBrowserServer.Run"/>):
/// a UI thread, its queue of posted work and the application's settings, with no screen. Every window of the
/// application is a page's (<see cref="RemotePlatform"/>), opened with <see cref="App.OpenMainWindow(IPlatform)"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The loop.</b> <see cref="RunLoop"/> runs on the thread that started the application and runs what is posted, in
/// order, never inline; with nothing posted it sleeps until something is (a page's message, a continuation, a signal),
/// so an idle server takes no processor time. It has no frames: it has no window, and each page's window is paced by
/// its page's animation frames, a frame asked for later (<see cref="IPlatformWindow.RequestFrameAfter"/>) by the
/// page's own timer. The core asks no platform for any other timer: <c>Task.Delay</c> and the like complete on .NET's
/// timer thread and post their continuation here.
/// </para>
/// <para>
/// <b>What a server has not.</b> No window opens on it (<see cref="CreateWindow"/> throws). It has no clipboard, file
/// pickers, notifications, links or tray: the code of a page's window gets each from that page's browser
/// (<see cref="RemotePlatform"/>), and code outside every window gets none, as on a platform without them
/// (<see cref="IPlatform.Clipboard"/> is null, <c>SystemNotification.IsSupported</c> and <c>FilePicker</c> refuse).
/// </para>
/// <para>
/// <b>Text and images.</b> Its text system (<see cref="TextSystem"/>, which the server measures with what the pages'
/// fonts lack) is HarfRust over the font files in <see cref="RemoteBrowserOptions.FontDirectories"/> (the system's font
/// directories by default), estimating by script what none of them covers. Its image decoder is Fuju's
/// <see cref="NativeImageDecoder"/> on Linux (PNG, JPEG, WebP, GIF) and <see cref="PngDecoder"/> elsewhere: the native
/// library carries JPEG, WebP and GIF only in its Linux builds.
/// </para>
/// </remarks>
internal sealed class ServerPlatform : IPlatform, IPlatformSettingsStore, IDisposable
{
    private readonly object _gate = new();
    private Queue<Action> _posted = new();
    private Queue<Action> _running = new();
    private readonly ServerSettings _settings;
    private readonly IReadOnlyList<string> _fontDirectories;
    private HarfRustTextSystem? _textSystem;
    private IImageDecoder? _imageDecoder;
    private bool _quit;
    private bool _waiting;
    private long _wakeups;
    private int _thread;

    /// <param name="settingsFile">The file the application's settings are kept in, or null to keep them for this run only.</param>
    /// <param name="fontDirectories">The directories whose font files measure the text the pages' fonts lack.</param>
    public ServerPlatform(string? settingsFile, IReadOnlyList<string> fontDirectories)
    {
        _settings = new ServerSettings(settingsFile);
        _fontDirectories = fontDirectories;
    }

    /// <summary>How many times the loop has woken from waiting for work; an idle loop does not.</summary>
    internal long Wakeups => Interlocked.Read(ref _wakeups);

    /// <summary>The file the settings are kept in, or null.</summary>
    internal string? SettingsFile => _settings.File;

    /// <inheritdoc/>
    public ITextSystem TextSystem =>
        _textSystem ??= new HarfRustTextSystem(new FontDirectoryCatalog(_fontDirectories), unavailableReason: null, new MeasuredFallbackGlyphs(null));

    /// <inheritdoc/>
    public IImageDecoder? ImageDecoder => _imageDecoder ??= OperatingSystem.IsLinux() ? new NativeImageDecoder() : new PngDecoder();

    /// <summary>
    /// <see langword="true"/>: the application runs with no window of its own, its pages coming and going, until it is
    /// told to stop (<see cref="App.Quit"/>, a signal).
    /// </summary>
    public bool RunsWithoutWindows => true;

    /// <summary>
    /// Refuses: a server has no screen. The application's windows open in the pages that connect, each on the page's
    /// own platform (<see cref="App.OpenMainWindow(IPlatform)"/>, which <see cref="RemoteBrowserServer"/> calls).
    /// </summary>
    /// <exception cref="NotSupportedException">Always.</exception>
    public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events) =>
        throw new NotSupportedException(
            "An application served with RemoteBrowserServer.Run has no screen: its windows open in the browsers' pages. " +
            "Start it with RemoteBrowserServer.Run, not App.Run, and open windows from a page's window.");

    /// <summary>
    /// Posts <paramref name="onReady"/> and runs the loop (<see cref="RunLoop"/>) until <see cref="Quit"/>. Through
    /// <see cref="App.Run(App, IPlatform)"/>, <paramref name="onReady"/> opens the main window here, which
    /// <see cref="CreateWindow"/> refuses; <see cref="RemoteBrowserServer.Run"/> starts the application without it.
    /// </summary>
    public void Run(Action onReady)
    {
        ArgumentNullException.ThrowIfNull(onReady);
        Post(onReady);
        RunLoop();
    }

    /// <summary>
    /// Runs what is posted, in order, on the calling thread, sleeping while nothing is, until <see cref="Quit"/>. An
    /// exception thrown by a posted action leaves the loop, as it leaves a desktop platform's.
    /// </summary>
    public void RunLoop()
    {
        if (Interlocked.CompareExchange(ref _thread, Environment.CurrentManagedThreadId, 0) != 0)
            throw new InvalidOperationException("The loop is running already.");
        try
        {
            while (true)
            {
                lock (_gate)
                {
                    while (_posted.Count == 0 && !_quit)
                    {
                        _waiting = true;
                        Monitor.Wait(_gate);
                        _waiting = false;
                        _wakeups++;
                    }

                    if (_quit)
                        return;
                    // What was posted until now runs now; what it posts runs in the next round, in order.
                    (_posted, _running) = (_running, _posted);
                }

                while (_running.TryDequeue(out Action? action))
                {
                    action();
                    if (Volatile.Read(ref _quit))
                        return;
                }
            }
        }
        finally
        {
            _running.Clear();
            Volatile.Write(ref _thread, 0);
        }
    }

    /// <summary>Ends the loop once the action running now returns; what is still queued does not run. Any thread.</summary>
    public void Quit()
    {
        lock (_gate)
        {
            _quit = true;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Queues an action for the loop; any thread, never inline, in order.</summary>
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            _posted.Enqueue(action);
            if (_waiting)
                Monitor.Pulse(_gate);
        }
    }

    string? IPlatformSettingsStore.ReadSetting(string key) => _settings.Read(key);

    void IPlatformSettingsStore.WriteSetting(string key, string? value) => _settings.Write(key, value);

    /// <summary>Releases the text system's fonts.</summary>
    public void Dispose()
    {
        Quit();
        _textSystem?.Dispose();
        _textSystem = null;
    }
}
