using System.Buffers.Binary;
using Tryanks.Fuju.Web.Typography;

namespace Tryanks.Fuju.Web.Tests.Typography;

[TestClass]
public sealed class FontCollectionTests
{
    [TestMethod]
    public void AFaceOfACollectionBecomesAFontFileWithTheSameTables()
    {
        byte[] font = File.ReadAllBytes(Path.Combine(Build.RepositoryPaths.FindRepoRoot(), "src/Tryanks.Fuju.Web/fonts/default.ttf"));

        // A collection of that one font: a 'ttcf' header, then the font, its table offsets now from the collection's start.
        const int header = 16;
        byte[] collection = new byte[header + font.Length];
        BinaryPrimitives.WriteUInt32BigEndian(collection, 0x74746366);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(collection.AsSpan(12), header);
        font.CopyTo(collection, header);
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int t = 0; t < tables; t++)
        {
            Span<byte> offset = collection.AsSpan(header + 12 + t * 16 + 8, 4);
            BinaryPrimitives.WriteUInt32BigEndian(offset, BinaryPrimitives.ReadUInt32BigEndian(offset) + header);
        }

        byte[] face = FontCollection.ExtractFace(collection, 0);

        Assert.AreEqual(tables, BinaryPrimitives.ReadUInt16BigEndian(face.AsSpan(4)));
        CollectionAssert.AreEqual(Tables(font), Tables(face));
        CollectionAssert.AreEqual(font, FontCollection.ExtractFace(font, 0), "a single font comes back as it is");
    }

    private static List<string> Tables(byte[] font)
    {
        var list = new List<string>();
        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int t = 0; t < tables; t++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + t * 16, 16);
            uint tag = BinaryPrimitives.ReadUInt32BigEndian(record);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            list.Add(tag.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(font.AsSpan(offset, length)));
        }

        return list;
    }
}
