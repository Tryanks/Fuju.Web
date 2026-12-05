using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.Web.Input;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web;

/// <summary>
/// A window of <see cref="WebPlatform"/> backed by a browser DOM presentation surface.
/// </summary>
internal sealed unsafe partial class WebWindow : IPlatformWindow, IPlatformNativeTextFields, IWebSurface, IWebPopupOwner
{
    private readonly WebPlatform _platform;
    private readonly IWindowEvents _events;
    private readonly List<WebPopup> _popups = [];
    private readonly DomPaintSink _paintSink;
    private Size _size;
    private float _scale;
    private PixelSize _pixelSize;
    private bool _focused;
    private bool _closed;
    private bool _disposed;
    private Point _pointer;
    private TapCounter _clicks;
    private TextInputState _textInput;
    private TextInputState _ownTextInput;
    private WebPopup? _textInputPopup;
    private CursorShape _cursor;
    private Edges _safeAreaInsets;
    private Edges _keyboardInsets;
    private WindowState _state;
    private WebAccessibility? _accessibility;
    private readonly Action _resetRenderer;
    private readonly Action _resyncAccessibility;
    private bool _accessibilityResyncPosted;

    public WebWindow(WebPlatform platform, int id, in WindowOptions options, IWindowEvents events, bool isMain)
    {
        _platform = platform;
        _events = events;
        Id = id;
        IsMain = isMain;
        _paintSink = new DomPaintSink(id, platform.TextSystem);
        _resetRenderer = ResetRenderer;
        _resyncAccessibility = ResyncAccessibility;
        _paintSink.RebuildRequested = () => _platform.Post(_resetRenderer);
        _paintSink.PlacedFieldsChanged = OnPlacedFieldsChanged;

        string title = options.Title ?? "";
        double* metrics = stackalloc double[6];
        int flags = (isMain ? 1 : 0) | (options.ShowInactive ? 2 : 0);
        fixed (char* text = title)
            Browser.fuju_domweb_window_create(id, text, title.Length, options.Size.Width, options.Size.Height, flags, metrics);

        _size = new Size((float)metrics[0], (float)metrics[1]);
        _pixelSize = new PixelSize((int)metrics[2], (int)metrics[3]);
        _scale = (float)metrics[4];
        _focused = metrics[5] != 0;
    }

    /// <summary>The page's number for this window.</summary>
    public int Id { get; }

    public int RootWindowId => Id;

    public int ZIndex => IsMain ? 0 : 1000 + Id;

    public bool IsClosed => _closed;

    internal DomPaintSink Sink => _paintSink;

    internal IReadOnlyList<WebPopup> ChildPopups => _popups;

    DomPaintSink IWebPopupOwner.Sink => _paintSink;

    IReadOnlyList<WebPopup> IWebPopupOwner.ChildPopups => _popups;

    Point IWebPopupOwner.SurfaceOriginInRootWindow => default;

    /// <summary>Whether this is the window that fills the host element.</summary>
    public bool IsMain { get; }

    /// <summary>The text input state last set by the core.</summary>
    public TextInputState TextInput => _textInput;

    /// <summary>The cursor last set by the core.</summary>
    public CursorShape Cursor => _cursor;

    /// <inheritdoc />
    public Size Size => _size;

    /// <inheritdoc />
    public float Scale => _scale;

    /// <inheritdoc />
    public PixelSize PixelSize => _pixelSize;

    /// <inheritdoc />
    public IPaintSink PaintSink => _paintSink;

    /// <summary>None: the window paints into <see cref="PaintSink"/>.</summary>
    IRenderer IPlatformWindow.Renderer => throw new NotSupportedException("A browser DOM window paints into a sink and has no renderer.");

    /// <inheritdoc />
    public nint NativeHandle => _closed ? 0 : (nint)Id;

    /// <inheritdoc />
    public Edges SafeAreaInsets => _safeAreaInsets;

    /// <inheritdoc />
    public Edges KeyboardInsets => _keyboardInsets;

    /// <inheritdoc />
    public bool IsFocused => _focused;

    /// <inheritdoc />
    public void RequestFrame()
    {
        if (_closed || _platform.IsStopped)
            return;
        Browser.fuju_domweb_window_request_frame(Id);
    }

    /// <inheritdoc />
    public void RequestFrameAfter(TimeSpan delay)
    {
        if (_closed || _platform.IsStopped)
            return;
        if (delay <= TimeSpan.Zero)
            Browser.fuju_domweb_window_request_frame(Id);
        else
            Browser.fuju_domweb_window_request_frame_after(Id, delay.TotalMilliseconds);
    }

    /// <inheritdoc />
    public IPlatformPopup? CreatePopup(in PopupRequest request, IWindowEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (_closed || _platform.IsStopped)
            return null;
        return _platform.CreatePopup(this, request, events);
    }

    /// <inheritdoc />
    public IPlatformAccessibility? ConnectAccessibility(AccessibilityTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (_closed)
            return null;
        if (AppContext.TryGetSwitch("Fuju.Accessibility.IsSupported", out bool supported) && !supported)
            return null;
        _accessibility = new WebAccessibility(this, tree);
        return _accessibility;
    }

    /// <inheritdoc />
    public IPlatformNativeTextField? CreateTextField(INativeTextFieldClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return _closed ? null : _platform.CreateTextField(Id, Id, client);
    }

    /// <inheritdoc />
    public WindowState State => _state;

    /// <inheritdoc />
    public void SetState(WindowState state)
    {
        if (!_closed)
            Browser.fuju_domweb_window_set_state(Id, (int)state);
    }

    /// <inheritdoc />
    public void SetTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        if (_closed)
            return;
        fixed (char* text = title)
            Browser.fuju_domweb_window_set_title(Id, text, title.Length);
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        CloseChildPopups();
        Browser.fuju_domweb_window_destroy(Id);
        _platform.OnWindowClosed(this);
        _events.OnClosed();
    }

    internal void CloseFromPlatform()
    {
        try
        {
            Close();
        }
        catch (Exception e)
        {
            WebPlatform.ReportCallbackError(e);
        }
    }

    /// <inheritdoc />
    public void SetCursor(CursorShape cursor)
    {
        _cursor = cursor;
        if (!_closed)
            Browser.fuju_domweb_window_set_cursor(Id, (int)cursor);
    }

    /// <inheritdoc />
    public void SetTextInput(in TextInputState state)
    {
        _ownTextInput = state;
        if (_closed || _textInputPopup is not null)
            return;
        ApplyOwnTextInput(state);
    }

    public void RegisterPopup(WebPopup popup) => _popups.Add(popup);

    public void UnregisterPopup(WebPopup popup)
    {
        _popups.Remove(popup);
        if (ReferenceEquals(_textInputPopup, popup))
        {
            _textInputPopup = null;
            if (!_closed)
                ApplyOwnTextInput(_ownTextInput);
        }
    }

    public void ForwardPopupTextInput(WebPopup sourcePopup, in TextInputState state, Point surfaceOffsetInRoot)
    {
        if (_closed)
            return;
        if (state.IsActive)
        {
            _textInputPopup = sourcePopup;
            Rect caret = state.CaretBounds;
            ApplyOwnTextInput(state with { CaretBounds = new Rect(caret.X + surfaceOffsetInRoot.X, caret.Y + surfaceOffsetInRoot.Y, caret.Width, caret.Height) });
        }
        else if (ReferenceEquals(_textInputPopup, sourcePopup))
        {
            _textInputPopup = null;
            ApplyOwnTextInput(_ownTextInput);
        }
    }

    private void ApplyOwnTextInput(in TextInputState state)
    {
        _textInput = state;
        if (_closed)
            return;
        Rect caret = state.CaretBounds;
        Browser.fuju_domweb_window_set_text_input(Id, state.IsActive ? 1 : 0, (int)state.Purpose, caret.X, caret.Y, caret.Width, caret.Height);
    }

    private void CloseChildPopups()
    {
        if (_popups.Count == 0)
            return;
        WebPopup[] copy = [.. _popups];
        for (int i = copy.Length - 1; i >= 0; i--)
            copy[i].CloseFromOwner();
        _popups.Clear();
    }

    private void RequestChildPopupsClose()
    {
        if (_popups.Count == 0)
            return;
        WebPopup[] copy = [.. _popups];
        for (int i = copy.Length - 1; i >= 0; i--)
            copy[i].DeliverCloseRequested();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!_closed)
            Close();
    }

    /// <inheritdoc />
    public void RebuildPresentation()
    {
        if (_closed)
            return;
        _paintSink.RequireRebuild();
        _events.OnRendererReset();
    }

    private void ResetRenderer()
    {
        if (!_closed)
            _events.OnRendererReset();
    }

    /// <summary>
    /// The native text fields placed in this window or one of its popups changed: the accessibility mirror is matched
    /// to them again, once the current frame is done.
    /// </summary>
    public void OnPlacedFieldsChanged()
    {
        if (_accessibility is null || _accessibilityResyncPosted)
            return;
        _accessibilityResyncPosted = true;
        _platform.Post(_resyncAccessibility);
    }

    private void ResyncAccessibility()
    {
        _accessibilityResyncPosted = false;
        _accessibility?.TreeChanged();
    }

    // ---- From the page ----

    public void DeliverFrame(TimeSpan time)
    {
        if (!_closed)
            _events.OnFrame(time);
    }

    public void DeliverResize(double cssWidth, double cssHeight, int pixelWidth, int pixelHeight, double ratio)
    {
        if (_closed)
            return;
        var size = new Size((float)cssWidth, (float)cssHeight);
        var pixels = new PixelSize(Math.Max(0, pixelWidth), Math.Max(0, pixelHeight));
        float scale = (float)ratio;
        if (size == _size && pixels == _pixelSize && scale == _scale)
            return;
        _size = size;
        _pixelSize = pixels;
        _scale = scale;
        _events.OnResize(size, scale);
        RequestChildPopupsClose();
    }

    public void DeliverPointer(int kind, uint pointerId, int type, int button, int clickCount, double x, double y, int modifiers)
    {
        if (_closed)
            return;
        var position = new Point((float)x, (float)y);
        var pointerKind = (PointerEventKind)kind;
        var pointerType = (PointerType)type;
        var pointerButton = (PointerButton)button;
        if (pointerKind == PointerEventKind.Down)
        {
            int count = clickCount > 0 ? clickCount : _clicks.Press(TimeSpan.FromMilliseconds(Environment.TickCount64), position, pointerType, pointerButton);
            if (clickCount > 0)
                _clicks = default;
            clickCount = count;
        }
        else if (pointerKind == PointerEventKind.Up)
        {
            if (clickCount <= 0)
                clickCount = Math.Max(1, _clicks.Release(TimeSpan.FromMilliseconds(Environment.TickCount64), pointerType, pointerButton));
        }
        else
        {
            if (pointerKind == PointerEventKind.Move)
                _clicks.Move(position);
            else if (pointerKind == PointerEventKind.Cancel)
                _clicks.Cancel();
            clickCount = 0;
            pointerButton = PointerButton.None;
        }

        if (pointerKind == PointerEventKind.Leave)
            position = _pointer;
        else
            _pointer = position;

        var pointerEvent = new PointerEvent(pointerKind, position, pointerButton)
        {
            ClickCount = clickCount,
            Modifiers = KeyMap.Modifiers(modifiers),
            PointerType = pointerType,
            PointerId = pointerType == PointerType.Mouse ? 0 : pointerId,
        };
        _events.OnPointer(pointerEvent);
    }

    public void DeliverWheel(double x, double y, double deltaX, double deltaY, int deltaMode, bool notched, int modifiers)
    {
        if (_closed)
            return;
        var position = new Point((float)x, (float)y);
        _pointer = position;
        ScrollEvent scroll = WheelMapping.Map(position, deltaX, deltaY, deltaMode, notched, KeyMap.Modifiers(modifiers), _size.Height);
        _events.OnScroll(scroll);
    }

    internal bool DeliverKey(bool up, ReadOnlySpan<char> code, ReadOnlySpan<char> key, int modifierBits, bool repeat)
    {
        if (_closed)
            return false;
        KeyModifiers modifiers = KeyMap.Modifiers(modifierBits);
        var keyEvent = new KeyEvent(up ? KeyEventKind.Up : KeyEventKind.Down, KeyMap.Code(code), KeyMap.Key(key, code, modifiers), modifiers, repeat && !up);
        return _events.OnKey(keyEvent);
    }

    internal void DeliverText(int kind, ReadOnlySpan<char> text, int selectionStart, int selectionLength)
    {
        if (_closed || !_textInput.IsActive)
            return;
        switch (kind)
        {
            case 0:
                if (!text.IsEmpty)
                    _events.OnTextInput(text);
                break;
            case 1:
                _events.OnCompositionStart();
                break;
            case 2:
                _events.OnCompositionUpdate(text, Math.Clamp(selectionStart, 0, text.Length), Math.Clamp(selectionLength, 0, text.Length - Math.Clamp(selectionStart, 0, text.Length)));
                break;
            case 3:
                _events.OnCompositionEnd();
                break;
        }
    }

    internal void DeliverFocus(bool focused)
    {
        if (_closed || focused == _focused)
            return;
        _focused = focused;
        _events.OnFocusChanged(focused);
    }

    public void DeliverCloseRequested()
    {
        if (!_closed)
            _events.OnCloseRequested();
    }

    internal void DeliverState(WindowState state)
    {
        if (_closed)
            return;
        _state = state;
        _events.OnStateChanged(state);
    }

    internal void DeliverSafeArea(Edges safeArea, Edges keyboard)
    {
        if (_closed || (safeArea == _safeAreaInsets && keyboard == _keyboardInsets))
            return;
        _safeAreaInsets = safeArea;
        _keyboardInsets = keyboard;
        _events.OnSafeAreaChanged();
    }

    internal void DeliverAccessibilityAction(ulong elementId, int actionKind, ReadOnlySpan<char> payload) =>
        _accessibility?.PerformAction(elementId, actionKind, payload);
}
