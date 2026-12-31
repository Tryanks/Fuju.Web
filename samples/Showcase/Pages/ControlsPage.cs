using Fuju;
using Fuju.Animation;
using Fuju.Fluent;
using Fuju.Input;
using Fuju.Platform;
using Fuju.Styling;
using static Fuju.UI;

namespace Showcase;

public sealed partial class ControlsPage : Component
{
    // The page's values belong to the application, not to one window: a desktop application serving its interface to
    // browsers opens this page once per window, and a click in any of them shows in all.
    private static readonly Signal<int> s_count = new(0);
    private static readonly Signal<bool> s_switchOn = new(false);
    private static readonly Signal<bool> s_agreed = new(false);
    private static readonly Signal<int> s_radioIndex = new(0);
    private static readonly Signal<double> s_level = new(45);

    public int Count { get => s_count.Value; set => s_count.Value = value; }
    public bool SwitchOn { get => s_switchOn.Value; set => s_switchOn.Value = value; }
    public bool Agreed { get => s_agreed.Value; set => s_agreed.Value = value; }
    public int RadioIndex { get => s_radioIndex.Value; set => s_radioIndex.Value = value; }
    public double Level { get => s_level.Value; set => s_level.Value = value; }
    [State] public partial int InnerTab { get; set; }
    [State] public partial bool Presenting { get; set; }
    [State] public partial string FilesState { get; set; } = "Open=none; Save=none; Link=none";

    protected override Node Build() =>
        Row(
            Column(
                ShowcaseShell.Card(
                    "Buttons & Counter",
                    Column(
                        Row(
                            Text(() => $"Clicked {Count} times").FontSize(18).FontWeight(600).TestId("counter-value"),
                            Spacer(),
                            SubtleButton("Decrement", () =>
                            {
                                Count--;
                                Console.WriteLine($"SHOWCASE_CLICK count={Count}");
                            }).TestId("btn-dec"),
                            AccentButton("Increment", () =>
                            {
                                Count++;
                                Console.WriteLine($"SHOWCASE_CLICK count={Count}");
                            }).TestId("btn-inc"),
                            Button("Reset", () => Count = 0).TestId("btn-reset")
                        ).Gap(8).AlignItems(Align.Center),
                        Column(
                            Text("Hover & Scale Transition Card").TextStyle(FluentTextStyles.BodyStrong),
                            Text("Moves slightly up in scale smoothly on pointer hover.").TextStyle(FluentTextStyles.Caption).Color(FluentColors.TextFillColorSecondary)
                        )
                        .Padding(12)
                        .CornerRadius(8)
                        .Background(FluentColors.LayerFillColorDefault)
                        .Border(1, FluentColors.CardStrokeColorDefault)
                        .Hover(s => s.Background(FluentColors.SubtleFillColorSecondary).Scale(1.03f))
                        .Transition(StyleProperties.Background, Motion.Milliseconds(120))
                        .Transition(StyleProperties.Scale, Motion.Milliseconds(120))
                        .TestId("hover-card")
                    ).Gap(12),
                    "controls-buttons-card"),
                ShowcaseShell.Card(
                    "TabView Navigation",
                    TabView(
                        () => InnerTab,
                        i => InnerTab = i,
                        TabViewItem("Overview", () => Text("Overview tab inside TabView renders cleanly.").Padding(8)),
                        TabViewItem("Metrics", () => Text(() => $"Live slider={Level:0}, count={Count}").Padding(8))
                    ).Height(110).TestId("controls-tabview"),
                    "controls-tabview-card"),
                ShowcaseShell.Card(
                    "Full Screen",
                    FullScreenArea(() => Presenting, v => Presenting = v,
                        Row(
                            Text(() => Presenting ? "The area fills the screen" : "The area is in its place").TestId("fullscreen-state"),
                            Spacer(),
                            Button(() => Presenting ? "Leave" : "Full Screen", () => Presenting = !Presenting).TestId("fullscreen-toggle")
                        ).Padding(8).Gap(8).AlignItems(Align.Center)),
                    "controls-fullscreen-card")
            ).Gap(14).Grow().AlignItems(Align.Stretch),
            Column(
                ShowcaseShell.Card(
                    "Toggle, Check & Radio",
                    Column(
                        Row(
                            ToggleSwitch("Notifications", () => SwitchOn, v => SwitchOn = v).TestId("switch-toggle"),
                            CheckBox("Accept updates", () => Agreed, v => Agreed = v).TestId("checkbox-agree")
                        ).Gap(20).AlignItems(Align.Center),
                        RadioButtons(() => RadioIndex, i => RadioIndex = i, "Alpha", "Beta", "Gamma").TestId("radio-choice"),
                        Text(() => $"Switch={SwitchOn}; Agreed={Agreed}; Radio={RadioIndex}")
                            .TextStyle(FluentTextStyles.Caption)
                            .Color(FluentColors.TextFillColorSecondary)
                            .TestId("controls-state")
                    ).Gap(10),
                    "controls-toggles-card"),
                ShowcaseShell.Card(
                    "Slider & Progress",
                    Column(
                        Slider(() => Level, v => Level = v, 0, 100, 5).Width(280).AccessibleName("Level").TestId("slider-val"),
                        ProgressBar(() => Level).Width(280).TestId("progress-val"),
                        Row(
                            ProgressRing(() => Level).Width(28).Height(28).TestId("controls-ring"),
                            Text(() => $"Level: {Level:0}%").TextStyle(FluentTextStyles.BodyStrong).TestId("slider-status")
                        ).Gap(10).AlignItems(Align.Center)
                    ).Gap(10),
                    "controls-range-card"),
                ShowcaseShell.Card(
                    "Files & Links · Drop or paste a text file on the status",
                    Column(
                        Row(
                            Button("Open File", () => _ = OpenFile()).TestId("files-open"),
                            Button("Save File", () => _ = SaveFile()).TestId("files-save"),
                            Button("Open Link", () => _ = OpenLink()).TestId("link-open"),
                            Button("More", () => { })
                                .TestId("files-menu")
                                .MenuFlyout(
                                    MenuFlyoutItem("Open a File", () => _ = OpenFile()),
                                    MenuFlyoutItem("Save a File", () => _ = SaveFile()),
                                    MenuFlyoutItem("Open the Link", () => _ = OpenLink()))
                        ).Gap(8).AlignItems(Align.Center),
                        Text(() => FilesState)
                            .TextStyle(FluentTextStyles.Caption)
                            .Color(FluentColors.TextFillColorSecondary)
                            .TestId("files-state")
                            .Focusable()
                            .OnKeyDown(e =>
                            {
                                if (e.Matches(new KeyChord('v', KeyModifiers.Primary)) && e.Window.Clipboard is { SupportsFiles: true } clipboard)
                                {
                                    _ = PasteFiles(clipboard);
                                    e.Handled = true;
                                }
                            })
                            .DropTarget(DragEffects.Copy, DataFormat.Files)
                            .OnDrop(async e =>
                            {
                                if (await e.Data.GetFilesAsync(Unmounted) is [FileItem file, ..])
                                {
                                    string text = await file.ReadAllTextAsync(Unmounted);
                                    Report(0, $"Drop={file.Name}:{text.Length}");
                                }
                            })
                    ).Gap(10),
                    "controls-files-card")
            ).Gap(14).Grow().AlignItems(Align.Stretch)
        ).Gap(16).AlignItems(Align.Start);

    // The browser checks pick a file, save one and open a link, from the buttons and from the menu; each reports here what
    // the application got.
    private async Task OpenFile()
    {
        try
        {
            FileItem? file = await FilePicker.PickFile();
            string text = file is null ? "" : await file.ReadAllTextAsync();
            Report(0, file is null ? "Open=cancelled" : $"Open={file.Name}:{text.Length}:{text.Split('\n')[0]}");
        }
        catch (Exception e)
        {
            Report(0, "Open=" + e.GetType().Name);
        }
    }

    private async Task PasteFiles(IClipboard clipboard)
    {
        if (await clipboard.GetFilesAsync(Unmounted) is [FileItem file, ..])
        {
            string text = await file.ReadAllTextAsync(Unmounted);
            Report(0, $"Paste={file.Name}:{text.Length}");
        }
        else
        {
            Report(0, "Paste=none");
        }
    }

    private async Task SaveFile()
    {
        try
        {
            FileItem? file = await FilePicker.Save(new SaveFileOptions { SuggestedName = "showcase.txt" }, "Saved by the Showcase\n");
            string back = file is null ? "" : await file.ReadAllTextAsync();
            Report(1, file is null ? "Save=cancelled" : $"Save={file.Name}:{back.Length}");
        }
        catch (Exception e)
        {
            Report(1, "Save=" + e.GetType().Name);
        }
    }

    private async Task OpenLink() => Report(2, "Link=" + (await UriLauncher.Open("https://example.com/fuju-showcase") ? "opened" : "refused"));

    private void Report(int part, string value)
    {
        string[] parts = FilesState.Split("; ");
        parts[part] = value;
        FilesState = string.Join("; ", parts);
    }
}
