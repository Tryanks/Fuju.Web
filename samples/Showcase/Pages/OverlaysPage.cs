using Fuju;
using Fuju.Fluent;
using static Fuju.UI;

namespace Showcase;

public sealed partial class OverlaysPage : Component
{
    [State] public partial string MenuChoice { get; set; } = "None";
    [State] public partial string DialogAnswer { get; set; } = "None";
    [State] public partial bool SecondaryOpen { get; set; }
    [State] public partial int SecondaryCount { get; set; }
    [State] public partial string Note { get; set; } = "";

    protected override Node Build() =>
        Column(
            ShowcaseShell.Card(
                "Popups, Menus, ToolTips, Dialogs & Secondary Window",
                Column(
                    Row(
                        Button("Open Menu", () => { })
                            .TestId("menu-btn")
                            .MenuFlyout(
                                MenuFlyoutItem("Action A", () => MenuChoice = "Action A"),
                                MenuFlyoutSeparator(),
                                MenuFlyoutItem("Action B", () => MenuChoice = "Action B")),
                        Button("Tooltip Target", () => { })
                            .TestId("tooltip-btn")
                            .ToolTip("Helpful tooltip text"),
                        Button("Open Dialog", OpenDialogAsync).TestId("dialog-btn"),
                        Button("Note")
                            .TestId("note-btn")
                            .Flyout(() => TextField(() => Note, v => Note = v).AccessibleName("Note").Width(180).TestId("note-field"),
                                FlyoutPlacement.Bottom),
                        ToggleSwitch("Secondary Window", () => SecondaryOpen, v => SecondaryOpen = v).TestId("secondary-switch")
                    ).Gap(14).AlignItems(Align.Center),
                    Text(() => $"Menu={MenuChoice}; Dialog={DialogAnswer}; Sec={SecondaryCount}; Note={Note}")
                        .TextStyle(FluentTextStyles.Body)
                        .TestId("overlay-status")
                ).Gap(14),
                "overlays-card"),
            ShowWindow(
                () => SecondaryOpen,
                new Window("Secondary Window", new Size(340, 180), () =>
                    Column(
                        Text(() => $"Secondary clicks: {SecondaryCount}").FontSize(16).TestId("secondary-text"),
                        Row(
                            Button("Click Secondary", () => SecondaryCount++).TestId("secondary-click"),
                            Button("Close Secondary", () => SecondaryOpen = false).TestId("secondary-close")
                        ).Gap(8)
                    ).Padding(20).Gap(12)),
                closed: () => SecondaryOpen = false)
        ).AlignItems(Align.Stretch);

    private async Task OpenDialogAsync()
    {
        ContentDialogResult res = await Dialog.Show(
            "Confirm Action",
            "Proceed with DOM rendering?",
            primary: "Confirm",
            close: "Cancel",
            defaultButton: ContentDialogButton.Primary);
        DialogAnswer = res == ContentDialogResult.Primary ? "Confirmed" : "Cancelled";
    }
}
