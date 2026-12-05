using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Input;
using Tryanks.Fuju.NativeWeb.Interop;
using Tryanks.Fuju.NativeWeb.Presentation;

namespace Tryanks.Fuju.NativeWeb;

/// <summary>
/// A popup surface (<see cref="IPlatformPopup"/>) hosted in a fixed-position overlay element above its owner.
/// </summary>
internal sealed unsafe class NativeWebPopup : IPlatformPopup, IPlatformNativeTextFields, INativeWebSurface, INativeWebPopupOwner
{
    private readonly NativeWebPlatform _platform;
    private readonly INativeWebPopupOwner _owner;
    private readonly IWindowEvents _events;
    private readonly List<NativeWebPopup> _popups = [];
    private readonly DomPaintSink _paintSink;
    private PopupPlacement _placement;
    private Point _surfaceOriginInOwner;
    private Size _size;
    private float _scale;
    private PixelSize _pixelSize;
    private bool _shown;
    private bool _closed;
    private bool _disposed;
    private Point _pointer;
    private TapCounter _clicks;
    private CursorShape _cursor;

    public NativeWebPopup(NativeWebPlatform platform, INativeWebPopupOwner owner, int id, in PopupRequest request, IWindowEvents events)
    {
        _platform = platform;
        _owner = owner;
        _events = events;
        Id = id;
        ZIndex = owner.ZIndex + 10;
        _paintSink = new DomPaintSink(id, platform.TextSystem);

        Resolve(request, out double left, out double top, out double width, out double height);
        double* metrics = stackalloc double[6];
        Browser.fuju_nativeweb_popup_create(id, owner.Id, left, top, width, height, ZIndex, request.Opaque ? 1 : 0, metrics);

        _size = new Size((float)metrics[0], (float)metrics[1]);
        _pixelSize = new PixelSize((int)metrics[2], (int)metrics[3]);
        _scale = (float)metrics[4];
        _owner.RegisterPopup(this);
    }

    public int Id { get; }

    public int RootWindowId => _owner.RootWindowId;

    public int ZIndex { get; }

    public bool IsClosed => _closed;

    internal DomPaintSink Sink => _paintSink;

    internal IReadOnlyList<NativeWebPopup> ChildPopups => _popups;

    internal Point OriginInRootWindow =>
        new(_owner.SurfaceOriginInRootWindow.X + _surfaceOriginInOwner.X,
            _owner.SurfaceOriginInRootWindow.Y + _surfaceOriginInOwner.Y);

    DomPaintSink INativeWebPopupOwner.Sink => _paintSink;

    IReadOnlyList<NativeWebPopup> INativeWebPopupOwner.ChildPopups => _popups;

    Point INativeWebPopupOwner.SurfaceOriginInRootWindow => OriginInRootWindow;

    public PopupPlacement Placement => _placement;

    public Size Size => _size;

    public float Scale => _scale;

    public PixelSize PixelSize => _pixelSize;

    public IPaintSink PaintSink => _paintSink;

    public bool IsFocused => false;

    public void RequestFrame()
    {
        if (_closed || _platform.IsStopped)
            return;
        Browser.fuju_nativeweb_window_request_frame(Id);
    }

    public void RequestFrameAfter(TimeSpan delay)
    {
        if (_closed || _platform.IsStopped)
            return;
        if (delay <= TimeSpan.Zero)
            Browser.fuju_nativeweb_window_request_frame(Id);
        else
            Browser.fuju_nativeweb_window_request_frame_after(Id, delay.TotalMilliseconds);
    }

    public void SetCursor(CursorShape cursor)
    {
        _cursor = cursor;
        if (!_closed)
            Browser.fuju_nativeweb_window_set_cursor(Id, (int)cursor);
    }

    public void SetTextInput(in TextInputState state)
    {
        if (_closed)
            return;
        _owner.ForwardPopupTextInput(this, state, _surfaceOriginInOwner);
    }

    public IPlatformPopup? CreatePopup(in PopupRequest request, IWindowEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (_closed || _platform.IsStopped)
            return null;
        return _platform.CreatePopup(this, request, events);
    }

    public IPlatformNativeTextField? CreateTextField(INativeTextFieldClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return _closed ? null : _platform.CreateTextField(Id, RootWindowId, client);
    }

    public void Place(in PopupRequest request)
    {
        if (_closed)
            return;
        Resolve(request, out double left, out double top, out double width, out double height);
        double* metrics = stackalloc double[6];
        Browser.fuju_nativeweb_popup_move(Id, left, top, width, height, metrics);
        ApplyMetrics((float)metrics[0], (float)metrics[1], (int)metrics[2], (int)metrics[3], (float)metrics[4]);
    }

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        CloseChildPopups();
        Browser.fuju_nativeweb_popup_destroy(Id);
        _owner.UnregisterPopup(this);
        _platform.OnSurfaceClosed(Id);
        _events.OnClosed();
    }

    internal void CloseFromOwner() => Close();

    internal void RequestChildPopupsClose()
    {
        if (_popups.Count == 0)
            return;
        NativeWebPopup[] copy = [.. _popups];
        for (int i = copy.Length - 1; i >= 0; i--)
            copy[i].DeliverCloseRequested();
    }

    public void RegisterPopup(NativeWebPopup popup) => _popups.Add(popup);

    public void UnregisterPopup(NativeWebPopup popup) => _popups.Remove(popup);

    public void ForwardPopupTextInput(NativeWebPopup sourcePopup, in TextInputState state, Point surfaceOffsetInRoot)
    {
        if (_closed)
            return;
        var combined = new Point(surfaceOffsetInRoot.X + _surfaceOriginInOwner.X, surfaceOffsetInRoot.Y + _surfaceOriginInOwner.Y);
        _owner.ForwardPopupTextInput(sourcePopup, state, combined);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!_closed)
            Close();
    }

    public void DeliverFrame(TimeSpan time)
    {
        if (_closed)
            return;
        _events.OnFrame(time);
        if (!_shown && !_closed)
        {
            _shown = true;
            Browser.fuju_nativeweb_popup_show(Id);
        }
    }

    public void DeliverResize(double cssWidth, double cssHeight, int pixelWidth, int pixelHeight, double ratio)
    {
        if (_closed)
            return;
        ApplyMetrics((float)cssWidth, (float)cssHeight, pixelWidth, pixelHeight, (float)ratio);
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

    public void DeliverCloseRequested()
    {
        if (!_closed)
            _events.OnCloseRequested();
    }

    private void Resolve(in PopupRequest request, out double surfaceLeft, out double surfaceTop, out double surfaceWidth, out double surfaceHeight)
    {
        double* ownerRect = stackalloc double[6];
        Browser.fuju_nativeweb_window_viewport_rect(_owner.Id, ownerRect);
        float ownerLeft = (float)ownerRect[0];
        float ownerTop = (float)ownerRect[1];
        float viewportWidth = Math.Max(1f, (float)ownerRect[4]);
        float viewportHeight = Math.Max(1f, (float)ownerRect[5]);

        Rect a = request.Anchor;
        var anchorInViewport = new Rect(ownerLeft + a.X, ownerTop + a.Y, Math.Max(0, a.Width), Math.Max(0, a.Height));
        var workArea = new Rect(0, 0, viewportWidth, viewportHeight);
        PopupPlacement placed = PopupPositioner.Place(request, anchorInViewport, workArea, unitsPerLogicalPixel: 1f, stepsPerUnit: _owner.Scale);

        float margin = Math.Max(0, request.Margin);
        surfaceLeft = placed.Bounds.X - margin;
        surfaceTop = placed.Bounds.Y - margin;
        surfaceWidth = Math.Max(1, placed.Bounds.Width + 2 * margin);
        surfaceHeight = Math.Max(1, placed.Bounds.Height + 2 * margin);

        _surfaceOriginInOwner = new Point((float)surfaceLeft - ownerLeft, (float)surfaceTop - ownerTop);
        _placement = new PopupPlacement(
            new Rect(placed.Bounds.X - ownerLeft, placed.Bounds.Y - ownerTop, placed.Bounds.Width, placed.Bounds.Height),
            placed.Side);
    }

    private void ApplyMetrics(float cssWidth, float cssHeight, int pixelWidth, int pixelHeight, float ratio)
    {
        var size = new Size(cssWidth, cssHeight);
        var pixels = new PixelSize(Math.Max(0, pixelWidth), Math.Max(0, pixelHeight));
        if (size == _size && pixels == _pixelSize && ratio == _scale)
            return;
        _size = size;
        _pixelSize = pixels;
        _scale = ratio;
        _events.OnResize(size, ratio);
    }

    private void CloseChildPopups()
    {
        if (_popups.Count == 0)
            return;
        NativeWebPopup[] copy = [.. _popups];
        for (int i = copy.Length - 1; i >= 0; i--)
            copy[i].CloseFromOwner();
        _popups.Clear();
    }
}
