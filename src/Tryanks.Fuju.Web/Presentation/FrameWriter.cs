using System.Buffers.Binary;

namespace Tryanks.Fuju.Web.Presentation;

/// <summary>
/// Reusable byte-and-UTF16 frame instruction buffer with zero steady-state allocations.
/// </summary>
internal sealed class FrameWriter
{
    private byte[] _ops = new byte[4096];
    private int _opLength;
    private char[] _strings = new char[1024];
    private int _stringLength;

    public ReadOnlySpan<byte> Ops => _ops.AsSpan(0, _opLength);

    public ReadOnlySpan<char> Strings => _strings.AsSpan(0, _stringLength);

    public int OpLength => _opLength;

    public int StringLength => _stringLength;

    public void Reset()
    {
        _opLength = 0;
        _stringLength = 0;
    }

    public void WriteOp(FrameOp op) => WriteByte((byte)op);

    public void WriteByte(byte value)
    {
        EnsureOpCapacity(1);
        _ops[_opLength++] = value;
    }

    public void WriteInt32(int value)
    {
        EnsureOpCapacity(4);
        BinaryPrimitives.WriteInt32LittleEndian(_ops.AsSpan(_opLength, 4), value);
        _opLength += 4;
    }

    public void WriteSingle(float value)
    {
        EnsureOpCapacity(4);
        BinaryPrimitives.WriteSingleLittleEndian(_ops.AsSpan(_opLength, 4), value);
        _opLength += 4;
    }

    public void WriteRect(Rect rect)
    {
        EnsureOpCapacity(16);
        Span<byte> dest = _ops.AsSpan(_opLength, 16);
        BinaryPrimitives.WriteSingleLittleEndian(dest, rect.X);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(4), rect.Y);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(8), rect.Width);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(12), rect.Height);
        _opLength += 16;
    }

    public void WriteCornerRadii(CornerRadii radii)
    {
        EnsureOpCapacity(16);
        Span<byte> dest = _ops.AsSpan(_opLength, 16);
        BinaryPrimitives.WriteSingleLittleEndian(dest, radii.TopLeft);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(4), radii.TopRight);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(8), radii.BottomRight);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(12), radii.BottomLeft);
        _opLength += 16;
    }

    public void WriteEdges(Edges edges)
    {
        EnsureOpCapacity(16);
        Span<byte> dest = _ops.AsSpan(_opLength, 16);
        BinaryPrimitives.WriteSingleLittleEndian(dest, edges.Left);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(4), edges.Top);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(8), edges.Right);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(12), edges.Bottom);
        _opLength += 16;
    }

    public void WriteColor(Color color, float opacity = 1f)
    {
        EnsureOpCapacity(4);
        _ops[_opLength++] = ToByte(color.R);
        _ops[_opLength++] = ToByte(color.G);
        _ops[_opLength++] = ToByte(color.B);
        _ops[_opLength++] = ToByte(color.A * opacity);
    }

    public void WriteStringRef(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            WriteInt32(0);
            WriteInt32(0);
            return;
        }

        int offset = _stringLength;
        int needed = offset + text.Length;
        if (needed > _strings.Length)
            Array.Resize(ref _strings, Math.Max(needed, _strings.Length * 2));
        text.CopyTo(_strings.AsSpan(offset));
        _stringLength = needed;

        WriteInt32(offset);
        WriteInt32(text.Length);
    }

    /// <summary>
    /// Room for at least <paramref name="chars"/> more characters in the string area, to format into directly; finish
    /// with <see cref="CommitStringRef"/>.
    /// </summary>
    public Span<char> ReserveString(int chars)
    {
        int needed = _stringLength + chars;
        if (needed > _strings.Length)
            Array.Resize(ref _strings, Math.Max(needed, _strings.Length * 2));
        return _strings.AsSpan(_stringLength, chars);
    }

    /// <summary>Keeps the first <paramref name="length"/> characters formatted into <see cref="ReserveString"/>'s span and writes their reference.</summary>
    public void CommitStringRef(int length)
    {
        if (length <= 0)
        {
            WriteInt32(0);
            WriteInt32(0);
            return;
        }

        int offset = _stringLength;
        _stringLength += length;
        WriteInt32(offset);
        WriteInt32(length);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (bytes.IsEmpty)
            return;
        EnsureOpCapacity(bytes.Length);
        bytes.CopyTo(_ops.AsSpan(_opLength));
        _opLength += bytes.Length;
    }

    private void EnsureOpCapacity(int needed)
    {
        int total = _opLength + needed;
        if (total <= _ops.Length)
            return;
        Array.Resize(ref _ops, Math.Max(total, _ops.Length * 2));
    }

    private static byte ToByte(float channel) => (byte)Math.Clamp((int)MathF.Round(channel * 255f), 0, 255);
}
