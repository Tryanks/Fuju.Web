using System.Buffers.Binary;
using Fuju.Platform;

namespace Tryanks.Fuju.Web.Remote;

// The popups of a page's windows, and where the page says its windows are.
internal sealed partial class RemotePlatform
{
    private readonly Dictionary<int, RemotePopup> _popups = [];

    /// <summary>The popups open on this page.</summary>
    internal IReadOnlyCollection<RemotePopup> Popups => _popups.Values;

    /// <summary>
    /// A popup of a window or popup of this page. Its number comes from the windows' (a page's surfaces share one
    /// space) and is never used again, so a message the page sends for a popup already closed finds nothing.
    /// </summary>
    internal RemotePopup CreatePopup(IRemotePopupOwner owner, in PopupRequest request, IWindowEvents events)
    {
        int id = ++_nextWindowId;
        var popup = new RemotePopup(this, owner, id, request, events);
        _popups.Add(id, popup);
        return popup;
    }

    internal void OnPopupClosed(RemotePopup popup) => _popups.Remove(popup.Id);

    private void DeliverToPopup(PageCallback callback)
    {
        if (_popups.TryGetValue(callback.Int(0), out RemotePopup? popup))
            popup.Deliver(callback);
    }

    private void OnPopupFrameRefused(int surface)
    {
        if (_popups.TryGetValue(surface, out RemotePopup? popup))
            popup.RebuildPresentation();
    }

    private void RebuildPopups()
    {
        foreach (RemotePopup popup in _popups.Values.ToArray())
            popup.RebuildPresentation();
    }

    /// <summary>Reads <see cref="RemoteProtocol.WindowViewport"/>, checking it as a hello is checked.</summary>
    internal static WindowViewport ReadWindowViewport(ReadOnlySpan<byte> message)
    {
        if (message.Length != 1 + 4 + 6 * 8)
            throw new RemoteProtocolException("Malformed window viewport.");
        Span<double> n = stackalloc double[6];
        for (int i = 0; i < 6; i++)
        {
            n[i] = BinaryPrimitives.ReadDoubleLittleEndian(message[(5 + i * 8)..]);
            if (!double.IsFinite(n[i]) || Math.Abs(n[i]) > 100_000)
                throw new RemoteProtocolException("A window viewport out of range.");
        }

        if (n[2] < 0 || n[3] < 0 || n[4] < 0 || n[5] < 0)
            throw new RemoteProtocolException("A window viewport out of range.");
        return new WindowViewport(BinaryPrimitives.ReadInt32LittleEndian(message[1..]),
            new Rect((float)n[0], (float)n[1], (float)n[2], (float)n[3]), new Size((float)n[4], (float)n[5]));
    }
}

/// <summary>Where a window's surface is in the page's viewport, and the viewport's size, as the page reported them.</summary>
internal sealed class WindowViewport(int window, Rect surface, Size viewport)
{
    public int Window { get; } = window;

    public Rect Surface { get; } = surface;

    public Size Viewport { get; } = viewport;
}
