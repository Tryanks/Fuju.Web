using System.Buffers.Binary;
using System.Text;
using Fuju;
using Fuju.Testing;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;

namespace Tryanks.Fuju.Web.Tests.Remote;

/// <summary>Connections of a served application: frame pacing, a dropped page, and two pages at once.</summary>
[TestClass]
public sealed class RemoteConnectionTests
{
    [TestMethod]
    public void EachPageKeepsItsOwnLanguageOrderRegionAndClockAcrossChanges()
    {
        var roots = new List<Node>();
        var desktop = new TestPlatform { Locale = new UiLocale("ja") };
        using var fixture = new RemoteFixture(content: () =>
        {
            Node root = UI.Text(() => ControlStrings.Current.Paste);
            roots.Add(root);
            return root;
        }, platform: desktop);
        (MemoryChannel first, RemotePlatform connection) = fixture.Connect(locale: "en-GB,12,fr-FR,en-US");
        (MemoryChannel second, RemotePlatform other) = fixture.Connect(locale: "en-US,24,en-US");
        fixture.Frame(connection);
        fixture.Frame(other);
        Assert.Contains("Coller", first.FrameText());
        Assert.Contains("Paste", second.FrameText());
        Assert.IsFalse(UiLocale.At(roots[1]).Use24HourClock);
        Assert.AreEqual("en-GB", UiLocale.At(roots[1]).Region);
        int sent = first.Sent.Count;
        int requests = second.Count(RemoteProtocol.RequestFrame);

        connection.Receive([RemoteProtocol.Locale, .. Encoding.Unicode.GetBytes("de-DE,24,es-ES,fr")]);
        fixture.Platform.DrainPosted();
        fixture.Frame(connection);
        Assert.Contains("Pegar", first.FrameText(sent));
        Assert.IsTrue(UiLocale.At(roots[1]).Use24HourClock);
        Assert.AreEqual("de-DE", UiLocale.At(roots[1]).Region);
        Assert.AreEqual("en-US", UiLocale.At(roots[2]).Language);
        Assert.AreEqual("ja", UiLocale.At(roots[0]).Language);
        Assert.AreEqual(requests, second.Count(RemoteProtocol.RequestFrame));
    }

    [TestMethod]
    public void AWindowPaintsOnlyWhenThePageAsksAndAsksOnceAtATime()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();

        Assert.AreEqual(1, channel.Count(RemoteProtocol.Welcome));
        Assert.AreEqual(1, channel.Count(RemoteProtocol.WindowCreate));
        Assert.AreEqual(0, channel.Count(RemoteProtocol.Frame), "no frame before the page's animation frame");
        Assert.AreEqual(1, channel.Count(RemoteProtocol.RequestFrame));

        fixture.Frame(connection);
        Assert.AreEqual(1, channel.Count(RemoteProtocol.Frame));
        Assert.Contains("count=0", channel.FrameText());

        // Many changes while the page has not answered: one request, and no frame until it does.
        int requests = channel.Count(RemoteProtocol.RequestFrame);
        for (int i = 0; i < 5; i++)
            fixture.App.Count.Value++;
        fixture.Platform.DrainPosted();
        Assert.AreEqual(requests + 1, channel.Count(RemoteProtocol.RequestFrame), "one request outstanding");
        for (int i = 0; i < 5; i++)
            fixture.App.Count.Value++;
        fixture.Platform.DrainPosted();
        Assert.AreEqual(requests + 1, channel.Count(RemoteProtocol.RequestFrame), "still the one request");
        Assert.AreEqual(1, channel.Count(RemoteProtocol.Frame));

        int sent = channel.Sent.Count;
        fixture.Frame(connection);
        Assert.AreEqual(2, channel.Count(RemoteProtocol.Frame), "one frame for the answer, with every change in it");
        Assert.Contains("count=10", channel.FrameText(sent));
    }

    [TestMethod]
    public void AWindowAsksThePageOnceUntilItAnswers()
    {
        // The window itself, asked many times (as Fuju's core, an animation and a delayed request may), asks the page once.
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        RemoteWindow window = connection.Windows.Single();
        int requests = channel.Count(RemoteProtocol.RequestFrame);

        window.RequestFrame();
        window.RequestFrame();
        window.RequestFrameAfter(TimeSpan.FromMilliseconds(500));
        window.RequestFrame();
        Assert.AreEqual(requests + 1, channel.Count(RemoteProtocol.RequestFrame));

        fixture.Frame(connection);
        window.RequestFrameAfter(TimeSpan.FromMilliseconds(500));
        window.RequestFrameAfter(TimeSpan.FromMilliseconds(100));
        Assert.AreEqual(requests + 2, channel.Count(RemoteProtocol.RequestFrame), "a delayed request, once");
        window.RequestFrame();
        Assert.AreEqual(requests + 3, channel.Count(RemoteProtocol.RequestFrame), "a request for now overtakes a delayed one");
        window.RequestFrame();
        Assert.AreEqual(requests + 3, channel.Count(RemoteProtocol.RequestFrame));
    }

    [TestMethod]
    public void AFrameThePageRefusedIsPaintedAgainFromNothing()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        fixture.App.Count.Value++;
        fixture.Platform.DrainPosted();
        fixture.Frame(connection);

        // The page could not apply the frame (it lost its nodes): nothing changed since, yet a frame is asked for and
        // it carries the whole window again, its text included.
        int requests = channel.Count(RemoteProtocol.RequestFrame), sent = channel.Sent.Count;
        var refusal = new byte[5];
        refusal[0] = RemoteProtocol.FrameRefused;
        BinaryPrimitives.WriteInt32LittleEndian(refusal.AsSpan(1), 1);
        connection.Receive(refusal);
        fixture.Platform.DrainPosted();
        Assert.AreEqual(requests + 1, channel.Count(RemoteProtocol.RequestFrame));
        fixture.Frame(connection);
        Assert.Contains("count=1", channel.FrameText(sent));
    }

    [TestMethod]
    public void APageThatSendsMoreThanTheApplicationTakesIsEnded()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        // A report of a field the application does not have, of 32 KB: read, queued, and dropped on the UI thread.
        byte[] report = PageMessages.Callback(Browser.Callbacks.TextField, [99, 0, 0, 0, 0, 1, 0], new string('x', RemoteProtocol.MaxPageString));
        int under = (int)(RemotePlatform.MaxQueuedPageBytes / report.Length) - 1;

        // Up to the bound, twice over: what the UI thread has taken no longer counts.
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < under; i++)
                connection.Receive(report);
            fixture.Platform.DrainPosted();
            Assert.IsFalse(connection.HasEnded);
        }

        // Past it, before the UI thread takes any: the connection ends and says why.
        for (int i = 0; i < under + 2; i++)
            connection.Receive(report);
        fixture.Platform.DrainPosted();

        Assert.IsTrue(connection.HasEnded);
        Assert.IsTrue(channel.Closed);
        Assert.Contains("more than the application has taken", ByeReason(channel.OfKind(RemoteProtocol.Bye).Single()));
        Assert.IsFalse(fixture.Platform.Windows[0].IsClosed, "the application runs on");
    }

    private static string ByeReason(byte[] bye) => System.Text.Encoding.Unicode.GetString(bye.AsSpan(3));

    [TestMethod]
    public void APageDroppedWhileAFrameIsOutstandingClosesItsWindowAndNothingElse()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        fixture.App.Count.Value++;
        fixture.Platform.DrainPosted();

        // The page goes away with a frame asked for, and a message of it arrives after (a socket drains its buffer).
        connection.Disconnected();
        connection.Receive(PageMessages.Frame(1));
        fixture.Platform.DrainPosted();

        Assert.IsTrue(connection.HasEnded);
        Assert.IsTrue(channel.Closed);
        Assert.IsTrue(connection.Windows.All(w => w.IsClosed) || connection.Windows.Count == 0);
        Assert.IsEmpty(fixture.Host.Connections);
        int frames = channel.Count(RemoteProtocol.Frame);
        fixture.App.Count.Value++;
        fixture.Platform.DrainPosted();
        Assert.AreEqual(frames, channel.Count(RemoteProtocol.Frame), "a closed window paints nothing");
        Assert.IsFalse(fixture.Platform.Windows[0].IsClosed, "the application runs on");

        // The page comes back: a new connection, a new window, painted in full.
        (MemoryChannel again, RemotePlatform second) = fixture.Connect();
        fixture.Frame(second);
        Assert.Contains("count=2", again.FrameText());
    }

    [TestMethod]
    public void TwoPagesEachHaveAWindowOfTheirOwnSizeShowingTheSameState()
    {
        using var fixture = new RemoteFixture();
        (MemoryChannel firstChannel, RemotePlatform first) = fixture.Connect(1280, 720);
        (MemoryChannel secondChannel, RemotePlatform second) = fixture.Connect(390, 844);
        Assert.HasCount(2, fixture.Host.Connections);

        RemoteWindow a = first.Windows.Single(), b = second.Windows.Single();
        Assert.AreEqual(new global::Fuju.Size(1280, 720), a.Size);
        Assert.AreEqual(new global::Fuju.Size(390, 844), b.Size);
        fixture.Frame(first);
        fixture.Frame(second);

        int firstSent = firstChannel.Sent.Count, secondSent = secondChannel.Sent.Count;
        fixture.Click(first);
        Assert.AreEqual(1, fixture.App.Count.Value, "a click in the first page");
        fixture.Frame(first);
        fixture.Frame(second);
        Assert.Contains("count=1", firstChannel.FrameText(firstSent));
        Assert.Contains("count=1", secondChannel.FrameText(secondSent), "the other page shows it as well");

        // One page leaves; the other keeps its window.
        first.Disconnected();
        fixture.Platform.DrainPosted();
        Assert.HasCount(1, fixture.Host.Connections);
        Assert.IsFalse(b.IsClosed);
        fixture.Click(second);
        Assert.AreEqual(2, fixture.App.Count.Value);
    }
}
