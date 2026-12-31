using Fuju.Graphics;
using Fuju.Platform;
using Fuju.Typography;
using Tryanks.Fuju.Web.Interop;
using Tryanks.Fuju.Web.TextFields;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Presentation;

/// <summary>
/// Semantic paint sink that maintains the retained node skeleton in C# and streams one binary frame buffer per
/// painted frame to the browser DOM reconciler (or an injected receiver in unit tests).
/// </summary>
/// <remarks>
/// <para>
/// A node the core begins with <c>contentChanged</c> false, which the sink holds, is kept: nothing of its own content
/// is encoded or sent (its draw commands, clips, layers, transforms, placed fields and retained children), only a
/// <see cref="FrameOp.KeepNode"/> and the children painted afresh inside it, and the page keeps the node's elements as
/// they are. In <see cref="ContentHintMode.Verify"/> the sink still encodes a kept node's content, without sending it,
/// and compares it with what the node last sent.
/// </para>
/// <para>
/// A bitmap's pixels are sent when a node first draws it and again whenever, at the end of a frame,
/// <see cref="Bitmap.Version"/> differs from the version sent: the page redraws every element showing it.
/// </para>
/// <para>
/// When the reconciler cannot apply a frame, or a frame was left unfinished, the sink treats what the page holds as
/// gone: the next frame it writes starts with a reset and paints every node afresh, whatever the core asks it to retain.
/// Bitmap and glyph image ids released in a frame are given out again only after that frame was submitted, so that no
/// id is both released and assigned in one frame.
/// </para>
/// </remarks>
internal sealed unsafe class DomPaintSink : IPaintSink
{
    /// <summary>Applies one frame; returns false when the receiver could not apply it.</summary>
    internal delegate bool FrameSubmitter(ReadOnlySpan<byte> ops, ReadOnlySpan<char> strings);

    /// <summary>Receives a bitmap's pixels in place of the page, in tests.</summary>
    internal delegate void BitmapUploader(int bitmapId, Bitmap bitmap);

    // The positions inside a device pixel a glyph of a run without text is rasterised at, on either axis.
    private const int SubpixelBits = 2;
    private const int SubpixelSteps = 1 << SubpixelBits;

    // The grey levels a gradient's brightness is told apart in, to correct its glyphs' coverage.
    private const int ToneSteps = 4;

    private const byte SpanRightToLeft = 1;
    private const byte SpanItalic = 2;
    private const byte SpanSyntheticBold = 4;
    private const byte SpanSyntheticItalic = 8;
    private const byte SpanLetterSpacingSafe = 16;
    private const byte SpanBrowserFont = 32;
    private const byte SpanCluster = 64;
    private const byte SpanStroke = 128;

    private const byte PathStroke = 1;
    private const byte PathDash = 2;
    private const byte PathBlur = 4;

    private const byte LayerBounds = 1;
    private const byte LayerBackdropBlur = 2;
    private const byte LayerContentBlur = 4;
    private const byte LayerBlend = 8;
    private const byte LayerComposite = 16;

    private static readonly DomFontDescriptor s_defaultFont = new("sans-serif", 400, false, false, false, false, null);

    private readonly int _surfaceId;
    private readonly ITextSystem? _textSystem;
    private readonly IDomGlyphSource? _glyphSource;
    private readonly FrameSubmitter? _submitter;
    private readonly FrameWriter _writer = new();
    private readonly Dictionary<Node, NodeRecord> _nodes = [];
    private readonly Stack<int> _freeIds = new();
    private readonly Stack<NodeRecord> _recordPool = new();
    private readonly NodeRecord _rootRecord = new();
    private readonly Dictionary<Bitmap, ResourceSlot> _bitmaps = [];
    private readonly Dictionary<ulong, ResourceSlot> _glyphImages = [];
    private readonly ResourceIds _bitmapIds = new();
    private readonly ResourceIds _glyphImageIds = new();
    private readonly List<ResourceSlot> _releaseScratch = [];
    private readonly Dictionary<IDomTextField, NodeRecord> _fieldOwners = [];
    private NodeRecord[] _stack = new NodeRecord[32];
    private int _stackDepth;
    private int _nextId = 1;
    private int _frameEpoch;
    private float _frameScale = 1f;
    private bool _frameIsFull;
    private bool _frameOpen;
    private bool _rebuild;
    private bool _fieldsChanged;
    private ContentHintMode _contentHint = ContentHintMode.Use;
    private bool _verify;

    // Whether the innermost node is kept and its own content is neither encoded nor sent.
    private bool _skipOwn;

    // Reused while rasterising a run that has no text.
    private int[] _glyphOrigins = new int[64];
    private GlyphBitmap[] _masks = new GlyphBitmap[32];
    private ColorGlyphBitmap[] _colorGlyphs = new ColorGlyphBitmap[32];
    private byte[] _pixels = new byte[4096];

    public DomPaintSink(int surfaceId, ITextSystem? textSystem = null)
        : this(surfaceId, textSystem, null)
    {
    }

    internal DomPaintSink(int surfaceId, ITextSystem? textSystem, FrameSubmitter? submitter)
    {
        _surfaceId = surfaceId;
        _textSystem = textSystem;
        _glyphSource = textSystem as IDomGlyphSource;
        _submitter = submitter;
    }

    /// <summary>
    /// Called once when the page could not apply a frame. The next frame is written in full whatever happens; the
    /// receiver asks the core for that frame (and for it to repaint every node).
    /// </summary>
    internal Action? RebuildRequested { get; set; }

    /// <summary>
    /// What the sink does with <c>contentChanged</c>: keeps the content of an unchanged node (the default), keeps it
    /// and checks that what the node would send is what it sent, or ignores it and sends every node in full. Set before
    /// the first frame.
    /// </summary>
    internal ContentHintMode ContentHint
    {
        get => _contentHint;
        set
        {
            _contentHint = value;
            _verify = value == ContentHintMode.Verify;
        }
    }

    /// <summary>
    /// In <see cref="ContentHintMode.Verify"/>, called with each node begun as unchanged whose content differs from what
    /// it sent before; the next frame is then written in full.
    /// </summary>
    internal Action<Node>? ContentMismatch { get; set; }

    /// <summary>How many kept nodes <see cref="ContentHintMode.Verify"/> found changed.</summary>
    internal int ContentMismatches { get; private set; }

    /// <summary>Takes bitmap uploads in place of the page (tests).</summary>
    internal BitmapUploader? Uploader { get; set; }

    /// <summary>Called after a frame in which the set of placed native text fields, or the nodes that place them, changed.</summary>
    internal Action? PlacedFieldsChanged { get; set; }

    /// <summary>Whether the next frame is written in full, because the page's copy of the retained state is gone.</summary>
    internal bool IsRebuildPending => _rebuild;

    public int MaxImageSize => 8192;

    public bool SupportsEffect(EffectShader shader) => false;

    /// <summary>Writes the next frame in full, starting with a reset, whether or not the core asks for a full frame.</summary>
    internal void RequireRebuild() => _rebuild = true;

    public void BeginFrame(in PaintFrame frame)
    {
        // A frame begun before the last one ended was cut short by an exception: what was written of it never reached
        // the page, and the skeleton here holds half of it.
        if (_frameOpen)
            _rebuild = true;
        _frameOpen = true;

        _writer.Reset();
        _frameScale = frame.Scale > 0f ? frame.Scale : 1f;
        _frameIsFull = frame.IsFull || _rebuild;
        _frameEpoch++;
        if (_frameEpoch == 0)
            _frameEpoch = 1;
        _stackDepth = 0;
        _rootRecord.NextChildren.Clear();
        PushRecord(_rootRecord);
        _writer.Hashing = false;
        _writer.Muted = false;
        _skipOwn = false;

        if (_frameIsFull)
        {
            ClearSkeleton();
            foreach (ResourceSlot slot in _bitmaps.Values)
            {
                slot.RefCount = 0;
                if (_rebuild)
                    slot.UploadedVersion = -1;
            }

            // A reset clears every glyph image on the page.
            _glyphImages.Clear();
            _glyphImageIds.Clear();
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
            foreach (KeyValuePair<Bitmap, ResourceSlot> pair in _bitmaps)
            {
                if (pair.Value.RefCount <= 0 || pair.Key.IsDisposed)
                    _releaseScratch.Add(pair.Value);
            }

            for (int i = 0; i < _releaseScratch.Count; i++)
                ReleaseSlot(_releaseScratch[i]);
            _releaseScratch.Clear();
        }

        UploadChangedBitmaps();

        bool wasFull = _frameIsFull;
        _frameIsFull = false;
        _frameOpen = false;
        _writer.Hashing = false;
        _writer.Muted = false;
        _skipOwn = false;

        bool applied = Submit();
        _bitmapIds.CommitReleased();
        _glyphImageIds.CommitReleased();

        if (!applied)
        {
            bool first = !_rebuild;
            _rebuild = true;
            if (first)
                RebuildRequested?.Invoke();
        }
        else if (wasFull)
        {
            _rebuild = false;
        }

        if (_fieldsChanged)
        {
            _fieldsChanged = false;
            PlacedFieldsChanged?.Invoke();
        }
    }

    // The pixels of every bitmap a node holds whose version is not the one on the page: drawn for the first time, or
    // updated since (Bitmap.Update paints no node again, so this is where an update is found).
    private void UploadChangedBitmaps()
    {
        foreach (ResourceSlot slot in _bitmaps.Values)
        {
            if (slot.Bitmap is not { IsDisposed: false } bitmap || slot.UploadedVersion == bitmap.Version)
                continue;
            slot.UploadedVersion = bitmap.Version;
            if (Uploader is { } uploader)
            {
                uploader(slot.Id, bitmap);
                continue;
            }

            if (_submitter is not null)
                continue;
            ReadOnlySpan<byte> pixels = bitmap.Pixels;
            fixed (byte* ptr = pixels)
                Browser.fuju_domweb_bitmap_upload(_surfaceId, slot.Id, bitmap.Width, bitmap.Height, ptr, pixels.Length);
        }
    }

    private bool Submit()
    {
        if (_submitter is not null)
            return _submitter(_writer.Ops, _writer.Strings);

        fixed (byte* opsPtr = _writer.Ops)
        fixed (char* stringsPtr = _writer.Strings)
        {
            return Browser.fuju_domweb_apply_frame(
                _surfaceId,
                opsPtr,
                _writer.OpLength,
                stringsPtr,
                _writer.StringLength) != 0;
        }
    }

    public void BeginNode(Node node, Point origin, Size size, bool contentChanged)
    {
        // A node is kept only when the sink holds what it last sent: a node it does not hold is sent in full whatever the
        // core says, and so is every node of a full frame.
        bool held = _nodes.TryGetValue(node, out NodeRecord? record);
        bool keep = held && !contentChanged && !_frameIsFull && _contentHint != ContentHintMode.Ignore;
        if (!held)
        {
            record = RentRecord();
            record.Node = node;
            record.Id = _freeIds.Count > 0 ? _freeIds.Pop() : _nextId++;
            _nodes.Add(node, record);
        }

        NodeRecord parent = _stack[_stackDepth - 1];
        record!.Parent = parent;
        record.Origin = origin;
        record.VisitedEpoch = _frameEpoch;
        record.Kept = keep;
        record.NextChildren.Clear();
        if (!keep)
        {
            record.NextResources?.Clear();
            record.NextFields?.Clear();
        }

        parent.NextChildren.Add(record);

        // The child's place is part of its parent's content (hashed when the child ends); its size and everything
        // inside are its own.
        parent.RunningHash = _writer.Hash;
        PushRecord(record);

        BeginStructure();
        if (keep)
        {
            _writer.WriteOp(FrameOp.KeepNode);
            _writer.WriteInt32(record.Id);
            _writer.WriteSingle(origin.X);
            _writer.WriteSingle(origin.Y);
        }
        else
        {
            _writer.WriteOp(FrameOp.BeginNode);
            _writer.WriteInt32(record.Id);
            _writer.WriteSingle(origin.X);
            _writer.WriteSingle(origin.Y);
            _writer.WriteSingle(size.Width);
            _writer.WriteSingle(size.Height);
            _writer.WriteStringRef(node.TestIdentifier);
        }

        EnterOwnContent(record);
        if (_verify)
        {
            _writer.Hash = FrameWriter.HashSeed;
            _writer.HashValue(BitConverter.SingleToUInt32Bits(size.Width));
            _writer.HashValue(BitConverter.SingleToUInt32Bits(size.Height));
        }
    }

    public void EndNode()
    {
        NodeRecord record = _stack[--_stackDepth];
        NodeRecord parent = _stack[_stackDepth - 1];
        if (_verify)
        {
            ulong hash = _writer.Hash;
            if (record.Kept && hash != record.Hash)
                ReportMismatch(record);
            record.Hash = hash;
        }

        if (!record.Kept)
        {
            ReleaseResources(record.Resources);
            (record.Resources, record.NextResources) = (record.NextResources, record.Resources);
            UpdateFieldOwners(record);
        }

        BeginStructure();
        PopAndPruneChildren(record);
        _writer.WriteOp(FrameOp.EndNode);
        record.Kept = false;

        EnterOwnContent(parent);
        _writer.Hash = parent.RunningHash;
        if (_verify)
            HashChild(record.Id, record.Origin);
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

        // Inside a kept node a retained child is where it was: nothing is sent.
        if (!parent.Kept)
        {
            BeginStructure();
            _writer.WriteOp(FrameOp.RetainNode);
            _writer.WriteInt32(record.Id);
            _writer.WriteSingle(origin.X);
            _writer.WriteSingle(origin.Y);
            EnterOwnContent(parent);
        }

        if (_verify)
            HashChild(record.Id, origin);
        return true;
    }

    // The ops that bracket and place nodes are always sent and are not part of any node's own content.
    private void BeginStructure()
    {
        _writer.Hashing = false;
        _writer.Muted = false;
    }

    private void HashChild(int id, Point origin)
    {
        _writer.HashValue(0xC41D0000u);
        _writer.HashValue((uint)id);
        _writer.HashValue(BitConverter.SingleToUInt32Bits(origin.X));
        _writer.HashValue(BitConverter.SingleToUInt32Bits(origin.Y));
    }

    // Sets up the writer for the own content of the innermost node: dropped unread when the node is kept, encoded only
    // to be hashed when it is kept under Verify, written otherwise.
    private void EnterOwnContent(NodeRecord record)
    {
        bool kept = record.Kept;
        _skipOwn = kept && !_verify;
        _writer.Muted = kept;
        _writer.Hashing = _verify && !ReferenceEquals(record, _rootRecord);
    }

    private void ReportMismatch(NodeRecord record)
    {
        ContentMismatches++;
        _rebuild = true;
        if (record.Node is { } node)
            ContentMismatch?.Invoke(node);
    }

    public void FillQuad(Rect bounds, Color background, Color borderColor, Edges borderWidths, CornerRadii cornerRadii)
    {
        if (_skipOwn)
            return;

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
        if (_skipOwn)
            return;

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
        if (_skipOwn)
            return;

        if (color.A <= 0f || bounds.Width <= 0f || bounds.Height <= 0f)
            return;

        _writer.WriteOp(FrameOp.DrawUnderline);
        _writer.WriteRect(bounds);
        _writer.WriteColor(color);
        _writer.WriteByte(wavy ? (byte)1 : (byte)0);
    }

    public void DrawGlyphs(in PaintGlyphRun run)
    {
        if (_skipOwn)
            return;

        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        TextStroke stroke = run.Stroke;
        bool fills = run.HasBrush ? run.Brush.Opacity > 0 && !run.Brush.Stops.IsEmpty : run.Color.A > 0f;
        bool strokes = stroke.IsVisible && stroke.Color.A > 0f;
        if (glyphs.IsEmpty || (!fills && !strokes) || run.Opacity <= 0f)
            return;

        if (run.Text.IsEmpty)
        {
            // DrawGlyphs with a gradient supplies glyph IDs. The page tints their combined alpha, including
            // colour glyphs, so changing the gradient does not require rasterizing the glyphs again.
            if (fills)
                DrawRasterizedGlyphRun(in run);
            return;
        }

        // A stroke is drawn by spans of its own, under or over those of the whole run's fill, so that no letter's stroke
        // covers its neighbour's fill, and a blurred one is the blurred silhouette of the stroke alone.
        if (strokes && !stroke.OverFill)
            DrawGlyphSpans(in run, strokes: true);
        if (fills)
            DrawGlyphSpans(in run, strokes: false);
        if (strokes && stroke.OverFill)
            DrawGlyphSpans(in run, strokes: true);
    }

    // The run's text in spans filled with its colour, or in spans that draw only its stroke, which colour glyphs lack.
    private void DrawGlyphSpans(in PaintGlyphRun run, bool strokes)
    {
        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        ReadOnlySpan<char> text = run.Text;
        int index = 0;
        while (GlyphSegmenter.TryNext(
            glyphs, text, run.TextStart, run.IsRightToLeft, run.Advance, run.FontSize, run.DrawsColorGlyphs && !strokes, _glyphSource,
            ref index, out GlyphSegment segment))
        {
            if (segment.TextEnd <= segment.TextStart)
                continue;

            DomFontDescriptor desc = _glyphSource is not null && _glyphSource.TryDescribeForDom(segment.Font, out DomFontDescriptor resolved)
                ? resolved
                : s_defaultFont;

            byte flags = strokes ? SpanStroke : (byte)0;
            if (run.IsRightToLeft)
                flags |= SpanRightToLeft;
            if (desc.Italic)
                flags |= SpanItalic;
            if (desc.SyntheticBold)
                flags |= SpanSyntheticBold;
            if (desc.SyntheticItalic)
                flags |= SpanSyntheticItalic;
            if (desc.IsFallback)
                flags |= SpanBrowserFont;

            // Synthetic bold widens each glyph's advance in HarfRust's layout but not in the browser's. Where
            // letter-spacing would break a ligature apart, each cluster is its own span at HarfRust's position, so that no
            // glyph is stretched; letters that join stay in one span (see README, Measured text fidelity).
            if (desc.SyntheticBold && !segment.LetterSpacingSafe && _glyphSource is not null &&
                !GlyphSegmenter.HasJoiningCharacters(text[segment.TextStart..segment.TextEnd]))
            {
                WriteClusterSpans(in run, text, in segment, in desc, (byte)(flags | SpanCluster));
                continue;
            }

            if (segment.LetterSpacingSafe)
                flags |= SpanLetterSpacingSafe;
            ref readonly ShapedGlyph first = ref glyphs[segment.GlyphStart];
            WriteGlyphSpan(in run, first.X, first.Y, segment.ExpectedAdvance, in desc, flags, text[segment.TextStart..segment.TextEnd]);
        }
    }

    private void WriteGlyphSpan(in PaintGlyphRun run, float x, float y, float advance, in DomFontDescriptor desc, byte flags, ReadOnlySpan<char> text)
    {
        _writer.WriteOp(FrameOp.DrawGlyphSpan);
        _writer.WriteSingle(run.BaselineOrigin.X + x);
        _writer.WriteSingle(run.BaselineOrigin.Y + y);
        _writer.WriteSingle(run.FontSize);
        _writer.WriteSingle(advance);
        bool strokes = (flags & SpanStroke) != 0;
        _writer.WriteColor(strokes ? run.Stroke.Color : run.Color, run.Opacity);
        _writer.WriteByte(flags);
        _writer.WriteInt32(desc.Weight);
        _writer.WriteStringRef(desc.CssFamily);
        _writer.WriteStringRef(desc.Language);
        _writer.WriteStringRef(text);
        // The browser's own fonts are measured with their default features, so they are drawn with them.
        _writer.WriteStringRef(desc.IsFallback ? "" : CssFontSettings.Features(run.Features));
        _writer.WriteStringRef(desc.Variations);
        _writer.WriteByte(desc.HasOpticalSize ? (byte)1 : (byte)0);
        if (strokes)
        {
            _writer.WriteSingle(run.Stroke.Width);
            _writer.WriteByte((byte)run.Stroke.Join);
            _writer.WriteSingle(run.Stroke.Blur);
        }
    }

    // One span per cluster of a segment, at the cluster's position, as wide as the distance to the next cluster (the
    // segment's end, for the last).
    private void WriteClusterSpans(in PaintGlyphRun run, ReadOnlySpan<char> text, in GlyphSegment segment, in DomFontDescriptor desc, byte flags)
    {
        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        float segmentStart = glyphs[segment.GlyphStart].X;
        float segmentEnd = segmentStart + segment.ExpectedAdvance;
        int i = segment.GlyphStart;
        while (i < segment.GlyphEnd)
        {
            int cluster = glyphs[i].Cluster;
            int next = i + 1;
            while (next < segment.GlyphEnd && glyphs[next].Cluster == cluster)
                next++;

            int textFrom, textTo;
            if (!run.IsRightToLeft)
            {
                textFrom = cluster - run.TextStart;
                textTo = next < segment.GlyphEnd ? glyphs[next].Cluster - run.TextStart : segment.TextEnd;
            }
            else
            {
                textFrom = cluster - run.TextStart;
                textTo = i > segment.GlyphStart ? glyphs[i - 1].Cluster - run.TextStart : segment.TextEnd;
            }

            textFrom = Math.Clamp(textFrom, segment.TextStart, segment.TextEnd);
            textTo = Math.Clamp(textTo, textFrom, segment.TextEnd);
            float x = glyphs[i].X;
            // Glyphs are in visual order in either direction: the cluster ends where the next one on its right starts.
            float end = next < segment.GlyphEnd ? glyphs[next].X : segmentEnd;
            if (textTo > textFrom)
            {
                byte clusterFlags = flags;
                if (next - i == textTo - textFrom)
                    clusterFlags |= SpanLetterSpacingSafe;
                WriteGlyphSpan(in run, x, glyphs[i].Y, MathF.Max(0f, end - x), in desc, clusterFlags, text[textFrom..textTo]);
            }

            i = next;
        }
    }

    // A run without text (glyphs drawn by id, such as an icon font's) is rasterised here into one image, kept on the page
    // under a key of everything that decides its pixels: drawn again with the same key, it is not rasterised or sent again.
    // Each glyph is at the nearest quarter of a device pixel to its place in the node; the image's edges are whole pixels.
    private void DrawRasterizedGlyphRun(in PaintGlyphRun run)
    {
        if (_textSystem is null)
            return;

        float scale = _frameScale;
        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        Color fgColor = run.HasBrush ? Color.White
            : new Color(run.Color.R, run.Color.G, run.Color.B, run.Color.A * run.Opacity);
        Color tone = run.HasBrush ? BrightnessOf(run.Brush) : fgColor;
        int count = glyphs.Length;
        if (_glyphOrigins.Length < count * 2)
            _glyphOrigins = new int[Math.Max(count * 2, _glyphOrigins.Length * 2)];
        Span<int> origins = _glyphOrigins.AsSpan(0, count * 2);

        ulong key = GlyphImageKey.Start(run.FontSize, scale, fgColor, tone, run.DrawsColorGlyphs);
        int firstX = 0, firstY = 0;
        for (int i = 0; i < count; i++)
        {
            ref readonly ShapedGlyph g = ref glyphs[i];
            int gx = StepOf((run.BaselineOrigin.X + g.X) * scale);
            int gy = StepOf((run.BaselineOrigin.Y + g.Y) * scale);
            if (i == 0)
            {
                firstX = gx >> SubpixelBits;
                firstY = gy >> SubpixelBits;
            }

            // Relative to the first glyph's whole pixel, so that a run moved by whole pixels is the same image.
            origins[i * 2] = gx - (firstX << SubpixelBits);
            origins[i * 2 + 1] = gy - (firstY << SubpixelBits);
            key = GlyphImageKey.Add(key, g.Font.Value, g.Glyph, origins[i * 2], origins[i * 2 + 1]);
        }

        bool kept = _stack[_stackDepth - 1].Kept;
        if (!_glyphImages.TryGetValue(key, out ResourceSlot? slot))
        {
            // A kept node (checked under Verify) holds its images: one it does not is a change.
            if (kept)
            {
                ReportMismatch(_stack[_stackDepth - 1]);
                return;
            }

            slot = RasterizeGlyphImage(in run, origins, fgColor, tone, key);
            if (slot is null)
                return;
        }

        if (!kept)
            UseSlot(slot);
        _writer.WriteOp(run.HasBrush ? FrameOp.DrawGradientGlyphImage : FrameOp.DrawGlyphImage);
        _writer.WriteInt32(slot.Id);
        _writer.WriteSingle((firstX + slot.Left) / scale);
        _writer.WriteSingle((firstY + slot.Top) / scale);
        _writer.WriteSingle(slot.Width / scale);
        _writer.WriteSingle(slot.Height / scale);
        if (run.HasBrush)
        {
            _writer.WriteByte((byte)run.Brush.Kind);
            WriteGradient(run.Brush, run.Brush.Opacity * run.Opacity);
        }
    }

    // A position in device pixels, to the nearest step; its whole pixel is this shifted right by SubpixelBits.
    private static int StepOf(float position) => (int)MathF.Floor(position * SubpixelSteps + 0.5f);

    // The grey a gradient's glyphs are corrected for: the brightness of its stops' mean, in few steps, so that a gradient
    // that moves or changes a little keeps the glyphs' image.
    private static Color BrightnessOf(in PaintBrush brush)
    {
        ReadOnlySpan<GradientStop> stops = brush.Stops;
        float sum = 0, weight = 0;
        for (int i = 0; i < stops.Length; i++)
        {
            Color c = stops[i].Color;
            sum += ((0.30f * c.R) + (0.59f * c.G) + (0.11f * c.B)) * c.A;
            weight += c.A;
        }

        float grey = weight > 0 ? MathF.Round(Math.Clamp(sum / weight, 0, 1) * ToneSteps) / ToneSteps : 0;
        return new Color(grey, grey, grey, 1);
    }

    // origins: each glyph's position in steps, from the whole pixel the first glyph is in.
    private ResourceSlot? RasterizeGlyphImage(in PaintGlyphRun run, ReadOnlySpan<int> origins, Color fgColor, Color toneColor, ulong key)
    {
        ITextSystem textSystem = _textSystem!;
        int tone = textSystem.GetGlyphTone(toneColor);
        float scale = _frameScale;
        ReadOnlySpan<ShapedGlyph> glyphs = run.Glyphs;
        int count = glyphs.Length;
        if (_masks.Length < count)
        {
            _masks = new GlyphBitmap[Math.Max(count, _masks.Length * 2)];
            _colorGlyphs = new ColorGlyphBitmap[_masks.Length];
        }

        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            ref readonly ShapedGlyph g = ref glyphs[i];
            int gx = origins[i * 2] >> SubpixelBits;
            int gy = origins[i * 2 + 1] >> SubpixelBits;
            float subpixelX = (origins[i * 2] & (SubpixelSteps - 1)) / (float)SubpixelSteps;
            float subpixelY = (origins[i * 2 + 1] & (SubpixelSteps - 1)) / (float)SubpixelSteps;
            _masks[i] = default;
            _colorGlyphs[i] = default;

            GlyphBitmap mask = textSystem.RasterizeGlyph(g.Font, g.Glyph, run.FontSize, scale, subpixelX, subpixelY, tone);
            if (mask.IsColor)
            {
                if (!run.DrawsColorGlyphs)
                    continue;
                ColorGlyphBitmap colorBmp = textSystem.RasterizeColorGlyph(g.Font, g.Glyph, run.FontSize, scale, subpixelX, subpixelY, fgColor);
                if (colorBmp.Width <= 0 || colorBmp.Height <= 0)
                    continue;
                _colorGlyphs[i] = colorBmp;
                minX = Math.Min(minX, gx + (int)MathF.Floor(colorBmp.Left));
                minY = Math.Min(minY, gy + (int)MathF.Floor(colorBmp.Top));
                maxX = Math.Max(maxX, gx + (int)MathF.Ceiling(colorBmp.Left) + colorBmp.Width);
                maxY = Math.Max(maxY, gy + (int)MathF.Ceiling(colorBmp.Top) + colorBmp.Height);
            }
            else if (mask.Width > 0 && mask.Height > 0)
            {
                _masks[i] = mask;
                minX = Math.Min(minX, gx + mask.Left);
                minY = Math.Min(minY, gy + mask.Top);
                maxX = Math.Max(maxX, gx + mask.Left + mask.Width);
                maxY = Math.Max(maxY, gy + mask.Top + mask.Height);
            }
        }

        if (minX >= maxX || minY >= maxY)
        {
            Array.Clear(_masks, 0, count);
            Array.Clear(_colorGlyphs, 0, count);
            return null;
        }

        int width = maxX - minX;
        int height = maxY - minY;
        int byteCount = width * height * 4;
        if (_pixels.Length < byteCount)
            _pixels = new byte[Math.Max(byteCount, _pixels.Length * 2)];
        Span<byte> rgba = _pixels.AsSpan(0, byteCount);
        rgba.Clear();
        GlyphCorrection correction = textSystem.GlyphCorrection;
        byte fgR = ToByte(fgColor.R), fgG = ToByte(fgColor.G), fgB = ToByte(fgColor.B), fgA = ToByte(fgColor.A);

        for (int i = 0; i < count; i++)
        {
            GlyphBitmap mask = _masks[i];
            if (mask.Width > 0 && mask.Height > 0)
            {
                int ox = (origins[i * 2] >> SubpixelBits) + mask.Left - minX;
                int oy = (origins[i * 2 + 1] >> SubpixelBits) + mask.Top - minY;
                for (int row = 0; row < mask.Height; row++)
                {
                    int srcRow = row * mask.Width;
                    int dstRow = (oy + row) * width;
                    for (int col = 0; col < mask.Width; col++)
                    {
                        byte cov = mask.Coverage[srcRow + col];
                        if (cov == 0)
                            continue;
                        if (cov != 255)
                            cov = ToByte(correction.Apply(cov / 255f, toneColor));
                        int srcA = (cov * fgA + 127) / 255;
                        int srcR = (fgR * srcA + 127) / 255;
                        int srcG = (fgG * srcA + 127) / 255;
                        int srcB = (fgB * srcA + 127) / 255;
                        BlendPremul(rgba, (dstRow + ox + col) * 4, srcR, srcG, srcB, srcA);
                    }
                }
            }

            ColorGlyphBitmap colBmp = _colorGlyphs[i];
            if (colBmp.Pixels is { } colPixels && colBmp.Width > 0 && colBmp.Height > 0)
            {
                int left = (int)MathF.Floor(colBmp.Left), top = (int)MathF.Floor(colBmp.Top);
                int ox = (origins[i * 2] >> SubpixelBits) + left - minX;
                int oy = (origins[i * 2 + 1] >> SubpixelBits) + top - minY;
                BlendPicture(rgba, width, ox, oy, colPixels, colBmp.Width, colBmp.Height, colBmp.Left - left, colBmp.Top - top);
            }
        }

        Array.Clear(_masks, 0, count);
        Array.Clear(_colorGlyphs, 0, count);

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

        var slot = new ResourceSlot(_glyphImageIds.Take(), ResourceKind.GlyphImage)
        {
            Key = key,
            Left = minX,
            Top = minY,
            Width = width,
            Height = height,
        };
        _glyphImages.Add(key, slot);

        _writer.WriteOp(FrameOp.DefineGlyphImage);
        _writer.WriteInt32(slot.Id);
        _writer.WriteInt32(width);
        _writer.WriteInt32(height);
        _writer.WriteBytes(rgba);
        return slot;
    }

    // Blends a premultiplied picture whose corner is (dx, dy) into the pixel (ox, oy), a fraction reading between pixels.
    internal static void BlendPicture(Span<byte> dst, int dstWidth, int ox, int oy, ReadOnlySpan<byte> src, int width, int height, float dx, float dy)
    {
        int columns = dx > 0 ? width + 1 : width, rows = dy > 0 ? height + 1 : height;
        for (int row = 0; row < rows; row++)
        {
            int at = ((oy + row) * dstWidth + ox) * 4;
            for (int col = 0; col < columns; col++, at += 4)
            {
                if (dx <= 0 && dy <= 0)
                {
                    int s = (row * width + col) * 4;
                    BlendPremul(dst, at, src[s], src[s + 1], src[s + 2], src[s + 3]);
                    continue;
                }

                System.Numerics.Vector4 sum = Texel(src, width, height, col, row) * ((1 - dx) * (1 - dy))
                    + Texel(src, width, height, col - 1, row) * (dx * (1 - dy))
                    + Texel(src, width, height, col, row - 1) * ((1 - dx) * dy)
                    + Texel(src, width, height, col - 1, row - 1) * (dx * dy);
                BlendPremul(dst, at, (int)(sum.X + 0.5f), (int)(sum.Y + 0.5f), (int)(sum.Z + 0.5f), (int)(sum.W + 0.5f));
            }
        }

        static System.Numerics.Vector4 Texel(ReadOnlySpan<byte> src, int width, int height, int x, int y)
        {
            if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                return default;
            int s = (y * width + x) * 4;
            return new System.Numerics.Vector4(src[s], src[s + 1], src[s + 2], src[s + 3]);
        }
    }

    private static void BlendPremul(Span<byte> dst, int idx, int srcR, int srcG, int srcB, int srcA)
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
        if (_skipOwn)
            return;

        if (bitmap.IsDisposed || bitmap.Width <= 0 || bitmap.Height <= 0 || bounds.Width <= 0f || bounds.Height <= 0f || tint.A <= 0f)
            return;

        if (BitmapSlot(bitmap) is not { } slot)
            return;
        _writer.WriteOp(FrameOp.DrawImage);
        _writer.WriteInt32(slot.Id);
        _writer.WriteRect(source);
        _writer.WriteRect(bounds);
        _writer.WriteCornerRadii(cornerRadii);
        _writer.WriteColor(tint);
        _writer.WriteByte(nearest ? (byte)1 : (byte)0);
    }

    // The slot of a bitmap the innermost node draws; null in a kept node (checked under Verify) that did not hold it.
    private ResourceSlot? BitmapSlot(Bitmap bitmap)
    {
        bool kept = _stack[_stackDepth - 1].Kept;
        if (!_bitmaps.TryGetValue(bitmap, out ResourceSlot? slot))
        {
            if (kept)
            {
                ReportMismatch(_stack[_stackDepth - 1]);
                return null;
            }

            // Its pixels are sent at the end of the frame, before the frame itself.
            slot = new ResourceSlot(_bitmapIds.Take(), ResourceKind.Bitmap) { Bitmap = bitmap };
            _bitmaps.Add(bitmap, slot);
        }

        if (!kept)
            UseSlot(slot);
        return slot;
    }

    // The path data goes with every draw: a path from an immutable VectorPath also carries its key, by which the page
    // skips reading the data when the element already shows that path.
    public void DrawPath(in PaintPath path, in PaintBrush brush)
    {
        if (_skipOwn)
            return;

        if (brush.Opacity <= 0f || path.Commands.IsEmpty || !(path.Scale > 0f))
            return;
        if (!brush.IsStroke && brush.Kind == PaintBrushKind.Solid && brush.Color.A <= 0f)
            return;

        ResourceSlot? image = null;
        if (brush.Kind == PaintBrushKind.Image)
        {
            // A picture in a renderer's texture has no pixels to send: it paints nothing, as a texture that is gone does.
            if (brush.Bitmap is not { IsDisposed: false, Width: > 0, Height: > 0 } bitmap)
                return;
            image = BitmapSlot(bitmap);
            if (image is null)
                return;
        }

        _writer.WriteOp(FrameOp.DrawPath);
        WritePath(in path);

        DashPattern? dash = brush.IsStroke && brush.Dash is { IsSolid: false } pattern ? pattern : null;
        byte flags = brush.IsStroke ? PathStroke : (byte)0;
        if (dash is not null)
            flags |= PathDash;
        if (brush.Blur > 0f)
            flags |= PathBlur;
        _writer.WriteByte((byte)brush.Kind);
        _writer.WriteByte(flags);
        if (brush.IsStroke)
        {
            // The page strokes in path units: a stroke in logical pixels is divided by the path's scale.
            float unit = brush.IsNonScaling ? 1f / path.Scale : 1f;
            _writer.WriteSingle(brush.StrokeWidth * unit);
            _writer.WriteByte((byte)brush.StrokeJoin);
            _writer.WriteByte((byte)brush.StrokeCap);
            _writer.WriteSingle(brush.MiterLimit);
            if (dash is not null)
            {
                ReadOnlySpan<float> intervals = dash.Intervals;
                _writer.WriteSingle(dash.Offset * unit);
                _writer.WriteInt32(intervals.Length);
                for (int i = 0; i < intervals.Length; i++)
                    _writer.WriteSingle(intervals[i] * unit);
            }
        }

        if (brush.Blur > 0f)
            _writer.WriteSingle(brush.Blur * path.Scale);

        switch (brush.Kind)
        {
            case PaintBrushKind.Solid:
                _writer.WriteColor(brush.Color, brush.Opacity);
                break;

            case PaintBrushKind.LinearGradient:
            case PaintBrushKind.RadialGradient:
            case PaintBrushKind.FocalRadialGradient:
            case PaintBrushKind.SweepGradient:
                WriteGradient(brush, brush.Opacity, brush.Kind == PaintBrushKind.SweepGradient
                    ? PathBounds(path.Coordinates, path.Origin, path.Scale, path.MirrorAxis) : null);
                break;

            case PaintBrushKind.Image:
                WriteMatrix(brush.ImageTransform);
                _writer.WriteRect(PathBounds(path.Coordinates, path.Origin, path.Scale, path.MirrorAxis));
                _writer.WriteInt32(image!.Id);
                _writer.WriteRect(brush.ImageSource);
                _writer.WriteByte((byte)brush.WrapX);
                _writer.WriteByte((byte)brush.WrapY);
                _writer.WriteByte(brush.Nearest ? (byte)1 : (byte)0);
                _writer.WriteSingle(brush.Opacity);
                break;
        }
    }

    private void WriteMatrix(AffineTransform map)
    {
        _writer.WriteSingle(map.M11);
        _writer.WriteSingle(map.M12);
        _writer.WriteSingle(map.M21);
        _writer.WriteSingle(map.M22);
        _writer.WriteSingle(map.OffsetX);
        _writer.WriteSingle(map.OffsetY);
    }

    // The path's data (with the key of an immutable path), fill rule and placement, as DrawPath and PushClipPath write them.
    private void WritePath(in PaintPath path)
    {
        if (path.Source is { } source)
        {
            PathSvgBuilder.Resolve(source, path.Commands, path.Coordinates, out int pathKey, out string svgD);
            _writer.WriteInt32(pathKey);
            _writer.WriteStringRef(svgD);
        }
        else
        {
            Span<char> destination = _writer.ReserveString(PathSvgBuilder.MaxChars(path.Commands, path.Coordinates));
            int length = PathSvgBuilder.Format(path.Commands, path.Coordinates, destination);
            _writer.WriteInt32(0);
            _writer.CommitStringRef(length);
        }

        _writer.WriteByte((byte)path.FillRule);
        _writer.WriteSingle(path.Origin.X);
        _writer.WriteSingle(path.Origin.Y);
        _writer.WriteSingle(path.Scale);
        _writer.WriteSingle(path.MirrorAxis);
    }

    // A sweep on a path also sends the bounds for the canvas. A glyph mask already carries its bounds.
    private void WriteGradient(in PaintBrush brush, float opacity, Rect? sweepBounds = null)
    {
        if (brush.Kind == PaintBrushKind.LinearGradient)
        {
            _writer.WriteSingle(brush.GradientStart.X);
            _writer.WriteSingle(brush.GradientStart.Y);
            _writer.WriteSingle(brush.GradientEnd.X);
            _writer.WriteSingle(brush.GradientEnd.Y);
        }
        else
        {
            WriteMatrix(brush.RadialTransform);
            if (brush.Kind == PaintBrushKind.FocalRadialGradient)
            {
                _writer.WriteSingle(brush.FocalPoint.X);
                _writer.WriteSingle(brush.FocalPoint.Y);
                _writer.WriteSingle(brush.FocalRadius);
            }
            else if (brush.Kind == PaintBrushKind.SweepGradient)
            {
                if (sweepBounds is { } bounds)
                    _writer.WriteRect(bounds);
                _writer.WriteSingle(brush.StartAngle);
                _writer.WriteSingle(brush.EndAngle);
            }
        }

        ReadOnlySpan<GradientStop> stops = brush.Stops;
        _writer.WriteInt32(stops.Length);
        for (int i = 0; i < stops.Length; i++)
        {
            _writer.WriteSingle(stops[i].Offset);
            _writer.WriteColor(stops[i].Color, opacity);
        }
    }

    public void PushClip(Rect bounds, CornerRadii cornerRadii)
    {
        if (_skipOwn)
            return;

        _writer.WriteOp(FrameOp.PushClip);
        _writer.WriteRect(bounds);
        _writer.WriteCornerRadii(cornerRadii);
    }

    // The page clips with an SVG clipPath on an element as large as the path's bounds (those of its points, curves'
    // control points included, which hold the curves), so that what is inside it is placed as in any other container.
    // The core ends every clip it starts, so one is written whatever the path: an empty path, or none, clips everything
    // away. A path of several layers clips to their union, each filled by its own rule.
    public void PushClip(in PaintPath path)
    {
        if (_skipOwn)
            return;

        int layers = path.LayerCount;
        _writer.WriteOp(FrameOp.PushClipPath);
        _writer.WriteRect(PathBounds(path.Coordinates, path.Origin, path.Scale, path.MirrorAxis));
        _writer.WriteInt32(layers);
        for (int i = 0; i < layers; i++)
            WritePath(path.GetLayer(i));
    }

    // The bounds of a path's points in the node's coordinates, placed and mirrored as the page places it; empty, at the
    // path's origin, for a path without points.
    internal static Rect PathBounds(ReadOnlySpan<float> coordinates, Point origin, float scale, float mirrorAxis)
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        for (int i = 0; i + 1 < coordinates.Length; i += 2)
        {
            float x = coordinates[i], y = coordinates[i + 1];
            if (!float.IsFinite(x) || !float.IsFinite(y))
                continue;
            minX = MathF.Min(minX, x);
            maxX = MathF.Max(maxX, x);
            minY = MathF.Min(minY, y);
            maxY = MathF.Max(maxY, y);
        }

        if (minX > maxX || !(scale > 0f) || !float.IsFinite(scale))
            return new Rect(origin.X, origin.Y, 0, 0);

        if (float.IsFinite(mirrorAxis))
            (minX, maxX) = (2 * mirrorAxis - maxX, 2 * mirrorAxis - minX);
        return new Rect(origin.X + minX * scale, origin.Y + minY * scale, (maxX - minX) * scale, (maxY - minY) * scale);
    }

    public void PopClip()
    {
        if (_skipOwn)
            return;

        _writer.WriteOp(FrameOp.PopClip);
    }

    public void PushLayer(in PaintLayer layer)
    {
        if (_skipOwn)
            return;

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

        // CSS plus-lighter adds directly. Other operators replace the backdrop inside the layer's bounds.
        // A partially opaque sum must also mix the result with the old backdrop after adding.
        LayerOperator? op = layer.Operator;
        BlendMode blend = layer.BlendMode;
        if (op == LayerOperator.Plus && layer.Opacity >= 1)
        {
            blend = BlendMode.PlusLighter;
            op = null;
        }
        bool composite = op.HasValue || blend == BlendMode.HardMix;

        byte flags = 0;
        if (layer.HasBounds)
            flags |= LayerBounds;
        if (backdropBlur > 0f)
            flags |= LayerBackdropBlur;
        if (contentBlur > 0f)
            flags |= LayerContentBlur;
        if (composite)
            flags |= LayerComposite;
        else if (blend != BlendMode.Normal)
            flags |= LayerBlend;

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
        if (composite)
            _writer.WriteByte(op.HasValue ? (byte)op.Value : byte.MaxValue);
        else if (blend != BlendMode.Normal)
            _writer.WriteByte((byte)blend);
    }

    public void PopLayer()
    {
        if (_skipOwn)
            return;

        _writer.WriteOp(FrameOp.PopLayer);
    }

    public void PushTransform(in PaintTransform transform)
    {
        if (_skipOwn)
            return;

        _writer.WriteOp(FrameOp.PushTransform);
        WriteMatrix(transform.Matrix);
    }

    public void PopTransform()
    {
        if (_skipOwn)
            return;

        _writer.WriteOp(FrameOp.PopTransform);
    }

    public void PlaceTextField(IPlatformNativeTextField field, Rect bounds)
    {
        if (_skipOwn)
            return;

        if (field is not IDomTextField nativeField || _stackDepth <= 0)
            return;

        NodeRecord current = _stack[_stackDepth - 1];
        if (!current.Kept)
        {
            current.NextFields ??= new List<PlacedTextField>(1);
            current.NextFields.Add(new PlacedTextField(nativeField, bounds));
        }

        _writer.WriteOp(FrameOp.PlaceTextField);
        _writer.WriteInt32(nativeField.Id);
        _writer.WriteRect(bounds);
    }

    /// <summary>
    /// Adds the native text fields placed in the last frame, with their bounds in the window (the surface's at
    /// <paramref name="surfaceOrigin"/>) and the node that placed each.
    /// </summary>
    internal void CollectPlacedTextFields(List<PlacedField> destination, Point surfaceOrigin)
    {
        CollectPlacedRecursive(_rootRecord, surfaceOrigin, destination);
    }

    private static void CollectPlacedRecursive(NodeRecord record, Point parentOrigin, List<PlacedField> destination)
    {
        var origin = new Point(parentOrigin.X + record.Origin.X, parentOrigin.Y + record.Origin.Y);
        if (record.Fields is { Count: > 0 } placed)
        {
            for (int i = 0; i < placed.Count; i++)
            {
                PlacedTextField item = placed[i];
                var rect = new Rect(
                    origin.X + item.LocalBounds.X,
                    origin.Y + item.LocalBounds.Y,
                    item.LocalBounds.Width,
                    item.LocalBounds.Height);
                destination.Add(new PlacedField(item.Field, rect, record.Node));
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

    private void UseSlot(ResourceSlot slot)
    {
        NodeRecord current = _stack[_stackDepth - 1];
        current.NextResources ??= new List<ResourceSlot>(2);
        if (current.NextResources.Contains(slot))
            return;
        current.NextResources.Add(slot);
        slot.RefCount++;
    }

    private void ReleaseResources(List<ResourceSlot>? list)
    {
        if (list is null || list.Count == 0)
            return;
        for (int i = 0; i < list.Count; i++)
        {
            ResourceSlot slot = list[i];
            slot.RefCount--;
            if (slot.RefCount <= 0)
                ReleaseSlot(slot);
        }
        list.Clear();
    }

    private void ReleaseSlot(ResourceSlot slot)
    {
        if (slot.Kind == ResourceKind.Bitmap)
        {
            if (slot.Bitmap is null || !_bitmaps.Remove(slot.Bitmap))
                return;
            _bitmapIds.Release(slot.Id);
            _writer.WriteOp(FrameOp.ReleaseBitmap);
        }
        else
        {
            if (!_glyphImages.Remove(slot.Key))
                return;
            _glyphImageIds.Release(slot.Id);
            _writer.WriteOp(FrameOp.ReleaseGlyphImage);
        }

        _writer.WriteInt32(slot.Id);
    }

    private void UpdateFieldOwners(NodeRecord record)
    {
        List<PlacedTextField>? previous = record.Fields;
        List<PlacedTextField>? next = record.NextFields;
        if (previous is { Count: > 0 })
        {
            for (int i = 0; i < previous.Count; i++)
            {
                IDomTextField field = previous[i].Field;
                if (!Contains(next, field) && _fieldOwners.TryGetValue(field, out NodeRecord? owner) && ReferenceEquals(owner, record))
                {
                    _fieldOwners.Remove(field);
                    _fieldsChanged = true;
                }
            }
        }

        if (next is { Count: > 0 })
        {
            for (int i = 0; i < next.Count; i++)
            {
                IDomTextField field = next[i].Field;
                if (!_fieldOwners.TryGetValue(field, out NodeRecord? owner) || !ReferenceEquals(owner, record))
                {
                    _fieldOwners[field] = record;
                    _fieldsChanged = true;
                }
            }
        }

        (record.Fields, record.NextFields) = (next, previous);
        record.NextFields?.Clear();

        static bool Contains(List<PlacedTextField>? list, IDomTextField field)
        {
            if (list is null)
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (ReferenceEquals(list[i].Field, field))
                    return true;
            }
            return false;
        }
    }

    private void ForgetFields(NodeRecord record)
    {
        if (record.Fields is not { Count: > 0 } fields)
            return;
        for (int i = 0; i < fields.Count; i++)
        {
            if (_fieldOwners.TryGetValue(fields[i].Field, out NodeRecord? owner) && ReferenceEquals(owner, record))
            {
                _fieldOwners.Remove(fields[i].Field);
                _fieldsChanged = true;
            }
        }
        fields.Clear();
    }

    private void DropSubtree(NodeRecord record)
    {
        ReleaseResources(record.Resources);
        ReleaseResources(record.NextResources);
        ForgetFields(record);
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

        ResetRecord(record);
    }

    private void ClearSkeleton()
    {
        foreach (KeyValuePair<Node, NodeRecord> pair in _nodes)
            ResetRecord(pair.Value);

        if (_fieldOwners.Count > 0)
        {
            _fieldOwners.Clear();
            _fieldsChanged = true;
        }

        _nodes.Clear();
        _freeIds.Clear();
        _rootRecord.Children.Clear();
        _nextId = 1;
    }

    private void ResetRecord(NodeRecord record)
    {
        record.Children.Clear();
        record.NextChildren.Clear();
        record.Resources?.Clear();
        record.NextResources?.Clear();
        record.Fields?.Clear();
        record.NextFields?.Clear();
        record.Origin = default;
        record.Node = null;
        record.Parent = null;
        record.Id = 0;
        record.VisitedEpoch = 0;
        record.Kept = false;
        record.Hash = 0;
        _recordPool.Push(record);
    }

    private NodeRecord RentRecord() => _recordPool.Count > 0 ? _recordPool.Pop() : new NodeRecord();

    private enum ResourceKind : byte
    {
        Bitmap,
        GlyphImage,
    }

    // A bitmap or glyph image on the page, counted by the nodes that draw it.
    private sealed class ResourceSlot(int id, ResourceKind kind)
    {
        public int Id { get; } = id;
        public ResourceKind Kind { get; } = kind;
        public Bitmap? Bitmap;
        public ulong Key;
        public int UploadedVersion = -1;
        public int RefCount;
        public int Left;
        public int Top;
        public int Width;
        public int Height;
    }

    // Ids of one kind of resource. An id released in a frame is held back until that frame has been submitted.
    private sealed class ResourceIds
    {
        private readonly Stack<int> _free = new();
        private readonly List<int> _released = [];
        private int _next = 1;

        public int Take() => _free.Count > 0 ? _free.Pop() : _next++;

        public void Release(int id) => _released.Add(id);

        public void CommitReleased()
        {
            for (int i = 0; i < _released.Count; i++)
                _free.Push(_released[i]);
            _released.Clear();
        }

        public void Clear()
        {
            _free.Clear();
            _released.Clear();
            _next = 1;
        }
    }

    private readonly struct PlacedTextField(IDomTextField field, Rect localBounds)
    {
        public IDomTextField Field { get; } = field;
        public Rect LocalBounds { get; } = localBounds;
    }

    private sealed class NodeRecord
    {
        public int Id;
        public Point Origin;
        public Node? Node;
        public NodeRecord? Parent;
        public int VisitedEpoch;
        public bool Kept;
        public ulong Hash;
        public ulong RunningHash;
        public List<NodeRecord> Children = [];
        public List<NodeRecord> NextChildren = [];
        public List<ResourceSlot>? Resources;
        public List<ResourceSlot>? NextResources;
        public List<PlacedTextField>? Fields;
        public List<PlacedTextField>? NextFields;
    }
}

/// <summary>A native text field placed in a frame: its bounds in the window and the node that placed it.</summary>
internal readonly struct PlacedField(IDomTextField field, Rect bounds, Node? owner)
{
    /// <summary>The field.</summary>
    public IDomTextField Field { get; } = field;

    /// <summary>Where the field is, in the window.</summary>
    public Rect Bounds { get; } = bounds;

    /// <summary>The node in whose painting the field was placed.</summary>
    public Node? Owner { get; } = owner;
}

/// <summary>A 64-bit FNV-1a key of what decides a rasterised glyph run's pixels.</summary>
internal static class GlyphImageKey
{
    private const ulong Offset = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    public static ulong Start(float fontSize, float scale, Color color, Color tone, bool drawsColorGlyphs)
    {
        ulong key = Offset;
        key = Mix(key, BitConverter.SingleToUInt32Bits(fontSize));
        key = Mix(key, BitConverter.SingleToUInt32Bits(scale));
        key = Mix(key, BitConverter.SingleToUInt32Bits(color.R));
        key = Mix(key, BitConverter.SingleToUInt32Bits(color.G));
        key = Mix(key, BitConverter.SingleToUInt32Bits(color.B));
        key = Mix(key, BitConverter.SingleToUInt32Bits(color.A));
        key = Mix(key, BitConverter.SingleToUInt32Bits(tone.R));
        return Mix(key, drawsColorGlyphs ? 1u : 0u);
    }

    public static ulong Add(ulong key, int font, ushort glyph, int dx, int dy)
    {
        key = Mix(key, (uint)font);
        key = Mix(key, glyph);
        key = Mix(key, (uint)dx);
        return Mix(key, (uint)dy);
    }

    private static ulong Mix(ulong key, uint value)
    {
        for (int i = 0; i < 4; i++)
        {
            key ^= (byte)(value >> (i * 8));
            key *= Prime;
        }
        return key;
    }
}
