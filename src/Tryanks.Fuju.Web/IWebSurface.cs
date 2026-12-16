using Fuju.Platform;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web;

/// <summary>
/// A browser platform surface (<see cref="WebWindow"/> or <see cref="WebPopup"/>) that receives
/// frame, resize, pointer, wheel, and dismissal notifications from the page.
/// </summary>
internal interface IWebSurface : IPlatformDropTarget
{
    WebFiles Files { get; }

    WebDropTarget? DropTarget { get; set; }

    void IPlatformDropTarget.EnableDrop(IDropEvents events)
    {
        DropTarget = new PageDropTarget(Files, events);
        Browser.fuju_domweb_enable_drop(Id);
    }

    /// <summary>The page's numeric identifier for this surface.</summary>
    int Id { get; }

    /// <summary>Whether this surface has been closed.</summary>
    bool IsClosed { get; }

    void DeliverFrame(TimeSpan time);

    void DeliverResize(double cssWidth, double cssHeight, int pixelWidth, int pixelHeight, double ratio);

    void DeliverPointer(int kind, uint pointerId, int type, int button, int clickCount, double x, double y, int modifiers);

    void DeliverPinch(in PinchEvent pinch);

    void DeliverWheel(double x, double y, double deltaX, double deltaY, int deltaMode, bool notched, int modifiers);

    void DeliverCloseRequested();

    /// <summary>
    /// Drops what the page shows of this surface and has the core paint all of it afresh in the next frame: after the
    /// page failed to apply a frame, or when a font arrived that text already shown should be laid out in.
    /// </summary>
    void RebuildPresentation();
}

/// <summary>A window or popup capable of owning child <see cref="WebPopup"/> surfaces.</summary>
internal interface IWebPopupOwner
{
    int Id { get; }

    int RootWindowId { get; }

    int ZIndex { get; }

    /// <summary>The page's device pixels per CSS pixel, which a popup's placement is rounded to.</summary>
    float Scale { get; }

    bool IsClosed { get; }

    DomPaintSink Sink { get; }

    IReadOnlyList<WebPopup> ChildPopups { get; }

    Point SurfaceOriginInRootWindow { get; }

    void RegisterPopup(WebPopup popup);

    void UnregisterPopup(WebPopup popup);

    void ForwardPopupTextInput(WebPopup sourcePopup, in TextInputState state, Point surfaceOffsetInRoot);

    /// <summary>The native text fields placed in this surface changed, so the root window's accessibility mirror is matched again.</summary>
    void OnPlacedFieldsChanged();
}
