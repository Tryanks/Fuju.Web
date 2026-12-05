using Fuju;
using static Fuju.UI;

namespace Showcase;

/// <summary>Browser showcase application demonstrating DOM/CSS/SVG presentation and native text fields.</summary>
[Main]
public sealed class ShowcaseApp : App
{
    protected override Window MainWindow() => Window("Showcase", new Size(960, 680), () => new N3SurfaceView());
}

public sealed partial class N3SurfaceView : Component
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
                Text("Elevated Card").FontSize(14)
            )
            .Padding(16)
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
        ).Padding(24).Gap(16);
}
