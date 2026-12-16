using System.Buffers.Binary;
using Tryanks.Fuju.Web.HarfRust.Interop;
using HarfRustApi = Tryanks.Fuju.Web.HarfRust.Interop.HarfRust;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// One face of a font file, opened through HarfRust: its blob and face, the vertical metrics read from its tables,
/// its variation axes and whether it carries colour glyphs. Shared by every <c>FontId</c> that uses the face
/// (different weights of a variable face, synthetic styles).
/// </summary>
/// <remarks>
/// <para>
/// <b>Metrics</b> are in font units, from the tables as FreeType and Core Text read them: <c>hhea</c>'s ascender,
/// descender and line gap, or <c>OS/2</c>'s typographic values where its <c>USE_TYPO_METRICS</c> flag is set or
/// <c>hhea</c> has none, or its Windows values as the last resort; the underline from <c>post</c>, the strikethrough
/// from <c>OS/2</c>. Variable faces report the default instance's values here; <see cref="Variations"/> gives what an
/// instance changes (<c>MVAR</c>), which the text system adds per font.
/// </para>
/// <para>
/// <b>Colour glyphs.</b> A glyph is a colour glyph when the face's <c>COLR</c> table (version 0 or 1) lists it as a
/// base glyph, its <c>SVG </c> table has a document for it, or the face carries bitmap strikes (<c>CBDT</c>,
/// <c>sbix</c>), whose glyphs are all treated as colour.
/// </para>
/// </remarks>
internal sealed unsafe class FontFace : IDisposable
{
    private nint _blob;
    private nint _mapping;
    private nuint _mappingSize;
    private nint _face;
    private nint _font;
    // Coverage of U+0000 to U+00FF, looked up once each: words 0-3 say which are known, 4-7 which are covered.
    private readonly ulong[] _latin = new ulong[8];
    private byte[]? _colrBaseGlyphs;
    private byte[]? _colrV1BaseGlyphs;
    private byte[]? _svgRanges;

    private FontFace(string path, int index, nint blob, nint face)
    {
        Path = path;
        Index = index;
        _blob = blob;
        _face = face;
        _font = HarfRustApi.hr_font_create(face);
        UnitsPerEm = Math.Max(16, (int)HarfRustApi.hr_face_get_upem(face));
        HarfRustApi.hr_font_set_scale(_font, UnitsPerEm, UnitsPerEm);
        GlyphCount = (int)HarfRustApi.hr_face_get_glyph_count(face);
        ReadMetrics();
        ReadAxes();
        ReadColour();
    }

    /// <summary>The font file.</summary>
    public string Path { get; }

    /// <summary>The face's index in the file (a collection holds several).</summary>
    public int Index { get; }

    /// <summary>The <c>hr_face_t</c>.</summary>
    public nint Face => _face;

    /// <summary>A font at the face's default instance, with a scale of one unit per font unit, for coverage checks.</summary>
    public nint DefaultFont => _font;

    /// <summary>Font units per em.</summary>
    public int UnitsPerEm { get; }

    /// <summary>The number of glyphs.</summary>
    public int GlyphCount { get; }

    /// <summary>The ascent, in font units, positive.</summary>
    public float Ascent { get; private set; }

    /// <summary>The descent, in font units, positive.</summary>
    public float Descent { get; private set; }

    /// <summary>The line gap, in font units, zero or more.</summary>
    public float LineGap { get; private set; }

    /// <summary>The capital height (<c>OS/2</c> <c>sCapHeight</c>), in font units; zero when the face gives none.</summary>
    public float CapHeight { get; private set; }

    /// <summary>The x-height (<c>OS/2</c> <c>sxHeight</c>), in font units; zero when the face gives none.</summary>
    public float XHeight { get; private set; }

    /// <summary>Whether the ascent and descent are the Windows values of <c>OS/2</c> (the last resort), for <c>MVAR</c>'s tags.</summary>
    public bool UsesWindowsMetrics { get; private set; }

    private MetricVariations? _variations;
    private bool _variationsRead;

    /// <summary>The face's metric variations (<c>MVAR</c>), read on first use; null for a face without them.</summary>
    public MetricVariations? Variations
    {
        get
        {
            if (!_variationsRead)
            {
                _variationsRead = true;
                _variations = MetricVariations.Read(_face);
            }
            return _variations;
        }
    }

    /// <summary>The distance from the baseline down to the underline's centre, in font units.</summary>
    public float UnderlineOffset { get; private set; }

    /// <summary>The underline's thickness, in font units; zero when the font gives none.</summary>
    public float UnderlineThickness { get; private set; }

    /// <summary>The distance from the baseline up to the strikethrough's centre, in font units.</summary>
    public float StrikethroughOffset { get; private set; }

    /// <summary>The strikethrough's thickness, in font units; zero when the font gives none.</summary>
    public float StrikethroughThickness { get; private set; }

    /// <summary>The weight axis, if the face is variable along it.</summary>
    public bool HasWeightAxis { get; private set; }

    /// <summary>The weight axis's range, when there is one.</summary>
    public float MinWeight { get; private set; }

    /// <summary>The weight axis's range, when there is one.</summary>
    public float MaxWeight { get; private set; }

    /// <summary>Whether the face has an <c>ital</c> axis.</summary>
    public bool HasItalicAxis { get; private set; }

    /// <summary>Whether the face has a <c>slnt</c> axis, and its most slanted value (negative: clockwise).</summary>
    public bool HasSlantAxis { get; private set; }

    /// <summary>The most slanted value of the <c>slnt</c> axis.</summary>
    public float MinSlant { get; private set; }

    /// <summary>Whether the face has variation axes at all.</summary>
    public bool IsVariable { get; private set; }

    /// <summary>Whether the face has an <c>opsz</c> axis.</summary>
    public bool HasOpticalSizeAxis { get; private set; }

    /// <summary>The <c>opsz</c> axis's range, when there is one.</summary>
    public float MinOpticalSize { get; private set; }

    /// <summary>The <c>opsz</c> axis's range, when there is one.</summary>
    public float MaxOpticalSize { get; private set; }

    private Dictionary<string, global::Fuju.Typography.FontVariations?>? _namedInstances;

    /// <summary>
    /// The axis values of the face's named instance (an <c>fvar</c> instance) whose subfamily name is
    /// <paramref name="styleName"/>, without regard to case; null when the face has none of that name. Read once per name.
    /// </summary>
    public global::Fuju.Typography.FontVariations? NamedInstance(string styleName)
    {
        _namedInstances ??= new Dictionary<string, global::Fuju.Typography.FontVariations?>(StringComparer.OrdinalIgnoreCase);
        if (_namedInstances.TryGetValue(styleName, out global::Fuju.Typography.FontVariations? known))
            return known;
        var state = new InstanceSearch { Name = styleName };
        WithTable(HarfRustApi.Tag('n', 'a', 'm', 'e'), ref state, static (ReadOnlySpan<byte> table, ref InstanceSearch s) => s.Names = table.ToArray());
        if (state.Names is not null)
            WithTable(HarfRustApi.Tag('f', 'v', 'a', 'r'), ref state, static (ReadOnlySpan<byte> table, ref InstanceSearch s) => s.Found = FindInstance(table, s.Names!, s.Name));
        _namedInstances[styleName] = state.Found;
        return state.Found;
    }

    private struct InstanceSearch
    {
        public string Name;
        public byte[]? Names;
        public global::Fuju.Typography.FontVariations? Found;
    }

    private static global::Fuju.Typography.FontVariations? FindInstance(ReadOnlySpan<byte> fvar, ReadOnlySpan<byte> names, string styleName)
    {
        if (fvar.Length < 16)
            return null;
        int axesOffset = BinaryPrimitives.ReadUInt16BigEndian(fvar[4..]);
        int axisCount = BinaryPrimitives.ReadUInt16BigEndian(fvar[8..]);
        int axisSize = BinaryPrimitives.ReadUInt16BigEndian(fvar[10..]);
        int instanceCount = BinaryPrimitives.ReadUInt16BigEndian(fvar[12..]);
        int instanceSize = BinaryPrimitives.ReadUInt16BigEndian(fvar[14..]);
        if (axisSize < 20 || instanceSize < 4 + (4 * axisCount) || axesOffset + ((long)axisCount * axisSize) > fvar.Length)
            return null;
        int instances = axesOffset + (axisCount * axisSize);
        for (int i = 0; i < instanceCount; i++)
        {
            int at = instances + (i * instanceSize);
            if (at + instanceSize > fvar.Length)
                break;
            int nameId = BinaryPrimitives.ReadUInt16BigEndian(fvar[at..]);
            if (!NameIs(names, nameId, styleName))
                continue;
            var settings = new global::Fuju.Typography.FontVariation[axisCount];
            for (int a = 0; a < axisCount; a++)
            {
                uint tag = BinaryPrimitives.ReadUInt32BigEndian(fvar[(axesOffset + (a * axisSize))..]);
                float value = BinaryPrimitives.ReadInt32BigEndian(fvar[(at + 4 + (4 * a))..]) / 65536f;
                settings[a] = new global::Fuju.Typography.FontVariation(tag, value);
            }

            return global::Fuju.Typography.FontVariations.Of(settings);
        }

        return null;
    }

    /// <summary>Whether any Unicode or Windows record of a name ID reads <paramref name="text"/>, without regard to case.</summary>
    private static bool NameIs(ReadOnlySpan<byte> table, int nameId, string text)
    {
        if (table.Length < 6)
            return false;
        int count = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
        int storage = BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
        Span<char> chars = stackalloc char[128];
        for (int i = 0; i < count && 6 + (12 * (i + 1)) <= table.Length; i++)
        {
            ReadOnlySpan<byte> r = table.Slice(6 + (12 * i), 12);
            int platform = BinaryPrimitives.ReadUInt16BigEndian(r);
            if (BinaryPrimitives.ReadUInt16BigEndian(r[6..]) != nameId || (platform != 0 && platform != 3))
                continue;
            int length = BinaryPrimitives.ReadUInt16BigEndian(r[8..]);
            int offset = storage + BinaryPrimitives.ReadUInt16BigEndian(r[10..]);
            if (offset > table.Length || length > table.Length - offset || length / 2 > chars.Length)
                continue;
            ReadOnlySpan<byte> bytes = table.Slice(offset, length);
            int n = length / 2;
            for (int c = 0; c < n; c++)
                chars[c] = (char)BinaryPrimitives.ReadUInt16BigEndian(bytes[(2 * c)..]);
            if (chars[..n].Trim().Equals(text.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Whether the face has bitmap strikes (<c>CBDT</c> or <c>sbix</c>): every glyph counts as colour.</summary>
    public bool HasBitmapStrikes { get; private set; }

    /// <summary>Whether the face has any colour glyphs at all.</summary>
    public bool HasColourGlyphs => HasBitmapStrikes || _colrBaseGlyphs is not null || _colrV1BaseGlyphs is not null || _svgRanges is not null;

    /// <summary>Opens a face; null when the file is missing or not a font.</summary>
    /// <remarks>
    /// The file is mapped read-only (<c>mmap</c>), so its pages are shared with every other process that maps it and
    /// only the tables in use are read; HarfRust's own <c>hr_blob_create_from_file</c> reads the whole file into memory,
    /// which for a CJK collection is some 30 MB.
    /// </remarks>
    public static FontFace? Open(string path, int index)
    {
        if (!NativeFileMap.MapReadOnly(path, out nint mapping, out nuint size))
            return null;
        nint blob = HarfRustApi.hr_blob_create_or_fail((byte*)mapping, (uint)size, HarfRustApi.HR_MEMORY_MODE_READONLY, null, 0);
        nint face = blob == 0 ? 0 : HarfRustApi.hr_face_create_or_fail(blob, (uint)index);
        if (face == 0)
        {
            if (blob != 0)
                HarfRustApi.hr_blob_destroy(blob);
            NativeFileMap.Unmap(mapping, size);
            return null;
        }

        return new FontFace(path, index, blob, face) { _mapping = mapping, _mappingSize = size };
    }

    /// <summary>
    /// Opens a face of a font held in memory the caller owns and keeps alive at least as long as the face (an
    /// application's font, <see cref="HarfRustTextSystem.AddFont"/>); null when it is not a font. <paramref name="key"/>
    /// stands in for the path.
    /// </summary>
    public static FontFace? FromMemory(byte* data, uint length, int index, string key)
    {
        nint blob = HarfRustApi.hr_blob_create_or_fail(data, length, HarfRustApi.HR_MEMORY_MODE_READONLY, null, 0);
        nint face = blob == 0 ? 0 : HarfRustApi.hr_face_create_or_fail(blob, (uint)index);
        if (face == 0)
        {
            if (blob != 0)
                HarfRustApi.hr_blob_destroy(blob);
            return null;
        }

        return new FontFace(key, index, blob, face);
    }

    /// <summary>Whether the face maps a code point to a glyph (its <c>cmap</c>).</summary>
    public bool Covers(int codePoint)
    {
        if ((uint)codePoint < 256)
        {
            int word = codePoint >> 6;
            ulong bit = 1UL << (codePoint & 63);
            if ((_latin[word] & bit) == 0)
            {
                uint g;
                if (HarfRustApi.hr_font_get_nominal_glyph(_font, (uint)codePoint, &g) != 0)
                    _latin[word + 4] |= bit;
                _latin[word] |= bit;
            }

            return (_latin[word + 4] & bit) != 0;
        }

        uint glyph;
        return HarfRustApi.hr_font_get_nominal_glyph(_font, (uint)codePoint, &glyph) != 0;
    }

    /// <summary>
    /// Whether a glyph is drawn in colour (<see cref="ColorGlyphPainter"/>): a COLR base glyph (version 0 or 1), or any
    /// glyph of a face with bitmap strikes. A glyph that only an SVG document colours is not: it is drawn from its outline.
    /// </summary>
    public bool IsDrawnInColour(ushort glyph) =>
        HasBitmapStrikes
        || (_colrBaseGlyphs is { } v0 && FindSorted(v0, 6, glyph))
        || (_colrV1BaseGlyphs is { } v1 && FindSorted(v1, 6, glyph));

    /// <summary>Whether a glyph has a colour representation (see the remarks).</summary>
    public bool IsColourGlyph(ushort glyph)
    {
        if (HasBitmapStrikes)
            return true;
        if (_colrBaseGlyphs is { } v0 && FindSorted(v0, 6, glyph))
            return true;
        if (_colrV1BaseGlyphs is { } v1 && FindSorted(v1, 6, glyph))
            return true;
        if (_svgRanges is { } svg)
        {
            for (int lo = 0, hi = (svg.Length / 12) - 1; lo <= hi;)
            {
                int mid = (lo + hi) >> 1;
                ushort start = BinaryPrimitives.ReadUInt16BigEndian(svg.AsSpan(mid * 12));
                ushort end = BinaryPrimitives.ReadUInt16BigEndian(svg.AsSpan((mid * 12) + 2));
                if (glyph < start)
                    hi = mid - 1;
                else if (glyph > end)
                    lo = mid + 1;
                else
                    return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        if (_font != 0)
            HarfRustApi.hr_font_destroy(_font);
        if (_face != 0)
            HarfRustApi.hr_face_destroy(_face);
        if (_blob != 0)
            HarfRustApi.hr_blob_destroy(_blob);
        if (_mapping != 0)
            NativeFileMap.Unmap(_mapping, _mappingSize);
        _font = _face = _blob = _mapping = 0;
    }

    /// <summary>Binary search of records of <paramref name="stride"/> bytes that start with a big-endian glyph id.</summary>
    private static bool FindSorted(byte[] records, int stride, ushort glyph)
    {
        for (int lo = 0, hi = (records.Length / stride) - 1; lo <= hi;)
        {
            int mid = (lo + hi) >> 1;
            ushort id = BinaryPrimitives.ReadUInt16BigEndian(records.AsSpan(mid * stride));
            if (glyph < id)
                hi = mid - 1;
            else if (glyph > id)
                lo = mid + 1;
            else
                return true;
        }

        return false;
    }

    /// <summary>Calls <paramref name="read"/> with a table's bytes; does nothing when the face has no such table.</summary>
    private void WithTable<TState>(uint tag, ref TState state, TableReader<TState> read)
    {
        nint blob = HarfRustApi.hr_face_reference_table(_face, tag);
        if (blob == 0)
            return;
        uint length;
        byte* data = HarfRustApi.hr_blob_get_data(blob, &length);
        if (data != null && length > 0)
            read(new ReadOnlySpan<byte>(data, (int)length), ref state);
        HarfRustApi.hr_blob_destroy(blob);
    }

    private delegate void TableReader<TState>(ReadOnlySpan<byte> table, ref TState state);

    private struct Metrics
    {
        public int HheaAscent, HheaDescent, HheaGap;
        public bool HasHhea;
        public int TypoAscent, TypoDescent, TypoGap, WinAscent, WinDescent;
        public bool HasOs2, UseTypo;
        public int StrikeSize, StrikePosition, XHeight, CapHeight;
        public int UnderlinePosition, UnderlineThickness;
        public bool HasPost;
    }

    private void ReadMetrics()
    {
        Metrics m = default;
        WithTable(HarfRustApi.Tag('h', 'h', 'e', 'a'), ref m, static (t, ref s) =>
        {
            if (t.Length < 10)
                return;
            s.HasHhea = true;
            s.HheaAscent = BinaryPrimitives.ReadInt16BigEndian(t[4..]);
            s.HheaDescent = BinaryPrimitives.ReadInt16BigEndian(t[6..]);
            s.HheaGap = BinaryPrimitives.ReadInt16BigEndian(t[8..]);
        });
        WithTable(HarfRustApi.Tag('O', 'S', '/', '2'), ref m, static (t, ref s) =>
        {
            if (t.Length < 78)
                return;
            s.HasOs2 = true;
            s.StrikeSize = BinaryPrimitives.ReadInt16BigEndian(t[26..]);
            s.StrikePosition = BinaryPrimitives.ReadInt16BigEndian(t[28..]);
            s.UseTypo = (BinaryPrimitives.ReadUInt16BigEndian(t[62..]) & 0x80) != 0;
            s.TypoAscent = BinaryPrimitives.ReadInt16BigEndian(t[68..]);
            s.TypoDescent = BinaryPrimitives.ReadInt16BigEndian(t[70..]);
            s.TypoGap = BinaryPrimitives.ReadInt16BigEndian(t[72..]);
            s.WinAscent = BinaryPrimitives.ReadUInt16BigEndian(t[74..]);
            s.WinDescent = BinaryPrimitives.ReadUInt16BigEndian(t[76..]);
            if (t.Length >= 90 && BinaryPrimitives.ReadUInt16BigEndian(t) >= 2)
            {
                s.XHeight = BinaryPrimitives.ReadInt16BigEndian(t[86..]);
                s.CapHeight = BinaryPrimitives.ReadInt16BigEndian(t[88..]);
            }
        });
        WithTable(HarfRustApi.Tag('p', 'o', 's', 't'), ref m, static (t, ref s) =>
        {
            if (t.Length < 12)
                return;
            s.HasPost = true;
            s.UnderlinePosition = BinaryPrimitives.ReadInt16BigEndian(t[8..]);
            s.UnderlineThickness = BinaryPrimitives.ReadInt16BigEndian(t[10..]);
        });

        float upem = UnitsPerEm;
        if (m.HasOs2 && (m.UseTypo || !m.HasHhea || (m.HheaAscent == 0 && m.HheaDescent == 0)) && (m.TypoAscent != 0 || m.TypoDescent != 0))
        {
            Ascent = m.TypoAscent;
            Descent = -m.TypoDescent;
            LineGap = m.TypoGap;
        }
        else if (m.HasHhea && (m.HheaAscent != 0 || m.HheaDescent != 0))
        {
            Ascent = m.HheaAscent;
            Descent = -m.HheaDescent;
            LineGap = m.HheaGap;
        }
        else if (m.HasOs2 && (m.WinAscent != 0 || m.WinDescent != 0))
        {
            Ascent = m.WinAscent;
            Descent = m.WinDescent;
            UsesWindowsMetrics = true;
        }
        else
        {
            Ascent = upem * 0.8f;
            Descent = upem * 0.2f;
        }

        Ascent = Math.Max(0, Ascent);
        Descent = Math.Max(0, Descent);
        LineGap = Math.Max(0, LineGap);

        CapHeight = Math.Max(0, m.CapHeight);
        XHeight = Math.Max(0, m.XHeight);
        UnderlineThickness = m.HasPost ? Math.Max(0, m.UnderlineThickness) : 0;
        // post gives the underline's top edge; the contract wants its centre, below the baseline.
        UnderlineOffset = m.HasPost && m.UnderlinePosition != 0
            ? -m.UnderlinePosition + (UnderlineThickness / 2)
            : upem / 10;
        StrikethroughThickness = m.HasOs2 ? Math.Max(0, m.StrikeSize) : 0;
        // OS/2 gives the strikeout's top edge above the baseline; the centre is half its thickness lower.
        StrikethroughOffset = m.HasOs2 && m.StrikePosition > 0
            ? m.StrikePosition - (StrikethroughThickness / 2)
            : (m.XHeight > 0 ? m.XHeight : upem * 0.5f) / 2;
    }

    private void ReadAxes()
    {
        uint count = 0;
        uint total = HarfRustApi.hr_ot_var_get_axis_infos(_face, 0, &count, null);
        if (total == 0)
            return;
        IsVariable = true;
        Span<HrAxisInfo> axes = stackalloc HrAxisInfo[(int)Math.Min(total, 32u)];
        count = (uint)axes.Length;
        fixed (HrAxisInfo* p = axes)
            HarfRustApi.hr_ot_var_get_axis_infos(_face, 0, &count, p);
        for (int i = 0; i < count; i++)
        {
            ref HrAxisInfo axis = ref axes[i];
            if (axis.Tag == HarfRustApi.Tag('w', 'g', 'h', 't'))
            {
                HasWeightAxis = true;
                MinWeight = axis.MinValue;
                MaxWeight = axis.MaxValue;
            }
            else if (axis.Tag == HarfRustApi.Tag('i', 't', 'a', 'l'))
            {
                HasItalicAxis = axis.MaxValue >= 1;
            }
            else if (axis.Tag == HarfRustApi.Tag('s', 'l', 'n', 't') && axis.MinValue < 0)
            {
                HasSlantAxis = true;
                MinSlant = axis.MinValue;
            }
            else if (axis.Tag == HarfRustApi.Tag('o', 'p', 's', 'z') && axis.MaxValue > axis.MinValue)
            {
                HasOpticalSizeAxis = true;
                MinOpticalSize = axis.MinValue;
                MaxOpticalSize = axis.MaxValue;
            }
        }
    }

    private struct Colour
    {
        public byte[]? V0;
        public byte[]? V1;
        public byte[]? Svg;
    }

    private void ReadColour()
    {
        Colour c = default;
        WithTable(HarfRustApi.Tag('C', 'O', 'L', 'R'), ref c, static (t, ref s) =>
        {
            if (t.Length < 14)
                return;
            ushort version = BinaryPrimitives.ReadUInt16BigEndian(t);
            int count = BinaryPrimitives.ReadUInt16BigEndian(t[2..]);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(t[4..]);
            if (count > 0 && offset + ((long)count * 6) <= t.Length)
                s.V0 = t.Slice((int)offset, count * 6).ToArray();
            if (version >= 1 && t.Length >= 18)
            {
                uint list = BinaryPrimitives.ReadUInt32BigEndian(t[14..]);
                if (list != 0 && list + 4 <= t.Length)
                {
                    long records = BinaryPrimitives.ReadUInt32BigEndian(t[(int)list..]);
                    if (records > 0 && list + 4 + (records * 6) <= t.Length)
                        s.V1 = t.Slice((int)list + 4, (int)records * 6).ToArray();
                }
            }
        });
        WithTable(HarfRustApi.Tag('S', 'V', 'G', ' '), ref c, static (t, ref s) =>
        {
            if (t.Length < 6)
                return;
            uint list = BinaryPrimitives.ReadUInt32BigEndian(t[2..]);
            if (list + 2 > t.Length)
                return;
            int count = BinaryPrimitives.ReadUInt16BigEndian(t[(int)list..]);
            if (count > 0 && list + 2 + ((long)count * 12) <= t.Length)
                s.Svg = t.Slice((int)list + 2, count * 12).ToArray();
        });
        _colrBaseGlyphs = c.V0;
        _colrV1BaseGlyphs = c.V1;
        _svgRanges = c.Svg;
        HasBitmapStrikes = HasTable(HarfRustApi.Tag('C', 'B', 'D', 'T')) || HasTable(HarfRustApi.Tag('s', 'b', 'i', 'x'));
    }

    private bool HasTable(uint tag)
    {
        nint blob = HarfRustApi.hr_face_reference_table(_face, tag);
        if (blob == 0)
            return false;
        uint length;
        HarfRustApi.hr_blob_get_data(blob, &length);
        HarfRustApi.hr_blob_destroy(blob);
        return length > 0;
    }
}
