using Fuju.Graphics;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.NativeWeb.Interop;
using Tryanks.Fuju.NativeWeb.TextFields;
using Tryanks.Fuju.NativeWeb.Typography;

namespace Tryanks.Fuju.NativeWeb.Presentation;

/// <summary>
/// Semantic paint sink that maintains the retained node skeleton in C# and streams one binary frame buffer per
/// painted frame to the browser DOM reconciler (or an injected receiver in unit tests).
/// </summary>
internal sealed unsafe class DomPaintSink : IPaintSink
{
    internal delegate void FrameSubmitter(ReadOnlySpan<byte> ops, ReadOnlySpan<char> strings);

    private readonly int _surfaceId;
    private readonly ITextSystem? _textSystem;
    private readonly FrameSubmitter? _submitter;
    private readonly FrameWriter _writer = new();
    private readonly Dictionary<Node, NodeRecord> _nodes = [];
    private readonly Stack<int> _freeIds = new();
    private readonly Stack<NodeRecord> _recordPool = new();
    private readonly NodeRecord _rootRecord = new();
    private readonly HashSet<int> _definedPaths = [];
    private readonly Dictionary<Bitmap, BitmapSlot> _bitmaps = [];
    private readonly Stack<int> _freeBitmapIds = new();
    private readonly List<Bitmap> _releaseScratch = [];
    private NodeRecord[] _stack = new NodeRecord[32];
    private int _stackDepth;
    private int _nextId = 1;
    private int _nextBitmapId = 1;
    private int _frameEpoch;
    private float _frameScale = 1f;
    private bool _frameIsFull;

    public DomPaintSink(int surfaceId, ITextSystem? textSystem = null)
        : this(surfaceId, textSystem, null)
    {
    }

    internal DomPaintSink(int surfaceId, ITextSystem? textSystem, FrameSubmitter? submitter)
    {
        _surfaceId = surfaceId;
        _textSystem = textSystem;
        _submitter = submitter;
    }

    public int MaxImageSize => 8192;

    public bool SupportsEffect(EffectShader shader) => false;

    public void BeginFrame(in PaintFrame frame)
    {
        _writer.Reset();
        _frameScale = frame.Scale > 0f ? frame.Scale : 1f;
        _frameIsFull = frame.IsFull;
        _frameEpoch++;
        if (_frameEpoch == 0)
            _frameEpoch = 1;
        _stackDepth = 0;
        _rootRecord.NextChildren.Clear();
        PushRecord(_rootRecord);

        if (frame.IsFull)
        {
            ClearSkeleton();
            foreach (BitmapSlot slot in _bitmaps.Values)
                slot.RefCount = 0;
            _definedPaths.Clear();
            _writer.WriteOp(FrameOp.Reset);
        }

        _writer.WriteOp(FrameOp.FrameClear);
        _writer.WriteColor(frame.Clear);
    }

    public void EndFrame()
    {
        if (_stackDepth > 0)
        {
            PopAndPruneChildren(_rootRecord);
            _stackDepth = 0;
        }

        if (_frameIsFull && _bitmaps.Count > 0)
        {
            _releaseScratch.Clear();
            foreach (KeyValuePair<Bitmap, BitmapSlot> pair in _bitmaps)
            {
                if (pair.Value.RefCount <= 0 || pair.Key.IsDisposed)
                    _releaseScratch.Add(pair.Key);
            }
            for (int i = 0; i < _releaseScratch.Count; i++)
            {
                Bitmap bmp = _releaseScratch[i];
                if (_bitmaps.Remove(bmp, out BitmapSlot? dropped))
                {
                    _freeBitmapIds.Push(dropped.Id);
                    _writer.WriteOp(FrameOp.ReleaseBitmap);
                    _writer.WriteInt32(dropped.Id);
                }
            }
            _releaseScratch.Clear();
        }
        _frameIsFull = false;

        if (_submitter is not null)
        {
            _submitter(_writer.Ops, _writer.Strings);
            return;
        }

        fixed (byte* opsPtr = _writer.Ops)
        fixed (char* stringsPtr = _writer.Strings)
        {
            Browser.fuju_nativeweb_apply_frame(
                _surfaceId,
                opsPtr,
                _writer.OpLength,
                stringsPtr,
                _writer.StringLength);
        }
    }

    public void BeginNode(Node node, Point origin, Size size)
    {
        if (!_nodes.TryGetValue(node, out NodeRecord? record))
        {
            record = RentRecord();
            record.Node = node;
            record.Id = _freeIds.Count > 0 ? _freeIds.Pop() : _nextId++;
            _nodes.Add(node, record);
        }

        NodeRecord parent = _stack[_stackDepth - 1];
        record.Parent = parent;
        record.Origin = origin;
        record.VisitedEpoch = _frameEpoch;
        record.NextChildren.Clear();
        record.NextBitmaps?.Clear();
        record.PlacedFields?.Clear();
        parent.NextChildren.Add(record);
        PushRecord(record);

        _writer.WriteOp(FrameOp.BeginNode);
        _writer.WriteInt32(record.Id);
        _writer.WriteSingle(origin.X);
        _writer.WriteSingle(origin.Y);
        _writer.WriteSingle(size.Width);
        _writer.WriteSingle(size.Height);
        _writer.WriteStringRef(node.TestIdentifier);
    }

    public void EndNode()
    {
        NodeRecord record = _stack[--_stackDepth];
        ReleaseBitmaps(record.PrevBitmaps);
        List<BitmapSlot>? prevBitmaps = record.PrevBitmaps;
        record.PrevBitmaps = record.NextBitmaps;
        record.NextBitmaps = prevBitmaps;
        PopAndPruneChildren(record);
        _writer.WriteOp(FrameOp.EndNode);
    }

    public bool RetainNode(Node node, Point origin)
    {
        if (!_nodes.TryGetValue(node, out NodeRecord? record))
            return false;

        NodeRecord parent = _stack[_stackDepth - 1];
        record.Parent = parent;
        record.Origin = origin;
        record.VisitedEpoch = _frameEpoch;
        parent.NextChildren.Add(record);

        _writer.WriteOp(FrameOp.RetainNode);
        _writer.WriteInt32(record.Id);
        _writer.WriteSingle(origin.X);
        _writer.WriteSingle(origin.Y);
        return true;
    }

    public void FillQuad(Rect bounds, Color background, Color borderColor, Edges borderWidths, CornerRadii cornerRadii)
    {
        bool hasBg = background.A > 0f;
        bool hasBorder = borderColor.A > 0f &&
            (borderWidths.Left > 0f || borderWidths.Top > 0f || borderWidths.Right > 0f || borderWidths.Bottom > 0f);
        if (!hasBg && !hasBorder)
            return;

        _writer.WriteOp(FrameOp.FillQuad);
        _writer.WriteRect(bounds);
        _writer.WriteColor(background);
        _writer.WriteColor(borderColor);
        _writer.WriteEdges(borderWidths);
        _writer.WriteCornerRadii(cornerRadii);
    }

    public void DrawShadow(Rect bounds, CornerRadii cornerRadii, in BoxShadow shadow)
    {
        if (shadow.Color.A <= 0f)
            return;

        _writer.WriteOp(FrameOp.DrawShadow);
        _writer.WriteRect(bounds);
        _writer.WriteCornerRadii(cornerRadii);
        _writer.WriteSingle(shadow.OffsetX);
        _writer.WriteSingle(shadow.OffsetY);
        _writer.WriteSingle(shadow.Blur);
        _writer.WriteSingle(shadow.Spread);
        _writer.WriteColor(shadow.Color);
        _writer.WriteByte(shadow.Inset ? (byte)1 : (byte)0);
    }

    public void DrawUnderline(Rect bounds, Color color, bool wavy)
    {
        if (color.A <= 0f || bounds.Width <= 0f || bounds.Height <= 0f)
            return;

        _writer.WriteOp(FrameOp.DrawUnderline);
        _writer.WriteRect(bounds);
        _writer.WriteColor(color);
        _writer.WriteByte(wavy ? (byte)1 : (byte)0);
    }

    public void DrawGlyphs(in PaintGlyphRun run)
    {
        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        if (glyphs.IsEmpty || run.Color.A <= 0f || run.Opacity <= 0f)
            return;

        if (run.Text.IsEmpty)
        {
            DrawRasterizedGlyphRun(in run);
            return;
        }

        NativeWebTextSystem? nwts = _textSystem as NativeWebTextSystem;
        ReadOnlySpan<char> text = run.Text;
        int count = glyphs.Length;
        bool rtl = run.IsRightToLeft;
        bool isSingleUnbroken = false;

        // First count whether the entire run forms a single clean segment (so we can forward run.Advance verbatim).
        int index = 0;
        while (index < count && ShouldSkipGlyph(in glyphs[index], run.DrawsColorGlyphs, nwts))
            index++;
        if (index >= count)
            return;

        while (index < count)
        {
            int segStart = index;
            FontId segFont = glyphs[segStart].Font;
            float segY = glyphs[segStart].Y;
            float prevX = glyphs[segStart].X;
            float prevAdv = nwts is not null ? nwts.GlyphAdvance(segFont, glyphs[segStart].Glyph, run.FontSize) : 0f;
            int prevCluster = glyphs[segStart].Cluster;
            index++;

            while (index < count)
            {
                ref readonly ShapedGlyph g = ref glyphs[index];
                if (ShouldSkipGlyph(in g, run.DrawsColorGlyphs, nwts))
                    break;
                if (g.Font != segFont)
                    break;
                if (g.Cluster != prevCluster)
                {
                    if (MathF.Abs(g.Y - segY) > 0.05f)
                        break;
                    if (nwts is not null && (g.X - (prevX + prevAdv)) > 0.5f)
                        break;
                }

                prevX = g.X;
                prevAdv = nwts is not null ? nwts.GlyphAdvance(segFont, g.Glyph, run.FontSize) : 0f;
                prevCluster = g.Cluster;
                index++;
            }

            int segEnd = index;
            int tStart;
            int tEnd;
            if (!rtl)
            {
                tStart = glyphs[segStart].Cluster - run.TextStart;
                tEnd = segEnd < count ? glyphs[segEnd].Cluster - run.TextStart : text.Length;
            }
            else
            {
                tStart = glyphs[segEnd - 1].Cluster - run.TextStart;
                tEnd = segStart > 0 ? glyphs[segStart - 1].Cluster - run.TextStart : text.Length;
            }

            tStart = Math.Clamp(tStart, 0, text.Length);
            tEnd = Math.Clamp(tEnd, tStart, text.Length);
            ReadOnlySpan<char> slice = text[tStart..tEnd];

            if (slice.Length > 0)
            {
                isSingleUnbroken = segStart == 0 && segEnd == count;
                float expectedAdvance;
                if (isSingleUnbroken && float.IsFinite(run.Advance))
                {
                    expectedAdvance = run.Advance;
                }
                else if (nwts is not null)
                {
                    expectedAdvance = 0f;
                    for (int k = segStart; k < segEnd; k++)
                        expectedAdvance += nwts.GlyphAdvance(segFont, glyphs[k].Glyph, run.FontSize);
                }
                else
                {
                    expectedAdvance = float.NaN;
                }

                DomFontDescriptor desc = nwts is not null && nwts.TryDescribeForDom(segFont, out DomFontDescriptor resolved)
                    ? resolved
                    : new DomFontDescriptor("sans-serif", 400, false, false, false, false, null);

                byte flags = 0;
                if (rtl)
                    flags |= 1;
                if (desc.Italic)
                    flags |= 2;
                if (desc.SyntheticBold)
                    flags |= 4;
                if (desc.SyntheticItalic)
                    flags |= 8;

                _writer.WriteOp(FrameOp.DrawGlyphSpan);
                _writer.WriteSingle(run.BaselineOrigin.X + glyphs[segStart].X);
                _writer.WriteSingle(run.BaselineOrigin.Y + segY);
                _writer.WriteSingle(run.FontSize);
                _writer.WriteSingle(expectedAdvance);
                _writer.WriteColor(run.Color, run.Opacity);
                _writer.WriteByte(flags);
                _writer.WriteInt32(desc.Weight);
                _writer.WriteStringRef(desc.CssFamily);
                _writer.WriteStringRef(desc.Language);
                _writer.WriteStringRef(slice);
            }

            while (index < count && ShouldSkipGlyph(in glyphs[index], run.DrawsColorGlyphs, nwts))
                index++;
        }
    }

    private static bool ShouldSkipGlyph(in ShapedGlyph glyph, bool drawsColorGlyphs, NativeWebTextSystem? nwts) =>
        !drawsColorGlyphs && nwts is not null && nwts.IsColorGlyph(glyph.Font, glyph.Glyph);

    private void DrawRasterizedGlyphRun(in PaintGlyphRun run)
    {
        if (_textSystem is null)
            return;

        float scale = _frameScale;
        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        Color fgColor = new(run.Color.R, run.Color.G, run.Color.B, run.Color.A * run.Opacity);

        Span<int> glyphOriginX = glyphs.Length <= 64 ? stackalloc int[glyphs.Length] : new int[glyphs.Length];
        Span<int> glyphOriginY = glyphs.Length <= 64 ? stackalloc int[glyphs.Length] : new int[glyphs.Length];
        var masks = new GlyphBitmap[glyphs.Length];
        var colors = new ColorGlyphBitmap[glyphs.Length];

        for (int i = 0; i < glyphs.Length; i++)
        {
            ref readonly ShapedGlyph g = ref glyphs[i];
            int gx = (int)MathF.Round((run.BaselineOrigin.X + g.X) * scale);
            int gy = (int)MathF.Round((run.BaselineOrigin.Y + g.Y) * scale);
            glyphOriginX[i] = gx;
            glyphOriginY[i] = gy;

            GlyphBitmap mask = _textSystem.RasterizeGlyph(g.Font, g.Glyph, run.FontSize, scale, 0f);
            if (mask.IsColor)
            {
                if (!run.DrawsColorGlyphs)
                    continue;
                ColorGlyphBitmap colorBmp = _textSystem.RasterizeColorGlyph(g.Font, g.Glyph, run.FontSize, scale, 0f, fgColor);
                colors[i] = colorBmp;
                if (colorBmp.Width > 0 && colorBmp.Height > 0)
                {
                    minX = Math.Min(minX, gx + colorBmp.Left);
                    minY = Math.Min(minY, gy + colorBmp.Top);
                    maxX = Math.Max(maxX, gx + colorBmp.Left + colorBmp.Width);
                    maxY = Math.Max(maxY, gy + colorBmp.Top + colorBmp.Height);
                }
            }
            else if (mask.Width > 0 && mask.Height > 0)
            {
                masks[i] = mask;
                minX = Math.Min(minX, gx + mask.Left);
                minY = Math.Min(minY, gy + mask.Top);
                maxX = Math.Max(maxX, gx + mask.Left + mask.Width);
                maxY = Math.Max(maxY, gy + mask.Top + mask.Height);
            }
        }

        if (minX >= maxX || minY >= maxY)
            return;

        int width = maxX - minX;
        int height = maxY - minY;
        byte[] rgba = new byte[width * height * 4];
        byte fgR = ToByte(fgColor.R), fgG = ToByte(fgColor.G), fgB = ToByte(fgColor.B), fgA = ToByte(fgColor.A);

        for (int i = 0; i < glyphs.Length; i++)
        {
            GlyphBitmap mask = masks[i];
            if (mask.Width > 0 && mask.Height > 0)
            {
                int ox = glyphOriginX[i] + mask.Left - minX;
                int oy = glyphOriginY[i] + mask.Top - minY;
                for (int row = 0; row < mask.Height; row++)
                {
                    int srcRow = row * mask.Width;
                    int dstRow = (oy + row) * width;
                    for (int col = 0; col < mask.Width; col++)
                    {
                        byte cov = mask.Coverage[srcRow + col];
                        if (cov == 0)
                            continue;
                        int srcA = (cov * fgA + 127) / 255;
                        int srcR = (fgR * srcA + 127) / 255;
                        int srcG = (fgG * srcA + 127) / 255;
                        int srcB = (fgB * srcA + 127) / 255;
                        BlendPremul(rgba, (dstRow + ox + col) * 4, srcR, srcG, srcB, srcA);
                    }
                }
            }

            ColorGlyphBitmap colBmp = colors[i];
            if (colBmp.Pixels is { } colPixels && colBmp.Width > 0 && colBmp.Height > 0)
            {
                int ox = glyphOriginX[i] + colBmp.Left - minX;
                int oy = glyphOriginY[i] + colBmp.Top - minY;
                for (int row = 0; row < colBmp.Height; row++)
                {
                    int srcRow = row * colBmp.Width * 4;
                    int dstRow = (oy + row) * width;
                    for (int col = 0; col < colBmp.Width; col++)
                    {
                        int sIdx = srcRow + col * 4;
                        BlendPremul(rgba, (dstRow + ox + col) * 4, colPixels[sIdx], colPixels[sIdx + 1], colPixels[sIdx + 2], colPixels[sIdx + 3]);
                    }
                }
            }
        }

        // Unpremultiply for HTML 2D Canvas ImageData.
        for (int idx = 0; idx < rgba.Length; idx += 4)
        {
            byte a = rgba[idx + 3];
            if (a > 0 && a < 255)
            {
                rgba[idx] = (byte)Math.Min(255, (rgba[idx] * 255 + (a >> 1)) / a);
                rgba[idx + 1] = (byte)Math.Min(255, (rgba[idx + 1] * 255 + (a >> 1)) / a);
                rgba[idx + 2] = (byte)Math.Min(255, (rgba[idx + 2] * 255 + (a >> 1)) / a);
            }
        }

        _writer.WriteOp(FrameOp.DrawGlyphCanvas);
        _writer.WriteSingle(minX / scale);
        _writer.WriteSingle(minY / scale);
        _writer.WriteSingle(width / scale);
        _writer.WriteSingle(height / scale);
        _writer.WriteInt32(width);
        _writer.WriteInt32(height);
        _writer.WriteBytes(rgba);
    }

    private static void BlendPremul(byte[] dst, int idx, int srcR, int srcG, int srcB, int srcA)
    {
        if (srcA <= 0)
            return;
        int invA = 255 - srcA;
        dst[idx] = (byte)Math.Min(255, srcR + ((dst[idx] * invA + 127) / 255));
        dst[idx + 1] = (byte)Math.Min(255, srcG + ((dst[idx + 1] * invA + 127) / 255));
        dst[idx + 2] = (byte)Math.Min(255, srcB + ((dst[idx + 2] * invA + 127) / 255));
        dst[idx + 3] = (byte)Math.Min(255, srcA + ((dst[idx + 3] * invA + 127) / 255));
    }

    private static byte ToByte(float channel) => (byte)Math.Clamp((int)MathF.Round(channel * 255f), 0, 255);

    public void DrawImage(Bitmap bitmap, Rect source, Rect bounds, CornerRadii cornerRadii, Color tint, bool nearest)
    {
        if (bitmap.IsDisposed || bitmap.Width <= 0 || bitmap.Height <= 0 || bounds.Width <= 0f || bounds.Height <= 0f || tint.A <= 0f)
            return;

        if (!_bitmaps.TryGetValue(bitmap, out BitmapSlot? slot))
        {
            int id = _freeBitmapIds.Count > 0 ? _freeBitmapIds.Pop() : _nextBitmapId++;
            slot = new BitmapSlot(id, bitmap);
            _bitmaps.Add(bitmap, slot);
        }

        int version = bitmap.Version;
        if (slot.UploadedVersion != version)
        {
            ReadOnlySpan<byte> pixels = bitmap.Pixels;
            if (_submitter is null)
            {
                fixed (byte* ptr = pixels)
                    Browser.fuju_nativeweb_bitmap_upload(_surfaceId, slot.Id, bitmap.Width, bitmap.Height, ptr, pixels.Length);
            }
            slot.UploadedVersion = version;
        }

        NodeRecord current = _stack[_stackDepth - 1];
        if (!current.ContainsNextBitmap(slot))
        {
            current.AddNextBitmap(slot);
            slot.RefCount++;
        }

        _writer.WriteOp(FrameOp.DrawImage);
        _writer.WriteInt32(slot.Id);
        _writer.WriteInt32(version);
        _writer.WriteRect(source);
        _writer.WriteRect(bounds);
        _writer.WriteCornerRadii(cornerRadii);
        _writer.WriteColor(tint);
        _writer.WriteByte(nearest ? (byte)1 : (byte)0);
    }

    public void DrawPath(in PaintPath path, in PaintBrush brush)
    {
        if (brush.Opacity <= 0f || path.Commands.IsEmpty || !(path.Scale > 0f))
            return;
        if (!brush.IsStroke && brush.Kind == PaintBrushKind.Solid && brush.Color.A <= 0f)
            return;

        PathSvgBuilder.Resolve(in path, out int pathKey, out string svgD);
        if (string.IsNullOrEmpty(svgD))
            return;

        if (pathKey > 0 && _definedPaths.Add(pathKey))
        {
            _writer.WriteOp(FrameOp.DefinePath);
            _writer.WriteInt32(pathKey);
            _writer.WriteStringRef(svgD);
        }

        _writer.WriteOp(FrameOp.DrawPath);
        _writer.WriteInt32(pathKey);
        if (pathKey == 0)
            _writer.WriteStringRef(svgD);
        _writer.WriteByte((byte)path.FillRule);
        _writer.WriteSingle(path.Origin.X);
        _writer.WriteSingle(path.Origin.Y);
        _writer.WriteSingle(path.Scale);
        _writer.WriteSingle(path.MirrorAxis);

        _writer.WriteByte((byte)brush.Kind);
        _writer.WriteByte(brush.IsStroke ? (byte)1 : (byte)0);
        if (brush.IsStroke)
        {
            _writer.WriteSingle(brush.StrokeWidth);
            _writer.WriteByte((byte)brush.StrokeJoin);
            _writer.WriteByte((byte)brush.StrokeCap);
            _writer.WriteSingle(brush.MiterLimit);
        }

        if (brush.Kind == PaintBrushKind.Solid)
        {
            _writer.WriteColor(brush.Color, brush.Opacity);
        }
        else if (brush.Kind == PaintBrushKind.LinearGradient)
        {
            _writer.WriteSingle(brush.GradientStart.X);
            _writer.WriteSingle(brush.GradientStart.Y);
            _writer.WriteSingle(brush.GradientEnd.X);
            _writer.WriteSingle(brush.GradientEnd.Y);
            WriteGradientStops(brush.Stops, brush.Opacity);
        }
        else
        {
            _writer.WriteSingle(brush.RadialA);
            _writer.WriteSingle(brush.RadialB);
            _writer.WriteSingle(brush.RadialC);
            _writer.WriteSingle(brush.RadialD);
            _writer.WriteSingle(brush.RadialE);
            _writer.WriteSingle(brush.RadialF);
            WriteGradientStops(brush.Stops, brush.Opacity);
        }
    }

    private void WriteGradientStops(ReadOnlySpan<GradientStop> stops, float opacity)
    {
        _writer.WriteInt32(stops.Length);
        for (int i = 0; i < stops.Length; i++)
        {
            _writer.WriteSingle(stops[i].Offset);
            _writer.WriteColor(stops[i].Color, opacity);
        }
    }

    public void PushClip(Rect bounds, CornerRadii cornerRadii)
    {
        _writer.WriteOp(FrameOp.PushClip);
        _writer.WriteRect(bounds);
        _writer.WriteCornerRadii(cornerRadii);
    }

    public void PopClip()
    {
        _writer.WriteOp(FrameOp.PopClip);
    }

    public void PushLayer(in PaintLayer layer)
    {
        float backdropBlur = 0f;
        float contentBlur = 0f;
        ReadOnlySpan<EffectPass> passes = layer.Passes;
        if (!passes.IsEmpty)
        {
            Span<byte> passSources = stackalloc byte[EffectPass.MaxPasses];
            int count = Math.Min(passes.Length, EffectPass.MaxPasses);
            for (int i = 0; i < count; i++)
            {
                ref readonly EffectPass pass = ref passes[i];
                byte inputKind = ResolveSourceKind(pass.Input, i, passSources);
                if (pass.Kind == EffectPassKind.Blur)
                {
                    if (inputKind == 1)
                        backdropBlur = MathF.Max(backdropBlur, pass.BlurRadius);
                    else
                        contentBlur = MathF.Max(contentBlur, pass.BlurRadius);
                    passSources[i] = inputKind;
                }
                else if (pass.Kind == EffectPassKind.Composite)
                {
                    passSources[i] = 2;
                }
            }
        }

        byte flags = 0;
        if (layer.HasBounds)
            flags |= 1;
        if (backdropBlur > 0f)
            flags |= 2;
        if (contentBlur > 0f)
            flags |= 4;

        _writer.WriteOp(FrameOp.PushLayer);
        _writer.WriteByte(flags);
        _writer.WriteSingle(layer.Opacity);
        if (layer.HasBounds)
        {
            _writer.WriteRect(layer.Bounds);
            _writer.WriteCornerRadii(layer.CornerRadii);
        }
        if (backdropBlur > 0f)
            _writer.WriteSingle(backdropBlur);
        if (contentBlur > 0f)
            _writer.WriteSingle(contentBlur);
    }

    public void PopLayer()
    {
        _writer.WriteOp(FrameOp.PopLayer);
    }

    public void PushTransform(in PaintTransform transform)
    {
        _writer.WriteOp(FrameOp.PushTransform);
        _writer.WriteSingle(transform.Translation.X);
        _writer.WriteSingle(transform.Translation.Y);
        _writer.WriteSingle(transform.Scale);
        _writer.WriteSingle(transform.Pivot.X);
        _writer.WriteSingle(transform.Pivot.Y);
    }

    public void PopTransform()
    {
        _writer.WriteOp(FrameOp.PopTransform);
    }

    public void PlaceTextField(IPlatformNativeTextField field, Rect bounds)
    {
        if (field is not NativeWebTextField nativeField || _stackDepth <= 0)
            return;

        NodeRecord current = _stack[_stackDepth - 1];
        current.PlacedFields ??= new List<PlacedTextField>(1);
        current.PlacedFields.Add(new PlacedTextField(nativeField, bounds));

        _writer.WriteOp(FrameOp.PlaceTextField);
        _writer.WriteInt32(nativeField.Id);
        _writer.WriteRect(bounds);
    }

    internal void CollectPlacedTextFields(List<(NativeWebTextField Field, Rect WindowBounds)> destination, Point surfaceOrigin)
    {
        CollectPlacedRecursive(_rootRecord, surfaceOrigin, destination);
    }

    private static void CollectPlacedRecursive(NodeRecord record, Point parentOrigin, List<(NativeWebTextField Field, Rect WindowBounds)> destination)
    {
        var origin = new Point(parentOrigin.X + record.Origin.X, parentOrigin.Y + record.Origin.Y);
        if (record.PlacedFields is { Count: > 0 } placed)
        {
            for (int i = 0; i < placed.Count; i++)
            {
                PlacedTextField item = placed[i];
                var rect = new Rect(
                    origin.X + item.LocalBounds.X,
                    origin.Y + item.LocalBounds.Y,
                    item.LocalBounds.Width,
                    item.LocalBounds.Height);
                destination.Add((item.Field, rect));
            }
        }

        for (int i = 0; i < record.Children.Count; i++)
            CollectPlacedRecursive(record.Children[i], origin, destination);
    }

    private static byte ResolveSourceKind(EffectSource source, int passIndex, ReadOnlySpan<byte> passSources)
    {
        if (source.IsBackdrop)
            return 1;
        if (source.IsContent)
            return 2;
        if (source.IsPrevious)
            return passIndex > 0 ? passSources[passIndex - 1] : (byte)0;
        if (source.TryGetPass(out int referenced) && (uint)referenced < (uint)passIndex)
            return passSources[referenced];
        return 0;
    }

    private void PushRecord(NodeRecord record)
    {
        if (_stackDepth == _stack.Length)
            Array.Resize(ref _stack, _stack.Length * 2);
        _stack[_stackDepth++] = record;
    }

    private void PopAndPruneChildren(NodeRecord record)
    {
        List<NodeRecord> prev = record.Children;
        for (int i = 0; i < prev.Count; i++)
        {
            NodeRecord child = prev[i];
            if (child.VisitedEpoch != _frameEpoch && ReferenceEquals(child.Parent, record))
            {
                _writer.WriteOp(FrameOp.DropNode);
                _writer.WriteInt32(child.Id);
                DropSubtree(child);
            }
        }

        prev.Clear();
        record.Children = record.NextChildren;
        record.NextChildren = prev;
    }

    private void ReleaseBitmaps(List<BitmapSlot>? list)
    {
        if (list is null || list.Count == 0)
            return;
        for (int i = 0; i < list.Count; i++)
        {
            BitmapSlot slot = list[i];
            slot.RefCount--;
            if (slot.RefCount <= 0 && _bitmaps.Remove(slot.Bitmap))
            {
                _freeBitmapIds.Push(slot.Id);
                _writer.WriteOp(FrameOp.ReleaseBitmap);
                _writer.WriteInt32(slot.Id);
            }
        }
        list.Clear();
    }

    private void DropSubtree(NodeRecord record)
    {
        ReleaseBitmaps(record.PrevBitmaps);
        ReleaseBitmaps(record.NextBitmaps);
        if (record.Node is { } node && _nodes.TryGetValue(node, out NodeRecord? active) && ReferenceEquals(active, record))
        {
            _nodes.Remove(node);
            _freeIds.Push(record.Id);
        }

        List<NodeRecord> children = record.Children;
        for (int i = 0; i < children.Count; i++)
        {
            NodeRecord child = children[i];
            if (child.VisitedEpoch != _frameEpoch && ReferenceEquals(child.Parent, record))
                DropSubtree(child);
        }

        children.Clear();
        record.NextChildren.Clear();
        record.PlacedFields?.Clear();
        record.Origin = default;
        record.Node = null;
        record.Parent = null;
        record.Id = 0;
        record.VisitedEpoch = 0;
        _recordPool.Push(record);
    }

    private void ClearSkeleton()
    {
        foreach (KeyValuePair<Node, NodeRecord> pair in _nodes)
        {
            NodeRecord rec = pair.Value;
            rec.Children.Clear();
            rec.NextChildren.Clear();
            rec.PrevBitmaps?.Clear();
            rec.NextBitmaps?.Clear();
            rec.PlacedFields?.Clear();
            rec.Origin = default;
            rec.Node = null;
            rec.Parent = null;
            rec.Id = 0;
            rec.VisitedEpoch = 0;
            _recordPool.Push(rec);
        }

        _nodes.Clear();
        _freeIds.Clear();
        _rootRecord.Children.Clear();
        _nextId = 1;
    }

    private NodeRecord RentRecord() => _recordPool.Count > 0 ? _recordPool.Pop() : new NodeRecord();

    private sealed class BitmapSlot(int id, Bitmap bitmap)
    {
        public int Id { get; } = id;
        public Bitmap Bitmap { get; } = bitmap;
        public int UploadedVersion = -1;
        public int RefCount;
    }

    private readonly struct PlacedTextField(NativeWebTextField field, Rect localBounds)
    {
        public NativeWebTextField Field { get; } = field;
        public Rect LocalBounds { get; } = localBounds;
    }

    private sealed class NodeRecord
    {
        public int Id;
        public Point Origin;
        public Node? Node;
        public NodeRecord? Parent;
        public int VisitedEpoch;
        public List<NodeRecord> Children = [];
        public List<NodeRecord> NextChildren = [];
        public List<BitmapSlot>? PrevBitmaps;
        public List<BitmapSlot>? NextBitmaps;
        public List<PlacedTextField>? PlacedFields;

        public bool ContainsNextBitmap(BitmapSlot slot)
        {
            if (NextBitmaps is null)
                return false;
            for (int i = 0; i < NextBitmaps.Count; i++)
            {
                if (ReferenceEquals(NextBitmaps[i], slot))
                    return true;
            }
            return false;
        }

        public void AddNextBitmap(BitmapSlot slot)
        {
            NextBitmaps ??= new List<BitmapSlot>(2);
            NextBitmaps.Add(slot);
        }
    }
}
