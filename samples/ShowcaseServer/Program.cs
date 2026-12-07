using System.Net;
using Fuju;
using Fuju.Theming;
using Showcase;
using Tryanks.Fuju.Web.Remote;

// The whole program: the application, served to every browser that opens the address, until SIGTERM or Ctrl+C.
// SHOWCASE_ADDRESS, SHOWCASE_PORT and SHOWCASE_SETTINGS say where it listens and keeps its settings (the browser checks
// set them); SHOWCASE_PUBLIC_ORIGIN and SHOWCASE_TOKEN serve it behind a reverse proxy at a stable address;
// SHOWCASE_FONT_DIRECTORIES (separated by the system's path separator, empty for none) replaces the system's font
// directories, whose files measure the text the page's fonts lack.
return RemoteBrowserServer.Run(new ShowcaseServerApp(), new RemoteBrowserOptions
{
    Address = Environment.GetEnvironmentVariable("SHOWCASE_ADDRESS") is { Length: > 0 } address ? IPAddress.Parse(address) : IPAddress.Loopback,
    Port = int.TryParse(Environment.GetEnvironmentVariable("SHOWCASE_PORT"), out int port) ? port : 0,
    SettingsPath = Environment.GetEnvironmentVariable("SHOWCASE_SETTINGS"),
    PublicOrigin = Environment.GetEnvironmentVariable("SHOWCASE_PUBLIC_ORIGIN") is { Length: > 0 } origin ? new Uri(origin) : null,
    FontDirectories = Environment.GetEnvironmentVariable("SHOWCASE_FONT_DIRECTORIES") is { } fonts
        ? fonts.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        : null,
    Token = Environment.GetEnvironmentVariable("SHOWCASE_TOKEN") is { Length: > 0 } token ? token : null,
    Started = server => Console.WriteLine($"SHOWCASE_URL {server.Url}"),
});

internal sealed class ShowcaseServerApp : App
{
    public ShowcaseServerApp() => AppTheme.Mode = ThemeMode.Light;

    protected override Window MainWindow() => Window("Showcase", new Size(1040, 720), () => new ShowcaseShell());
}
