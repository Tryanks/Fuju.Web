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
        // The application's settings are the platform's, which keeps them in memory; with SHOWCASE_SETTINGS (a file) they
        // are read from it at the start and written to it at the end, as a desktop platform keeps them across runs.
        string? settingsFile = Environment.GetEnvironmentVariable("SHOWCASE_SETTINGS") is { Length: > 0 } file ? file : null;
        using var platform = new TestPlatform(new TestOptions { Settings = ReadSettings(settingsFile) });
        int exitCode;
        using (AppSession session = App.Start(new ShowcaseHeadlessApp(), platform))
        {
            session.OpenMainWindow();
            Run(platform);
            exitCode = session.ExitCode;
        }

        if (settingsFile is not null)
            File.WriteAllLines(settingsFile, platform.Settings.Select(s => s.Key + "\t" + Escape(s.Value)));
        return exitCode;
    }

    private static Dictionary<string, string>? ReadSettings(string? file)
    {
        if (file is null || !File.Exists(file))
            return null;
        var settings = new Dictionary<string, string>();
        foreach (string line in File.ReadAllLines(file))
        {
            int tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab > 0)
                settings[line[..tab]] = Unescape(line[(tab + 1)..]);
        }

        return settings;
    }

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static string Unescape(string value)
    {
        var text = new System.Text.StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
                text.Append(value[++i] == 'n' ? '\n' : value[i]);
            else
                text.Append(value[i]);
        }

        return text.ToString();
    }

    private static void Run(TestPlatform platform)
    {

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
        // The server measures and decodes with this application's platform's text system and decoder: here the test
        // platform's, a text system that gives every glyph half an em and no decoder (the checks' --bare-server).
        var options = new RemoteBrowserOptions
        {
            Port = int.TryParse(Environment.GetEnvironmentVariable("SHOWCASE_PORT"), out int port) ? port : 0,
        };
        RemoteBrowserServer server = RemoteBrowserServer.Start(this, options);
        Console.WriteLine($"SHOWCASE_URL {server.Url}");

        // A line "quit" on standard input quits the application, as the desktop sample's does.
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
