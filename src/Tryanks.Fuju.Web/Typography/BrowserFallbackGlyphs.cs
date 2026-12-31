using Tryanks.Fuju.Web.HarfRust;
using Fuju.Typography;
using Tryanks.Fuju.Web.Interop;

namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// Text no font of the application covers (Chinese, Japanese, Korean, emoji and every other script the bundled fonts
/// lack), measured and drawn by the browser in the user's own fonts with a 2D canvas: a browser gives a page no font
/// files, but it draws any text.
/// </summary>
internal sealed unsafe class BrowserFallbackGlyphs : IFallbackGlyphSource
{
    private readonly Dictionary<(FallbackFont Font, float Size), FontMetrics> _metrics = [];
    private readonly double[] _measured = new double[7];

    /// <inheritdoc/>
    public float Advance(in FallbackGlyph glyph, float size) => (float)Measure(glyph.Font, glyph.Text, glyph.RightToLeft, size)[0];

    /// <inheritdoc/>
    public FontMetrics Metrics(in FallbackFont font, float size)
    {
        if (!_metrics.TryGetValue((font, size), out FontMetrics metrics))
        {
            ReadOnlySpan<double> m = Measure(font, "水", rightToLeft: false, size);
            float ascent = (float)m[1], descent = (float)m[2];
            float line = Math.Max(size / 14, 0.5f);
            metrics = new FontMetrics(ascent, descent, 0, size / 10, line, size / 4, line);
            _metrics[(font, size)] = metrics;
        }

        return metrics;
    }

    /// <inheritdoc/>
    public GlyphBitmap Rasterize(in FallbackGlyph glyph, float size, float scale, float subpixelX, float subpixelY)
    {
        Image image = Draw(glyph, size * scale, subpixelX, subpixelY);
        if (image.Width == 0)
            return new GlyphBitmap(0, 0, 0, 0, []);
        return FallbackGlyphImage.IsColoured(image.Pixels)
            ? GlyphBitmap.ColorGlyph
            : new GlyphBitmap(image.Width, image.Height, image.Left, image.Top, FallbackGlyphImage.Coverage(image.Pixels));
    }

    /// <inheritdoc/>
    public ColorGlyphBitmap RasterizeColor(in FallbackGlyph glyph, float size, float scale, float subpixelX, float subpixelY)
    {
        Image image = Draw(glyph, size * scale, subpixelX, subpixelY);
        if (image.Width == 0)
            return default;
        FallbackGlyphImage.Premultiply(image.Pixels);

        // Safari draws a coloured glyph where it falls (the slope of fuju_domweb_text_draw sees to it). Chromium draws its
        // bitmap on whole pixels, up to three quarters of one beside, and measures it in whole pixels too: a page cannot
        // tell by how much, so the offsets are the ones asked for.
        return new ColorGlyphBitmap(image.Width, image.Height, image.Left, image.Top, image.Pixels);
    }

    private ReadOnlySpan<double> Measure(in FallbackFont font, string text, bool rightToLeft, float size)
    {
        string language = font.Language ?? "";
        fixed (char* t = text)
        fixed (char* f = font.Family)
        fixed (char* l = language)
        fixed (double* m = _measured)
        {
            Browser.fuju_domweb_text_measure(t, text.Length, f, font.Family.Length, l, language.Length, font.Weight, font.Italic ? 1 : 0,
                rightToLeft ? 1 : 0, size, m);
        }

        return _measured;
    }

    // The text at a size in device pixels, its origin (subpixelX, subpixelY) into a pixel, on an image that holds all
    // its ink with a pixel to spare on each side.
    private Image Draw(in FallbackGlyph glyph, float size, float subpixelX, float subpixelY)
    {
        FallbackFont font = glyph.Font;
        ReadOnlySpan<double> m = Measure(font, glyph.Text, glyph.RightToLeft, size);
        (int left, int top, int width, int height) = FallbackGlyphImage.Box(m[3], m[4], m[5], m[6], subpixelX, subpixelY);
        if (width <= 0 || height <= 0)
            return default;
        byte[] pixels = new byte[width * height * 4];
        string language = font.Language ?? "";
        fixed (char* t = glyph.Text)
        fixed (char* f = font.Family)
        fixed (char* l = language)
        fixed (byte* p = pixels)
        {
            Browser.fuju_domweb_text_draw(t, glyph.Text.Length, f, font.Family.Length, l, language.Length, font.Weight, font.Italic ? 1 : 0,
                glyph.RightToLeft ? 1 : 0, size, -left + subpixelX, -top + subpixelY, width, height, p);
        }

        return new Image(width, height, left, top, pixels);
    }

    private readonly struct Image(int width, int height, int left, int top, byte[] pixels)
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public int Left { get; } = left;
        public int Top { get; } = top;
        public byte[] Pixels { get; } = pixels;
    }
}

/// <summary>What <see cref="BrowserFallbackGlyphs"/> does with the pixels the browser draws.</summary>
internal static class FallbackGlyphImage
{
    /// <summary>
    /// The image, relative to the origin in device pixels, that holds ink reaching <paramref name="inkLeft"/> left of the
    /// origin, <paramref name="inkRight"/> right of it, <paramref name="inkAscent"/> above the baseline and
    /// <paramref name="inkDescent"/> below it, with the origin
    /// (<paramref name="subpixelX"/>, <paramref name="subpixelY"/>) into its pixel.
    /// </summary>
    public static (int Left, int Top, int Width, int Height) Box(double inkLeft, double inkRight, double inkAscent, double inkDescent, float subpixelX, float subpixelY)
    {
        if (!(inkLeft + inkRight > 0) || !(inkAscent + inkDescent > 0))
            return default;
        int left = -(int)Math.Ceiling(inkLeft - subpixelX) - 1;
        int right = (int)Math.Ceiling(inkRight + subpixelX) + 1;
        int top = -(int)Math.Ceiling(inkAscent - subpixelY) - 1;
        int bottom = (int)Math.Ceiling(inkDescent + subpixelY) + 1;
        return (left, top, right - left, bottom - top);
    }

    /// <summary>Whether text drawn in black came out in colours of its own: an emoji.</summary>
    public static bool IsColoured(ReadOnlySpan<byte> rgba)
    {
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] > 32 && Math.Max(rgba[i], Math.Max(rgba[i + 1], rgba[i + 2])) > 48)
                return true;
        }

        return false;
    }

    /// <summary>The alpha of each pixel, the coverage of text drawn in one colour.</summary>
    public static byte[] Coverage(ReadOnlySpan<byte> rgba)
    {
        byte[] coverage = new byte[rgba.Length / 4];
        for (int i = 0; i < coverage.Length; i++)
            coverage[i] = rgba[(i * 4) + 3];
        return coverage;
    }

    /// <summary>Turns the canvas's unpremultiplied pixels into premultiplied ones, in place.</summary>
    public static void Premultiply(Span<byte> rgba)
    {
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            if (a == 255)
                continue;
            rgba[i] = (byte)((rgba[i] * a + 127) / 255);
            rgba[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            rgba[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
        }
    }
}
