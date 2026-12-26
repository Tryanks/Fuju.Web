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
        for (int t = 0; t < tables; t++)
        {
            int record = 12 + t * 16;
            Assert.IsTrue(font.AsSpan(record, 4).SequenceEqual(face.AsSpan(record, 4)), $"table {t} tag");
            Assert.IsTrue(Table(font, record).SequenceEqual(Table(face, record)), $"table {t} data");
        }

        Assert.IsTrue(font.AsSpan().SequenceEqual(FontCollection.ExtractFace(font, 0)), "a single font comes back as it is");
    }

    private static ReadOnlySpan<byte> Table(byte[] font, int record)
    {
        int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8));
        int length = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 12));
        return font.AsSpan(offset, length);
    }
}
