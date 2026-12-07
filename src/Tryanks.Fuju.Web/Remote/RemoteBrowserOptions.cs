using System.Net;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// How <see cref="RemoteBrowserServer"/> serves: where it listens, what a page must carry, how many pages it serves and,
/// for an application that serves with no desktop (<see cref="RemoteBrowserServer.Run"/>), where its settings are kept
/// and what it measures text with.
/// </summary>
public sealed class RemoteBrowserOptions
{
    /// <summary>
    /// The address to listen on: the loopback address by default, so that only this computer's browsers can connect (or a
    /// reverse proxy on this computer, see <see cref="PublicOrigin"/>). Another address (<see cref="IPAddress.Any"/>, a
    /// network interface's) lets other computers connect; their pages are not a secure context over plain HTTP.
    /// </summary>
    public IPAddress Address { get; init; } = IPAddress.Loopback;

    /// <summary>The port to listen on; 0, the default, takes a free one (<see cref="RemoteBrowserServer.Port"/>).</summary>
    public int Port { get; init; }

    /// <summary>
    /// The token every request must carry (the <c>t</c> parameter of <see cref="RemoteBrowserServer.Url"/>); null, the
    /// default, makes a random one each time the server starts, so that an address printed by an earlier run no longer
    /// opens. Give one (at least 16 characters of letters, digits, <c>-</c> and <c>_</c>; 24 random bytes in base64url
    /// for instance, kept as a secret) for an address that stays the same across restarts, behind a reverse proxy say.
    /// </summary>
    /// <exception cref="ArgumentException">On start: the token is shorter than 16 characters or has another character.</exception>
    public string? Token { get; init; }

    /// <summary>
    /// The address the browsers open when it is not the server's own: a reverse proxy's, which takes TLS
    /// (<c>https://apps.example.com/</c>) and forwards to the server, with the path the proxy maps to the server's root.
    /// Null, the default, for pages that reach the server directly.
    /// </summary>
    /// <remarks>
    /// With it, <see cref="RemoteBrowserServer.Url"/> is this address with the token, and a page's WebSocket must come
    /// from this origin (its scheme, name and port), as the browser states it; the <c>Host</c> a request carries is not
    /// checked, since a proxy may forward its own name or the server's. Without it, a page's WebSocket must come from the
    /// address the page was loaded from (<c>http://</c> and the request's <c>Host</c>) and, listening on the loopback
    /// address, only this computer's names are served (against DNS rebinding): a proxy that forwards over TLS fails the
    /// first check and one that forwards the public name the second. In both cases the token is what lets a page in.
    /// </remarks>
    public Uri? PublicOrigin { get; init; }

    /// <summary>
    /// The most pages connected at once; a page past it is told the application serves no more pages and closes. 100
    /// by default. Each page is a window of the application, laid out and painted on its UI thread.
    /// </summary>
    public int MaxConnections { get; init; } = 100;

    /// <summary>
    /// For <see cref="RemoteBrowserServer.Run"/>: the file the application's settings (<see cref="AppSettings"/>) are
    /// kept in, as JSON, or a directory (an existing one, or a path that ends with a separator) to keep them in its
    /// <c>settings.json</c>. Null, the default, keeps them in <c>&lt;id&gt;/settings.json</c> under the user's
    /// application data directory (<see cref="Environment.SpecialFolder.ApplicationData"/>: <c>$XDG_CONFIG_HOME</c> or
    /// <c>~/.config</c> on Linux and macOS, <c>%APPDATA%</c> on Windows), the id being the application's
    /// (<c>FujuApplicationId</c>, else <c>FujuBundleIdentifier</c>, else the program's name); with no such directory (no
    /// home), they last for the run. An empty string keeps them for the run. A server started from a desktop
    /// application keeps the desktop platform's settings and ignores this.
    /// </summary>
    public string? SettingsPath { get; init; }

    /// <summary>
    /// For <see cref="RemoteBrowserServer.Run"/>: the directories whose font files (TrueType, OpenType and collections,
    /// in subdirectories too) measure the text the pages' fonts lack (Chinese, Japanese, Korean, emoji), which the browser
    /// then draws in its own fonts at that width. Null, the default, is the system's font directories; empty measures
    /// nothing and estimates by script (an em for an ideograph, a kana, a Hangul syllable or an emoji, half an em for a
    /// letter), which is what a system without fonts gets in any case.
    /// </summary>
    public IReadOnlyList<string>? FontDirectories { get; init; }

    /// <summary>
    /// For <see cref="RemoteBrowserServer.Run"/>: called on the UI thread once the server listens, after
    /// <see cref="App.OnStarted"/>, outside any window, with the server, before any page connects; the application keeps it (for <see cref="RemoteBrowserServer.ConnectionCount"/>)
    /// or prints its address. Null, the default, writes <c>Serving at &lt;address&gt;</c> to standard output.
    /// </summary>
    public Action<RemoteBrowserServer>? Started { get; init; }

    /// <summary>
    /// For <see cref="RemoteBrowserServer.Run"/>: the page's title until its window is open. Null, the default, is the
    /// application's id.
    /// </summary>
    public string? Title { get; init; }
}
