using Fuju.Typography;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Presentation;

/// <summary>What the sink needs to know of a shaped run's fonts to draw it as DOM text.</summary>
internal interface IDomGlyphSource
{
    /// <summary>The CSS font properties of <paramref name="font"/>.</summary>
    bool TryDescribeForDom(FontId font, out DomFontDescriptor descriptor);

    /// <summary>Whether <paramref name="glyph"/> of <paramref name="font"/> is drawn in colour.</summary>
    bool IsColorGlyph(FontId font, ushort glyph);

    /// <summary>The advance of <paramref name="glyph"/> at <paramref name="size"/>, in logical pixels.</summary>
    float GlyphAdvance(FontId font, ushort glyph, float size);
}

/// <summary>A stretch of a shaped run drawn as one DOM text span.</summary>
internal struct GlyphSegment
{
    /// <summary>The first glyph of the segment.</summary>
    public int GlyphStart;

    /// <summary>The glyph after the segment's last.</summary>
    public int GlyphEnd;

    /// <summary>The segment's text, as a range of the run's text.</summary>
    public int TextStart;

    /// <summary>The end of the segment's text (exclusive).</summary>
    public int TextEnd;

    /// <summary>The font of the segment's first glyph.</summary>
    public FontId Font;

    /// <summary>The width the shaper gave the segment, or NaN when it is not known.</summary>
    public float ExpectedAdvance;

    /// <summary>
    /// Whether the browser may spread a width difference over the segment's characters with <c>letter-spacing</c>:
    /// each character is one glyph and no character joins its neighbours, so spacing them does not break the text apart.
    /// </summary>
    public bool LetterSpacingSafe;
}

/// <summary>
/// Splits a shaped run into the stretches the browser can lay out as plain text: one font, one baseline and no gaps.
/// A segment breaks only between clusters, so a cluster whose glyphs come from several fonts stays whole. Colour glyphs
/// the run does not draw, and tabs, which the browser would lay out at its own tab stops, are left out.
/// </summary>
internal static class GlyphSegmenter
{
    private const float GapTolerance = 0.5f;
    private const float BaselineTolerance = 0.05f;

    /// <summary>
    /// The next segment of the run from <paramref name="index"/>, which it advances past the segment; false when no glyph
    /// is left to draw.
    /// </summary>
    public static bool TryNext(
        ReadOnlySpan<ShapedGlyph> glyphs,
        ReadOnlySpan<char> text,
        int textStart,
        bool rightToLeft,
        float runAdvance,
        float fontSize,
        bool drawsColorGlyphs,
        IDomGlyphSource? source,
        ref int index,
        out GlyphSegment segment)
    {
        segment = default;
        int count = glyphs.Length;
        while (index < count && IsSkipped(in glyphs[index], text, textStart, drawsColorGlyphs, source))
            index++;
        if (index >= count)
            return false;

        int start = index;
        FontId font = glyphs[start].Font;
        float y = glyphs[start].Y;
        float pen = glyphs[start].X + Advance(source, in glyphs[start], fontSize);
        int cluster = glyphs[start].Cluster;
        bool brokeOnFont = false;
        index++;

        while (index < count)
        {
            ref readonly ShapedGlyph g = ref glyphs[index];
            if (IsSkipped(in g, text, textStart, drawsColorGlyphs, source))
                break;
            if (g.Cluster != cluster)
            {
                // Letters that join are never split apart: the shaper's cursive positioning moves them off their nominal
                // advances and their baseline, which the browser, shaping the same font, does too.
                bool joins = JoinsAcross(text, textStart, cluster, g.Cluster);
                if (MathF.Abs(g.Y - y) > BaselineTolerance && !joins)
                    break;
                if (source is not null && g.X - pen > GapTolerance && !joins)
                    break;
                if (g.Font != font)
                {
                    brokeOnFont = true;
                    break;
                }
            }

            pen = MathF.Max(pen, g.X + Advance(source, in g, fontSize));
            cluster = g.Cluster;
            index++;
        }

        int end = index;
        int textFrom;
        int textTo;
        if (!rightToLeft)
        {
            textFrom = glyphs[start].Cluster - textStart;
            textTo = end < count ? glyphs[end].Cluster - textStart : text.Length;
        }
        else
        {
            textFrom = glyphs[end - 1].Cluster - textStart;
            textTo = start > 0 ? glyphs[start - 1].Cluster - textStart : text.Length;
        }

        textFrom = Math.Clamp(textFrom, 0, text.Length);
        textTo = Math.Clamp(textTo, textFrom, text.Length);

        float x = glyphs[start].X;
        float expected;
        if (end == count && start == 0 && float.IsFinite(runAdvance))
            expected = runAdvance - x;
        else if (source is null)
            expected = float.NaN;
        else if (brokeOnFont)
            expected = glyphs[end].X - x;
        else if (end == count && float.IsFinite(runAdvance))
            expected = MathF.Max(pen, runAdvance) - x;
        else
            expected = pen - x;

        segment.GlyphStart = start;
        segment.GlyphEnd = end;
        segment.TextStart = textFrom;
        segment.TextEnd = textTo;
        segment.Font = font;
        segment.ExpectedAdvance = expected;
        segment.LetterSpacingSafe = end - start == textTo - textFrom && !HasJoiningCharacters(text[textFrom..textTo]);
        return true;
    }

    private static float Advance(IDomGlyphSource? source, in ShapedGlyph glyph, float fontSize) =>
        source is null ? 0f : source.GlyphAdvance(glyph.Font, glyph.Glyph, fontSize);

    private static bool IsSkipped(in ShapedGlyph glyph, ReadOnlySpan<char> text, int textStart, bool drawsColorGlyphs, IDomGlyphSource? source)
    {
        int at = glyph.Cluster - textStart;
        if ((uint)at < (uint)text.Length && text[at] == '\t')
            return true;
        return !drawsColorGlyphs && source is not null && source.IsColorGlyph(glyph.Font, glyph.Glyph);
    }

    // Whether the characters that start two clusters both belong to a joining script, so that they may be joined.
    private static bool JoinsAcross(ReadOnlySpan<char> text, int textStart, int cluster, int nextCluster)
    {
        int a = cluster - textStart, b = nextCluster - textStart;
        return (uint)a < (uint)text.Length && (uint)b < (uint)text.Length &&
            IsJoining(text[a]) && IsJoining(text[b]);
    }

    private static bool IsJoining(char c) =>
        c is (>= '؀' and <= 'ࣿ') or (>= '᠀' and <= '᢯') or (>= 'ꡀ' and <= '꡿')
            or (>= 'ﭐ' and <= '﷿') or (>= 'ﹰ' and <= '﻿') or '‌' or '‍';

    /// <summary>Whether <paramref name="text"/> has characters of a script whose letters join, or a joiner.</summary>
    internal static bool HasJoiningCharacters(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (IsJoining(c))
                return true;
        }

        return false;
    }
}
