using Fuju.Graphics;
using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Interop;

namespace Tryanks.Fuju.NativeWeb.Presentation;

/// <summary>
/// Semantic paint sink that maintains the retained node skeleton in C# and streams one binary frame buffer per
/// painted frame to the browser DOM reconciler (or an injected receiver in unit tests).
/// </summary>
internal sealed unsafe class DomPaintSink : IPaintSink
{
    internal delegate void FrameSubmitter(ReadOnlySpan<byte> ops, ReadOnlySpan<char> strings);

    private readonly int _surfaceId;
    private readonly FrameSubmitter? _submitter;
    private readonly FrameWriter _writer = new();
    private readonly Dictionary<Node, NodeRecord> _nodes = [];
    private readonly Stack<int> _freeIds = new();
    private readonly Stack<NodeRecord> _recordPool = new();
    private readonly NodeRecord _rootRecord = new();
    private NodeRecord[] _stack = new NodeRecord[32];
    private int _stackDepth;
    private int _nextId = 1;
    private int _frameEpoch;

    public DomPaintSink(int surfaceId)
        : this(surfaceId, null)
    {
    }

    internal DomPaintSink(int surfaceId, FrameSubmitter? submitter)
    {
        _surfaceId = surfaceId;
        _submitter = submitter;
    }

    public int MaxImageSize => 8192;

    public bool SupportsEffect(EffectShader shader) => false;

    public void BeginFrame(in PaintFrame frame)
    {
        _writer.Reset();
        _frameEpoch++;
        if (_frameEpoch == 0)
            _frameEpoch = 1;
        _stackDepth = 0;
        _rootRecord.NextChildren.Clear();
        PushRecord(_rootRecord);

        if (frame.IsFull)
        {
            ClearSkeleton();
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
        record.VisitedEpoch = _frameEpoch;
        record.NextChildren.Clear();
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
        PopAndPruneChildren(record);
        _writer.WriteOp(FrameOp.EndNode);
    }

    public bool RetainNode(Node node, Point origin)
    {
        if (!_nodes.TryGetValue(node, out NodeRecord? record))
            return false;

        NodeRecord parent = _stack[_stackDepth - 1];
        record.Parent = parent;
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
        // Added in N4.
    }

    public void DrawImage(Bitmap bitmap, Rect source, Rect bounds, CornerRadii cornerRadii, Color tint, bool nearest)
    {
        // Added in N5.
    }

    public void DrawPath(in PaintPath path, in PaintBrush brush)
    {
        // Added in N5.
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
        // Added in N7.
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

    private void DropSubtree(NodeRecord record)
    {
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

    private sealed class NodeRecord
    {
        public int Id;
        public Node? Node;
        public NodeRecord? Parent;
        public int VisitedEpoch;
        public List<NodeRecord> Children = [];
        public List<NodeRecord> NextChildren = [];
    }
}
