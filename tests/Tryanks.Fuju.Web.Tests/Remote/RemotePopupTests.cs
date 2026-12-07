using System.Buffers.Binary;
using Fuju;
using Fuju.Platform;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>A served page's popups: placed where the page says their owners are, paced, shown, dismissed and closed.</summary>
[TestClass]
public sealed class RemotePopupTests
{
    [TestMethod]
    public void APopupAndItsSubmenuArePlacedWhereThePageSaysTheirOwnersAre()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect(400, 300);
        RemoteWindow window = connection.Windows.Single();
        Viewport(fixture, connection, window.Id, 5, 7, 400, 300, 800, 600);

        var menu = (RemotePopup)window.CreatePopup(new PopupRequest(new Rect(10, 20, 50, 10), new Size(100, 40)), new Events())!;
        PopupMessage created = PopupMessage.Read(channel.OfKind(RemoteProtocol.PopupCreate).Last());
        Assert.AreEqual((menu.Id, window.Id, 15f, 37f, 100f, 40f), (created.Id, created.Owner, created.Left, created.Top, created.Width, created.Height),
            "below its anchor, in the page's viewport");
        Assert.AreNotEqual(window.Id, menu.Id, "a popup's number is not a window's");
        Assert.AreEqual(new Size(100, 40), menu.Size, "known when Fuju reads it, before the page has laid the popup out");
        Assert.AreEqual(new Rect(10, 30, 100, 40), menu.Placement.Bounds, "in the owner's coordinates");

        var submenu = (RemotePopup)menu.CreatePopup(new PopupRequest(new Rect(0, 0, 100, 20), new Size(80, 30), PopupSide.Right), new Events())!;
        PopupMessage sub = PopupMessage.Read(channel.OfKind(RemoteProtocol.PopupCreate).Last());
        Assert.AreEqual((menu.Id, 115f, 37f), (sub.Owner, sub.Left, sub.Top), "beside the menu, where the application put it");
        Assert.AreEqual(created.ZIndex + 10, sub.ZIndex, "above the menu");

        // The page's own measure of the popup, once laid out, is the popup's.
        connection.Receive(PageMessages.Callback(Browser.Callbacks.Resize, [menu.Id, 100.5, 40, 201, 80, 2]));
        fixture.Platform.DrainPosted();
        Assert.AreEqual(new Size(100.5f, 40), menu.Size);
        Assert.AreEqual(2f, menu.Scale);

        // Closing the menu closes the submenu first.
        menu.Close();
        CollectionAssert.AreEqual(new[] { submenu.Id, menu.Id },
            channel.OfKind(RemoteProtocol.PopupDestroy).Select(m => BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1))).ToArray());
        Assert.IsTrue(submenu.IsClosed);
        Assert.IsEmpty(connection.Popups);
    }

    [TestMethod]
    public void APopupOfASecondaryWindowIsPlacedOverThatWindow()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect(800, 600);
        var secondary = (RemoteWindow)connection.CreateWindow(new WindowOptions { Title = "Second", Size = new Size(200, 100) }, new Events());

        // Before the page has said where it is: in the middle of the viewport, as the page puts it.
        var early = (RemotePopup)secondary.CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(20, 20)), new Events())!;
        PopupMessage first = PopupMessage.Read(channel.OfKind(RemoteProtocol.PopupCreate).Last());
        Assert.AreEqual((300f, 260f), (first.Left, first.Top));
        early.Close();

        Viewport(fixture, connection, secondary.Id, 100, 50, 200, 100, 800, 600);
        secondary.CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(20, 20)), new Events());
        PopupMessage placed = PopupMessage.Read(channel.OfKind(RemoteProtocol.PopupCreate).Last());
        Assert.AreEqual((secondary.Id, 100f, 60f), (placed.Owner, placed.Left, placed.Top));
        Assert.IsGreaterThan(1000 + 10 - 1, placed.ZIndex, "above the secondary window");

        secondary.Close();
        Assert.IsEmpty(connection.Popups, "a window's popups close with it");
    }

    [TestMethod]
    public void APopupPaintsOneFrameAtATimeAndIsShownAfterItsFirst()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        var events = new Events();
        var popup = (RemotePopup)connection.Windows.Single().CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(50, 50)), events)!;
        int Requests() => channel.OfKind(RemoteProtocol.RequestFrame).Count(m => BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)) == popup.Id);

        popup.RequestFrame();
        popup.RequestFrame();
        popup.RequestFrameAfter(TimeSpan.FromMilliseconds(100));
        Assert.AreEqual(1, Requests(), "one request until the page answers");
        Assert.AreEqual(0, channel.Count(RemoteProtocol.PopupShow));

        fixture.Frame(connection, popup.Id);
        Assert.AreEqual(1, events.Frames);
        Assert.AreEqual(1, channel.Count(RemoteProtocol.PopupShow), "shown once its first frame has gone");
        popup.RequestFrame();
        Assert.AreEqual(2, Requests());
        fixture.Frame(connection, popup.Id);
        Assert.AreEqual(1, channel.Count(RemoteProtocol.PopupShow), "shown once");

        // A frame the page could not apply is painted again from nothing.
        connection.Receive([RemoteProtocol.FrameRefused, .. BitConverter.GetBytes(popup.Id)]);
        fixture.Platform.DrainPosted();
        Assert.AreEqual(1, events.Resets);
    }

    [TestMethod]
    public void AClickElsewhereAndAResizedWindowAskThePopupToClose()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel _, RemotePlatform connection) = fixture.Connect();
        RemoteWindow window = connection.Windows.Single();
        var events = new Events();
        var popup = (RemotePopup)window.CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(50, 50)), events)!;

        connection.Receive(PageMessages.Callback(Browser.Callbacks.CloseRequested, [popup.Id]));
        fixture.Platform.DrainPosted();
        Assert.AreEqual(1, events.CloseRequests, "the page's light dismiss");

        connection.Receive(PageMessages.Callback(Browser.Callbacks.Resize, [window.Id, 500, 300, 500, 300, 1]));
        fixture.Platform.DrainPosted();
        Assert.AreEqual(2, events.CloseRequests, "its window's size changed");

        popup.Close();
        Assert.AreEqual(1, events.Closed);
        connection.Receive(PageMessages.Callback(Browser.Callbacks.CloseRequested, [popup.Id]));
        connection.Receive(PageMessages.Frame(popup.Id));
        fixture.Platform.DrainPosted();
        Assert.IsFalse(connection.HasEnded, "a message for a popup already closed is dropped");
        Assert.AreEqual(2, events.CloseRequests);
    }

    [TestMethod]
    public void APopupsTextInputIsTheWindowsUntilItEnds()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect(400, 300);
        RemoteWindow window = connection.Windows.Single();
        Viewport(fixture, connection, window.Id, 0, 0, 400, 300, 400, 300);
        var popup = (RemotePopup)window.CreatePopup(new PopupRequest(new Rect(10, 20, 50, 10), new Size(100, 40)), new Events())!;
        (int Window, bool Active, float X, float Y) Last()
        {
            byte[] m = channel.OfKind(RemoteProtocol.TextInput).Last();
            return (BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)), m[5] != 0,
                BinaryPrimitives.ReadSingleLittleEndian(m.AsSpan(7)), BinaryPrimitives.ReadSingleLittleEndian(m.AsSpan(11)));
        }

        var own = new TextInputState(true, new Rect(1, 2, 1, 10), default);
        window.SetTextInput(own);
        popup.SetTextInput(new TextInputState(true, new Rect(5, 6, 1, 10), default));
        Assert.AreEqual((window.Id, true, 15f, 36f), Last(), "the window's hidden input, its caret moved by the popup's place");

        int sent = channel.Count(RemoteProtocol.TextInput);
        window.SetTextInput(TextInputState.Inactive);
        Assert.AreEqual(sent, channel.Count(RemoteProtocol.TextInput), "the window's own is kept while the popup's is applied");

        popup.Close();
        Assert.AreEqual((window.Id, false, 0f, 0f), Last(), "the window's own, kept, once the popup is gone");
    }

    [TestMethod]
    public void AFieldInAPopupIsANativeFieldPlacedByThePopupWhoseKeysGoToItsWindow()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        RemoteWindow window = connection.Windows.Single();
        var menu = (RemotePopup)window.CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(100, 40)), new Events())!;
        var flyout = (RemotePopup)menu.CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(100, 40)), new Events())!;

        var client = new FieldClient();
        using IPlatformNativeTextField? field = ((IPlatformNativeTextFields)flyout).CreateTextField(client);
        Assert.IsNotNull(field);
        byte[] create = channel.OfKind(RemoteProtocol.FieldCreate).Single();
        int id = BinaryPrimitives.ReadInt32LittleEndian(create.AsSpan(1));
        Assert.AreEqual((flyout.Id, window.Id), (BinaryPrimitives.ReadInt32LittleEndian(create.AsSpan(5)), BinaryPrimitives.ReadInt32LittleEndian(create.AsSpan(9))),
            "placed by the flyout's frames, its keys and its mirror the window's");

        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [id, 0, 0, 0, 1, 1, 0], "a"));
        fixture.Platform.DrainPosted();
        Assert.AreEqual("a", client.Text);

        flyout.Close();
        Assert.IsNull(((IPlatformNativeTextFields)flyout).CreateTextField(client), "a closed popup makes no field");
    }

    [TestMethod]
    public void ThePopupsOfTwoPagesAreTheirOwn()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel _, RemotePlatform first) = fixture.Connect();
        (MemoryChannel _, RemotePlatform second) = fixture.Connect();
        var a = new Events();
        var b = new Events();
        var popupA = (RemotePopup)first.Windows.Single().CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(50, 50)), a)!;
        var popupB = (RemotePopup)second.Windows.Single().CreatePopup(new PopupRequest(new Rect(0, 0, 10, 10), new Size(50, 50)), b)!;
        Assert.AreEqual(popupA.Id, popupB.Id, "each page numbers its own surfaces");

        second.Receive(PageMessages.Callback(Browser.Callbacks.CloseRequested, [popupB.Id]));
        fixture.Platform.DrainPosted();
        Assert.AreEqual((0, 1), (a.CloseRequests, b.CloseRequests));

        second.Disconnected();
        fixture.Platform.DrainPosted();
        Assert.IsTrue(popupB.IsClosed, "a page that leaves closes its popups");
        Assert.IsFalse(popupA.IsClosed);
    }

    [TestMethod]
    public void AMalformedWindowViewportEndsTheConnection()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        byte[] message = ViewportMessage(1, 0, 0, 10, 10, double.NaN, 10);
        connection.Receive(message);
        fixture.Platform.DrainPosted();
        Assert.IsTrue(connection.HasEnded);
        Assert.AreEqual(1, channel.Count(RemoteProtocol.Bye));
        Assert.ThrowsExactly<RemoteProtocolException>(() => RemotePlatform.ReadWindowViewport(message[..^1]));
    }

    [TestMethod]
    public void ThePagesScriptNumbersThePopupAndMirrorMessagesAsTheApplicationDoes()
    {
        string script = File.ReadAllText(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/js/fuju_remote.js"));
        (string Name, int Value)[] expected =
        [
            ("POPUP_CREATE", RemoteProtocol.PopupCreate), ("POPUP_MOVE", RemoteProtocol.PopupMove), ("POPUP_SHOW", RemoteProtocol.PopupShow),
            ("POPUP_DESTROY", RemoteProtocol.PopupDestroy), ("A11Y_SYNC", RemoteProtocol.AccessibilitySync),
            ("A11Y_DESTROY", RemoteProtocol.AccessibilityDestroy), ("WINDOW_VIEWPORT", RemoteProtocol.WindowViewport),
        ];
        foreach ((string name, int value) in expected)
        {
            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(script, $@"\b{name} = (\d+)\b");
            Assert.IsTrue(match.Success, $"fuju_remote.js has no {name}");
            Assert.AreEqual(value, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), name);
            Assert.IsTrue(value is >= 30 and <= 39, name + " is outside the kinds kept for popups and the mirror");
        }
    }

    private static void Viewport(RemoteFixture fixture, RemotePlatform connection, int window, double left, double top, double width, double height,
        double viewportWidth, double viewportHeight)
    {
        connection.Receive(ViewportMessage(window, left, top, width, height, viewportWidth, viewportHeight));
        fixture.Platform.DrainPosted();
    }

    private static byte[] ViewportMessage(int window, params double[] numbers)
    {
        var m = new byte[1 + 4 + 6 * 8];
        m[0] = RemoteProtocol.WindowViewport;
        BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(1), window);
        for (int i = 0; i < 6; i++)
            BinaryPrimitives.WriteDoubleLittleEndian(m.AsSpan(5 + i * 8), numbers[i]);
        return m;
    }

    private readonly record struct PopupMessage(int Id, int Owner, float Left, float Top, float Width, float Height, int ZIndex)
    {
        public static PopupMessage Read(byte[] m) => new(
            BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)), BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(5)),
            BinaryPrimitives.ReadSingleLittleEndian(m.AsSpan(9)), BinaryPrimitives.ReadSingleLittleEndian(m.AsSpan(13)),
            BinaryPrimitives.ReadSingleLittleEndian(m.AsSpan(17)), BinaryPrimitives.ReadSingleLittleEndian(m.AsSpan(21)),
            BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(25)));
    }

    /// <summary>What Fuju hears of a surface, counted.</summary>
    private sealed class FieldClient : INativeTextFieldClient
    {
        public string Text { get; private set; } = "";

        public void OnTextReplaced(int start, int length, ReadOnlySpan<char> text) =>
            Text = string.Concat(Text.AsSpan(0, start), text, Text.AsSpan(start + length));

        public void OnSelectionChanged(int anchor, int caret)
        {
        }

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnCompositionChanged(bool composing)
        {
        }
    }

    private sealed class Events : IWindowEvents
    {
        public int Frames { get; private set; }

        public int Resets { get; private set; }

        public int CloseRequests { get; private set; }

        public int Closed { get; private set; }

        public void OnFrame(TimeSpan timestamp) => Frames++;

        public void OnResize(Size size, float scale)
        {
        }

        public void OnPointer(in PointerEvent pointerEvent)
        {
        }

        public void OnScroll(in ScrollEvent scrollEvent)
        {
        }

        public void OnFocusChanged(bool focused)
        {
        }

        public void OnRendererReset() => Resets++;

        public void OnCloseRequested() => CloseRequests++;

        public void OnClosed() => Closed++;
    }
}
