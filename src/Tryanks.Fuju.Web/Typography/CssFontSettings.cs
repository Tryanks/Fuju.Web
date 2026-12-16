using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Fuju.Typography;
using Tryanks.Fuju.Web.HarfRust.Interop;

namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// Font features and variation axes as the values of CSS's <c>font-feature-settings</c> and
/// <c>font-variation-settings</c>, so that the browser draws the glyphs HarfRust measured. Empty for the font's defaults.
/// </summary>
internal static class CssFontSettings
{
    private static readonly ConditionalWeakTable<FontFeatures, string> s_features = [];

    /// <summary>The <c>font-feature-settings</c> of <paramref name="features"/>, written once for each instance.</summary>
    public static string Features(FontFeatures? features)
    {
        if (features is null || features.IsEmpty)
            return "";
        return s_features.TryGetValue(features, out string? css) ? css : s_features.GetValue(features, static f =>
        {
            var text = new StringBuilder();
            foreach (FontFeature setting in f.Settings)
                Append(text, setting.TagName).Append(CultureInfo.InvariantCulture, $"{setting.Value}");
            return text.ToString();
        });
    }

    /// <summary>The <c>font-variation-settings</c> of <paramref name="axes"/>: where an axis comes twice, the later wins in CSS as in HarfRust.</summary>
    public static string Variations(ReadOnlySpan<HrVariation> axes)
    {
        if (axes.IsEmpty)
            return "";
        var text = new StringBuilder();
        foreach (HrVariation axis in axes)
            Append(text, new FontVariation(axis.Tag, axis.Value).TagName).Append(CultureInfo.InvariantCulture, $"{axis.Value:0.####}");
        return text.ToString();
    }

    /// <summary><paramref name="variations"/> with the optical size axis at <paramref name="size"/>, the font size in CSS pixels.</summary>
    public static string WithOpticalSize(string variations, float size) =>
        string.Create(CultureInfo.InvariantCulture, $"{variations}{(variations.Length > 0 ? ", " : "")}\"opsz\" {size:0.####}");

    // A tag is four printable ASCII characters: a quote and a backslash are escaped in a CSS string.
    private static StringBuilder Append(StringBuilder text, string tag)
    {
        if (text.Length > 0)
            text.Append(", ");
        text.Append('"');
        foreach (char c in tag)
        {
            if (c is '"' or '\\')
                text.Append('\\');
            text.Append(c);
        }

        return text.Append("\" ");
    }
}
