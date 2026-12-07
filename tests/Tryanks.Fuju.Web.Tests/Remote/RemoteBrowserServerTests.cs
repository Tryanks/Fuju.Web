using System.Net.Sockets;
using System.Text;
using Tryanks.Fuju.Web.Remote;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>The server on a real socket: who it lets in, and a page that drops in the middle of a message.</summary>
/// <remarks>
/// The session the fixture starts makes the test's thread its UI thread, where an <c>await</c> would resume through the
/// test platform's queue; the network calls run on the thread pool and the test waits for them.
/// </remarks>
[TestClass]
public sealed class RemoteBrowserServerTests
{
    internal static string Assets()
    {
        string root = Build.RepositoryPaths.FindRepoRoot();
        string directory = Path.Combine(Path.GetTempPath(), "fuju-web-remote-tests-" + Environment.ProcessId);
        Directory.CreateDirectory(directory);
        File.Copy(Path.Combine(root, "src/Tryanks.Fuju.Web/js/fuju_domweb.core.js"), Path.Combine(directory, "fuju_domweb.core.js"), true);
        File.Copy(Path.Combine(root, "src/Tryanks.Fuju.Web/js/fuju_remote.js"), Path.Combine(directory, "fuju_remote.js"), true);
        File.Copy(Path.Combine(root, "src/Tryanks.Fuju.Web/host/remote.html"), Path.Combine(directory, "remote.html"), true);
        Directory.CreateDirectory(Path.Combine(directory, "fuju-fonts"));
        File.Copy(Path.Combine(root, "src/Tryanks.Fuju.Web/fonts/default.ttf"), Path.Combine(directory, "fuju-fonts/default.ttf"), true);
        File.WriteAllText(Path.Combine(directory, "fuju-fonts.json"), "[\"./fuju-fonts/default.ttf\"]");
        return directory;
    }

    private static (RemoteFixture Fixture, RemoteBrowserServer Server) Serve()
    {
        RemoteBrowserServer? server = null;
        string assets = Assets();
        var fixture = new RemoteFixture(app => server = RemoteBrowserServer.Start(app, null, assets));
        return (fixture, server!);
    }

    internal static async Task<(string Head, NetworkStream Stream)> RequestAsync(int port, string target, string host, params string[] headers)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port, timeout.Token);
        NetworkStream stream = client.GetStream();
        string request = $"GET {target} HTTP/1.1\r\nHost: {host}\r\n" + string.Concat(headers.Select(h => h + "\r\n")) + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), timeout.Token);
        var head = new StringBuilder();
        var one = new byte[1];
        try
        {
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one, timeout.Token) == 1)
                head.Append((char)one[0]);
        }
        catch (OperationCanceledException)
        {
            Assert.Fail($"No answer to {target} from {host}: '{head}'");
        }

        return (head.ToString(), stream);
    }

    private static async Task<int> StatusAsync(int port, string target, string host, params string[] headers)
    {
        (string head, NetworkStream stream) = await RequestAsync(port, target, host, headers);
        await stream.DisposeAsync();
        return int.Parse(head.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static T Wait<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

    private static void Wait(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();

    internal static string[] Upgrade(string origin) =>
        ["Upgrade: websocket", "Connection: Upgrade", "Sec-WebSocket-Version: 13", "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==", "Origin: " + origin];

    [TestMethod]
    public void OnlyTheServersOwnPageWithTheTokenIsLetIn()
    {
        (RemoteFixture fixture, RemoteBrowserServer server) = Serve();
        using (fixture)
        using (server)
        {
            int port = server.Port;
            string host = $"127.0.0.1:{port}", t = "?t=" + server.Token;
            Assert.AreEqual("127.0.0.1", server.Url.Host);
            Assert.AreEqual(200, Wait(() => StatusAsync(port, "/" + t, host)));
            Assert.AreEqual(200, Wait(() => StatusAsync(port, "/fuju_remote.js" + t, host)));
            Assert.AreEqual(200, Wait(() => StatusAsync(port, "/fonts/0" + t, host)));
            Assert.AreEqual(403, Wait(() => StatusAsync(port, "/", host)), "no token");
            Assert.AreEqual(403, Wait(() => StatusAsync(port, "/?t=" + new string('A', server.Token.Length), host)), "another token");
            Assert.AreEqual(421, Wait(() => StatusAsync(port, "/" + t, $"attacker.example:{port}")), "a name that is not this computer's");
            Assert.AreEqual(403, Wait(() => StatusAsync(port, "/socket" + t, host, Upgrade("http://attacker.example"))), "another site's page");
            Assert.AreEqual(403, Wait(() => StatusAsync(port, "/socket" + t, host, Upgrade("null"))), "a page without an origin");
            Assert.AreEqual(404, Wait(() => StatusAsync(port, "/../secret" + t, host)));

            (string head, NetworkStream stream) = Wait(() => RequestAsync(port, "/socket" + t, host, Upgrade("http://" + host)));
            using (stream)
            {
                StringAssert.StartsWith(head, "HTTP/1.1 101");
                StringAssert.Contains(head, "Sec-WebSocket-Accept: s3pPLMBiTxaQ9kYGzzhZRbK+xOo=");
            }
        }
    }

    [TestMethod]
    public void APageThatDropsInTheMiddleOfAMessageLosesItsWindowAndTheApplicationRunsOn()
    {
        (RemoteFixture fixture, RemoteBrowserServer server) = Serve();
        using (fixture)
        using (server)
        {
            string host = $"127.0.0.1:{server.Port}";
            (string head, NetworkStream stream) = Wait(() => RequestAsync(server.Port, "/socket?t=" + server.Token, host, Upgrade("http://" + host)));
            StringAssert.StartsWith(head, "HTTP/1.1 101");
            stream.Write(ClientFrame(PageMessages.Hello(400, 300)));
            Pump(fixture, () => server.Host.Connections.Count == 1);
            RemotePlatform connection = server.Host.Connections[0];
            Assert.HasCount(1, connection.Windows);

            // A binary frame that says 200 bytes follow, then 10 of them, then the connection ends.
            byte[] frame = ClientFrame(new byte[200]);
            stream.Write(frame.AsSpan(0, 18));
            stream.Flush();
            stream.Socket.Close();
            stream.Dispose();

            Pump(fixture, () => server.Host.Connections.Count == 0);
            Assert.IsTrue(connection.HasEnded);
            Assert.IsTrue(connection.Windows.Count == 0 || connection.Windows.All(w => w.IsClosed));
            fixture.App.Count.Value++;
            fixture.Platform.DrainPosted();
            Assert.IsFalse(fixture.Platform.Windows[0].IsClosed);
            Assert.AreEqual(0, server.ConnectionCount);
        }
    }

    [TestMethod]
    public void ThePagesMeasureWhatTheirFontsLackAndDecodeWithTheApplicationsPlatform()
    {
        var decoder = new global::Fuju.Imaging.PngDecoder();
        var platform = new global::Fuju.Testing.TestPlatform { ImageDecoder = decoder };
        RemoteBrowserServer? server = null;
        string assets = Assets();
        using var fixture = new RemoteFixture(app => server = RemoteBrowserServer.Start(app, null, assets), platform: platform);
        using (server)
        {
            var system = (global::Fuju.Testing.TestTextSystem)platform.TextSystem;
            Assert.AreSame(decoder, server!.Host.ImageDecoder);
            RemotePlatform connection = server.Host.Connect(new MemoryChannel());
            Assert.AreSame(decoder, connection.ImageDecoder);

            // Two ideographs the bundled font lacks: as wide as the application's text system makes them (half an em each in
            // the test double), not as estimated (an em each).
            int calls = system.ShapeCalls;
            Assert.AreEqual(20f, Width(server.Host.TextSystem, "漢字", 20), 0.01f);
            Assert.IsGreaterThan(calls, system.ShapeCalls);

            // The page's fonts are the server's text system's, never the application's, which has the application's own.
            Assert.IsNotEmpty(server.Host.Fonts);
            Assert.IsEmpty(system.AddedFaces);
        }
    }

    private static float Width(global::Fuju.Typography.ITextSystem text, string value, float size)
    {
        var buffer = new global::Fuju.Typography.GlyphBuffer();
        global::Fuju.Typography.FontId font = text.ResolveFont(new global::Fuju.Typography.FontDescriptor(null, 400, false));
        text.ShapeRun(value, new global::Fuju.Typography.ShapingRun(0, value.Length, font, size, 0, null), buffer);
        return buffer.RunWidths[buffer.RunCount - 1];
    }

    // Runs what the server's threads post to the UI thread until the condition holds.
    internal static void Pump(RemoteFixture fixture, Func<bool> condition)
    {
        DateTime end = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.IsLessThan(end, DateTime.UtcNow, "timed out");
            fixture.Platform.WaitForPost(TimeSpan.FromMilliseconds(50));
            fixture.Platform.DrainPosted();
        }
    }

    // A client's binary frame, masked as RFC 6455 requires of a client.
    internal static byte[] ClientFrame(byte[] payload)
    {
        var frame = new List<byte> { 0x82 };
        if (payload.Length < 126)
            frame.Add((byte)(0x80 | payload.Length));
        else
        {
            frame.Add(0x80 | 126);
            frame.Add((byte)(payload.Length >> 8));
            frame.Add((byte)payload.Length);
        }

        byte[] mask = [1, 2, 3, 4];
        frame.AddRange(mask);
        for (int i = 0; i < payload.Length; i++)
            frame.Add((byte)(payload[i] ^ mask[i % 4]));
        return [.. frame];
    }
}
