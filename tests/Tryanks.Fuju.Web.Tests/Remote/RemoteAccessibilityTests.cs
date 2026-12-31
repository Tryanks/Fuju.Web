using System.Buffers.Binary;
using System.Text.Json;
using Fuju;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>A served page's accessibility mirror: the window's tree goes to the page, and the page's actions come back.</summary>
[TestClass]
public sealed class RemoteAccessibilityTests
{
    [TestMethod]
    public void TheWindowsTreeGoesToThePageWhenItChangesAndAnActionOnAMirrorElementReachesFuju()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        fixture.Frame(connection);

        JsonElement tree = LastTree(channel, out int window);
        Assert.AreEqual(connection.Windows.Single().Id, window);
        JsonElement count = Find(tree, "count=0") ?? throw new AssertFailedException("the text is not in the mirror: " + tree);
        Assert.IsTrue(count.TryGetProperty("click", out JsonElement click) && click.GetBoolean(), "the text acts on a click");

        // A screen reader's click on the mirror element: the Accessibility callback, as the page's core sends it.
        connection.Receive(PageMessages.Callback(Browser.Callbacks.Accessibility,
            [window, count.GetProperty("lo").GetDouble(), count.GetProperty("hi").GetDouble(), 0, 0]));
        fixture.Platform.DrainPosted();
        Assert.AreEqual(1, fixture.App.Count.Value);

        fixture.Frame(connection);
        Assert.IsNotNull(Find(LastTree(channel, out _), "count=1"), "the change reaches the page");
        int syncs = channel.Count(RemoteProtocol.AccessibilitySync);
        fixture.Frame(connection);
        Assert.AreEqual(syncs, channel.Count(RemoteProtocol.AccessibilitySync), "nothing is sent when nothing changed");
    }

    [TestMethod]
    public void AMirrorIsKeptForEveryPageAndSaysNothingOfAnAssistiveTechnology()
    {
        AppWindow? shown = null;
        using var fixture = new RemoteFixture(content: () =>
        {
            shown = AppWindow.Current;
            return UI.Text("shown");
        });
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        fixture.Frame(connection);
        Assert.AreNotEqual(0, channel.Count(RemoteProtocol.AccessibilitySync));
        Assert.IsFalse(shown!.HasAssistiveTechnology);
    }

    private static JsonElement LastTree(MemoryChannel channel, out int window)
    {
        byte[] m = channel.OfKind(RemoteProtocol.AccessibilitySync).LastOrDefault() ?? throw new AssertFailedException("no tree was sent");
        window = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1));
        int units = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(9));
        Assert.AreEqual(13 + units * 2, m.Length);
        return JsonDocument.Parse(System.Text.Encoding.Unicode.GetString(m, 13, units * 2)).RootElement;
    }

    private static JsonElement? Find(JsonElement node, string text)
    {
        if ((node.TryGetProperty("text", out JsonElement t) && t.GetString() == text) ||
            (node.TryGetProperty("attrs", out JsonElement attrs) && attrs.TryGetProperty("aria-label", out JsonElement l) && l.GetString() == text))
            return node;
        if (node.TryGetProperty("children", out JsonElement children))
        {
            foreach (JsonElement child in children.EnumerateArray())
            {
                if (Find(child, text) is { } found)
                    return found;
            }
        }

        return null;
    }
}
