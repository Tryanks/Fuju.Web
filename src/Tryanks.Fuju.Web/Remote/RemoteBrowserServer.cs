using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Fuju.Imaging;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// Serves a running desktop application's interface to browsers: each browser that opens <see cref="Url"/> gets the
/// application's main window again, in a page of its own, sharing the application's state with its other windows.
/// </summary>
/// <remarks>
/// <para>
/// The application runs on its own platform as usual; for each page that connects, the server opens the main window
/// (<see cref="App.OpenMainWindow(global::Fuju.Platform.IPlatform)"/>) on a platform of its own, whose windows paint into DOM elements of the
/// page, frame by frame over a WebSocket, and receive the page's pointer, wheel, keyboard and focus. The page is a few
/// hundred kilobytes of HTML, script and fonts the server serves itself; no WebAssembly is involved. A page that leaves
/// closes its window; reloading it opens a new one. Text the page's fonts lack (Chinese, Japanese, Korean, emoji) is
/// measured with the application's platform's text system (<see cref="App.TextSystem"/>), which the browser then draws
/// at that width, and images are decoded by its decoder (<see cref="App.ImageDecoder"/>; PNG only where it has none).
/// </para>
/// <para>
/// It listens on the loopback address unless told otherwise, and every request must carry the server's token, a random
/// value made when it starts and part of <see cref="Url"/>; the WebSocket must also come from the server's own page
/// (its <c>Origin</c>), so that another site open in the user's browser cannot connect. Over plain HTTP from another
/// computer the page is not a secure context.
/// </para>
/// <para>
/// The page's browser serves the page's windows: its clipboard (<see cref="RemoteClipboard"/>), its file pickers and the
/// files they give (<see cref="RemoteWindow"/>, <see cref="RemoteFiles"/>) and links, which open in a new tab of it;
/// never the application's computer. Settings are the application's (<see cref="AppSettings"/>), shared by every
/// window. Text fields are the page's own, with its input methods; popups open and the accessibility mirror is the
/// page's, as in WebAssembly.
/// </para>
/// </remarks>
public sealed class RemoteBrowserServer : IDisposable
{
    /// <summary>The directory beside the application that holds the page, its scripts and fonts; the package's build files copy it there.</summary>
    internal const string AssetsDirectoryName = "fuju-web";

    private const int MaxRequestHead = 16 * 1024;
    private const long MaxQueuedBytes = 64L * 1024 * 1024;

    private readonly Socket _listener;
    private readonly RemoteHost _host;
    private readonly string _token;
    private readonly byte[] _page;
    private readonly byte[] _coreScript;
    private readonly byte[] _remoteScript;
    private readonly bool _loopback;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<SocketChannel> _channels = [];
    private readonly Lock _channelsLock = new();
    private int _stopped;

    // Ours: a page that answers no ping within 20 seconds is gone (its computer slept, its network went away), and its
    // window closes.
    private static readonly TimeSpan s_keepAlive = TimeSpan.FromSeconds(20);
    private TimeSpan _keepAliveInterval = s_keepAlive;

    private RemoteBrowserServer(RemoteHost host, Socket listener, string token, byte[] page, byte[] coreScript, byte[] remoteScript, bool loopback)
    {
        _host = host;
        _listener = listener;
        _token = token;
        _page = page;
        _coreScript = coreScript;
        _remoteScript = remoteScript;
        _loopback = loopback;
        Port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        var address = ((IPEndPoint)listener.LocalEndPoint!).Address;
        string name = address.Equals(IPAddress.Any) || address.Equals(IPAddress.Loopback) ? "127.0.0.1"
            : address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback) ? "[::1]"
            : address.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + address + "]" : address.ToString();
        Url = new Uri($"http://{name}:{Port}/?t={token}");
    }

    /// <summary>
    /// The address a browser on this computer opens, with the token; listening on every address, another computer
    /// opens it with this computer's network address in place of 127.0.0.1.
    /// </summary>
    public Uri Url { get; }

    /// <summary>The port the server listens on.</summary>
    public int Port { get; }

    /// <summary>The token every request carries (the <c>t</c> parameter of <see cref="Url"/>).</summary>
    public string Token => _token;

    /// <summary>What the connections share.</summary>
    internal RemoteHost Host => _host;

    /// <summary>The WebSocket connections open now, pages that have said hello or not.</summary>
    internal int ChannelCount
    {
        get
        {
            lock (_channelsLock)
                return _channels.Count;
        }
    }

    /// <summary>
    /// How many pages are connected now; read it on the UI thread. It is tracked, as a <see cref="Signal{T}"/> is: a
    /// binding that reads it (<c>Text(() =&gt; $"{server.ConnectionCount} browsers")</c>) follows it.
    /// </summary>
    public int ConnectionCount => _host.ConnectionCount.Value;

    /// <summary>
    /// Starts serving the running application; call it on the UI thread while the application runs, typically from
    /// <see cref="App.OnStarted"/>. The server stops when it is disposed, when the application ends
    /// (<see cref="App.Ending"/>; every page, with a window or still connecting, is told so before the application's
    /// windows close) or when the process ends.
    /// </summary>
    /// <param name="app">The running application.</param>
    /// <param name="options">Where to listen; by default on the loopback address on a free port.</param>
    /// <returns>The server, listening.</returns>
    /// <exception cref="InvalidOperationException">No window of the application is open on this thread, or the page's files are not beside the application.</exception>
    /// <exception cref="SocketException">The address and port cannot be listened on (another program has the port).</exception>
    public static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options = null) =>
        Start(app, options, Path.Combine(AppContext.BaseDirectory, AssetsDirectoryName));

    /// <summary>Starts serving the page, scripts and fonts in <paramref name="directory"/>.</summary>
    internal static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options, string directory) => Start(app, options, directory, s_keepAlive);

    /// <summary>Starts serving the page in <paramref name="directory"/>, pinging each page every <paramref name="keepAlive"/>.</summary>
    internal static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options, string directory, TimeSpan keepAlive)
    {
        ArgumentNullException.ThrowIfNull(app);
        options ??= new RemoteBrowserOptions();
        AppWindow main = AppWindow.Current;
        byte[] coreScript = ReadAsset(directory, "fuju_domweb.core.js");
        byte[] remoteScript = ReadAsset(directory, "fuju_remote.js");
        string template = Encoding.UTF8.GetString(ReadAsset(directory, "remote.html"));

        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');
        var socket = new Socket(options.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(options.Address, options.Port));
            socket.Listen(64);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        // The application's platform's own text system and decoder, read once while it runs: the first measures the text the
        // pages' fonts lack (it is not given their fonts: it has the application's already), the second decodes the
        // pages' images as the application's windows decode theirs.
        var text = new WebTextSystem(new MeasuredFallbackGlyphs(app.TextSystem));
        var host = new RemoteHost(app, main.Post, text, app.ImageDecoder ?? new PngDecoder(), index => $"fonts/{index}?t={token}");
        foreach (string font in RemoteAssets.FontFiles(directory))
            host.AddFont(File.ReadAllBytes(font));

        string title = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(main.Title) ? "Application" : main.Title);
        byte[] page = Encoding.UTF8.GetBytes(template.Replace("__FUJU_APP_TITLE__", title, StringComparison.Ordinal)
            .Replace("__FUJU_TOKEN__", token, StringComparison.Ordinal));
        var server = new RemoteBrowserServer(host, socket, token, page, coreScript, remoteScript, IPAddress.IsLoopback(options.Address)) { _keepAliveInterval = keepAlive };
        host.ApplicationEnded = server.OnApplicationEnded;
        AppDomain.CurrentDomain.ProcessExit += server.OnProcessExit;
        _ = Task.Run(server.AcceptAsync);
        return server;
    }

    /// <summary>
    /// Stops listening and ends every connection: each page is told the application stopped serving it, and its window
    /// closes. Waits up to a second for the pages to have been told.
    /// </summary>
    public void Dispose() => Stop("The application stopped serving this page.");

    // App.Ending, on the UI thread, before the application's windows close: the open pages have been told (RemoteHost);
    // the connections that have not said hello yet are told here, and the server stops once every page has its Bye, so
    // that the process does not end before the connections have sent them.
    private void OnApplicationEnded() => Stop(RemoteHost.EndedReason);

    // The process ends without the application having ended, which .NET reports for Environment.Exit called by the
    // application's code: the pages are told that the application has ended all the same. A signal (SIGTERM, SIGINT)
    // ends these processes without it, and a page then finds its connection gone and tries the address again.
    private void OnProcessExit(object? sender, EventArgs e) => Stop(RemoteHost.EndedReason);

    private void Stop(string reason)
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        _listener.Dispose();
        SayBye(reason);
        _stopping.Cancel();
        SocketChannel[] channels;
        lock (_channelsLock)
            channels = [.. _channels];
        foreach (SocketChannel channel in channels)
            channel.Abort();
    }

    private void SayBye(string reason)
    {
        SocketChannel[] channels;
        lock (_channelsLock)
            channels = [.. _channels];
        foreach (SocketChannel channel in channels)
            channel.SayBye(reason);
        // Ours: a page on a working connection takes its Bye in milliseconds; one that does not within a second is dropped.
        Task.WhenAll(channels.Select(c => c.Sent)).Wait(TimeSpan.FromSeconds(1));
    }

    private static byte[] ReadAsset(string directory, string name)
    {
        string path = Path.Combine(directory, name);
        if (!File.Exists(path))
            throw new InvalidOperationException($"'{path}' is missing: the build files of Tryanks.Fuju.Web copy the page to '{AssetsDirectoryName}' beside the application.");
        return File.ReadAllBytes(path);
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await _listener.AcceptAsync(_stopping.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_stopping.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    // One request per connection: a file, or the WebSocket the page then keeps.
    private async Task ServeAsync(Socket client)
    {
        var stream = new NetworkStream(client, ownsSocket: true);
        bool keep = false;
        try
        {
            client.NoDelay = true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            // Ours: a browser sends a request's head at once; a connection that sends none in this time is not a page's.
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            HttpRequest? request = await HttpRequest.ReadAsync(stream, MaxRequestHead, timeout.Token).ConfigureAwait(false);
            if (request is null)
            {
                await RespondAsync(stream, 400, "Bad Request", "text/plain", "Bad request."u8.ToArray()).ConfigureAwait(false);
                return;
            }

            keep = await RouteAsync(stream, request).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A connection that fails or times out before it is a page's is dropped.
        }
        finally
        {
            if (!keep)
                await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<bool> RouteAsync(NetworkStream stream, HttpRequest request)
    {
        if (request.Method != "GET")
        {
            await RespondAsync(stream, 405, "Method Not Allowed", "text/plain", "Only GET."u8.ToArray()).ConfigureAwait(false);
            return false;
        }

        // On the loopback address only this computer's names are served: a page of another site whose name resolves to
        // the loopback address (DNS rebinding) is refused before its token is even looked at.
        if (_loopback && !IsLoopbackHost(request.Header("host"), Port))
        {
            await RespondAsync(stream, 421, "Misdirected Request", "text/plain", "Unknown host."u8.ToArray()).ConfigureAwait(false);
            return false;
        }

        if (!TokenMatches(request.Query("t")))
        {
            await RespondAsync(stream, 403, "Forbidden", "text/plain", "This address needs the token the application gave."u8.ToArray()).ConfigureAwait(false);
            return false;
        }

        switch (request.Path)
        {
            case "/":
            case "/index.html":
                await RespondAsync(stream, 200, "OK", "text/html; charset=utf-8", _page).ConfigureAwait(false);
                return false;
            case "/fuju_domweb.core.js":
                await RespondAsync(stream, 200, "OK", "text/javascript; charset=utf-8", _coreScript).ConfigureAwait(false);
                return false;
            case "/fuju_remote.js":
                await RespondAsync(stream, 200, "OK", "text/javascript; charset=utf-8", _remoteScript).ConfigureAwait(false);
                return false;
            case "/socket":
                return await UpgradeAsync(stream, request).ConfigureAwait(false);
        }

        if (request.Path.StartsWith("/fonts/", StringComparison.Ordinal) && int.TryParse(request.Path.AsSpan(7), out int index) &&
            FontBytes(index) is { } font)
        {
            await RespondAsync(stream, 200, "OK", "font/ttf", font).ConfigureAwait(false);
            return false;
        }

        await RespondAsync(stream, 404, "Not Found", "text/plain", "Not found."u8.ToArray()).ConfigureAwait(false);
        return false;
    }

    private byte[]? FontBytes(int index)
    {
        // The list only grows, on the UI thread; a page asks for faces the welcome named.
        IReadOnlyList<RemoteFont> fonts = _host.Fonts;
        return index >= 0 && index < fonts.Count ? fonts[index].Registration.Data : null;
    }

    private async Task<bool> UpgradeAsync(NetworkStream stream, HttpRequest request)
    {
        string? key = request.Header("sec-websocket-key");
        if (!string.Equals(request.Header("upgrade"), "websocket", StringComparison.OrdinalIgnoreCase) || key is null ||
            request.Header("sec-websocket-version") != "13")
        {
            await RespondAsync(stream, 400, "Bad Request", "text/plain", "Not a WebSocket request."u8.ToArray()).ConfigureAwait(false);
            return false;
        }

        // Only the server's own page: a browser sends the page's origin, which is this server's address as the page
        // named it.
        string? origin = request.Header("origin");
        string? hostName = request.Header("host");
        if (origin is null || hostName is null || !string.Equals(origin, "http://" + hostName, StringComparison.OrdinalIgnoreCase))
        {
            await RespondAsync(stream, 403, "Forbidden", "text/plain", "Only the application's own page may connect."u8.ToArray()).ConfigureAwait(false);
            return false;
        }

        byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " +
            WebSocketHandshake.Accept(key) + "\r\n\r\n");
        await stream.WriteAsync(head, _stopping.Token).ConfigureAwait(false);
        WebSocket socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
        {
            IsServer = true,
            KeepAliveInterval = _keepAliveInterval,
            KeepAliveTimeout = _keepAliveInterval,
        });
        var channel = new SocketChannel(socket, MaxQueuedBytes);
        lock (_channelsLock)
            _channels.Add(channel);
        RemotePlatform platform = _host.Connect(channel);
        _ = Task.Run(async () =>
        {
            await channel.RunAsync(platform, _stopping.Token).ConfigureAwait(false);
            lock (_channelsLock)
                _channels.Remove(channel);
        });
        return true;
    }

    private bool TokenMatches(string? candidate)
    {
        if (candidate is null || candidate.Length != _token.Length)
            return false;
        int difference = 0;
        for (int i = 0; i < candidate.Length; i++)
            difference |= candidate[i] ^ _token[i];
        return difference == 0;
    }

    private static bool IsLoopbackHost(string? host, int port)
    {
        if (host is null)
            return false;
        string suffix = ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!host.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        string name = host[..^suffix.Length];
        return name is "127.0.0.1" or "[::1]" || string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string reason, string contentType, byte[] body)
    {
        string head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }
}
