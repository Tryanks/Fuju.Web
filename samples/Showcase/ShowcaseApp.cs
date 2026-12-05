using Fuju;
using Fuju.Fluent;
using Fuju.Theming;
using static Fuju.UI;

namespace Showcase;

[Main]
public sealed class ShowcaseApp : App
{
    public ShowcaseApp() => AppTheme.Mode = ThemeMode.Light;

    protected override Window MainWindow() => Window("Showcase", new Size(1040, 720), () => new ShowcaseShell());
}

public sealed partial class ShowcaseShell : Component
{
    private static readonly (string TestId, string Label)[] Tabs =
    [
        ("tab-typography", "Typography"),
        ("tab-controls", "Controls"),
        ("tab-textfields", "Text Fields"),
        ("tab-list", "List"),
        ("tab-overlays", "Overlays"),
        ("tab-graphics", "Graphics"),
        ("tab-a11y", "Accessibility"),
    ];

    private readonly TypographyPage _typographyPage = new();
    private readonly ControlsPage _controlsPage = new();
    private readonly TextFieldsPage _textFieldsPage = new();
    private readonly ListPage _listPage = new();
    private readonly OverlaysPage _overlaysPage = new();
    private readonly GraphicsPage _graphicsPage = new();
    private readonly AccessibilityPage _accessibilityPage = new();

    [State] public partial int ActiveTab { get; set; }
    [State] public partial bool IsDark { get; set; }

    protected override Node Build() =>
        Column(
            BuildHeader(),
            Stack(
                Dynamic(() => ActiveTab switch
                {
                    0 => _typographyPage,
                    1 => _controlsPage,
                    2 => _textFieldsPage,
                    3 => _listPage,
                    4 => _overlaysPage,
                    5 => _graphicsPage,
                    _ => _accessibilityPage,
                })
            )
            .Padding(20)
            .Grow()
        )
        .AlignItems(Align.Stretch)
        .Grow()
        .TestId("showcase-shell");

    private Node BuildHeader() =>
        Column(
            Row(
                Row(
                    Icon(FluentIcons.Home24Color).Width(22).Height(22),
                    Text("Web Showcase").TextStyle(FluentTextStyles.Subtitle)
                ).Gap(8).AlignItems(Align.Center),
                Dynamic(BuildTabButtons),
                Spacer(),
                Row(
                    Text(() => IsDark ? "Dark" : "Light").TextStyle(FluentTextStyles.Caption).Color(FluentColors.TextFillColorSecondary).TestId("theme-label"),
                    Dynamic(() => Button(IsDark ? "Switch to Light" : "Switch to Dark", ToggleTheme).TestId("theme-toggle"))
                ).Gap(8).AlignItems(Align.Center)
            )
            .Padding(16, 10)
            .Gap(16)
            .AlignItems(Align.Center)
            .Background(FluentColors.LayerFillColorDefault),
            Stack().Height(1).Background(FluentColors.DividerStrokeColorDefault)
        ).AlignItems(Align.Stretch);

    private Node BuildTabButtons()
    {
        int active = ActiveTab;
        var tabButtons = new Node[Tabs.Length];
        for (int i = 0; i < Tabs.Length; i++)
        {
            int index = i;
            (string testId, string label) = Tabs[i];
            tabButtons[i] = (active == index
                    ? AccentButton(label, () => ActiveTab = index)
                    : SubtleButton(label, () => ActiveTab = index))
                .TestId(testId);
        }

        return Row(tabButtons).Gap(6).AlignItems(Align.Center);
    }

    private void ToggleTheme()
    {
        bool next = !IsDark;
        IsDark = next;
        AppTheme.Mode = next ? ThemeMode.Dark : ThemeMode.Light;
    }

    internal static Node Card(string title, Node body, string? testId = null)
    {
        ColumnLayout card = Column(
                Text(title).TextStyle(FluentTextStyles.BodyStrong),
                body)
            .Gap(8)
            .Padding(14)
            .Background(FluentColors.CardBackgroundFillColorDefault)
            .Border(1, FluentColors.CardStrokeColorDefault)
            .CornerRadius(8)
            .Elevation(FluentElevation.Card);
        if (testId is not null)
            card.TestId(testId);
        return card;
    }
}
