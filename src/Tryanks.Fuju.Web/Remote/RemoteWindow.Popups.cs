using System.Diagnostics;
using Fuju.Platform;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web.Remote;

// A window's popups, where the page says the window is, and its accessibility mirror.
internal sealed partial class RemoteWindow : IRemotePopupOwner
{
    private readonly List<RemotePopup> _ownedPopups = [];
    private WindowViewport? _viewport;
    private RemoteAccessibility? _mirror;
    private RemotePopup? _textInputPopup;
    private TextInputState _ownTextInput;

    RemoteWindow IRemotePopupOwner.RootWindow => this;

    /// <summary>The main window under the popups, a secondary window over the main one, as in the page.</summary>
    int IRemotePopupOwner.ZIndex => Id == 1 ? 0 : 1000 + Id;

    DomPaintSink IRemotePopupOwner.Sink => _sink;

    IReadOnlyList<RemotePopup> IRemotePopupOwner.Popups => _ownedPopups;

    /// <summary>
    /// The window's surface in the page's viewport: as the page last reported it, or before it has, the whole viewport
    /// of the page's hello for the main window and a window of its size in its middle for another (as the page places
    /// them).
    /// </summary>
    Rect IRemotePopupOwner.SurfaceInViewport => _viewport?.Surface ?? DefaultSurface();

    /// <summary>The page's viewport, as the page last reported it or as its hello said.</summary>
    internal Size ViewportSize => _viewport?.Viewport ?? new Size((float)_platform.Hello.CssWidth, (float)_platform.Hello.CssHeight);

    /// <summary>The window's clock, which its popups' frames are timed by as well.</summary>
    internal TimeSpan FrameTime => Stopwatch.GetElapsedTime(_opened);

    /// <inheritdoc/>
    public IPlatformPopup? CreatePopup(in PopupRequest request, IWindowEvents events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return _closed || _platform.HasEnded ? null : _platform.CreatePopup(this, request, events);
    }

    /// <inheritdoc/>
    public IPlatformAccessibility? ConnectAccessibility(AccessibilityTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (_closed)
            return null;
        if (AppContext.TryGetSwitch("Fuju.Accessibility.IsSupported", out bool supported) && !supported)
            return null;
        _mirror = new RemoteAccessibility(this, _platform, _sink, tree);
        return _mirror;
    }

    void IRemotePopupOwner.RegisterPopup(RemotePopup popup) => _ownedPopups.Add(popup);

    void IRemotePopupOwner.UnregisterPopup(RemotePopup popup)
    {
        _ownedPopups.Remove(popup);
        if (ReferenceEquals(_textInputPopup, popup))
        {
            _textInputPopup = null;
            if (!_closed)
                SetTextInput(_ownTextInput);
        }
    }

    /// <summary>The page reported where the window is.</summary>
    internal void OnViewport(WindowViewport viewport) => _viewport = viewport;

    /// <summary>
    /// A popup's text input, which the window's hidden input takes, its caret moved into the window; the window's own
    /// is kept for when the popup's ends.
    /// </summary>
    void IRemotePopupOwner.ForwardPopupTextInput(RemotePopup popup, in TextInputState state, Point offset)
    {
        if (_closed)
            return;
        if (state.IsActive)
        {
            TextInputState own = _textInputPopup is null ? _textInput : _ownTextInput;
            _textInputPopup = null;
            Rect caret = state.CaretBounds;
            SetTextInput(state with { CaretBounds = new Rect(caret.X + offset.X, caret.Y + offset.Y, caret.Width, caret.Height) });
            _ownTextInput = own;
            _textInputPopup = popup;
        }
        else if (ReferenceEquals(_textInputPopup, popup))
        {
            _textInputPopup = null;
            SetTextInput(_ownTextInput);
        }
    }

    // Before the window's text input changes: while a popup's text input is the window's, the window's own is kept, not
    // applied (true). Otherwise, when text input starts or ends (Fuju's focus entering or leaving a field it draws), the
    // mirror goes first with the focus as it is now, so that the page, which moves its focus between the hidden input
    // and the mirror on either message, never puts it on the element Fuju's focus just left.
    private bool KeepsOwnTextInput(in TextInputState state)
    {
        if (_textInputPopup is not null)
        {
            _ownTextInput = state;
            return true;
        }

        if (state.IsActive != _textInput.IsActive && !_closed)
            _mirror?.TreeChanged();
        return false;
    }

    void IRemotePopupOwner.OnPlacedFieldsChanged() => _mirror?.ResyncSoon();

    private void ClosePopups()
    {
        RemotePopup[] popups = [.. _ownedPopups];
        for (int i = popups.Length - 1; i >= 0; i--)
            popups[i].Close();
        _ownedPopups.Clear();
    }

    // The window's size changed: its popups are asked to close, as a resized desktop window's are.
    private void RequestPopupsClose()
    {
        RemotePopup[] popups = [.. _ownedPopups];
        for (int i = popups.Length - 1; i >= 0; i--)
            popups[i].RequestClose();
    }

    private void DeliverAccessibility(PageCallback callback) => _mirror?.Perform(callback);

    private Rect DefaultSurface()
    {
        Size viewport = ViewportSize;
        return Id == 1
            ? new Rect(0, 0, viewport.Width, viewport.Height)
            : new Rect((viewport.Width - _size.Width) / 2, (viewport.Height - _size.Height) / 2, _size.Width, _size.Height);
    }
}

/// <summary>A window or popup of a page that popups open from.</summary>
internal interface IRemotePopupOwner
{
    int Id { get; }

    /// <summary>The window the owner is or is in, whose hidden input, mirror and clock the popups use.</summary>
    RemoteWindow RootWindow { get; }

    int ZIndex { get; }

    /// <summary>The page's device pixels per CSS pixel, which a popup's placement is rounded to.</summary>
    float Scale { get; }

    bool IsClosed { get; }

    DomPaintSink Sink { get; }

    IReadOnlyList<RemotePopup> Popups { get; }

    /// <summary>The owner's surface in the page's viewport.</summary>
    Rect SurfaceInViewport { get; }

    void RegisterPopup(RemotePopup popup);

    void UnregisterPopup(RemotePopup popup);

    void ForwardPopupTextInput(RemotePopup popup, in TextInputState state, Point offset);

    /// <summary>The native text fields placed in a popup changed, so the root window's mirror is matched again.</summary>
    void OnPlacedFieldsChanged();
}
