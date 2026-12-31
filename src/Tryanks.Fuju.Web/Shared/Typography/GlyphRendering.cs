using Fuju.Typography;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// The one place that decides how glyphs of the HarfRust text system look: no hinting, grayscale anti-aliasing with exact area coverage,
/// subpixel positioning, synthetic styles, and the correction of the coverage for the text colour.
/// </summary>
/// <remarks>
/// <para>
/// <b>Hinting.</b> None: outlines come unhinted from Skrifa (through HarfRust's draw API) and are rasterised by the
/// core's exact-area rasteriser (<see cref="global::Fuju.Typography.Rasterization.OutlineRasterizer"/>). Glyphs keep their
/// shapes at every size and scale, as on macOS, at the cost of the crisper stems FreeType's hinting would give at small
/// sizes on low-resolution screens.
/// </para>
/// <para>
/// <b>Subpixel positioning.</b> Glyphs are rasterised at the exact fractional origin requested, on both axes; the core's
/// glyph atlas chooses the positions it asks for, as on macOS and Windows.
/// </para>
/// <para>
/// <b>Gamma and contrast.</b> The rasteriser's coverage is linear in area, and the masks hold it as it is. The framework
/// blends in gamma space (<c>shaders/metal/PORTING.md</c>), where linear coverage gives text a weight that depends on its
/// colour. The renderer corrects it in the glyph shader, for the colour of each glyph, with DirectWrite's grayscale enhanced
/// contrast and alpha correction (<see cref="global::Fuju.Typography.GlyphCorrection"/>). These systems have no rendering parameters
/// to read, so the correction is Windows' at its default parameters (gamma 1.8, enhanced contrast 1.0), and text has the
/// weight it has on Windows.
/// </para>
/// <para>
/// <b>Synthetic styles</b>, used only when the system has no real face: an oblique slant of 12 degrees
/// (<see cref="ObliqueSkew"/>, FreeType's <c>FT_GlyphSlot_Oblique</c> angle) and emboldening the outline by
/// <see cref="EmboldenFraction"/> of an em across and up (<see cref="GlyphOutline.Embolden"/>); the advance grows by
/// the same amount (FreeType's <c>FT_GlyphSlot_Embolden</c>, its strength and its algorithm).
/// </para>
/// </remarks>
internal static class GlyphRendering
{
    /// <summary>The text gamma of the correction (Windows' default).</summary>
    public const float Gamma = 1.8f;

    /// <summary>The grayscale enhanced contrast of the correction (Windows' default).</summary>
    public const float EnhancedContrast = 1.0f;

    /// <summary>The horizontal shear of a synthetic oblique: tan 12°.</summary>
    public const float ObliqueSkew = 0.21256f;

    /// <summary>How much heavier a synthetic bold's outline is made, across and up, and how much its advance grows, in ems.</summary>
    public const float EmboldenFraction = 1f / 24;

    /// <summary>What the renderer does to the masks' linear coverage for a glyph's colour.</summary>
    public static GlyphCorrection Correction { get; } = GlyphCorrection.Create(Gamma, EnhancedContrast);

    private static byte[]? s_linearOfBlack;

    /// <summary>
    /// Turns the coverage of black text that the platform drew itself (<see cref="IFallbackGlyphSource"/>), which is what it
    /// blends, into the coverage <see cref="Correction"/> makes it from, in place: black text is then blended as the platform
    /// draws it, and text of any other colour has the weight of the text beside it.
    /// </summary>
    public static void Uncorrect(Span<byte> coverage)
    {
        byte[] table = s_linearOfBlack ??= LinearOfBlack();
        for (int i = 0; i < coverage.Length; i++)
            coverage[i] = table[coverage[i]];
    }

    private static byte[] LinearOfBlack()
    {
        var table = new byte[256];
        int linear = 0;
        for (int i = 0; i < 256; i++)
        {
            while (linear < 255 && Blended(linear + 1) - i <= i - Blended(linear))
                linear++;
            table[i] = (byte)linear;
        }

        return table;

        static float Blended(int linear) => Correction.Apply(linear / 255f, Color.Black) * 255;
    }
}
