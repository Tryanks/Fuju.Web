using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Fuju;
using Fuju.Accessibility;
using Fuju.Platform;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.TextFields;

namespace Tryanks.Fuju.Web;

/// <summary>
/// Mirrors a window's <see cref="AccessibilityTree"/> into a visually-hidden ARIA DOM tree inside the window's
/// host element so screen readers and browser accessibility tools can read and act on Fuju controls.
/// </summary>
internal sealed unsafe class WebAccessibility : IPlatformAccessibility
{
    private readonly WebWindow _window;
    private readonly AccessibilityTree _tree;
    private readonly List<PlacedField> _placedFields = [];
    private readonly List<bool> _matchedFlags = [];
    private string _lastJson = "";
    private bool _disposed;

    public WebAccessibility(WebWindow window, AccessibilityTree tree)
    {
        _window = window;
        _tree = tree;
        _tree.RequestActivation();
    }

    public void TreeChanged()
    {
        if (_disposed || _window.IsClosed)
            return;

        AccessibleElement? root = _tree.ReadRoot();
        _tree.Acknowledge();
        if (root is null)
            return;

        _placedFields.Clear();
        _window.Sink.CollectPlacedTextFields(_placedFields, default);
        CollectPopupFields(_window.ChildPopups, _placedFields);

        _matchedFlags.Clear();
        for (int i = 0; i < _placedFields.Count; i++)
            _matchedFlags.Add(false);
        var matchContext = new NativeFieldMatcher(_placedFields, _matchedFlags);
        string json = SerializeTree(root, _tree.FocusedElementId, matchContext);
        for (int i = 0; i < _placedFields.Count; i++)
        {
            if (!_matchedFlags[i])
                _placedFields[i].Field.ClearAccessibility();
        }

        if (string.Equals(json, _lastJson, StringComparison.Ordinal))
            return;
        _lastJson = json;
        fixed (char* ptr = json)
            Browser.fuju_domweb_a11y_sync(_window.Id, ptr, json.Length);
    }

    private static void CollectPopupFields(
        IReadOnlyList<WebPopup> popups,
        List<PlacedField> destination)
    {
        for (int i = 0; i < popups.Count; i++)
        {
            WebPopup popup = popups[i];
            if (popup.IsClosed)
                continue;
            popup.Sink.CollectPlacedTextFields(destination, popup.OriginInRootWindow);
            if (popup.ChildPopups.Count > 0)
                CollectPopupFields(popup.ChildPopups, destination);
        }
    }

    internal void PerformAction(ulong elementId, int actionKind, ReadOnlySpan<char> payload)
    {
        if (_disposed || _window.IsClosed)
            return;

        SemanticActionRequest? request = actionKind switch
        {
            0 => new SemanticActionRequest(SemanticAction.Click) { Number = double.NaN },
            1 => new SemanticActionRequest(SemanticAction.Focus) { Number = double.NaN },
            2 => BuildSetValueRequest(payload),
            3 => new SemanticActionRequest(SemanticAction.Increment) { Number = double.NaN },
            4 => new SemanticActionRequest(SemanticAction.Decrement) { Number = double.NaN },
            5 => new SemanticActionRequest(SemanticAction.Expand) { Number = double.NaN },
            6 => new SemanticActionRequest(SemanticAction.Collapse) { Number = double.NaN },
            _ => null,
        };
        if (request is { } req)
            _tree.Perform(elementId, req);
    }

    private static SemanticActionRequest BuildSetValueRequest(ReadOnlySpan<char> payload)
    {
        string text = payload.ToString();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return new SemanticActionRequest(SemanticAction.SetValue) { Text = text, Number = number };
        return new SemanticActionRequest(SemanticAction.SetValue) { Text = text, Number = double.NaN };
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (!_window.IsClosed)
            Browser.fuju_domweb_a11y_destroy(_window.Id);
    }

    /// <summary>Maps a Fuju <see cref="SemanticRole"/> to an HTML element tag, ARIA role, and optional <c>type</c> attribute.</summary>
    internal static (string Tag, string? Role, string? InputType) MapRole(SemanticRole role, int level = 0) => role switch
    {
        SemanticRole.Window => ("div", "region", null),
        SemanticRole.Group => ("div", "group", null),
        SemanticRole.Label => ("span", null, null),
        SemanticRole.Heading => (level is >= 1 and <= 6 ? "h" + level.ToString(CultureInfo.InvariantCulture) : "div", "heading", null),
        SemanticRole.Paragraph => ("p", null, null),
        SemanticRole.Image or SemanticRole.Canvas => ("div", "img", null),
        SemanticRole.Button or SemanticRole.DefaultButton or SemanticRole.DisclosureTriangle => ("button", "button", null),
        SemanticRole.Link => ("a", "link", null),
        SemanticRole.CheckBox => ("input", "checkbox", "checkbox"),
        SemanticRole.Switch => ("button", "switch", null),
        SemanticRole.RadioButton => ("input", "radio", "radio"),
        SemanticRole.RadioGroup => ("div", "radiogroup", null),
        SemanticRole.Slider => ("input", "slider", "range"),
        SemanticRole.SpinButton or SemanticRole.NumberInput => ("input", "spinbutton", "number"),
        SemanticRole.ProgressIndicator => ("div", "progressbar", null),
        SemanticRole.Meter => ("div", "meter", null),
        SemanticRole.TextInput => ("input", "textbox", "text"),
        SemanticRole.MultilineTextInput => ("textarea", "textbox", null),
        SemanticRole.PasswordInput => ("input", "textbox", "password"),
        SemanticRole.SearchInput => ("input", "searchbox", "search"),
        SemanticRole.ComboBox => ("button", "combobox", null),
        SemanticRole.EditableComboBox => ("input", "combobox", "text"),
        SemanticRole.List => ("div", "list", null),
        SemanticRole.ListItem => ("div", "listitem", null),
        SemanticRole.ListBox => ("div", "listbox", null),
        SemanticRole.ListBoxOption => ("div", "option", null),
        SemanticRole.Table => ("div", "table", null),
        SemanticRole.Grid => ("div", "grid", null),
        SemanticRole.Row => ("div", "row", null),
        SemanticRole.Cell => ("div", "cell", null),
        SemanticRole.GridCell => ("div", "gridcell", null),
        SemanticRole.ColumnHeader => ("div", "columnheader", null),
        SemanticRole.RowHeader => ("div", "rowheader", null),
        SemanticRole.Tree => ("div", "tree", null),
        SemanticRole.TreeItem => ("div", "treeitem", null),
        SemanticRole.TreeGrid => ("div", "treegrid", null),
        SemanticRole.TabList => ("div", "tablist", null),
        SemanticRole.Tab => ("button", "tab", null),
        SemanticRole.TabPanel => ("div", "tabpanel", null),
        SemanticRole.Menu => ("div", "menu", null),
        SemanticRole.MenuBar => ("div", "menubar", null),
        SemanticRole.MenuItem => ("button", "menuitem", null),
        SemanticRole.MenuItemCheckBox => ("button", "menuitemcheckbox", null),
        SemanticRole.MenuItemRadio => ("button", "menuitemradio", null),
        SemanticRole.Toolbar => ("div", "toolbar", null),
        SemanticRole.Tooltip => ("div", "tooltip", null),
        SemanticRole.Dialog => ("div", "dialog", null),
        SemanticRole.AlertDialog => ("div", "alertdialog", null),
        SemanticRole.Alert => ("div", "alert", null),
        SemanticRole.Status => ("div", "status", null),
        SemanticRole.ScrollView or SemanticRole.Pane or SemanticRole.Region => ("div", "region", null),
        SemanticRole.ScrollBar => ("div", "scrollbar", null),
        SemanticRole.Splitter => ("div", "separator", null),
        SemanticRole.Document => ("div", "document", null),
        SemanticRole.Form => ("form", "form", null),
        SemanticRole.Navigation => ("nav", "navigation", null),
        SemanticRole.Main => ("main", "main", null),
        _ => ("div", null, null),
    };

    /// <summary>Serializes a semantic tree snapshot into compact JSON for DOM mirror reconciliation.</summary>
    internal static string SerializeTree(AccessibleElement root, ulong focusedElementId)
        => SerializeTree(root, focusedElementId, null);

    private static string SerializeTree(AccessibleElement root, ulong focusedElementId, NativeFieldMatcher? context)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using var writer = new Utf8JsonWriter(buffer);
        WriteElement(writer, root, focusedElementId, default, context);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // The mirror nests each element inside its parent's, positioned absolutely: its bounds are relative to the parent's
    // (the nearest element written), as the window's are to the content.
    private static void WriteElement(Utf8JsonWriter writer, AccessibleElement element, ulong focusedElementId, Point origin, NativeFieldMatcher? context)
    {
        writer.WriteStartObject();
        writer.WriteNumber("lo", (uint)element.Id);
        writer.WriteNumber("hi", (uint)(element.Id >> 32));
        (string tag, string? role, string? inputType) = MapRole(element.Role, element.Level);
        writer.WriteString("tag", tag);
        if (role is not null)
            writer.WriteString("role", role);
        if (inputType is not null)
            writer.WriteString("inputType", inputType);
        if (!string.IsNullOrEmpty(element.Name))
            writer.WriteString("name", element.Name);
        if (!string.IsNullOrEmpty(element.Value))
            writer.WriteString("value", element.Value);
        if (!string.IsNullOrEmpty(element.Description))
            writer.WriteString("description", element.Description);
        if (!string.IsNullOrEmpty(element.Placeholder))
            writer.WriteString("placeholder", element.Placeholder);
        if (!string.IsNullOrEmpty(element.RoleDescription))
            writer.WriteString("roleDescription", element.RoleDescription);
        if (!string.IsNullOrEmpty(element.StateDescription))
            writer.WriteString("stateDescription", element.StateDescription);
        if (!string.IsNullOrEmpty(element.TestId))
            writer.WriteString("testId", element.TestId);

        Rect bounds = element.Bounds;
        writer.WriteStartArray("bounds");
        writer.WriteNumberValue(Math.Round(bounds.X - origin.X, 1));
        writer.WriteNumberValue(Math.Round(bounds.Y - origin.Y, 1));
        writer.WriteNumberValue(Math.Max(0, Math.Round(bounds.Width, 1)));
        writer.WriteNumberValue(Math.Max(0, Math.Round(bounds.Height, 1)));
        writer.WriteEndArray();

        if (element.IsDisabled)
            writer.WriteBoolean("disabled", true);
        if (element.IsReadOnly)
            writer.WriteBoolean("readOnly", true);
        if (element.IsRequired)
            writer.WriteBoolean("required", true);
        if (element.IsInvalid)
            writer.WriteBoolean("invalid", true);
        if (element.IsMixed)
            writer.WriteString("checked", "mixed");
        else if (element.Toggled is bool toggled)
            writer.WriteString("checked", toggled ? "true" : "false");
        if (element.Expanded is bool expanded)
            writer.WriteBoolean("expanded", expanded);
        if (element.Selected is bool selected)
            writer.WriteBoolean("selected", selected);
        if (element.Id == focusedElementId)
            writer.WriteBoolean("focused", true);

        if ((element.Actions & SemanticActions.Click) != 0)
            writer.WriteBoolean("clickable", true);
        if ((element.Actions & SemanticActions.Focus) != 0)
            writer.WriteBoolean("focusable", true);
        if ((element.Actions & SemanticActions.SetValue) != 0)
            writer.WriteBoolean("setsValue", true);

        if (element.Live != LiveRegion.Off)
            writer.WriteString("live", element.Live == LiveRegion.Assertive ? "assertive" : "polite");
        if (element.Level > 0)
            writer.WriteNumber("level", element.Level);
        if (element.PositionInSet > 0)
            writer.WriteNumber("posInSet", element.PositionInSet);
        if (element.SizeOfSet > 0)
            writer.WriteNumber("setSize", element.SizeOfSet);
        if (double.IsFinite(element.Number))
            writer.WriteNumber("num", element.Number);
        if (double.IsFinite(element.Minimum))
            writer.WriteNumber("min", element.Minimum);
        if (double.IsFinite(element.Maximum))
            writer.WriteNumber("max", element.Maximum);

        if (element.Children.Count > 0)
        {
            writer.WriteStartArray("children");
            WriteChildren(writer, element.Children, focusedElementId, new Point(bounds.X, bounds.Y), context);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static void WriteChildren(
        Utf8JsonWriter writer,
        IReadOnlyList<AccessibleElement> children,
        ulong focusedElementId,
        Point origin,
        NativeFieldMatcher? context)
    {
        for (int i = 0; i < children.Count; i++)
        {
            AccessibleElement child = children[i];
            if (child.Role == SemanticRole.TextRun)
                continue;
            if (child.IsHidden && child.Live == LiveRegion.Off && child.Id != focusedElementId)
                continue;
            if (child.Role == SemanticRole.None && string.IsNullOrEmpty(child.Name) && child.Actions == SemanticActions.None && child.Id != focusedElementId)
            {
                if (child.Children.Count > 0)
                    WriteChildren(writer, child.Children, focusedElementId, origin, context);
                continue;
            }
            if (context is not null && IsTextFieldRole(child.Role) && context.TryMatch(child, out WebTextField? nativeField))
            {
                nativeField.SetAccessibility(
                    child.TestId,
                    child.Name,
                    child.Description,
                    child.Placeholder,
                    child.IsRequired,
                    child.IsInvalid,
                    child.RoleDescription);
                if (child.Children.Count > 0)
                    WriteChildren(writer, child.Children, focusedElementId, origin, context);
                continue;
            }
            WriteElement(writer, child, focusedElementId, origin, context);
        }
    }

    private static bool IsTextFieldRole(SemanticRole role) => role is
        SemanticRole.TextInput or
        SemanticRole.MultilineTextInput or
        SemanticRole.PasswordInput or
        SemanticRole.SearchInput or
        SemanticRole.EditableComboBox;

    // Pairs a text field element of the semantic tree with the native field that edits it: the field placed by the
    // element's node or a node inside it. Geometry decides only for an element that names no node.
    private sealed class NativeFieldMatcher(
        List<PlacedField> fields,
        List<bool> matched)
    {
        public bool TryMatch(AccessibleElement element, out WebTextField field)
        {
            field = null!;
            if (fields.Count == 0)
                return false;

            int index = element.Node is { } node ? MatchByNode(node) : MatchByBounds(element.Bounds);
            if (index < 0)
                return false;
            matched[index] = true;
            field = fields[index].Field;
            return true;
        }

        private int MatchByNode(Node node)
        {
            int best = -1;
            int bestDepth = int.MaxValue;
            for (int i = 0; i < fields.Count; i++)
            {
                if (matched[i])
                    continue;
                int depth = 0;
                for (Node? n = fields[i].Owner; n is not null; n = n.Parent, depth++)
                {
                    if (ReferenceEquals(n, node))
                    {
                        if (depth < bestDepth)
                        {
                            best = i;
                            bestDepth = depth;
                        }
                        break;
                    }
                }
            }

            return best;
        }

        private int MatchByBounds(Rect bounds)
        {
            if (bounds.Width <= 0f || bounds.Height <= 0f)
                return -1;

            int bestIndex = -1;
            float bestArea = 0f;
            for (int i = 0; i < fields.Count; i++)
            {
                if (matched[i] || fields[i].Owner is not null)
                    continue;
                Rect fb = fields[i].Bounds;
                float ox = MathF.Min(bounds.Right, fb.Right) - MathF.Max(bounds.X, fb.X);
                float oy = MathF.Min(bounds.Bottom, fb.Bottom) - MathF.Max(bounds.Y, fb.Y);
                if (ox > 0f && oy > 0f && ox * oy > bestArea)
                {
                    bestArea = ox * oy;
                    bestIndex = i;
                }
            }

            return bestIndex;
        }
    }
}
