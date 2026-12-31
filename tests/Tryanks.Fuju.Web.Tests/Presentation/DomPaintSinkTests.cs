using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Fuju;
using Fuju.Accessibility;
using Fuju.Animation;
using Fuju.Graphics;
using Fuju.Input;
using Fuju.Platform;
using Fuju.Styling;
using Fuju.Testing;
using Fuju.Theming;
using Fuju.Typography;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Presentation;

[TestClass]
[DoNotParallelize]
public sealed class DomPaintSinkTests
{
    private static readonly Color Red = Color.Rgb(255, 0, 0);
    private static readonly Color Blue = Color.Rgb(0, 0, 255);
    private static readonly Color Green = Color.Rgb(0, 160, 0);
    private static readonly Color White = Color.Rgb(255, 255, 255);

    [TestCleanup]
    public void Cleanup() => AppTheme.Mode = ThemeMode.System;

    [TestMethod]
    public void DirectSinkEncodesAllPrimitivesAndRetainedSkeletonOps()
    {
        var decoder = new FrameDecoder();
        var sink = new DomPaintSink(1, new TestTextSystem(), decoder.ApplyFrame);
        using var bitmap = new Bitmap(1, 1, [255, 0, 0, 255]);
        var root = UI.Stack();
        var child = UI.Stack();

        // The child holds the bitmap while its parent clips it.
        sink.BeginFrame(new PaintFrame(new Size(400, 300), scale: 1f, clear: White, isFull: true));
        sink.BeginNode(root, default, new Size(400, 300), contentChanged: true);
        sink.FillQuad(new Rect(0, 0, 100, 50), Red, Blue, new Edges(2), new CornerRadii(6));
        sink.DrawShadow(new Rect(10, 10, 60, 30), new CornerRadii(4), new BoxShadow(2, 3, 8, 1, Color.Rgba(0, 0, 0, 128), Inset: false));
        sink.DrawUnderline(new Rect(10, 50, 40, 2), Blue, wavy: true);
        sink.PushClip(new Rect(0, 0, 100, 100), new CornerRadii(4));
        sink.BeginNode(child, new Point(8, 12), new Size(40, 40), contentChanged: true);
        sink.PushTransform(new PaintTransform(new Point(4, 6), 1.5f, new Point(20, 20)));
        sink.DrawImage(bitmap, new Rect(0, 0, 1, 1), new Rect(0, 0, 20, 20), new CornerRadii(2), White, nearest: true);
        sink.PopTransform();
        sink.EndNode();
        sink.PopClip();
        sink.EndNode();
        sink.EndFrame();

        Assert.AreEqual(1, decoder.LastCounts.Reset);
        Assert.AreEqual(2, decoder.LastCounts.BeginNode);
        Assert.AreEqual(1, decoder.LastCounts.FillQuad);
        Assert.AreEqual(1, decoder.LastCounts.DrawShadow);
        Assert.AreEqual(1, decoder.LastCounts.DrawUnderline);
        Assert.AreEqual(1, decoder.LastCounts.PushClip);
        Assert.AreEqual(1, decoder.LastCounts.PushTransform);
        Assert.AreEqual(1, decoder.LastCounts.DrawImage);

        // Moving the retained child keeps its bitmap alive.
        sink.BeginFrame(new PaintFrame(new Size(400, 300), scale: 1f, clear: White, isFull: false));
        sink.BeginNode(root, default, new Size(400, 300), contentChanged: true);
        Assert.IsTrue(sink.RetainNode(child, new Point(24, 16)));
        sink.EndNode();
        sink.EndFrame();

        Assert.AreEqual(0, decoder.LastCounts.Reset);
        Assert.AreEqual(1, decoder.LastCounts.BeginNode);
        Assert.AreEqual(1, decoder.LastCounts.RetainNode);
        Assert.AreEqual(0, decoder.LastCounts.DropNode);
        Assert.AreEqual(0, decoder.LastCounts.ReleaseBitmap);

        // Omitting the child releases both the node and its bitmap.
        sink.BeginFrame(new PaintFrame(new Size(400, 300), scale: 1f, clear: White, isFull: false));
        sink.BeginNode(root, default, new Size(400, 300), contentChanged: true);
        sink.EndNode();
        sink.EndFrame();

        Assert.AreEqual(1, decoder.LastCounts.DropNode);
        Assert.AreEqual(1, decoder.LastCounts.ReleaseBitmap);
        Assert.IsFalse(sink.RetainNode(child, default), "dropped child must not be retained afterward");
    }

    [TestMethod]
    public void RetainedFramesMatchFullRepaintAcrossStateChanges()
    {
        AppTheme.Mode = ThemeMode.Light;
        Color color = Red;
        var items = new List<Node>();
        var list = new EditableColumn();
        var scroll = new ScrollBox();
        TextNode label = null!;
        StackLayout box = null!;
        StackLayout extra = null!;
        StackLayout hoverCard = null!;
        var star = VectorPath.Parse("M 10 0 L 20 20 L 0 20 Z");

        using var ui = DomSinkHarness.Open(() =>
        {
            box = UI.Stack(label = UI.Text("Initial")).Width(80).Height(30).Background(() => color).TestId("box");
            extra = UI.Stack(UI.Canvas(ctx =>
            {
                ctx.PushLayer(new Rect(0, 0, 24, 16), new CornerRadii(3), 0.75f);
                ctx.FillPath(star, Blue);
                ctx.StrokePath(star, Red, 2f);
                ctx.PopLayer();
            }).Width(24).Height(16)).Width(30).Height(20).Background(Blue).TestId("extra");
            hoverCard = UI.Stack(UI.Text("Hover"))
                .Width(80).Height(30).Background(White)
                .Hover(s => s.Background(Green).Scale(1.25f))
                .Transition(StyleProperties.Scale, Motion.Milliseconds(64))
                .TestId("hover");

            for (int i = 0; i < 10; i++)
            {
                StackLayout item = UI.Stack().Width(60).Height(20).Background(Red).TestId($"item-{i}");
                items.Add(item);
                list.Add(item);
            }

            scroll.Add(list);
            return UI.Column(
                box,
                extra,
                hoverCard,
                UI.Stack(scroll).Clip().Width(80).Height(60).TestId("viewport"))
                .Padding(8).Gap(4).TestId("root");
        });

        Assert.IsGreaterThanOrEqualTo(2, ui.Decoder.LastCounts.DrawPath);
        Assert.IsGreaterThanOrEqualTo(1, ui.Decoder.LastCounts.PushLayer);
        Assert.IsGreaterThanOrEqualTo(1, ui.Decoder.LastCounts.DrawGlyphSpan);
        AssertSameAsFullRepaint(ui, "initial");

        // Color change.
        color = Green;
        box.InvalidatePaint();
        ui.Settle();
        Assert.IsGreaterThan(0, ui.Decoder.LastCounts.RetainNode, "colour change must retain unaffected siblings");
        AssertSameAsFullRepaint(ui, "colour change");

        // Text change.
        label.Content = "Updated text";
        ui.Settle();
        AssertSameAsFullRepaint(ui, "text change");

        // Child remove & add.
        list.Remove(items[^1]);
        ui.Settle();
        AssertSameAsFullRepaint(ui, "child removed");
        list.Add(items[^1]);
        ui.Settle();
        AssertSameAsFullRepaint(ui, "child restored");

        // Visibility hide & show.
        extra.IsVisible = false;
        ui.Settle();
        Assert.AreEqual(1, ui.Decoder.LastCounts.DropNode);
        AssertSameAsFullRepaint(ui, "visibility false");
        extra.IsVisible = true;
        ui.Settle();
        AssertSameAsFullRepaint(ui, "visibility true");

        // Scroll offset change.
        scroll.Offset = 45;
        ui.Settle();
        AssertSameAsFullRepaint(ui, "scroll offset");

        // Hover state + mid-flight transition + settled.
        Point cardCenter = new(8 + 40, 8 + 30 + 4 + 20 + 4 + 15);
        ui.MovePointer(cardCenter);
        ui.AdvanceTime(TimeSpan.FromMilliseconds(16));
        AssertSameAsFullRepaint(ui, "hover mid-flight");
        ui.SettleAnimations();
        AssertSameAsFullRepaint(ui, "hover settled");

        // Theme switch.
        AppTheme.Mode = ThemeMode.Dark;
        ui.Settle();
        AssertSameAsFullRepaint(ui, "dark theme");
    }

    [TestMethod]
    public void APathClipIsSentWithItsPathRuleAndBoundsAndEndedAsARectangleClipIs()
    {
        // A clip to a vector path (a node's clip shape here) is a PushClipPath with the path's data, fill rule, placement
        // and bounds in the node's coordinates, ended by PopClip; an immutable path goes with its key, a path built for
        // the node's size without one. A shape that is a rounded rectangle stays a rectangle clip.
        var shape = new Signal<VectorPath>(VectorPath.Parse("M20 0 L40 20 L20 40 L0 20 Z"));
        using var ui = DomSinkHarness.Open(() => UI.Column(
            UI.Stack(UI.Stack().Width(40).Height(40).Background(Red)).Width(40).Height(40)
                .Clip(() => Shapes.Path(shape.Value)).TestId("diamond"),
            UI.Stack(UI.Stack().Width(40).Height(20).Background(Blue)).Width(40).Height(20)
                .Clip((b, size) => b.MoveTo(0, 0).LineTo(size.Width, 0).LineTo(0, size.Height).Close()).TestId("triangle"),
            UI.Stack().Width(20).Height(20).Background(Green).Clip(Shapes.Circle).TestId("circle")).Padding(8).Gap(4));

        FrameOpCounts counts = ui.Decoder.LastCounts;
        Assert.AreEqual(2, counts.PushClipPath);
        Assert.AreEqual(1, counts.PushClip);
        Assert.AreEqual(counts.PushClip + counts.PushClipPath, counts.PopClip);
        string tree = ui.Decoder.DescribeTree();
        StringAssert.Contains(tree, "ClipLayer 'M20 0 L40 20 L20 40 L0 20 Z' keyed=True rule=0 (0.00,0.00) s=1.00 m=NaN");
        StringAssert.Contains(tree, "PushClipPath [0.00,0.00,40.00,40.00]");
        StringAssert.Contains(tree, "ClipLayer 'M0 0 L40 0 L0 20 Z' keyed=False rule=0 (0.00,0.00) s=1.00 m=NaN");
        StringAssert.Contains(tree, "PushClipPath [0.00,0.00,40.00,20.00]");

        // A new path, with a hole by the even-odd rule, is sent in its place.
        shape.Value = VectorPath.Parse("M0 0 H40 V40 H0 Z M10 10 H30 V30 H10 Z", FillRule.EvenOdd);
        ui.Settle();
        StringAssert.Contains(ui.Decoder.DescribeTree(), "ClipLayer 'M0 0 L40 0 L40 40 L0 40 Z M10 10 L30 10 L30 30 L10 30 Z' keyed=True rule=1");
        AssertSameAsFullRepaint(ui, "a changed path clip");
    }

    [TestMethod]
    public void AClipToAPathOfSeveralLayersIsSentAsTheLayersThatShow()
    {
        // Three squares; the second is invisible. Each of the others is a path of its own under the bounds of all, so that
        // where they overlap, wound in opposite directions, the clip still shows.
        using var ui = DomSinkHarness.Open(() => UI.Stack(UI.Stack().Width(40).Height(40).Background(Red)).Width(40).Height(40)
            .Clip(Shapes.Path(LayeredSquares())).TestId("layered"));

        string[] clip = [.. ui.Decoder.CommandsOf("layered").Where(c => c.StartsWith("PushClipPath", StringComparison.Ordinal) ||
            c.StartsWith("ClipLayer", StringComparison.Ordinal))];
        Assert.HasCount(3, clip);
        Assert.AreEqual("PushClipPath [0.00,0.00,40.00,40.00]", clip[0]);
        Assert.StartsWith("ClipLayer 'M0 0 L20 0 L20 20 L0 20 Z' keyed=False rule=0", clip[1]);
        Assert.StartsWith("ClipLayer 'M10 10 L10 30 L30 30 L30 10 Z' keyed=False rule=0", clip[2]);
        AssertSameAsFullRepaint(ui, "a layered clip");
    }

    // Squares from 0 to 20 and, wound the other way, from 10 to 30, with an invisible one to 40 between them, in the form
    // VectorPath.FromEncoded reads.
    private static VectorPath LayeredSquares()
    {
        var data = new List<byte>();
        void Number(int value)
        {
            for (; value > 31; value >>= 5)
                data.Add((byte)(63 + 32 + (value & 31)));
            data.Add((byte)(63 + value));
        }

        Number(1);
        Number(3);
        foreach (int alpha in (int[])[255, 0, 128])
        {
            Number(alpha);
            Number(5);
        }

        for (int i = 0; i < 3; i++)
            foreach (int verb in (int[])[0, 1, 1, 1, 4])
                Number(verb);
        int x = 0, y = 0;
        foreach ((int px, int py) in ((int, int)[])[(0, 0), (20, 0), (20, 20), (0, 20), (0, 0), (40, 0), (40, 40), (0, 40), (10, 10), (10, 30), (30, 30), (30, 10)])
        {
            foreach (int by in (int[])[px - x, py - y])
                Number(by >= 0 ? 2 * by : (-2 * by) - 1);
            (x, y) = (px, py);
        }

        return VectorPath.FromEncoded([.. data], 40);
    }

    [TestMethod]
    public void AGlyphImageKeepsTheFractionOfAPixelItsGlyphsAreAtAndTheWeightOfItsColour()
    {
        using var textSystem = new WebTextSystem();
        textSystem.AddFont(File.ReadAllBytes(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/fonts/default.ttf")));
        FontId font = textSystem.ResolveFont(new FontDescriptor());
        ShapedGlyph[] glyph = [new ShapedGlyph { Font = font, Glyph = 36 }];
        using var ui = DomSinkHarness.Open(() => new Canvas(context =>
        {
            context.DrawGlyphs(glyph, new Point(4, 20), 14, Color.Black);
            context.DrawGlyphs(glyph, new Point(24, 20), 14, Color.Black);
            context.DrawGlyphs(glyph, new Point(44.25f, 20.5f), 14, Color.Black);
            context.DrawGlyphs(glyph, new Point(64, 20), 14, White);
        }).TestId("glyphs"), textSystem);

        Assert.HasCount(4, ui.Decoder.CommandsOf("glyphs"));
        List<byte[]> images = ui.Decoder.GlyphImages;
        Assert.HasCount(3, images, "a run moved by whole pixels is the same image, one moved by a fraction is not");
        Assert.AreNotEqual(Coverage(images[2]), Coverage(images[0]), "the coverage is corrected for the colour");

        static int Coverage(byte[] rgba) => rgba.Where((_, i) => i % 4 == 3).Sum(a => a);
    }

    [TestMethod]
    public void APictureBesideWholePixelsIsSpreadOverThePixelsItCovers()
    {
        byte[] pixels = new byte[2 * 2 * 4];
        DomPaintSink.BlendPicture(pixels, 2, 0, 0, [200, 100, 0, 200], 1, 1, 0.25f, 0.5f);
        CollectionAssert.AreEqual(new byte[] { 75, 38, 0, 75, 25, 13, 0, 25, 75, 38, 0, 75, 25, 13, 0, 25 }, pixels);
    }

    [TestMethod]
    public void APathClipsBoundsArePlacedScaledAndMirroredAsThePathIs()
    {
        // The page places the clip's element at these bounds and the path inside it as a drawn path is placed: from the
        // origin, scaled, and mirrored around the axis (in path units) when there is one.
        // A move, a line and a cubic curve, whose control points bound it.
        float[] coordinates = [0, 0, 4, 0, 4, 2, 1, 8, 0, 6];
        Assert.AreEqual(new Rect(5, 6, 8, 16), DomPaintSink.PathBounds(coordinates, new Point(5, 6), 2, float.NaN));
        Assert.AreEqual(new Rect(37, 6, 8, 16), DomPaintSink.PathBounds(coordinates, new Point(5, 6), 2, 10));
        Assert.AreEqual(new Rect(5, 6, 0, 0), DomPaintSink.PathBounds([], new Point(5, 6), 2, float.NaN));
    }

    [TestMethod]
    public void DeepLeafChangeRetainsSiblingsAndSkippedChildDropsCleanly()
    {
        var tab0 = UI.Stack(UI.Text("Tab A")).Width(80).Height(30).Background(Red).TestId("tab0");
        var tab1 = UI.Stack(UI.Text("Tab B")).Width(80).Height(30).Background(Blue).TestId("tab1");
        var host = new ContentSwitchContainer(tab0, tab1);
        StackLayout target = null!;
        StackLayout sibling1 = null!;
        StackLayout sibling2 = null!;

        using var ui = DomSinkHarness.Open(() =>
        {
            target = UI.Stack().Width(20).Height(20).Background(Red).TestId("target");
            sibling1 = UI.Stack().Width(20).Height(20).Background(Blue).TestId("sibling1");
            sibling2 = UI.Stack().Width(20).Height(20).Background(Green).TestId("sibling2");
            return UI.Column(UI.Column(target, sibling1).TestId("parent"), sibling2, host).TestId("root");
        });

        target.Background(White);
        ui.Settle();
        Assert.AreEqual(1, ui.Decoder.LastCounts.BeginNode, "the target is painted");
        Assert.AreEqual(2, ui.Decoder.LastCounts.KeepNode, "root and parent keep their content");
        Assert.AreEqual(0, ui.Decoder.LastCounts.RetainNode, "sibling1, sibling2 and the switcher stay inside kept nodes");
        AssertSameAsFullRepaint(ui, "deep leaf");

        host.ShowSecond = true;
        ui.Settle();
        Assert.IsGreaterThanOrEqualTo(1, ui.Decoder.LastCounts.DropNode);
        AssertSameAsFullRepaint(ui, "switch to second");

        host.ShowSecond = false;
        ui.Settle();
        Assert.IsGreaterThanOrEqualTo(1, ui.Decoder.LastCounts.DropNode);
        AssertSameAsFullRepaint(ui, "switch back to first");
    }

    [TestMethod]
    public void TheAncestorsOfAnAnimatingNodeKeepTheirContent()
    {
        (int keptBytes, int keptNodes) = AnimateHoverCard(ContentHintMode.Verify);
        (int fullBytes, int fullKept) = AnimateHoverCard(ContentHintMode.Ignore);
        Assert.AreEqual(1, keptNodes, "the column keeps its content");
        Assert.AreEqual(0, fullKept);
        Assert.IsLessThan(fullBytes, keptBytes, "a kept ancestor sends none of its content");
    }

    // Hovers a card that scales while siblings with text and backgrounds stay; returns the size of a frame in the middle
    // of the animation and how many nodes it kept. The decoder fails on any content inside a kept node.
    private static (int Bytes, int Kept) AnimateHoverCard(ContentHintMode mode)
    {
        AppTheme.Mode = ThemeMode.Light;
        using var ui = DomSinkHarness.Open(() => UI.Column(
            UI.Text("A label beside the card"),
            UI.Stack(UI.Text("Static")).Width(80).Height(30).Background(Blue).CornerRadius(4),
            UI.Stack(UI.Text("Hover"))
                .Width(80).Height(30).Background(White)
                .Hover(s => s.Scale(1.25f))
                .Transition(StyleProperties.Scale, Motion.Milliseconds(200))
                .TestId("card"))
            .Padding(8).Gap(4).Background(Green).TestId("column"), contentHint: mode);

        ui.MovePointer(new Point(8 + 40, 8 + 20 + 4 + 30 + 4 + 15));
        ui.AdvanceTime(TimeSpan.FromMilliseconds(16));
        ui.AdvanceTime(TimeSpan.FromMilliseconds(16));
        ui.AdvanceTime(TimeSpan.FromMilliseconds(16));
        int bytes = ui.Decoder.LastOpBytes;
        int kept = ui.Decoder.LastCounts.KeepNode;
        Assert.AreEqual(1, ui.Decoder.LastCounts.PushTransform, "the card's transform is inside the card");
        AssertSameAsFullRepaint(ui, $"hover mid-flight ({mode})");
        return (bytes, kept);
    }

    [TestMethod]
    public void AKeptNodeThatDrawsTextIsTheSameUnderVerifyWhereverItsStringsLand()
    {
        // Hovering the link repaints the link's node only: the text around it is kept, and its strings, which land
        // elsewhere in each frame's string area, are the same content.
        AppTheme.Mode = ThemeMode.Light;
        using var ui = DomSinkHarness.Open(() => UI.Column(
            UI.Text("A label written before the text"),
            UI.Text(UI.Span("Text before "), UI.Hyperlink("a link", () => { })).TestId("rich")));
        int kept = 0;
        for (float x = 2; x < 300; x += 6)
        {
            ui.MovePointer(new Point(x, 26));
            ui.SettleAnimations();
            kept += ui.Decoder.LastCounts.KeepNode;
        }

        Assert.IsGreaterThan(0, kept, "the text was kept while its link was hovered");
        AssertSameAsFullRepaint(ui, "link hovered");
    }

    [TestMethod]
    public void AKeptNodeWhoseContentChangedIsFoundUnderVerify()
    {
        var decoder = new FrameDecoder();
        var sink = new DomPaintSink(surfaceId: 1, textSystem: new TestTextSystem(), (ops, strings) => decoder.ApplyFrame(ops, strings))
        {
            ContentHint = ContentHintMode.Verify,
        };
        var root = UI.Stack();
        var child = UI.Stack();
        Node? reported = null;
        sink.ContentMismatch = node => reported = node;

        void Frame(Color color, bool full, bool changed)
        {
            sink.BeginFrame(new PaintFrame(new Size(100, 100), 1f, White, isFull: full));
            sink.BeginNode(root, default, new Size(100, 100), changed);
            sink.FillQuad(new Rect(0, 0, 100, 100), color, default, default, default);
            sink.BeginNode(child, new Point(4, 4), new Size(10, 10), contentChanged: true);
            sink.FillQuad(new Rect(0, 0, 10, 10), color, default, default, default);
            sink.EndNode();
            sink.EndNode();
            sink.EndFrame();
        }

        Frame(Red, full: true, changed: true);
        Frame(Red, full: false, changed: false);
        Assert.AreEqual(1, decoder.LastCounts.KeepNode);
        Assert.AreEqual(1, decoder.LastCounts.FillQuad, "only the child's content is sent");
        Assert.AreEqual(0, sink.ContentMismatches);

        // The core says the root did not change, but it draws another colour.
        Frame(Blue, full: false, changed: false);
        Assert.AreEqual(1, sink.ContentMismatches);
        Assert.AreSame(root, reported);
        Assert.IsTrue(sink.IsRebuildPending, "the page's copy is repainted in full");
        Frame(Blue, full: false, changed: false);
        Assert.AreEqual(1, decoder.LastCounts.Reset);
        Assert.AreEqual(0, decoder.LastCounts.KeepNode);
    }

    [TestMethod]
    public void ANodeTheSinkDoesNotHoldIsSentInFullWhateverTheHint()
    {
        var decoder = new FrameDecoder();
        var sink = new DomPaintSink(surfaceId: 1, textSystem: new TestTextSystem(), (ops, strings) => decoder.ApplyFrame(ops, strings));
        var root = UI.Stack();
        var child = UI.Stack();

        sink.BeginFrame(new PaintFrame(new Size(100, 100), 1f, White, isFull: true));
        sink.BeginNode(root, default, new Size(100, 100), contentChanged: true);
        sink.EndNode();
        sink.EndFrame();

        // A child new to the sink, begun as unchanged (as the core may after a RetainNode the sink refused).
        sink.BeginFrame(new PaintFrame(new Size(100, 100), 1f, White, isFull: false));
        sink.BeginNode(root, default, new Size(100, 100), contentChanged: true);
        Assert.IsFalse(sink.RetainNode(child, default));
        sink.BeginNode(child, default, new Size(10, 10), contentChanged: false);
        sink.FillQuad(new Rect(0, 0, 10, 10), Red, default, default, default);
        sink.EndNode();
        sink.EndNode();
        sink.EndFrame();

        Assert.AreEqual(0, decoder.LastCounts.KeepNode);
        Assert.AreEqual(2, decoder.LastCounts.BeginNode);
        Assert.AreEqual(1, decoder.LastCounts.FillQuad);
    }

    [TestMethod]
    public void AnUpdatedBitmapIsSentAgainInAFrameThatPaintsNoNode()
    {
        using var bitmap = new Bitmap(1, 1, [255, 0, 0, 255]);
        using var ui = DomSinkHarness.Open(() => UI.Column(new BitmapPainter(bitmap), UI.Text("Beside")));
        Assert.HasCount(1, ui.Uploads);
        Assert.AreEqual(bitmap.Version, ui.Uploads[0].Version);

        bitmap.Update([0, 0, 255, 255]);
        ui.Settle();
        Assert.AreEqual(0, ui.Decoder.LastCounts.DrawImage, "no node paints again");
        Assert.HasCount(2, ui.Uploads);
        Assert.AreEqual(ui.Uploads[0].Id, ui.Uploads[1].Id);
        Assert.AreEqual(bitmap.Version, ui.Uploads[1].Version);
    }

    private sealed class BitmapPainter(Bitmap bitmap) : global::Fuju.Layout
    {
        protected override Size Arrange(LayoutChildren children, Constraints constraints) => new(20, 20);

        protected override void PaintContent(PaintContext context) => context.DrawImage(bitmap, new Rect(0, 0, 20, 20));
    }

    [TestMethod]
    public void BitmapIdsReleasedInAFrameAreNotGivenOutInThatFrame()
    {
        var decoder = new FrameDecoder();
        var sink = new DomPaintSink(surfaceId: 1, textSystem: new TestTextSystem(), (ops, strings) => decoder.ApplyFrame(ops, strings));
        using var first = new Bitmap(1, 1, [255, 0, 0, 255]);
        using var second = new Bitmap(1, 1, [0, 255, 0, 255]);
        using var third = new Bitmap(1, 1, [0, 0, 255, 255]);
        var root = UI.Stack();
        var a = UI.Stack();
        var c = UI.Stack();

        void Frame(Bitmap? inA, Bitmap? inC)
        {
            sink.BeginFrame(new PaintFrame(new Size(100, 100), 1f, White, isFull: false));
            sink.BeginNode(root, default, new Size(100, 100), contentChanged: true);
            sink.BeginNode(a, default, new Size(10, 10), contentChanged: true);
            if (inA is not null)
                sink.DrawImage(inA, new Rect(0, 0, 1, 1), new Rect(0, 0, 10, 10), default, White, nearest: false);
            sink.EndNode();
            sink.BeginNode(c, default, new Size(10, 10), contentChanged: true);
            if (inC is not null)
                sink.DrawImage(inC, new Rect(0, 0, 1, 1), new Rect(0, 0, 10, 10), default, White, nearest: false);
            sink.EndNode();
            sink.EndNode();
            sink.EndFrame();
        }

        Frame(first, null);
        int original = decoder.LastCounts.DrawnBitmaps.Single();
        // A swaps its bitmap, which releases the first one's id before C draws a bitmap new to the page.
        Frame(second, third);
        Assert.AreEqual(original, decoder.LastCounts.ReleasedBitmaps.Single());
        Assert.DoesNotContain(original, decoder.LastCounts.DrawnBitmaps, "the released id was drawn in the same frame");

        // The next frame may give the id out again.
        Frame(second, first);
        Assert.AreEqual(original, decoder.LastCounts.DrawnBitmaps[^1], "the released id is given out in a later frame");
    }

    [TestMethod]
    public void AFrameThePageCouldNotApplyIsFollowedByAFullRebuild()
    {
        var decoder = new FrameDecoder();
        var sink = new DomPaintSink(surfaceId: 1, textSystem: new TestTextSystem(), (ops, strings) => decoder.ApplyFrame(ops, strings));
        int rebuilds = 0;
        sink.RebuildRequested = () => rebuilds++;
        var root = UI.Stack();
        var child = UI.Stack();

        void Frame(bool full = false)
        {
            sink.BeginFrame(new PaintFrame(new Size(100, 100), 1f, White, isFull: full));
            sink.BeginNode(root, default, new Size(100, 100), contentChanged: true);
            if (!sink.RetainNode(child, default))
            {
                sink.BeginNode(child, default, new Size(10, 10), contentChanged: true);
                sink.FillQuad(new Rect(0, 0, 10, 10), Red, default, default, default);
                sink.EndNode();
            }
            sink.EndNode();
            sink.EndFrame();
        }

        Frame(full: true);
        decoder.FailNext = true;
        Frame();
        Assert.AreEqual(1, rebuilds, "the receiver is asked once for a full frame");
        Assert.IsTrue(sink.IsRebuildPending);

        // Without the core asking for one, the next frame is full: a reset, and nothing retained.
        Frame();
        Assert.AreEqual(1, decoder.LastCounts.Reset);
        Assert.AreEqual(0, decoder.LastCounts.RetainNode);
        Assert.AreEqual(2, decoder.LastCounts.BeginNode);
        Assert.IsFalse(sink.IsRebuildPending);
        Assert.AreEqual(1, rebuilds);

        // A frame cut short by an exception leaves the next one to rebuild as well.
        sink.BeginFrame(new PaintFrame(new Size(100, 100), 1f, White, isFull: false));
        sink.BeginNode(root, default, new Size(100, 100), contentChanged: true);
        Frame();
        Assert.AreEqual(1, decoder.LastCounts.Reset);
        Assert.AreEqual(0, decoder.LastCounts.RetainNode);
    }

    [TestMethod]
    public void TheCoreRepaintsInFullAfterARefusedFrame()
    {
        StackLayout box = null!;
        using var ui = DomSinkHarness.Open(() =>
        {
            box = UI.Stack().Width(20).Height(20).Background(Red);
            return UI.Column(box, UI.Text("Label"));
        });

        ui.Decoder.FailNext = true;
        box.Background(Blue);
        ui.Settle();
        Assert.AreEqual(1, ui.Decoder.LastCounts.Reset, "the frame after the refused one starts again");
        Assert.AreEqual(0, ui.Decoder.LastCounts.RetainNode);
        AssertSameAsFullRepaint(ui, "after a refused frame");
    }

    [TestMethod]
    public void SteadyFramesDoNotAllocate()
    {
        // The browser's own text system, with the bundled font, so that text spans go through its font descriptors and
        // glyph advances as they do on the page.
        using var textSystem = new WebTextSystem();
        textSystem.AddFont(File.ReadAllBytes(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/fonts/default.ttf")));
        FontId font = textSystem.ResolveFont(new FontDescriptor());
        SteadyPainter painter = null!;
        TextNode label = null!;
        using var ui = DomSinkHarness.Open(() =>
        {
            painter = new SteadyPainter(font);
            label = UI.Text("Steady text");
            return UI.Column(painter, label);
        }, textSystem);
        Assert.IsGreaterThan(0, ui.Decoder.LastCounts.DefineGlyphImage + ui.Decoder.LastCounts.DrawGlyphImage, "the painter draws a run without text");
        Assert.IsGreaterThan(0, ui.Decoder.LastCounts.DrawGlyphSpan, "the label is drawn as text");

        ui.Decoder.Enabled = false;
        Allocations.AssertNone(50, _ =>
        {
            painter.InvalidatePaint();
            label.InvalidatePaint();
            ui.AdvanceTime(TimeSpan.FromMilliseconds(16));
        }, "steady frames");

        ui.Decoder.Enabled = true;
        painter.InvalidatePaint();
        ui.AdvanceTime(TimeSpan.FromMilliseconds(16));
        Assert.AreEqual(0, ui.Decoder.LastCounts.DefineGlyphImage, "a glyph image is sent once");
        Assert.AreEqual(2, ui.Decoder.LastCounts.DrawGlyphImage);
        Assert.AreEqual(2, ui.Decoder.LastCounts.DrawPath);
        Assert.AreEqual(1, ui.Decoder.LastCounts.PushClipPath);
    }

    [TestMethod]
    public void EachBrushStrokeLayerAndMapIsSentAsThePageReadsIt()
    {
        using var ui = DomSinkHarness.Open(() => new PaintPainter().TestId("paint"));
        List<string> sent = ui.Decoder.CommandsOf("paint");
        string[] expected =
        [
            "PushTransform (0.87,0.50,-0.50,0.87,10.00,5.00)",
            "stroke(1.00,0,0,4.00) dash(from 1.00: 2.00 0.50)", // 2 wide in logical pixels, at scale 2
            "fill blur=6.00 solid(", // a sigma of 3 at scale 2
            "focal((10.00,0.00,0.00,10.00,10.00,10.00) focus=0.50,0.00,0.10 [0.000:#FF0000FF,1.000:#0000FFFF])",
            "sweep((1.00,0.00,0.00,1.00,10.00,10.00) [30.00,0.00,20.00,20.00] 90.0..270.0 [",
            "image((5.00,0.00,0.00,5.00,0.00,0.00) [60.00,0.00,20.00,20.00] #1 [0.00,0.00,2.00,2.00] wrap=Repeat,Mirror nearest=1 op=0.50)",
            "PushLayer op=0.500 bounds=[0.00,0.00,20.00,20.00] r=(0.0,0.0,0.0,0.0) blend=Multiply",
            "blend=PlusLighter",
            "blend=HardMix",
            "operator=SourceIn",
        ];
        int at = 0;
        foreach (string part in expected)
        {
            at = sent.FindIndex(at, c => c.Contains(part, StringComparison.Ordinal));
            Assert.IsGreaterThanOrEqualTo(0, at, $"'{part}' in this order in:\n{string.Join('\n', sent)}");
        }

        Assert.HasCount(3, sent.FindAll(c => c.Contains("blend=", StringComparison.Ordinal)));
        Assert.HasCount(4, sent.FindAll(c => c.StartsWith("PushLayer", StringComparison.Ordinal)));
        Assert.HasCount(5, sent.FindAll(c => c.StartsWith("DrawPath", StringComparison.Ordinal)), "a picture in a texture paints nothing");
    }

    [TestMethod]
    public void ATextsStrokeIsSpansOfItsOwnUnderOrOverItsFill()
    {
        FontFeatures features = FontFeatures.Of(new FontFeature("liga", 0), new FontFeature("ss01", 1));
        using var ui = DomSinkHarness.Open(() => UI.Column(
            UI.Text("under").TextStroke(new TextStroke(Red, 3).Blurred(2)).Color(Blue).FontFeatures(features).TestId("under"),
            UI.Text("over").TextStroke(Red, 1, overFill: true).Color(Blue).TestId("over"),
            UI.Text("outline").TextStroke(Red, 1).Color(Color.Transparent).TestId("outline")));

        List<string> under = ui.Decoder.CommandsOf("under");
        Assert.HasCount(2, under);
        Assert.Contains("c=#FF0000FF", under[0]);
        Assert.Contains("stroke(3.00,1,2.00)", under[0]);
        Assert.Contains("c=#0000FFFF", under[1]);
        Assert.DoesNotContain("stroke(", under[1]);
        foreach (string span in under)
            Assert.Contains("feat='\"liga\" 0, \"ss01\" 1'", span);

        List<string> over = ui.Decoder.CommandsOf("over");
        Assert.HasCount(2, over);
        Assert.Contains("stroke(1.00,1,0.00)", over[1]);

        List<string> outline = ui.Decoder.CommandsOf("outline");
        Assert.HasCount(1, outline, "text without a colour is its stroke alone");
        Assert.Contains("stroke(", outline[0]);
    }

    [TestMethod]
    public void FramesForThePageReaderAreWrittenOut()
    {
        // The frames a varied window paints, for tools/verify/check_frame_reader.mjs: it applies them with the page's
        // own reader (fuju_domweb.core.js) and compares the elements of the last, full frame with the counts below.
        StackLayout box = null!;
        using var ui = DomSinkHarness.Open(() =>
        {
            box = UI.Stack().Width(40).Height(20).Background(Red).CornerRadius(4);
            return UI.Column(
                UI.Text("Frame reader fixtures"),
                UI.Text(UI.Span("bold").Bold(), UI.Span(" and "), UI.Span("underlined").Underline()),
                UI.Text("\u05E9\u05DC\u05D5\u05DD").TextDirection(TextDirection.RightToLeft),
                UI.Stack(box).Clip().Width(60).Height(30).Opacity(0.5f),
                UI.Stack(UI.Stack().Width(30).Height(30).Background(Blue))
                    .Clip(VectorPath.Parse("M15 0 L30 15 L15 30 L0 15 Z M15 8 L22 15 L15 22 L8 15 Z", FillRule.EvenOdd)),
                UI.Stack(UI.Stack().Width(40).Height(40).Background(Blue)).Clip(Shapes.Path(LayeredSquares())),
                UI.Text("Stroked").TextStroke(Red, 2).FontFeatures(FontFeatures.Of("liga", 0)),
                new PaintPainter(),
                new SteadyPainter()).Gap(4);
        });
        ui.Decoder.Recording = true;
        ui.ForceFullRepaint();
        box.Background(Green);
        ui.Settle();
        ui.ForceFullRepaint();

        string directory = Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "artifacts", "frame-fixtures");
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
        Directory.CreateDirectory(directory);
        List<(byte[] Ops, string Strings)> frames = ui.Decoder.Recorded;
        Assert.IsGreaterThanOrEqualTo(3, frames.Count);
        for (int i = 0; i < frames.Count; i++)
        {
            File.WriteAllBytes(Path.Combine(directory, $"{i:D3}.ops"), frames[i].Ops);
            File.WriteAllBytes(Path.Combine(directory, $"{i:D3}.strings"), Encoding.Unicode.GetBytes(frames[i].Strings));
        }

        FrameOpCounts last = ui.Decoder.LastCounts;
        Assert.AreEqual(1, last.Reset);
        Assert.IsGreaterThan(0, last.DrawGlyphSpan);
        Assert.IsGreaterThan(0, last.DrawGlyphImage);
        Assert.IsGreaterThan(0, last.DrawPath);
        Assert.IsGreaterThan(0, last.PushClip);
        Assert.IsGreaterThanOrEqualTo(2, last.PushClipPath, "an immutable path and one built while painting");
        File.WriteAllText(Path.Combine(directory, "expect.json"), string.Create(CultureInfo.InvariantCulture,
            $$"""{"frames":{{frames.Count}},"text":{{last.DrawGlyphSpan}},"glyphImage":{{last.DrawGlyphImage}},"svg":{{last.DrawPath - last.DrawPathCanvas}},"pathCanvas":{{last.DrawPathCanvas}},"transform":{{last.PushTransform}},"image":{{last.DrawImage}},"quad":{{last.FillQuad}},"shadow":{{last.DrawShadow}},"clip":{{last.PushClip}},"clipPath":{{last.PushClipPath}},"layer":{{last.PushLayer}},"node":{{last.BeginNode}}}"""));
    }

    private sealed class Canvas(Action<PaintContext> paint) : global::Fuju.Layout
    {
        protected override Size Arrange(LayoutChildren children, Constraints constraints) => new(100, 40);

        protected override void PaintContent(PaintContext context) => paint(context);
    }

    // Paints with each kind of brush, stroke, layer and map that a plain path, quad or glyph run does not have.
    private sealed class PaintPainter : global::Fuju.Layout
    {
        private static readonly GradientStop[] s_stops = [new(0, Red), new(1, Blue)];
        private readonly PathBuilder _square = new PathBuilder().MoveTo(0, 0).LineTo(20, 0).LineTo(20, 20).LineTo(0, 20).Close();
        private readonly PathBuilder _small = new PathBuilder().MoveTo(0, 0).LineTo(10, 0).LineTo(10, 10).Close();
        private readonly Bitmap _bitmap = new(2, 2, [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]);
        private readonly DashPattern _dash = new([4, 1], offset: 2);

        protected override Size Arrange(LayoutChildren children, Constraints constraints) => new(100, 40);

        protected override void PaintContent(PaintContext context)
        {
            var map = context.PushTransform(new AffineTransform(0.866f, 0.5f, -0.5f, 0.866f, 10, 5));
            context.FillRect(new Rect(0, 0, 4, 4), Red);
            context.PopTransform(map);

            context.DrawPath(_small, default, 2, PaintBrush.Solid(Red).Stroked(2).Dashed(_dash).NonScaling());
            context.DrawPath(_small, default, 2, PaintBrush.Solid(Green).Blurred(3));
            context.DrawPath(_square, default, 1, PaintBrush.FocalRadialGradient(new Point(10, 10), 10, new Point(15, 10), 1, s_stops));
            context.DrawPath(_square, new Point(30, 0), 1, PaintBrush.SweepGradient(new Point(10, 10), 90, 270, s_stops));
            context.DrawPath(_square, new Point(60, 0), 1, PaintBrush.Image(_bitmap, new Rect(0, 0, 2, 2), new AffineTransform(5, 0, 0, 5, 0, 0),
                BrushWrap.Repeat, BrushWrap.Mirror, nearest: true, opacity: 0.5f));
            context.DrawPath(_square, default, 1, PaintBrush.Image(default, new Size(2, 2), new AffineTransform(5, 0, 0, 5, 0, 0)));

            var bounds = new Rect(0, 0, 20, 20);
            context.PushLayer(bounds, BlendMode.Multiply, 0.5f);
            context.FillRect(bounds, Red);
            context.PopLayer();
            context.PushLayer(bounds, LayerOperator.Plus);
            context.FillRect(bounds, Blue);
            context.PopLayer();
            context.PushLayer(bounds, BlendMode.HardMix);
            context.FillRect(bounds, Green);
            context.PopLayer();
            context.PushLayer(bounds, LayerOperator.SourceIn);
            context.FillRect(bounds, White);
            context.PopLayer();
        }
    }

    // Paints the sink's costlier primitives: a glyph run without text, a path built while painting, an immutable path
    // and an image; and a shadow.
    private sealed class SteadyPainter(FontId font = default) : global::Fuju.Layout
    {
        private readonly ShapedGlyph[] _glyphs =
        [
            new ShapedGlyph { Font = font, Glyph = 36, X = 0 },
            new ShapedGlyph { Font = font, Glyph = 37, X = 9 },
        ];

        private static readonly GradientStop[] s_fade = [new(0, Color.Transparent), new(1, Blue)];
        private readonly PathBuilder _builder = new();
        private readonly PathBuilder _clip = new();
        private readonly VectorPath _path = new PathBuilder().MoveTo(0, 0).LineTo(8, 0).LineTo(4, 8).Close().ToPath();
        private readonly Bitmap _bitmap = new(2, 2, [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255]);
        private float _phase;

        protected override Size Arrange(LayoutChildren children, Constraints constraints) => new(80, 40);

        protected override void PaintContent(PaintContext context)
        {
            _phase = _phase >= 10 ? 0 : _phase + 1;
            context.DrawGlyphs(_glyphs, new Point(4, 20), 14, Blue);
            // A transparent first stop still draws a mask. Moving the gradient reuses that mask.
            context.DrawGlyphs(_glyphs, new Point(30, 20), 14,
                PaintBrush.LinearGradient(new Point(30 + _phase, 0), new Point(48, 0), s_fade));
            _builder.Clear().MoveTo(_phase, 0).LineTo(_phase + 10, 0).LineTo(_phase + 5, 10.5f).Close();
            context.FillPath(_builder, new Point(30, 0), 1, Red);
            context.FillPath(_path, new Point(50, 0), 1, Green);
            _clip.Clear().MoveTo(60, 0).LineTo(70 - _phase * 0.5f, 0).LineTo(60, 10).Close();
            if (context.PushClip(_clip))
            {
                context.DrawImage(_bitmap, new Rect(60, 0, 10, 10));
                context.PopClip();
            }
            context.DrawShadow(new Rect(0, 24, 30, 12), new CornerRadii(4), new BoxShadow(0, 2, 6, 0, Color.Rgba(0, 0, 0, 80)));
        }
    }

    private static void AssertSameAsFullRepaint(DomSinkHarness ui, string label)
    {
        Assert.AreEqual(0, ui.Sink.ContentMismatches, $"{label}: a node kept as unchanged would have sent other content");
        string retained = ui.Decoder.DescribeTree();
        ui.ForceFullRepaint();
        Assert.AreEqual(0, ui.Decoder.LastCounts.RetainNode, $"{label}: full repaint must not retain nodes");
        Assert.AreEqual(retained, ui.Decoder.DescribeTree(), $"{label}: retained DomPaintSink frame differed from full repaint");
    }

    private sealed class EditableColumn : global::Fuju.Layout
    {
        public void Add(Node child) => AddChild(child);

        public void Remove(Node child) => RemoveChildAt(IndexOfChild(child));

        protected override Size Arrange(LayoutChildren children, Constraints constraints)
        {
            float y = 0;
            float maxW = 0;
            for (int i = 0; i < children.Count; i++)
            {
                Size s = children[i].Measure(new Constraints(0, constraints.MaxWidth, 0, float.PositiveInfinity));
                children[i].Place(0, y);
                y += s.Height + 4;
                maxW = MathF.Max(maxW, s.Width);
            }
            return new Size(maxW, MathF.Max(0, y - 4));
        }
    }

    private sealed class ScrollBox : global::Fuju.Layout
    {
        private float _offset;

        public void Add(Node child) => AddChild(child);

        public float Offset
        {
            get => _offset;
            set
            {
                if (value == _offset)
                    return;
                _offset = value;
                InvalidateLayout();
            }
        }

        protected override Size Arrange(LayoutChildren children, Constraints constraints)
        {
            float h = 0;
            float w = 0;
            for (int i = 0; i < children.Count; i++)
            {
                Size s = children[i].Measure(new Constraints(0, constraints.MaxWidth, 0, float.PositiveInfinity));
                children[i].Place(0, h - _offset);
                h += s.Height;
                w = MathF.Max(w, s.Width);
            }
            return new Size(w, MathF.Min(60, h));
        }
    }

    private sealed class ContentSwitchContainer : global::Fuju.Layout
    {
        private readonly Node _first;
        private readonly Node _second;
        private bool _showSecond;

        public ContentSwitchContainer(Node first, Node second)
        {
            _first = first;
            _second = second;
            AddChild(_first);
        }

        public bool ShowSecond
        {
            get => _showSecond;
            set
            {
                if (_showSecond == value)
                    return;
                _showSecond = value;
                RemoveChildAt(0);
                AddChild(_showSecond ? _second : _first);
                InvalidateLayout();
                InvalidatePaint();
            }
        }

        protected override Size Arrange(LayoutChildren children, Constraints constraints)
        {
            if (children.Count == 0)
                return Size.Zero;
            Size s = children[0].Measure(constraints);
            children[0].Place(0, 0);
            return s;
        }
    }

    private sealed class DomSinkHarness : IDisposable
    {
        private readonly StubPlatform _platform;
        private readonly AppSession _session;
        private TimeSpan _now;

        private DomSinkHarness(StubPlatform platform, AppSession session)
        {
            _platform = platform;
            _session = session;
            Settle();
        }

        public FrameDecoder Decoder => _platform.Decoder;

        public DomPaintSink Sink => _platform.Window!.Sink;

        /// <summary>The bitmap uploads the sink made, as (id, version).</summary>
        public List<(int Id, int Version)> Uploads => _platform.Window!.Uploads;

        /// <summary>
        /// Opens a window whose sink checks every node it keeps (<see cref="ContentHintMode.Verify"/>), unless told
        /// otherwise.
        /// </summary>
        public static DomSinkHarness Open(Func<Node> content, ITextSystem? textSystem = null, ContentHintMode contentHint = ContentHintMode.Verify)
        {
            var platform = new StubPlatform(textSystem ?? new TestTextSystem(), contentHint);
            var session = App.Start(new HarnessApp(content), platform);
            session.OpenMainWindow();
            platform.Window!.Events.OnFrame(TimeSpan.Zero);
            return new DomSinkHarness(platform, session);
        }

        public void Settle()
        {
            for (int i = 0; i < 16; i++)
            {
                _platform.Drain();
                if (!_platform.Window!.ConsumeFrameRequest())
                    break;
                _now += TimeSpan.FromMilliseconds(16);
                _platform.Window!.Events.OnFrame(_now);
            }
            _platform.Drain();
        }

        public void AdvanceTime(TimeSpan delta)
        {
            _now += delta;
            _platform.Window!.Events.OnFrame(_now);
            _platform.Drain();
        }

        public void SettleAnimations()
        {
            for (int i = 0; i < 32; i++)
            {
                _platform.Drain();
                if (!_platform.Window!.ConsumeFrameRequest())
                    break;
                _now += TimeSpan.FromMilliseconds(16);
                _platform.Window!.Events.OnFrame(_now);
            }
            _platform.Drain();
        }

        public void MovePointer(Point point) =>
            _platform.Window!.Events.OnPointer(new PointerEvent(PointerEventKind.Move, point, PointerButton.None));

        public void ForceFullRepaint()
        {
            _platform.Window!.Events.OnEffectSupportChanged();
            _platform.Drain();
            _platform.Window!.ConsumeFrameRequest();
            _platform.Window!.Events.OnFrame(_now);
            _platform.Drain();
        }

        public void Dispose() => _session.Dispose();

        private sealed class HarnessApp(Func<Node> content) : App
        {
            protected override Window MainWindow() => Window("DomSinkHarness", new Size(400, 400), content);
        }

        private sealed class StubPlatform(ITextSystem textSystem, ContentHintMode contentHint) : IPlatform
        {
            private readonly Queue<Action> _posted = new();
            public FrameDecoder Decoder { get; } = new();
            public StubWindow? Window { get; private set; }
            public ITextSystem TextSystem { get; } = textSystem;

            public IPlatformWindow CreateWindow(in WindowOptions options, IWindowEvents events) =>
                Window = new StubWindow(options.Size, events, TextSystem, Decoder, this, contentHint);

            public void Run(Action onReady) => onReady();
            public void Quit() { }
            public void Post(Action action) => _posted.Enqueue(action);

            public void Drain()
            {
                while (_posted.Count > 0)
                    _posted.Dequeue().Invoke();
            }
        }

        private sealed class StubWindow : IPlatformWindow
        {
            private readonly DomPaintSink _sink;
            private bool _frameRequested;

            public StubWindow(Size size, IWindowEvents events, ITextSystem textSystem, FrameDecoder decoder, IPlatform platform, ContentHintMode contentHint)
            {
                Size = size;
                Events = events;
                _sink = new DomPaintSink(1, textSystem, (ops, strings) => decoder.ApplyFrame(ops, strings)) { ContentHint = contentHint };
                _sink.RebuildRequested = () => platform.Post(events.OnRendererReset);
                _sink.Uploader = (id, bitmap) => Uploads.Add((id, bitmap.Version));
            }

            public DomPaintSink Sink => _sink;

            public List<(int Id, int Version)> Uploads { get; } = [];

            public IWindowEvents Events { get; }
            public Size Size { get; }
            public float Scale => 1f;
            public PixelSize PixelSize => new((int)Size.Width, (int)Size.Height);
            public IPaintSink PaintSink => _sink;

            IRenderer IPlatformWindow.Renderer => throw new NotSupportedException("The stub window paints into a sink.");

            public void RequestFrame() => _frameRequested = true;
            public bool ConsumeFrameRequest()
            {
                bool v = _frameRequested;
                _frameRequested = false;
                return v;
            }

            public void Close() => Events.OnClosed();
            public void Dispose() { }
        }
    }

    private sealed class FrameOpCounts
    {
        public int Reset;
        public int FrameClear;
        public int BeginNode;
        public int EndNode;
        public int RetainNode;
        public int DropNode;
        public int FillQuad;
        public int DrawShadow;
        public int DrawUnderline;
        public int PushClip;
        public int PushClipPath;
        public int PopClip;
        public int PushLayer;
        public int PopLayer;
        public int PushTransform;
        public int PopTransform;
        public int DrawGlyphSpan;
        public int DrawGlyphImage;
        public int DefineGlyphImage;
        public int ReleaseGlyphImage;
        public int DrawPath;
        public int DrawPathCanvas;
        public int DrawImage;
        public int ReleaseBitmap;
        public int PlaceTextField;
        public int KeepNode;
        public readonly List<int> ReleasedBitmaps = [];
        public readonly List<int> DrawnBitmaps = [];
    }

    private sealed class FrameDecoder
    {
        private sealed class DecodedNode(int id)
        {
            public int Id { get; } = id;
            public float X;
            public float Y;
            public float W;
            public float H;
            public string TestId = "";
            public readonly List<string> Commands = [];
            public List<int> Children = [];
            public List<int> NextChildren = [];
            public bool Kept;
        }

        private readonly Dictionary<int, DecodedNode> _nodes = [];
        private readonly DecodedNode _root = new(0);
        private readonly HashSet<int> _glyphImages = [];
        private readonly List<DecodedNode> _stack = [];
        private string _clear = "";

        public FrameOpCounts LastCounts { get; private set; } = new();

        /// <summary>The pixels of every glyph image sent, in order.</summary>
        public List<byte[]> GlyphImages { get; } = [];

        /// <summary>The size of the last frame: its ops and its strings, in bytes.</summary>
        public int LastOpBytes { get; private set; }

        /// <summary>Whether frames are decoded; when false they are accepted unread.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Whether the next frame is refused, as the page refuses one it could not apply.</summary>
        public bool FailNext { get; set; }

        /// <summary>Whether applied frames are kept, as bytes and text, in <see cref="Recorded"/>.</summary>
        public bool Recording { get; set; }

        public List<(byte[] Ops, string Strings)> Recorded { get; } = [];

        public bool ApplyFrame(ReadOnlySpan<byte> ops, ReadOnlySpan<char> strings)
        {
            if (FailNext)
            {
                FailNext = false;
                return false;
            }
            if (!Enabled)
                return true;
            if (Recording)
                Recorded.Add((ops.ToArray(), new string(strings)));

            var counts = new FrameOpCounts();
            LastOpBytes = ops.Length + strings.Length * 2;
            _root.NextChildren.Clear();
            _stack.Clear();
            _stack.Add(_root);

            int pos = 0;
            while (pos < ops.Length)
            {
                var op = (FrameOp)ops[pos++];
                DecodedNode current = _stack[^1];
                if (current.Kept && op is not (FrameOp.BeginNode or FrameOp.KeepNode or FrameOp.EndNode or FrameOp.DropNode
                        or FrameOp.ReleaseBitmap or FrameOp.ReleaseGlyphImage or FrameOp.DefineGlyphImage))
                    throw new InvalidOperationException($"{op} inside kept node {current.Id}");
                switch (op)
                {
                    case FrameOp.Reset:
                        counts.Reset++;
                        _nodes.Clear();
                        _glyphImages.Clear();
                        _root.Children.Clear();
                        _root.NextChildren.Clear();
                        _stack.Clear();
                        _stack.Add(_root);
                        break;

                    case FrameOp.FrameClear:
                        counts.FrameClear++;
                        _clear = ReadColor(ops, ref pos);
                        break;

                    case FrameOp.BeginNode:
                    {
                        counts.BeginNode++;
                        int id = ReadInt32(ops, ref pos);
                        float x = ReadSingle(ops, ref pos);
                        float y = ReadSingle(ops, ref pos);
                        float w = ReadSingle(ops, ref pos);
                        float h = ReadSingle(ops, ref pos);
                        string testId = ReadStringRef(ops, strings, ref pos);
                        if (!_nodes.TryGetValue(id, out DecodedNode? node))
                        {
                            node = new DecodedNode(id);
                            _nodes[id] = node;
                        }
                        if (current.Kept)
                        {
                            // A kept node's child is where it was.
                            Assert.IsTrue(node.X == x && node.Y == y, $"node {id} moved inside kept node {current.Id}");
                            Assert.Contains(id, current.Children, $"node {id} is not a child of kept node {current.Id}");
                        }
                        else
                        {
                            current.NextChildren.Add(id);
                        }

                        node.X = x;
                        node.Y = y;
                        node.W = w;
                        node.H = h;
                        node.TestId = testId;
                        node.Kept = false;
                        node.Commands.Clear();
                        node.NextChildren.Clear();
                        _stack.Add(node);
                        break;
                    }

                    case FrameOp.KeepNode:
                    {
                        counts.KeepNode++;
                        int id = ReadInt32(ops, ref pos);
                        float x = ReadSingle(ops, ref pos);
                        float y = ReadSingle(ops, ref pos);
                        DecodedNode node = _nodes[id];
                        if (current.Kept)
                        {
                            Assert.IsTrue(node.X == x && node.Y == y, $"node {id} moved inside kept node {current.Id}");
                            Assert.Contains(id, current.Children, $"node {id} is not a child of kept node {current.Id}");
                        }
                        else
                        {
                            node.X = x;
                            node.Y = y;
                            current.NextChildren.Add(id);
                        }

                        node.Kept = true;
                        _stack.Add(node);
                        break;
                    }

                    case FrameOp.EndNode:
                        counts.EndNode++;
                        DecodedNode popped = _stack[^1];
                        if (!popped.Kept)
                            popped.Children = new List<int>(popped.NextChildren);
                        popped.Kept = false;
                        popped.NextChildren.Clear();
                        _stack.RemoveAt(_stack.Count - 1);
                        break;

                    case FrameOp.RetainNode:
                    {
                        counts.RetainNode++;
                        int id = ReadInt32(ops, ref pos);
                        float x = ReadSingle(ops, ref pos);
                        float y = ReadSingle(ops, ref pos);
                        DecodedNode node = _nodes[id];
                        node.X = x;
                        node.Y = y;
                        current.NextChildren.Add(id);
                        break;
                    }

                    case FrameOp.DropNode:
                    {
                        counts.DropNode++;
                        int id = ReadInt32(ops, ref pos);
                        DropSubtree(id);
                        break;
                    }

                    case FrameOp.FillQuad:
                    {
                        counts.FillQuad++;
                        string r = ReadRect(ops, ref pos);
                        string bg = ReadColor(ops, ref pos);
                        string border = ReadColor(ops, ref pos);
                        string edges = ReadEdges(ops, ref pos);
                        string radii = ReadCornerRadii(ops, ref pos);
                        current.Commands.Add($"FillQuad {r} bg={bg} border={border} w={edges} r={radii}");
                        break;
                    }

                    case FrameOp.DrawShadow:
                    {
                        counts.DrawShadow++;
                        string r = ReadRect(ops, ref pos);
                        string radii = ReadCornerRadii(ops, ref pos);
                        float ox = ReadSingle(ops, ref pos);
                        float oy = ReadSingle(ops, ref pos);
                        float blur = ReadSingle(ops, ref pos);
                        float spread = ReadSingle(ops, ref pos);
                        string c = ReadColor(ops, ref pos);
                        byte inset = ops[pos++];
                        current.Commands.Add(string.Create(CultureInfo.InvariantCulture, $"DrawShadow {r} r={radii} ({ox:F2},{oy:F2},{blur:F2},{spread:F2}) c={c} inset={inset}"));
                        break;
                    }

                    case FrameOp.DrawUnderline:
                    {
                        counts.DrawUnderline++;
                        string r = ReadRect(ops, ref pos);
                        string c = ReadColor(ops, ref pos);
                        byte wavy = ops[pos++];
                        current.Commands.Add($"DrawUnderline {r} c={c} wavy={wavy}");
                        break;
                    }

                    case FrameOp.PushClip:
                    {
                        counts.PushClip++;
                        string r = ReadRect(ops, ref pos);
                        string radii = ReadCornerRadii(ops, ref pos);
                        current.Commands.Add($"PushClip {r} r={radii}");
                        break;
                    }

                    case FrameOp.PushClipPath:
                    {
                        counts.PushClipPath++;
                        current.Commands.Add($"PushClipPath {ReadRect(ops, ref pos)}");
                        for (int layers = ReadInt32(ops, ref pos); layers > 0; layers--)
                        {
                            int key = ReadInt32(ops, ref pos);
                            string d = ReadStringRef(ops, strings, ref pos);
                            byte fillRule = ops[pos++];
                            float ox = ReadSingle(ops, ref pos);
                            float oy = ReadSingle(ops, ref pos);
                            float scale = ReadSingle(ops, ref pos);
                            float mirror = ReadSingle(ops, ref pos);
                            current.Commands.Add(string.Create(CultureInfo.InvariantCulture,
                                $"ClipLayer '{d}' keyed={key != 0} rule={fillRule} ({ox:F2},{oy:F2}) s={scale:F2} m={mirror:F2}"));
                        }

                        break;
                    }

                    case FrameOp.PopClip:
                        counts.PopClip++;
                        current.Commands.Add("PopClip");
                        break;

                    case FrameOp.PushLayer:
                    {
                        counts.PushLayer++;
                        byte flags = ops[pos++];
                        float opacity = ReadSingle(ops, ref pos);
                        string bounds = (flags & 1) != 0 ? $" bounds={ReadRect(ops, ref pos)} r={ReadCornerRadii(ops, ref pos)}" : "";
                        string bBlur = (flags & 2) != 0 ? string.Create(CultureInfo.InvariantCulture, $" bBlur={ReadSingle(ops, ref pos):F2}") : "";
                        string cBlur = (flags & 4) != 0 ? string.Create(CultureInfo.InvariantCulture, $" cBlur={ReadSingle(ops, ref pos):F2}") : "";
                        string blend = (flags & 8) != 0 ? $" blend={(BlendMode)ops[pos++]}" : "";
                        if ((flags & 16) != 0)
                        {
                            byte opCode = ops[pos++];
                            blend = opCode == byte.MaxValue ? " blend=HardMix" : $" operator={(LayerOperator)opCode}";
                        }
                        current.Commands.Add(string.Create(CultureInfo.InvariantCulture, $"PushLayer op={opacity:F3}{bounds}{bBlur}{cBlur}{blend}"));
                        break;
                    }

                    case FrameOp.PopLayer:
                        counts.PopLayer++;
                        current.Commands.Add("PopLayer");
                        break;

                    case FrameOp.PushTransform:
                    {
                        counts.PushTransform++;
                        current.Commands.Add($"PushTransform {ReadMatrix(ops, ref pos)}");
                        break;
                    }

                    case FrameOp.PopTransform:
                        counts.PopTransform++;
                        current.Commands.Add("PopTransform");
                        break;

                    case FrameOp.DrawGlyphSpan:
                    {
                        counts.DrawGlyphSpan++;
                        float x = ReadSingle(ops, ref pos);
                        float y = ReadSingle(ops, ref pos);
                        float size = ReadSingle(ops, ref pos);
                        float adv = ReadSingle(ops, ref pos);
                        string c = ReadColor(ops, ref pos);
                        byte flags = ops[pos++];
                        int weight = ReadInt32(ops, ref pos);
                        string fam = ReadStringRef(ops, strings, ref pos);
                        string lang = ReadStringRef(ops, strings, ref pos);
                        string text = ReadStringRef(ops, strings, ref pos);
                        string features = ReadStringRef(ops, strings, ref pos);
                        string variations = ReadStringRef(ops, strings, ref pos);
                        byte opticalSize = ops[pos++];
                        string stroke = (flags & 128) != 0
                            ? string.Create(CultureInfo.InvariantCulture, $" stroke({ReadSingle(ops, ref pos):F2},{ops[pos++]},{ReadSingle(ops, ref pos):F2})")
                            : "";
                        current.Commands.Add(string.Create(CultureInfo.InvariantCulture, $"DrawGlyphSpan ({x:F2},{y:F2}) sz={size:F1} adv={adv:F2} c={c} f={flags} w={weight} fam='{fam}' lang='{lang}' '{text}' feat='{features}' var='{variations}' opsz={opticalSize}{stroke}"));
                        break;
                    }

                    case FrameOp.DefineGlyphImage:
                    {
                        counts.DefineGlyphImage++;
                        int id = ReadInt32(ops, ref pos);
                        int pxW = ReadInt32(ops, ref pos);
                        int pxH = ReadInt32(ops, ref pos);
                        int len = ReadInt32(ops, ref pos);
                        Assert.AreEqual(pxW * pxH * 4, len, "glyph image size");
                        Assert.IsTrue(_glyphImages.Add(id), $"glyph image {id} defined twice");
                        GlyphImages.Add(ops.Slice(pos, len).ToArray());
                        pos += len;
                        break;
                    }

                    case FrameOp.DrawGradientGlyphImage:
                    case FrameOp.DrawGlyphImage:
                    {
                        counts.DrawGlyphImage++;
                        int id = ReadInt32(ops, ref pos);
                        string r = ReadRect(ops, ref pos);
                        Assert.Contains(id, _glyphImages, $"glyph image {id} drawn before it was defined");
                        string paint = "";
                        if (op == FrameOp.DrawGradientGlyphImage)
                        {
                            var kind = (PaintBrushKind)ops[pos++];
                            int geometry = kind switch
                            {
                                PaintBrushKind.LinearGradient => 4,
                                PaintBrushKind.RadialGradient => 6,
                                PaintBrushKind.FocalRadialGradient => 9,
                                PaintBrushKind.SweepGradient => 8,
                                _ => throw new InvalidOperationException($"Unknown glyph brush {kind}"),
                            };
                            paint = $" {kind}";
                            for (int i = 0; i < geometry; i++)
                                paint += " " + ReadSingle(ops, ref pos).ToString(CultureInfo.InvariantCulture);
                            paint += " " + ReadStops(ops, ref pos);
                        }
                        current.Commands.Add($"DrawGlyphImage {r}{paint}");
                        break;
                    }

                    case FrameOp.ReleaseGlyphImage:
                        counts.ReleaseGlyphImage++;
                        Assert.IsTrue(_glyphImages.Remove(ReadInt32(ops, ref pos)), "released glyph image was not defined");
                        break;

                    case FrameOp.DrawPath:
                    {
                        counts.DrawPath++;
                        _ = ReadInt32(ops, ref pos);
                        string d = ReadStringRef(ops, strings, ref pos);
                        byte fillRule = ops[pos++];
                        float ox = ReadSingle(ops, ref pos);
                        float oy = ReadSingle(ops, ref pos);
                        float scale = ReadSingle(ops, ref pos);
                        float mirror = ReadSingle(ops, ref pos);
                        byte kind = ops[pos++];
                        byte flags = ops[pos++];
                        string stroke = (flags & 1) != 0
                            ? string.Create(CultureInfo.InvariantCulture, $" stroke({ReadSingle(ops, ref pos):F2},{ops[pos++]},{ops[pos++]},{ReadSingle(ops, ref pos):F2})")
                            : " fill";
                        if ((flags & 2) != 0)
                        {
                            stroke += string.Create(CultureInfo.InvariantCulture, $" dash(from {ReadSingle(ops, ref pos):F2}:");
                            int dashes = ReadInt32(ops, ref pos);
                            for (int i = 0; i < dashes; i++)
                                stroke += string.Create(CultureInfo.InvariantCulture, $" {ReadSingle(ops, ref pos):F2}");
                            stroke += ")";
                        }

                        if ((flags & 4) != 0)
                            stroke += string.Create(CultureInfo.InvariantCulture, $" blur={ReadSingle(ops, ref pos):F2}");
                        string paint;
                        if (kind == 0)
                        {
                            paint = $"solid({ReadColor(ops, ref pos)})";
                        }
                        else if (kind == 1)
                        {
                            float x1 = ReadSingle(ops, ref pos);
                            float y1 = ReadSingle(ops, ref pos);
                            float x2 = ReadSingle(ops, ref pos);
                            float y2 = ReadSingle(ops, ref pos);
                            string stops = ReadStops(ops, ref pos);
                            paint = string.Create(CultureInfo.InvariantCulture, $"lin(({x1:F2},{y1:F2})->({x2:F2},{y2:F2}) [{stops}])");
                        }
                        else if (kind == 2)
                        {
                            paint = $"rad({ReadMatrix(ops, ref pos)} [{ReadStops(ops, ref pos)}])";
                        }
                        else if (kind == 3)
                        {
                            string map = ReadMatrix(ops, ref pos);
                            string focus = string.Create(CultureInfo.InvariantCulture, $"{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2}");
                            paint = $"focal({map} focus={focus} [{ReadStops(ops, ref pos)}])";
                        }
                        else if (kind == 4)
                        {
                            counts.DrawPathCanvas++;
                            string map = ReadMatrix(ops, ref pos);
                            string bounds = ReadRect(ops, ref pos);
                            string angles = string.Create(CultureInfo.InvariantCulture, $"{ReadSingle(ops, ref pos):F1}..{ReadSingle(ops, ref pos):F1}");
                            paint = $"sweep({map} {bounds} {angles} [{ReadStops(ops, ref pos)}])";
                        }
                        else if (kind == 5)
                        {
                            counts.DrawPathCanvas++;
                            string map = ReadMatrix(ops, ref pos);
                            string bounds = ReadRect(ops, ref pos);
                            int bmpId = ReadInt32(ops, ref pos);
                            counts.DrawnBitmaps.Add(bmpId);
                            string source = ReadRect(ops, ref pos);
                            paint = string.Create(CultureInfo.InvariantCulture, $"image({map} {bounds} #{bmpId} {source} wrap={(BrushWrap)ops[pos++]},{(BrushWrap)ops[pos++]} nearest={ops[pos++]} op={ReadSingle(ops, ref pos):F2})");
                        }
                        else
                        {
                            throw new InvalidOperationException($"Unknown brush {kind}");
                        }
                        current.Commands.Add(string.Create(CultureInfo.InvariantCulture, $"DrawPath '{d}' rule={fillRule} ({ox:F2},{oy:F2}) s={scale:F2} m={mirror:F2}{stroke} {paint}"));
                        break;
                    }

                    case FrameOp.DrawImage:
                    {
                        counts.DrawImage++;
                        int bmpId = ReadInt32(ops, ref pos);
                        counts.DrawnBitmaps.Add(bmpId);
                        string src = ReadRect(ops, ref pos);
                        string dst = ReadRect(ops, ref pos);
                        string radii = ReadCornerRadii(ops, ref pos);
                        string tint = ReadColor(ops, ref pos);
                        byte nearest = ops[pos++];
                        current.Commands.Add($"DrawImage #{bmpId} {src}->{dst} r={radii} tint={tint} nearest={nearest}");
                        break;
                    }

                    case FrameOp.ReleaseBitmap:
                        counts.ReleaseBitmap++;
                        counts.ReleasedBitmaps.Add(ReadInt32(ops, ref pos));
                        break;

                    case FrameOp.PlaceTextField:
                    {
                        counts.PlaceTextField++;
                        int fid = ReadInt32(ops, ref pos);
                        string r = ReadRect(ops, ref pos);
                        current.Commands.Add($"PlaceTextField #{fid} {r}");
                        break;
                    }

                    default:
                        throw new InvalidOperationException($"Unknown FrameOp {(int)op}");
                }
            }

            _root.Children = new List<int>(_root.NextChildren);
            _root.NextChildren.Clear();
            LastCounts = counts;
            return true;
        }

        /// <summary>The commands of the node with a test id, in order.</summary>
        public List<string> CommandsOf(string testId) => _nodes.Values.Single(n => n.TestId == testId).Commands;

        public string DescribeTree()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Clear={_clear}");
            for (int i = 0; i < _root.Children.Count; i++)
                AppendNode(sb, _nodes[_root.Children[i]], 0);
            return sb.ToString();
        }

        private void AppendNode(StringBuilder sb, DecodedNode node, int depth)
        {
            string indent = new(' ', depth * 2);
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{indent}Node({node.TestId}) @({node.X:F2},{node.Y:F2}) {node.W:F2}x{node.H:F2}"));
            foreach (string cmd in node.Commands)
                sb.AppendLine($"{indent}  {cmd}");
            foreach (int childId in node.Children)
                AppendNode(sb, _nodes[childId], depth + 1);
        }

        private void DropSubtree(int id)
        {
            if (!_nodes.Remove(id, out DecodedNode? node))
                return;
            foreach (int childId in node.Children)
                DropSubtree(childId);
        }

        private static string ReadStops(ReadOnlySpan<byte> ops, ref int pos)
        {
            int count = ReadInt32(ops, ref pos);
            var sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                    sb.Append(',');
                float offset = ReadSingle(ops, ref pos);
                string color = ReadColor(ops, ref pos);
                sb.Append(string.Create(CultureInfo.InvariantCulture, $"{offset:F3}:{color}"));
            }
            return sb.ToString();
        }

        private static string ReadMatrix(ReadOnlySpan<byte> ops, ref int pos) =>
            string.Create(CultureInfo.InvariantCulture, $"({ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2})");

        private static int ReadInt32(ReadOnlySpan<byte> ops, ref int pos)
        {
            int v = BinaryPrimitives.ReadInt32LittleEndian(ops.Slice(pos, 4));
            pos += 4;
            return v;
        }

        private static float ReadSingle(ReadOnlySpan<byte> ops, ref int pos)
        {
            float v = BinaryPrimitives.ReadSingleLittleEndian(ops.Slice(pos, 4));
            pos += 4;
            return v;
        }

        private static string ReadColor(ReadOnlySpan<byte> ops, ref int pos)
        {
            string s = $"#{ops[pos]:X2}{ops[pos + 1]:X2}{ops[pos + 2]:X2}{ops[pos + 3]:X2}";
            pos += 4;
            return s;
        }

        private static string ReadRect(ReadOnlySpan<byte> ops, ref int pos) =>
            string.Create(CultureInfo.InvariantCulture, $"[{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2},{ReadSingle(ops, ref pos):F2}]");

        private static string ReadCornerRadii(ReadOnlySpan<byte> ops, ref int pos) =>
            string.Create(CultureInfo.InvariantCulture, $"({ReadSingle(ops, ref pos):F1},{ReadSingle(ops, ref pos):F1},{ReadSingle(ops, ref pos):F1},{ReadSingle(ops, ref pos):F1})");

        private static string ReadEdges(ReadOnlySpan<byte> ops, ref int pos) =>
            string.Create(CultureInfo.InvariantCulture, $"({ReadSingle(ops, ref pos):F1},{ReadSingle(ops, ref pos):F1},{ReadSingle(ops, ref pos):F1},{ReadSingle(ops, ref pos):F1})");

        private static string ReadStringRef(ReadOnlySpan<byte> ops, ReadOnlySpan<char> strings, ref int pos)
        {
            int offset = ReadInt32(ops, ref pos);
            int length = ReadInt32(ops, ref pos);
            return length == 0 ? "" : new string(strings.Slice(offset, length));
        }
    }
}
