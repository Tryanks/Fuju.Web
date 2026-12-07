using Fuju.Input;
using Fuju.Platform;

namespace Tryanks.Fuju.Web.Input;

/// <summary>
/// Maps the page's pointer callbacks onto <see cref="PointerEvent"/>s for one window: counts clicks where the page did
/// not, and keeps where the pointer last was, which a pointer leaving the window reports.
/// </summary>
internal struct PagePointer
{
    private TapCounter _clicks;
    private Point _pointer;

    /// <summary>Where the pointer was last seen, in logical pixels.</summary>
    public readonly Point Position => _pointer;

    /// <summary>The event of a pointer callback.</summary>
    /// <param name="kind">A <see cref="PointerEventKind"/>.</param>
    /// <param name="pointerId">The page's pointer id.</param>
    /// <param name="type">A <see cref="PointerType"/>.</param>
    /// <param name="button">A <see cref="PointerButton"/>.</param>
    /// <param name="clickCount">The page's count of clicks, or 0 when it has none.</param>
    /// <param name="x">The position, in logical pixels.</param>
    /// <param name="y">The position, in logical pixels.</param>
    /// <param name="modifiers">The page's modifier bits.</param>
    public PointerEvent Map(int kind, uint pointerId, int type, int button, int clickCount, double x, double y, int modifiers)
    {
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

        return new PointerEvent(pointerKind, position, pointerButton)
        {
            ClickCount = clickCount,
            Modifiers = KeyMap.Modifiers(modifiers),
            PointerType = pointerType,
            PointerId = pointerType == PointerType.Mouse ? 0 : pointerId,
        };
    }

    /// <summary>Records where a wheel event was.</summary>
    public void MovedTo(Point position) => _pointer = position;
}
