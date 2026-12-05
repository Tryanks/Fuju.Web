using System.Text.Json;
using Fuju;
using Fuju.Accessibility;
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
        Assert.AreEqual("region", rootEl.GetProperty("role").GetString());
        Assert.AreEqual("Accessible Demo", rootEl.GetProperty("name").GetString());

        List<JsonElement> all = Collect(rootEl).ToList();
        Assert.IsTrue(all.Any(e => e.TryGetProperty("tag", out JsonElement t) && t.GetString() == "h1" && e.GetProperty("role").GetString() == "heading"));
        Assert.IsTrue(all.Any(e =>
            e.TryGetProperty("role", out JsonElement r) && r.GetString() == "button" &&
            e.TryGetProperty("focused", out JsonElement f) && f.GetBoolean() &&
            e.TryGetProperty("clickable", out JsonElement c) && c.GetBoolean()));
        Assert.IsTrue(all.Any(e =>
            e.TryGetProperty("role", out JsonElement r) && r.GetString() == "checkbox" &&
            e.TryGetProperty("checked", out JsonElement c) && c.GetString() == "true"));
    }

    [TestMethod]
    public void SerializesBoundsRelativeToParentElement()
    {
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
        AccessibleElement button = root.DescendantsAndSelf().First(e => e.Role == SemanticRole.Button);
        Assert.AreEqual(40f, button.Bounds.X);
        Assert.AreEqual(30f, button.Bounds.Y);

        using JsonDocument doc = JsonDocument.Parse(WebAccessibility.SerializeTree(root, 0));
        JsonElement groupEl = Collect(doc.RootElement).First(e => e.TryGetProperty("role", out JsonElement r) && r.GetString() == "group");
        JsonElement buttonEl = Collect(groupEl).First(e => e.TryGetProperty("role", out JsonElement r) && r.GetString() == "button");
        Assert.AreEqual(group.Bounds.X, groupEl.GetProperty("bounds")[0].GetDouble(), 0.05);
        Assert.AreEqual(group.Bounds.Y, groupEl.GetProperty("bounds")[1].GetDouble(), 0.05);
        Assert.AreEqual(16, buttonEl.GetProperty("bounds")[0].GetDouble(), 0.05);
        Assert.AreEqual(10, buttonEl.GetProperty("bounds")[1].GetDouble(), 0.05);
    }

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

        public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events) =>
            Window = new StubWindow(options.Size, events);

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
