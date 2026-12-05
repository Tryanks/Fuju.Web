using Fuju;
using Fuju.Fluent;
using static Fuju.UI;

namespace Showcase;

// What the accessibility check (tools/verify/verify_accessibility.py) reads back from the browser's accessibility
// tree: a field, a toggle button, a check box, list boxes of one and of several options, an announcement, a menu whose
// headers name its groups, a calendar grid, a date picker that names its open popup and a named number box.
public sealed partial class AccessibilityPage : Component
{
    private static readonly string[] Fruits = ["Apple", "Banana", "Cherry"];
    private static readonly string[] Baskets = ["Small", "Large"];

    [State] public partial string Name { get; set; } = "";
    [State] public partial bool Bold { get; set; }
    [State] public partial bool Agree { get; set; }
    [State] public partial string MenuChoice { get; set; } = "None";

    protected override Node Build() =>
        Row(
            ShowcaseShell.Card(
                "Controls",
                Column(
                    TextField(() => Name, v => Name = v).AccessibleName("Name").Width(260).TestId("a11y-name"),
                    Text(() => "Echo " + Name).TestId("a11y-echo"),
                    Row(
                        ToggleButton("Bold", () => Bold, v => Bold = v).TestId("a11y-toggle"),
                        CheckBox("Agree", () => Agree, v => Agree = v).TestId("a11y-agree")
                    ).Gap(12).AlignItems(Align.Center),
                    ListView(() => Fruits, f => f, f => Text(f).Padding(8, 4)).Selects(SelectionMode.Single)
                        .AccessibleName("Fruits").Width(200).Height(110).TestId("a11y-fruits"),
                    ListView(() => Baskets, b => b, b => Text(b).Padding(8, 4)).Selects(SelectionMode.Multiple)
                        .AccessibleName("Baskets").Width(200).Height(76).TestId("a11y-baskets"),
                    Row(
                        Button("Save", () => AppWindow.Current.Announce("Saved")).TestId("a11y-save"),
                        Button("Edit", () => { })
                            .MenuFlyout(
                                MenuFlyoutHeader("Clipboard"),
                                MenuFlyoutItem("Cut", () => MenuChoice = "Cut"),
                                MenuFlyoutItem("Copy", () => MenuChoice = "Copy"),
                                MenuFlyoutHeader("History"),
                                MenuFlyoutItem("Undo", () => MenuChoice = "Undo"))
                            .TestId("a11y-menu"),
                        Text(() => "Menu=" + MenuChoice).TestId("a11y-menu-choice")
                    ).Gap(12).AlignItems(Align.Center)
                ).Gap(10).AlignItems(Align.Start),
                "a11y-controls-card"),
            ShowcaseShell.Card(
                "Dates",
                Column(
                    CalendarView(new DateOnly(2025, 3, 15)).TestId("a11y-calendar"),
                    CalendarDatePicker(new DateOnly(2025, 3, 15)).AccessibleName("Date").TestId("a11y-date"),
                    NumberBox(3, minimum: 0, maximum: 99).AccessibleName("Quantity").Width(160).TestId("a11y-quantity")
                ).Gap(10).AlignItems(Align.Start),
                "a11y-dates-card")
        ).Gap(16).AlignItems(Align.Start);
}
