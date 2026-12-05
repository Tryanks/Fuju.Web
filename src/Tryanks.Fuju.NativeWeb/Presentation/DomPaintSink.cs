using Fuju;
using Fuju.Graphics;
using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Interop;

namespace Tryanks.Fuju.NativeWeb.Presentation;

/// <summary>
/// Semantic paint sink writing frame instructions to the browser host surface (expanded in N3–N7).
/// </summary>
internal sealed unsafe class DomPaintSink : IPaintSink
{
    private readonly int _surfaceId;
    private byte[] _ops = new byte[64];
    private int _opLength;

    public DomPaintSink(int surfaceId)
    {
        _surfaceId = surfaceId;
    }

    public int MaxImageSize => 8192;

    public void BeginFrame(in PaintFrame frame)
    {
        _opLength = 0;
        if (frame.IsFull)
            WriteByte(1); // Reset

        WriteByte(2); // FrameClear
        WriteByte(ToByte(frame.Clear.R));
        WriteByte(ToByte(frame.Clear.G));
        WriteByte(ToByte(frame.Clear.B));
        WriteByte(ToByte(frame.Clear.A));
    }

    public void EndFrame()
    {
        fixed (byte* opsPtr = _ops)
            Browser.fuju_nativeweb_apply_frame(_surfaceId, opsPtr, _opLength, null, 0);
    }

    public void BeginNode(Node node, Point origin, Size size) { }

    public void EndNode() { }

    public bool RetainNode(Node node, Point origin) => false;

    public void FillQuad(Rect bounds, Color background, Color borderColor, Edges borderWidths, CornerRadii cornerRadii) { }

    public void DrawShadow(Rect bounds, CornerRadii cornerRadii, in BoxShadow shadow) { }

    public void DrawUnderline(Rect bounds, Color color, bool wavy) { }

    public void DrawGlyphs(in PaintGlyphRun run) { }

    public void DrawImage(Bitmap bitmap, Rect source, Rect bounds, CornerRadii cornerRadii, Color tint, bool nearest) { }

    public void DrawPath(in PaintPath path, in PaintBrush brush) { }

    public void PushClip(Rect bounds, CornerRadii cornerRadii) { }

    public void PopClip() { }

    public void PushLayer(in PaintLayer layer) { }

    public void PopLayer() { }

    public void PushTransform(in PaintTransform transform) { }

    public void PopTransform() { }

    public void PlaceTextField(IPlatformNativeTextField field, Rect bounds) { }

    private static byte ToByte(float channel) => (byte)Math.Clamp((int)MathF.Round(channel * 255f), 0, 255);

    private void WriteByte(byte value)
    {
        if (_opLength == _ops.Length)
            Array.Resize(ref _ops, _ops.Length * 2);
        _ops[_opLength++] = value;
    }
}
