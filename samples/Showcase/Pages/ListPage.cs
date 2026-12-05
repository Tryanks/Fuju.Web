using Fuju;
using Fuju.Fluent;
using static Fuju.UI;

namespace Showcase;

public sealed partial class ListPage : Component
{
    public sealed record ShowcaseListItem(int Id, string Title, string Tag);

    private static readonly ShowcaseListItem[] Items = CreateItems();

    [State] public partial IReadOnlySet<int> SelectedIds { get; set; } = new HashSet<int>();

    protected override Node Build() =>
        ShowcaseShell.Card(
            "Virtualized ListView (250 items)",
            Column(
                Text(() => $"Total={Items.Length}, Selected={(SelectedIds.Count > 0 ? string.Join(",", SelectedIds) : "None")}")
                    .TextStyle(FluentTextStyles.BodyStrong)
                    .TestId("list-selected"),
                ListView(
                        () => Items,
                        item => item.Id,
                        item => Row(
                                Text(item.Title).TextStyle(FluentTextStyles.BodyStrong),
                                Spacer(),
                                Text(item.Tag).TextStyle(FluentTextStyles.Caption).Color(FluentColors.TextFillColorSecondary)
                            )
                            .AlignItems(Align.Center)
                            .Padding(12, 6)
                            .TestId($"list-row-{item.Id}"))
                    .Selects(SelectionMode.Single, () => SelectedIds, s => SelectedIds = s)
                    .ItemHeight(36)
                    .Height(340)
                    .TestId("list-virtual")
            ).Gap(10).AlignItems(Align.Stretch),
            "list-card");

    private static ShowcaseListItem[] CreateItems()
    {
        var list = new ShowcaseListItem[250];
        string[] categories = ["Core", "Layout", "DOM", "SVG", "A11y"];
        for (int i = 0; i < list.Length; i++)
            list[i] = new ShowcaseListItem(i, $"Item {i:000} — Retained semantic entry", categories[i % categories.Length]);
        return list;
    }
}
