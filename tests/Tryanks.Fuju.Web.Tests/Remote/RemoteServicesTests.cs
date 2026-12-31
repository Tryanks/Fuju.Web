using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Fuju;
using Fuju.Platform;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>
/// What a page does for the application (<see cref="RemoteServices"/>): files in chunks with backpressure, a transfer
/// cut by a dropped connection; and the application's lifetime with pages connected: quitting, a silent page, the server
/// disposed.
/// </summary>
[TestClass]
public sealed class RemoteServicesTests
{
    [TestMethod]
    public void ClipboardFormatsAndAvailabilityAreReadFromTheRightPageRequest()
    {
        using var fixture = new RemoteFixture();
        (LockedChannel channel, RemotePlatform connection) = Connect(fixture);
        IClipboard clipboard = connection.Clipboard!;
        Task<string?> html = clipboard.GetFormatAsync("Text/HTML; charset=utf-8").AsTask();
        Task<string?> plain = clipboard.GetTextAsync().AsTask();
        Task<bool> offered = clipboard.HasFormatAsync("text/html").AsTask();
        List<byte[]> reads = channel.Of(RemoteProtocol.ClipboardRead);
        Assert.HasCount(3, reads);
        Assert.AreEqual((1, 0, 3), ((int)reads[0][5], (int)reads[1][5], (int)reads[2][5]));
        void Answer(int index, string value)
        {
            var message = new byte[RemoteProtocol.ClipboardAnswerHeader + value.Length * 2];
            message[0] = RemoteProtocol.ClipboardAnswer;
            message[1] = message[2] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(4), Request(reads[index]));
            Encoding.Unicode.GetBytes(value).CopyTo(message, RemoteProtocol.ClipboardAnswerHeader);
            connection.Receive(message);
        }

        Answer(2, "1");
        Answer(0, "<b>é</b>");
        Answer(1, "é");
        Assert.IsTrue(Await(fixture, offered));
        Assert.AreEqual("<b>é</b>", Await(fixture, html));
        Assert.AreEqual("é", Await(fixture, plain));
        Assert.IsNull(Await(fixture, clipboard.GetFormatAsync("application/json").AsTask()));
        Assert.HasCount(3, channel.Of(RemoteProtocol.ClipboardRead));
    }

    [TestMethod]
    public void APageKeepsDroppedFilesForTheHandlerAndSendsTheirNamesOnlyOnRequest()
    {
        var received = new List<StorageItem>(); // Held: the page lets go of a file whose item is not.
        using var fixture = new RemoteFixture(content: () => UI.Column(UI.Stack().Width(100).Height(100)
            .DropTarget(DragEffects.Copy, DataFormat.Files)
            .OnDrop(async e =>
            {
                var read = e.Data.GetFilesAsync();
                var again = e.Data.GetFilesAsync();
                StorageItem[]? items = await read;
                Assert.AreSame(items, await again);
                received.Add(items!.Single());
            })));
        (LockedChannel channel, RemotePlatform connection) = Connect(fixture);
        RemoteWindow window = connection.Windows.Single();
        fixture.Frame(connection, window.Id);
        Assert.AreEqual(window.Id, channel.LastRequest(RemoteProtocol.EnableDrop));

        void Drag(int phase, int sequence, int batch = 0, int x = 20)
        {
            connection.Receive(PageMessages.Callback(Browser.Callbacks.Drop, [window.Id, phase, x, 20, 1, 0, batch, sequence]));
            fixture.Platform.DrainPosted();
        }

        Drag(0, 1);
        Drag(1, 1);
        Assert.AreEqual((byte)DragEffects.Copy, channel.Of(RemoteProtocol.DropEffect)[^1][9]);
        Assert.IsEmpty(channel.Of(RemoteProtocol.ReadDrop));
        Drag(3, 1, 8);
        int request = channel.LastRequest(RemoteProtocol.ReadDrop);
        Assert.AreEqual(8, BinaryPrimitives.ReadInt32LittleEndian(channel.Of(RemoteProtocol.ReadDrop).Single().AsSpan(5)));

        // A second drag leaves the target before the first handler resumes. It needs no files.
        Drag(0, 2);
        Drag(1, 2, x: 300);
        Drag(3, 2, 9, x: 300);
        Assert.AreEqual((byte)DragEffects.None, channel.Of(RemoteProtocol.DropEffect)[^1][9]);
        Assert.AreEqual(9, channel.LastRequest(RemoteProtocol.FileRelease));
        Assert.HasCount(1, channel.Of(RemoteProtocol.ReadDrop));
        connection.Receive(PageAnswers.File(request, 0, 0, 0, "b10/名.txt"));
        Wait(fixture, () => channel.Of(RemoteProtocol.FileRelease).Count == 2);
        Assert.AreEqual("名.txt", received.Single().Name);
        Assert.AreEqual(8, channel.LastRequest(RemoteProtocol.FileRelease));
        Assert.IsEmpty(channel.Of(RemoteProtocol.FileOpenRead));
    }

    [TestMethod]
    public void AFilePastedInThePageIsReadThroughItAndLetGoWithItsItem()
    {
        using var fixture = new RemoteFixture();
        (LockedChannel channel, RemotePlatform connection) = Connect(fixture);
        IClipboard clipboard = connection.Clipboard!;
        Assert.IsTrue(clipboard.SupportsFiles);
        Task<StorageItem[]?> Paste(int status, string text = "")
        {
            Task<StorageItem[]?> files = clipboard.GetFilesAsync().AsTask();
            connection.Receive(PageAnswers.File(channel.LastRequest(RemoteProtocol.ClipboardFiles), status, 0, 0, text));
            return files;
        }

        Assert.IsNull(Await(fixture, Paste(1)), "a paste without files");
        PasteAndRead();
        Wait(fixture, () =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return channel.Of(RemoteProtocol.FileRelease).Exists(m => Request(m) == 12);
        });
        Assert.IsFalse(Await(fixture, clipboard.SetFilesAsync([]).AsTask()), "a browser writes no files");

        // The clipboard's image is a file the page makes for the request that says so.
        Task<byte[]?> image = clipboard.GetImageAsync().AsTask();
        Assert.AreEqual((0, 1), (channel.Of(RemoteProtocol.ClipboardFiles)[0][5], channel.Of(RemoteProtocol.ClipboardFiles)[^1][5]));
        connection.Receive(PageAnswers.File(channel.LastRequest(RemoteProtocol.ClipboardFiles), 1, 0, 0, ""));
        Assert.IsNull(Await(fixture, image));
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1];
        Task<bool> written = clipboard.SetImageAsync(png).AsTask();
        byte[] write = channel.Of(RemoteProtocol.ClipboardWriteImage).Single();
        CollectionAssert.AreEqual(png, write[5..]);
        var done = new byte[RemoteProtocol.ClipboardAnswerHeader];
        done[0] = RemoteProtocol.ClipboardAnswer;
        (done[1], done[2]) = (2, 1);
        write.AsSpan(1, 4).CopyTo(done.AsSpan(4));
        connection.Receive(done);
        Assert.IsTrue(Await(fixture, written));
        Assert.IsFalse(Await(fixture, clipboard.SetImageAsync(new byte[9]).AsTask()), "not a PNG");

        connection.Disconnected();
        fixture.Platform.DrainPosted();
        Assert.IsNull(Await(fixture, clipboard.GetFilesAsync().AsTask()));

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void PasteAndRead()
        {
            var file = (FileItem)Await(fixture, Paste(0, "b12/image.png"))!.Single();
            Assert.AreEqual("image.png", file.Name);
            _ = file.OpenReadAsync();
            Assert.AreEqual(12, BinaryPrimitives.ReadInt32LittleEndian(channel.Of(RemoteProtocol.FileOpenRead).Single().AsSpan(5)));
            Assert.IsEmpty(channel.Of(RemoteProtocol.FileRelease));
            connection.Receive(PageAnswers.File(channel.LastRequest(RemoteProtocol.FileOpenRead), status: 0, handle: 13, number: 0));
        }
    }

    [TestMethod]
    public void AFullScreenAreaPutsThePageInTheBrowsersFullScreenAndLeavesWithIt()
    {
        Signal<bool> presenting = null!; // The page's window's: each window builds the content anew.
        AppWindow? shown = null;
        using var fixture = new RemoteFixture(content: () =>
        {
            shown = AppWindow.Current;
            var own = presenting = new Signal<bool>(false);
            return UI.FullScreenArea(() => own.Value, v => own.Value = v, UI.Text("slide"));
        });
        (LockedChannel channel, RemotePlatform connection) = Connect(fixture);
        RemoteWindow window = connection.Windows.Single();
        void Report(WindowState state)
        {
            connection.Receive(PageMessages.Callback(Browser.Callbacks.State, [window.Id, (int)state]));
            fixture.Platform.DrainPosted();
        }

        fixture.Frame(connection, window.Id);
        presenting.Value = true;
        fixture.Platform.DrainPosted();
        fixture.Frame(connection, window.Id);
        byte[] asked = channel.Of(RemoteProtocol.WindowState).Single();
        Assert.AreEqual((window.Id, (byte)WindowState.FullScreen), (Request(asked), asked[5]));

        // The browser refuses: the content fills the window all the same.
        Report(WindowState.Normal);
        Assert.IsTrue(presenting.Value);

        // The browser is in full screen, and the person at it leaves with the browser's own Esc.
        Report(WindowState.FullScreen);
        Assert.AreEqual(WindowState.FullScreen, shown!.State);
        Report(WindowState.Normal);
        Assert.IsFalse(presenting.Value);
    }

    [TestMethod]
    public void FileBytesGoInChunksTheReceiverAsksForOrAcknowledgesAndACancelledChunkIsDropped()
    {
        using var fixture = new RemoteFixture();
        (LockedChannel channel, RemotePlatform connection) = Connect(fixture);
        RemoteFileItem file = PickOne(fixture, channel, connection, "f7/data.bin");

        // Reading: a snapshot of 300 000 bytes, asked for ReadAhead chunks at a time.
        Task<Stream> opening = file.OpenReadAsync();
        int open = channel.LastRequest(RemoteProtocol.FileOpenRead);
        connection.Receive(PageAnswers.File(open, status: 0, handle: 9, number: 300_000));
        using Stream stream = Await(fixture, opening);
        var buffer = new byte[100_000];
        Task<int> read = stream.ReadAsync(buffer).AsTask();
        List<byte[]> asked = channel.Of(RemoteProtocol.FileRead);
        Assert.HasCount(RemoteFiles.ReadAhead, asked, "the page is asked for a few chunks ahead, no more");
        int first = Request(asked[0]);
        Assert.AreEqual(9, BinaryPrimitives.ReadInt32LittleEndian(asked[0].AsSpan(5)));
        Assert.AreEqual(RemoteProtocol.FileChunk, BinaryPrimitives.ReadInt32LittleEndian(asked[0].AsSpan(17)));

        connection.Receive(PageAnswers.Data(first, Pattern(0, RemoteProtocol.FileChunk)));
        Assert.AreEqual(RemoteProtocol.FileChunk, Await(fixture, read));
        CollectionAssert.AreEqual(Pattern(0, RemoteProtocol.FileChunk), buffer[..RemoteProtocol.FileChunk]);
        Wait(fixture, () => channel.Of(RemoteProtocol.FileRead).Count == RemoteFiles.ReadAhead + 1);

        // A read the application stops waiting for: the page's late answer is dropped, and the connection stays.
        using var cancel = new CancellationTokenSource();
        stream.Position = 250_000;
        Task<int> abandoned = stream.ReadAsync(buffer, cancel.Token).AsTask();
        int late = channel.LastRequest(RemoteProtocol.FileRead);
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => Await(fixture, abandoned));
        connection.Receive(PageAnswers.Data(late, Pattern(250_000, 50_000)));
        connection.Receive(PageAnswers.Data(123_456, [1, 2, 3])); // never asked for
        fixture.Platform.DrainPosted();
        Assert.IsFalse(connection.HasEnded);

        // Writing: chunks go a few at a time; the next goes once the page has written the oldest.
        Task<Stream> openingWrite = file.OpenWriteAsync();
        connection.Receive(PageAnswers.File(channel.LastRequest(RemoteProtocol.FileOpenWrite), status: 0, handle: 11, number: 0));
        Stream writer = Await(fixture, openingWrite);
        Task write = writer.WriteAsync(new byte[RemoteFiles.WriteChunk * 6]).AsTask();
        Wait(fixture, () => channel.Of(RemoteProtocol.FileWrite).Count == RemoteFiles.WritesAhead);
        Thread.Sleep(50);
        Assert.HasCount(RemoteFiles.WritesAhead, channel.Of(RemoteProtocol.FileWrite), "no more on the way than the page acknowledged");
        connection.Receive(PageAnswers.File(Request(channel.Of(RemoteProtocol.FileWrite)[0]), 0, 0, 0));
        Wait(fixture, () => channel.Of(RemoteProtocol.FileWrite).Count == RemoteFiles.WritesAhead + 1);
        foreach (byte[] chunk in channel.Of(RemoteProtocol.FileWrite).Skip(1))
            connection.Receive(PageAnswers.File(Request(chunk), 0, 0, 0));
        Wait(fixture, () => channel.Of(RemoteProtocol.FileWrite).Count == 6);
        foreach (byte[] chunk in channel.Of(RemoteProtocol.FileWrite).Skip(RemoteFiles.WritesAhead + 1))
            connection.Receive(PageAnswers.File(Request(chunk), 0, 0, 0));
        Await(fixture, write);

        // The late answer was kept for the place it was asked for; reading elsewhere asks again. An answer larger than its
        // request ends the connection: a page cannot make the application hold more than it asked for.
        stream.Position = 2 * RemoteProtocol.FileChunk;
        Task<int> next = stream.ReadAsync(buffer).AsTask();
        connection.Receive(PageAnswers.Data(channel.LastRequest(RemoteProtocol.FileRead), new byte[RemoteProtocol.FileChunk + 1]));
        fixture.Platform.DrainPosted();
        Assert.IsTrue(connection.HasEnded);
        Assert.Throws<IOException>(() => Await(fixture, next));
    }

    [TestMethod]
    public void ADroppedConnectionFailsTheTransfersOnTheWayAndLater()
    {
        using var fixture = new RemoteFixture();
        (LockedChannel channel, RemotePlatform connection) = Connect(fixture);
        RemoteFileItem file = PickOne(fixture, channel, connection, "b3/photo.png");
        Task<Stream> opening = file.OpenReadAsync();
        connection.Receive(PageAnswers.File(channel.LastRequest(RemoteProtocol.FileOpenRead), status: 0, handle: 4, number: 1_000_000));
        using Stream stream = Await(fixture, opening);
        Task<int> read = stream.ReadAsync(new byte[1000]).AsTask();
        RemoteWindow window = connection.Windows.Single();
        Task<StorageItem[]?> pick = window.PickAsync(FilePickerRequest.Create(FilePickerKind.Open), CancellationToken.None);

        connection.Disconnected();
        fixture.Platform.DrainPosted();

        Assert.Throws<IOException>(() => Await(fixture, read));
        Assert.Throws<TaskCanceledException>(() => Await(fixture, pick));
        Assert.Throws<IOException>(() => Await(fixture, file.OpenReadAsync()));
        Assert.IsFalse(Await(fixture, connection.Clipboard!.SetTextAsync("x").AsTask()));
        Assert.AreEqual(0, connection.Services.PendingCount);
    }

    [TestMethod]
    public void QuittingTellsEveryPageTheApplicationEnded()
    {
        var fixture = new RemoteFixture();
        (MemoryChannel first, RemotePlatform one) = fixture.Connect();
        (MemoryChannel second, RemotePlatform two) = fixture.Connect();
        Assert.AreEqual(2, fixture.Host.ConnectionCount.Value);

        // What App.Run does once the loop ends: the session stops, closing every window, the pages' included.
        Assert.IsTrue(Await(fixture, fixture.App.Quit()));
        fixture.Dispose();

        foreach ((MemoryChannel channel, RemotePlatform connection) in new[] { (first, one), (second, two) })
        {
            Assert.IsTrue(connection.HasEnded);
            Assert.IsTrue(channel.Closed);
            Assert.AreEqual("The application has ended.", ByeReason(channel.OfKind(RemoteProtocol.Bye).Single()));
        }

        Assert.AreEqual(0, fixture.Host.ConnectionCount.Value);
    }

    [TestMethod]
    public void APageThatAnswersNoPingLosesItsWindow()
    {
        RemoteBrowserServer? server = null;
        string assets = RemoteBrowserServerTests.Assets();
        using var fixture = new RemoteFixture(app => server = RemoteBrowserServer.Start(app, null, assets, TimeSpan.FromMilliseconds(300)));
        using (server)
        {
            string host = $"127.0.0.1:{server!.Port}";
            (string head, NetworkStream stream) = Task.Run(() =>
                RemoteBrowserServerTests.RequestAsync(server.Port, "/socket?t=" + server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
            using (stream)
            {
                StringAssert.StartsWith(head, "HTTP/1.1 101");
                stream.Write(RemoteBrowserServerTests.ClientFrame(PageMessages.Hello(400, 300)));
                RemoteBrowserServerTests.Pump(fixture, () => server.Host.Connections.Count == 1);
                RemoteWindow window = server.Host.Connections[0].Windows.Single();

                // The page's computer went away: the connection stays open, and nothing answers the server's pings.
                RemoteBrowserServerTests.Pump(fixture, () => server.Host.Connections.Count == 0);
                Assert.IsTrue(window.IsClosed);
            }
        }
    }

    [TestMethod]
    public void DisposingTheServerTellsEachPageAndClosesItsWindow()
    {
        RemoteBrowserServer? server = null;
        string assets = RemoteBrowserServerTests.Assets();
        using var fixture = new RemoteFixture(app => server = RemoteBrowserServer.Start(app, null, assets));
        string host = $"127.0.0.1:{server!.Port}";
        (string head, NetworkStream stream) = Task.Run(() =>
            RemoteBrowserServerTests.RequestAsync(server.Port, "/socket?t=" + server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
        using (stream)
        {
            StringAssert.StartsWith(head, "HTTP/1.1 101");
            stream.Write(RemoteBrowserServerTests.ClientFrame(PageMessages.Hello(400, 300)));
            RemoteBrowserServerTests.Pump(fixture, () => server.Host.Connections.Count == 1);
            RemoteWindow window = server.Host.Connections[0].Windows.Single();

            server.Dispose();
            Assert.AreEqual("The application stopped serving this page.", ReadBye(stream));
            RemoteBrowserServerTests.Pump(fixture, () => window.IsClosed);
            Assert.AreEqual(0, server.ConnectionCount);
        }
    }

    [TestMethod]
    public void TheApplicationEndingTellsAPageWithAWindowAndOneThatHasNotSaidHello()
    {
        RemoteBrowserServer? server = null;
        string assets = RemoteBrowserServerTests.Assets();
        var fixture = new RemoteFixture(app => server = RemoteBrowserServer.Start(app, null, assets));
        string host = $"127.0.0.1:{server!.Port}";
        (string head, NetworkStream shown) = Task.Run(() =>
            RemoteBrowserServerTests.RequestAsync(server.Port, "/socket?t=" + server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
        StringAssert.StartsWith(head, "HTTP/1.1 101");
        (head, NetworkStream connecting) = Task.Run(() =>
            RemoteBrowserServerTests.RequestAsync(server.Port, "/socket?t=" + server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
        StringAssert.StartsWith(head, "HTTP/1.1 101");
        using (shown)
        using (connecting)
        {
            shown.Write(RemoteBrowserServerTests.ClientFrame(PageMessages.Hello(400, 300)));
            RemoteBrowserServerTests.Pump(fixture, () => server.Host.Connections.Count == 1 && server.ChannelCount == 2);
            RemoteWindow window = server.Host.Connections[0].Windows.Single();

            // The session stops as App.Run's does when the loop ends: App.Ending comes while the connections are open.
            fixture.Dispose();
            Assert.IsTrue(window.IsClosed);
            Assert.AreEqual(RemoteHost.EndedReason, ReadBye(shown));
            Assert.AreEqual(RemoteHost.EndedReason, ReadBye(connecting));
        }
    }

    [TestMethod]
    public void APageWhoseWindowTheApplicationClosesIsToldSoWithNoWindowOfTheApplicationOpen()
    {
        var windows = new List<AppWindow>();
        using var fixture = new RemoteFixture(content: () =>
        {
            windows.Add(AppWindow.Current);
            return UI.Text("shown");
        });
        fixture.Platform.BehavesAsMacOS = true;
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Platform.Windows[0].Close();
        fixture.Platform.DrainPosted();
        Assert.IsFalse(fixture.App.HasOpenWindows, "the application runs on without a window of its own");

        AppWindow page = windows.Last();
        Assert.IsTrue(Await(fixture, page.Close()));
        Assert.IsTrue(connection.HasEnded);
        Assert.AreEqual("The application closed this window.", ByeReason(channel.OfKind(RemoteProtocol.Bye).Single()));
    }

    internal static string? ReadBye(NetworkStream stream)
    {
        for (byte[]? message; (message = ReadServerMessage(stream)) is not null;)
        {
            if (message[0] == RemoteProtocol.Bye)
                return ByeReason(message);
        }

        return null;
    }

    // ---- The page's side ----

    private static (LockedChannel Channel, RemotePlatform Connection) Connect(RemoteFixture fixture)
    {
        var channel = new LockedChannel();
        RemotePlatform connection = fixture.Host.Connect(channel);
        connection.Receive(PageMessages.Hello(400, 300));
        connection.Receive(PageAnswers.Features(0));
        fixture.Platform.DrainPosted();
        return (channel, connection);
    }

    private static RemoteFileItem PickOne(RemoteFixture fixture, LockedChannel channel, RemotePlatform connection, string entry)
    {
        RemoteWindow window = connection.Windows.Single();
        Task<StorageItem[]?> pick = window.PickAsync(FilePickerRequest.Create(FilePickerKind.Open), CancellationToken.None);
        connection.Receive(PageAnswers.File(channel.LastRequest(RemoteProtocol.FilePick), status: 0, handle: 0, number: 0, entry));
        return (RemoteFileItem)Await(fixture, pick)!.Single();
    }

    private static int Request(byte[] message) => BinaryPrimitives.ReadInt32LittleEndian(message.AsSpan(1));

    private static byte[] Pattern(int start, int count) => [.. Enumerable.Range(start, count).Select(i => (byte)(i * 7))];

    private static string ByeReason(byte[] message)
    {
        int length = BinaryPrimitives.ReadUInt16LittleEndian(message.AsSpan(1));
        return Encoding.Unicode.GetString(message, 3, length * 2);
    }

    // Completions come from the connection's side; continuations awaiting on the UI thread run when it drains.
    private static T Await<T>(RemoteFixture fixture, Task<T> task)
    {
        Wait(fixture, () => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private static void Await(RemoteFixture fixture, Task task)
    {
        Wait(fixture, () => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static void Wait(RemoteFixture fixture, Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsLessThan(end, DateTime.UtcNow, "timed out");
            fixture.Platform.DrainPosted();
            Thread.Sleep(2);
        }
    }

    // A server's message: unmasked, binary or close (null at a close or the end).
    private static byte[]? ReadServerMessage(NetworkStream stream)
    {
        stream.ReadTimeout = 10_000;
        while (true)
        {
            int b0 = stream.ReadByte(), b1 = stream.ReadByte();
            if (b0 < 0 || b1 < 0)
                return null;
            long length = b1 & 0x7f;
            if (length == 126)
                length = (stream.ReadByte() << 8) | stream.ReadByte();
            else if (length == 127)
                throw new InvalidDataException("A message this test does not expect.");
            var payload = new byte[length];
            stream.ReadExactly(payload);
            switch (b0 & 0x0f)
            {
                case 0x8:
                    return null;
                case 0x2:
                    return payload;
            }
        }
    }

    /// <summary>A channel whose sends may come from the thread pool (a stream's continuations) while the test reads them.</summary>
    private sealed class LockedChannel : IRemoteChannel
    {
        private readonly List<byte[]> _sent = [];

        public void Send(ReadOnlySpan<byte> message)
        {
            byte[] copy = message.ToArray();
            lock (_sent)
                _sent.Add(copy);
        }

        public void Close()
        {
        }

        public List<byte[]> Of(byte kind)
        {
            lock (_sent)
                return [.. _sent.Where(m => m[0] == kind)];
        }

        public int LastRequest(byte kind) => Request(Of(kind)[^1]);
    }

    /// <summary>The page's answers, as fuju_remote.js writes them.</summary>
    private static class PageAnswers
    {
        public static byte[] Features(int features)
        {
            var m = new byte[8];
            m[0] = RemoteProtocol.PageFeatures;
            BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(4), features);
            return m;
        }

        public static byte[] File(int request, int status, int handle, double number, string text = "")
        {
            var m = new byte[RemoteProtocol.FileAnswerHeader + text.Length * 2];
            m[0] = RemoteProtocol.FileAnswer;
            m[1] = 1;
            BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(4), request);
            BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(8), status);
            BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(12), handle);
            BinaryPrimitives.WriteDoubleLittleEndian(m.AsSpan(16), number);
            Encoding.Unicode.GetBytes(text).CopyTo(m, RemoteProtocol.FileAnswerHeader);
            return m;
        }

        public static byte[] Data(int request, byte[] data)
        {
            var m = new byte[RemoteProtocol.FileDataHeader + data.Length];
            m[0] = RemoteProtocol.FileData;
            BinaryPrimitives.WriteInt32LittleEndian(m.AsSpan(4), request);
            data.CopyTo(m, RemoteProtocol.FileDataHeader);
            return m;
        }
    }
}
