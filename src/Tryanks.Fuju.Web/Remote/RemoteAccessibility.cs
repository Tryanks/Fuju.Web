using Fuju.Platform;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The accessibility mirror of a page's window, as in WebAssembly (<see cref="WebAccessibility"/>, whose serialization
/// it uses): the window's tree, its popups' content inside it, goes to the page as JSON when it changes, where the
/// core reconciles it by element id; the page's actions on mirror elements come back as the Accessibility callback.
/// </summary>
/// <remarks>
/// The native text fields placed in the window and its popups take the place of their elements, as in WebAssembly; a
/// text field Fuju draws itself (no native field of the page) is a plain element of its role, which the window's hidden
/// input stands for while it has the focus (the page's core names that input after it).
/// </remarks>
internal sealed class RemoteAccessibility : IPlatformAccessibility
{
    private readonly RemoteWindow _window;
    private readonly RemotePlatform _platform;
    private readonly DomPaintSink _sink;
    private readonly AccessibilityTree _tree;
    private readonly List<PlacedField> _placedFields = [];
    private readonly List<NativeFieldPlace> _places = [];
    private readonly Action _resync;
    private string _lastJson = "";
    private bool _resyncPosted;
    private bool _disposed;

    public RemoteAccessibility(RemoteWindow window, RemotePlatform platform, DomPaintSink sink, AccessibilityTree tree)
    {
        _window = window;
        _platform = platform;
        _sink = sink;
        _tree = tree;
        _resync = Resync;
        _sink.PlacedFieldsChanged += ResyncSoon;
        _tree.RequestActivation();
    }

    /// <summary>The JSON the page was last sent, for tests.</summary>
    internal string LastJson => _lastJson;

    /// <inheritdoc/>
    public void TreeChanged()
    {
        if (_disposed || _window.IsClosed)
            return;

        global::Fuju.Accessibility.AccessibleElement? root = _tree.ReadRoot();
        _tree.Acknowledge();
        if (root is null)
            return;

        _placedFields.Clear();
        _sink.CollectPlacedTextFields(_placedFields, default);
        CollectPopupFields(((IRemotePopupOwner)_window).Popups, _placedFields);
        _places.Clear();
        foreach (PlacedField placed in _placedFields)
            _places.Add(new NativeFieldPlace(placed.Field.Id, placed.Owner, placed.Bounds, placed.Field.InputTag, placed.Field.InputType));

        string json = WebAccessibility.SerializeTree(root, _tree.FocusedElementId, _window.Id, _places);
        if (string.Equals(json, _lastJson, StringComparison.Ordinal))
            return;
        _lastJson = json;
        MessageWriter writer = _platform.Writer;
        writer.Start(RemoteProtocol.AccessibilitySync).I32(_window.Id).I32(json.Length).Chars(json);
        _platform.Send(writer.Written);
    }

    private static void CollectPopupFields(IReadOnlyList<RemotePopup> popups, List<PlacedField> destination)
    {
        for (int i = 0; i < popups.Count; i++)
        {
            RemotePopup popup = popups[i];
            if (popup.IsClosed)
                continue;
            popup.Sink.CollectPlacedTextFields(destination, popup.OriginInRootWindow);
            CollectPopupFields(popup.ChildPopups, destination);
        }
    }

    /// <summary>The native fields placed in the window or a popup changed: the mirror is matched to them again, once the frame is done.</summary>
    internal void ResyncSoon()
    {
        if (_disposed || _resyncPosted)
            return;
        _resyncPosted = true;
        _platform.Post(_resync);
    }

    private void Resync()
    {
        _resyncPosted = false;
        TreeChanged();
    }

    /// <summary>
    /// An action of the page's on a mirror element (the Accessibility callback: window, the element id's low and high
    /// 32 bits, the action, the length of the value it sets, which is the callback's string).
    /// </summary>
    internal void Perform(PageCallback callback)
    {
        if (_disposed || _window.IsClosed)
            return;
        ulong elementId = ((ulong)(uint)callback.Int(2) << 32) | (uint)callback.Int(1);
        ReadOnlySpan<char> payload = callback.Strings.Length > 0 ? callback.Strings[0] : default;
        if (WebAccessibility.ActionRequest(callback.Int(3), payload) is { } request)
            _tree.Perform(elementId, request);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sink.PlacedFieldsChanged -= ResyncSoon;
        if (_window.IsClosed)
            return;
        MessageWriter writer = _platform.Writer;
        writer.Start(RemoteProtocol.AccessibilityDestroy).I32(_window.Id);
        _platform.Send(writer.Written);
    }
}
