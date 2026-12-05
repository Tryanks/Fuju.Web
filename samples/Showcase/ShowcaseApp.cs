using Fuju;
using static Fuju.UI;

namespace Showcase;

/// <summary>Browser showcase application demonstrating DOM/CSS/SVG presentation and native text fields.</summary>
[Main]
public sealed class ShowcaseApp : App
{
    protected override Window MainWindow() => Window("Showcase", new Size(960, 680), () => new N4ShowcaseView());
}

public sealed partial class N4ShowcaseView : Component
{
    [State] public partial int Count { get; set; }

    protected override Node Build() =>
        Column(
            Text(() => $"Clicked {Count} times").FontSize(24).TestId("count"),
            Row(
                Button("Decrement", () =>
                {
                    Count--;
                    Console.WriteLine($"N2_CLICKED count={Count}");
                }).TestId("decrement"),
                Button("Increment", () =>
                {
                    Count++;
                    Console.WriteLine($"N2_CLICKED count={Count}");
                }).TestId("increment")
            ).Gap(8),
            Column(
                Text("Typography Showcase").FontSize(18).FontWeight(700),
                Text("Regular 14px body text with kerning AW To AV and punctuation.").FontSize(14),
                Text("Small 12px caption & SemiBold 600 weight").FontSize(12).FontWeight(600),
                Text(
                    Span("Rich text: ").FontWeight(400),
                    Span("Bold 700").FontWeight(700),
                    Span(" + "),
                    Span("Italic").Italic(),
                    Span(" + "),
                    Span("AccentColor").Color(new Color(0f, 0.42f, 0.78f, 1f)).Underline()
                ).FontSize(15).TestId("rich-text"),
                Text("Ellipsis truncation sample that does not fit inside a narrow single-line box")
                    .Width(160).MaxLines(1).Wrap(TextWrapping.NoWrap).TestId("ellipsis-text"),
                Text("שלום עולם").FontSize(16).TextDirection(TextDirection.RightToLeft).TestId("rtl-text"),
                Text("Fallback CJK: 你好世界 こんにちは 한국어").FontSize(15).TestId("cjk-text")
            )
            .Padding(16)
            .Gap(6)
            .Background(Color.White)
            .Border(1, new Color(0.82f, 0.82f, 0.82f, 1f))
            .CornerRadius(8)
            .Elevation(FluentElevation.Card)
            .TestId("card"),
            Row(
                Column(
                    Column().Width(140).Height(60).Background(new Color(0f, 0.47f, 0.84f, 1f))
                )
                .Width(80)
                .Height(36)
                .Clip()
                .CornerRadius(6)
                .Border(1, new Color(0.16f, 0.35f, 0.63f, 1f))
                .TestId("clip-box"),
                Column().Width(60).Height(36).Background(new Color(0.06f, 0.54f, 0.24f, 1f)).CornerRadius(6).Opacity(0.5f).TestId("opacity-box"),
                Column().Width(48).Height(30).Background(new Color(0.77f, 0.06f, 0.12f, 1f)).CornerRadius(4).Scale(1.1f).TestId("scale-box")
            ).Gap(16)
        ).Padding(24).Gap(12);
}
