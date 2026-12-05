namespace Tryanks.Fuju.NativeWeb.HarfRust;

/// <summary>
/// The composite modes of COLR version 1 (<c>PaintComposite</c>), on premultiplied colours, as the W3C "Compositing and
/// Blending" specification defines them: Porter-Duff operators, then the separable and non-separable blend modes,
/// which composite source-over with the blended colour. The mode numbers are HarfRust's
/// (<c>HR_PAINT_COMPOSITE_MODE_*</c>, the COLR table's own order).
/// </summary>
internal static class Compositing
{
    public static ColorF Composite(uint mode, in ColorF s, in ColorF d)
    {
        float sa = s.A, da = d.A;
        switch (mode)
        {
            case 0: return default;                                    // clear
            case 1: return s;                                          // source
            case 2: return d;                                          // destination
            case 3: return Pd(s, d, 1, 1 - sa);                        // source over
            case 4: return Pd(s, d, 1 - da, 1);                        // destination over
            case 5: return Pd(s, d, da, 0);                            // source in
            case 6: return Pd(s, d, 0, sa);                            // destination in
            case 7: return Pd(s, d, 1 - da, 0);                        // source out
            case 8: return Pd(s, d, 0, 1 - sa);                        // destination out
            case 9: return Pd(s, d, da, 1 - sa);                       // source atop
            case 10: return Pd(s, d, 1 - da, sa);                      // destination atop
            case 11: return Pd(s, d, 1 - da, 1 - sa);                  // xor
            case 12:                                                   // plus
                return new ColorF(MathF.Min(1, s.R + d.R), MathF.Min(1, s.G + d.G), MathF.Min(1, s.B + d.B), MathF.Min(1, sa + da));
            case >= 13 and <= 23:
                return Separable(mode, s, d);
            case >= 24 and <= 27:
                return NonSeparable(mode, s, d);
            default:
                return Pd(s, d, 1, 1 - sa);
        }
    }

    private static ColorF Pd(in ColorF s, in ColorF d, float fa, float fb) =>
        new((s.R * fa) + (d.R * fb), (s.G * fa) + (d.G * fb), (s.B * fa) + (d.B * fb), (s.A * fa) + (d.A * fb));

    /// <summary>Source-over with the blended colour: <c>cs (1 - ab) + cb (1 - as) + as ab B(Cs, Cb)</c>.</summary>
    private static ColorF Blended(in ColorF s, in ColorF d, float br, float bg, float bb)
    {
        float sa = s.A, da = d.A, both = sa * da;
        return new ColorF(
            (s.R * (1 - da)) + (d.R * (1 - sa)) + (both * br),
            (s.G * (1 - da)) + (d.G * (1 - sa)) + (both * bg),
            (s.B * (1 - da)) + (d.B * (1 - sa)) + (both * bb),
            sa + da - both);
    }

    private static float Unpremultiply(float c, float a) => a > 0 ? Math.Clamp(c / a, 0, 1) : 0;

    private static ColorF Separable(uint mode, in ColorF s, in ColorF d)
    {
        float sr = Unpremultiply(s.R, s.A), sg = Unpremultiply(s.G, s.A), sb = Unpremultiply(s.B, s.A);
        float dr = Unpremultiply(d.R, d.A), dg = Unpremultiply(d.G, d.A), db = Unpremultiply(d.B, d.A);
        return Blended(s, d, Blend(mode, sr, dr), Blend(mode, sg, dg), Blend(mode, sb, db));
    }

    private static float Blend(uint mode, float cs, float cb) => mode switch
    {
        13 => cb + cs - (cb * cs),                                   // screen
        14 => HardLight(cb, cs),                                     // overlay: hard light with the layers swapped
        15 => MathF.Min(cs, cb),                                     // darken
        16 => MathF.Max(cs, cb),                                     // lighten
        17 => cb == 0 ? 0 : cs >= 1 ? 1 : MathF.Min(1, cb / (1 - cs)), // colour dodge
        18 => cb >= 1 ? 1 : cs <= 0 ? 0 : 1 - MathF.Min(1, (1 - cb) / cs), // colour burn
        19 => HardLight(cs, cb),                                     // hard light
        20 => SoftLight(cs, cb),                                     // soft light
        21 => MathF.Abs(cb - cs),                                    // difference
        22 => cb + cs - (2 * cb * cs),                               // exclusion
        _ => cs * cb,                                                // multiply (23)
    };

    private static float HardLight(float cs, float cb) =>
        cs <= 0.5f ? cb * 2 * cs : Screen(cb, (2 * cs) - 1);

    private static float Screen(float cb, float cs) => cb + cs - (cb * cs);

    private static float SoftLight(float cs, float cb)
    {
        if (cs <= 0.5f)
            return cb - ((1 - (2 * cs)) * cb * (1 - cb));
        float dcb = cb <= 0.25f ? ((((16 * cb) - 12) * cb) + 4) * cb : MathF.Sqrt(cb);
        return cb + (((2 * cs) - 1) * (dcb - cb));
    }

    private static ColorF NonSeparable(uint mode, in ColorF s, in ColorF d)
    {
        float sr = Unpremultiply(s.R, s.A), sg = Unpremultiply(s.G, s.A), sb = Unpremultiply(s.B, s.A);
        float dr = Unpremultiply(d.R, d.A), dg = Unpremultiply(d.G, d.A), db = Unpremultiply(d.B, d.A);
        float r, g, b;
        switch (mode)
        {
            case 24: // hue
                SetSat(sr, sg, sb, Sat(dr, dg, db), out r, out g, out b);
                SetLum(r, g, b, Lum(dr, dg, db), out r, out g, out b);
                break;
            case 25: // saturation
                SetSat(dr, dg, db, Sat(sr, sg, sb), out r, out g, out b);
                SetLum(r, g, b, Lum(dr, dg, db), out r, out g, out b);
                break;
            case 26: // colour
                SetLum(sr, sg, sb, Lum(dr, dg, db), out r, out g, out b);
                break;
            default: // luminosity
                SetLum(dr, dg, db, Lum(sr, sg, sb), out r, out g, out b);
                break;
        }

        return Blended(s, d, r, g, b);
    }

    private static float Lum(float r, float g, float b) => (0.3f * r) + (0.59f * g) + (0.11f * b);

    private static float Sat(float r, float g, float b) => MathF.Max(r, MathF.Max(g, b)) - MathF.Min(r, MathF.Min(g, b));

    private static void SetLum(float r, float g, float b, float l, out float or, out float og, out float ob)
    {
        float d = l - Lum(r, g, b);
        r += d;
        g += d;
        b += d;
        float lum = Lum(r, g, b);
        float n = MathF.Min(r, MathF.Min(g, b)), x = MathF.Max(r, MathF.Max(g, b));
        if (n < 0 && lum - n > 1e-9f)
        {
            float k = lum / (lum - n);
            r = lum + ((r - lum) * k);
            g = lum + ((g - lum) * k);
            b = lum + ((b - lum) * k);
        }

        if (x > 1 && x - lum > 1e-9f)
        {
            float k = (1 - lum) / (x - lum);
            r = lum + ((r - lum) * k);
            g = lum + ((g - lum) * k);
            b = lum + ((b - lum) * k);
        }

        or = r;
        og = g;
        ob = b;
    }

    private static void SetSat(float r, float g, float b, float sat, out float or, out float og, out float ob)
    {
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b));
        float range = max - min;
        if (range <= 0)
        {
            or = og = ob = 0;
            return;
        }

        or = Scale(r);
        og = Scale(g);
        ob = Scale(b);

        float Scale(float c) => c == max ? sat : c == min ? 0 : (c - min) * sat / range;
    }
}
