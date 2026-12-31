using Fuju;
using Fuju.Fluent;
using Fuju.Input;
using Fuju.Platform;
using static Fuju.UI;

namespace Showcase;

public sealed partial class TextFieldsPage : Component
{
    // The application's setting: in WebAssembly kept in the page's storage under the application's id, read back after a
    // reload; in the desktop application kept where the system keeps its settings, for its own window and every page it
    // serves alike, read back after it starts again.
    private static readonly Setting<string> SavedNote = AppSettings.String("note", "");

    private TextEditorNode? _primary;
    private TextEditorNode? _second;
    private byte[] _picture = [];
    private IClipboard? _clipboard;

    [State] public partial string PrimaryText { get; set; } = "";
    [State] public partial string SecondText { get; set; } = "";
    [State] public partial string PasswordText { get; set; } = "";
    [State] public partial string MultilineText { get; set; } = "";
    [State] public partial string ScrolledText { get; set; } = "";
    [State] public partial string UpperText { get; set; } = "";
    [State] public partial string CaptionText { get; set; } = "";
    [State] public partial string Attached { get; set; } = "";
    [State] public partial int UserEditCount { get; set; }
    [State] public partial string PrimarySelection { get; set; } = "";
    [State] public partial int SelectionReads { get; set; }
    [State] public partial TextInputPurpose PrimaryPurpose { get; set; } = TextInputPurpose.Text;

    protected override Node Build() =>
        Column(
            ShowcaseShell.Card(
                "Native Browser Text Inputs",
                Column(
                    Row(
                        _primary = TextField(() => PrimaryText, v =>
                        {
                            PrimaryText = v;
                            UserEditCount++;
                        }).Header("Primary Input").AccessibleName("Primary Input").Placeholder("Type here").Width(220)
                            .InputPurpose(() => PrimaryPurpose).TestId("tf-primary"),
                        _second = TextField(() => SecondText, v => SecondText = v)
                            .Header("Second Input").AccessibleName("Second Input").Placeholder("Tab target").Width(180).TestId("tf-second"),
                        PasswordBox(() => PasswordText, v => PasswordText = v)
                            .Header("Password").AccessibleName("Password").Placeholder("Enter secret").Width(200).TestId("tf-password"),
                        TextArea(() => MultilineText, v => MultilineText = v)
                            .Header("Multiline").AccessibleName("Multiline").Placeholder("Multiline notes").Width(250).Height(92).TestId("tf-multiline")
                    ).Gap(16).AlignItems(Align.Start),
                    Row(
                        Button("Set Programmatic", () => PrimaryText = "Programmatic 42").TestId("tf-set-btn"),
                        Button("Clear Text", () => PrimaryText = "").TestId("tf-clear-btn"),
                        Button("Toggle Second", ToggleSecond).TestId("tf-toggle-second"),
                        Button("Read Selection", ReadSelection).TestId("tf-read-selection"),
                        Button("Save Note", () => SavedNote.Value = PrimaryText).TestId("tf-save-note"),
                        Button("Purpose", NextPurpose).TestId("tf-purpose"),
                        Text(() => $"Selection={PrimarySelection}; Reads={SelectionReads}; Purpose={PrimaryPurpose}; Saved=[{SavedNote.Value}]")
                            .TextStyle(FluentTextStyles.Caption)
                            .TestId("tf-state")
                    ).Gap(12).AlignItems(Align.Center),
                    Text(() => $"Mirror=[{PrimaryText}]; Edits={UserEditCount}; Second=[{SecondText}]; Multi=[{MultilineText.Replace("\n", "\\n")}]")
                        .TextStyle(FluentTextStyles.Body)
                        .TestId("tf-mirror"),
                    // A binding that rewrites what is typed and refuses digits: the field is given the rewritten text after
                    // each edit, and the text it had after a refused one.
                    Row(
                        TextField(() => UpperText, v => UpperText = v.Any(char.IsAsciiDigit) ? UpperText : v.ToUpperInvariant())
                            .AccessibleName("Upper Case").Placeholder("Typed in capitals").Width(220).TestId("tf-upper"),
                        Text(() => $"Upper=[{UpperText}]").TextStyle(FluentTextStyles.Caption).TestId("tf-upper-value"),
                        MessageField()
                    ).Gap(12).AlignItems(Align.Center),
                    // A field whose pastes the application takes: a picture or a file is attached, and text goes in the field.
                    Row(
                        TextField(() => CaptionText, v => CaptionText = v)
                            .AccessibleName("Caption").Placeholder("Paste a picture, a file or text").Width(280).TestId("tf-caption")
                            .OnPaste(Attach, PasteKinds.Text | PasteKinds.Image | PasteKinds.Files),
                        Button("Copy Picture", CopyPicture).TestId("tf-copy-picture"),
                        Text(() => $"Attached=[{Attached}]; Caption=[{CaptionText}]").TextStyle(FluentTextStyles.Caption).TestId("tf-attached")
                    ).Gap(12).AlignItems(Align.Center)
                ).Gap(14),
                "textfields-card"),
            ShowcaseShell.Card(
                "A Text Area in a Scrolled Page",
                ScrollView(
                    Column(
                        Text("The page scrolls; the keys that move the caret stay in the text area.").Height(80),
                        TextArea(() => ScrolledText, v => ScrolledText = v)
                            .AccessibleName("Scrolled Notes").Width(300).Height(80).TestId("tf-scrolled-area"),
                        Stack().Height(320)
                    ).Gap(8))
                    .Height(150)
                    .TestId("tf-scroller"),
                "textfields-scroll-card")
        ).Gap(14).AlignItems(Align.Stretch);

    private async void Attach(PasteEventArgs e)
    {
        e.Handled = true; // Before the first await: the field leaves the paste to this handler.
        if (await e.Clipboard.GetImageAsync(Unmounted) is { } picture)
        {
            (_picture, _clipboard) = (picture, e.Clipboard);
            Attached = $"picture of {picture.Length} bytes";
        }
        else if (await e.Clipboard.GetFilesAsync(Unmounted) is [var file, ..])
        {
            Attached = file.Name;
        }
        else
        {
            e.Continue(); // The field pastes the text.
        }
    }

    private async void CopyPicture()
    {
        if (_clipboard is { } clipboard)
            Attached = await clipboard.SetImageAsync(_picture) ? "copied" : "not copied";
    }

    private void ToggleSecond()
    {
        if (_second is { } second)
            second.IsEnabled = !second.IsEnabled;
    }

    private static TextEditorNode MessageField()
    {
        var draft = new InlineDocument(singleLine: true);
        draft.TryReset(new InlineFragment(InlineSegment.FromToken(new InlineToken(1, "@Ada"))));
        return TextField(draft, item => Button(item.Token.AlternativeText + " ×", () => item.TryRemove())
                .AccessibleName("Remove " + item.Token.AlternativeText).Enabled(() => item.CanRemove).TestId("tf-remove"))
            .AccessibleName("Message").Placeholder("Message").Width(280).TestId("tf-message");
    }

    // The primary field's purpose: text, then an email address, then a number, then text again.
    private void NextPurpose() => PrimaryPurpose = PrimaryPurpose switch
    {
        TextInputPurpose.Text => TextInputPurpose.Email,
        TextInputPurpose.Email => TextInputPurpose.Number,
        _ => TextInputPurpose.Text,
    };

    private void ReadSelection()
    {
        if (_primary is { } primary)
        {
            PrimarySelection = $"{primary.Selection.Anchor},{primary.Selection.Caret}";
            SelectionReads++;
        }
    }
}
