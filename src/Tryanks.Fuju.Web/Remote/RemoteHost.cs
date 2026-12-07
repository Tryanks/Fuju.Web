using Fuju.Imaging;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>A connection to one page: queues the application's messages for it, and ends it.</summary>
internal interface IRemoteChannel
{
    /// <summary>Queues a message, copying it; never blocks, and does nothing once the connection is closed.</summary>
    void Send(ReadOnlySpan<byte> message);

    /// <summary>Ends the connection once what was queued has been sent.</summary>
    void Close();
}

/// <summary>A face the pages register: the text system's registration and where the page fetches its bytes.</summary>
internal sealed class RemoteFont(FontFaceRegistration registration, string url)
{
    public FontFaceRegistration Registration { get; } = registration;

    public string Url { get; } = url;
}

/// <summary>
/// What every connection of a running application shares, on the UI thread: the application, the text system that lays
/// out the pages' text (with the fonts the pages register) and the image decoder. Each connection is a
/// <see cref="RemotePlatform"/> of its own.
/// </summary>
/// <remarks>
/// When the application ends (<see cref="App.Ending"/>, raised before its windows close, the pages' first) every page
/// is told so and its connection ends; a page whose window closes at any other time was closed by the application's
/// code.
/// </remarks>
internal sealed class RemoteHost
{
    private readonly List<RemoteFont> _fonts = [];
    private RemoteFont[] _fontsShared = [];
    private readonly List<RemotePlatform> _connections = [];
    private readonly Func<int, string> _fontUrl;
    private bool _rebuildPosted;

    /// <param name="app">The running application.</param>
    /// <param name="post">Runs an action on the UI thread (the main window's <see cref="AppWindow.Post"/>), from any thread.</param>
    /// <param name="textSystem">The text system of every connection, without fonts yet.</param>
    /// <param name="imageDecoder">The image decoder of every connection.</param>
    /// <param name="fontUrl">The URL the page fetches the face at an index from.</param>
    public RemoteHost(App app, Action<Action> post, WebTextSystem textSystem, IImageDecoder? imageDecoder, Func<int, string> fontUrl)
    {
        App = app;
        Post = post;
        TextSystem = textSystem;
        ImageDecoder = imageDecoder;
        _fontUrl = fontUrl;
        textSystem.SetRegistrationHandler(OnFontAdded);
        app.Ending += OnApplicationEnding;
    }

    /// <summary>What a page is told when the application ends.</summary>
    internal const string EndedReason = "The application has ended.";

    /// <summary>Whether the application has ended (<see cref="App.Ending"/> was raised).</summary>
    public bool HasApplicationEnded { get; private set; }

    /// <summary>
    /// Runs once every open page has been told that the application ended, still within <see cref="App.Ending"/>: the
    /// server tells the connections that have not said hello yet and waits for the pages to have been told.
    /// </summary>
    public Action? ApplicationEnded { get; set; }

    public App App { get; }

    public Action<Action> Post { get; }

    public WebTextSystem TextSystem { get; }

    public IImageDecoder? ImageDecoder { get; }

    /// <summary>The faces every page registers, in the order they were added; read from any thread.</summary>
    public IReadOnlyList<RemoteFont> Fonts => Volatile.Read(ref _fontsShared);

    /// <summary>The connections open now.</summary>
    public IReadOnlyList<RemotePlatform> Connections => _connections;

    /// <summary>Adds a face to the text system, and so to every page.</summary>
    public void AddFont(ReadOnlySpan<byte> data) => TextSystem.AddFont(data);

    /// <summary>A connection to a new page: it opens its window once the page has said hello.</summary>
    public RemotePlatform Connect(IRemoteChannel channel)
    {
        var platform = new RemotePlatform(this, channel);
        return platform;
    }

    /// <summary>How many pages are connected; tracked, so a binding that reads it follows it.</summary>
    public Signal<int> ConnectionCount { get; } = new(0);

    internal void OnOpened(RemotePlatform platform)
    {
        _connections.Add(platform);
        ConnectionCount.Value = _connections.Count;
    }

    internal void OnEnded(RemotePlatform platform)
    {
        if (_connections.Remove(platform))
            ConnectionCount.Value = _connections.Count;
    }

    private void OnApplicationEnding()
    {
        if (HasApplicationEnded)
            return;
        HasApplicationEnded = true;
        foreach (RemotePlatform connection in _connections.ToArray())
            connection.EndApplication();
        ApplicationEnded?.Invoke();
    }

    // A face added while pages are open (by the application, at any time) reaches each of them, and their windows are
    // painted again from nothing, as in WebAssembly: text laid out before the face arrived was in another font.
    private void OnFontAdded(FontFaceRegistration registration)
    {
        var font = new RemoteFont(registration, _fontUrl(_fonts.Count));
        _fonts.Add(font);
        Volatile.Write(ref _fontsShared, [.. _fonts]);
        foreach (RemotePlatform connection in _connections)
            connection.SendFont(font);
        if (_connections.Count > 0 && !_rebuildPosted)
        {
            _rebuildPosted = true;
            Post(() =>
            {
                _rebuildPosted = false;
                foreach (RemotePlatform connection in _connections.ToArray())
                    connection.RebuildWindows();
            });
        }
    }
}
