using Fuju.Platform;

namespace Tryanks.Fuju.Web.Input;

/// <summary>
/// Counts presses in quick succession where the system gives no count a finger can use (Android's motion events, a
/// browser's touch and pen events, and iOS, whose <c>UITouch.tapCount</c> takes a second touch long after the first, or
/// after a press that was held or dragged, as a double tap). A press continues a series the way Android's
/// <c>GestureDetector</c> decides a double tap: the press before it was a tap (lifted within <see cref="TapTimeout"/>
/// and never more than <see cref="TouchSlop"/> from where it went down), this one comes between
/// <see cref="DoubleTapMinTime"/> and <see cref="DoubleTapTimeout"/> after that tap lifted, from the same kind of device
/// with the same button, and lands within <see cref="DoubleTapSlop"/> of it. Where the system has settings for these, the
/// platform passes them with each press (<see cref="TapLimits"/>).
/// </summary>
/// <remarks>Shared source: each platform that needs it compiles its own copy (src/Shared/Input).</remarks>
internal struct TapCounter
{
    // The values below are the defaults of Android's ViewConfiguration (AOSP frameworks/base), for what the system does not
    // report (TapLimits).

    /// <summary>The longest pause between a tap's lift and the next press of its series.</summary>
    public static readonly TimeSpan DoubleTapTimeout = TimeSpan.FromMilliseconds(300); // Source: ViewConfiguration.DOUBLE_TAP_TIMEOUT.

    /// <summary>The shortest such pause: anything quicker is a bounce of the finger, not a second tap.</summary>
    public static readonly TimeSpan DoubleTapMinTime = TimeSpan.FromMilliseconds(40); // Source: ViewConfiguration.DOUBLE_TAP_MIN_TIME.

    /// <summary>The longest a press may be held and still be a tap; longer is a long press.</summary>
    public static readonly TimeSpan TapTimeout = TimeSpan.FromMilliseconds(400); // Source: ViewConfiguration.DEFAULT_LONG_PRESS_TIMEOUT.

    /// <summary>How far, in logical pixels, a press may move and still be a tap.</summary>
    public const float TouchSlop = 8; // Source: ViewConfiguration.TOUCH_SLOP (dp).

    /// <summary>How far, in logical pixels, the next press may land from a tap and still continue its series.</summary>
    public const float DoubleTapSlop = 100; // Source: ViewConfiguration.DOUBLE_TAP_SLOP (dp).

    private TapLimits _limits;
    private PointerType _type;
    private PointerButton _button;
    private Point _down;
    private TimeSpan _downTime;
    private TimeSpan _upTime;
    private int _count;
    private bool _pressed;
    private bool _moved;
    private bool _tapped;

    /// <summary>The count of a press at <paramref name="time"/>: 2 for the second tap of a double tap.</summary>
    public int Press(TimeSpan time, Point position, PointerType type, PointerButton button, in TapLimits limits = default)
    {
        _limits = limits;
        TimeSpan longest = limits.DoubleTapTimeout > TimeSpan.Zero ? limits.DoubleTapTimeout : DoubleTapTimeout;
        float reach = limits.DoubleTapSlop > 0 ? limits.DoubleTapSlop : DoubleTapSlop;
        TimeSpan pause = time - _upTime;
        float dx = position.X - _down.X, dy = position.Y - _down.Y;
        bool continues = _count > 0 && _tapped && !_pressed && type == _type && button == _button &&
                         pause >= DoubleTapMinTime && pause <= longest &&
                         (dx * dx) + (dy * dy) <= reach * reach;
        _count = continues ? _count + 1 : 1;
        _type = type;
        _button = button;
        _down = position;
        _downTime = time;
        _pressed = true;
        _moved = false;
        _tapped = false;
        return _count;
    }

    /// <summary>The press moved: once it is more than <see cref="TouchSlop"/> from where it went down, it is no tap.</summary>
    public void Move(Point position)
    {
        if (!_pressed || _moved)
            return;
        float dx = position.X - _down.X, dy = position.Y - _down.Y;
        float slop = _limits.TouchSlop > 0 ? _limits.TouchSlop : TouchSlop;
        _moved = (dx * dx) + (dy * dy) > slop * slop;
    }

    /// <summary>The count of the press a release at <paramref name="time"/> ends; zero when no such press is known.</summary>
    public int Release(TimeSpan time, PointerType type, PointerButton button)
    {
        if (_count == 0 || !_pressed || type != _type || button != _button)
            return 0;
        _pressed = false;
        _upTime = time;
        _tapped = !_moved && time - _downTime <= (_limits.TapTimeout > TimeSpan.Zero ? _limits.TapTimeout : TapTimeout);
        return _count;
    }

    /// <summary>The press was cancelled (the system took the touch for a gesture of its own): it ends no series.</summary>
    public void Cancel()
    {
        _pressed = false;
        _tapped = false;
        _count = 0;
    }
}

/// <summary>What the system says of taps, for a <see cref="TapCounter"/>; zero where it says nothing, and the counter's default applies.</summary>
internal readonly struct TapLimits
{
    /// <summary>The longest pause between a tap's lift and the next press of its series.</summary>
    public TimeSpan DoubleTapTimeout { get; init; }

    /// <summary>The longest a press may be held and still be a tap.</summary>
    public TimeSpan TapTimeout { get; init; }

    /// <summary>How far, in logical pixels, a press may move and still be a tap.</summary>
    public float TouchSlop { get; init; }

    /// <summary>How far, in logical pixels, the next press may land from a tap and still continue its series.</summary>
    public float DoubleTapSlop { get; init; }
}
