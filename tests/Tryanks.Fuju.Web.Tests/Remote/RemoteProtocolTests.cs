using System.Buffers.Binary;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>The messages between a served page and the application: read as written, and refused when malformed.</summary>
[TestClass]
public sealed class RemoteProtocolTests
{
    [TestMethod]
    public void AHelloAndACallbackReadAsThePageWritesThem()
    {
        PageHello hello = PageMessageReader.ReadHello(PageMessages.Hello(800, 600, 2));
        Assert.AreEqual(RemoteProtocol.Version, hello.Version);
        Assert.AreEqual(800, hello.CssWidth);
        Assert.AreEqual(1200, hello.PixelHeight);
        Assert.AreEqual(2, hello.Ratio);

        PageCallback? key = PageMessageReader.ReadCallback(PageMessages.Callback(Browser.Callbacks.Key, [1, 0, 0, 0, 0, 0], "KeyA", "a"));
        Assert.IsNotNull(key);
        Assert.AreEqual(Browser.Callbacks.Key, key.Slot);
        CollectionAssert.AreEqual(new[] { "KeyA", "a" }, key.Strings);

        Assert.IsNull(PageMessageReader.ReadCallback(PageMessages.Callback(Browser.Callbacks.Clipboard, [1])),
            "a callback the application does not act on in this version is read and dropped");
    }

    [TestMethod]
    public void MalformedMessagesAreRefused()
    {
        byte[] pointer = PageMessages.Click(1, 10, 10, global::Fuju.Platform.PointerEventKind.Down);
        byte[] nan = (byte[])pointer.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(nan.AsSpan(3 + 6 * 8), double.NaN);
        byte[] longString = PageMessages.Callback(Browser.Callbacks.Key, [1, 0, 0, 0, 0, 0], "KeyA", "a");
        BinaryPrimitives.WriteInt32LittleEndian(longString.AsSpan(3 + 6 * 8 + 1), RemoteProtocol.MaxPageString + 1);

        byte[][] malformed =
        [
            [],
            pointer[..^1],
            [.. pointer, 0],
            nan,
            longString,
            PageMessages.Callback(Browser.Callbacks.Pointer, [1, 2, 3]),
            PageMessages.Callback(Browser.Callbacks.Resize, [1, 2e9, 0, 0, 0, 1]),
            PageMessages.Hello(800, 600)[..^1],
            PageMessages.Hello(800, 600, locale: ""),
            PageMessages.Hello(-1, 600),
            PageMessages.Hello(800, 600, locale: "en-US,16,en"),
            PageMessages.Hello(800, 600, locale: new string('x', 2049)),
            new byte[RemoteProtocol.MaxPageMessage + 1],
        ];
        foreach (byte[] message in malformed)
        {
            Assert.ThrowsExactly<RemoteProtocolException>(() =>
            {
                switch (PageMessageReader.Kind(message))
                {
                    case RemoteProtocol.Hello:
                        PageMessageReader.ReadHello(message);
                        break;
                    default:
                        PageMessageReader.ReadCallback(message);
                        break;
                }
            }, $"{message.Length} bytes");
        }
    }

    [TestMethod]
    public void AMalformedMessageEndsItsConnectionAndClosesItsWindowWithoutThrowing()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        Assert.HasCount(1, connection.Windows);

        connection.Receive([RemoteProtocol.Callback, 0xFF]);
        connection.Receive(PageMessages.Frame(1)); // after the failure: never read
        fixture.Platform.DrainPosted();

        Assert.IsTrue(connection.HasEnded);
        Assert.IsTrue(channel.Closed);
        Assert.AreEqual(1, channel.Count(RemoteProtocol.Bye), "the page is told why");
        Assert.IsEmpty(fixture.Host.Connections);
        Assert.IsFalse(fixture.Platform.Windows[0].IsClosed, "the application's own window stays");
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AHelloOfAnotherVersionIsAnsweredWithByeAndOpensNoWindow(bool cachedPage)
    {
        using var fixture = new RemoteFixture();
        var channel = new MemoryChannel();
        RemotePlatform connection = fixture.Host.Connect(channel);
        connection.Receive(cachedPage
            ? PageMessages.Hello(400, 300, version: 2, locale: "")
            : PageMessages.Hello(400, 300, version: RemoteProtocol.Version + 1));
        fixture.Platform.DrainPosted();

        Assert.IsEmpty(connection.Windows);
        Assert.AreEqual(1, channel.Count(RemoteProtocol.Bye));
        Assert.AreEqual(0, channel.Count(RemoteProtocol.Welcome));
        Assert.IsTrue(channel.Closed);
    }

    [TestMethod]
    public void ThePagesScriptNumbersTheMessagesAsTheApplicationDoes()
    {
        string script = File.ReadAllText(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/js/fuju_remote.js"));
        (string Name, int Value)[] expected =
        [
            ("VERSION", RemoteProtocol.Version),
            ("WELCOME", RemoteProtocol.Welcome), ("WINDOW_CREATE", RemoteProtocol.WindowCreate),
            ("WINDOW_DESTROY", RemoteProtocol.WindowDestroy), ("REQUEST_FRAME", RemoteProtocol.RequestFrame),
            ("FRAME", RemoteProtocol.Frame), ("BITMAP", RemoteProtocol.Bitmap), ("TITLE", RemoteProtocol.Title),
            ("CURSOR", RemoteProtocol.Cursor), ("TEXT_INPUT", RemoteProtocol.TextInput), ("FONT", RemoteProtocol.Font),
            ("BYE", RemoteProtocol.Bye), ("LOG", RemoteProtocol.Log),
            ("FRAME_HEADER", RemoteProtocol.FrameHeader), ("BITMAP_HEADER", RemoteProtocol.BitmapHeader),
            ("HELLO", RemoteProtocol.Hello), ("CALLBACK", RemoteProtocol.Callback), ("FRAME_REFUSED", RemoteProtocol.FrameRefused),
            ("LOCALE", RemoteProtocol.Locale), ("MAX_STRING", RemoteProtocol.MaxPageString),
            ("FIELD_CREATE", RemoteProtocol.FieldCreate), ("FIELD_UPDATE", RemoteProtocol.FieldUpdate), ("FIELD_TEXT", RemoteProtocol.FieldText),
            ("FIELD_SELECTION", RemoteProtocol.FieldSelection), ("FIELD_FOCUS", RemoteProtocol.FieldFocus), ("FIELD_DESTROY", RemoteProtocol.FieldDestroy),
            ("SYNC", RemoteProtocol.Sync), ("SYNCED", RemoteProtocol.Synced),
            ("POPUP_CREATE", RemoteProtocol.PopupCreate), ("POPUP_MOVE", RemoteProtocol.PopupMove), ("POPUP_SHOW", RemoteProtocol.PopupShow),
            ("POPUP_DESTROY", RemoteProtocol.PopupDestroy), ("A11Y_SYNC", RemoteProtocol.AccessibilitySync),
            ("A11Y_DESTROY", RemoteProtocol.AccessibilityDestroy), ("WINDOW_VIEWPORT", RemoteProtocol.WindowViewport),
            ("CLIPBOARD_WRITE", RemoteProtocol.ClipboardWrite), ("CLIPBOARD_READ", RemoteProtocol.ClipboardRead), ("OPEN_URI", RemoteProtocol.OpenUri),
            ("FILE_PICK", RemoteProtocol.FilePick), ("FILE_CANCEL", RemoteProtocol.FileCancel), ("FILE_OPEN_READ", RemoteProtocol.FileOpenRead),
            ("FILE_READ", RemoteProtocol.FileRead), ("FILE_RELEASE", RemoteProtocol.FileRelease), ("FILE_OPEN_WRITE", RemoteProtocol.FileOpenWrite),
            ("FILE_WRITE", RemoteProtocol.FileWrite), ("FILE_CLOSE", RemoteProtocol.FileClose), ("FOLDER_LIST", RemoteProtocol.FolderList),
            ("FOLDER_CREATE_FILE", RemoteProtocol.FolderCreateFile), ("DOWNLOAD_OPEN", RemoteProtocol.DownloadOpen),
            ("ENABLE_DROP", RemoteProtocol.EnableDrop), ("READ_DROP", RemoteProtocol.ReadDrop), ("DROP_EFFECT", RemoteProtocol.DropEffect),
            ("CLIPBOARD_ANSWER", RemoteProtocol.ClipboardAnswer), ("FILE_ANSWER", RemoteProtocol.FileAnswer), ("FILE_DATA", RemoteProtocol.FileData),
            ("URI_ANSWER", RemoteProtocol.UriAnswer), ("PAGE_FEATURES", RemoteProtocol.PageFeatures),
        ];
        foreach ((string name, int value) in expected)
        {
            System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(script, $@"\b{name} = (\d+)\b");
            Assert.IsTrue(match.Success, $"fuju_remote.js has no {name}");
            Assert.AreEqual(value, int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), name);
        }
    }

    [TestMethod]
    public void TheHandshakeAcceptsAKeyAsRfc6455Does()
    {
        // RFC 6455, section 1.3.
        Assert.AreEqual("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", WebSocketHandshake.Accept("dGhlIHNhbXBsZSBub25jZQ=="));
    }
}
