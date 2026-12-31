using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Tryanks.Fuju.Web.HarfRust.Interop;
using Fuju.Typography;
using Fuju.Typography.Rasterization;
using HarfRustApi = Tryanks.Fuju.Web.HarfRust.Interop.HarfRust;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// Draws colour glyphs for <see cref="HarfRustTextSystem.RasterizeColorGlyph"/>: HarfRust walks the glyph's paint graph
/// (<c>hr_font_paint_glyph_or_fail</c>: COLR version 0 layers, the COLR version 1 graph, CBDT and sbix PNG strikes) and
/// calls back here, where a small compositor paints it into premultiplied RGBA.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two passes.</b> The first walk only measures: the device box of everything filled (each fill is bounded by its
/// clips; a fill with no clip by the em box). The second paints into a canvas of exactly that box, which is then cut to
/// its ink. Coordinates arrive in font units, y up (the font's scale is its units per em); a transform stack maps them
/// to canvas pixels, y down, with the glyph origin at the requested subpixel offset.
/// </para>
/// <para>
/// <b>Compositing.</b> Colours are premultiplied floats in the sRGB transfer curve, as the COLR specification composites
/// them. Clips are coverage masks (the core's exact-area <see cref="OutlineRasterizer"/>, so that touching parts of
/// opposite winding, common in emoji, leave no seam), each the product of its own shape and the clip it was
/// pushed in. Fills (solid colours, linear, radial and sweep gradients, images) are drawn source-over within the clip;
/// groups are layers composited on their pop with the requested mode: every Porter-Duff operator, the separable blend
/// modes and the non-separable ones (hue, saturation, colour, luminosity), per the W3C compositing specification the
/// COLR table refers to, again within the clip. Gradients follow the COLR version 1 geometry: linear gradients with the
/// third point's rotation folded in, two-point conical radial gradients, and sweeps counter-clockwise from the start angle
/// in font space, each with pad, repeat or reflect extension and colours interpolated in straight alpha (as cairo and Skia do).
/// </para>
/// <para>
/// <b>Bitmaps</b> (CBDT, sbix) arrive as PNG files with their box in font units; they are decoded with
/// <see cref="global::Fuju.Imaging.PngDecoder"/> and resampled with an area filter when drawn smaller than they are (Noto Color
/// Emoji has one strike of 109 pixels per em), bilinearly when drawn larger. SVG documents are refused: drawing them
/// would bring resvg's parser and renderer into every application that shows text.
/// </para>
/// <para>
/// Buffers are kept between glyphs (layers and clip masks at the size of the largest canvas so far, the clip shapes'
/// coverage through <see cref="OutlineRasterizer.FinishInto"/>), so that a warm COLR glyph allocates its result only
/// (a PNG strike also allocates its decoded image, from <see cref="global::Fuju.Imaging.PngDecoder"/>).
/// </para>
/// </remarks>
internal sealed unsafe class ColorGlyphPainter : IDisposable
{
    private const int MaxSide = 2048;

    private readonly nint _paintFuncs;
    private readonly nint _drawFuncs;
    private GCHandle _handle;
    private readonly OutlineRasterizer _area = new();
    private readonly global::Fuju.Imaging.PngDecoder _png = new();

    // The pass.
    private bool _measuring;
    private float _emX0, _emY0, _emX1, _emY1; // the em box in canvas coordinates, for fills without a clip
    private float _bx0, _by0, _bx1, _by1;     // what the measuring pass found
    private bool _usesForeground;
    private nint _font;

    // Transforms.
    private Affine[] _transforms = new Affine[16];
    private int _transformDepth;

    // The canvas, its layers and clips.
    private int _width, _height;
    private int _capacity = 64 * 64; // pixels: the size of every layer and clip mask, the largest canvas so far
    private float[][] _layers = new float[4][];
    private int _layer;
    private float[]?[] _clips = new float[]?[8];
    private ClipBox[] _clipBoxes = new ClipBox[8];
    private int _clipDepth;
    private byte[] _shape = [];  // the coverage of the clip shape being pushed (OutlineRasterizer.FinishInto)
    private byte[] _bgra = [];   // an sbix BGRA strike converted to RGBA

    // Colour stops of the gradient being painted.
    private HrColorStop[] _stops = new HrColorStop[16];
    private int _stopCount;
    private uint _extend;

    public ColorGlyphPainter()
    {
        _handle = GCHandle.Alloc(this);
        _paintFuncs = CreatePaintFuncs();
        _drawFuncs = CreateDrawFuncs();
    }

    /// <summary>Paints one colour glyph. See <see cref="ITextSystem.RasterizeColorGlyph"/> for the conventions.</summary>
    /// <param name="font">The HarfRust font, at the scale of the face's units per em.</param>
    /// <param name="face">The face.</param>
    /// <param name="glyph">The glyph.</param>
    /// <param name="pixelsPerEm">Device pixels per em: the font size times the scale.</param>
    /// <param name="subpixelX">The origin's offset within its device pixel.</param>
    /// <param name="subpixelY">The origin's offset within its device pixel.</param>
    /// <param name="foreground">The text colour, opaque.</param>
    public ColorGlyphBitmap Paint(nint font, FontFace face, ushort glyph, float pixelsPerEm, float subpixelX, float subpixelY, Color foreground)
    {
        float s = pixelsPerEm / face.UnitsPerEm;
        uint ppem = (uint)Math.Clamp(MathF.Round(pixelsPerEm), 1, 65535);
        uint fg = Pack(foreground);
        _font = font;
        _usesForeground = false;
        HarfRustApi.hr_font_set_ppem(font, ppem, ppem);
        try
        {
            // Measure, in device coordinates relative to the pixel of the origin.
            var device = new Affine(s, 0, 0, -s, subpixelX, subpixelY);
            float advance = Math.Max(HarfRustApi.hr_font_get_glyph_h_advance(font, glyph), face.UnitsPerEm);
            SetEmBox(device, advance, face);
            _bx0 = _by0 = float.MaxValue;
            _bx1 = _by1 = float.MinValue;
            if (!Walk(glyph, device, fg, measuring: true) || _bx1 <= _bx0 || _by1 <= _by0)
                return default;

            int left = (int)MathF.Floor(_bx0) - 1, top = (int)MathF.Floor(_by0) - 1;
            int right = (int)MathF.Ceiling(_bx1) + 1, bottom = (int)MathF.Ceiling(_by1) + 1;
            _width = Math.Min(right - left, MaxSide);
            _height = Math.Min(bottom - top, MaxSide);
            var canvas = device with { E = device.E - left, F = device.F - top };
            SetEmBox(canvas, advance, face);
            PrepareCanvas();
            if (!Walk(glyph, canvas, fg, measuring: false))
                return default;
            return Cut(left, top);
        }
        finally
        {
            HarfRustApi.hr_font_set_ppem(font, 0, 0);
            _font = 0;
        }
    }

    public void Dispose()
    {
        HarfRustApi.hr_paint_funcs_destroy(_paintFuncs);
        HarfRustApi.hr_draw_funcs_destroy(_drawFuncs);
        if (_handle.IsAllocated)
            _handle.Free();
    }

    private bool Walk(ushort glyph, in Affine root, uint foreground, bool measuring)
    {
        _measuring = measuring;
        _transforms[0] = root;
        _transformDepth = 0;
        _clipDepth = 0;
        _layer = 0;
        // CPAL palette 0, whatever the theme, as the Linux stack does: cairo's default palette is index 0
        // (CAIRO_COLOR_PALETTE_DEFAULT) and FreeType renders the palette the application selects (FT_Palette_Select;
        // FT_PALETTE_FOR_DARK_BACKGROUND only marks suitability). The systems' emoji fonts have one palette anyway:
        // Fedora's Noto Color Emoji (COLRv1) a version 0 CPAL with one palette, Ubuntu's (CBDT) no CPAL at all.
        bool painted = HarfRustApi.hr_font_paint_glyph_or_fail(_font, glyph, _paintFuncs, (void*)GCHandle.ToIntPtr(_handle), 0, foreground) != 0;
        if (_failure is { } failure)
        {
            _failure = null;
            failure.Throw();
        }

        return painted;
    }

    private void SetEmBox(in Affine t, float advance, FontFace face)
    {
        _emX0 = _emY0 = float.MaxValue;
        _emX1 = _emY1 = float.MinValue;
        Span<float> xs = [0, advance];
        Span<float> ys = [-face.Descent, face.Ascent];
        foreach (float x in xs)
        {
            foreach (float y in ys)
            {
                t.Apply(x, y, out float dx, out float dy);
                _emX0 = MathF.Min(_emX0, dx);
                _emX1 = MathF.Max(_emX1, dx);
                _emY0 = MathF.Min(_emY0, dy);
                _emY1 = MathF.Max(_emY1, dy);
            }
        }
    }

    /// <summary>
    /// Clears the base layer for a canvas of <see cref="_width"/> by <see cref="_height"/>. Layers and clip masks all
    /// have the size of the largest canvas so far, so that once that has been painted, nothing is allocated again.
    /// </summary>
    private void PrepareCanvas()
    {
        int n = _width * _height;
        if (n > _capacity)
        {
            _capacity = Math.Max(n, _capacity + (_capacity / 2));
            Array.Clear(_layers);
            Array.Clear(_clips);
        }

        Layer(0).AsSpan(0, n * 4).Clear();
    }

    private float[] Layer(int index)
    {
        if (index >= _layers.Length)
            Array.Resize(ref _layers, index * 2);
        return _layers[index] ??= new float[_capacity * 4];
    }

    private float[] ClipMask(int depth)
    {
        if (depth >= _clips.Length)
        {
            Array.Resize(ref _clips, depth * 2);
            Array.Resize(ref _clipBoxes, depth * 2);
        }

        return _clips[depth] ??= new float[_capacity];
    }

    /// <summary>Converts the canvas to bytes and cuts it to its ink.</summary>
    private ColorGlyphBitmap Cut(int left, int top)
    {
        float[] canvas = Layer(0);
        int minX = int.MaxValue, minY = -1, maxX = -1, maxY = -1;
        for (int y = 0; y < _height; y++)
        {
            for (int x = 0; x < _width; x++)
            {
                if (canvas[(((y * _width) + x) * 4) + 3] * 255 >= 0.5f)
                {
                    if (minY < 0)
                        minY = y;
                    maxY = y;
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                }
            }
        }

        if (maxY < 0)
            return default;
        int w = maxX - minX + 1, h = maxY - minY + 1;
        byte[] pixels = GC.AllocateUninitializedArray<byte>(w * h * 4);
        for (int y = 0; y < h; y++)
        {
            int from = (((minY + y) * _width) + minX) * 4;
            for (int i = 0; i < w * 4; i += 4)
            {
                float a = Math.Clamp(canvas[from + i + 3], 0, 1);
                int o = (y * w * 4) + i;
                pixels[o + 3] = (byte)((a * 255) + 0.5f);
                pixels[o] = (byte)((Math.Clamp(canvas[from + i], 0, a) * 255) + 0.5f);
                pixels[o + 1] = (byte)((Math.Clamp(canvas[from + i + 1], 0, a) * 255) + 0.5f);
                pixels[o + 2] = (byte)((Math.Clamp(canvas[from + i + 2], 0, a) * 255) + 0.5f);
            }
        }

        return new ColorGlyphBitmap(w, h, left + minX, top + minY, pixels, _usesForeground);
    }

    private static uint Pack(Color c) =>
        ((uint)Byte(c.B) << 24) | ((uint)Byte(c.G) << 16) | ((uint)Byte(c.R) << 8) | 0xFF;

    private static byte Byte(float v) => (byte)((Math.Clamp(v, 0, 1) * 255) + 0.5f);

    private static ColorGlyphPainter From(void* data) => Unsafe.As<ColorGlyphPainter>(GCHandle.FromIntPtr((nint)data).Target!);

    // A callback must not let an exception unwind into HarfRust's frames, which would end the process: the first one is
    // kept and thrown again once the walk has returned (Walk).
    private ExceptionDispatchInfo? _failure;

    private static void Fail(void* data, Exception e)
    {
        ColorGlyphPainter p = From(data);
        p._failure ??= ExceptionDispatchInfo.Capture(e);
    }

    private ref Affine Current => ref _transforms[_transformDepth];

    // ---- Clips ----

    private ClipBox CurrentBox => _clipDepth == 0
        ? new ClipBox(_emX0, _emY0, _emX1, _emY1, unbounded: true)
        : _clipBoxes[_clipDepth];

    /// <summary>Starts a clip shape: outlines that follow are collected (measuring) or rasterised (painting).</summary>
    private void BeginShape()
    {
        if (_measuring)
        {
            _shapeX0 = _shapeY0 = float.MaxValue;
            _shapeX1 = _shapeY1 = float.MinValue;
        }
        else
        {
            _area.Begin(new OutlineTransform(1, 0, 0, 1, 0, 0)); // canvas pixels, y down
        }
    }

    private float _shapeX0, _shapeY0, _shapeX1, _shapeY1;

    private void ShapePoint(float x, float y)
    {
        _shapeX0 = MathF.Min(_shapeX0, x);
        _shapeY0 = MathF.Min(_shapeY0, y);
        _shapeX1 = MathF.Max(_shapeX1, x);
        _shapeY1 = MathF.Max(_shapeY1, y);
    }

    /// <summary>Pushes the shape collected since <see cref="BeginShape"/> as a clip, within the current one.</summary>
    private void EndShape()
    {
        int depth = _clipDepth + 1;
        if (depth >= _clipBoxes.Length)
        {
            Array.Resize(ref _clips, depth * 2);
            Array.Resize(ref _clipBoxes, depth * 2);
        }

        ClipBox parent = CurrentBox;
        if (_measuring)
        {
            var own = new ClipBox(_shapeX0, _shapeY0, _shapeX1, _shapeY1, unbounded: false);
            _clipBoxes[depth] = _clipDepth == 0 ? own : own.Intersect(parent);
            _clipDepth = depth;
            return;
        }

        float[] mask = ClipMask(depth);
        GlyphBitmap shape = _area.FinishInto(_shape);
        if (shape.Coverage.Length > _shape.Length)
            _shape = shape.Coverage; // grown: kept for the next clip
        var box = new ClipBox(shape.Left, shape.Top, shape.Left + shape.Width, shape.Top + shape.Height, unbounded: false);
        if (_clipDepth > 0)
            box = box.Intersect(parent);
        box = box.Within(_width, _height);
        float[]? outer = _clipDepth > 0 ? _clips[_clipDepth] : null;
        mask.AsSpan(0, _width * _height).Clear();
        const float k = 1 / 255f;
        for (int y = (int)box.Y0; y < (int)box.Y1; y++)
        {
            int row = y * _width;
            int from = ((y - shape.Top) * shape.Width) - shape.Left;
            for (int x = (int)box.X0; x < (int)box.X1; x++)
            {
                float c = shape.Coverage[from + x] * k;
                mask[row + x] = outer is null ? c : c * outer[row + x];
            }
        }

        _clipBoxes[depth] = box;
        _clipDepth = depth;
    }

    private void AddTransformedPoint(float x, float y, bool move)
    {
        Current.Apply(x, y, out float dx, out float dy);
        if (_measuring)
            ShapePoint(dx, dy);
        else if (move)
            _area.MoveTo(dx, dy);
        else
            _area.LineTo(dx, dy);
    }

    private void ClipGlyph(uint glyph, nint font)
    {
        BeginShape();
        HarfRustApi.hr_font_draw_glyph_or_fail(font == 0 ? _font : font, glyph, _drawFuncs, (void*)GCHandle.ToIntPtr(_handle));
        EndShape();
    }

    private void ClipRectangle(float x0, float y0, float x1, float y1)
    {
        BeginShape();
        AddTransformedPoint(x0, y0, move: true);
        AddTransformedPoint(x1, y0, move: false);
        AddTransformedPoint(x1, y1, move: false);
        AddTransformedPoint(x0, y1, move: false);
        if (!_measuring)
            _area.Close();
        EndShape();
    }

    private void PopClip()
    {
        if (_clipDepth > 0)
            _clipDepth--;
    }

    // ---- Fills ----

    /// <summary>Records, while measuring, that the current clip is painted; true when painting proper should go on.</summary>
    private bool Painting()
    {
        if (!_measuring)
            return true;
        ClipBox box = CurrentBox;
        _bx0 = MathF.Min(_bx0, box.X0);
        _by0 = MathF.Min(_by0, box.Y0);
        _bx1 = MathF.Max(_bx1, box.X1);
        _by1 = MathF.Max(_by1, box.Y1);
        return false;
    }

    /// <summary>Draws a shader source-over within the current clip into the current layer.</summary>
    private void Fill(ref Shader shader)
    {
        ClipBox box = (_clipDepth == 0 ? new ClipBox(0, 0, _width, _height, unbounded: true) : _clipBoxes[_clipDepth]).Within(_width, _height);
        float[] layer = Layer(_layer);
        float[]? mask = _clipDepth > 0 ? _clips[_clipDepth] : null;
        int y0 = (int)MathF.Floor(box.Y0), y1 = (int)MathF.Ceiling(box.Y1);
        int x0 = (int)MathF.Floor(box.X0), x1 = (int)MathF.Ceiling(box.X1);
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int p = (y * _width) + x;
                float c = mask is null ? 1 : mask[p];
                if (c <= 0)
                    continue;
                if (!shader.Shade(this, x + 0.5f, y + 0.5f, out ColorF src))
                    continue;
                int i = p * 4;
                float k = 1 - (src.A * c);
                layer[i] = (src.R * c) + (layer[i] * k);
                layer[i + 1] = (src.G * c) + (layer[i + 1] * k);
                layer[i + 2] = (src.B * c) + (layer[i + 2] * k);
                layer[i + 3] = (src.A * c) + (layer[i + 3] * k);
            }
        }
    }

    private void FillColor(bool isForeground, uint color)
    {
        if (isForeground)
            _usesForeground = true;
        if (!Painting())
            return;
        var shader = new Shader { Kind = ShaderKind.Solid, Color = ColorF.From(color) };
        Fill(ref shader);
    }

    private bool ReadColorLine(HrColorLine* line)
    {
        uint count = 16;
        uint total = HarfRustApi.hr_color_line_get_color_stops(line, 0, &count, null);
        if (total == 0)
            return false;
        if (_stops.Length < total)
            _stops = new HrColorStop[Math.Max((int)total, _stops.Length * 2)];
        count = total;
        fixed (HrColorStop* stops = _stops)
            HarfRustApi.hr_color_line_get_color_stops(line, 0, &count, stops);
        _stopCount = (int)count;
        _extend = HarfRustApi.hr_color_line_get_extend(line);
        // Sorted by offset (stable: stops at one offset keep their order, a step).
        for (int i = 1; i < _stopCount; i++)
        {
            HrColorStop stop = _stops[i];
            int j = i - 1;
            while (j >= 0 && _stops[j].Offset > stop.Offset)
            {
                _stops[j + 1] = _stops[j];
                j--;
            }

            _stops[j + 1] = stop;
        }

        for (int i = 0; i < _stopCount; i++)
        {
            if (_stops[i].IsForeground != 0)
                _usesForeground = true;
        }

        return true;
    }

    /// <summary>The colour of the current colour line at <paramref name="t"/>, extended past its ends.</summary>
    private ColorF ColorAt(float t)
    {
        float first = _stops[0].Offset, last = _stops[_stopCount - 1].Offset;
        float span = last - first;
        if (span > 1e-6f)
        {
            float u = (t - first) / span;
            switch (_extend)
            {
                case HarfRustApi.HR_PAINT_EXTEND_REPEAT:
                    u -= MathF.Floor(u);
                    break;
                case HarfRustApi.HR_PAINT_EXTEND_REFLECT:
                    u = MathF.Abs(u - (2 * MathF.Floor(u / 2)));
                    if (u > 1)
                        u = 2 - u;
                    break;
                default:
                    u = Math.Clamp(u, 0, 1);
                    break;
            }

            t = first + (u * span);
        }

        // At the offset of several stops (a step), the last of them: the colour after the step.
        if (t < first)
            return ColorF.From(_stops[0].Color);
        for (int i = 1; i < _stopCount; i++)
        {
            if (t < _stops[i].Offset)
            {
                float a = _stops[i - 1].Offset, b = _stops[i].Offset;
                float f = b > a ? (t - a) / (b - a) : 1;
                return ColorF.Mix(_stops[i - 1].Color, _stops[i].Color, f);
            }
        }

        return ColorF.From(_stops[_stopCount - 1].Color);
    }

    private void LinearGradient(HrColorLine* line, float x0, float y0, float x1, float y1, float x2, float y2)
    {
        if (!ReadColorLine(line) || !Painting())
            return;
        // The third point rotates the gradient: project p1 onto the normal of p0p2 (the COLR version 1 geometry).
        float q1x = x1 - x0, q1y = y1 - y0, q2x = x2 - x0, q2y = y2 - y0;
        float s = (q2x * q2x) + (q2y * q2y);
        float ex = x1, ey = y1;
        if (s > 1e-6f)
        {
            float k = ((q2x * q1x) + (q2y * q1y)) / s;
            ex = x1 - (k * q2x);
            ey = y1 - (k * q2y);
        }

        float dx = ex - x0, dy = ey - y0, len = (dx * dx) + (dy * dy);
        var shader = new Shader
        {
            Kind = ShaderKind.Linear,
            Inverse = Current.Invert(),
            X0 = x0,
            Y0 = y0,
            Dx = len > 1e-12f ? dx / len : 0,
            Dy = len > 1e-12f ? dy / len : 0,
        };
        Fill(ref shader);
    }

    private void RadialGradient(HrColorLine* line, float x0, float y0, float r0, float x1, float y1, float r1)
    {
        if (!ReadColorLine(line) || !Painting())
            return;
        var shader = new Shader { Kind = ShaderKind.Radial, Inverse = Current.Invert(), X0 = x0, Y0 = y0, R0 = r0, X1 = x1, Y1 = y1, R1 = r1 };
        Fill(ref shader);
    }

    private void SweepGradient(HrColorLine* line, float cx, float cy, float start, float end)
    {
        if (!ReadColorLine(line) || !Painting())
            return;
        var shader = new Shader { Kind = ShaderKind.Sweep, Inverse = Current.Invert(), X0 = cx, Y0 = cy, R0 = start, R1 = end };
        Fill(ref shader);
    }

    private bool Image(nint blob, uint width, uint height, uint format, HrGlyphExtents* extents)
    {
        if (format is not (HarfRustApi.HR_PAINT_IMAGE_FORMAT_PNG or HarfRustApi.HR_PAINT_IMAGE_FORMAT_BGRA) || extents is null || width == 0 || height == 0)
            return false;
        // The image's box in font units, y up: from (x, y) its top-left, Width to the right and Height downwards (negative).
        float bx = extents->XBearing, by = extents->YBearing, bw = extents->Width, bh = extents->Height;
        var toPaint = new Affine(bw / width, 0, 0, bh / height, bx, by);
        Affine toCanvas = Current.Then(toPaint);
        if (_measuring)
        {
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            Span<float> us = [0, width];
            Span<float> vs = [0, height];
            foreach (float u in us)
            {
                foreach (float v in vs)
                {
                    toCanvas.Apply(u, v, out float px, out float py);
                    x0 = MathF.Min(x0, px);
                    x1 = MathF.Max(x1, px);
                    y0 = MathF.Min(y0, py);
                    y1 = MathF.Max(y1, py);
                }
            }

            ClipBox box = new ClipBox(x0, y0, x1, y1, unbounded: false);
            if (_clipDepth > 0)
                box = box.Intersect(_clipBoxes[_clipDepth]);
            _bx0 = MathF.Min(_bx0, box.X0);
            _by0 = MathF.Min(_by0, box.Y0);
            _bx1 = MathF.Max(_bx1, box.X1);
            _by1 = MathF.Max(_by1, box.Y1);
            return true;
        }

        uint length;
        byte* data = HarfRustApi.hr_blob_get_data(blob, &length);
        if (data == null || length == 0)
            return false;
        byte[] pixels;
        int w = (int)width, h = (int)height;
        if (format == HarfRustApi.HR_PAINT_IMAGE_FORMAT_PNG)
        {
            try
            {
                global::Fuju.Imaging.DecodedImage image = _png.Decode(new ReadOnlySpan<byte>(data, (int)length), default, CancellationToken.None);
                pixels = image.Frames[0].Pixels;
                w = image.Width;
                h = image.Height;
                toPaint = new Affine(bw / w, 0, 0, bh / h, bx, by);
                toCanvas = Current.Then(toPaint);
            }
            catch (global::Fuju.Imaging.ImageDecodeException)
            {
                return false;
            }
        }
        else
        {
            // Premultiplied BGRA rows, as sbix's 'BGRA' strikes hold.
            if (length < (uint)(w * h * 4))
                return false;
            if (_bgra.Length < w * h * 4)
                _bgra = new byte[w * h * 4];
            pixels = _bgra;
            for (int i = 0; i < w * h * 4; i += 4)
            {
                pixels[i] = data[i + 2];
                pixels[i + 1] = data[i + 1];
                pixels[i + 2] = data[i];
                pixels[i + 3] = data[i + 3];
            }
        }

        var shader = new Shader { Kind = ShaderKind.Image, Inverse = toCanvas.Invert(), Pixels = pixels, ImageWidth = w, ImageHeight = h };
        // An axis-aligned image drawn smaller than it is gets an area filter: each pixel averages its whole footprint.
        shader.AreaFilter = MathF.Abs(toCanvas.B) < 1e-6f && MathF.Abs(toCanvas.C) < 1e-6f && (MathF.Abs(toCanvas.A) < 1 || MathF.Abs(toCanvas.D) < 1);
        Fill(ref shader);
        return true;
    }

    // ---- Groups ----

    private void PushGroup()
    {
        if (_measuring)
            return;
        _layer++;
        Layer(_layer).AsSpan(0, _width * _height * 4).Clear();
    }

    private void PopGroup(uint mode)
    {
        if (_measuring || _layer == 0)
            return;
        float[] source = Layer(_layer);
        _layer--;
        float[] target = Layer(_layer);
        float[]? mask = _clipDepth > 0 ? _clips[_clipDepth] : null;
        ClipBox box = (_clipDepth == 0 ? new ClipBox(0, 0, _width, _height, unbounded: true) : _clipBoxes[_clipDepth]).Within(_width, _height);
        int y0 = (int)MathF.Floor(box.Y0), y1 = (int)MathF.Ceiling(box.Y1);
        int x0 = (int)MathF.Floor(box.X0), x1 = (int)MathF.Ceiling(box.X1);
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int p = (y * _width) + x;
                float c = mask is null ? 1 : mask[p];
                if (c <= 0)
                    continue;
                int i = p * 4;
                var s = new ColorF(source[i], source[i + 1], source[i + 2], source[i + 3]);
                var d = new ColorF(target[i], target[i + 1], target[i + 2], target[i + 3]);
                ColorF r = Compositing.Composite(mode, s, d);
                if (c < 1)
                    r = ColorF.Lerp(d, r, c);
                target[i] = r.R;
                target[i + 1] = r.G;
                target[i + 2] = r.B;
                target[i + 3] = r.A;
            }
        }
    }

    // ---- Callbacks ----

    private static nint CreatePaintFuncs()
    {
        nint f = HarfRustApi.hr_paint_funcs_create();
        HarfRustApi.hr_paint_funcs_set_push_transform_func(f, &OnPushTransform, null, 0);
        HarfRustApi.hr_paint_funcs_set_pop_transform_func(f, &OnPopTransform, null, 0);
        HarfRustApi.hr_paint_funcs_set_push_clip_glyph_func(f, &OnPushClipGlyph, null, 0);
        HarfRustApi.hr_paint_funcs_set_push_clip_rectangle_func(f, &OnPushClipRectangle, null, 0);
        HarfRustApi.hr_paint_funcs_set_push_clip_path_start_func(f, &OnPushClipPathStart, null, 0);
        HarfRustApi.hr_paint_funcs_set_push_clip_path_end_func(f, &OnPushClipPathEnd, null, 0);
        HarfRustApi.hr_paint_funcs_set_pop_clip_func(f, &OnPopClip, null, 0);
        HarfRustApi.hr_paint_funcs_set_color_func(f, &OnColor, null, 0);
        HarfRustApi.hr_paint_funcs_set_fill_glyph_func(f, &OnFillGlyph, null, 0);
        HarfRustApi.hr_paint_funcs_set_image_func(f, &OnImage, null, 0);
        HarfRustApi.hr_paint_funcs_set_linear_gradient_func(f, &OnLinearGradient, null, 0);
        HarfRustApi.hr_paint_funcs_set_radial_gradient_func(f, &OnRadialGradient, null, 0);
        HarfRustApi.hr_paint_funcs_set_sweep_gradient_func(f, &OnSweepGradient, null, 0);
        HarfRustApi.hr_paint_funcs_set_push_group_func(f, &OnPushGroup, null, 0);
        HarfRustApi.hr_paint_funcs_set_push_group_for_func(f, &OnPushGroupFor, null, 0);
        HarfRustApi.hr_paint_funcs_set_pop_group_func(f, &OnPopGroup, null, 0);
        HarfRustApi.hr_paint_funcs_make_immutable(f);
        return f;
    }

    private static nint CreateDrawFuncs()
    {
        nint funcs = HarfRustApi.hr_draw_funcs_create();
        HarfRustApi.hr_draw_funcs_set_move_to_func(funcs, &OnMoveTo, null, 0);
        HarfRustApi.hr_draw_funcs_set_line_to_func(funcs, &OnLineTo, null, 0);
        HarfRustApi.hr_draw_funcs_set_quadratic_to_func(funcs, &OnQuadTo, null, 0);
        HarfRustApi.hr_draw_funcs_set_cubic_to_func(funcs, &OnCubicTo, null, 0);
        HarfRustApi.hr_draw_funcs_set_close_path_func(funcs, &OnClosePath, null, 0);
        HarfRustApi.hr_draw_funcs_make_immutable(funcs);
        return funcs;
    }

    [UnmanagedCallersOnly]
    private static void OnPushTransform(nint funcs, void* data, float xx, float yx, float xy, float yy, float dx, float dy, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            int depth = p._transformDepth + 1;
            if (depth >= p._transforms.Length)
                Array.Resize(ref p._transforms, depth * 2);
            p._transforms[depth] = p._transforms[depth - 1].Then(new Affine(xx, yx, xy, yy, dx, dy));
            p._transformDepth = depth;
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPopTransform(nint funcs, void* data, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            if (p._transformDepth > 0)
                p._transformDepth--;
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPushClipGlyph(nint funcs, void* data, uint glyph, nint font, void* user)
    {
        try
        {
            From(data).ClipGlyph(glyph, font);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPushClipRectangle(nint funcs, void* data, float x0, float y0, float x1, float y1, void* user)
    {
        try
        {
            From(data).ClipRectangle(x0, y0, x1, y1);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static nint OnPushClipPathStart(nint funcs, void* data, void** drawData, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            p.BeginShape();
            *drawData = data;
            return p._drawFuncs;
        }
        catch (Exception e)
        {
            Fail(data, e);
            *drawData = data;
            return From(data)._drawFuncs;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPushClipPathEnd(nint funcs, void* data, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            p.EndShape();
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPopClip(nint funcs, void* data, void* user)
    {
        try
        {
            From(data).PopClip();
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnColor(nint funcs, void* data, int isForeground, uint color, void* user)
    {
        try
        {
            From(data).FillColor(isForeground != 0, color);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFillGlyph(nint funcs, void* data, uint glyph, nint font, int isForeground, uint color, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            p.ClipGlyph(glyph, font);
            p.FillColor(isForeground != 0, color);
            p.PopClip();
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static int OnImage(nint funcs, void* data, nint blob, uint width, uint height, uint format, float slant, HrGlyphExtents* extents, void* user)
    {
        try
        {
            return From(data).Image(blob, width, height, format, extents) ? 1 : 0;
        }
        catch (Exception e)
        {
            Fail(data, e);
            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnLinearGradient(nint funcs, void* data, HrColorLine* line, float x0, float y0, float x1, float y1, float x2, float y2, void* user)
    {
        try
        {
            From(data).LinearGradient(line, x0, y0, x1, y1, x2, y2);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnRadialGradient(nint funcs, void* data, HrColorLine* line, float x0, float y0, float r0, float x1, float y1, float r1, void* user)
    {
        try
        {
            From(data).RadialGradient(line, x0, y0, r0, x1, y1, r1);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnSweepGradient(nint funcs, void* data, HrColorLine* line, float cx, float cy, float start, float end, void* user)
    {
        try
        {
            From(data).SweepGradient(line, cx, cy, start, end);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPushGroup(nint funcs, void* data, void* user)
    {
        try
        {
            From(data).PushGroup();
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPushGroupFor(nint funcs, void* data, uint mode, void* user)
    {
        try
        {
            From(data).PushGroup();
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnPopGroup(nint funcs, void* data, uint mode, void* user)
    {
        try
        {
            From(data).PopGroup(mode);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnMoveTo(nint funcs, void* data, void* state, float x, float y, void* user)
    {
        try
        {
            From(data).AddTransformedPoint(x, y, move: true);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnLineTo(nint funcs, void* data, void* state, float x, float y, void* user)
    {
        try
        {
            From(data).AddTransformedPoint(x, y, move: false);
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnQuadTo(nint funcs, void* data, void* state, float cx, float cy, float x, float y, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            p.Current.Apply(cx, cy, out float dcx, out float dcy);
            p.Current.Apply(x, y, out float dx, out float dy);
            if (p._measuring)
            {
                p.ShapePoint(dcx, dcy);
                p.ShapePoint(dx, dy);
            }
            else
            {
                p._area.QuadTo(dcx, dcy, dx, dy);
            }
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnCubicTo(nint funcs, void* data, void* state, float c1x, float c1y, float c2x, float c2y, float x, float y, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            p.Current.Apply(c1x, c1y, out float a, out float b);
            p.Current.Apply(c2x, c2y, out float c, out float d);
            p.Current.Apply(x, y, out float e, out float f);
            if (p._measuring)
            {
                p.ShapePoint(a, b);
                p.ShapePoint(c, d);
                p.ShapePoint(e, f);
            }
            else
            {
                p._area.CubicTo(a, b, c, d, e, f);
            }
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    [UnmanagedCallersOnly]
    private static void OnClosePath(nint funcs, void* data, void* state, void* user)
    {
        try
        {
            ColorGlyphPainter p = From(data);
            if (!p._measuring)
                p._area.Close();
        }
        catch (Exception e)
        {
            Fail(data, e);
        }
    }

    // ---- Types ----

    /// <summary>An affine map: <c>(A x + C y + E, B x + D y + F)</c>.</summary>
    private readonly struct Affine(float a, float b, float c, float d, float e, float f)
    {
        public float A { get; init; } = a;

        public float B { get; init; } = b;

        public float C { get; init; } = c;

        public float D { get; init; } = d;

        public float E { get; init; } = e;

        public float F { get; init; } = f;

        public void Apply(float x, float y, out float rx, out float ry)
        {
            rx = (A * x) + (C * y) + E;
            ry = (B * x) + (D * y) + F;
        }

        /// <summary>This map after <paramref name="t"/>: <c>this(t(p))</c>.</summary>
        public Affine Then(in Affine t) => new(
            (A * t.A) + (C * t.B), (B * t.A) + (D * t.B),
            (A * t.C) + (C * t.D), (B * t.C) + (D * t.D),
            (A * t.E) + (C * t.F) + E, (B * t.E) + (D * t.F) + F);

        public Affine Invert()
        {
            float det = (A * D) - (B * C);
            if (MathF.Abs(det) < 1e-12f)
                return new Affine(0, 0, 0, 0, float.NaN, float.NaN);
            float i = 1 / det;
            return new Affine(D * i, -B * i, -C * i, A * i, ((C * F) - (D * E)) * i, ((B * E) - (A * F)) * i);
        }
    }

    /// <summary>A box in canvas (or, while measuring, device) pixels.</summary>
    private readonly struct ClipBox(float x0, float y0, float x1, float y1, bool unbounded)
    {
        public float X0 { get; } = x0;

        public float Y0 { get; } = y0;

        public float X1 { get; } = x1;

        public float Y1 { get; } = y1;

        public bool Unbounded { get; } = unbounded;

        public ClipBox Intersect(in ClipBox other) => other.Unbounded ? this
            : new(MathF.Max(X0, other.X0), MathF.Max(Y0, other.Y0), MathF.Min(X1, other.X1), MathF.Min(Y1, other.Y1), false);

        public ClipBox Within(int width, int height) =>
            new(Math.Clamp(X0, 0, width), Math.Clamp(Y0, 0, height), Math.Clamp(X1, 0, width), Math.Clamp(Y1, 0, height), Unbounded);
    }

    private enum ShaderKind : byte
    {
        Solid,
        Linear,
        Radial,
        Sweep,
        Image,
    }

    /// <summary>What a fill paints at each pixel.</summary>
    private struct Shader
    {
        public ShaderKind Kind;
        public ColorF Color;
        public Affine Inverse; // canvas pixels to paint space (for images, to image pixels)
        public float X0, Y0, Dx, Dy, R0, X1, Y1, R1;
        public byte[]? Pixels;
        public int ImageWidth, ImageHeight;
        public bool AreaFilter;

        public readonly bool Shade(ColorGlyphPainter painter, float px, float py, out ColorF color)
        {
            if (Kind == ShaderKind.Solid)
            {
                color = Color;
                return true;
            }

            Inverse.Apply(px, py, out float x, out float y);
            switch (Kind)
            {
                case ShaderKind.Linear:
                    color = painter.ColorAt(((x - X0) * Dx) + ((y - Y0) * Dy));
                    return true;
                case ShaderKind.Radial:
                    return Radial(painter, x, y, out color);
                case ShaderKind.Sweep:
                {
                    // HarfRust gives the angles as 360 degrees less the COLR table's, in radians, so that they run
                    // the same way as this angle in paint space; the colour line goes from the start to the end angle.
                    float angle = MathF.Atan2(y - Y0, x - X0);
                    if (angle < 0)
                        angle += 2 * MathF.PI;
                    float span = R1 - R0;
                    // Coincident angles: the first colour before the start, the last after it (in the table's direction).
                    color = painter.ColorAt(MathF.Abs(span) < 1e-6f ? (angle <= R0 ? 1 : 0) : (angle - R0) / span);
                    return true;
                }

                default:
                    color = AreaFilter ? SampleArea(px, py) : SampleBilinear(x, y);
                    return color.A > 0;
            }
        }

        /// <summary>The two-point conical gradient: the largest t whose circle passes through the point with a radius of at least zero.</summary>
        private readonly bool Radial(ColorGlyphPainter painter, float x, float y, out ColorF color)
        {
            float cdx = X1 - X0, cdy = Y1 - Y0, dr = R1 - R0;
            float pdx = x - X0, pdy = y - Y0;
            float a = (cdx * cdx) + (cdy * cdy) - (dr * dr);
            float b = (pdx * cdx) + (pdy * cdy) + (R0 * dr);
            float c = (pdx * pdx) + (pdy * pdy) - (R0 * R0);
            float t;
            if (MathF.Abs(a) < 1e-6f)
            {
                if (MathF.Abs(b) < 1e-9f)
                {
                    color = default;
                    return false;
                }

                t = c / (2 * b);
                if (R0 + (t * dr) < 0)
                {
                    color = default;
                    return false;
                }
            }
            else
            {
                float disc = (b * b) - (a * c);
                if (disc < 0)
                {
                    color = default;
                    return false;
                }

                float root = MathF.Sqrt(disc);
                float t1 = (b + root) / a, t2 = (b - root) / a;
                float hi = MathF.Max(t1, t2), lo = MathF.Min(t1, t2);
                if (R0 + (hi * dr) >= 0)
                    t = hi;
                else if (R0 + (lo * dr) >= 0)
                    t = lo;
                else
                {
                    color = default;
                    return false;
                }
            }

            color = painter.ColorAt(t);
            return true;
        }

        private readonly ColorF Texel(int u, int v)
        {
            u = Math.Clamp(u, 0, ImageWidth - 1);
            v = Math.Clamp(v, 0, ImageHeight - 1);
            int i = ((v * ImageWidth) + u) * 4;
            byte[] p = Pixels!;
            const float k = 1 / 255f;
            return new ColorF(p[i] * k, p[i + 1] * k, p[i + 2] * k, p[i + 3] * k);
        }

        private readonly ColorF SampleBilinear(float u, float v)
        {
            if (u < -0.5f || v < -0.5f || u > ImageWidth + 0.5f || v > ImageHeight + 0.5f)
                return default;
            float fu = u - 0.5f, fv = v - 0.5f;
            int u0 = (int)MathF.Floor(fu), v0 = (int)MathF.Floor(fv);
            float tu = fu - u0, tv = fv - v0;
            ColorF top = ColorF.Lerp(Edge(u0, v0), Edge(u0 + 1, v0), tu);
            ColorF bottom = ColorF.Lerp(Edge(u0, v0 + 1), Edge(u0 + 1, v0 + 1), tu);
            return ColorF.Lerp(top, bottom, tv);
        }

        /// <summary>A texel, transparent outside the image, so that its edge is anti-aliased.</summary>
        private readonly ColorF Edge(int u, int v) =>
            u < 0 || v < 0 || u >= ImageWidth || v >= ImageHeight ? default : Texel(u, v);

        /// <summary>The average of the image over the footprint of the canvas pixel around (<paramref name="px"/>, <paramref name="py"/>).</summary>
        private readonly ColorF SampleArea(float px, float py)
        {
            Inverse.Apply(px - 0.5f, py - 0.5f, out float ua, out float va);
            Inverse.Apply(px + 0.5f, py + 0.5f, out float ub, out float vb);
            float u0 = MathF.Max(MathF.Min(ua, ub), 0), u1 = MathF.Min(MathF.Max(ua, ub), ImageWidth);
            float v0 = MathF.Max(MathF.Min(va, vb), 0), v1 = MathF.Min(MathF.Max(va, vb), ImageHeight);
            float footprint = MathF.Abs((ub - ua) * (vb - va));
            if (u1 <= u0 || v1 <= v0 || footprint <= 0)
                return default;
            float r = 0, g = 0, b = 0, a = 0;
            for (int v = (int)v0; v < v1; v++)
            {
                float wv = MathF.Min(v + 1, v1) - MathF.Max(v, v0);
                for (int u = (int)u0; u < u1; u++)
                {
                    float w = wv * (MathF.Min(u + 1, u1) - MathF.Max(u, u0));
                    ColorF t = Texel(u, v);
                    r += t.R * w;
                    g += t.G * w;
                    b += t.B * w;
                    a += t.A * w;
                }
            }

            float k = 1 / footprint;
            return new ColorF(r * k, g * k, b * k, a * k);
        }
    }
}

/// <summary>A premultiplied colour of floats from 0 to 1.</summary>
internal readonly struct ColorF(float r, float g, float b, float a)
{
    public float R { get; } = r;

    public float G { get; } = g;

    public float B { get; } = b;

    public float A { get; } = a;

    /// <summary>From an <c>hr_color_t</c> (blue, green, red, alpha from the most significant byte; straight alpha).</summary>
    public static ColorF From(uint color)
    {
        const float k = 1 / 255f;
        float a = (color & 0xFF) * k;
        return new ColorF(((color >> 8) & 0xFF) * k * a, ((color >> 16) & 0xFF) * k * a, (color >> 24) * k * a, a);
    }

    /// <summary>
    /// Two <c>hr_color_t</c> mixed in straight alpha and premultiplied, as cairo (pixman) and Skia interpolate gradient
    /// stops: a stop fading to transparent black darkens on the way, as it does in browsers.
    /// </summary>
    public static ColorF Mix(uint x, uint y, float t)
    {
        const float k = 1 / 255f;
        float a = (((x & 0xFF) * (1 - t)) + ((y & 0xFF) * t)) * k;
        float r = ((((x >> 8) & 0xFF) * (1 - t)) + (((y >> 8) & 0xFF) * t)) * k;
        float g = ((((x >> 16) & 0xFF) * (1 - t)) + (((y >> 16) & 0xFF) * t)) * k;
        float b = (((x >> 24) * (1 - t)) + ((y >> 24) * t)) * k;
        return new ColorF(r * a, g * a, b * a, a);
    }

    public static ColorF Lerp(in ColorF x, in ColorF y, float t) =>
        new(x.R + ((y.R - x.R) * t), x.G + ((y.G - x.G) * t), x.B + ((y.B - x.B) * t), x.A + ((y.A - x.A) * t));
}
