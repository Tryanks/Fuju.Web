using System.Globalization;
using System.Runtime.CompilerServices;
using Fuju.Graphics;
using Fuju.Typography.Rasterization;

namespace Tryanks.Fuju.Web.Presentation;

/// <summary>
/// Writes Fuju path contours as SVG path data (<c>d</c>). An immutable <see cref="VectorPath"/> is converted once and
/// kept with a key, by object identity; a path built while painting is formatted straight into the frame's string area.
/// </summary>
internal static class PathSvgBuilder
{
    // The longest a coordinate can be written: "-" and 39 integer digits of float.MaxValue, a point and six decimals.
    private const int MaxNumberChars = 48;

    private sealed class CachedPath(int key, string svgD)
    {
        public int Key { get; } = key;
        public string SvgD { get; } = svgD;
    }

    private static readonly ConditionalWeakTable<VectorPath, CachedPath> s_cache = [];
    private static int s_nextKey;

    /// <summary>The key and path data of an immutable path, converted on first use.</summary>
    public static void Resolve(VectorPath source, ReadOnlySpan<byte> commands, ReadOnlySpan<float> coordinates, out int pathKey, out string svgD)
    {
        if (!s_cache.TryGetValue(source, out CachedPath? cached))
            cached = Convert(source, commands, coordinates);

        pathKey = cached.Key;
        svgD = cached.SvgD;
    }

    // Kept apart from Resolve so that a cache hit does not allocate the lambda's closure.
    private static CachedPath Convert(VectorPath source, ReadOnlySpan<byte> commands, ReadOnlySpan<float> coordinates)
    {
        char[] buffer = new char[MaxChars(commands, coordinates)];
        int length = Format(commands, coordinates, buffer);
        var converted = new CachedPath(Interlocked.Increment(ref s_nextKey), new string(buffer, 0, length));
        return s_cache.GetValue(source, _ => converted);
    }

    /// <summary>An upper bound of the characters <see cref="Format"/> writes for the contours.</summary>
    public static int MaxChars(ReadOnlySpan<byte> commands, ReadOnlySpan<float> coordinates) =>
        commands.Length * 2 + coordinates.Length * (MaxNumberChars + 1);

    /// <summary>Writes the contours as SVG path data into <paramref name="destination"/> and returns the length written.</summary>
    public static int Format(ReadOnlySpan<byte> commands, ReadOnlySpan<float> coords, Span<char> destination)
    {
        int c = 0;
        int n = 0;
        for (int i = 0; i < commands.Length; i++)
        {
            var verb = (OutlineVerb)commands[i];
            int needed = verb switch
            {
                OutlineVerb.MoveTo or OutlineVerb.LineTo => 2,
                OutlineVerb.QuadTo => 4,
                OutlineVerb.CubicTo => 6,
                _ => 0,
            };
            if (c + needed > coords.Length)
                break;
            if (n > 0)
                destination[n++] = ' ';
            destination[n++] = verb switch
            {
                OutlineVerb.MoveTo => 'M',
                OutlineVerb.LineTo => 'L',
                OutlineVerb.QuadTo => 'Q',
                OutlineVerb.CubicTo => 'C',
                _ => 'Z',
            };
            for (int k = 0; k < needed; k++)
            {
                if (k > 0)
                    destination[n++] = ' ';
                n += FormatNumber(coords[c++], destination[n..]);
            }
        }

        return n;
    }

    private static int FormatNumber(float value, Span<char> destination)
    {
        if (!float.IsFinite(value))
            value = 0f;
        return value.TryFormat(destination, out int written, "0.######", CultureInfo.InvariantCulture) ? written : 0;
    }
}
