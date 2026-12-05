using System.Buffers.Binary;

namespace Tryanks.Fuju.Web.Presentation;

/// <summary>
/// Reusable byte-and-UTF16 frame instruction buffer with zero steady-state allocations.
/// </summary>
/// <remarks>
/// While <see cref="Hashing"/> is set, everything written is also folded into <see cref="Hash"/> (the characters of a
/// string, not where it is in the string area), so that what a node sends can be compared with what it sent before;
/// while <see cref="Muted"/> is set, writes are hashed but not kept.
/// </remarks>
internal sealed class FrameWriter
{
    private const ulong HashPrime = 1099511628211UL;

    /// <summary>The 64-bit FNV-1a offset basis, where a hash starts.</summary>
    public const ulong HashSeed = 14695981039346656037UL;

    private byte[] _ops = new byte[4096];
    private int _opLength;
    private char[] _strings = new char[1024];
    private int _stringLength;

    public ReadOnlySpan<byte> Ops => _ops.AsSpan(0, _opLength);

    public ReadOnlySpan<char> Strings => _strings.AsSpan(0, _stringLength);

    public int OpLength => _opLength;

    public int StringLength => _stringLength;

    /// <summary>Whether writes are folded into <see cref="Hash"/>.</summary>
    public bool Hashing { get; set; }

    /// <summary>Whether writes are dropped (and only hashed, if <see cref="Hashing"/>).</summary>
    public bool Muted { get; set; }

    /// <summary>The running hash of what was written while <see cref="Hashing"/> was set.</summary>
    public ulong Hash { get; set; } = HashSeed;

    /// <summary>Folds a value that is not written into <see cref="Hash"/>.</summary>
    public void HashValue(uint value) => MixHash(value);

    private void MixHash(uint value)
    {
        ulong h = Hash;
        for (int i = 0; i < 4; i++)
        {
            h ^= (byte)(value >> (i * 8));
            h *= HashPrime;
        }
        Hash = h;
    }

    private void MixHash(ReadOnlySpan<byte> bytes)
    {
        ulong h = Hash;
        for (int i = 0; i < bytes.Length; i++)
        {
            h ^= bytes[i];
            h *= HashPrime;
        }
        Hash = h;
    }

    private void MixHash(ReadOnlySpan<char> chars)
    {
        ulong h = Hash;
        for (int i = 0; i < chars.Length; i++)
        {
            h ^= chars[i];
            h *= HashPrime;
        }
        Hash = h;
        MixHash((uint)chars.Length);
    }

    public void Reset()
    {
        _opLength = 0;
        _stringLength = 0;
    }

    public void WriteOp(FrameOp op) => WriteByte((byte)op);

    public void WriteByte(byte value)
    {
        if (Hashing)
            MixHash(value);
        if (Muted)
            return;
        EnsureOpCapacity(1);
        _ops[_opLength++] = value;
    }

    public void WriteInt32(int value)
    {
        if (Hashing)
            MixHash((uint)value);
        if (Muted)
            return;
        EnsureOpCapacity(4);
        BinaryPrimitives.WriteInt32LittleEndian(_ops.AsSpan(_opLength, 4), value);
        _opLength += 4;
    }

    public void WriteSingle(float value)
    {
        if (Hashing)
            MixHash(BitConverter.SingleToUInt32Bits(value));
        if (Muted)
            return;
        EnsureOpCapacity(4);
        BinaryPrimitives.WriteSingleLittleEndian(_ops.AsSpan(_opLength, 4), value);
        _opLength += 4;
    }

    public void WriteRect(Rect rect)
    {
                if (Hashing)
        {
            MixHash(BitConverter.SingleToUInt32Bits(rect.X));
            MixHash(BitConverter.SingleToUInt32Bits(rect.Y));
            MixHash(BitConverter.SingleToUInt32Bits(rect.Width));
            MixHash(BitConverter.SingleToUInt32Bits(rect.Height));
        }

        if (Muted)
            return;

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
                if (Hashing)
        {
            MixHash(BitConverter.SingleToUInt32Bits(radii.TopLeft));
            MixHash(BitConverter.SingleToUInt32Bits(radii.TopRight));
            MixHash(BitConverter.SingleToUInt32Bits(radii.BottomRight));
            MixHash(BitConverter.SingleToUInt32Bits(radii.BottomLeft));
        }

        if (Muted)
            return;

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
                if (Hashing)
        {
            MixHash(BitConverter.SingleToUInt32Bits(edges.Left));
            MixHash(BitConverter.SingleToUInt32Bits(edges.Top));
            MixHash(BitConverter.SingleToUInt32Bits(edges.Right));
            MixHash(BitConverter.SingleToUInt32Bits(edges.Bottom));
        }

        if (Muted)
            return;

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
        uint packed = (uint)ToByte(color.R) | ((uint)ToByte(color.G) << 8) | ((uint)ToByte(color.B) << 16) | ((uint)ToByte(color.A * opacity) << 24);
        if (Hashing)
            MixHash(packed);
        if (Muted)
            return;
        EnsureOpCapacity(4);
        BinaryPrimitives.WriteUInt32LittleEndian(_ops.AsSpan(_opLength, 4), packed);
        _opLength += 4;
    }

    public void WriteStringRef(ReadOnlySpan<char> text)
    {
        if (Hashing)
            MixHash(text);
        if (Muted)
            return;
        if (text.IsEmpty)
        {
            WriteStringPlace(0, 0);
            return;
        }

        int offset = _stringLength;
        int needed = offset + text.Length;
        if (needed > _strings.Length)
            Array.Resize(ref _strings, Math.Max(needed, _strings.Length * 2));
        text.CopyTo(_strings.AsSpan(offset));
        _stringLength = needed;

        WriteStringPlace(offset, text.Length);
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
        if (Hashing)
            MixHash(_strings.AsSpan(_stringLength, Math.Max(0, length)));
        if (Muted)
            return;
        if (length <= 0)
        {
            WriteStringPlace(0, 0);
            return;
        }

        int offset = _stringLength;
        _stringLength += length;
        WriteStringPlace(offset, length);
    }

    // Where a string is in this frame's string area: not part of the content (the characters are hashed), since the
    // same string lands elsewhere in another frame.
    private void WriteStringPlace(int offset, int length)
    {
        EnsureOpCapacity(8);
        BinaryPrimitives.WriteInt32LittleEndian(_ops.AsSpan(_opLength, 4), offset);
        BinaryPrimitives.WriteInt32LittleEndian(_ops.AsSpan(_opLength + 4, 4), length);
        _opLength += 8;
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (Hashing)
            MixHash(bytes);
        if (Muted)
            return;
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
