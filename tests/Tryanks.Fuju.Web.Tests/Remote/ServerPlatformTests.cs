using System.Diagnostics;
using System.Net.Sockets;
using Fuju;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.Web.Remote;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>
/// The platform of an application served with no desktop (<see cref="RemoteBrowserServer.Run"/>): its loop, the
/// application's lifetime with no window of its own, signals, settings and text.
/// </summary>
/// <remarks>
/// Each test that runs an application runs <see cref="RemoteBrowserServer.RunServer"/> on a thread of its own, the
/// application's UI thread, and acts on it by posting to its platform; the test's thread waits.
/// </remarks>
[TestClass]
public sealed class ServerPlatformTests
{
    private static readonly TimeSpan s_wait = TimeSpan.FromSeconds(10);

    // ---- The loop ----

    [TestMethod]
    public void PostedActionsRunInOrderOnTheLoopsThreadNeverInlineFromAnyThread()
    {
        using var platform = new ServerPlatform(null, []);
        var order = new List<int>();
        int loopThread = 0;
        var done = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            loopThread = Environment.CurrentManagedThreadId;
            platform.Run(static () => { });
        });

        platform.Post(() =>
        {
            order.Add(1);
            platform.Post(() => order.Add(3)); // Posted from the loop: after what is queued, not inline.
            order.Add(2);
        });
        thread.Start();
        Task.Run(() => platform.Post(() => order.Add(4))).Wait();
        platform.Post(() =>
        {
            Assert.AreEqual(loopThread, Environment.CurrentManagedThreadId);
            done.Set();
        });
        Assert.IsTrue(done.Wait(s_wait));
        platform.Quit();
        Assert.IsTrue(thread.Join(s_wait));
        // 1 and 2 together (3 was not run inline), 3 after them; 4, from another thread, anywhere after 1 and 2.
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3, 4 }, order);
        CollectionAssert.AreEqual(new[] { 1, 2 }, order.Take(2).ToArray());
    }

    [TestMethod]
    public void AnIdleLoopSleepsUntilSomethingIsPosted()
    {
        using var platform = new ServerPlatform(null, []);
        var thread = new Thread(() => platform.Run(static () => { }));
        thread.Start();
        var ran = new ManualResetEventSlim();
        platform.Post(ran.Set);
        Assert.IsTrue(ran.Wait(s_wait));

        // Nothing posted for half a second: the loop does not wake (no frames, no polling).
        long before = platform.Wakeups;
        Thread.Sleep(500);
        Assert.AreEqual(before, platform.Wakeups);

        ran.Reset();
        platform.Post(ran.Set);
        Assert.IsTrue(ran.Wait(s_wait));
        Assert.IsLessThanOrEqualTo(before + 1, platform.Wakeups);
        platform.Quit();
        Assert.IsTrue(thread.Join(s_wait));
    }

    [TestMethod]
    public void QuitEndsTheLoopAfterTheRunningActionAndDropsWhatIsQueued()
    {
        using var platform = new ServerPlatform(null, []);
        bool later = false;
        bool ready = false;
        platform.Run(() =>
        {
            ready = true;
            platform.Post(() => later = true);
            platform.Quit();
        });
        Assert.IsTrue(ready);
        Assert.IsFalse(later);
    }

    [TestMethod]
    public void NoWindowOpensOnTheServersOwnPlatform()
    {
        using var platform = new ServerPlatform(null, []);
        Assert.ThrowsExactly<NotSupportedException>(() => platform.CreateWindow(new WindowOptions("x", new Size(10, 10)), null!));
        Assert.IsNull(((IPlatform)platform).Clipboard, "a server has no clipboard of its own: a page's window has its browser's");
        Assert.IsNotInstanceOfType<IPlatformNotifications>(platform);
        Assert.IsNotInstanceOfType<IPlatformUriLauncher>(platform);
        Assert.IsFalse(((IPlatform)platform).HasWindows);
    }

    [TestMethod]
    public void AppRunStartsTheApplicationOnTheServersPlatformWithNoWindowAndReturnsItsExitCode()
    {
        using var platform = new ServerPlatform(null, []);
        var app = new ServedApp { OnStart = app => _ = app.Quit(5) };
        Assert.AreEqual(5, App.Run(app, platform));
        CollectionAssert.AreEqual(new[] { "started outside every window" }, app.Calls);
    }

    // ---- The application's lifetime ----

    [TestMethod]
    public void TheApplicationRunsWithNoWindowOfItsOwnPagesComeAndGoAndQuitTellsThoseOpen()
    {
        using var run = new ServedRun();
        Assert.IsFalse(run.OnUi(() => run.App.HasOpenWindows));

        (MemoryChannel first, RemotePlatform firstPage) = run.Connect();
        (MemoryChannel second, _) = run.Connect();
        Assert.AreEqual(2, run.OnUi(() => run.Server.ConnectionCount));
        Assert.IsFalse(run.OnUi(() => run.App.HasOpenWindows), "a page's window is not the application's own");

        // The first page leaves: its window closes, the application runs on with the other.
        run.OnUi(() => firstPage.Disconnected());
        run.OnUi(() => 0);
        Assert.AreEqual(1, run.OnUi(() => run.Server.ConnectionCount));

        (MemoryChannel third, RemotePlatform thirdPage) = run.Connect();
        run.OnUi(() => thirdPage.Disconnected());
        run.OnUi(() => 0);
        Assert.AreEqual(1, run.OnUi(() => run.Server.ConnectionCount));
        Assert.IsTrue(run.IsRunning, "the application runs on when its pages close");

        run.OnUi(() => run.App.Quit(3));
        Assert.AreEqual(3, run.ExitCode());
        Assert.AreEqual(0, first.Count(RemoteProtocol.Bye), "a page that left is not told");
        Assert.AreEqual(RemoteHost.EndedReason, ByeReason(second.OfKind(RemoteProtocol.Bye).Single()));
    }

    [TestMethod]
    public void TheApplicationRunsWithNoPageOpen()
    {
        using var run = new ServedRun();
        Thread.Sleep(200);
        Assert.IsTrue(run.IsRunning);
        Assert.AreEqual(0, run.OnUi(() => run.Server.ConnectionCount));
        run.OnUi(() => run.App.Quit());
        Assert.AreEqual(0, run.ExitCode());
    }

    [TestMethod]
    public void OnStartedRunsOnceOutsideEveryWindowBeforeTheServerListens()
    {
        var order = new List<string>();
        int listening = -1;
        var app = new ServedApp { OnStart = _ => order.Add("OnStarted") };
        using var run = new ServedRun(app: app, started: server =>
        {
            order.Add("listening");
            listening = server.Port;
        });
        CollectionAssert.AreEqual(new[] { "OnStarted", "listening" }, order, "no page can connect before OnStarted has run");
        CollectionAssert.AreEqual(new[] { "started outside every window" }, app.Calls);
        Assert.IsGreaterThan(0, listening);
        run.Connect();
        Assert.AreEqual(1, app.Calls.Count, "a page's window opening does not start the application again");
    }

    [TestMethod]
    public void AnEffectOfTheApplicationsRunsWithNoPageOpen()
    {
        var count = new Signal<int>(0);
        var seen = new List<int>();
        var app = new ServedApp { OnStart = _ => Effect.Start(() => seen.Add(count.Value)) };
        using var run = new ServedRun(app: app);
        Assert.AreEqual(0, run.OnUi(() => run.Server.ConnectionCount));

        run.OnUi(() => count.Value = 1);
        run.OnUi(() => 0); // the flush the change posted runs before this
        CollectionAssert.AreEqual(new[] { 0, 1 }, run.OnUi(() => seen.ToArray()));

        // And again after a page came and went.
        (_, RemotePlatform page) = run.Connect();
        run.OnUi(() => page.Disconnected());
        run.OnUi(() => count.Value = 2);
        run.OnUi(() => 0);
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, run.OnUi(() => seen.ToArray()));
    }

    [TestMethod]
    public void APortThatCannotBeListenedOnIsThrownFromRunAndTheApplicationEnds()
    {
        using var taken = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        taken.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        taken.Listen(1);
        int port = ((System.Net.IPEndPoint)taken.LocalEndPoint!).Port;
        var app = new ServedApp();
        int ended = 0;
        app.Ending += () => ended++;

        SocketException error = Assert.ThrowsExactly<SocketException>(() =>
            new ServedRun(new RemoteBrowserOptions { Port = port }, app: app).Dispose());
        Assert.AreEqual(SocketError.AddressAlreadyInUse, error.SocketErrorCode);
        CollectionAssert.AreEqual(new[] { "started outside every window" }, app.Calls, "OnStarted ran before listening was tried");
        Assert.AreEqual(1, ended, "the application ended");
        Assert.ThrowsExactly<InvalidOperationException>(() => App.Current, "no application runs any more");
    }

    [TestMethod]
    public void StartFromAnApplicationWithNoWindowOfItsOwnSaysToCallRun()
    {
        InvalidOperationException? error = null;
        var app = new ServedApp
        {
            OnStart = app =>
            {
                try
                {
                    RemoteBrowserServer.Start(app, null, RemoteBrowserServerTests.Assets());
                }
                catch (InvalidOperationException e)
                {
                    error = e;
                }
            },
        };
        using var run = new ServedRun(app: app);
        Assert.IsNotNull(error);
        StringAssert.Contains(error.Message, "RemoteBrowserServer.Run(app, options)");
        Assert.IsTrue(run.IsRunning);
    }

    [TestMethod]
    public void SigtermQuitsTheApplicationAndTellsItsPages()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows has no kill(1).");
        using var run = new ServedRun(handleSignals: true);
        (MemoryChannel page, _) = run.Connect();
        using (Process kill = Process.Start("kill", ["-TERM", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]))
            kill.WaitForExit();
        Assert.AreEqual(0, run.ExitCode());
        Assert.AreEqual(RemoteHost.EndedReason, ByeReason(page.OfKind(RemoteProtocol.Bye).Single()));
    }

    [TestMethod]
    public void APageThatSendsWhatTheApplicationDoesNotUnderstandIsEndedAndTheOthersRunOn()
    {
        using var run = new ServedRun();
        (MemoryChannel bad, RemotePlatform badPage) = run.Connect();
        (MemoryChannel good, RemotePlatform goodPage) = run.Connect();

        badPage.Receive([0xEE, 1, 2, 3]);
        run.OnUi(() => 0); // the failure is posted; this runs after it
        Assert.IsTrue(badPage.HasEnded);
        StringAssert.StartsWith(ByeReason(bad.OfKind(RemoteProtocol.Bye).Single()), "The page sent a message this application does not understand");

        Assert.IsTrue(run.IsRunning);
        Assert.IsTrue(run.OnUi(() => goodPage.IsOpen));
        Assert.AreEqual(1, run.OnUi(() => run.Server.ConnectionCount));
        (MemoryChannel later, _) = run.Connect();
        Assert.AreEqual(1, later.Count(RemoteProtocol.Welcome), "a page that comes later is served");

        run.OnUi(() => run.App.Quit());
        Assert.AreEqual(0, run.ExitCode());
        Assert.AreEqual(RemoteHost.EndedReason, ByeReason(good.OfKind(RemoteProtocol.Bye).Single()));
    }

    [TestMethod]
    public void APageWhoseConnectionBreaksInTheMiddleOfAMessageLosesOnlyItsWindow()
    {
        using var run = new ServedRun();
        (MemoryChannel good, RemotePlatform goodPage) = run.Connect();

        int port = run.Server.Port;
        string host = $"127.0.0.1:{port}";
        (string head, NetworkStream stream) = Task.Run(() => RemoteBrowserServerTests.RequestAsync(
            port, "/socket?t=" + run.Server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
        StringAssert.StartsWith(head, "HTTP/1.1 101");
        stream.Write(RemoteBrowserServerTests.ClientFrame(PageMessages.Hello(400, 300)));
        Assert.IsTrue(SpinWait.SpinUntil(() => run.OnUi(() => run.Server.ConnectionCount) == 2, s_wait));

        // A binary frame that says 200 bytes follow, then 10 of them, then the connection ends.
        byte[] frame = RemoteBrowserServerTests.ClientFrame(new byte[200]);
        stream.Write(frame.AsSpan(0, 18));
        stream.Flush();
        stream.Socket.Close();
        stream.Dispose();

        Assert.IsTrue(SpinWait.SpinUntil(() => run.OnUi(() => run.Server.ConnectionCount) == 1, s_wait));
        Assert.IsTrue(run.IsRunning);
        Assert.IsTrue(run.OnUi(() => goodPage.IsOpen));
        run.OnUi(() => run.App.Quit());
        Assert.AreEqual(0, run.ExitCode());
        Assert.AreEqual(RemoteHost.EndedReason, ByeReason(good.OfKind(RemoteProtocol.Bye).Single()));
    }

    [TestMethod]
    public void AnExceptionInTheApplicationsCodeEndsItTellsThePagesAndIsThrownFromRun()
    {
        using var run = new ServedRun();
        (MemoryChannel page, _) = run.Connect();
        run.Platform.Post(() => throw new InvalidOperationException("the application's bug"));
        Exception error = run.Failure();
        Assert.AreEqual("the application's bug", error.Message);
        Assert.AreEqual(RemoteHost.EndedReason, ByeReason(page.OfKind(RemoteProtocol.Bye).Single()));
    }

    // ---- Settings ----

    [TestMethod]
    public void SettingsAreKeptInTheFileGivenAcrossRuns()
    {
        string directory = Path.Combine(Path.GetTempPath(), "fuju-web-settings-" + Guid.NewGuid().ToString("N"));
        string file = RemoteBrowserServer.SettingsFile(directory + Path.DirectorySeparatorChar)!;
        Assert.AreEqual(Path.Combine(directory, "settings.json"), file);
        try
        {
            var settings = new ServerSettings(file);
            settings.Write("note", "line one\n\"two\"");
            settings.Write("gone", "x");
            settings.Write("gone", null);
            Assert.IsTrue(settings.LastWriteStored);
            Assert.IsFalse(File.Exists(file + ".tmp"));

            var again = new ServerSettings(file);
            Assert.AreEqual("line one\n\"two\"", again.Read("note"));
            Assert.IsNull(again.Read("gone"));
            Assert.IsNull(RemoteBrowserServer.SettingsFile(""), "an empty path keeps the settings for the run");
            Assert.AreEqual("/x/s.json", RemoteBrowserServer.SettingsFile("/x/s.json"));
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [TestMethod]
    public void AppSettingsOfThePagesAreTheServersFile()
    {
        string file = Path.Combine(Path.GetTempPath(), "fuju-web-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var run = new ServedRun(new RemoteBrowserOptions { SettingsPath = file }))
            {
                run.Connect();
                run.OnUi(() => AppSettings.String("greeting", "none").Value = "hello");
                run.OnUi(() => run.App.Quit());
                run.ExitCode();
            }

            Assert.AreEqual("hello", new ServerSettings(file).Read("greeting"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    // ---- Text ----

    [TestMethod]
    public void TextThePagesFontsLackIsMeasuredWithTheFontFilesOfTheDirectoriesGiven()
    {
        string fonts = Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/fonts");
        using var withFonts = new ServerPlatform(null, [fonts]);
        using var without = new ServerPlatform(null, []);

        // The bundled font in a directory: HarfRust measures Latin text in it, an i far narrower than the estimate of a letter.
        float measured = Width(withFonts.TextSystem, "iiii", 20);
        float estimated = Width(without.TextSystem, "iiii", 20);
        Assert.AreEqual(MeasuredFallbackGlyphs.Estimate("iiii", 20), estimated, 0.01f, "no font: estimated by script");
        Assert.IsGreaterThan(0f, measured);
        Assert.IsLessThan(estimated / 2, measured);
        Assert.AreEqual(40f, Width(without.TextSystem, "漢字", 20), 0.01f, "an ideograph without a font: an em");
    }

    // ---- Who may connect ----

    [TestMethod]
    public void AGivenTokenAndPublicOriginMakeTheAddressAndOnlyThatOriginsPageConnects()
    {
        using var run = new ServedRun(new RemoteBrowserOptions
        {
            Token = "a-stable-token-of-24-chars",
            PublicOrigin = new Uri("https://apps.example.com/showcase"),
        });
        RemoteBrowserServer server = run.Server;
        Assert.AreEqual("https://apps.example.com/showcase/?t=a-stable-token-of-24-chars", server.Url.AbsoluteUri);
        int port = server.Port;
        string t = "?t=" + server.Token;

        // A proxy forwards the public name or its own: neither is refused on the loopback address.
        Assert.AreEqual(200, Status(port, "/" + t, "apps.example.com"));
        Assert.AreEqual(200, Status(port, "/" + t, $"127.0.0.1:{port}"));
        Assert.AreEqual(403, Status(port, "/", "apps.example.com"), "the token is still required");
        Assert.AreEqual(403, Status(port, "/socket" + t, "apps.example.com", RemoteBrowserServerTests.Upgrade("http://apps.example.com")));
        Assert.AreEqual(403, Status(port, "/socket" + t, "apps.example.com", RemoteBrowserServerTests.Upgrade("https://evil.example")));
        Assert.AreEqual(101, Status(port, "/socket" + t, "apps.example.com", RemoteBrowserServerTests.Upgrade("https://apps.example.com")));

        Assert.ThrowsExactly<ArgumentException>(() => RemoteBrowserServer.RunServer(new ServedApp(), new RemoteBrowserOptions { Token = "short" },
            RemoteBrowserServerTests.Assets(), TimeSpan.FromSeconds(20), false, null));
    }

    [TestMethod]
    public void APagePastTheMostConnectionsIsToldSoAndTheOthersStay()
    {
        using var run = new ServedRun(new RemoteBrowserOptions { MaxConnections = 1 });
        RemoteBrowserServer server = run.Server;
        string host = $"127.0.0.1:{server.Port}";
        (string head, NetworkStream first) = Task.Run(() =>
            RemoteBrowserServerTests.RequestAsync(server.Port, "/socket?t=" + server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
        StringAssert.StartsWith(head, "HTTP/1.1 101");
        (head, NetworkStream second) = Task.Run(() =>
            RemoteBrowserServerTests.RequestAsync(server.Port, "/socket?t=" + server.Token, host, RemoteBrowserServerTests.Upgrade("http://" + host))).GetAwaiter().GetResult();
        StringAssert.StartsWith(head, "HTTP/1.1 101");
        using (first)
        using (second)
        {
            Assert.AreEqual(RemoteBrowserServer.FullReason, RemoteServicesTests.ReadBye(second));
            Assert.AreEqual(1, server.ChannelCount);
            run.OnUi(() => run.App.Quit());
            run.ExitCode();
            Assert.AreEqual(RemoteHost.EndedReason, RemoteServicesTests.ReadBye(first));
        }
    }

    [TestMethod]
    public void TheRandomTokenComesFromTheSystemsGeneratorWithoutOpenSsl()
    {
        byte[] a = RemoteBrowserServer.RandomBytes(18), b = RemoteBrowserServer.RandomBytes(18);
        Assert.HasCount(18, a);
        CollectionAssert.AreNotEqual(a, b);
        Assert.IsFalse(a.All(x => x == 0));
    }

    // ---- Helpers ----

    private static int Status(int port, string target, string host, params string[] headers) => Task.Run(async () =>
    {
        (string head, NetworkStream stream) = await RemoteBrowserServerTests.RequestAsync(port, target, host, headers);
        await stream.DisposeAsync();
        return int.Parse(head.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
    }).GetAwaiter().GetResult();

    private static float Width(ITextSystem text, string value, float size)
    {
        var buffer = new GlyphBuffer();
        FontId font = text.ResolveFont(new FontDescriptor(null, 400, false));
        text.ShapeRun(value, new ShapingRun(0, value.Length, font, size, 0, null), buffer);
        return buffer.RunWidths[buffer.RunCount - 1];
    }

    private static string ByeReason(byte[] bye) => System.Text.Encoding.Unicode.GetString(bye.AsSpan(3));

    private sealed class ServedApp : App
    {
        public readonly List<string> Calls = [];

        public Action<ServedApp>? OnStart { get; init; }

        protected override Window MainWindow() => new("Served", new Size(320, 200), () => UI.Text("served"));

        protected override void OnStarted()
        {
            try
            {
                _ = AppWindow.Current;
                Calls.Add("started in a window");
            }
            catch (InvalidOperationException)
            {
                Calls.Add("started outside every window");
            }

            OnStart?.Invoke(this);
        }
    }

    /// <summary>An application served on a thread of its own until it ends.</summary>
    private sealed class ServedRun : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _started = new();
        private int _exitCode = int.MinValue;
        private Exception? _failure;

        public ServedRun(RemoteBrowserOptions? options = null, bool handleSignals = false, ServedApp? app = null,
            Action<RemoteBrowserServer>? started = null)
        {
            App = app ?? new ServedApp();
            string assets = RemoteBrowserServerTests.Assets();
            options ??= new RemoteBrowserOptions();
            options = new RemoteBrowserOptions
            {
                Address = options.Address,
                Port = options.Port,
                Token = options.Token,
                PublicOrigin = options.PublicOrigin,
                MaxConnections = options.MaxConnections,
                SettingsPath = options.SettingsPath ?? "",
                FontDirectories = options.FontDirectories ?? [],
                Started = server =>
                {
                    Server = server;
                    started?.Invoke(server);
                    _started.Set();
                },
            };
            _thread = new Thread(() =>
            {
                try
                {
                    _exitCode = RemoteBrowserServer.RunServer(App, options, assets, TimeSpan.FromSeconds(20), handleSignals, p => Platform = p);
                }
                catch (Exception e)
                {
                    _failure = e;
                }
                finally
                {
                    _started.Set();
                }
            }) { Name = "Served application" };
            _thread.Start();
            Assert.IsTrue(_started.Wait(s_wait));
            if (_failure is not null)
                throw _failure;
        }

        public ServedApp App { get; }

        public ServerPlatform Platform { get; private set; } = null!;

        public RemoteBrowserServer Server { get; private set; } = null!;

        public bool IsRunning => _thread.IsAlive;

        /// <summary>Runs <paramref name="work"/> on the application's thread and waits for it.</summary>
        public T OnUi<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Platform.Post(() =>
            {
                try
                {
                    done.SetResult(work());
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            });
            Assert.IsTrue(done.Task.Wait(s_wait), "the application's thread did not run it");
            return done.Task.Result;
        }

        public void OnUi(Action work) => OnUi(() =>
        {
            work();
            return 0;
        });

        /// <summary>A page that has said hello, its window open.</summary>
        public (MemoryChannel Channel, RemotePlatform Page) Connect()
        {
            var channel = new MemoryChannel();
            RemotePlatform page = OnUi(() => Server.Host.Connect(channel));
            page.Receive(PageMessages.Hello(400, 300));
            OnUi(() => 0); // The hello is posted; this runs after it.
            Assert.IsTrue(OnUi(() => page.IsOpen));
            return (channel, page);
        }

        public int ExitCode()
        {
            Assert.IsTrue(_thread.Join(s_wait), "the application did not end");
            if (_failure is not null)
                throw _failure;
            return _exitCode;
        }

        public Exception Failure()
        {
            Assert.IsTrue(_thread.Join(s_wait), "the application did not end");
            return _failure ?? throw new AssertFailedException("the application ended without an exception");
        }

        public void Dispose()
        {
            if (_thread.IsAlive)
            {
                Platform.Post(() => _ = App.Quit());
                _thread.Join(s_wait);
            }
        }
    }
}
