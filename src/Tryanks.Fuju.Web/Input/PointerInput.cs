using Fuju.Input;
using Fuju.Platform;

namespace Tryanks.Fuju.Web.Input;

/// <summary>Maps a browser <c>wheel</c> event onto <see cref="ScrollEvent"/>.</summary>
internal static class WheelMapping
{
    /// <summary>The height of a line, in logical pixels, for wheels that report lines (Firefox on Windows and Linux).</summary>
    public const float LineHeight = 16;

    /// <summary>
    /// The scroll event of a wheel event: deltas converted to logical pixels (lines by <see cref="LineHeight"/>,
    /// pages by the window's height), precise unless the browser reported notches.
    /// </summary>
    /// <param name="position">The pointer position, in logical pixels.</param>
    /// <param name="deltaX">The event's <c>deltaX</c>.</param>
    /// <param name="deltaY">The event's <c>deltaY</c>.</param>
    /// <param name="deltaMode">The event's <c>deltaMode</c>: 0 pixels, 1 lines, 2 pages.</param>
    /// <param name="notched">Whether the wheel moved in notches (line or page mode, or a legacy <c>wheelDelta</c> in multiples of 120).</param>
    /// <param name="modifiers">The modifiers held.</param>
    /// <param name="windowHeight">The window's height in logical pixels, for page mode.</param>
    /// <remarks>
    /// Browsers report neither gesture phases nor momentum, so <see cref="ScrollEvent.Phase"/> is always
    /// <see cref="ScrollPhase.None"/>. CSS pixels are the contract's logical pixels and the W3C sign convention is
    /// the contract's; the system's "natural" direction is already applied by the browser.
    /// </remarks>
    public static ScrollEvent Map(Point position, double deltaX, double deltaY, int deltaMode, bool notched, KeyModifiers modifiers, float windowHeight)
    {
        float factor = deltaMode switch
        {
            1 => LineHeight,
            2 => windowHeight > 0 ? windowHeight : LineHeight * 20,
            _ => 1,
        };
        return new ScrollEvent(position, (float)deltaX * factor, (float)deltaY * factor)
        {
            IsPrecise = !notched,
            Phase = ScrollPhase.None,
            Modifiers = modifiers,
        };
    }
}

/// <summary>Safari reports absolute scale and clockwise degrees since the start of the trackpad gesture.</summary>
internal static class PinchMapping
{
    public static PinchEvent Map(int phase, double x, double y, double scale, double degrees)
    {
        var at = new Point((float)x, (float)y);
        if (phase == 0)
            return new PinchEvent(PinchPhase.Started, at, 1);
        return new PinchEvent(phase == 1 ? PinchPhase.Changed : PinchPhase.Ended, at,
            (float)(scale > 0 ? scale : 1), (float)(degrees * (Math.PI / 180)));
    }
}
