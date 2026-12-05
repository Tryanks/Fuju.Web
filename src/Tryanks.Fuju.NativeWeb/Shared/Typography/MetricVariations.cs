using System.Buffers.Binary;
using HarfRustApi = Tryanks.Fuju.NativeWeb.HarfRust.Interop.HarfRust;

namespace Tryanks.Fuju.NativeWeb.HarfRust;

/// <summary>What an instance of a variable face changes in the face's metrics, in font units.</summary>
internal readonly struct MetricDeltas
{
    public float Ascent { get; init; }
    public float Descent { get; init; }
    public float LineGap { get; init; }
    public float UnderlineOffset { get; init; }
    public float UnderlineThickness { get; init; }
    public float StrikethroughOffset { get; init; }
    public float StrikethroughThickness { get; init; }
    public float CapHeight { get; init; }
    public float XHeight { get; init; }
}

/// <summary>
/// A variable face's metric variations (<c>MVAR</c>), evaluated at an instance: the axes' user values normalised through
/// <c>fvar</c> and <c>avar</c>, then the item variation store's deltas weighted by each region's scalar, as the OpenType
/// specification (Font Variations Overview, "Algorithm for interpolation of instance values") describes.
/// </summary>
/// <remarks>
/// Fedora's Noto Sans, Noto Sans Arabic and Cantarell vary the strikeout position (<c>stro</c>) and x-height
/// (<c>xhgt</c>) with the weight; the values the contract reports are ascent, descent and line gap (<c>hasc</c>,
/// <c>hdsc</c>, <c>hlgp</c>, or <c>hcla</c> and <c>hcld</c> where the face's metrics come from its Windows values), the
/// underline (<c>undo</c>, <c>unds</c>), the strikeout (<c>stro</c>, <c>strs</c>), and the capital and x-heights
/// (<c>cpht</c>, <c>xhgt</c>). Read once per face that has an <c>MVAR</c>; evaluated once per font entry, never while
/// shaping or drawing.
/// </remarks>
internal sealed unsafe class MetricVariations
{
    private readonly byte[] _mvar;
    private readonly byte[] _fvar;
    private readonly byte[]? _avar;

    private MetricVariations(byte[] mvar, byte[] fvar, byte[]? avar)
    {
        _mvar = mvar;
        _fvar = fvar;
        _avar = avar;
    }

    /// <summary>The face's metric variations, or null when it has none (no <c>MVAR</c> or no <c>fvar</c>).</summary>
    public static MetricVariations? Read(nint face)
    {
        byte[]? mvar = Table(face, HarfRustApi.Tag('M', 'V', 'A', 'R'));
        byte[]? fvar = mvar is null ? null : Table(face, HarfRustApi.Tag('f', 'v', 'a', 'r'));
        return mvar is null || fvar is null || mvar.Length < 12 || fvar.Length < 16 ? null
            : new MetricVariations(mvar, fvar, Table(face, HarfRustApi.Tag('a', 'v', 'a', 'r')));
    }

    /// <summary>The deltas at an instance given by axis tags and user values (axes not given are at their defaults).</summary>
    /// <param name="instance">The axes set, by tag, with their user values.</param>
    /// <param name="windowsMetrics">Whether the face's ascent and descent come from its Windows values (<c>hcla</c>, <c>hcld</c>).</param>
    public MetricDeltas At(ReadOnlySpan<(uint Tag, float Value)> instance, bool windowsMetrics)
    {
        try
        {
            Span<float> coords = stackalloc float[Math.Min(AxisCount, 64)];
            Normalise(instance, coords);
            float ascent = windowsMetrics ? Delta(Tag("hcla"), coords) : Delta(Tag("hasc"), coords);
            float descent = windowsMetrics ? Delta(Tag("hcld"), coords) : -Delta(Tag("hdsc"), coords); // sTypoDescender is negative
            float underlinePosition = Delta(Tag("undo"), coords), underlineSize = Delta(Tag("unds"), coords);
            float strikePosition = Delta(Tag("stro"), coords), strikeSize = Delta(Tag("strs"), coords);
            return new MetricDeltas
            {
                Ascent = ascent,
                Descent = descent,
                LineGap = windowsMetrics ? 0 : Delta(Tag("hlgp"), coords),
                // As FontFace derives them: the underline's centre below the baseline, the strikeout's centre above it.
                UnderlineOffset = -underlinePosition + underlineSize / 2,
                UnderlineThickness = underlineSize,
                StrikethroughOffset = strikePosition - strikeSize / 2,
                StrikethroughThickness = strikeSize,
                CapHeight = Delta(Tag("cpht"), coords),
                XHeight = Delta(Tag("xhgt"), coords),
            };
        }
        catch (IndexOutOfRangeException)
        {
            return default; // A malformed table: the default instance's metrics.
        }
        catch (ArgumentOutOfRangeException)
        {
            return default;
        }
    }

    private int AxisCount => U16(_fvar, 8);

    /// <summary>Normalised coordinates per <c>fvar</c> axis, with <c>avar</c>'s segment maps applied.</summary>
    private void Normalise(ReadOnlySpan<(uint Tag, float Value)> instance, Span<float> coords)
    {
        int axesOffset = U16(_fvar, 4), axisSize = U16(_fvar, 10);
        for (int a = 0; a < coords.Length; a++)
        {
            int at = axesOffset + a * axisSize;
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(_fvar.AsSpan(at));
            float min = Fixed(_fvar, at + 4), def = Fixed(_fvar, at + 8), max = Fixed(_fvar, at + 12);
            float value = def;
            foreach ((uint t, float v) in instance)
            {
                if (t == tag)
                    value = v;
            }
            value = Math.Clamp(value, min, max);
            float n = value < def ? (def > min ? (value - def) / (def - min) : 0) : value > def ? (max > def ? (value - def) / (max - def) : 0) : 0;
            coords[a] = Avar(a, n);
        }
    }

    private float Avar(int axis, float n)
    {
        if (_avar is not { Length: >= 8 } avar)
            return n;
        int count = U16(avar, 6);
        if (axis >= count)
            return n;
        int at = 8;
        for (int i = 0; i < axis; i++)
            at += 2 + 4 * U16(avar, at);
        int maps = U16(avar, at);
        if (maps < 2)
            return n;
        float fromPrev = F2Dot14(avar, at + 2), toPrev = F2Dot14(avar, at + 4);
        if (n <= fromPrev)
            return toPrev;
        for (int i = 1; i < maps; i++)
        {
            float from = F2Dot14(avar, at + 2 + 4 * i), to = F2Dot14(avar, at + 4 + 4 * i);
            if (n <= from)
                return from > fromPrev ? toPrev + (n - fromPrev) * (to - toPrev) / (from - fromPrev) : to;
            fromPrev = from;
            toPrev = to;
        }
        return toPrev;
    }

    /// <summary>The delta of one MVAR value at normalised coordinates; 0 when the table has no such value.</summary>
    private float Delta(uint tag, ReadOnlySpan<float> coords)
    {
        byte[] t = _mvar;
        int recordSize = U16(t, 6), count = U16(t, 8), storeOffset = U16(t, 10);
        if (storeOffset == 0 || recordSize < 8)
            return 0;
        for (int i = 0; i < count; i++)
        {
            int at = 12 + i * recordSize;
            if (BinaryPrimitives.ReadUInt32BigEndian(t.AsSpan(at)) != tag)
                continue;
            return StoreDelta(storeOffset, U16(t, at + 4), U16(t, at + 6), coords);
        }
        return 0;
    }

    private float StoreDelta(int store, int outer, int inner, ReadOnlySpan<float> coords)
    {
        byte[] t = _mvar;
        int regionList = store + (int)BinaryPrimitives.ReadUInt32BigEndian(t.AsSpan(store + 2));
        int dataCount = U16(t, store + 6);
        if (outer >= dataCount)
            return 0;
        int data = store + (int)BinaryPrimitives.ReadUInt32BigEndian(t.AsSpan(store + 8 + 4 * outer));
        int itemCount = U16(t, data), wordField = U16(t, data + 2), regionCount = U16(t, data + 4);
        if (inner >= itemCount)
            return 0;
        bool longWords = (wordField & 0x8000) != 0;
        int words = wordField & 0x7FFF;
        int wordSize = longWords ? 4 : 2, byteSize = longWords ? 2 : 1;
        int rowSize = words * wordSize + (regionCount - words) * byteSize;
        int row = data + 6 + 2 * regionCount + inner * rowSize;
        int axisCount = U16(t, regionList), regions = U16(t, regionList + 2);
        float sum = 0;
        for (int r = 0; r < regionCount; r++)
        {
            int region = U16(t, data + 6 + 2 * r);
            if (region >= regions)
                continue;
            int delta = r < words
                ? (longWords ? BinaryPrimitives.ReadInt32BigEndian(t.AsSpan(row + r * 4)) : BinaryPrimitives.ReadInt16BigEndian(t.AsSpan(row + r * 2)))
                : (longWords ? BinaryPrimitives.ReadInt16BigEndian(t.AsSpan(row + words * 4 + (r - words) * 2)) : (sbyte)t[row + words * 2 + (r - words)]);
            if (delta != 0)
                sum += delta * Scalar(regionList + 4 + region * axisCount * 6, axisCount, coords);
        }
        return sum;
    }

    private float Scalar(int region, int axisCount, ReadOnlySpan<float> coords)
    {
        float scalar = 1;
        for (int a = 0; a < axisCount; a++)
        {
            int at = region + a * 6;
            float start = F2Dot14(_mvar, at), peak = F2Dot14(_mvar, at + 2), end = F2Dot14(_mvar, at + 4);
            float v = a < coords.Length ? coords[a] : 0;
            if (start > peak || peak > end || (start < 0 && end > 0 && peak != 0) || peak == 0 || v == peak)
                continue;
            if (v <= start || v >= end)
                return 0;
            scalar *= v < peak ? (v - start) / (peak - start) : (end - v) / (end - peak);
        }
        return scalar;
    }

    private static byte[]? Table(nint face, uint tag)
    {
        nint blob = HarfRustApi.hr_face_reference_table(face, tag);
        if (blob == 0)
            return null;
        uint length;
        byte* data = HarfRustApi.hr_blob_get_data(blob, &length);
        byte[]? bytes = data != null && length > 0 ? new ReadOnlySpan<byte>(data, (int)length).ToArray() : null;
        HarfRustApi.hr_blob_destroy(blob);
        return bytes;
    }

    private static uint Tag(string tag) => HarfRustApi.Tag(tag[0], tag[1], tag[2], tag[3]);

    private static int U16(byte[] t, int at) => BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan(at));

    private static float F2Dot14(byte[] t, int at) => BinaryPrimitives.ReadInt16BigEndian(t.AsSpan(at)) / 16384f;

    private static float Fixed(byte[] t, int at) => BinaryPrimitives.ReadInt32BigEndian(t.AsSpan(at)) / 65536f;
}
