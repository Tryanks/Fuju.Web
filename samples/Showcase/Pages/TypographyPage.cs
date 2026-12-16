using Fuju;
using Fuju.Fluent;
using static Fuju.UI;

namespace Showcase;

public sealed partial class TypographyPage : Component
{
    [State] public partial int LinkClicks { get; set; }

    private static string LocalDate()
    {
        UiDateFormats dates = UiLocale.Current.Dates;
        var date = new DateOnly(2026, 4, 3);
        return $"{dates.LongDate(date)} · {dates.ShortDate(date)}";
    }

    protected override Node Build() =>
        Row(
            ShowcaseShell.Card(
                "Type Ramp & Weights",
                Column(
                    Text(LocalDate).TextStyle(FluentTextStyles.Body).TestId("typo-locale"),
                    Text("Title Large 28").TextStyle(FluentTextStyles.TitleLarge),
                    Text("Title 20 Bold").TextStyle(FluentTextStyles.Title),
                    Text("Subtitle 16 SemiBold").TextStyle(FluentTextStyles.Subtitle),
                    Text("Body Strong 14 SemiBold").TextStyle(FluentTextStyles.BodyStrong),
                    Text("Body 14 regular with kerning AW To AV and punctuation.").TextStyle(FluentTextStyles.Body),
                    Text("Caption 12 secondary colour").TextStyle(FluentTextStyles.Caption).Color(FluentColors.TextFillColorSecondary),
                    Row(
                        Text("Light 300").FontWeight(300),
                        Text("Medium 500").FontWeight(500),
                        Text("Bold 700").FontWeight(700),
                        Text("Italic").Italic()
                    ).Gap(12)
                ).Gap(6),
                "typo-ramp-card").Grow(),
            Column(
                ShowcaseShell.Card(
                    "Rich Spans, Underline & Links",
                    Column(
                        Text(
                            Span("Rich text mixes "),
                            Span("bold").Bold(),
                            Span(", "),
                            Span("italic").Italic(),
                            Span(", "),
                            Span("underlined").Underline(),
                            Span(", "),
                            Span("struck").Strikethrough(),
                            Span(", and "),
                            Span("accent").Color(FluentColors.AccentTextFillColorPrimary),
                            Span(" inline spans, plus "),
                            Hyperlink("a clickable link", () => LinkClicks++)
                        ).FontSize(14).Wrap().TestId("typo-rich"),
                        Text(() => $"Inline link clicks: {LinkClicks}")
                            .TextStyle(FluentTextStyles.Caption)
                            .Color(FluentColors.TextFillColorSecondary)
                            .TestId("typo-link-count")
                    ).Gap(8),
                    "typo-rich-card"),
                ShowcaseShell.Card(
                    "Scripts, RTL, Ellipsis & Selectable",
                    Column(
                        Text("Ellipsis truncation sample that does not fit inside a fixed narrow single-line container")
                            .Width(280).MaxLines(1).Wrap(TextWrapping.NoWrap).TestId("typo-ellipsis"),
                        Text("עברית: שלום עולם — Right-to-left text")
                            .FontSize(15).TextDirection(TextDirection.RightToLeft).TestId("typo-rtl"),
                        Text("Fallback CJK: 你好世界 こんにちは 한국어 · Emoji 🎉")
                            .FontSize(15).Language("zh-Hans").TestId("typo-cjk"),
                        Text("SemiBold office affinity: ffi ligatures")
                            .FontSize(15).FontWeight(600).TestId("typo-semibold-ligatures"),
                        Text("العربية: مرحبا بالعالم")
                            .FontSize(15).FontWeight(600).TextDirection(TextDirection.RightToLeft).TestId("typo-arabic"),
                        Text("Tab\tseparated\tcolumns")
                            .FontSize(14).TestId("typo-tabs"),
                        Text("Selectable text paragraph preserved as real DOM spans for clipboard copy and inspection.")
                            .Wrap().Selectable().TestId("typo-static")
                    ).Gap(8),
                    "typo-misc-card")
            ).Gap(14).Grow().AlignItems(Align.Stretch)
        ).Gap(16).AlignItems(Align.Start);
}
