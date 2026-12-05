using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Fuju.Typography;
using Fuju.Typography.Rasterization;
using Fuju.Typography.Unicode;
using HarfRustApi = Tryanks.Fuju.Web.HarfRust.Interop.HarfRust;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// Shared HarfRust typography engine: font resolution and fallback through <see cref="IFontCatalog"/>, shaping with
/// HarfRust, outline extraction through Skrifa/HarfRust draw callbacks, rasterisation with
/// <see cref="OutlineRasterizer"/>, and colour glyph painting via <see cref="ColorGlyphPainter"/>.
/// </summary>
internal sealed unsafe class HarfRustTextSystem : ITextSystem, IDisposable
{
    private const float LargestBelowOne = 0.99999994f;

    private readonly IFontCatalog? _catalog;
    private readonly IFallbackGlyphSource? _fallbackGlyphs;
    private readonly Dictionary<FallbackFont, int> _fallbackFaces = [];
    private readonly List<FontEntry> _fonts = [];
    private readonly Dictionary<FontDescriptor, int> _byDescriptor = [];
    private readonly Dictionary<EntryKey, int> _byKey = [];
    private readonly Dictionary<string, FontFace?> _faces = new(StringComparer.Ordinal);
    private readonly Dictionary<ChainKey, IFallbackList> _chains = [];
    private readonly Dictionary<long, int> _fallbackByCodePoint = [];
    private readonly Dictionary<(string Path, int Index), string> _faceCssFamilies = [];
    private readonly List<Tryanks.Fuju.Web.Typography.FontFaceRegistration> _registrations = [];
    private readonly List<Tryanks.Fuju.Web.Typography.DomFontDescriptor?> _domDescriptors = [];
    private readonly OutlineRasterizer _rasterizer = new();
    private readonly OutlineSink _sink;
    private ColorGlyphPainter? _colorPainter;
    private readonly nint _drawFuncs;
    private readonly nint _buffer;
    private Piece[] _pieces = new Piece[16];
    private AppFace[]? _appFaces;
    private int _appFaceCount;
    private nint[]? _appData;
    private int _appDataCount;
    private Func<string, int, bool, FaceMatch?>? _matchApp;
    private byte _runHan;
    private nint _runHarfRustLanguage;
    private string? _interfaceFamily;
    private bool _disposed;

    /// <summary>Creates a text system over <paramref name="catalog"/>.</summary>
    /// <param name="catalog">The faces it can open.</param>
    /// <param name="unavailableReason">Why the system's fonts are not available, or null when they are.</param>
    /// <param name="fallbackGlyphs">
    /// The platform's own text drawing, for the characters no face covers; null where there is none, and those characters
    /// show the requested face's missing-glyph box.
    /// </param>
    public HarfRustTextSystem(IFontCatalog? catalog, string? unavailableReason, IFallbackGlyphSource? fallbackGlyphs = null)
    {
        _catalog = catalog;
        _fallbackGlyphs = fallbackGlyphs;
        UnavailableReason = unavailableReason;
        _sink = new OutlineSink(_rasterizer);
        _drawFuncs = OutlineSink.CreateDrawFuncs();
        _buffer = HarfRustApi.hr_buffer_create();
        Resolve(new FontDescriptor(null, 400, false));
        if (_catalog is not null && _fonts[0].Family.Length > 0)
            global::Fuju.Imaging.SvgFontFamilies.SansSerif ??= _fonts[0].Family;
    }

    /// <summary>Why the system's fonts are not available, or null when they are.</summary>
    public string? UnavailableReason { get; }

    /// <summary>Overrides the interface family; returns whether cached descriptors changed.</summary>
    public bool SetInterfaceFamily(string? family)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(family) || _catalog is null || !_catalog.Match(family, 400, false, out _))
            family = null;
        if (string.Equals(family, _interfaceFamily, StringComparison.Ordinal))
            return false;
        _interfaceFamily = family;
        _byDescriptor.Clear();
        return true;
    }

    /// <inheritdoc/>
    public void AddFont(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FontFaceInfo[] infos = FontFaceInfo.Read(data);
        byte* copy = (byte*)NativeMemory.Alloc((nuint)data.Length);
        data.CopyTo(new Span<byte>(copy, data.Length));
        string path = "app-font:" + _appDataCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var opened = new FontFace[infos.Length];
        for (int i = 0; i < infos.Length; i++)
        {
            FontFace? face = FontFace.FromMemory(copy, (uint)data.Length, infos[i].Index, path);
            if (face is null)
            {
                for (int j = 0; j < i; j++)
                    opened[j].Dispose();
                NativeMemory.Free(copy);
                throw new ArgumentException("HarfRust cannot open the font.", nameof(data));
            }

            opened[i] = face;
        }

        _appData ??= new nint[2];
        if (_appDataCount == _appData.Length)
            Array.Resize(ref _appData, _appDataCount * 2);
        _appData[_appDataCount++] = (nint)copy;
        _appFaces ??= new AppFace[4];
        if (_appFaces.Length < _appFaceCount + infos.Length)
            Array.Resize(ref _appFaces, Math.Max(_appFaces.Length * 2, _appFaceCount + infos.Length));
        for (int i = 0; i < infos.Length; i++)
        {
            _faces[FaceKey(path, infos[i].Index)] = opened[i];
            int faceIndex = _appFaceCount;
            _appFaces[_appFaceCount++] = new AppFace(infos[i], path);
            (_catalog as IMutableFontCatalog)?.OnFontAdded(infos[i], path, opened[i]);

            string cssFamily = "fuju-face-" + faceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _faceCssFamilies[(path, infos[i].Index)] = cssFamily;
            _registrations.Add(new Tryanks.Fuju.Web.Typography.FontFaceRegistration(
                cssFamily,
                Tryanks.Fuju.Web.Typography.FontCollection.ExtractFace(data, infos[i].Index),
                opened[i].HasWeightAxis,
                opened[i].MinWeight,
                opened[i].MaxWeight,
                infos[i].Weight,
                infos[i].Italic));
        }

        if (OperatingSystem.IsBrowser() && infos.Length > 0 && !string.IsNullOrEmpty(infos[0].Family))
            global::Fuju.Imaging.SvgFontFamilies.SansSerif ??= infos[0].Family;
        _matchApp ??= MatchApp;
        _domDescriptors.Clear();
        _byDescriptor.Clear();
        _chains.Clear();
        _fallbackByCodePoint.Clear();
    }

    /// <inheritdoc/>
    public FontId ResolveFont(in FontDescriptor descriptor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FontId(Resolve(descriptor));
    }

    /// <inheritdoc/>
    public FontMetrics GetFontMetrics(FontId font, float size)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidatePositive(size, nameof(size));
        FontEntry entry = Entry(font);
        FontFace? face = entry.Face;
        if (entry.Fallback is { } fallback)
            return _fallbackGlyphs!.Metrics(fallback.Font, size);
        if (face is null)
            return new FontMetrics(size * 0.8f, size * 0.2f, 0, size / 10, Math.Max(size / 14, 0.5f), size / 4, Math.Max(size / 14, 0.5f));
        float k = size / face.UnitsPerEm;
        MetricDeltas d = entry.Deltas;
        float underline = face.UnderlineThickness > 0 ? (face.UnderlineThickness + d.UnderlineThickness) * k : Math.Max(size / 14, 0.5f);
        float strike = face.StrikethroughThickness > 0 ? (face.StrikethroughThickness + d.StrikethroughThickness) * k : underline;
        return new FontMetrics(Math.Max(0, face.Ascent + d.Ascent) * k, Math.Max(0, face.Descent + d.Descent) * k, Math.Max(0, face.LineGap + d.LineGap) * k,
            (face.UnderlineOffset + d.UnderlineOffset) * k, underline, (face.StrikethroughOffset + d.StrikethroughOffset) * k, strike)
        {
            CapHeight = face.CapHeight > 0 ? (face.CapHeight + d.CapHeight) * k : 0,
            XHeight = face.XHeight > 0 ? (face.XHeight + d.XHeight) * k : 0,
        };
    }

    /// <inheritdoc/>
    public void ShapeRun(ReadOnlySpan<char> text, in ShapingRun run, GlyphBuffer output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(output);
        ValidatePositive(run.Size, nameof(run));
        if (run.Start < 0 || run.Length < 0 || run.Start + run.Length > text.Length)
            throw new ArgumentOutOfRangeException(nameof(run), "The run lies outside the text.");
        FontEntry primary = Entry(run.Font);
        _runHan = Languages.HanFor(run.Language);
        _runHarfRustLanguage = run.Language is null ? 0 : Languages.HarfRustLanguage(run.Language);
        if (run.Length == 0)
        {
            output.EndRun(0);
            return;
        }

        int count = Segment(text, run.Start, run.Start + run.Length, primary);
        output.Reserve(run.Length);
        float pen = 0;
        bool rtl = run.IsRightToLeft;
        for (int n = 0; n < count; n++)
        {
            ref Piece piece = ref _pieces[rtl ? count - 1 - n : n];
            pen = ShapePiece(text, piece, rtl, run.Size, pen, output);
        }

        output.EndRun(pen);
    }

    /// <inheritdoc/>
    public GlyphBitmap RasterizeGlyph(FontId font, ushort glyph, float size, float scale, float subpixelX)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidatePositive(size, nameof(size));
        ValidatePositive(scale, nameof(scale));
        FontEntry entry = Entry(font);
        FontFace? face = entry.Face;
        if (entry.Fallback is { } fallback)
            return glyph < fallback.Glyphs.Count ? _fallbackGlyphs!.Rasterize(fallback.Glyphs[glyph], size, scale, subpixelX) : Empty;
        if (face is null || glyph >= face.GlyphCount)
            return Empty;
        if (face.HasColourGlyphs && face.IsDrawnInColour(glyph))
            return GlyphBitmap.ColorGlyph;
        subpixelX = float.IsNaN(subpixelX) ? 0 : Math.Clamp(subpixelX, 0, LargestBelowOne);

        OutlineTransform transform = OutlineTransform.ForFontUnits(face.UnitsPerEm, size, scale, subpixelX);
        if (entry.SyntheticItalic)
            transform = transform with { M21 = transform.M11 * GlyphRendering.ObliqueSkew };
        _rasterizer.Begin(transform);
        _sink.OffsetX = 0;
        void* data = (void*)GCHandle.ToIntPtr(_sink.Handle);
        if (HarfRustApi.hr_font_draw_glyph_or_fail(entry.Font, glyph, _drawFuncs, data) == 0)
            return Empty;
        if (entry.SyntheticBold)
        {
            _sink.OffsetX = face.UnitsPerEm * GlyphRendering.EmboldenFraction;
            HarfRustApi.hr_font_draw_glyph_or_fail(entry.Font, glyph, _drawFuncs, data);
        }

        GlyphBitmap bitmap = _rasterizer.Finish();
        if (bitmap.Width > 0)
            GlyphRendering.Correct(bitmap.Coverage.AsSpan(0, bitmap.Width * bitmap.Height));
        return bitmap;
    }

    /// <inheritdoc/>
    public ColorGlyphBitmap RasterizeColorGlyph(FontId font, ushort glyph, float size, float scale, float subpixelX, Color foreground)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidatePositive(size, nameof(size));
        ValidatePositive(scale, nameof(scale));
        FontEntry entry = Entry(font);
        if (entry.Fallback is { } fallback)
            return glyph < fallback.Glyphs.Count ? _fallbackGlyphs!.RasterizeColor(fallback.Glyphs[glyph], size, scale, subpixelX) : default;
        if (entry.Face is not { } face || glyph >= face.GlyphCount || !face.IsDrawnInColour(glyph))
            return default;
        subpixelX = float.IsNaN(subpixelX) ? 0 : Math.Clamp(subpixelX, 0, LargestBelowOne);
        return (_colorPainter ??= new ColorGlyphPainter()).Paint(entry.Font, face, glyph, size * scale, subpixelX, foreground);
    }

    /// <summary>The face behind a font, for tests: its file, index and the settings the font applies.</summary>
    public (string? Path, int Index, float Weight, bool SyntheticBold, bool SyntheticItalic, bool ColourFace) Describe(FontId font)
    {
        FontEntry entry = Entry(font);
        return (entry.Face?.Path, entry.Face?.Index ?? 0, entry.Weight, entry.SyntheticBold, entry.SyntheticItalic, entry.Face?.HasColourGlyphs ?? false);
    }

    /// <summary>The family name behind a resolved font.</summary>
    public string FamilyOf(FontId font) => Entry(font).Family;

    /// <summary>
    /// Moves the font faces added since the last call into <paramref name="destination"/>. The text system keeps no
    /// reference to their bytes afterwards.
    /// </summary>
    internal void DrainPendingRegistrations(List<Tryanks.Fuju.Web.Typography.FontFaceRegistration> destination)
    {
        destination.AddRange(_registrations);
        _registrations.Clear();
    }

    /// <summary>Resolves CSS typography attributes matching a HarfRust <see cref="FontId"/>.</summary>
    /// <remarks>Each font's descriptor is built once and kept, so that painting a run allocates nothing.</remarks>
    internal bool TryDescribeForDom(FontId font, out Tryanks.Fuju.Web.Typography.DomFontDescriptor descriptor)
    {
        if ((uint)font.Value >= (uint)_fonts.Count)
        {
            descriptor = default;
            return false;
        }

        while (_domDescriptors.Count <= font.Value)
            _domDescriptors.Add(null);
        if (_domDescriptors[font.Value] is { } cached)
        {
            descriptor = cached;
            return true;
        }

        if (!DescribeForDom(font, out descriptor))
            return false;
        _domDescriptors[font.Value] = descriptor;
        return true;
    }

    private bool DescribeForDom(FontId font, out Tryanks.Fuju.Web.Typography.DomFontDescriptor descriptor)
    {
        FontEntry entry = _fonts[font.Value];
        if (entry.Fallback is { } fb)
        {
            FallbackFont ff = fb.Font;
            string cssFamily = string.IsNullOrWhiteSpace(ff.Family)
                ? "sans-serif"
                : QuoteCssFamily(ff.Family) + ", sans-serif";
            descriptor = new Tryanks.Fuju.Web.Typography.DomFontDescriptor(
                cssFamily,
                ff.Weight,
                ff.Italic,
                syntheticBold: false,
                syntheticItalic: false,
                isFallback: true,
                ff.Language);
            return true;
        }

        if (entry.Face is { } face)
        {
            string cssFamily = _faceCssFamilies.TryGetValue((face.Path, face.Index), out string? reg)
                ? "'" + reg + "', sans-serif"
                : string.IsNullOrWhiteSpace(entry.Family)
                    ? "sans-serif"
                    : QuoteCssFamily(entry.Family) + ", sans-serif";
            descriptor = new Tryanks.Fuju.Web.Typography.DomFontDescriptor(
                cssFamily,
                (int)MathF.Round(entry.Weight),
                entry.Italic,
                entry.SyntheticBold,
                entry.SyntheticItalic,
                isFallback: false,
                language: null);
            return true;
        }

        descriptor = default;
        return false;
    }

    /// <summary>Whether <paramref name="glyph"/> in <paramref name="font"/> is drawn in colour.</summary>
    internal bool IsColorGlyph(FontId font, ushort glyph) =>
        (uint)font.Value < (uint)_fonts.Count &&
        _fonts[font.Value].Face is { } face &&
        face.HasColourGlyphs &&
        face.IsDrawnInColour(glyph);

    /// <summary>Natural horizontal advance width of <paramref name="glyph"/> in logical pixels.</summary>
    internal float GlyphAdvance(FontId font, ushort glyph, float size)
    {
        if ((uint)font.Value >= (uint)_fonts.Count)
            return 0f;

        FontEntry entry = _fonts[font.Value];
        if (entry.Fallback is { } fb)
            return glyph < fb.Glyphs.Count ? fb.Advance(_fallbackGlyphs!, glyph, size) : 0f;

        if (entry.Face is not { } face || entry.Font == 0)
            return size * 0.5f;

        int advance = HarfRustApi.hr_font_get_glyph_h_advance(entry.Font, glyph);
        float result = advance * (size / face.UnitsPerEm);
        if (entry.SyntheticBold && advance != 0)
            result += size * GlyphRendering.EmboldenFraction;
        return result;
    }

    private static string QuoteCssFamily(string family)
    {
        string trimmed = family.Trim();
        if (string.Equals(trimmed, "sans-serif", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "serif", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "monospace", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "system-ui", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "ui-sans-serif", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "ui-serif", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "ui-monospace", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.ToLowerInvariant();
        }

        return "'" + trimmed.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";
    }

    /// <summary>Releases every face, font, buffer and catalog.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (FontEntry entry in _fonts)
        {
            if (entry.OwnsFont && entry.Font != 0)
                HarfRustApi.hr_font_destroy(entry.Font);
        }

        foreach (FontFace? face in _faces.Values)
            face?.Dispose();
        for (int i = 0; i < _appDataCount; i++)
            NativeMemory.Free((void*)_appData![i]);
        _appDataCount = 0;
        _fonts.Clear();
        _faces.Clear();
        _chains.Clear();
        _catalog?.Dispose();
        HarfRustApi.hr_buffer_destroy(_buffer);
        HarfRustApi.hr_draw_funcs_destroy(_drawFuncs);
        _colorPainter?.Dispose();
        _sink.Handle.Free();
    }

    private static GlyphBitmap Empty => new(0, 0, 0, 0, []);

    private static void ValidatePositive(float value, string name)
    {
        if (!(value > 0) || float.IsInfinity(value))
            throw new ArgumentOutOfRangeException(name, value, "Must be positive and finite.");
    }

    private FontEntry Entry(FontId font)
    {
        if ((uint)font.Value >= (uint)_fonts.Count)
            throw new ArgumentOutOfRangeException(nameof(font), font.Value, "The font is not from this text system.");
        return _fonts[font.Value];
    }

    // ---- Fonts ----

    private int Resolve(in FontDescriptor descriptor)
    {
        int weight = descriptor.Weight <= 0 ? 400 : Math.Clamp(descriptor.Weight, 1, 1000);
        string? family = string.IsNullOrWhiteSpace(descriptor.Family) ? null : descriptor.Family;
        var key = new FontDescriptor(family, weight, descriptor.Italic);
        if (_byDescriptor.TryGetValue(key, out int id))
            return id;

        if (family is not null && _fonts.Count > 0 && _matchApp is { } match && match(family, weight, descriptor.Italic) is { } app)
        {
            id = EntryFor(app, weight, descriptor.Italic);
        }
        else if (family is not null && _fonts.Count > 0)
        {
            if (_catalog is null || !_catalog.Match(family, weight, descriptor.Italic, out FaceMatch named))
                id = Resolve(new FontDescriptor(null, weight, descriptor.Italic));
            else
                id = EntryFor(named, weight, descriptor.Italic);
        }
        else if (_catalog is not null && _interfaceFamily is not null && _catalog.Match(_interfaceFamily, weight, descriptor.Italic, out FaceMatch desktop))
        {
            id = EntryFor(desktop, weight, descriptor.Italic);
        }
        else if (_catalog is not null && _catalog.Match(null, weight, descriptor.Italic, out FaceMatch system))
        {
            id = EntryFor(system, weight, descriptor.Italic);
        }
        else
        {
            id = EmptyEntry(weight, descriptor.Italic);
        }

        _byDescriptor[key] = id;
        return id;
    }

    private FaceMatch? MatchApp(string family, int weight, bool italic)
    {
        int best = -1, bestScore = int.MaxValue;
        for (int i = 0; i < _appFaceCount; i++)
        {
            FontFaceInfo info = _appFaces![i].Info;
            if (!string.Equals(info.Family, family, StringComparison.OrdinalIgnoreCase) && !string.Equals(info.LegacyFamily, family, StringComparison.OrdinalIgnoreCase))
                continue;
            int score = (info.Italic == italic ? 0 : 10_000) + (info.IsVariable ? 0 : Math.Abs(info.Weight - weight));
            if (score < bestScore)
            {
                bestScore = score;
                best = i;
            }
        }

        if (best < 0)
            return null;
        AppFace face = _appFaces![best];
        return new FaceMatch(face.Path, face.Info.Index, face.Info.Family, face.Info.IsVariable ? 400 : face.Info.Weight, face.Info.Italic);
    }

    private static string FaceKey(string path, int index) =>
        index == 0 ? path : path + "\0" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private FontFace? Face(string path, int index)
    {
        string key = FaceKey(path, index);
        if (!_faces.TryGetValue(key, out FontFace? face))
        {
            face = _catalog is not null ? _catalog.OpenFace(path, index) : FontFace.Open(path, index);
            _faces[key] = face;
        }

        return face;
    }

    private int EntryFor(in FaceMatch match, int weight, bool italic)
    {
        FontFace? face = Face(match.Path, match.Index);
        if (face is null)
            return _fonts.Count > 0 ? 0 : EmptyEntry(weight, italic);

        float applied = face.HasWeightAxis ? Math.Clamp(weight, face.MinWeight, face.MaxWeight) : match.Weight;
        bool italicAxis = italic && !match.Italic && face.HasItalicAxis;
        bool slantAxis = italic && !match.Italic && !italicAxis && face.HasSlantAxis;
        bool syntheticBold = weight >= 600 && applied <= 500;
        bool syntheticItalic = italic && !match.Italic && !italicAxis && !slantAxis;
        var key = new EntryKey(face, face.HasWeightAxis ? applied : -1, italicAxis || slantAxis, syntheticBold, syntheticItalic, italic);
        if (_byKey.TryGetValue(key, out int id))
            return id;

        nint font = face.DefaultFont;
        bool owns = false;
        MetricDeltas deltas = default;
        if (face.HasWeightAxis || italicAxis || slantAxis)
        {
            font = HarfRustApi.hr_font_create(face.Face);
            HarfRustApi.hr_font_set_scale(font, face.UnitsPerEm, face.UnitsPerEm);
            Span<Interop.HrVariation> variations = stackalloc Interop.HrVariation[2];
            int count = 0;
            if (face.HasWeightAxis)
                variations[count++] = new Interop.HrVariation { Tag = HarfRustApi.Tag('w', 'g', 'h', 't'), Value = applied };
            if (italicAxis)
                variations[count++] = new Interop.HrVariation { Tag = HarfRustApi.Tag('i', 't', 'a', 'l'), Value = 1 };
            else if (slantAxis)
                variations[count++] = new Interop.HrVariation { Tag = HarfRustApi.Tag('s', 'l', 'n', 't'), Value = Math.Max(face.MinSlant, -12) };
            fixed (Interop.HrVariation* v = variations)
                HarfRustApi.hr_font_set_variations(font, v, (uint)count);
            owns = true;
            if (face.Variations is { } metricVariations)
            {
                Span<(uint, float)> instance = stackalloc (uint, float)[2];
                for (int i = 0; i < count; i++)
                    instance[i] = (variations[i].Tag, variations[i].Value);
                deltas = metricVariations.At(instance[..count], face.UsesWindowsMetrics);
            }
        }

        id = _fonts.Count;
        _fonts.Add(new FontEntry
        {
            Id = id,
            Face = face,
            Font = font,
            OwnsFont = owns,
            Family = match.Family,
            Weight = face.HasWeightAxis ? applied : weight,
            Italic = italic,
            SyntheticBold = syntheticBold,
            SyntheticItalic = syntheticItalic,
            Deltas = deltas,
        });
        _byKey[key] = id;
        return id;
    }

    private int EmptyEntry(int weight, bool italic)
    {
        _fonts.Add(new FontEntry { Id = _fonts.Count, Family = "", Weight = weight, Italic = italic });
        return _fonts.Count - 1;
    }

    // ---- Segmentation and fallback ----

    private int Segment(ReadOnlySpan<char> text, int start, int end, FontEntry primary)
    {
        int count = 0;
        int primaryId = IdOf(primary);
        foreach (ScriptRun scriptRun in ScriptItemizer.EnumerateRuns(text[start..end]))
        {
            int s = start + scriptRun.Start;
            int e = s + scriptRun.Length;
            byte language = scriptRun.Script == UnicodeScript.Han && _runHan != Languages.None ? _runHan : Languages.For(scriptRun.Script, text);
            uint script = Scripts.ToHarfRust(scriptRun.Script);
            bool words = JoinsAcrossClusters(scriptRun.Script);
            for (int i = s; i < e;)
            {
                int clusterEnd = Clusters.Next(text, i, e);
                int font = primary.Face is null
                    ? _fallbackGlyphs is null ? primaryId : FallbackFaceFor(primary, language)
                    : Pick(text, i, clusterEnd, primary, primaryId, language);
                if (count > 0)
                {
                    ref Piece last = ref _pieces[count - 1];
                    if (last.Font == font && last.Script == script && last.Language == language && last.Start + last.Length == i)
                    {
                        last.Length += clusterEnd - i;
                        i = clusterEnd;
                        continue;
                    }
                }

                if (count == _pieces.Length)
                    Array.Resize(ref _pieces, count * 2);
                _pieces[count++] = new Piece { Start = i, Length = clusterEnd - i, Font = font, Script = script, Language = language, Words = words };
                i = clusterEnd;
            }
        }

        return count;
    }

    private static int IdOf(FontEntry entry) => entry.Id;

    private int Pick(ReadOnlySpan<char> text, int start, int end, FontEntry primary, int primaryId, byte language)
    {
        int first = CodePointAt(text, start);
        bool emoji = Clusters.IsEmojiPresentation(text, start, end, first);
        if (!emoji && Covers(primary.Face!, text, start, end))
            return primaryId;
        if (emoji)
            language = Languages.Emoji;

        bool single = end - start == (first > 0xFFFF ? 2 : 1);
        long cacheKey = ((long)primaryId << 32) | (single ? 0 : 1L << 28) | ((long)language << 21) | (uint)first;
        if (_fallbackByCodePoint.TryGetValue(cacheKey, out int cached)
            && (single || (_fonts[cached].Face is { } face && Covers(face, text, start, end))))
            return cached;

        int chosen = FindFallback(text, start, end, first, primary, language, emoji);
        if (chosen < 0)
            chosen = _fallbackGlyphs is null ? primaryId : FallbackFaceFor(primary, language);
        _fallbackByCodePoint[cacheKey] = chosen;
        return chosen;
    }

    private int FindFallback(ReadOnlySpan<char> text, int start, int end, int first, FontEntry primary, byte language, bool emoji)
    {
        if (_catalog is null)
            return -1;
        string family = emoji ? "emoji" : primary.Family.Length > 0 ? primary.Family : "sans-serif";
        int weight = (int)primary.Weight;
        var chainKey = new ChainKey(family, weight, primary.Italic, language);
        if (!_chains.TryGetValue(chainKey, out IFallbackList? list))
        {
            list = _catalog.Sort(family, weight, primary.Italic, Languages.Tag(language), emoji);
            _chains[chainKey] = list;
        }

        int partial = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (!list.Covers(i, first) || !list.Read(i, out FaceMatch match))
                continue;
            int id = EntryFor(match, (int)primary.Weight, primary.Italic);
            FontFace? face = _fonts[id].Face;
            if (face is null || !face.Covers(first))
                continue;
            if (Covers(face, text, start, end))
                return id;
            if (partial < 0)
                partial = id;
        }

        if (partial >= 0)
            return partial;
        return emoji && Covers(primary.Face!, text, start, end) ? IdOf(primary) : -1;
    }

    // The platform's face for what no face covers, one per requested family, weight, slant and language.
    private int FallbackFaceFor(FontEntry primary, byte language)
    {
        string? tag = language is Languages.None or Languages.Emoji ? null : Languages.Tag(language);
        var font = new FallbackFont(primary.Family, (int)primary.Weight, primary.Italic, tag);
        return _fallbackFaces.TryGetValue(font, out int id) && _fonts[id].Fallback!.Glyphs.Count < ushort.MaxValue ? id : NewFallbackFace(font);
    }

    // A face holds 65,535 glyphs; past that the same font continues in a new one.
    private int NewFallbackFace(FallbackFont font)
    {
        int id = _fonts.Count;
        _fonts.Add(new FontEntry { Id = id, Family = font.Family, Weight = font.Weight, Italic = font.Italic, Fallback = new FallbackFace(font) });
        _fallbackFaces[font] = id;
        return id;
    }

    // Scripts whose letters change shape with their neighbours across grapheme clusters (joining, conjuncts, reordered
    // vowels): the platform draws them a word at a time, so that it shapes them, rather than a cluster at a time.
    private static bool JoinsAcrossClusters(UnicodeScript script) => script is UnicodeScript.Arabic or UnicodeScript.Syriac
        or UnicodeScript.Mongolian or UnicodeScript.Nko or UnicodeScript.Mandaic or UnicodeScript.Adlam or UnicodeScript.HanifiRohingya
        or UnicodeScript.Devanagari or UnicodeScript.Bengali or UnicodeScript.Gurmukhi or UnicodeScript.Gujarati or UnicodeScript.Oriya
        or UnicodeScript.Tamil or UnicodeScript.Telugu or UnicodeScript.Kannada or UnicodeScript.Malayalam or UnicodeScript.Sinhala
        or UnicodeScript.Myanmar or UnicodeScript.Khmer or UnicodeScript.Tibetan or UnicodeScript.Javanese or UnicodeScript.Balinese;

    private static bool Covers(FontFace face, ReadOnlySpan<char> text, int start, int end)
    {
        for (int i = start; i < end;)
        {
            int cp = CodePointAt(text, i);
            i += cp > 0xFFFF ? 2 : 1;
            if (Clusters.IsIgnorable(cp))
                continue;
            if (!face.Covers(cp))
                return false;
        }

        return true;
    }

    internal static int CodePointAt(ReadOnlySpan<char> text, int i)
    {
        char c = text[i];
        if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            return char.ConvertToUtf32(c, text[i + 1]);
        return c;
    }

    // ---- Shaping ----

    private float ShapePiece(ReadOnlySpan<char> text, in Piece piece, bool rtl, float size, float pen, GlyphBuffer output)
    {
        FontEntry entry = _fonts[piece.Font];
        FontFace? face = entry.Face;
        if (entry.Fallback is not null)
            return ShapeFallback(text, piece, rtl, size, pen, output);
        if (face is null)
        {
            for (int i = piece.Start; i < piece.Start + piece.Length; i++)
            {
                if (char.IsLowSurrogate(text[i]) && i > piece.Start)
                    continue;
                output.Add(new ShapedGlyph { Font = new FontId(piece.Font), Glyph = 0, X = pen, Y = 0, Cluster = i });
                pen += size / 2;
            }

            return pen;
        }

        nint buffer = _buffer;
        HarfRustApi.hr_buffer_clear_contents(buffer);
        fixed (char* p = text)
            HarfRustApi.hr_buffer_add_utf16(buffer, p, text.Length, (uint)piece.Start, piece.Length);
        HarfRustApi.hr_buffer_set_direction(buffer, rtl ? HarfRustApi.HR_DIRECTION_RTL : HarfRustApi.HR_DIRECTION_LTR);
        HarfRustApi.hr_buffer_set_script(buffer, piece.Script);
        HarfRustApi.hr_buffer_set_language(buffer,
            _runHarfRustLanguage != 0 && piece.Language != Languages.Emoji ? _runHarfRustLanguage : Languages.HarfRustLanguage(piece.Language));
        HarfRustApi.hr_buffer_set_cluster_level(buffer, HarfRustApi.HR_BUFFER_CLUSTER_LEVEL_MONOTONE_GRAPHEMES);
        uint flags = 0;
        if (piece.Start == 0)
            flags |= HarfRustApi.HR_BUFFER_FLAG_BOT;
        if (piece.Start + piece.Length == text.Length)
            flags |= HarfRustApi.HR_BUFFER_FLAG_EOT;
        HarfRustApi.hr_buffer_set_flags(buffer, flags);
        HarfRustApi.hr_shape(entry.Font, buffer, null, 0);

        uint length;
        Interop.HrGlyphInfo* infos = HarfRustApi.hr_buffer_get_glyph_infos(buffer, &length);
        Interop.HrGlyphPosition* positions = HarfRustApi.hr_buffer_get_glyph_positions(buffer, &length);
        float k = size / face.UnitsPerEm;
        float embolden = entry.SyntheticBold ? size * GlyphRendering.EmboldenFraction : 0;
        var font = new FontId(piece.Font);
        for (int i = 0; i < length; i++)
        {
            ref Interop.HrGlyphInfo info = ref infos[i];
            ref Interop.HrGlyphPosition position = ref positions[i];
            output.Add(new ShapedGlyph
            {
                Font = font,
                Glyph = (ushort)info.Codepoint,
                X = pen + (position.XOffset * k),
                Y = -position.YOffset * k,
                Cluster = (int)info.Cluster,
            });
            pen += position.XAdvance * k;
            if (position.XAdvance != 0)
                pen += embolden;
        }

        return pen;
    }

    // A glyph per grapheme cluster, or per word where the script joins across clusters (a space is a glyph of its own),
    // each measured by the platform; in visual order, so the last cluster first in a right-to-left piece.
    private float ShapeFallback(ReadOnlySpan<char> text, in Piece piece, bool rtl, float size, float pen, GlyphBuffer output)
    {
        int end = piece.Start + piece.Length;
        int count = 0;
        Span<int> starts = piece.Length <= 256 ? stackalloc int[piece.Length + 1] : new int[piece.Length + 1];
        for (int i = piece.Start; i < end;)
        {
            starts[count++] = i;
            int next = Clusters.Next(text, i, end);
            if (piece.Words && !char.IsWhiteSpace(text[i]))
            {
                while (next < end && !char.IsWhiteSpace(text[next]))
                    next = Clusters.Next(text, next, end);
            }

            i = next;
        }

        starts[count] = end;
        for (int n = 0; n < count; n++)
        {
            int k = rtl ? count - 1 - n : n;
            int start = starts[k];
            (int font, ushort glyph) = FallbackGlyphFor(piece.Font, text[start..starts[k + 1]], rtl);
            output.Add(new ShapedGlyph { Font = new FontId(font), Glyph = glyph, X = pen, Y = 0, Cluster = start });
            pen += _fonts[font].Fallback!.Advance(_fallbackGlyphs!, glyph, size);
        }

        return pen;
    }

    private (int Font, ushort Glyph) FallbackGlyphFor(int font, ReadOnlySpan<char> text, bool rtl)
    {
        FallbackFace face = _fonts[font].Fallback!;
        var key = new FallbackGlyph(face.Font, text.ToString(), rtl);
        if (face.Index.TryGetValue(key, out ushort glyph))
            return (font, glyph);
        if (face.Glyphs.Count == ushort.MaxValue)
        {
            font = _fallbackFaces[face.Font] is int latest && _fonts[latest].Fallback!.Glyphs.Count < ushort.MaxValue ? latest : NewFallbackFace(face.Font);
            return FallbackGlyphFor(font, text, rtl);
        }

        glyph = (ushort)face.Glyphs.Count;
        face.Glyphs.Add(key);
        face.Index[key] = glyph;
        return (font, glyph);
    }

    // A face of the platform's own text drawing: its glyphs are the pieces of text it has been asked for so far.
    private sealed class FallbackFace(FallbackFont font)
    {
        private readonly Dictionary<(ushort Glyph, float Size), float> _advances = [];

        public FallbackFont Font { get; } = font;
        public List<FallbackGlyph> Glyphs { get; } = [];
        public Dictionary<FallbackGlyph, ushort> Index { get; } = [];

        public float Advance(IFallbackGlyphSource source, ushort glyph, float size)
        {
            if (!_advances.TryGetValue((glyph, size), out float advance))
            {
                advance = source.Advance(Glyphs[glyph], size);
                _advances[(glyph, size)] = advance;
            }

            return advance;
        }
    }

    private sealed class FontEntry
    {
        public FallbackFace? Fallback;
        public int Id;
        public FontFace? Face;
        public nint Font;
        public bool OwnsFont;
        public string Family = "";
        public float Weight;
        public bool Italic;
        public bool SyntheticBold;
        public bool SyntheticItalic;
        public MetricDeltas Deltas;
    }

    private readonly struct EntryKey(FontFace face, float weight, bool italicAxis, bool syntheticBold, bool syntheticItalic, bool italic)
        : IEquatable<EntryKey>
    {
        private readonly FontFace _face = face;
        private readonly float _weight = weight;
        private readonly int _flags = (italicAxis ? 1 : 0) | (syntheticBold ? 2 : 0) | (syntheticItalic ? 4 : 0) | (italic ? 8 : 0);

        public bool Equals(EntryKey other) => ReferenceEquals(_face, other._face) && _weight.Equals(other._weight) && _flags == other._flags;

        public override bool Equals(object? obj) => obj is EntryKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(_face), _weight, _flags);
    }

    private readonly struct ChainKey(string family, int weight, bool italic, byte language) : IEquatable<ChainKey>
    {
        private readonly string _family = family;
        private readonly int _weight = weight;
        private readonly int _flags = (italic ? 1 : 0) | (language << 1);

        public bool Equals(ChainKey other) => string.Equals(_family, other._family, StringComparison.Ordinal) && _weight == other._weight && _flags == other._flags;

        public override bool Equals(object? obj) => obj is ChainKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(string.GetHashCode(_family, StringComparison.Ordinal), _weight, _flags);
    }

    private readonly struct AppFace(FontFaceInfo info, string path)
    {
        public readonly FontFaceInfo Info = info;
        public readonly string Path = path;
    }

    private struct Piece
    {
        public int Start;
        public int Length;
        public int Font;
        public uint Script;
        public byte Language;
        public bool Words;
    }

    private sealed class OutlineSink
    {
        private readonly OutlineRasterizer _rasterizer;

        public OutlineSink(OutlineRasterizer rasterizer)
        {
            _rasterizer = rasterizer;
            Handle = GCHandle.Alloc(this);
        }

        public GCHandle Handle { get; }

        public float OffsetX;

        public static nint CreateDrawFuncs()
        {
            nint funcs = HarfRustApi.hr_draw_funcs_create();
            HarfRustApi.hr_draw_funcs_set_move_to_func(funcs, &MoveTo, null, 0);
            HarfRustApi.hr_draw_funcs_set_line_to_func(funcs, &LineTo, null, 0);
            HarfRustApi.hr_draw_funcs_set_quadratic_to_func(funcs, &QuadTo, null, 0);
            HarfRustApi.hr_draw_funcs_set_cubic_to_func(funcs, &CubicTo, null, 0);
            HarfRustApi.hr_draw_funcs_set_close_path_func(funcs, &ClosePath, null, 0);
            HarfRustApi.hr_draw_funcs_make_immutable(funcs);
            return funcs;
        }

        private static OutlineSink From(void* data) => Unsafe.As<OutlineSink>(GCHandle.FromIntPtr((nint)data).Target!);

        [UnmanagedCallersOnly]
        private static void MoveTo(nint funcs, void* data, void* state, float x, float y, void* user)
        {
            OutlineSink sink = From(data);
            sink._rasterizer.MoveTo(x + sink.OffsetX, y);
        }

        [UnmanagedCallersOnly]
        private static void LineTo(nint funcs, void* data, void* state, float x, float y, void* user)
        {
            OutlineSink sink = From(data);
            sink._rasterizer.LineTo(x + sink.OffsetX, y);
        }

        [UnmanagedCallersOnly]
        private static void QuadTo(nint funcs, void* data, void* state, float cx, float cy, float x, float y, void* user)
        {
            OutlineSink sink = From(data);
            float d = sink.OffsetX;
            sink._rasterizer.QuadTo(cx + d, cy, x + d, y);
        }

        [UnmanagedCallersOnly]
        private static void CubicTo(nint funcs, void* data, void* state, float c1x, float c1y, float c2x, float c2y, float x, float y, void* user)
        {
            OutlineSink sink = From(data);
            float d = sink.OffsetX;
            sink._rasterizer.CubicTo(c1x + d, c1y, c2x + d, c2y, x + d, y);
        }

        [UnmanagedCallersOnly]
        private static void ClosePath(nint funcs, void* data, void* state, void* user) => From(data)._rasterizer.Close();
    }
}
