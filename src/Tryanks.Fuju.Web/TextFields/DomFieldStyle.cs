using Fuju.Graphics;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.Web.Presentation;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.TextFields;

/// <summary>
/// What the page's <c>updateField</c> takes for a field's <see cref="NativeTextFieldState"/>: its CSS font, flags and
/// colours, as the WebAssembly module and a served page send them.
/// </summary>
internal readonly struct DomFieldStyle
{
    /// <summary>1 multiline, 2 wraps lines, 4 read-only, 8 enabled, 16 right to left, 32 italic, 64 synthetic bold, 128 synthetic italic, 256 reports pastes.</summary>
    public int Flags { get; init; }

    public int Weight { get; init; }

    public string CssFamily { get; init; }

    public string? Language { get; init; }

    /// <summary>The text's <c>font-feature-settings</c>; empty for the font's defaults.</summary>
    public string Features { get; init; }

    /// <summary>The font's <c>font-variation-settings</c>, the optical size among them; empty for none.</summary>
    public string Variations { get; init; }

    /// <summary>The colours, each 0xRRGGBBAA.</summary>
    public uint Foreground { get; init; }

    public uint SelectionBackground { get; init; }

    public uint CaretColor { get; init; }

    /// <summary>The field's element (<see cref="IDomTextField.InputTag"/>).</summary>
    public string InputTag { get; init; }

    /// <summary>The input's type (<see cref="IDomTextField.InputType"/>).</summary>
    public string InputType { get; init; }

    public static DomFieldStyle From(ITextSystem textSystem, in NativeTextFieldState state)
    {
        string cssFamily = "sans-serif";
        int weight = 400;
        bool italic = false, synBold = false, synItalic = false;
        string? language = null;
        string variations = "";
        if (textSystem is IDomGlyphSource glyphs && glyphs.TryDescribeForDom(state.Font, out DomFontDescriptor desc))
        {
            cssFamily = desc.CssFamily;
            weight = desc.Weight;
            italic = desc.Italic;
            synBold = desc.SyntheticBold;
            synItalic = desc.SyntheticItalic;
            language = desc.Language;
            variations = desc.HasOpticalSize ? CssFontSettings.WithOpticalSize(desc.Variations, state.FontSize) : desc.Variations;
        }

        return new DomFieldStyle
        {
            Flags =
                (state.IsMultiline ? 1 : 0) |
                (state.WrapsLines ? 2 : 0) |
                (state.IsReadOnly ? 4 : 0) |
                (state.IsEnabled ? 8 : 0) |
                (state.IsRightToLeft ? 16 : 0) |
                (italic ? 32 : 0) |
                (synBold ? 64 : 0) |
                (synItalic ? 128 : 0) |
                (state.ReportsPaste ? 256 : 0),
            Weight = weight,
            CssFamily = cssFamily,
            Language = language,
            Features = CssFontSettings.Features(state.Features),
            Variations = variations,
            Foreground = PackRgba(state.Foreground),
            SelectionBackground = PackRgba(state.SelectionBackground),
            CaretColor = PackRgba(state.CaretColor),
            InputTag = state.IsMultiline ? "textarea" : "input",
            InputType = state.Purpose switch
            {
                TextInputPurpose.Password => "password",
                TextInputPurpose.Phone => "tel",
                TextInputPurpose.Url => "url",
                TextInputPurpose.Search => "search",
                _ => "text",
            },
        };
    }

    private static uint PackRgba(Color c)
    {
        uint r = (uint)Math.Clamp((int)MathF.Round(c.R * 255f), 0, 255);
        uint g = (uint)Math.Clamp((int)MathF.Round(c.G * 255f), 0, 255);
        uint b = (uint)Math.Clamp((int)MathF.Round(c.B * 255f), 0, 255);
        uint a = (uint)Math.Clamp((int)MathF.Round(c.A * 255f), 0, 255);
        return (r << 24) | (g << 16) | (b << 8) | a;
    }
}
