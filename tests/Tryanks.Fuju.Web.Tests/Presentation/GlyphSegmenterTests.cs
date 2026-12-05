using Fuju.Typography;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Presentation;

[TestClass]
public sealed class GlyphSegmenterTests
{
    private static readonly FontId Latin = new(1);
    private static readonly FontId Other = new(2);

    [TestMethod]
    public void ALigatedRunIsOneSegmentThatMayNotBeLetterSpaced()
    {
        // "office" with an "ffi" ligature: four glyphs for six characters.
        ShapedGlyph[] glyphs = [Glyph(Latin, 0, 0), Glyph(Latin, 1, 10), Glyph(Latin, 4, 20), Glyph(Latin, 5, 30)];
        List<GlyphSegment> segments = Segment(glyphs, "office", rightToLeft: false, runAdvance: 40);

        Assert.HasCount(1, segments);
        Assert.AreEqual((0, 6), (segments[0].TextStart, segments[0].TextEnd));
        Assert.AreEqual(40f, segments[0].ExpectedAdvance);
        Assert.IsFalse(segments[0].LetterSpacingSafe, "letter-spacing would split the ligature");

        List<GlyphSegment> plain = Segment([Glyph(Latin, 0, 0), Glyph(Latin, 1, 10)], "of", rightToLeft: false, runAdvance: 20);
        Assert.IsTrue(plain[0].LetterSpacingSafe);
    }

    [TestMethod]
    public void RightToLeftSegmentsMapToTheirOwnText()
    {
        // Visual order, clusters descending; the first two glyphs (the end of the text) come from another font.
        const string text = "العربي";
        ShapedGlyph[] glyphs =
        [
            Glyph(Other, 5, 0), Glyph(Other, 4, 10),
            Glyph(Latin, 3, 20), Glyph(Latin, 2, 30), Glyph(Latin, 1, 40), Glyph(Latin, 0, 50),
        ];
        List<GlyphSegment> segments = Segment(glyphs, text, rightToLeft: true, runAdvance: 60);

        Assert.HasCount(2, segments);
        Assert.AreEqual((4, 6), (segments[0].TextStart, segments[0].TextEnd));
        Assert.AreEqual(20f, segments[0].ExpectedAdvance, "up to where the next font's glyphs start");
        Assert.AreEqual((0, 4), (segments[1].TextStart, segments[1].TextEnd));
        Assert.AreEqual(40f, segments[1].ExpectedAdvance);
        Assert.IsFalse(segments[0].LetterSpacingSafe, "Arabic letters join");
        Assert.IsFalse(segments[1].LetterSpacingSafe);
    }

    [TestMethod]
    public void AClusterWithGlyphsFromTwoFontsStaysInOneSegment()
    {
        // A mark from a fallback font on the first letter.
        ShapedGlyph[] glyphs = [Glyph(Latin, 0, 0), Glyph(Other, 0, 2), Glyph(Latin, 2, 10)];
        List<GlyphSegment> segments = Segment(glyphs, "éx", rightToLeft: false, runAdvance: 20);

        Assert.HasCount(1, segments);
        Assert.AreEqual((0, 3), (segments[0].TextStart, segments[0].TextEnd));
    }

    [TestMethod]
    public void JoinedLettersMovedByTheShaperStayInOneSegment()
    {
        // Cursive positioning (or synthetic bold) puts Arabic letters off their nominal ten-pixel advances and lifts
        // some off the baseline; a space is still a place to split at.
        const string text = "مرحبا عالم";
        ShapedGlyph[] glyphs =
        [
            Glyph(Latin, 9, 0), Glyph(Latin, 8, 11) with { Y = -1.5f }, Glyph(Latin, 7, 22), Glyph(Latin, 6, 33),
            Glyph(Latin, 5, 45),
            Glyph(Latin, 4, 57), Glyph(Latin, 3, 68), Glyph(Latin, 2, 79), Glyph(Latin, 1, 90), Glyph(Latin, 0, 101),
        ];
        List<GlyphSegment> segments = Segment(glyphs, text, rightToLeft: true, runAdvance: 112);

        Assert.HasCount(3, segments, "each word whole, the space between them apart");
        Assert.AreEqual((6, 10), (segments[0].TextStart, segments[0].TextEnd));
        Assert.AreEqual((0, 5), (segments[2].TextStart, segments[2].TextEnd));
    }

    [TestMethod]
    public void ATabIsLeftToTheShaperAndSplitsTheRun()
    {
        ShapedGlyph[] glyphs = [Glyph(Latin, 0, 0), Glyph(Latin, 1, 10), Glyph(Latin, 2, 50)];
        List<GlyphSegment> segments = Segment(glyphs, "a\tb", rightToLeft: false, runAdvance: 60);

        Assert.HasCount(2, segments);
        Assert.AreEqual((0, 1), (segments[0].TextStart, segments[0].TextEnd));
        Assert.AreEqual(10f, segments[0].ExpectedAdvance);
        Assert.AreEqual((2, 3), (segments[1].TextStart, segments[1].TextEnd));
        Assert.AreEqual(10f, segments[1].ExpectedAdvance);
    }

    private static ShapedGlyph Glyph(FontId font, int cluster, float x) =>
        new() { Font = font, Glyph = (ushort)(cluster + 1), Cluster = cluster, X = x };

    private static List<GlyphSegment> Segment(ShapedGlyph[] glyphs, string text, bool rightToLeft, float runAdvance)
    {
        var source = new FixedAdvances();
        var segments = new List<GlyphSegment>();
        int index = 0;
        while (GlyphSegmenter.TryNext(glyphs, text, 0, rightToLeft, runAdvance, 16, true, source, ref index, out GlyphSegment segment))
            segments.Add(segment);
        return segments;
    }

    // Every glyph is ten pixels wide, except a mark (an odd glyph id in the other font), which has no advance.
    private sealed class FixedAdvances : IDomGlyphSource
    {
        public bool TryDescribeForDom(FontId font, out DomFontDescriptor descriptor)
        {
            descriptor = default;
            return false;
        }

        public bool IsColorGlyph(FontId font, ushort glyph) => false;

        public float GlyphAdvance(FontId font, ushort glyph, float size) => font == Other && glyph == 1 ? 0f : 10f;
    }
}
