using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Fuju.Imaging;
using Fuju.Platform;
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

    /// <summary>What a page past <see cref="RemoteBrowserOptions.MaxConnections"/> is told.</summary>
    internal const string FullReason = "The application serves as many pages as it can: try again later.";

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
    private int _maxConnections = int.MaxValue;
    private readonly string? _publicOrigin; // scheme://name[:port] of RemoteBrowserOptions.PublicOrigin

    private RemoteBrowserServer(RemoteHost host, Socket listener, string token, byte[] page, byte[] coreScript, byte[] remoteScript, bool loopback,
        Uri? publicBase)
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
        Url = publicBase is not null ? new Uri(publicBase, "?t=" + token) : new Uri($"http://{name}:{Port}/?t={token}");
        _publicOrigin = publicBase?.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>
    /// The address a browser opens, with the token: <see cref="RemoteBrowserOptions.PublicOrigin"/> when given, else
    /// this computer's (listening on every address, another computer opens it with this computer's network address in
    /// place of 127.0.0.1).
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
    /// <exception cref="InvalidOperationException">
    /// Not called from a window of the application's (an application with no window of its own, served by
    /// <see cref="Run"/>, is served already), or the page's files are not beside the application.
    /// </exception>
    /// <exception cref="SocketException">The address and port cannot be listened on (another program has the port).</exception>
    public static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options = null) =>
        Start(app, options, Path.Combine(AppContext.BaseDirectory, AssetsDirectoryName));

    /// <summary>Starts serving the page, scripts and fonts in <paramref name="directory"/>.</summary>
    internal static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options, string directory) => Start(app, options, directory, s_keepAlive);

    /// <summary>Starts serving the page in <paramref name="directory"/>, pinging each page every <paramref name="keepAlive"/>.</summary>
    internal static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options, string directory, TimeSpan keepAlive)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (!AppWindow.TryGetCurrent(out AppWindow? main))
        {
            throw new InvalidOperationException(
                "RemoteBrowserServer.Start serves a desktop application from its window's code (its OnStarted, say), and this " +
                "code is outside every window. An application with no window of its own is served by " +
                "RemoteBrowserServer.Run(app, options), which listens itself once its OnStarted has run.");
        }

        return Start(app, options, directory, keepAlive, main.Post, main.Title);
    }

    /// <summary>
    /// Runs <paramref name="app"/> as a server with no desktop: on the calling thread, with no window of its own, every
    /// browser that opens <see cref="Url"/> getting the application's main window in a page; returns when the application
    /// ends, with its exit code. The one call of a program that serves an application:
    /// <c>return RemoteBrowserServer.Run(new MyApp(), options);</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The application runs on a platform of the package's own, with no screen: a loop that sleeps until a page or the
    /// application's code has work for it, the application's settings in a file (<see cref="RemoteBrowserOptions.SettingsPath"/>),
    /// HarfRust measuring the text the pages' fonts lack with the font files of
    /// <see cref="RemoteBrowserOptions.FontDirectories"/>, and Fuju's decoders for the pages' images (PNG, and on Linux
    /// JPEG, WebP and GIF). Its windows are the pages': each page is another main window of this one application, in
    /// this one process, sharing everything the application keeps outside its components. The application runs with no
    /// page open, and a page closing never ends it.
    /// </para>
    /// <para>
    /// It ends when its code calls <see cref="App.Quit"/>, or when the process receives SIGTERM or SIGINT (Ctrl+C;
    /// a second one ends the process at once): every page is told the application has ended, and this returns the exit
    /// code <see cref="App.Quit"/> was given (0 for a signal). An exception that escapes the application's code on the UI
    /// thread ends it too, the pages told the same, and is thrown from here.
    /// </para>
    /// <para>
    /// It runs through <see cref="App.Run(App, IPlatform)"/>: <see cref="App.OnStarted"/> runs once, outside every window
    /// (<see cref="AppWindow.Current"/> throws there), before the server listens, so no page connects before it has run;
    /// then <see cref="RemoteBrowserOptions.Started"/> runs, on the UI thread, with the server listening. State the
    /// application keeps outside every window (an effect started in <see cref="App.OnStarted"/>) works with no page open.
    /// </para>
    /// </remarks>
    /// <param name="app">The application, not running yet.</param>
    /// <param name="options">Where to listen and the rest; by default on the loopback address on a free port.</param>
    /// <returns>The exit code: what <see cref="App.Quit"/> was given, else 0.</returns>
    /// <exception cref="InvalidOperationException">An application runs already, or the page's files are not beside the application.</exception>
    /// <exception cref="SocketException">The address and port cannot be listened on (another program has the port).</exception>
    public static int Run(App app, RemoteBrowserOptions? options = null) =>
        RunServer(app, options, Path.Combine(AppContext.BaseDirectory, AssetsDirectoryName), s_keepAlive, handleSignals: true, platformStarted: null);

    /// <summary>Runs as <see cref="Run(App, RemoteBrowserOptions?)"/>, from <paramref name="directory"/>; tests leave signals alone.</summary>
    internal static int RunServer(App app, RemoteBrowserOptions? options, string directory, TimeSpan keepAlive, bool handleSignals,
        Action<ServerPlatform>? platformStarted)
    {
        ArgumentNullException.ThrowIfNull(app);
        options ??= new RemoteBrowserOptions();
        Validate(options);
        using var platform = new ServerPlatform(SettingsFile(options.SettingsPath),
            options.FontDirectories ?? FontDirectoryCatalog.SystemDirectories());
        RemoteBrowserServer? server = null;
        var signals = new List<PosixSignalRegistration>();
        // Once the application has started (OnStarted has run), on its thread: no page connects before then.
        platform.Ready = () =>
        {
            server = Start(app, options, directory, keepAlive, platform.Post, options.Title ?? ApplicationId());
            if (handleSignals)
            {
                int received = 0;
                Action<PosixSignalContext> quit = context =>
                {
                    // The first asks the application to quit, on its thread; another while it ends is the system's to act on.
                    if (Interlocked.Increment(ref received) > 1)
                        return;
                    context.Cancel = true;
                    platform.Post(() => _ = app.Quit());
                };
                signals.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, quit));
                signals.Add(PosixSignalRegistration.Create(PosixSignal.SIGINT, quit));
            }

            platformStarted?.Invoke(platform);
            if (options.Started is { } started)
                started(server);
            else
                Console.WriteLine($"Serving at {server.Url}");
        };

        try
        {
            // The application ends inside: App.Ending tells every page so, and the server stops with it.
            return App.Run(app, platform);
        }
        finally
        {
            foreach (PosixSignalRegistration signal in signals)
                signal.Dispose();
            server?.Dispose();
        }
    }

    /// <summary>The application's id: the one the build configured, else the program's name.</summary>
    internal static string ApplicationId() => WebPlatform.ResolveSettingsPrefix();

    /// <summary>The settings file <see cref="RemoteBrowserOptions.SettingsPath"/> names, or null to keep them for the run.</summary>
    internal static string? SettingsFile(string? path)
    {
        if (path is null)
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return data.Length == 0 ? null : Path.Combine(data, ApplicationId(), "settings.json");
        }

        if (path.Length == 0)
            return null;
        if (Directory.Exists(path) || path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
            return Path.Combine(path, "settings.json");
        return path;
    }

    private static RemoteBrowserServer Start(App app, RemoteBrowserOptions? options, string directory, TimeSpan keepAlive, Action<Action> post, string? pageTitle)
    {
        ArgumentNullException.ThrowIfNull(app);
        options ??= new RemoteBrowserOptions();
        byte[] coreScript = ReadAsset(directory, "fuju_domweb.core.js");
        byte[] remoteScript = ReadAsset(directory, "fuju_remote.js");
        string template = Encoding.UTF8.GetString(ReadAsset(directory, "remote.html"));

        Validate(options);
        string token = options.Token ?? Convert.ToBase64String(RandomBytes(18)).Replace('+', '-').Replace('/', '_');
        Uri? publicOrigin = PublicBase(options.PublicOrigin);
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
        var host = new RemoteHost(app, post, text, app.ImageDecoder ?? new PngDecoder(), index => $"fonts/{index}?t={token}");
        foreach (string font in RemoteAssets.FontFiles(directory))
            host.AddFont(File.ReadAllBytes(font));

        string title = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(pageTitle) ? "Application" : pageTitle);
        byte[] page = Encoding.UTF8.GetBytes(template.Replace("__FUJU_APP_TITLE__", title, StringComparison.Ordinal)
            .Replace("__FUJU_TOKEN__", token, StringComparison.Ordinal));
        var server = new RemoteBrowserServer(host, socket, token, page, coreScript, remoteScript, IPAddress.IsLoopback(options.Address), publicOrigin)
        {
            _keepAliveInterval = keepAlive,
            _maxConnections = options.MaxConnections,
        };
        host.ApplicationEnded = server.OnApplicationEnded;
        AppDomain.CurrentDomain.ProcessExit += server.OnProcessExit;
        _ = Task.Run(server.AcceptAsync);
        return server;
    }

    /// <summary>
    /// Random bytes from the system's generator: the kernel's (<c>/dev/urandom</c>) on Linux and macOS, so that a server
    /// needs no OpenSSL (through which .NET's <see cref="RandomNumberGenerator"/> goes on Linux, and which a minimal
    /// image lacks); <see cref="RandomNumberGenerator"/> elsewhere.
    /// </summary>
    internal static byte[] RandomBytes(int count)
    {
        var bytes = new byte[count];
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
        {
            using var random = new FileStream("/dev/urandom", FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0);
            random.ReadExactly(bytes);
        }
        else
        {
            RandomNumberGenerator.Fill(bytes);
        }

        return bytes;
    }

    private static void Validate(RemoteBrowserOptions options)
    {
        if (options.Token is { } token && (token.Length < 16 || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException("The token must be at least 16 characters of letters, digits, '-' and '_'.", nameof(options));
        if (options.MaxConnections < 1)
            throw new ArgumentException("MaxConnections must be at least 1.", nameof(options));
        _ = PublicBase(options.PublicOrigin);
    }

    // The public address as the base the page's own addresses are relative to: its path ends with a slash.
    private static Uri? PublicBase(Uri? origin)
    {
        if (origin is null)
            return null;
        if (!origin.IsAbsoluteUri || origin.Scheme is not ("http" or "https") || origin.Query.Length > 0 || origin.Fragment.Length > 0)
            throw new ArgumentException("PublicOrigin must be an http or https address without a query or fragment.", "options");
        return origin.AbsolutePath.EndsWith('/') ? origin : new Uri(origin.AbsoluteUri + "/");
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
    // ends the application in order instead, and OnApplicationEnded hears it: Fuju's macOS and Linux platforms take the
    // signals of a desktop application, Run those of an application with no desktop. Only a process that is killed, or
    // one on Windows ended by Ctrl+C, says nothing; a page then finds its connection gone and tries the address again.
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
        if (_loopback && _publicOrigin is null && !IsLoopbackHost(request.Header("host"), Port))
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
        // named it, or the public address a proxy serves it at.
        string? origin = request.Header("origin");
        string? hostName = request.Header("host");
        string? expected = _publicOrigin ?? (hostName is null ? null : "http://" + hostName);
        if (origin is null || expected is null || !string.Equals(origin, expected, StringComparison.OrdinalIgnoreCase))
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
        {
            if (_channels.Count >= _maxConnections)
            {
                channel.SayBye(FullReason);
                _ = channel.Sent.ContinueWith(_ => stream.Dispose(), TaskScheduler.Default);
                return true;
            }

            _channels.Add(channel);
        }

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
