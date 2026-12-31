using Tryanks.Fuju.Web.HarfRust;
using Fuju.Imaging;
using Fuju.Typography;
using Tryanks.Fuju.Web.Presentation;

namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// The browser text system: shapes text with HarfRust using in-memory fonts loaded via
/// <see cref="ITextSystem.AddFont"/> and rasterises glyph outlines and colour glyphs in C#; text none of those fonts
/// covers is measured and drawn by the browser in the user's own fonts (<see cref="BrowserFallbackGlyphs"/>).
/// </summary>
public sealed class WebTextSystem : ITextSystem, IDomGlyphSource, IDisposable
{
    private readonly HarfRustTextSystem _inner;

    private readonly List<FontFaceRegistration> _added = [];
    private Action<FontFaceRegistration>? _onFontAdded;

    /// <summary>Creates a browser text system backed by an in-memory <see cref="WebFontCatalog"/>.</summary>
    public WebTextSystem()
        : this(new BrowserFallbackGlyphs())
    {
    }

    /// <summary>
    /// Creates the text system with what measures and draws the text no added font covers: the page in WebAssembly, a
    /// measurement on the desktop when the page is served to a browser.
    /// </summary>
    internal WebTextSystem(IFallbackGlyphSource fallback)
    {
        _inner = new HarfRustTextSystem(new WebFontCatalog(), unavailableReason: null, fallback);
    }

    /// <summary>
    /// Sets what receives each face added from now on, to register it with the page; faces added before a handler is set
    /// wait in <see cref="DrainPendingRegistrations"/>.
    /// </summary>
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
            _inner.DrainPendingRegistrations(_added);
            foreach (FontFaceRegistration reg in _added)
                handler(reg);
            _added.Clear();
        }
    }

    /// <summary>Moves the faces added and not yet registered into <paramref name="destination"/>.</summary>
    internal void DrainPendingRegistrations(List<FontFaceRegistration> destination) => _inner.DrainPendingRegistrations(destination);

    bool IDomGlyphSource.TryDescribeForDom(FontId font, out DomFontDescriptor descriptor) =>
        _inner.TryDescribeForDom(font, out descriptor);

    bool IDomGlyphSource.IsColorGlyph(FontId font, ushort glyph) =>
        _inner.IsColorGlyph(font, glyph);

    float IDomGlyphSource.GlyphAdvance(FontId font, ushort glyph, float size) =>
        _inner.GlyphAdvance(font, glyph, size);

    /// <inheritdoc/>
    public FontId ResolveFont(in FontDescriptor descriptor) => _inner.ResolveFont(descriptor);

    /// <inheritdoc/>
    public bool HasFamily(string family) => _inner.HasFamily(family);

    /// <inheritdoc/>
    public bool AppendGlyphOutline(FontId font, ushort glyph, float size, PathBuilder path, in System.Numerics.Matrix3x2 transform) =>
        _inner.AppendGlyphOutline(font, glyph, size, path, transform);

    /// <inheritdoc/>
    public FontMetrics GetFontMetrics(FontId font, float size) => _inner.GetFontMetrics(font, size);

    /// <inheritdoc/>
    public void ShapeRun(ReadOnlySpan<char> text, in ShapingRun run, GlyphBuffer output) =>
        _inner.ShapeRun(text, run, output);

    /// <inheritdoc/>
    public GlyphCorrection GlyphCorrection => _inner.GlyphCorrection;

    /// <inheritdoc/>
    public GlyphBitmap RasterizeGlyph(FontId font, ushort glyph, float size, float scale, float subpixelX, float subpixelY, int tone) =>
        _inner.RasterizeGlyph(font, glyph, size, scale, subpixelX, subpixelY, tone);

    /// <inheritdoc/>
    public ColorGlyphBitmap RasterizeColorGlyph(FontId font, ushort glyph, float size, float scale, float subpixelX, float subpixelY, Color foreground) =>
        _inner.RasterizeColorGlyph(font, glyph, size, scale, subpixelX, subpixelY, foreground);

    /// <summary>Releases all native HarfRust font, buffer, and painter resources.</summary>
    public void Dispose() => _inner.Dispose();
}
