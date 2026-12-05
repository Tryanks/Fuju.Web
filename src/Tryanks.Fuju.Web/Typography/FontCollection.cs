using System.Buffers.Binary;

namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// Takes one face out of an OpenType font collection (<c>.ttc</c>, <c>.otc</c>) as a font file of its own, which the
/// browser's <c>FontFace</c> can load: it reads only the first face of a collection.
/// </summary>
internal static class FontCollection
{
    private const uint CollectionTag = 0x74746366; // 'ttcf'
    private const int TableRecordSize = 16;
    private const int OffsetTableSize = 12;

    /// <summary>
    /// The face at <paramref name="index"/> of <paramref name="data"/> as a single font file, or a copy of
    /// <paramref name="data"/> when it is not a collection or cannot be read as one.
    /// </summary>
    public static byte[] ExtractFace(ReadOnlySpan<byte> data, int index)
    {
        if (data.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(data) != CollectionTag)
            return data.ToArray();

        uint count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        if (index < 0 || (uint)index >= count || 12 + (long)count * 4 > data.Length)
            return data.ToArray();

        uint faceOffset = BinaryPrimitives.ReadUInt32BigEndian(data[(12 + index * 4)..]);
        if (faceOffset > (uint)data.Length - OffsetTableSize)
            return data.ToArray();

        ReadOnlySpan<byte> offsetTable = data[(int)faceOffset..];
        int tables = BinaryPrimitives.ReadUInt16BigEndian(offsetTable[4..]);
        int directorySize = OffsetTableSize + tables * TableRecordSize;
        if (directorySize > offsetTable.Length)
            return data.ToArray();

        long total = directorySize;
        for (int t = 0; t < tables; t++)
        {
            ReadOnlySpan<byte> record = offsetTable.Slice(OffsetTableSize + t * TableRecordSize, TableRecordSize);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            if ((ulong)offset + length > (ulong)data.Length)
                return data.ToArray();
            total += (length + 3L) & ~3L;
        }

        if (total > int.MaxValue)
            return data.ToArray();

        byte[] face = new byte[total];
        offsetTable[..directorySize].CopyTo(face);
        int position = directorySize;
        for (int t = 0; t < tables; t++)
        {
            int recordAt = OffsetTableSize + t * TableRecordSize;
            ReadOnlySpan<byte> record = offsetTable.Slice(recordAt, TableRecordSize);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            data.Slice(offset, length).CopyTo(face.AsSpan(position));
            BinaryPrimitives.WriteUInt32BigEndian(face.AsSpan(recordAt + 8), (uint)position);
            position += (length + 3) & ~3;
        }

        return face;
    }
}
