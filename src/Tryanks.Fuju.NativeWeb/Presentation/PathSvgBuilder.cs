using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Fuju.Graphics;
using Fuju.Typography.Rasterization;

namespace Tryanks.Fuju.NativeWeb.Presentation;

/// <summary>
/// Converts Fuju <see cref="PaintPath"/> contours to SVG path <c>d</c> strings and caches immutable
/// <see cref="VectorPath"/> instances by object identity.
/// </summary>
internal static class PathSvgBuilder
{
    private sealed class CachedPath(int key, string svgD)
    {
        public int Key { get; } = key;
        public string SvgD { get; } = svgD;
    }

    private static readonly ConditionalWeakTable<VectorPath, CachedPath> s_cache = [];
    private static int s_nextKey = 1;

    [ThreadStatic]
    private static StringBuilder? t_builder;

    public static void Resolve(in PaintPath path, out int pathKey, out string svgD)
    {
        if (path.Source is { } source)
        {
            if (s_cache.TryGetValue(source, out CachedPath? cached))
            {
                pathKey = cached.Key;
                svgD = cached.SvgD;
                return;
            }

            string d = BuildD(path.Commands, path.Coordinates);
            int assigned = Interlocked.Increment(ref s_nextKey);
            cached = s_cache.GetValue(source, _ => new CachedPath(assigned, d));
            pathKey = cached.Key;
            svgD = cached.SvgD;
            return;
        }

        pathKey = 0;
        svgD = BuildD(path.Commands, path.Coordinates);
    }

    public static string BuildD(ReadOnlySpan<byte> commands, ReadOnlySpan<float> coords)
    {
        if (commands.IsEmpty)
            return "";

        StringBuilder sb = t_builder ??= new StringBuilder(256);
        sb.Clear();
        int c = 0;
        CultureInfo inv = CultureInfo.InvariantCulture;

        for (int i = 0; i < commands.Length; i++)
        {
            var verb = (OutlineVerb)commands[i];
            if (i > 0)
                sb.Append(' ');
            switch (verb)
            {
                case OutlineVerb.MoveTo:
                    if (c + 2 > coords.Length)
                        return sb.ToString();
                    sb.Append('M');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    break;

                case OutlineVerb.LineTo:
                    if (c + 2 > coords.Length)
                        return sb.ToString();
                    sb.Append('L');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    break;

                case OutlineVerb.QuadTo:
                    if (c + 4 > coords.Length)
                        return sb.ToString();
                    sb.Append('Q');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    break;

                case OutlineVerb.CubicTo:
                    if (c + 6 > coords.Length)
                        return sb.ToString();
                    sb.Append('C');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    sb.Append(' ');
                    AppendFloat(sb, coords[c++], inv);
                    break;

                case OutlineVerb.Close:
                    sb.Append('Z');
                    break;
            }
        }

        return sb.ToString();
    }

    private static void AppendFloat(StringBuilder sb, float value, CultureInfo inv)
    {
        if (!float.IsFinite(value))
            value = 0f;
        sb.AppendFormat(inv, "{0:0.######}", value);
    }
}
