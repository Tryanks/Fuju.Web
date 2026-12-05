using Fuju;
using Fuju.Animation;
using Fuju.Fluent;
using Fuju.Styling;
using static Fuju.UI;

namespace Showcase;

public sealed partial class ControlsPage : Component
{
    [State] public partial int Count { get; set; }
    [State] public partial bool SwitchOn { get; set; }
    [State] public partial bool Agreed { get; set; }
    [State] public partial int RadioIndex { get; set; }
    [State] public partial double Level { get; set; } = 45;
    [State] public partial int InnerTab { get; set; }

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
                    "controls-tabview-card")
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
                    "controls-range-card")
            ).Gap(14).Grow().AlignItems(Align.Stretch)
        ).Gap(16).AlignItems(Align.Start);
}
