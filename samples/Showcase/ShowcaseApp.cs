using System.Buffers.Binary;
using Fuju;
using Fuju.Fluent;
using Fuju.Imaging;
using static Fuju.UI;

namespace Showcase;

/// <summary>Browser showcase application demonstrating DOM/CSS/SVG presentation and native text fields.</summary>
[Main]
public sealed class ShowcaseApp : App
{
    protected override Window MainWindow() => Window("Showcase", new Size(960, 680), () => new N5ShowcaseView());
}

public sealed partial class N5ShowcaseView : Component
{
    private static readonly ImageSource s_rasterSample = ImageSource.FromBytes(CreateSampleBmp(), "sample-bmp");
    private static readonly SvgSource s_svgSample = SvgSource.FromText(
        "<svg viewBox='0 0 32 32' xmlns='http://www.w3.org/2000/svg'><circle cx='16' cy='16' r='14' fill='#0078D4'/><path d='M9 16 L14 21 L23 11' stroke='#FFFFFF' stroke-width='3' fill='none'/></svg>");

    [State] public partial int Count { get; set; }
    [State] public partial string MenuChoice { get; set; } = "None";
    [State] public partial string DialogAnswer { get; set; } = "None";
    [State] public partial bool SecondaryOpen { get; set; }
    [State] public partial int SecondaryCount { get; set; }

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
            ).Gap(16),
            Row(
                Icon(FluentIcons.CheckmarkCircle20Filled).Color(new Color(0.06f, 0.54f, 0.24f, 1f)).Width(24).Height(24).TestId("fluent-icon"),
                ProgressRing(() => 65.0).Width(32).Height(32).TestId("progress-ring"),
                Canvas(c => c.StrokePolyline([new Point(4, 24), new Point(16, 6), new Point(28, 24)], new Color(0.8f, 0.2f, 0.2f, 1f), 3)).Width(32).Height(28).TestId("stroke-canvas"),
                Image(s_svgSample).Width(32).Height(32).TestId("svg-image"),
                Image(s_rasterSample).Width(40).Height(40).CornerRadius(6).TestId("raster-image")
            ).Gap(16).AlignItems(Align.Center),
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
                ToggleSwitch("Secondary Window", () => SecondaryOpen, v => SecondaryOpen = v).TestId("secondary-switch"),
                Text(() => $"Menu={MenuChoice}; Dialog={DialogAnswer}; Sec={SecondaryCount}").TestId("n6-status")
            ).Gap(12).AlignItems(Align.Center),
            ShowWindow(() => SecondaryOpen,
                new Window("Secondary Window", new Size(340, 180), () =>
                    Column(
                        Text(() => $"Secondary clicks: {SecondaryCount}").FontSize(16).TestId("secondary-text"),
                        Row(
                            Button("Click Secondary", () => SecondaryCount++).TestId("secondary-click"),
                            Button("Close Secondary", () => SecondaryOpen = false).TestId("secondary-close")
                        ).Gap(8)
                    ).Padding(20).Gap(12)),
                closed: () => SecondaryOpen = false)
        ).Padding(24).Gap(12);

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

    private static byte[] CreateSampleBmp()
    {
        const int w = 4, h = 4;
        const int headerSize = 54;
        byte[] bmp = new byte[headerSize + w * h * 4];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), w);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), h);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(26), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bmp.AsSpan(28), 32);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = headerSize + (y * w + x) * 4;
                bmp[idx] = (byte)(x < 2 ? 40 : 220);     // B
                bmp[idx + 1] = (byte)(y < 2 ? 180 : 80); // G
                bmp[idx + 2] = (byte)(x >= 2 && y >= 2 ? 230 : 40); // R
                bmp[idx + 3] = 255; // A
            }
        }
        return bmp;
    }
}
