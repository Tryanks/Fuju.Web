using Fuju.Platform;
using Tryanks.Fuju.Web.TextFields;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The native text fields of a served page: each is an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c> of the page,
/// made and changed by the page's core as in WebAssembly, whose edits, selection, focus and compositions come back as
/// <see cref="Interop.Browser.Callbacks.TextField"/> callbacks.
/// </summary>
/// <remarks>
/// <para>
/// The field's text and selection live in the page, which edits them without waiting for the application: typing never
/// waits for a round trip. What the application sets reaches the page later, after the user may have typed more, so
/// both sides count:
/// </para>
/// <list type="bullet">
/// <item>The page numbers every report it sends (one count for the page), and stamps each with how many texts the
/// application had set in that field when the page made it. The application reads the reports in order and remembers
/// the number of the last (<see cref="Seen"/>).</item>
/// <item>The application stamps each text it sets with its own count of texts set in that field and with
/// <see cref="Seen"/>. It ignores a report of the field's text, selection or composition stamped with an older count of
/// texts: the page made it on text the application has since replaced, and the page reports again what it holds once
/// it has the new text. The focus and a paste are read whatever the count.</item>
/// <item>A text whose stamp says the application had read all the field's edits is set as in WebAssembly. Otherwise the
/// application set it without knowing what the user typed since: the page undoes those edits to find the text the
/// application changed, applies the same change (the part of the text the application replaced) to what it holds now,
/// moved past what the user typed, and reports the result as an edit of the application's text. So an echo of older
/// text changes nothing and keeps what was typed after it, and a change (a field emptied after Enter, a value the
/// binding rewrote) applies and keeps the letters typed after it.</item>
/// <item>A selection or focus the application sets is ignored when the page has reported a selection or edit of that
/// field (a focus change of any field, for the focus) the application had not read: what the user did since wins.</item>
/// </list>
/// <para>
/// A report is an event of the window (<see cref="INativeTextFieldClient"/>): the core first runs the work the
/// application left pending, which may give the field another text (a binding's value set since the last frame, which on
/// a served page waits for the page), then reads the report in that text, applying an edit there and giving the field
/// the result, or giving up a selection or a change the input method composed. What the core gives the field while it
/// handles the report is held and sent once it has, the last text and selection only, stamped as having read the
/// report: the field's text after the report, which the page then applies to what the user typed since.
/// </para>
/// <para>
/// The core answers whether it took a report. Where it gave an edit up it has given the field its own text; if it gave
/// none, the page is told to undo the edit (<see cref="RemoteProtocol.FieldRefused"/>), which counts as a text set. A
/// focus the editor did not take goes back to the window.
/// </para>
/// </remarks>
internal sealed class RemoteTextFields(RemotePlatform platform)
{
    private readonly Dictionary<int, RemoteTextField> _fields = [];
    private int _nextId;

    /// <summary>The number of the last field report read from the page.</summary>
    internal int Seen { get; private set; }

    internal RemotePlatform Platform => platform;

    /// <summary>A field the frames of <paramref name="surfaceId"/> place, whose keys go to window <paramref name="rootWindowId"/>.</summary>
    public RemoteTextField? Create(int surfaceId, int rootWindowId, INativeTextFieldClient client)
    {
        if (platform.HasEnded)
            return null;
        int id = ++_nextId;
        var field = new RemoteTextField(this, id, surfaceId, rootWindowId, client);
        _fields.Add(id, field);
        return field;
    }

    internal void Remove(int id) => _fields.Remove(id);

    /// <summary>
    /// A report of a field: field, kind (0 an edit: start, removed length, inserted length and the text; 1 the selection:
    /// anchor, caret; 2 the focus; 3 a composition started or ended; 4 a paste the application takes), the report's
    /// number and the count of texts set the page had applied.
    /// </summary>
    public void Deliver(PageCallback callback)
    {
        int id = callback.Int(0), kind = callback.Int(1), number = callback.Int(5), texts = callback.Int(6);
        if (kind is < 0 or > 4 || callback.Strings.Length != (kind == 0 ? 1 : 0))
        {
            platform.Fail("A malformed text field report.");
            return;
        }

        if (number > Seen)
            Seen = number;
        if (_fields.TryGetValue(id, out RemoteTextField? field))
            field.Deliver(kind, callback.Int(2), callback.Int(3), kind == 0 ? callback.Strings[0] : null, texts);
    }
}

/// <summary>A native text field of a served page (<see cref="RemoteTextFields"/>).</summary>
internal sealed class RemoteTextField : IDomTextField
{
    private readonly RemoteTextFields _fields;
    private readonly INativeTextFieldClient _client;
    private int _texts;
    private bool _disposed;

    // While the core handles one of this field's reports: what it gives the field, sent once it has.
    private bool _delivering;
    private string? _heldText;
    private (int Anchor, int Caret)? _heldSelection;

    public RemoteTextField(RemoteTextFields fields, int id, int surfaceId, int rootWindowId, INativeTextFieldClient client)
    {
        _fields = fields;
        _client = client;
        Id = id;
        Writer.Start(RemoteProtocol.FieldCreate).I32(id).I32(surfaceId).I32(rootWindowId);
        Send();
    }

    /// <inheritdoc/>
    public int Id { get; }

    /// <inheritdoc/>
    public string InputTag { get; private set; } = "input";

    /// <inheritdoc/>
    public string InputType { get; private set; } = "text";

    private MessageWriter Writer => _fields.Platform.Writer;

    public void Update(in NativeTextFieldState state)
    {
        if (_disposed)
            return;
        DomFieldStyle style = DomFieldStyle.From(_fields.Platform.TextSystem, state);
        InputTag = style.InputTag;
        InputType = style.InputType;
        Writer.Start(RemoteProtocol.FieldUpdate).I32(Id).U8((int)state.Purpose).U16(style.Flags).I32(state.LengthLimit).U16(style.Weight)
            .I32(unchecked((int)style.Foreground)).I32(unchecked((int)style.SelectionBackground)).I32(unchecked((int)style.CaretColor))
            .U8((int)state.Alignment).F32(state.FontSize).F32(state.LineHeight).F32(state.LetterSpacing).String(style.CssFamily).String(style.Language ?? "")
            .String(style.Features).String(style.Variations);
        Send();
    }

    public void SetText(ReadOnlySpan<char> text)
    {
        if (_disposed)
            return;
        if (_delivering)
        {
            _heldText = text.ToString();
            _heldSelection = null;
            return;
        }

        SendText(text);
    }

    private void SendText(ReadOnlySpan<char> text)
    {
        _texts++;
        Writer.Start(RemoteProtocol.FieldText).I32(Id).I32(_texts).I32(_fields.Seen).I32(text.Length).Chars(text);
        Send();
    }

    private void SendRefused()
    {
        _texts++;
        Writer.Start(RemoteProtocol.FieldRefused).I32(Id).I32(_texts).I32(_fields.Seen);
        Send();
    }

    public void SetSelection(int anchor, int caret)
    {
        if (_disposed)
            return;
        if (_delivering)
        {
            _heldSelection = (anchor, caret);
            return;
        }

        SendSelection(anchor, caret);
    }

    private void SendSelection(int anchor, int caret)
    {
        Writer.Start(RemoteProtocol.FieldSelection).I32(Id).I32(_fields.Seen).I32(anchor).I32(caret);
        Send();
    }

    public void SetFocused(bool focused)
    {
        if (_disposed)
            return;
        Writer.Start(RemoteProtocol.FieldFocus).I32(Id).I32(_fields.Seen).U8(focused ? 1 : 0);
        Send();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _fields.Remove(Id);
        Writer.Start(RemoteProtocol.FieldDestroy).I32(Id);
        Send();
    }

    internal void Deliver(int kind, int a, int b, string? text, int texts)
    {
        // Made on text this application has replaced since: the page reports again once it has the new text. The focus
        // and a paste, which the page reports once, count whatever the text.
        if (_disposed || kind is not (2 or 4) && texts != _texts)
            return;

        // The core may give the field the pending work's text and then the report's result: only the last is sent, as one
        // text the page applies to what was typed since; two would each be applied to it.
        _delivering = true;
        bool refused = false;
        try
        {
            switch (kind)
            {
                case 0:
                    refused = !_client.OnTextReplaced(Math.Max(0, a), Math.Max(0, b), text);
                    break;
                case 1:
                    _client.OnSelectionChanged(Math.Max(0, a), Math.Max(0, b));
                    break;
                case 2:
                    if (!_client.OnFocusChanged(a != 0) && a != 0)
                        SetFocused(false);
                    break;
                case 3:
                    _client.OnCompositionChanged(a != 0);
                    break;
                case 4:
                    _client.OnPaste();
                    break;
            }
        }
        finally
        {
            _delivering = false;
            string? held = _heldText;
            (int Anchor, int Caret)? selection = _heldSelection;
            _heldText = null;
            _heldSelection = null;
            if (!_disposed)
            {
                if (held is not null)
                    SendText(held);
                else if (refused)
                    SendRefused();
                if (selection is { } s)
                    SendSelection(s.Anchor, s.Caret);
            }
        }
    }

    private void Send() => _fields.Platform.Send(Writer.Written);
}
