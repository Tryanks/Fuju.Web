using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.Web.Input;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// A popup of a page's window or of another popup (a menu, a submenu, a tooltip, a flyout): a surface of its own, fixed
/// in the page's viewport above its owner, painted through a <see cref="DomPaintSink"/> whose frames go to the page and
/// paced by the page as a window is (<see cref="RemoteProtocol"/>).
/// </summary>
/// <remarks>
/// Fuju reads a popup's size, scale and placement as soon as it is created, where the WebAssembly build asks the page.
/// Here they come from what the application knows: the owner's place in the page's viewport, which the page reports
/// (<see cref="RemoteProtocol.WindowViewport"/>), and the size it gives the popup; the page reports the popup's own
/// measure once it has laid it out (a resize callback), which corrects them. A click elsewhere in the page asks the
/// popup to close (light dismiss, in the page's core), as does a change of its window's size.
/// </remarks>
internal sealed class RemotePopup : IPlatformPopup, IPlatformNativeTextFields, IPlatformDropTarget, IRemotePopupOwner
{
    private RemoteDropTarget? _dropTarget;
    private readonly RemotePlatform _platform;
    private readonly IRemotePopupOwner _owner;
    private readonly IWindowEvents _events;
    private readonly DomPaintSink _sink;
    private readonly MessageWriter _writer;
    private readonly List<RemotePopup> _popups = [];
    private PagePointer _pointer;
    private PopupPlacement _placement;
    private Rect _surface;
    private Point _originInOwner;
    private Size _size;
    private float _scale;
    private PixelSize _pixelSize;
    private bool _shown;
    private bool _closed;
    private bool _askedNow;
    private bool _askedLater;

    public RemotePopup(RemotePlatform platform, IRemotePopupOwner owner, int id, in PopupRequest request, IWindowEvents events)
    {
        _platform = platform;
        _owner = owner;
        _events = events;
        _writer = platform.Writer;
        Id = id;
        ZIndex = owner.ZIndex + 10;
        _sink = new DomPaintSink(id, platform.TextSystem, Submit) { Uploader = Upload, ContentHint = platform.ContentHint };
        _sink.ContentMismatch = node => _platform.Log(3,
            "Fuju: a node painted as unchanged sent other content than before (" + node.GetType().Name + " '" + node.TestIdentifier + "').");
        _sink.PlacedFieldsChanged += OnPlacedFieldsChanged;

        Resolve(request);
        _writer.Start(RemoteProtocol.PopupCreate).I32(id).I32(owner.Id).F32(_surface.X).F32(_surface.Y).F32(_surface.Width).F32(_surface.Height)
            .I32(ZIndex).U8(request.Opaque ? 1 : 0);
        _platform.Send(_writer.Written);
        ApplyMetrics(_surface.Size, owner.Scale, notify: false);
        _owner.RegisterPopup(this);
    }

    /// <summary>The page's number for this popup, unique among the surfaces of its page.</summary>
    public int Id { get; }

    void IPlatformDropTarget.EnableDrop(IDropEvents events) => _dropTarget = new RemoteDropTarget(_platform.Services, Id, events);

    public int ZIndex { get; }

    public bool IsClosed => _closed;

    /// <inheritdoc/>
    public PopupPlacement Placement => _placement;

    /// <inheritdoc/>
    public Size Size => _size;

    /// <inheritdoc/>
    public float Scale => _scale;

    /// <inheritdoc/>
    public PixelSize PixelSize => _pixelSize;

    /// <inheritdoc/>
    public IPaintSink PaintSink => _sink;

    /// <summary>None: the popup paints into <see cref="PaintSink"/>.</summary>
    IRenderer IPlatformWindow.Renderer => throw new NotSupportedException("A page's popup paints into a sink and has no renderer.");

    /// <summary>Never: the keys go to its window, whose element has the page's focus, and Fuju gives them to the popup.</summary>
    public bool IsFocused => false;

    /// <summary>The popup's place in its window, which the mirror's popup fields and the hidden input's caret are moved by.</summary>
    internal Point OriginInRootWindow
    {
        get
        {
            Rect root = ((IRemotePopupOwner)_owner.RootWindow).SurfaceInViewport;
            return new Point(_surface.X - root.X, _surface.Y - root.Y);
        }
    }

    internal DomPaintSink Sink => _sink;

    internal IReadOnlyList<RemotePopup> ChildPopups => _popups;

    RemoteWindow IRemotePopupOwner.RootWindow => _owner.RootWindow;

    DomPaintSink IRemotePopupOwner.Sink => _sink;

    IReadOnlyList<RemotePopup> IRemotePopupOwner.Popups => _popups;

    Rect IRemotePopupOwner.SurfaceInViewport => _surface;

    /// <summary>
    /// Asks the page for a frame, unless one was asked for already, as a window does: the popup has at most one frame
    /// on the way.
    /// </summary>
    public void RequestFrame()
    {
        if (_closed || _askedNow)
            return;
        _askedNow = true;
        _askedLater = false;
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

        if (_closed || _askedNow || _askedLater)
            return;
        _askedLater = true;
        _writer.Start(RemoteProtocol.RequestFrame).I32(Id).F32((float)Math.Min(delay.TotalMilliseconds, int.MaxValue));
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

    /// <summary>The window's hidden input takes the popup's text, its caret moved into the window.</summary>
    public void SetTextInput(in TextInputState state)
    {
        if (!_closed)
            _owner.ForwardPopupTextInput(this, state, _originInOwner);
    }

    /// <summary>
    /// A field the page holds as an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c> in this popup's surface, whose keys
    /// go to its window (<see cref="RemoteTextFields"/>).
    /// </summary>
    public IPlatformNativeTextField? CreateTextField(INativeTextFieldClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return _closed ? null : _platform.Fields.Create(Id, _owner.RootWindow.Id, client);
    }

    /// <inheritdoc/>
    public IPlatformPopup? CreatePopup(in PopupRequest request, IWindowEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return _closed || _platform.HasEnded ? null : _platform.CreatePopup(this, request, events);
    }

    /// <inheritdoc/>
    public void Place(in PopupRequest request)
    {
        if (_closed)
            return;
        Resolve(request);
        _writer.Start(RemoteProtocol.PopupMove).I32(Id).F32(_surface.X).F32(_surface.Y).F32(_surface.Width).F32(_surface.Height);
        _platform.Send(_writer.Written);
        ApplyMetrics(_surface.Size, _scale, notify: true);
    }

    /// <inheritdoc/>
    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        RemotePopup[] children = [.. _popups];
        for (int i = children.Length - 1; i >= 0; i--)
            children[i].Close();
        _popups.Clear();
        _writer.Start(RemoteProtocol.PopupDestroy).I32(Id);
        _platform.Send(_writer.Written);
        _owner.UnregisterPopup(this);
        _platform.OnPopupClosed(this);
        _events.OnClosed();
    }

    /// <inheritdoc/>
    public void Dispose() => Close();

    /// <summary>Asks the popup and those it opened to close, the innermost first.</summary>
    internal void RequestClose()
    {
        RemotePopup[] children = [.. _popups];
        for (int i = children.Length - 1; i >= 0; i--)
            children[i].RequestClose();
        if (!_closed)
            _events.OnCloseRequested();
    }

    /// <summary>Paints the popup again from nothing: the page's copy is gone or stale.</summary>
    public void RebuildPresentation()
    {
        if (_closed)
            return;
        _sink.RequireRebuild();
        _events.OnRendererReset();
    }

    void IRemotePopupOwner.RegisterPopup(RemotePopup popup) => _popups.Add(popup);

    void IRemotePopupOwner.UnregisterPopup(RemotePopup popup) => _popups.Remove(popup);

    void IRemotePopupOwner.ForwardPopupTextInput(RemotePopup popup, in TextInputState state, Point offset)
    {
        if (!_closed)
            _owner.ForwardPopupTextInput(popup, state, new Point(offset.X + _originInOwner.X, offset.Y + _originInOwner.Y));
    }

    void IRemotePopupOwner.OnPlacedFieldsChanged() => OnPlacedFieldsChanged();

    private void OnPlacedFieldsChanged()
    {
        if (!_closed)
            _owner.OnPlacedFieldsChanged();
    }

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

    /// <summary>Delivers a callback from the page for this popup: its frames, its measure, the pointer over it and light dismiss.</summary>
    public void Deliver(PageCallback callback)
    {
        if (_closed)
            return;
        switch (callback.Slot)
        {
            case Browser.Callbacks.Frame:
                _askedNow = false;
                _askedLater = false;
                _events.OnFrame(_owner.RootWindow.FrameTime);
                if (!_shown && !_closed)
                {
                    // Shown once the page has applied its first frame, which went before this.
                    _shown = true;
                    _writer.Start(RemoteProtocol.PopupShow).I32(Id);
                    _platform.Send(_writer.Written);
                }

                break;
            case Browser.Callbacks.Resize:
            {
                double width = callback.Numbers[1], height = callback.Numbers[2], ratio = callback.Numbers[5];
                if (width < 0 || height < 0 || width > 100_000 || height > 100_000 || ratio <= 0 || ratio > 16)
                    return;
                ApplyMetrics(new Size((float)width, (float)height), (float)ratio, notify: true,
                    new PixelSize(Math.Clamp(callback.Int(3), 0, 1_000_000), Math.Clamp(callback.Int(4), 0, 1_000_000)));
                break;
            }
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
            case Browser.Callbacks.CloseRequested:
                _events.OnCloseRequested();
                break;
        }
    }

    private static int? Kind(PageCallback callback, int index, int max)
    {
        int value = callback.Int(index);
        return value >= 0 && value <= max ? value : null;
    }

    // Places the popup in the page's viewport, as the WebAssembly build does: around its anchor in the owner, inside
    // the viewport, its edges on the page's device pixels.
    private void Resolve(in PopupRequest request)
    {
        Rect owner = _owner.SurfaceInViewport;
        Size viewport = _owner.RootWindow.ViewportSize;
        Rect a = request.Anchor;
        var anchor = new Rect(owner.X + a.X, owner.Y + a.Y, Math.Max(0, a.Width), Math.Max(0, a.Height));
        var workArea = new Rect(0, 0, Math.Max(1f, viewport.Width), Math.Max(1f, viewport.Height));
        PopupPlacement placed = PopupPositioner.Place(request, anchor, workArea, unitsPerLogicalPixel: 1f, stepsPerUnit: _owner.Scale);

        float margin = Math.Max(0, request.Margin);
        _surface = new Rect(placed.Bounds.X - margin, placed.Bounds.Y - margin,
            Math.Max(1, placed.Bounds.Width + 2 * margin), Math.Max(1, placed.Bounds.Height + 2 * margin));
        _originInOwner = new Point(_surface.X - owner.X, _surface.Y - owner.Y);
        _placement = new PopupPlacement(
            new Rect(placed.Bounds.X - owner.X, placed.Bounds.Y - owner.Y, placed.Bounds.Width, placed.Bounds.Height), placed.Side);
    }

    private void ApplyMetrics(Size size, float scale, bool notify, PixelSize? pixels = null)
    {
        var pixelSize = pixels ?? new PixelSize((int)MathF.Round(size.Width * scale), (int)MathF.Round(size.Height * scale));
        if (size == _size && pixelSize == _pixelSize && scale == _scale)
            return;
        _size = size;
        _pixelSize = pixelSize;
        _scale = scale;
        if (notify)
            _events.OnResize(size, scale);
    }
}
