using Fuju;
using static Fuju.UI;

namespace Showcase;

/// <summary>Browser showcase application demonstrating DOM/CSS/SVG presentation and native text fields.</summary>
[Main]
public sealed class ShowcaseApp : App
{
    protected override Window MainWindow() => Window("Showcase", new Size(960, 680), () => new N2CounterView());
}

public sealed partial class N2CounterView : Component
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
            ).Gap(8)
        ).Padding(24).Gap(12);
}
