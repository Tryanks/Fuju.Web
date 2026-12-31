using Fuju.Typography;
using Tryanks.Fuju.Web.HarfRust;

namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// Text no bundled font covers, for a page served by a desktop application: the browser draws it in its own fonts at
/// the advance measured here, with the application's platform's text system (<see cref="App.TextSystem"/>, its system
/// fonts) when one is given, otherwise by the
/// width such text usually has (an em for an ideograph, a kana, a Hangul syllable or an emoji, about half an em for a
/// letter). The page corrects each span to the advance, so a mismatch moves the glyphs within their cell but never
/// the layout. It is asked during layout, so it never waits for the browser.
/// </summary>
internal sealed class MeasuredFallbackGlyphs : IFallbackGlyphSource
{
    private readonly ITextSystem? _measurer;
    private readonly GlyphBuffer _buffer = new();
    private readonly Dictionary<(FallbackGlyph Glyph, float Size), float> _advances = [];
    private readonly Dictionary<(FallbackFont Font, float Size), FontMetrics> _metrics = [];
    private bool _measurerFailed;

    /// <param name="measurer">
    /// The application's platform's text system, or null to estimate. It is only asked to resolve, measure and shape:
    /// the core gives it the application's fonts, and the pages' are not its.
    /// </param>
    public MeasuredFallbackGlyphs(ITextSystem? measurer) => _measurer = measurer;

    /// <inheritdoc/>
    public float Advance(in FallbackGlyph glyph, float size)
    {
        if (_advances.TryGetValue((glyph, size), out float advance))
            return advance;
        advance = Measure(glyph, size) ?? Estimate(glyph.Text, size);
        _advances[(glyph, size)] = advance;
        return advance;
    }

    /// <inheritdoc/>
    public FontMetrics Metrics(in FallbackFont font, float size)
    {
        if (_metrics.TryGetValue((font, size), out FontMetrics metrics))
            return metrics;
        float line = Math.Max(size / 14, 0.5f);
        metrics = new FontMetrics(size * 0.88f, size * 0.12f, 0, size / 10, line, size / 4, line);
        if (_measurer is not null && !_measurerFailed)
        {
            try
            {
                FontMetrics own = _measurer.GetFontMetrics(_measurer.ResolveFont(new FontDescriptor(null, font.Weight, font.Italic)), size);
                if (own.Ascent > 0 && float.IsFinite(own.Ascent) && float.IsFinite(own.Descent))
                    metrics = new FontMetrics(own.Ascent, own.Descent, 0, size / 10, line, size / 4, line);
            }
            catch (Exception)
            {
                // The desktop's text system is not the package's to fix: estimate from here on.
                _measurerFailed = true;
            }
        }

        _metrics[(font, size)] = metrics;
        return metrics;
    }

    /// <summary>Nothing: the browser draws such text as text.</summary>
    public GlyphBitmap Rasterize(in FallbackGlyph glyph, float size, float scale, float subpixelX, float subpixelY) => new(0, 0, 0, 0, []);

    /// <summary>Nothing: the browser draws such text as text.</summary>
    public ColorGlyphBitmap RasterizeColor(in FallbackGlyph glyph, float size, float scale, float subpixelX, float subpixelY) => default;

    private float? Measure(in FallbackGlyph glyph, float size)
    {
        if (_measurer is null || _measurerFailed || glyph.Text.Length == 0)
            return null;
        try
        {
            FontId font = _measurer.ResolveFont(new FontDescriptor(null, glyph.Font.Weight, glyph.Font.Italic));
            _buffer.Clear();
            _measurer.ShapeRun(glyph.Text, new ShapingRun(0, glyph.Text.Length, font, size, glyph.RightToLeft ? (byte)1 : (byte)0, glyph.Font.Language), _buffer);
            float width = _buffer.RunCount > 0 ? _buffer.RunWidths[_buffer.RunCount - 1] : 0;
            return width > 0 && float.IsFinite(width) ? width : null;
        }
        catch (Exception)
        {
            _measurerFailed = true;
            return null;
        }
    }

    /// <summary>The width text of this kind usually has: an em per wide character (East Asian wide, emoji), half an em otherwise.</summary>
    internal static float Estimate(string text, float size)
    {
        float width = 0;
        bool emoji = false;
        for (int i = 0; i < text.Length; i++)
        {
            int c = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                c = char.ConvertToUtf32(text[i], text[++i]);
            if (c is 0x200D or 0xFE0F or >= 0x1F3FB and <= 0x1F3FF or >= 0xE0020 and <= 0xE007F)
                continue; // joiners, presentation selectors, skin tones and tags draw no width of their own
            if (c >= 0x1F000 || c is >= 0x2600 and <= 0x27BF)
            {
                // An emoji, or a sequence of them that the browser draws as one.
                if (!emoji)
                    width += size * 1.2f;
                emoji = true;
                continue;
            }

            emoji = false;
            bool wide = c is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
                or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x20000 and <= 0x3FFFD;
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.EnclosingMark)
                continue;
            width += wide ? size : size * 0.55f;
        }

        return width;
    }
}
