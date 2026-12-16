using System.Buffers.Binary;
using System.Text;
using Fuju;
using Fuju.Platform;
using Fuju.Testing;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>A connection's other end in memory: what the application sent, in order.</summary>
internal sealed class MemoryChannel : IRemoteChannel
{
    public List<byte[]> Sent { get; } = [];

    public bool Closed { get; private set; }

    public void Send(ReadOnlySpan<byte> message)
    {
        if (!Closed)
            Sent.Add(message.ToArray());
    }

    public void Close() => Closed = true;

    public IEnumerable<byte[]> OfKind(byte kind) => Sent.Where(m => m[0] == kind);

    public int Count(byte kind) => OfKind(kind).Count();

    /// <summary>The strings of every frame sent since <paramref name="from"/>, as one text.</summary>
    public string FrameText(int from = 0)
    {
        var text = new StringBuilder();
        foreach (byte[] m in Sent.Skip(from).Where(m => m[0] == RemoteProtocol.Frame))
        {
            int ops = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(8));
            int chars = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(12));
            int at = 16 + ops;
            at += at & 1;
            for (int i = 0; i < chars; i++)
                text.Append((char)BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(at + i * 2)));
        }

        return text.ToString();
    }
}

/// <summary>Messages a page sends, as fuju_remote.js writes them.</summary>
internal static class PageMessages
{
    public static byte[] Hello(double width, double height, double ratio = 1, ushort version = RemoteProtocol.Version,
        string locale = "en-US,12,en-US")
    {
        var m = new byte[47 + locale.Length * 2];
        Encoding.Unicode.GetBytes(locale, m.AsSpan(47));
        m[0] = RemoteProtocol.Hello;
        BinaryPrimitives.WriteUInt16LittleEndian(m.AsSpan(1), version);
        BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(3), (uint)RemoteProtocol.PageFlags.SecureContext);
        double[] numbers = [width, height, width * ratio, height * ratio, ratio];
        for (int i = 0; i < numbers.Length; i++)
            BinaryPrimitives.WriteDoubleLittleEndian(m.AsSpan(7 + i * 8), numbers[i]);
        return m;
    }

    public static byte[] Callback(int slot, double[] numbers, params string[] strings)
    {
        var m = new List<byte> { RemoteProtocol.Callback, (byte)slot, (byte)numbers.Length };
        Span<byte> eight = stackalloc byte[8];
        foreach (double n in numbers)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(eight, n);
            m.AddRange(eight.ToArray());
        }

        m.Add((byte)strings.Length);
        foreach (string s in strings)
        {
            BinaryPrimitives.WriteInt32LittleEndian(eight, s.Length);
            m.AddRange(eight[..4].ToArray());
            foreach (char c in s)
            {
                m.Add((byte)c);
                m.Add((byte)(c >> 8));
            }
        }

        return [.. m];
    }

    public static byte[] Frame(int window) => Callback(Browser.Callbacks.Frame, [window, 0]);

    public static byte[] Click(int window, double x, double y, PointerEventKind kind) =>
        Callback(Browser.Callbacks.Pointer, [window, (int)kind, 1, (int)PointerType.Mouse, (int)PointerButton.Primary, 1, x, y, 0]);
}

/// <summary>
/// An application running on a test platform whose main window is a count that a click at its top left raises, and
/// the host that opens it again for each connection.
/// </summary>
internal sealed class RemoteFixture : IDisposable
{
    private static byte[]? s_font;

    private readonly AppSession _session;

    /// <param name="started">Runs in <see cref="App.OnStarted"/>, in the main window's scope, after the host is made.</param>
    /// <param name="content">What the main window shows in place of the count.</param>
    /// <param name="platform">The application's platform; a new <see cref="TestPlatform"/> by default.</param>
    public RemoteFixture(Action<CounterApp>? started = null, Func<Node>? content = null, TestPlatform? platform = null)
    {
        Platform = platform ?? new TestPlatform();
        App = new CounterApp(this) { Started = started, Content = content };
        _session = global::Fuju.App.Start(App, Platform);
        _session.OpenMainWindow();
        Platform.DrainPosted();
    }

    public TestPlatform Platform { get; }

    public CounterApp App { get; }

    public RemoteHost Host { get; set; } = null!;

    public (MemoryChannel Channel, RemotePlatform Connection) Connect(double width = 400, double height = 300,
        string locale = "en-US,12,en-US")
    {
        var channel = new MemoryChannel();
        RemotePlatform connection = Host.Connect(channel);
        connection.Receive(PageMessages.Hello(width, height, locale: locale));
        Platform.DrainPosted();
        return (channel, connection);
    }

    /// <summary>Answers the page's frame request as the page's animation frame does, and runs what that posts.</summary>
    public void Frame(RemotePlatform connection, int window = 1)
    {
        connection.Receive(PageMessages.Frame(window));
        Platform.DrainPosted();
    }

    public void Click(RemotePlatform connection, int window = 1)
    {
        connection.Receive(PageMessages.Click(window, 20, 20, PointerEventKind.Down));
        connection.Receive(PageMessages.Click(window, 20, 20, PointerEventKind.Up));
        Platform.DrainPosted();
    }

    public void Dispose()
    {
        _session.Dispose();
        Platform.Dispose();
    }

    internal static byte[] DefaultFont() =>
        s_font ??= File.ReadAllBytes(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/fonts/default.ttf"));

    internal sealed class CounterApp(RemoteFixture fixture) : App
    {
        public Signal<int> Count { get; } = new(0);

        /// <summary>What <see cref="OnStarted"/> does after making the host; the socket tests start a server there.</summary>
        public Action<CounterApp>? Started { get; init; }

        /// <summary>What the main window shows in place of the count.</summary>
        public Func<Node>? Content { get; init; }

        protected override Window MainWindow() => new("Counter", new Size(320, 200), () =>
            Content?.Invoke() ?? UI.Text(() => $"count={Count.Value}").FontSize(40).Clickable(() => Count.Value++));

        protected override void OnStarted()
        {
            var text = new WebTextSystem(new MeasuredFallbackGlyphs(null));
            fixture.Host = new RemoteHost(this, AppWindow.Current.Post, text, null, i => $"fonts/{i}");
            fixture.Host.AddFont(DefaultFont());
            Started?.Invoke(this);
        }
    }
}
