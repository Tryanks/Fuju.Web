using System.Buffers.Binary;
using Fuju;
using Fuju.Input;
using Fuju.Platform;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.Remote;
using static Fuju.UI;

namespace Tryanks.Fuju.Web.Tests.Remote;

[TestClass]
public sealed class RemoteTextFieldTests
{
    [TestMethod]
    public void AFieldsEditsReachItsBindingAndAnEditMadeOnTextTheApplicationReplacedSinceIsLeftOut()
    {
        var text = new Signal<string>("");
        Node? node = null;
        // A binding that rewrites each edit, so the application sets the field's text after every one.
        using var fixture = new RemoteFixture(content: () => node = TextField(() => text.Value, v => text.Value = v.ToUpperInvariant()).Width(200));
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);

        byte[] create = channel.OfKind(RemoteProtocol.FieldCreate).Single();
        int field = BinaryPrimitives.ReadInt32LittleEndian(create.AsSpan(1));
        Assert.AreEqual(1, BinaryPrimitives.ReadInt32LittleEndian(create.AsSpan(9)), "The field's keys go to its window.");
        Assert.AreEqual((1, 0, ""), LastText(channel), "The field starts with the document's text.");

        // The page's first edit, made on the application's first text.
        Edit(fixture, connection, field, 0, 0, "a", number: 1, texts: 1);
        Assert.AreEqual("A", text.Value);
        Assert.AreEqual((2, 1, "A"), LastText(channel), "The rewritten text, stamped with the reports read.");

        // An edit the page made before the rewritten text reached it is left out: the page applies the text and reports again.
        int sent = channel.Count(RemoteProtocol.FieldText);
        Edit(fixture, connection, field, 1, 0, "b", number: 2, texts: 1);
        Assert.AreEqual("A", text.Value);
        Assert.AreEqual(sent, channel.Count(RemoteProtocol.FieldText));

        Edit(fixture, connection, field, 1, 0, "b", number: 3, texts: 2);
        Assert.AreEqual("AB", text.Value);
        Assert.AreEqual((3, 3, "AB"), LastText(channel));

        // A report made on text the application has replaced since is left out without running what the application left
        // pending: that is the core's, when it handles a report it reads.
        text.Value = "";
        sent = channel.Count(RemoteProtocol.FieldText);
        Edit(fixture, connection, field, 2, 0, "x", number: 4, texts: 2);
        Assert.IsTrue(Reactive.HasPendingWork, "the package runs nothing pending before a report");
        Assert.AreEqual(sent, channel.Count(RemoteProtocol.FieldText));

        // A report made before the application's value reached the field: the core gives the field that value and then the
        // edit made on it, rewritten, and the page is sent only the result, as having read the report; it applies that to what was
        // typed since, which the value given first would have been applied to as well.
        Edit(fixture, connection, field, 2, 0, "x", number: 5, texts: 3);
        Assert.AreEqual("X", text.Value);
        Assert.AreEqual(sent + 1, channel.Count(RemoteProtocol.FieldText));
        Assert.AreEqual((4, 5, "X"), LastText(channel));

        // The page's focus is delivered whatever text it was reported on: the user clicked the field, which nothing the
        // application set since undoes.
        Assert.IsFalse(node!.IsFocused);
        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [field, 2, 1, 0, 0, 6, 1]));
        fixture.Platform.DrainPosted();
        Assert.IsTrue(node.IsFocused);

        // A report the protocol does not have ends the connection.
        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [field, 0, 0, 0, 1, 7, 4]));
        fixture.Platform.DrainPosted();
        Assert.IsTrue(channel.Closed);
        Assert.AreEqual("X", text.Value);
    }

    [TestMethod]
    public void ALetterTypedInTextTheApplicationReplacedReachesThePageWithTheCaretAfterIt()
    {
        var text = new Signal<string>("hello");
        using var fixture = new RemoteFixture(content: () => TextField(() => text.Value, v => text.Value = v).Width(200));
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        int field = BinaryPrimitives.ReadInt32LittleEndian(channel.OfKind(RemoteProtocol.FieldCreate).Single().AsSpan(1));
        Assert.AreEqual((1, 0, "hello"), LastText(channel));

        // The page typed "x" at 2 before the application's new text reached it: the page is sent one text, the letter at its
        // offset in the new one, and the caret after the letter, both as having read the report.
        text.Value = "Programmatic 42";
        int texts = channel.Count(RemoteProtocol.FieldText);
        Edit(fixture, connection, field, 2, 0, "x", number: 1, texts: 1);
        Assert.AreEqual("Prxogrammatic 42", text.Value);
        Assert.AreEqual(texts + 1, channel.Count(RemoteProtocol.FieldText));
        Assert.AreEqual((2, 1, "Prxogrammatic 42"), LastText(channel));
        byte[] selection = channel.OfKind(RemoteProtocol.FieldSelection).Last();
        Assert.AreEqual((1, 3, 3), (BinaryPrimitives.ReadInt32LittleEndian(selection.AsSpan(5)),
            BinaryPrimitives.ReadInt32LittleEndian(selection.AsSpan(9)), BinaryPrimitives.ReadInt32LittleEndian(selection.AsSpan(13))));
        Assert.IsTrue(channel.Sent.IndexOf(selection) > channel.Sent.IndexOf(channel.OfKind(RemoteProtocol.FieldText).Last()));
    }

    [TestMethod]
    public void AnEditTheApplicationRefusesGoesFromThePage()
    {
        // A binding that keeps its text: the core gives the field that text, stamped as having read the edit.
        var text = new Signal<string>("kept");
        using var fixture = new RemoteFixture(content: () => TextField(() => text.Value, _ => { }).Width(200));
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        int field = BinaryPrimitives.ReadInt32LittleEndian(channel.OfKind(RemoteProtocol.FieldCreate).Single().AsSpan(1));
        Edit(fixture, connection, field, 4, 0, "x", number: 1, texts: 1);
        Assert.AreEqual((2, 1, "kept"), LastText(channel));
        Assert.AreEqual(0, channel.Count(RemoteProtocol.FieldRefused), "the text says it");

        // A client that refuses and gives no text, or takes no focus: the page is told to undo the edit, which counts as a
        // text set, and hands the focus back.
        var client = new RefusingClient();
        RemoteTextField refusing = connection.Fields.Create(1, 1, client)!;
        Edit(fixture, connection, refusing.Id, 0, 0, "x", number: 2, texts: 0);
        byte[] refused = channel.OfKind(RemoteProtocol.FieldRefused).Single();
        Assert.AreEqual((refusing.Id, 1, 2), (BinaryPrimitives.ReadInt32LittleEndian(refused.AsSpan(1)),
            BinaryPrimitives.ReadInt32LittleEndian(refused.AsSpan(5)), BinaryPrimitives.ReadInt32LittleEndian(refused.AsSpan(9))));
        Edit(fixture, connection, refusing.Id, 0, 0, "y", number: 3, texts: 0);
        Assert.AreEqual(1, client.Edits, "an edit made on the refused text is left out: the page makes it again");
        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [refusing.Id, 2, 1, 0, 0, 4, 1]));
        fixture.Platform.DrainPosted();
        byte[] focus = channel.OfKind(RemoteProtocol.FieldFocus).Last();
        Assert.AreEqual((refusing.Id, (byte)0), (BinaryPrimitives.ReadInt32LittleEndian(focus.AsSpan(1)), focus[9]));
    }

    [TestMethod]
    public void APasteInAFieldTheApplicationTakesPastesInReachesItWhateverTextThePageHadAndTheTextItLeavesGoesInTheField()
    {
        var text = new Signal<string>("ab");
        int pastes = 0;
        using var fixture = new RemoteFixture(content: () => Stack(
            TextField(() => text.Value, v => text.Value = v).Width(200).OnPaste(_ => pastes++),
            TextField(() => "", _ => { }).Width(200)));
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        int[] fields = [.. channel.OfKind(RemoteProtocol.FieldCreate).Select(m => BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)))];
        bool[] reports = [.. fields.Select(id => channel.OfKind(RemoteProtocol.FieldUpdate).Last(m => BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)) == id))
            .Select(m => (BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(6)) & 256) != 0)];
        CollectionAssert.AreEqual(new[] { true, false }, reports);

        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [fields[0], 1, 1, 1, 0, 1, 1]));
        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [fields[0], 4, 0, 0, 0, 2, 0]));
        fixture.Platform.DrainPosted();
        Assert.AreEqual(1, pastes);
        byte[] read = channel.OfKind(RemoteProtocol.ClipboardRead).Single();
        var answer = new byte[RemoteProtocol.ClipboardAnswerHeader + 2];
        answer[0] = RemoteProtocol.ClipboardAnswer;
        answer[1] = answer[2] = 1;
        read.AsSpan(1, 4).CopyTo(answer.AsSpan(4));
        answer[RemoteProtocol.ClipboardAnswerHeader] = (byte)'x';
        connection.Receive(answer);
        Assert.IsTrue(SpinWait.SpinUntil(() =>
        {
            fixture.Platform.DrainPosted();
            return text.Value == "axb";
        }, 5000), text.Value);
        Assert.AreEqual((2, 2, "axb"), LastText(channel));
    }

    private sealed class RefusingClient : INativeTextFieldClient
    {
        public int Edits { get; private set; }

        public bool OnTextReplaced(int start, int length, ReadOnlySpan<char> text)
        {
            Edits++;
            return false;
        }

        public bool OnSelectionChanged(int anchor, int caret) => false;

        public bool OnFocusChanged(bool focused) => false;

        public bool OnCompositionChanged(bool composing) => false;

        public void OnPaste()
        {
        }
    }

    [TestMethod]
    public void ASyncAfterTabIsAnsweredOnceTheFocusTabMovedHasBeenSent()
    {
        Node? first = null;
        using var fixture = new RemoteFixture(content: () => Stack(
            first = TextField(() => "", _ => { }).Width(200),
            TextField(() => "", _ => { }).Width(200)));
        (MemoryChannel channel, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        int[] fields = [.. channel.OfKind(RemoteProtocol.FieldCreate).Select(m => BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)))];
        first!.Focus();
        fixture.Platform.DrainPosted();

        int from = channel.Sent.Count;
        connection.Receive(PageMessages.Callback(Browser.Callbacks.Key, [1, 0, 3, 3, 0, 0], "Tab", "Tab"));
        connection.Receive([RemoteProtocol.Sync, .. BitConverter.GetBytes(7)]);
        fixture.Platform.DrainPosted();

        List<byte[]> sent = channel.Sent[from..];
        int focused = sent.FindIndex(m => m[0] == RemoteProtocol.FieldFocus && BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(1)) == fields[1] && m[9] == 1);
        int synced = sent.FindIndex(m => m[0] == RemoteProtocol.Synced);
        Assert.IsGreaterThanOrEqualTo(0, focused, "Tab focused the second field");
        Assert.IsGreaterThan(focused, synced, "the answer comes after the focus");
        Assert.AreEqual(7, BinaryPrimitives.ReadInt32LittleEndian(sent[synced].AsSpan(1)));
    }

    [TestMethod]
    public void AnInputMethodsCompositionInTheHiddenInputReachesADrawnEditorWithItsRange()
    {
        Composer? composer = null;
        using var fixture = new RemoteFixture(content: () => composer = new Composer());
        (_, RemotePlatform connection) = fixture.Connect();
        fixture.Frame(connection);
        composer!.Focus();
        fixture.Platform.DrainPosted();

        connection.Receive(PageMessages.Callback(Browser.Callbacks.Text, [1, 1, 0, 0, 0], ""));
        connection.Receive(PageMessages.Callback(Browser.Callbacks.Text, [1, 2, 2, 1, 1], "にほ"));
        connection.Receive(PageMessages.Callback(Browser.Callbacks.Text, [1, 0, 2, 0, 0], "日本"));
        connection.Receive(PageMessages.Callback(Browser.Callbacks.Text, [1, 3, 0, 0, 0], ""));
        fixture.Platform.DrainPosted();

        CollectionAssert.AreEqual(new[] { "start", "update にほ 1+1", "text 日本", "end" }, composer.Log);
    }

    private static void Edit(RemoteFixture fixture, RemotePlatform connection, int field, int start, int removed, string inserted, int number, int texts)
    {
        connection.Receive(PageMessages.Callback(Browser.Callbacks.TextField, [field, 0, start, removed, inserted.Length, number, texts], inserted));
        fixture.Platform.DrainPosted();
    }

    /// <summary>The last text the application set: its count of texts set, the reports it had read, and the text.</summary>
    private static (int Texts, int Seen, string Text) LastText(MemoryChannel channel)
    {
        byte[] m = channel.OfKind(RemoteProtocol.FieldText).Last();
        int length = BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(13));
        var chars = new char[length];
        for (int i = 0; i < length; i++)
            chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(17 + i * 2));
        return (BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(5)), BinaryPrimitives.ReadInt32LittleEndian(m.AsSpan(9)), new string(chars));
    }

    /// <summary>An editor Fuju draws itself, which takes text through the window's text input and records it.</summary>
    private sealed class Composer : Component, ITextInputTarget
    {
        public List<string> Log { get; } = [];

        public TextInputPurpose Purpose => TextInputPurpose.Text;

        public Rect CaretBounds => new(4, 2, 1, 16);

        public bool OnTextCommand(TextCommand command, bool extendSelection) => false;

        public void OnTextInput(ReadOnlySpan<char> text) => Log.Add("text " + text.ToString());

        public void OnCompositionStart() => Log.Add("start");

        public void OnCompositionUpdate(ReadOnlySpan<char> text, int selectionStart, int selectionLength) =>
            Log.Add("update " + text.ToString() + FormattableString.Invariant($" {selectionStart}+{selectionLength}"));

        public void OnCompositionEnd() => Log.Add("end");

        protected override Node Build() => Stack().Width(100).Height(20);
    }
}
