using System.Diagnostics;
using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.Web.Input;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// A window of <see cref="RemotePlatform"/>: an element of the page, painted through a <see cref="DomPaintSink"/> whose
/// frames and bitmaps go to the page, and paced by it (<see cref="RemoteProtocol"/>).
/// </summary>
internal sealed partial class RemoteWindow : IPlatformWindow, IPlatformNativeTextFields, IPlatformDropTarget
{
    private RemoteDropTarget? _dropTarget;
    private readonly RemotePlatform _platform;
    private readonly IWindowEvents _events;
    private readonly DomPaintSink _sink;
    private readonly MessageWriter _writer;
    private readonly long _opened = Stopwatch.GetTimestamp();
    private PagePointer _pointer;
    private TextInputState _textInput;
    private WindowState _state;
    private Size _size;
    private float _scale;
    private PixelSize _pixelSize;
    private bool _focused;
    private bool _closed;
    private Asked _asked;

    private enum Asked
    {
        None,
        Later,
        Now,
    }

    public RemoteWindow(RemotePlatform platform, int id, in WindowOptions options, IWindowEvents events, bool isMain)
    {
        _platform = platform;
        _events = events;
        _writer = platform.Writer;
        Id = id;
        PageHello hello = platform.Hello;
        _scale = (float)hello.Ratio;
        _size = isMain ? new Size((float)hello.CssWidth, (float)hello.CssHeight) : options.Size;
        _pixelSize = isMain
            ? new PixelSize((int)hello.PixelWidth, (int)hello.PixelHeight)
            : new PixelSize((int)MathF.Round(_size.Width * _scale), (int)MathF.Round(_size.Height * _scale));
        _sink = new DomPaintSink(id, platform.TextSystem, Submit) { Uploader = Upload, ContentHint = platform.ContentHint };
        _sink.ContentMismatch = node => _platform.Log(3,
            "Fuju: a node painted as unchanged sent other content than before (" + node.GetType().Name + " '" + node.TestIdentifier + "').");
        int flags = (isMain ? 1 : 0) | (options.ShowInactive ? 2 : 0);
        _writer.Start(RemoteProtocol.WindowCreate).I32(id).U8(flags).F32(options.Size.Width).F32(options.Size.Height).String(options.Title ?? "");
        _platform.Send(_writer.Written);
    }

    /// <summary>The page's number for this window, unique on its page.</summary>
    public int Id { get; }

    internal void OnLocaleChanged() => _events.OnLocaleChanged();

    void IPlatformDropTarget.EnableDrop(IDropEvents events) => _dropTarget = new RemoteDropTarget(_platform.Services, Id, events);

    /// <summary>Whether the window was closed.</summary>
    public bool IsClosed => _closed;

    /// <inheritdoc/>
    public Size Size => _size;

    /// <inheritdoc/>
    public float Scale => _scale;

    /// <inheritdoc/>
    public PixelSize PixelSize => _pixelSize;

    /// <inheritdoc/>
    public IPaintSink PaintSink => _sink;

    /// <summary>None: the window paints into <see cref="PaintSink"/>.</summary>
    IRenderer IPlatformWindow.Renderer => throw new NotSupportedException("A page's window paints into a sink and has no renderer.");

    /// <inheritdoc/>
    public bool IsFocused => _focused;

    /// <summary>The text input state last set by the core.</summary>
    public TextInputState TextInput => _textInput;

    /// <summary>
    /// Asks the page for a frame, unless one was asked for already: the page answers at its next animation frame, after
    /// what it received before, so a frame is never painted before the page has applied the last one.
    /// </summary>
    public void RequestFrame()
    {
        if (_closed || _asked == Asked.Now)
            return;
        _asked = Asked.Now;
        _writer.Start(RemoteProtocol.RequestFrame).I32(Id).F32(0);
        _platform.Send(_writer.Written);
    }

    /// <inheritdoc/>
    public void RequestFrameAfter(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            RequestFrame();
            return;
        }

        if (_closed || _asked != Asked.None)
            return;
        _asked = Asked.Later;
        _writer.Start(RemoteProtocol.RequestFrame).I32(Id).F32((float)Math.Min(delay.TotalMilliseconds, int.MaxValue));
        _platform.Send(_writer.Written);
    }

    /// <inheritdoc/>
    public void SetTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        if (_closed)
            return;
        _writer.Start(RemoteProtocol.Title).I32(Id).String(title);
        _platform.Send(_writer.Written);
    }

    /// <inheritdoc/>
    public WindowState State => _state;

    /// <inheritdoc/>
    /// <remarks>
    /// Full screen is the browser's, asked for a round trip after the user's click or key: the browser allows it for some
    /// time after either. The page answers with the state it is in, whether it changed or the browser refused; the other
    /// states do not exist in a page and leave full screen.
    /// </remarks>
    public void SetState(WindowState state)
    {
        if (_closed)
            return;
        _writer.Start(RemoteProtocol.WindowState).I32(Id).U8((int)state);
        _platform.Send(_writer.Written);
    }

    /// <inheritdoc/>
    public void SetCursor(CursorShape cursor)
    {
        if (_closed)
            return;
        _writer.Start(RemoteProtocol.Cursor).I32(Id).U8((int)cursor);
        _platform.Send(_writer.Written);
    }

    /// <inheritdoc/>
    public void SetTextInput(in TextInputState state)
    {
        if (KeepsOwnTextInput(state))
            return;
        _textInput = state;
        if (_closed)
            return;
        Rect caret = state.CaretBounds;
        _writer.Start(RemoteProtocol.TextInput).I32(Id).U8(state.IsActive ? 1 : 0).U8((int)state.Purpose)
            .F32(caret.X).F32(caret.Y).F32(caret.Width).F32(caret.Height);
        _platform.Send(_writer.Written);
    }

    /// <summary>A field the page holds as an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c> (<see cref="RemoteTextFields"/>).</summary>
    public IPlatformNativeTextField? CreateTextField(INativeTextFieldClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return _closed ? null : _platform.Fields.Create(Id, Id, client);
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        ClosePopups();
        _writer.Start(RemoteProtocol.WindowDestroy).I32(Id);
        _platform.Send(_writer.Written);
        _platform.OnWindowClosed(this);
        _events.OnClosed();
    }

    /// <inheritdoc/>
    public void Dispose() => Close();

    /// <summary>Paints the window again from nothing: the page's copy is gone or stale.</summary>
    public void RebuildPresentation()
    {
        if (_closed)
            return;
        _sink.RequireRebuild();
        _events.OnRendererReset();
    }

    /// <summary>The page could not apply the last frame and waits for one that starts from nothing.</summary>
    public void OnFrameRefused() => RebuildPresentation();

    // The frame goes to the page as one message, copied; the page applies it when it arrives, and asks for the next.
    private bool Submit(ReadOnlySpan<byte> ops, ReadOnlySpan<char> strings)
    {
        _writer.Start(RemoteProtocol.Frame).U8(0).U8(0).U8(0).I32(Id).I32(ops.Length).I32(strings.Length).Bytes(ops).Align(2).Chars(strings);
        _platform.Send(_writer.Written);
        return true;
    }

    private void Upload(int bitmapId, Bitmap bitmap)
    {
        _writer.Start(RemoteProtocol.Bitmap).U8(0).U8(0).U8(0).I32(Id).I32(bitmapId).I32(bitmap.Width).I32(bitmap.Height).Bytes(bitmap.Pixels);
        _platform.Send(_writer.Written);
    }

    // ---- From the page, on the UI thread ----

    /// <summary>Delivers a callback from the page, whose numbers <see cref="PageMessageReader"/> checked.</summary>
    public void Deliver(PageCallback callback)
    {
        if (_closed)
            return;
        switch (callback.Slot)
        {
            case Browser.Callbacks.Frame:
                // The page's animation frame: one frame, timed by the application's clock (a page's time is not trusted).
                _asked = Asked.None;
                _events.OnFrame(Stopwatch.GetElapsedTime(_opened));
                break;
            case Browser.Callbacks.Resize:
                DeliverResize(callback);
                break;
            case Browser.Callbacks.Pointer:
                if (Kind(callback, 1, (int)PointerEventKind.Cancel) is int kind &&
                    Kind(callback, 3, (int)PointerType.Pen) is int type &&
                    Kind(callback, 4, (int)PointerButton.Middle) is int button)
                {
                    _events.OnPointer(_pointer.Map(kind, (uint)Math.Clamp(callback.Numbers[2], 0, uint.MaxValue), type, button,
                        Math.Clamp(callback.Int(5), 0, 100), callback.Numbers[6], callback.Numbers[7], callback.Int(8)));
                }
                break;
            case Browser.Callbacks.Drop:
                _dropTarget?.Deliver(callback);
                break;
            case Browser.Callbacks.Pinch:
            {
                if (Kind(callback, 1, 2) is int phase)
                {
                    PinchEvent pinch = PinchMapping.Map(phase, callback.Numbers[2], callback.Numbers[3],
                        callback.Numbers[4], callback.Numbers[5]);
                    _pointer.MovedTo(pinch.Position);
                    _events.OnPinch(pinch);
                }
                break;
            }
            case Browser.Callbacks.Wheel:
            {
                var position = new Point((float)callback.Numbers[1], (float)callback.Numbers[2]);
                _pointer.MovedTo(position);
                _events.OnScroll(WheelMapping.Map(position, callback.Numbers[3], callback.Numbers[4], Math.Clamp(callback.Int(5), 0, 2),
                    callback.Numbers[6] != 0, KeyMap.Modifiers(callback.Int(7)), _size.Height));
                break;
            }
            case Browser.Callbacks.Key:
                if (callback.Strings.Length == 2)
                {
                    bool up = callback.Numbers[1] != 0;
                    KeyModifiers modifiers = KeyMap.Modifiers(callback.Int(4));
                    string code = callback.Strings[0], key = callback.Strings[1];
                    _events.OnKey(new KeyEvent(up ? KeyEventKind.Up : KeyEventKind.Down, KeyMap.Code(code), KeyMap.Key(key, code, modifiers), modifiers,
                        callback.Numbers[5] != 0 && !up));
                }
                break;
            case Browser.Callbacks.Text:
                DeliverText(callback);
                break;
            case Browser.Callbacks.Focus:
            {
                bool focused = callback.Numbers[1] != 0;
                if (focused != _focused)
                {
                    _focused = focused;
                    _events.OnFocusChanged(focused);
                }

                break;
            }
            case Browser.Callbacks.State:
                _state = callback.Int(1) == (int)WindowState.FullScreen ? WindowState.FullScreen : WindowState.Normal;
                _events.OnStateChanged(_state);
                break;
            case Browser.Callbacks.CloseRequested:
                _events.OnCloseRequested();
                break;
            case Browser.Callbacks.Accessibility:
                DeliverAccessibility(callback);
                break;
        }
    }

    private static int? Kind(PageCallback callback, int index, int max)
    {
        int value = callback.Int(index);
        return value >= 0 && value <= max ? value : null;
    }

    private void DeliverResize(PageCallback callback)
    {
        double width = callback.Numbers[1], height = callback.Numbers[2], ratio = callback.Numbers[5];
        if (width < 0 || height < 0 || width > 100_000 || height > 100_000 || ratio <= 0 || ratio > 16)
            return;
        var size = new Size((float)width, (float)height);
        var pixels = new PixelSize(Math.Clamp(callback.Int(3), 0, 1_000_000), Math.Clamp(callback.Int(4), 0, 1_000_000));
        float scale = (float)ratio;
        if (size == _size && pixels == _pixelSize && scale == _scale)
            return;
        _size = size;
        _pixelSize = pixels;
        _scale = scale;
        _events.OnResize(size, scale);
        RequestPopupsClose();
    }

    private void DeliverText(PageCallback callback)
    {
        if (!_textInput.IsActive || callback.Strings.Length != 1)
            return;
        string text = callback.Strings[0];
        switch (callback.Int(1))
        {
            case 0:
                if (text.Length > 0)
                    _events.OnTextInput(text);
                break;
            case 1:
                _events.OnCompositionStart();
                break;
            case 2:
                int start = Math.Clamp(callback.Int(3), 0, text.Length);
                _events.OnCompositionUpdate(text, start, Math.Clamp(callback.Int(4), 0, text.Length - start));
                break;
            case 3:
                _events.OnCompositionEnd();
                break;
            case 4:
                // From the browser's own menu; the clipboard answers with what was pasted.
                _events.OnTextCommand(TextCommand.Paste, extendSelection: false);
                break;
        }
    }
}
