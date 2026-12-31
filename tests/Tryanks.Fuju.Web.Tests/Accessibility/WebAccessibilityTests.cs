using System.Globalization;
using System.Text.Json;
using Fuju;
using Fuju.Accessibility;
using Fuju.Fluent;
using Fuju.Graphics;
using Fuju.Platform;
using Fuju.Testing;
using Fuju.Typography;

namespace Tryanks.Fuju.Web.Tests.Accessibility;

[TestClass]
public sealed class WebAccessibilityTests
{
    [TestMethod]
    public void SerializesWindowAccessibilitySnapshotToJsonWithFocusAndStates()
    {
        var platform = new StubPlatform();
        var app = new TestApp(() => UI.Column(
            UI.Text("Title Header").Heading(1),
            UI.Text("Submit").Clickable(() => { }).Role(SemanticRole.Button),
            UI.Text("Agree").Checkable(() => true, _ => { }).Role(SemanticRole.CheckBox)
        ));

        using AppSession session = App.Start(app, platform);
        session.OpenMainWindow();
        platform.Window!.Accessibility?.Tree.RequestActivation();
        platform.Window!.Events.OnFrame(TimeSpan.Zero);

        AccessibilityTree tree = platform.Window!.Accessibility?.Tree
            ?? throw new AssertFailedException("Expected window to connect accessibility.");
        AccessibleElement? root = tree.ReadRoot();
        Assert.IsNotNull(root);

        ulong buttonId = root!.DescendantsAndSelf().First(e => e.Role == SemanticRole.Button).Id;
        string json = WebAccessibility.SerializeTree(root, buttonId);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement rootEl = doc.RootElement;
        Assert.AreEqual("region", Attr(rootEl, "role"));
        Assert.AreEqual("Accessible Demo", Attr(rootEl, "aria-label"));

        List<JsonElement> all = Collect(rootEl).ToList();
        Assert.IsTrue(all.Any(e => e.GetProperty("tag").GetString() == "h1" && e.GetProperty("text").GetString() == "Title Header"));
        Assert.IsTrue(all.Any(e =>
            e.GetProperty("tag").GetString() == "button" &&
            e.TryGetProperty("focused", out var f) && f.GetBoolean() &&
            e.TryGetProperty("click", out var c) && c.GetBoolean()));
        Assert.IsTrue(all.Any(e =>
            e.TryGetProperty("type", out var t) && t.GetString() == "checkbox" &&
            e.TryGetProperty("checked", out var c) && c.GetBoolean()));
    }

    [TestMethod]
    public void SerializesBoundsRelativeToTheParentElement()
    {
        // The mirror nests each element in its parent's, positioned absolutely: a child at the window's (40, 30) inside a
        // group at (24, 20) is written at (16, 10), or a screen reader would see it at (64, 50).
        var platform = new StubPlatform();
        var app = new TestApp(() => UI.Column(
                UI.Column(UI.Text("Inner").Clickable(() => { }).Role(SemanticRole.Button))
                    .Padding(start: 16, top: 10)
                    .Role(SemanticRole.Group)
                    .AccessibleName("Group"))
            .Padding(start: 24, top: 20));

        using AppSession session = App.Start(app, platform);
        session.OpenMainWindow();
        platform.Window!.Accessibility?.Tree.RequestActivation();
        platform.Window!.Events.OnFrame(TimeSpan.Zero);

        AccessibleElement root = platform.Window!.Accessibility!.Tree.ReadRoot()!;
        AccessibleElement group = root.DescendantsAndSelf().First(e => e.Role == SemanticRole.Group);

        using JsonDocument doc = JsonDocument.Parse(WebAccessibility.SerializeTree(root, 0));
        JsonElement groupEl = Collect(doc.RootElement).First(e => Attr(e, "role") == "group");
        JsonElement buttonEl = Collect(groupEl).First(e => e.GetProperty("tag").GetString() == "button");
        Assert.AreEqual(group.Bounds.X, groupEl.GetProperty("bounds")[0].GetDouble(), 0.05);
        Assert.AreEqual(group.Bounds.Y, groupEl.GetProperty("bounds")[1].GetDouble(), 0.05);
        Assert.AreEqual(16, buttonEl.GetProperty("bounds")[0].GetDouble(), 0.05);
        Assert.AreEqual(10, buttonEl.GetProperty("bounds")[1].GetDouble(), 0.05);
    }

    [TestMethod]
    public void WritesEachStateOnlyWhereItsRoleHasIt()
    {
        // WAI-ARIA 1.2's supported states: a toggled button is pressed (aria-checked is a check box's), a button that
        // is selected has no aria-selected (it is the current one), a native check box carries its state itself (ARIA
        // in HTML forbids aria-checked on it), and a range's text goes to aria-valuetext while a native slider's
        // number is its value, between min and max, at any step. A password field has no role (ARIA in HTML allows it
        // none), and one with no native field is a text box that shows no text.
        JsonElement root = Serialize(() => UI.Column(
            UI.Text("Bold").Clickable(() => { }).Role(SemanticRole.Button).Semantics(s => s.Toggled(true)).TestId("toggle"),
            UI.Text("Page 2").Clickable(() => { }).Role(SemanticRole.Button).Semantics(s => s.Selected(true)).TestId("page"),
            UI.Text("Agree").Checkable(() => true, _ => { }).Role(SemanticRole.CheckBox).Semantics(s => s.Toggled(null)).TestId("agree"),
            UI.Stack().Role(SemanticRole.Slider).Semantics(s => s.Name("Rating").Range(3, 0, 5).Value("3 of 5 stars")).TestId("rating"),
            UI.Text("Phase").Role(SemanticRole.Group).Semantics(s => s.StateDescription("Paused").Expanded(true)).TestId("phase"),
            UI.Text("Wi-Fi").Clickable(() => { }).Role(SemanticRole.Switch).Semantics(s => s.Toggled(true).StateDescription("On")).TestId("wifi"),
            UI.PasswordBox("secret").AccessibleName("Password").TestId("password"),
            UI.PasswordBox("hidden").AccessibleName("Unplaced").TestId("unplaced")),
            places: root => [Place(root, "password", 7, "input", "password")]);

        JsonElement toggle = ByTestId(root, "toggle");
        Assert.AreEqual("button", toggle.GetProperty("tag").GetString());
        Assert.AreEqual("true", Attr(toggle, "aria-pressed"));
        Assert.IsNull(Attr(toggle, "aria-checked"));
        Assert.IsNull(Attr(toggle, "role"), "<button> is a button already");

        JsonElement page = ByTestId(root, "page");
        Assert.IsNull(Attr(page, "aria-selected"));
        Assert.AreEqual("true", Attr(page, "aria-current"));

        JsonElement agree = ByTestId(root, "agree");
        Assert.AreEqual("checkbox", agree.GetProperty("type").GetString());
        Assert.IsNull(Attr(agree, "aria-checked"));
        Assert.IsNull(Attr(agree, "role"));
        Assert.IsTrue(agree.GetProperty("indeterminate").GetBoolean());

        JsonElement rating = ByTestId(root, "rating");
        Assert.AreEqual("range", rating.GetProperty("type").GetString());
        Assert.AreEqual("3", rating.GetProperty("value").GetString());
        Assert.AreEqual("0", Attr(rating, "min"));
        Assert.AreEqual("5", Attr(rating, "max"));
        Assert.AreEqual("any", Attr(rating, "step"));
        Assert.AreEqual("3 of 5 stars", Attr(rating, "aria-valuetext"));
        Assert.IsNull(Attr(rating, "aria-valuenow"));

        JsonElement phase = ByTestId(root, "phase");
        Assert.IsNull(Attr(phase, "aria-valuetext"), "a group has no value");
        Assert.IsNull(Attr(phase, "aria-expanded"), "a group does not expand");
        Assert.AreEqual("Paused", Attr(phase, "aria-description"));

        JsonElement wifi = ByTestId(root, "wifi");
        Assert.AreEqual("switch", Attr(wifi, "role"));
        Assert.AreEqual("true", Attr(wifi, "aria-checked"));
        Assert.IsNull(Attr(wifi, "aria-description"), "the switch says on itself");

        JsonElement password = ByFieldTestId(root, "password");
        Assert.AreEqual(7, password.GetProperty("field").GetInt32());
        Assert.IsNull(FieldAttr(password, "role"), "ARIA in HTML allows no role on a password field");
        Assert.AreEqual("Password", FieldAttr(password, "aria-label"));
        Assert.IsFalse(password.TryGetProperty("value", out _), "the field holds its text itself");

        JsonElement unplaced = ByTestId(root, "unplaced");
        Assert.AreEqual("div", unplaced.GetProperty("tag").GetString());
        Assert.AreEqual("textbox", Attr(unplaced, "role"));
        Assert.AreEqual("Unplaced", Attr(unplaced, "aria-label"));
        Assert.IsFalse(unplaced.TryGetProperty("text", out _), "a password's text is never written");
    }

    [TestMethod]
    public void GivesItemsThatAreSelectedOrExpandedTheContainerTheirRoleNeeds()
    {
        // ARIA's list items have no selection and do not expand: items that are selected are a list box's options,
        // items that expand a tree's items, and their container takes the role.
        JsonElement root = Serialize(() => UI.Column(
            UI.Column(
                    UI.Text("Apple").Role(SemanticRole.ListItem).Semantics(s => s.Selected(true)),
                    UI.Text("Banana").Role(SemanticRole.ListItem).Semantics(s => s.Selected(false)))
                .Role(SemanticRole.List).AccessibleName("Fruits").TestId("fruits"),
            UI.Column(
                    UI.Text("Home").Role(SemanticRole.ListItem).Semantics(s => s.Selected(true).Expanded(false)),
                    UI.Text("Settings").Role(SemanticRole.ListItem))
                .Role(SemanticRole.List).AccessibleName("Pages").TestId("pages"),
            UI.Column(UI.Text("One").Role(SemanticRole.ListItem), UI.Text("Two").Role(SemanticRole.ListItem))
                .Role(SemanticRole.List).AccessibleName("Plain").TestId("plain"),
            UI.ListView(() => s_letters, l => l, l => UI.Text(l)).Selects(SelectionMode.Single).AccessibleName("Letters")
                .TestId("letters").Height(100)));

        JsonElement fruits = ByTestId(root, "fruits");
        Assert.AreEqual("listbox", Attr(fruits, "role"));
        JsonElement[] options = [.. fruits.GetProperty("children").EnumerateArray()];
        Assert.AreEqual("option", Attr(options[0], "role"));
        Assert.AreEqual("true", Attr(options[0], "aria-selected"));
        Assert.AreEqual("false", Attr(options[1], "aria-selected"));
        Assert.AreEqual("Apple", options[0].GetProperty("text").GetString(), "an option is named by its content");

        JsonElement pages = ByTestId(root, "pages");
        Assert.AreEqual("tree", Attr(pages, "role"));
        JsonElement[] items = [.. pages.GetProperty("children").EnumerateArray()];
        Assert.AreEqual("treeitem", Attr(items[0], "role"));
        Assert.AreEqual("false", Attr(items[0], "aria-expanded"));
        Assert.AreEqual("treeitem", Attr(items[1], "role"));

        // A list view's items are inside its scroll view, which becomes generic: the list view is the list box.
        JsonElement letters = ByTestId(root, "letters");
        Assert.AreEqual("listbox", Attr(letters, "role"));
        JsonElement[] inside = [.. Collect(letters).Skip(1)];
        Assert.AreEqual(2, inside.Count(e => Attr(e, "role") == "option"));
        Assert.IsTrue(inside.All(e => Attr(e, "role") is null or "option"), "nothing but generic elements between the list box and its options");

        JsonElement plain = ByTestId(root, "plain");
        Assert.AreEqual("list", Attr(plain, "role"));
        foreach (JsonElement item in plain.GetProperty("children").EnumerateArray())
        {
            Assert.AreEqual("listitem", Attr(item, "role"));
            Assert.IsNull(Attr(item, "aria-selected"));
        }
    }

    [TestMethod]
    public void NamesByContentOrLabelAndMovesControlsOutOfElementsThatCannotHoldThem()
    {
        // Text without a role is the text itself (aria-label is prohibited on it); a description that only repeats
        // the name is not written; a control inside a button (whose content is presentational, and which HTML allows
        // no interactive content in) follows the button instead. A text field is named and described on its native
        // field, whose text is its own.
        JsonElement root = Serialize(() => UI.Column(
            UI.Text("Hello").TestId("hello"),
            UI.Column(UI.Text("Guten Tag").TestId("same")).Language("de").AccessibleName("Deutsch").TestId("german"),
            UI.Row(UI.Text("Report"), UI.Stack().Width(8).Height(8).Clickable(() => { }).AccessibleName("Close tab").TestId("close"))
                .Clickable(() => { }).Role(SemanticRole.Tab).AccessibleName("Report").AccessibleDescription("Report").TestId("tab"),
            UI.TextField("draft").AccessibleName("Notes").AccessibleDescription("Saved as you type").TestId("notes")),
            places: root => [Place(root, "notes", 3, "input", "text")]);

        JsonElement hello = ByTestId(root, "hello");
        Assert.AreEqual("span", hello.GetProperty("tag").GetString());
        Assert.AreEqual("Hello", hello.GetProperty("text").GetString());
        Assert.IsNull(Attr(hello, "aria-label"));
        Assert.IsNull(Attr(hello, "lang"), "none stated");
        Assert.AreEqual("de", Attr(ByTestId(root, "german"), "lang"));
        Assert.IsNull(Attr(ByTestId(root, "same"), "lang"), "inherited from the element around it");

        JsonElement tab = ByTestId(root, "tab");
        Assert.IsFalse(tab.TryGetProperty("children", out _), "the close button is not inside the tab");
        Assert.AreEqual("Report", tab.GetProperty("text").GetString());
        Assert.IsNull(Attr(tab, "aria-description"));
        JsonElement[] siblings = [.. Collect(root).First(e => e.TryGetProperty("children", out JsonElement c) &&
            c.EnumerateArray().Any(x => Attr(x, "data-testid") == "tab")).GetProperty("children").EnumerateArray()];
        int at = Array.FindIndex(siblings, e => Attr(e, "data-testid") == "tab");
        Assert.AreEqual("close", Attr(siblings[at + 1], "data-testid"));

        JsonElement notes = ByFieldTestId(root, "notes");
        Assert.AreEqual("Notes", FieldAttr(notes, "aria-label"));
        Assert.AreEqual("Saved as you type", FieldAttr(notes, "aria-description"));
        Assert.IsNull(FieldAttr(notes, "role"), "<input type=text> is a text box already");
        Assert.IsFalse(notes.TryGetProperty("value", out _), "a field's text is its own");
        Assert.IsFalse(notes.TryGetProperty("text", out _), "a field's text is its own");
    }

    [TestMethod]
    public void PutsANativeFieldInItsElementsPlaceInsteadOfMirroringIt()
    {
        // A text field placed as a native field is that field: the mirror writes no element of the field's role for it,
        // only an empty element in its place that owns the field (aria-owns), so the field is read where it is, and
        // gives the field the element's attributes; a number box's field is a spin button with its value. A field with
        // no native field placed is a plain text box that shows its text.
        JsonElement root = Serialize(() => UI.Column(
            UI.Text("Before").TestId("before"),
            UI.TextField("draft").AccessibleName("Notes").Placeholder("Write here").TestId("notes"),
            CountBox(),
            UI.TextArea("a\nb").AccessibleName("Unplaced").TestId("unplaced"),
            UI.Text("After").TestId("after")),
            places: root => [Place(root, "notes", 3, "input", "text"), Place(root, SpinButton(root), 4, "input", "text")]);

        JsonElement notes = ByFieldTestId(root, "notes");
        Assert.AreEqual("div", notes.GetProperty("tag").GetString());
        Assert.AreEqual("fuju-field-3", Attr(notes, "aria-owns"));
        Assert.AreEqual("Write here", FieldAttr(notes, "aria-placeholder"));
        Assert.IsNull(FieldAttr(notes, "placeholder"), "the core paints the placeholder");
        Assert.IsFalse(notes.TryGetProperty("children", out _));

        JsonElement count = Collect(root).Single(e => e.TryGetProperty("field", out JsonElement f) && f.GetInt32() == 4);
        Assert.AreEqual("fuju-field-4", Attr(count, "aria-owns"));
        Assert.AreEqual("spinbutton", FieldAttr(count, "role"));
        Assert.AreEqual("Count", FieldAttr(count, "aria-label"));
        Assert.AreEqual("4", FieldAttr(count, "aria-valuenow"));

        Assert.IsFalse(Collect(root).Any(e => e.GetProperty("tag").GetString() is "input" or "textarea" ||
            (!e.TryGetProperty("field", out _) && Attr(e, "role") is "spinbutton") ||
            (Attr(e, "role") == "textbox" && Attr(e, "data-testid") != "unplaced")), "no element duplicates a native field");
        string[] order = [.. Collect(root).Select(e => e.TryGetProperty("field", out JsonElement f)
            ? "field " + f.GetInt32().ToString(CultureInfo.InvariantCulture) : Attr(e, "data-testid")).Where(t => t is not null)!];
        CollectionAssert.AreEqual(new[] { "before", "field 3", "field 4", "unplaced", "after" }, order, "each field in its element's place");

        JsonElement unplaced = ByTestId(root, "unplaced");
        Assert.AreEqual("textbox", Attr(unplaced, "role"));
        Assert.AreEqual("true", Attr(unplaced, "aria-multiline"));
        Assert.AreEqual("a\nb", unplaced.GetProperty("text").GetString());
    }

    [TestMethod]
    public void AnInlineEditorLeavesTheNativeFieldInsideItsTokenWithItsOwnName()
    {
        var draft = new InlineDocument();
        draft.TryReset(new InlineFragment(InlineSegment.FromToken(new InlineToken(1, "@Ada"))));
        JsonElement root = Serialize(() => UI.TextArea(draft, _ =>
            UI.TextField("Ada").AccessibleName("Recipient").TestId("recipient"))
            .AccessibleName("Message").TestId("message"),
            places: tree => [Place(tree, "recipient", 7, "input", "text")]);

        JsonElement message = ByTestId(root, "message");
        Assert.AreEqual("textbox", Attr(message, "role"));
        Assert.AreEqual("@Ada", message.GetProperty("text").GetString());
        Assert.AreEqual("Recipient", FieldAttr(Field(root, 7), "aria-label"));
        Assert.AreEqual("recipient", FieldAttr(Field(root, 7), "data-testid"));
    }

    [TestMethod]
    public void NamesANumberBoxsFieldWithTheNumberBoxsNameWhenItHasNoneOfItsOwn()
    {
        // A name given to a number box goes on its node, which the semantic tree exposes as a group around its field (the
        // spin button the user types in): the field, which the browser focuses, takes it, as it takes a label the number
        // box is labelled by. A name of the field's own wins, and a field takes no name from a group it is merely in.
        Node label = UI.Text("Price");
        JsonElement root = Serialize(() => UI.Column(
            FluentUI.NumberBox(() => 4, _ => { }).AccessibleName("Quantity").TestId("quantity"),
            label,
            FluentUI.NumberBox(() => 2, _ => { }).LabelledBy(label).TestId("price"),
            CountBox().AccessibleName("Counter"),
            UI.Column(UI.TextField("x").TestId("inner")).AccessibleName("Settings")),
            places: root =>
            {
                AccessibleElement[] spins = [.. root.DescendantsAndSelf().Where(e => e.Role == SemanticRole.SpinButton)];
                return [Place(root, spins[0], 1, "input", "text"), Place(root, spins[1], 2, "input", "text"),
                    Place(root, spins[2], 3, "input", "text"), Place(root, "inner", 4, "input", "text")];
            });

        Assert.AreEqual("Quantity", FieldAttr(Field(root, 1), "aria-label"));
        Assert.AreEqual("Price", FieldAttr(Field(root, 2), "aria-label"));
        Assert.AreEqual("Count", FieldAttr(Field(root, 3), "aria-label"), "the field's own name wins");
        Assert.IsNull(FieldAttr(Field(root, 4), "aria-label"), "a field takes no name from a group it is in");
        Assert.AreEqual("Quantity", Attr(ByTestId(root, "quantity"), "aria-label"), "the number box keeps its name");
    }

    [TestMethod]
    public void WritesMultipleSelectionRowAndColumnPlacesAndColumnHeaders()
    {
        // A list box or grid that takes several items says so; a grid's rows and cells say where they are among all the
        // source's (1-based, as ARIA counts), which matters where only the rows shown are elements, and the grid says
        // how many there are; the header row's cells are column headers.
        int[] rows = [.. Enumerable.Range(0, 500)];
        JsonElement root = Serialize(() => UI.Column(
            UI.ListView(() => s_letters, l => l, l => UI.Text(l)).Selects(SelectionMode.Multiple).AccessibleName("Many")
                .TestId("many").Height(60),
            UI.ListView(() => s_letters, l => l, l => UI.Text(l)).Selects(SelectionMode.Single).AccessibleName("One")
                .TestId("one").Height(60),
            UI.TableView(() => rows, r => r,
                    UI.TableViewColumn<int>("Number", r => UI.Text(r.ToString(CultureInfo.InvariantCulture))),
                    UI.TableViewColumn<int>("Square", r => UI.Text((r * r).ToString(CultureInfo.InvariantCulture))))
                .Selects(SelectionMode.Multiple).AccessibleName("Numbers").TestId("numbers").Height(200)), new Size(600, 600));

        Assert.AreEqual("true", Attr(ByTestId(root, "many"), "aria-multiselectable"));
        Assert.IsNull(Attr(ByTestId(root, "one"), "aria-multiselectable"));

        JsonElement grid = ByTestId(root, "numbers");
        Assert.AreEqual("grid", Attr(grid, "role"));
        Assert.AreEqual("true", Attr(grid, "aria-multiselectable"));
        Assert.AreEqual("501", Attr(grid, "aria-rowcount"), "the header row and every row of the source");
        Assert.AreEqual("2", Attr(grid, "aria-colcount"));
        JsonElement[] gridRows = [.. Collect(grid).Where(e => Attr(e, "role") == "row")];
        Assert.IsLessThan(100, gridRows.Length, "only the rows shown are elements");
        JsonElement header = gridRows[0];
        Assert.AreEqual("1", Attr(header, "aria-rowindex"));
        JsonElement[] headers = [.. Collect(header).Where(e => Attr(e, "role") == "columnheader")];
        Assert.AreEqual(2, headers.Length);
        Assert.AreEqual("Number", headers[0].GetProperty("text").GetString());
        Assert.AreEqual("1", Attr(headers[0], "aria-colindex"));
        Assert.AreEqual("2", Attr(headers[1], "aria-colindex"));

        JsonElement first = gridRows[1];
        Assert.AreEqual("2", Attr(first, "aria-rowindex"));
        JsonElement[] cells = [.. Collect(first).Where(e => Attr(e, "role") == "gridcell")];
        Assert.AreEqual("0", cells[0].GetProperty("text").GetString());
        Assert.AreEqual("2", Attr(cells[0], "aria-rowindex"));
        Assert.AreEqual("1", Attr(cells[0], "aria-colindex"));
        Assert.AreEqual("2", Attr(cells[1], "aria-colindex"));
    }

    [TestMethod]
    public void WritesBoundsThatAreNotFiniteAsZero()
    {
        // A list in a row has no width to fill and lays out infinitely wide, which puts what follows it at infinity: the
        // mirror is still written (JSON has no infinity, and a failed write would stop the application).
        JsonElement root = Serialize(() => UI.Row(
            UI.ListView(() => s_letters, l => l, l => UI.Text(l)).Selects(SelectionMode.Single).AccessibleName("Letters").Height(60),
            UI.Text("After").Clickable(() => { }).Role(SemanticRole.Button).TestId("after")));

        JsonElement after = ByTestId(root, "after");
        Assert.AreEqual(0, after.GetProperty("bounds")[0].GetDouble());
        Assert.IsTrue(Collect(root).All(e => e.GetProperty("bounds").EnumerateArray().All(v => double.IsFinite(v.GetDouble()))));
    }

    [TestMethod]
    public void PointsAnElementAtTheElementItControls()
    {
        // aria-controls names the controlled element's mirror by its id, which the mirror writes on that element only.
        Node panel = UI.Column(UI.Text("Details")).Role(SemanticRole.Region).AccessibleName("Panel").TestId("panel");
        JsonElement root = Serialize(() => UI.Column(
            UI.Text("Show").Clickable(() => { }).Role(SemanticRole.Button).Semantics(s => s.Expanded(true).Controls(panel)).TestId("show"),
            panel,
            UI.Text("Other").Clickable(() => { }).Role(SemanticRole.Button).TestId("other")));

        JsonElement show = ByTestId(root, "show");
        string? controls = Attr(show, "aria-controls");
        Assert.IsNotNull(controls);
        Assert.AreEqual(controls, Attr(ByTestId(root, "panel"), "id"));
        Assert.IsNull(Attr(ByTestId(root, "other"), "id"));
    }

    [TestMethod]
    public void NamesTheCurrentItemOfAListThatKeepsTheFocus()
    {
        // The list has the focus and its rows do not: aria-activedescendant names the current one, which need not be a
        // selected one. A plain list has no such attribute (WAI-ARIA 1.2).
        Node current = UI.Text("B").Role(SemanticRole.ListBoxOption).TestId("current");
        Node item = UI.Text("C").Role(SemanticRole.ListItem).TestId("item");
        JsonElement root = Serialize(() => UI.Column(
            UI.Column(UI.Text("A").Role(SemanticRole.ListBoxOption), current)
                .Role(SemanticRole.ListBox).Semantics(s => s.ActiveDescendant(current)).TestId("listbox"),
            UI.Column(item).Role(SemanticRole.List).Semantics(s => s.ActiveDescendant(item)).TestId("list")));

        string? active = Attr(ByTestId(root, "listbox"), "aria-activedescendant");
        Assert.IsNotNull(active);
        Assert.AreEqual(active, Attr(ByTestId(root, "current"), "id"));
        Assert.IsNull(Attr(ByTestId(root, "list"), "aria-activedescendant"));
        Assert.IsNull(Attr(ByTestId(root, "item"), "id"));
    }

    [TestMethod]
    public void PutsNavigationItemsInTheirListBoxTreeOrTabListAndASwitchSaysItsStateOnce()
    {
        NavigationEntry[] flat = [FluentUI.NavigationViewItem("home", "Home"), FluentUI.NavigationViewItem("music", "Music")];
        NavigationEntry[] nested = [FluentUI.NavigationViewItem("docs", "Docs", children: [FluentUI.NavigationViewItem("intro", "Intro")]),
            FluentUI.NavigationViewItem("blog", "Blog")];

        JsonElement left = Serialize(() => FluentUI.NavigationView(() => "home", _ => { }, flat, () => UI.Text("Page"),
            paneMode: NavigationPaneMode.Left), new Size(1200, 600));
        AssertItemsIn(left, "listbox", "option", ["Home", "Music"]);

        JsonElement tree = Serialize(() => FluentUI.NavigationView(() => "blog", _ => { }, nested, () => UI.Text("Page"),
            paneMode: NavigationPaneMode.Left), new Size(1200, 600));
        AssertItemsIn(tree, "tree", "treeitem", ["Docs", "Blog"]);

        JsonElement top = Serialize(() => FluentUI.NavigationView(() => "home", _ => { }, flat, () => UI.Text("Page"),
            paneMode: NavigationPaneMode.Top), new Size(1200, 600));
        AssertItemsIn(top, "tablist", "tab", ["Home", "Music"]);

        // The switch is the element the call returns, named by its header; its "On" is its checked state, not said again.
        JsonElement root = Serialize(() => FluentUI.ToggleSwitch("Wi-Fi", () => true, _ => { }).TestId("wifi"));
        JsonElement wifi = ByTestId(root, "wifi");
        Assert.AreEqual("switch", Attr(wifi, "role"));
        Assert.AreEqual("true", Attr(wifi, "aria-checked"));
        Assert.AreEqual("Wi-Fi", Attr(wifi, "aria-label") ?? wifi.GetProperty("text").GetString());
        Assert.IsNull(Attr(wifi, "aria-description"));
        Assert.IsFalse(Collect(wifi).Skip(1).Any(e => e.TryGetProperty("text", out JsonElement t) && t.GetString() == "On"), "On is not read as content");
    }

    [TestMethod]
    public void WritesAMenusHeaderAsTheNameOfAGroupInsideTheMenu()
    {
        // As the drawn menu describes it: a menu around a scroll view of its entries, among them a group named by its
        // header. ARIA's menu owns items, groups and separators, so the scroll view is generic, not a region.
        JsonElement root = Serialize(() => UI.Column(
            UI.ScrollView(UI.Column(
                UI.Text("Undo").Clickable(() => { }).Role(SemanticRole.MenuItem),
                UI.Column(
                        UI.Text("Cut").Clickable(() => { }).Role(SemanticRole.MenuItem),
                        UI.Text("Copy").Clickable(() => { }).Role(SemanticRole.MenuItem))
                    .Role(SemanticRole.Group).AccessibleName("Clipboard").TestId("clipboard")))
        ).Role(SemanticRole.Menu).TestId("menu"));

        JsonElement menu = ByTestId(root, "menu");
        Assert.AreEqual("menu", Attr(menu, "role"));
        JsonElement clipboard = ByTestId(root, "clipboard");
        Assert.AreEqual("group", Attr(clipboard, "role"));
        Assert.AreEqual("Clipboard", Attr(clipboard, "aria-label"));
        CollectionAssert.AreEqual(new[] { "menuitem", "menuitem" },
            clipboard.GetProperty("children").EnumerateArray().Select(e => Attr(e, "role")).ToArray());
        JsonElement[] between = [.. Collect(menu).Skip(1).TakeWhile(e => Attr(e, "data-testid") != "clipboard")
            .Where(e => Attr(e, "role") is not "menuitem")];
        Assert.IsTrue(between.All(e => Attr(e, "role") is null), "nothing but generic elements between the menu and its items and groups");
    }

    [TestMethod]
    public void MovesAPopupOutOfTheControlThatOpenedItWholeAndWritesAComboBoxValueOnce()
    {
        // A popup is the child of the element that opened it: a button's open menu follows the button, its groups and
        // items inside it (lifting only the items would leave the groups empty and the items outside the menu).
        JsonElement root = Serialize(() => UI.Column(
            UI.Row(
                    UI.Text("Edit"),
                    UI.Column(
                            UI.Column(
                                    UI.Text("Cut").Clickable(() => { }).Role(SemanticRole.MenuItem),
                                    UI.Text("Copy").Clickable(() => { }).Role(SemanticRole.MenuItem))
                                .Role(SemanticRole.Group).AccessibleName("Clipboard").TestId("clipboard"))
                        .Role(SemanticRole.Menu).TestId("menu"))
                .Clickable(() => { }).Role(SemanticRole.Button).Semantics(s => s.Expanded(true)).TestId("edit")));

        JsonElement edit = ByTestId(root, "edit");
        Assert.IsFalse(edit.TryGetProperty("children", out _), "nothing inside the button");
        JsonElement menu = ByTestId(root, "menu");
        JsonElement clipboard = ByTestId(menu, "clipboard");
        CollectionAssert.AreEqual(new[] { "Cut", "Copy" },
            clipboard.GetProperty("children").EnumerateArray().Select(e => e.GetProperty("text").GetString()).ToArray());
        Assert.AreEqual(2, Collect(root).Count(e => Attr(e, "role") == "menuitem"), "the items are the menu's only");

        // A select-only combo box writes its value as its content: the text it draws it with is not written again, and
        // its open popup follows it.
        JsonElement picker = Serialize(() => FluentUI.CalendarDatePicker(new DateOnly(2025, 3, 15)).AccessibleName("Date").TestId("date"));
        JsonElement date = ByTestId(picker, "date");
        Assert.AreEqual("combobox", Attr(date, "role"));
        Assert.AreEqual("Date", Attr(date, "aria-label"));
        Assert.IsFalse(date.TryGetProperty("children", out _), "the value is not written twice");
        Assert.AreEqual(1, Collect(picker).Count(e => e.TryGetProperty("text", out JsonElement t) && t.GetString()!.Contains("2025", StringComparison.Ordinal)));
    }

    // The items, in order, are the container's (through generic elements only), and nothing else of that role is.
    private static void AssertItemsIn(JsonElement root, string container, string item, string[] names)
    {
        JsonElement[] containers = [.. Collect(root).Where(e => Attr(e, "role") == container)];
        Assert.HasCount(1, containers, container);
        var inside = new List<string>();
        Items(containers[0], item, inside);
        CollectionAssert.AreEqual(names, inside.Take(names.Length).ToArray(), container);
        Assert.AreEqual(inside.Count, Collect(root).Count(e => (Attr(e, "role") ?? ImplicitRole(e)) == item), "every " + item + " is the " + container + "'s");
    }

    private static void Items(JsonElement element, string item, List<string> names)
    {
        if (!element.TryGetProperty("children", out JsonElement children))
            return;
        foreach (JsonElement child in children.EnumerateArray())
        {
            string? role = Attr(child, "role") ?? ImplicitRole(child);
            if (role == item)
                names.Add(Attr(child, "aria-label") ?? child.GetProperty("text").GetString()!);
            if (role is null || role == item || role == "group")
                Items(child, item, names);
        }
    }

    private static string? ImplicitRole(JsonElement element) => element.GetProperty("tag").GetString() == "button" ? "button" : null;

    private static readonly string[] s_letters = ["A", "B"];

    // A number box whose field (the spin button) is named.
    private static NumberBoxNode CountBox()
    {
        NumberBoxNode box = FluentUI.NumberBox(() => 4, _ => { });
        box.Field.AccessibleName("Count");
        return box;
    }

    // A native field placed by the node of the element with this test identifier.
    private static NativeFieldPlace Place(AccessibleElement root, string testId, int id, string tag, string inputType) =>
        Place(root, root.DescendantsAndSelf().First(e => e.TestId == testId), id, tag, inputType);

    private static NativeFieldPlace Place(AccessibleElement root, AccessibleElement element, int id, string tag, string inputType) =>
        new(id, element.Node, element.Bounds, tag, inputType);

    // A number box's field, the spin button (the number box itself is no element).
    private static AccessibleElement SpinButton(AccessibleElement root) =>
        root.DescendantsAndSelf().Single(e => e.Role == SemanticRole.SpinButton);

    private static JsonElement Serialize(Func<Node> content, Size? size = null,
        Func<AccessibleElement, IReadOnlyList<NativeFieldPlace>>? places = null)
    {
        var platform = new StubPlatform { Size = size };
        using AppSession session = App.Start(new TestApp(content), platform);
        session.OpenMainWindow();
        platform.Window!.Accessibility?.Tree.RequestActivation();
        platform.Window!.Events.OnFrame(TimeSpan.Zero);
        AccessibleElement root = platform.Window!.Accessibility!.Tree.ReadRoot()!;
        string json = WebAccessibility.SerializeTree(root, 0, 0, places?.Invoke(root));
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static JsonElement Serialize(Func<Node> content, Size size) => Serialize(content, size, null);

    private static JsonElement ByTestId(JsonElement root, string id) =>
        Collect(root).Single(e => Attr(e, "data-testid") == id);

    private static JsonElement Field(JsonElement root, int id) =>
        Collect(root).Single(e => e.TryGetProperty("field", out JsonElement f) && f.GetInt32() == id);

    private static JsonElement ByFieldTestId(JsonElement root, string id) =>
        Collect(root).Single(e => FieldAttr(e, "data-testid") == id);

    private static string? Attr(JsonElement element, string name) =>
        element.TryGetProperty("attrs", out JsonElement attrs) && attrs.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;

    private static string? FieldAttr(JsonElement element, string name) =>
        element.TryGetProperty("fieldAttrs", out JsonElement attrs) && attrs.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;

    private sealed class TestApp(Func<Node> content) : App
    {
        protected override Window MainWindow() => Window("Accessible Demo", content);
    }

    private static IEnumerable<JsonElement> Collect(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out JsonElement children))
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                foreach (JsonElement nested in Collect(child))
                    yield return nested;
            }
        }
    }

    private sealed class StubPlatform : IPlatform
    {
        public StubWindow? Window { get; private set; }
        public ITextSystem TextSystem { get; } = new TestTextSystem();
        public Size? Size { get; init; }

        public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events) =>
            Window = new StubWindow(Size ?? new Size(800, 600), events);

        public void Run(Action onReady) => onReady();
        public void Quit() { }
        public void Post(Action action) => action();
    }

    private sealed class StubWindow(Size size, IWindowEvents events) : IPlatformWindow
    {
        public StubAccessibility? Accessibility { get; private set; }
        public IWindowEvents Events => events;
        public Size Size => size;
        public float Scale => 1f;
        public PixelSize PixelSize => new((int)size.Width, (int)size.Height);
        public IPaintSink PaintSink { get; } = new RecordingPaintSink();
        public IRenderer Renderer => throw new NotSupportedException("The stub window paints into a sink.");
        public void RequestFrame() { }
        public IPlatformAccessibility? ConnectAccessibility(AccessibilityTree tree) => Accessibility = new StubAccessibility(tree);
        public void Close() => events.OnClosed();
        public void Dispose() { }
    }

    private sealed class StubAccessibility(AccessibilityTree tree) : IPlatformAccessibility
    {
        public AccessibilityTree Tree => tree;
        public void TreeChanged() { }
        public void Dispose() { }
    }
}
