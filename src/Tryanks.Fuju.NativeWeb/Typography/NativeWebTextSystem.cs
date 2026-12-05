using Tryanks.Fuju.NativeWeb.HarfRust;
using Fuju.Imaging;
using Fuju.Typography;

namespace Tryanks.Fuju.NativeWeb.Typography;

/// <summary>
/// The browser text system: shapes text with HarfRust using in-memory fonts loaded via
/// <see cref="ITextSystem.AddFont"/> and rasterises glyph outlines and colour glyphs in C#; text none of those fonts
/// covers is measured and drawn by the browser in the user's own fonts (<see cref="BrowserFallbackGlyphs"/>).
/// </summary>
public sealed class NativeWebTextSystem : ITextSystem, IDisposable
{
    private readonly HarfRustTextSystem _inner;

    private Action<FontFaceRegistration>? _onFontAdded;

    /// <summary>Creates a browser text system backed by an in-memory <see cref="NativeWebFontCatalog"/>.</summary>
    public NativeWebTextSystem()
    {
        _inner = new HarfRustTextSystem(new NativeWebFontCatalog(), unavailableReason: null, new BrowserFallbackGlyphs());
    }

    internal void SetRegistrationHandler(Action<FontFaceRegistration>? handler) => _onFontAdded = handler;

    /// <summary>Overrides the default interface font family if a matching font has been loaded.</summary>
    internal bool SetInterfaceFamily(string? family) => _inner.SetInterfaceFamily(family);

    /// <inheritdoc/>
    public void AddFont(ReadOnlySpan<byte> data)
    {
        _inner.AddFont(data);
        SvgFontFamilies.AddFontData(data);
        if (_onFontAdded is { } handler)
        {
            foreach (ref readonly FontFaceRegistration reg in _inner.DrainPendingRegistrations())
                handler(reg);
        }
    }

    internal ReadOnlySpan<FontFaceRegistration> DrainPendingRegistrations() => _inner.DrainPendingRegistrations();

    internal bool TryDescribeForDom(FontId font, out DomFontDescriptor descriptor) =>
        _inner.TryDescribeForDom(font, out descriptor);

    internal bool IsColorGlyph(FontId font, ushort glyph) =>
        _inner.IsColorGlyph(font, glyph);

    internal float GlyphAdvance(FontId font, ushort glyph, float size) =>
        _inner.GlyphAdvance(font, glyph, size);

    /// <inheritdoc/>
    public FontId ResolveFont(in FontDescriptor descriptor) => _inner.ResolveFont(descriptor);

    /// <inheritdoc/>
    public FontMetrics GetFontMetrics(FontId font, float size) => _inner.GetFontMetrics(font, size);

    /// <inheritdoc/>
    public void ShapeRun(ReadOnlySpan<char> text, in ShapingRun run, GlyphBuffer output) =>
        _inner.ShapeRun(text, run, output);

    /// <inheritdoc/>
    public GlyphBitmap RasterizeGlyph(FontId font, ushort glyph, float size, float scale, float subpixelX) =>
        _inner.RasterizeGlyph(font, glyph, size, scale, subpixelX);

    /// <inheritdoc/>
    public ColorGlyphBitmap RasterizeColorGlyph(FontId font, ushort glyph, float size, float scale, float subpixelX, Color foreground) =>
        _inner.RasterizeColorGlyph(font, glyph, size, scale, subpixelX, foreground);

    /// <summary>Releases all native HarfRust font, buffer, and painter resources.</summary>
    public void Dispose() => _inner.Dispose();
}
