using System.Buffers.Binary;
using Fuju;
using Fuju.Fluent;
using Fuju.Graphics;
using Fuju.Imaging;
using Fuju.Typography;
using static Fuju.UI;

namespace Showcase;

public sealed partial class GraphicsPage : Component
{
    private static readonly ImageSource s_rasterSample = ImageSource.FromBytes(CreateSampleBmp(), "sample-bmp");
    private static readonly SvgSource s_svgSample = SvgSource.FromText(
        "<svg viewBox='0 0 48 48' xmlns='http://www.w3.org/2000/svg'><defs><linearGradient id='g' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='#0078D4'/><stop offset='100%' stop-color='#00B7C3'/></linearGradient></defs><rect x='2' y='2' width='44' height='44' rx='10' fill='url(#g)'/><path d='M14 25 L21 32 L35 17' stroke='#FFFFFF' stroke-width='4' stroke-linecap='round' stroke-linejoin='round' fill='none'/></svg>");

    // A square ring, drawn at twice its size from (-8, -8): the hole is empty by the even-odd rule (both squares wind
    // the same way). A triangle fitted to its node, mirrored in right-to-left layout.
    private static readonly VectorPath s_ringPath = VectorPath.Parse("M 4 4 H 26 V 26 H 4 Z M 11 11 H 19 V 19 H 11 Z", FillRule.EvenOdd);
    private static readonly VectorPath s_cornerPath = VectorPath.Parse("M 0 0 H 22 L 0 22 Z").WithViewBox(new Rect(0, 0, 22, 22)).WithMirroredWhenRightToLeft();
    private static readonly VectorPath s_starPath = VectorPath.Parse("M 32 4 L 40 22 L 60 22 L 44 34 L 50 54 L 32 42 L 14 54 L 20 34 L 4 22 L 24 22 Z");
    private static readonly DashPattern s_dash = new([6, 5]);
    private static readonly GradientStop[] s_rainbow =
    [
        new(0, Color.Rgb(255, 0, 0)), new(0.17f, Color.Rgb(255, 255, 0)), new(0.33f, Color.Rgb(0, 255, 0)), new(0.5f, Color.Rgb(0, 255, 255)),
        new(0.67f, Color.Rgb(0, 0, 255)), new(0.83f, Color.Rgb(255, 0, 255)), new(1, Color.Rgb(255, 0, 0)),
    ];
    private static readonly GradientStop[] s_ball = [new(0, Color.White), new(0.4f, Color.Rgb(80, 160, 255)), new(1, Color.Rgb(0, 30, 90))];
    private readonly Bitmap _mutableBitmap = CreateMutableBitmap(0);

    [State] public partial int BitmapPhase { get; set; }
    [State] public partial bool Spinning { get; set; }

    private int _shownPhase;

    protected override Node Build() =>
        Column(
            Row(VectorCard(), BitmapCard()).Gap(16).AlignItems(Align.Start),
            BrushCard()
        ).Gap(16);

    private Node VectorCard() =>
        ShowcaseShell.Card(
            "Vector Icons, SVG & Canvas Paths",
            Row(
                Icon(FluentIcons.Home24Regular).Width(28).Height(28).TestId("fluent-icon-reg"),
                Icon(FluentIcons.CheckmarkCircle20Filled).Color(new Color(0.06f, 0.54f, 0.24f, 1f)).Width(28).Height(28).TestId("fluent-icon"),
                Icon(FluentIcons.Star24Color).Width(28).Height(28).TestId("fluent-icon-color"),
                Icon(FluentIcons.Settings24Color).Width(28).Height(28).TestId("fluent-icon-settings"),
                ProgressRing(() => 65.0).Width(36).Height(36).TestId("progress-ring"),
                Canvas(c =>
                {
                    c.FillPath(s_starPath, c.Resolve(FluentColors.AccentTextFillColorPrimary).WithAlpha(0.25f));
                    c.StrokePath(s_starPath, c.Resolve(FluentColors.AccentTextFillColorPrimary), 2.5f, StrokeJoin.Round, StrokeCap.Round);
                    c.StrokePolyline([new Point(6, 56), new Point(22, 46), new Point(38, 56), new Point(58, 44)], new Color(0.85f, 0.2f, 0.25f, 1f), 2.5f);
                }).Width(64).Height(64).TestId("stroke-canvas"),
                Image(s_svgSample).Width(48).Height(48).TestId("svg-image"),
                Column(
                    Button("Spin", () => Spinning = !Spinning).TestId("spin-toggle"),
                    Dynamic(() => Spinning ? ProgressRing().Width(28).Height(28).TestId("busy-ring") : Stack().Width(28).Height(28))
                ).Gap(6).AlignItems(Align.Center)
            ).Gap(14).AlignItems(Align.Center),
            "graphics-vector-card").Grow();

    private Node BitmapCard() =>
        ShowcaseShell.Card(
            "Images, Clips, Opacity, Elevation & Mutable Bitmap",
            Column(
                Row(
                    Column(
                        Column().Width(140).Height(60).Background(new Color(0f, 0.47f, 0.84f, 1f))
                    ).Width(72).Height(36).Clip().CornerRadius(8).Border(1, new Color(0.16f, 0.35f, 0.63f, 1f)).TestId("clip-box"),
                    Column(
                        Column().Width(64).Height(64).Background(new Color(0.53f, 0.09f, 0.6f, 1f))
                    ).Width(44).Height(44).Clip(Shapes.Path(s_ringPath, new Point(-8, -8), 2)).Clip().CornerRadius(12).TestId("path-clip-box"),
                    Column(
                        Column().Width(44).Height(44).Background(new Color(0.53f, 0.09f, 0.6f, 1f))
                    ).Width(44).Height(44).Direction(LayoutDirection.RightToLeft).Clip(Shapes.FittedPath(s_cornerPath)).TestId("mirrored-clip-box"),
                    Column().Width(60).Height(36).Background(new Color(0.06f, 0.54f, 0.24f, 1f)).CornerRadius(8).Opacity(0.5f).TestId("opacity-box"),
                    Column().Width(52).Height(32).Background(new Color(0.77f, 0.06f, 0.12f, 1f)).CornerRadius(6).Scale(1.1f).TestId("scale-box"),
                    Image(s_rasterSample).Width(44).Height(44).CornerRadius(6).TestId("raster-image"),
                    Canvas(c =>
                    {
                        _ = BitmapPhase;
                        c.DrawImage(_mutableBitmap, new Rect(0, 0, 44, 44), new CornerRadii(6));
                    }).Width(44).Height(44).TestId("gfx-bitmap-canvas")
                ).Gap(14).AlignItems(Align.Center),
                Row(
                    Button("Cycle Bitmap Pixels", CycleBitmap).TestId("bmp-update"),
                    Button("Pixels Only", UpdatePixelsOnly).TestId("bmp-update-only"),
                    Text(() => $"BitmapPhase={BitmapPhase}").TextStyle(FluentTextStyles.Caption).Color(FluentColors.TextFillColorSecondary).TestId("bmp-phase")
                ).Gap(10).AlignItems(Align.Center)
            ).Gap(12),
            "graphics-bitmap-card").Grow();

    private Node BrushCard() =>
        ShowcaseShell.Card(
            "Brushes, Strokes, Blending & Transforms",
            Row(
                Canvas(c => c.FillRoundedRect(new Rect(0, 0, 52, 52), new CornerRadii(26),
                    PaintBrush.SweepGradient(new Point(26, 26), 0, 360, s_rainbow))).Width(52).Height(52).TestId("sweep-gradient"),
                Canvas(c => c.FillRoundedRect(new Rect(0, 0, 52, 52), new CornerRadii(26),
                    PaintBrush.FocalRadialGradient(new Point(26, 26), 26, new Point(16, 14), 2, s_ball))).Width(52).Height(52).TestId("focal-gradient"),
                Canvas(c => c.FillRoundedRect(new Rect(0, 0, 72, 52), new CornerRadii(10),
                    PaintBrush.Pattern(_mutableBitmap, new Rect(0, 0, 4, 4), new AffineTransform(3, 1, -1, 3, 0, 0)))).Width(72).Height(52).TestId("pattern-brush"),
                Canvas(c => c.FillRoundedRect(new Rect(0, 0, 72, 52), new CornerRadii(10),
                    PaintBrush.Image(_mutableBitmap, new Rect(0, 0, 4, 4), new AffineTransform(6, 0, 0, 6, 24, 14), nearest: true))).Width(72).Height(52).TestId("clamped-image-brush"),
                Canvas(c =>
                {
                    Color accent = c.Resolve(FluentColors.AccentTextFillColorPrimary);
                    c.StrokePath(s_starPath, accent, 2, StrokeJoin.Round, StrokeCap.Round, dash: s_dash);
                    c.FillRoundedRect(new Rect(70, 12, 36, 36), new CornerRadii(8), PaintBrush.Solid(accent).Blurred(4));
                }).Width(118).Height(60).TestId("dash-and-blur"),
                Canvas(c =>
                {
                    var bounds = new Rect(0, 0, 76, 52);
                    c.FillCircle(new Point(28, 26), 24, new Color(0f, 0.72f, 0.76f, 1f));
                    c.PushLayer(bounds, BlendMode.Multiply);
                    c.FillCircle(new Point(48, 26), 24, new Color(1f, 0.72f, 0f, 1f));
                    c.PopLayer();
                }).Width(76).Height(52).TestId("blend-layer"),
                Canvas(c =>
                {
                    var bounds = new Rect(0, 0, 52, 52);
                    c.PushLayer(bounds, new CornerRadii(6));
                    c.FillCircle(new Point(20, 26), 19, Color.White);
                    c.PushLayer(bounds, LayerOperator.DestinationOut, 0.6f);
                    c.FillCircle(new Point(33, 20), 16, Color.White);
                    c.PopLayer();
                    c.PushLayer(bounds, LayerOperator.LumaIn);
                    c.FillRect(bounds, PaintBrush.SweepGradient(new Point(26, 26), 0, 360, s_rainbow));
                    c.PopLayer();
                    c.PopLayer();
                }).Width(52).Height(52).TestId("masked-layer"),
                Text("Stroke").FontSize(30).FontWeight(700).Color(Color.White).TextStroke(new Color(0f, 0.47f, 0.84f, 1f), 4).TestId("text-stroke"),
                Text("Glow").FontSize(30).FontWeight(700).TextStroke(new TextStroke(new Color(1f, 0.4f, 0f, 1f), 4).Blurred(3)).TestId("text-glow"),
                Text("Turned").FontSize(18).Rotate(-20).TestId("turned-text")
            ).Gap(18).AlignItems(Align.Center),
            "graphics-brush-card");

    // New pixels and nothing else: no node paints again, and the page shows them all the same.
    private void UpdatePixelsOnly()
    {
        _shownPhase = (_shownPhase + 1) % 3;
        _mutableBitmap.Update(BuildBitmapPixels(_shownPhase));
    }

    private void CycleBitmap()
    {
        int next = (BitmapPhase + 1) % 3;
        _shownPhase = next;
        _mutableBitmap.Update(BuildBitmapPixels(next));
        BitmapPhase = next;
    }

    private static Bitmap CreateMutableBitmap(int phase) => new(4, 4, BuildBitmapPixels(phase));

    private static byte[] BuildBitmapPixels(int phase)
    {
        byte[] rgba = new byte[4 * 4 * 4];
        for (int y = 0; y < 4; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int i = (y * 4 + x) * 4;
                bool alt = ((x + y + phase) & 1) == 0;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (phase, alt) switch
                {
                    (0, true) => ((byte)0, (byte)120, (byte)212, (byte)255),
                    (0, false) => ((byte)240, (byte)240, (byte)240, (byte)255),
                    (1, true) => ((byte)16, (byte)137, (byte)62, (byte)255),
                    (1, false) => ((byte)255, (byte)185, (byte)0, (byte)255),
                    (_, true) => ((byte)196, (byte)43, (byte)28, (byte)255),
                    _ => ((byte)136, (byte)23, (byte)152, (byte)255),
                };
            }
        }
        return rgba;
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
                bmp[idx] = (byte)(x < 2 ? 40 : 220);
                bmp[idx + 1] = (byte)(y < 2 ? 180 : 80);
                bmp[idx + 2] = (byte)(x >= 2 && y >= 2 ? 230 : 40);
                bmp[idx + 3] = 255;
            }
        }
        return bmp;
    }
}
