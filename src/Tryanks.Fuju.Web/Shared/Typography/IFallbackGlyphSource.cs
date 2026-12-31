using Fuju.Typography;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// The platform's own text drawing, for text that no face <see cref="HarfRustTextSystem"/> can open covers: the
/// browser, which gives a page no font files but draws any text in the user's fonts. Each glyph of such a face is a
/// piece of text the platform measures and draws whole.
/// </summary>
internal interface IFallbackGlyphSource
{
    /// <summary>The advance width of <paramref name="glyph"/>, in logical pixels.</summary>
    float Advance(in FallbackGlyph glyph, float size);

    /// <summary>The vertical metrics of the platform's fonts for <paramref name="font"/> at a size, in logical pixels.</summary>
    FontMetrics Metrics(in FallbackFont font, float size);

    /// <summary>
    /// Rasterises <paramref name="glyph"/> as <see cref="ITextSystem.RasterizeGlyph"/> does, with the coverage the platform
    /// blends for black text.
    /// </summary>
    GlyphBitmap Rasterize(in FallbackGlyph glyph, float size, float scale, float subpixelX, float subpixelY);

    /// <summary>Rasterises a glyph that <see cref="Rasterize"/> reported in colour, as <see cref="ITextSystem.RasterizeColorGlyph"/> does.</summary>
    ColorGlyphBitmap RasterizeColor(in FallbackGlyph glyph, float size, float scale, float subpixelX, float subpixelY);
}

/// <summary>What the platform is asked to draw text in: the requested face's family, weight and slant, and the language.</summary>
internal readonly struct FallbackFont : IEquatable<FallbackFont>
{
    public FallbackFont(string family, int weight, bool italic, string? language)
    {
        Family = family;
        Weight = weight;
        Italic = italic;
        Language = language;
    }

    /// <summary>The family of the face the text was asked for in; the platform's own fonts stand in for it.</summary>
    public string Family { get; }

    /// <summary>The weight, 1 to 1000.</summary>
    public int Weight { get; }

    /// <summary>Whether italic was asked for.</summary>
    public bool Italic { get; }

    /// <summary>The BCP 47 tag that decides regional forms (which Han glyphs), or null for the user's language.</summary>
    public string? Language { get; }

    public bool Equals(FallbackFont other) => string.Equals(Family, other.Family, StringComparison.Ordinal) && Weight == other.Weight &&
        Italic == other.Italic && string.Equals(Language, other.Language, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is FallbackFont other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(string.GetHashCode(Family, StringComparison.Ordinal), Weight, Italic,
        Language is null ? 0 : string.GetHashCode(Language, StringComparison.Ordinal));
}

/// <summary>One glyph of a fallback face: a grapheme cluster, or a word of a script whose letters join, drawn whole.</summary>
internal readonly struct FallbackGlyph : IEquatable<FallbackGlyph>
{
    public FallbackGlyph(FallbackFont font, string text, bool rightToLeft)
    {
        Font = font;
        Text = text;
        RightToLeft = rightToLeft;
    }

    /// <summary>The face.</summary>
    public FallbackFont Font { get; }

    /// <summary>The characters.</summary>
    public string Text { get; }

    /// <summary>Whether the text is drawn right to left.</summary>
    public bool RightToLeft { get; }

    public bool Equals(FallbackGlyph other) => Font.Equals(other.Font) && string.Equals(Text, other.Text, StringComparison.Ordinal) && RightToLeft == other.RightToLeft;

    public override bool Equals(object? obj) => obj is FallbackGlyph other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Font, string.GetHashCode(Text, StringComparison.Ordinal), RightToLeft);
}
