using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Presentation;

namespace Tryanks.Fuju.NativeWeb;

/// <summary>
/// A browser platform surface (<see cref="NativeWebWindow"/> or <see cref="NativeWebPopup"/>) that receives
/// frame, resize, pointer, wheel, and dismissal notifications from the page.
/// </summary>
internal interface INativeWebSurface
{
    /// <summary>The page's numeric identifier for this surface.</summary>
    int Id { get; }

    /// <summary>Whether this surface has been closed.</summary>
    bool IsClosed { get; }

    void DeliverFrame(TimeSpan time);

    void DeliverResize(double cssWidth, double cssHeight, int pixelWidth, int pixelHeight, double ratio);

    void DeliverPointer(int kind, uint pointerId, int type, int button, int clickCount, double x, double y, int modifiers);

    void DeliverWheel(double x, double y, double deltaX, double deltaY, int deltaMode, bool notched, int modifiers);

    void DeliverCloseRequested();
}

/// <summary>A window or popup capable of owning child <see cref="NativeWebPopup"/> surfaces.</summary>
internal interface INativeWebPopupOwner
{
    int Id { get; }

    int RootWindowId { get; }

    int ZIndex { get; }

    /// <summary>The page's device pixels per CSS pixel, which a popup's placement is rounded to.</summary>
    float Scale { get; }

    bool IsClosed { get; }

    DomPaintSink Sink { get; }

    IReadOnlyList<NativeWebPopup> ChildPopups { get; }

    Point SurfaceOriginInRootWindow { get; }

    void RegisterPopup(NativeWebPopup popup);

    void UnregisterPopup(NativeWebPopup popup);

    void ForwardPopupTextInput(NativeWebPopup sourcePopup, in TextInputState state, Point surfaceOffsetInRoot);
}
