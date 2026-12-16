namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// The one place that decides how glyphs look on Linux: no hinting, grayscale anti-aliasing with exact area coverage,
/// subpixel positioning, synthetic styles, and the coverage correction for blending in gamma space.
/// </summary>
/// <remarks>
/// <para>
/// <b>Hinting.</b> None: outlines come unhinted from Skrifa (through HarfRust's draw API) and are rasterised by the
/// core's exact-area rasteriser (<see cref="global::Fuju.Typography.Rasterization.OutlineRasterizer"/>). Glyphs keep their
/// shapes at every size and scale, as on macOS, at the cost of the crisper stems FreeType's hinting would give at small
/// sizes on low-resolution screens.
/// </para>
/// <para>
/// <b>Subpixel positioning.</b> Glyphs are rasterised at the exact fractional origin requested; the core's glyph atlas
/// asks for quarter pixels, as on macOS and Windows. Vertically, baselines are whole device pixels.
/// </para>
/// <para>
/// <b>Gamma and contrast.</b> The rasteriser's coverage is linear in area. The framework blends in gamma space
/// (<c>shaders/metal/PORTING.md</c>), where linear coverage makes dark text on a light background look thin and light.
/// Direct3D's glyph path corrects the mask, for a black foreground, with DirectWrite's grayscale enhanced contrast and
/// alpha correction; Core Text darkens with font smoothing, also at the level of a black fill. Linux has no system
/// rendering parameters to read, so the masks carry the same correction as Windows at Windows' default parameters
/// (gamma 1.8, enhanced contrast 1.0), which makes black text on Linux match black text on Windows in weight, and lighter
/// colours come out somewhat thinner than they would be drawn natively. The algorithm is copied from
/// <c>Fuju.Windows.Typography.GlyphRendering.BuildCorrection</c> (the one published in Windows Terminal's
/// <c>dwrite_helpers</c>); keep the two in step.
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

    private static byte[]? s_correction;

    /// <summary>Maps linear coverage to the coverage the framework should blend in gamma space.</summary>
    public static ReadOnlySpan<byte> Correction => s_correction ??= BuildCorrection(Gamma, EnhancedContrast);

    /// <summary>Applies <see cref="Correction"/> to a mask in place.</summary>
    public static void Correct(Span<byte> coverage)
    {
        ReadOnlySpan<byte> table = Correction;
        for (int i = 0; i < coverage.Length; i++)
            coverage[i] = table[coverage[i]];
    }

    /// <summary>DirectWrite's grayscale enhanced contrast followed by its alpha correction, for a black foreground.</summary>
    internal static byte[] BuildCorrection(float gamma, float contrast)
    {
        // DWrite_GetGammaRatios: the ratios for gamma 1.0 to 2.2 in steps of 0.1, each divided by 4.
        ReadOnlySpan<float> ratios =
        [
            0.0000f, 0.0000f, 0.0000f, 0.0000f,
            0.0166f, -0.0807f, 0.2227f, -0.0751f,
            0.0350f, -0.1760f, 0.4325f, -0.1370f,
            0.0543f, -0.2821f, 0.6302f, -0.1876f,
            0.0739f, -0.3963f, 0.8167f, -0.2287f,
            0.0933f, -0.5161f, 0.9926f, -0.2616f,
            0.1121f, -0.6395f, 1.1588f, -0.2877f,
            0.1300f, -0.7649f, 1.3159f, -0.3080f,
            0.1469f, -0.8911f, 1.4644f, -0.3234f,
            0.1627f, -1.0170f, 1.6051f, -0.3347f,
            0.1773f, -1.1420f, 1.7385f, -0.3426f,
            0.1908f, -1.2652f, 1.8650f, -0.3476f,
            0.2031f, -1.3864f, 1.9851f, -0.3501f,
        ];
        int index = Math.Clamp((int)((gamma * 10.0f) + 0.5f), 10, 22) - 10;
        const float norm24 = (float)(256.0 / 255 * 4);
        float g1 = norm24 * (ratios[(index * 4) + 1] / 4f);
        float g3 = norm24 * (ratios[(index * 4) + 3] / 4f);
        float k = Math.Max(0f, contrast);
        var table = new byte[256];
        for (int i = 0; i < 256; i++)
        {
            float a = i / 255f;
            float contrasted = a * (k + 1f) / ((a * k) + 1f);
            float corrected = contrasted + (contrasted * (1f - contrasted) * ((g1 * contrasted) + g3));
            table[i] = (byte)Math.Clamp((int)MathF.Round(corrected * 255f), 0, 255);
        }

        return table;
    }
}
