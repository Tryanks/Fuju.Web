using System.Diagnostics;
using Fuju;
using Fuju.Testing;
using Fuju.Theming;
using Tryanks.Fuju.Web.Remote;

namespace Showcase;

/// <summary>
/// The Showcase on <see cref="TestPlatform"/>, serving its pages to browsers. The platform has no event loop of its own:
/// this program is it, running what is posted to the UI thread (the server's connections post every page message there,
/// as on a desktop platform) as soon as it is posted, and giving the application's own window its frames on a
/// 16-millisecond clock. Everything the server does is what it does under a desktop platform; only the desktop window is
/// not on a screen.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    private static int Main()
    {
        using var platform = new TestPlatform();
        using AppSession session = App.Start(new ShowcaseHeadlessApp(), platform);
        session.OpenMainWindow();

        var clock = Stopwatch.StartNew();
        TimeSpan lastFrame = TimeSpan.Zero;
        while (!platform.QuitRequested)
        {
            TimeSpan untilFrame = lastFrame + FrameInterval - clock.Elapsed;
            if (untilFrame > TimeSpan.Zero)
                platform.WaitForPost(untilFrame);
            platform.DrainPosted();

            TimeSpan now = clock.Elapsed;
            if (now - lastFrame < FrameInterval)
                continue;
            TimeSpan elapsed = now - lastFrame;
            lastFrame = now;
            foreach (TestWindow window in platform.Windows.ToArray())
                Frame(window, elapsed);
        }

        return session.ExitCode;
    }

    /// <summary>The window's next frame, if it asked for one now or for one that is now due; its clock follows the real one.</summary>
    private static void Frame(TestWindow window, TimeSpan elapsed)
    {
        if (window.IsClosed)
            return;
        if (window.FramePending)
            window.Frame(elapsed);
        else if (window.DelayedFrameAt is { } due && due <= window.Now + elapsed)
            window.Wait(due - window.Now, limit: 400);
    }
}

internal sealed class ShowcaseHeadlessApp : App
{
    public ShowcaseHeadlessApp() => AppTheme.Mode = ThemeMode.Light;

    protected override Window MainWindow() => Window("Showcase", new Size(1040, 720), () => new ShowcaseShell());

    protected override void OnStarted()
    {
        var options = new RemoteBrowserOptions
        {
            Port = int.TryParse(Environment.GetEnvironmentVariable("SHOWCASE_PORT"), out int port) ? port : 0,
        };
        RemoteBrowserServer server = RemoteBrowserServer.Start(this, options);
        Console.WriteLine($"SHOWCASE_URL {server.Url}");
    }
}
