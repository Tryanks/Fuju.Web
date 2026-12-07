using Fuju;
using Fuju.Theming;
#if SERVE_BROWSERS
using Tryanks.Fuju.Web.Remote;
#endif
using static Fuju.UI;

namespace Showcase;

[Main]
public sealed class ShowcaseDesktopApp : App
{
#if SERVE_BROWSERS
    private RemoteBrowserServer? _server;
#endif

    public ShowcaseDesktopApp() => AppTheme.Mode = ThemeMode.Light;

    protected override Window MainWindow() => Window("Showcase", new Size(1040, 720), () => new ShowcaseShell());

    protected override void OnStarted()
    {
#if SERVE_BROWSERS
        // The address and port come from the environment so that the browser checks can pick them; by default the server
        // listens on the loopback address on a free port. Text the page's fonts lack and images are measured and decoded
        // by the system's own text system and decoder, which this application's platform has.
        var options = new RemoteBrowserOptions
        {
            Address = Environment.GetEnvironmentVariable("SHOWCASE_ADDRESS") is { Length: > 0 } address
                ? System.Net.IPAddress.Parse(address)
                : System.Net.IPAddress.Loopback,
            Port = int.TryParse(Environment.GetEnvironmentVariable("SHOWCASE_PORT"), out int port) ? port : 0,
#if SHOWCASE_APPLE
            FallbackTextSystem = new global::Fuju.Apple.Typography.CoreTextSystem(),
            ImageDecoder = new global::Fuju.Apple.Imaging.ImageIODecoder(),
#elif SHOWCASE_WINDOWS
            FallbackTextSystem = new global::Fuju.Windows.Typography.DirectWriteTextSystem(),
            ImageDecoder = new global::Fuju.Windows.Imaging.WicDecoder(),
#elif SHOWCASE_LINUX
            FallbackTextSystem = new global::Fuju.Linux.Typography.LinuxTextSystem(),
            ImageDecoder = new global::Fuju.Imaging.NativeImageDecoder(),
#endif
        };
        _server = RemoteBrowserServer.Start(this, options);
        Console.WriteLine($"SHOWCASE_URL {_server.Url}");
#endif
        // A line "quit" on standard input quits as Cmd+Q or the last window's close would: the browser checks quit the
        // application this way while pages are open.
        AppWindow main = AppWindow.Current;
        new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line)
            {
                if (line.Trim() == "quit")
                    main.Post(() => _ = Quit());
            }
        }) { IsBackground = true, Name = "Showcase standard input" }.Start();
    }
}
