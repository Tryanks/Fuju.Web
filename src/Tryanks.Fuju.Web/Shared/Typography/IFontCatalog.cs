using Fuju.Typography;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>A face the platform's font catalog chose: where it is and what it is.</summary>
internal readonly struct FaceMatch
{
    public FaceMatch(string path, int index, string family, float weight, bool italic)
    {
        Path = path;
        Index = index;
        Family = family;
        Weight = weight;
        Italic = italic;
    }

    /// <summary>The font file.</summary>
    public string Path { get; }

    /// <summary>The face's index in the file (fontconfig's index without its named-instance bits).</summary>
    public int Index { get; }

    /// <summary>The face's (first) family name.</summary>
    public string Family { get; }

    /// <summary>The face's weight on the OpenType scale; 400 where fontconfig gives a range (a variable face).</summary>
    public float Weight { get; }

    /// <summary>Whether the face is italic or oblique.</summary>
    public bool Italic { get; }
}

/// <summary>An ordered fallback list of faces for missing glyphs.</summary>
internal interface IFallbackList
{
    /// <summary>The number of faces.</summary>
    int Count { get; }

    /// <summary>Whether face <paramref name="index"/> may cover <paramref name="codePoint"/>; returns true if the catalog has no precomputed coverage.</summary>
    bool Covers(int index, int codePoint);

    /// <summary>Reads face <paramref name="index"/>.</summary>
    bool Read(int index, out FaceMatch match);
}

/// <summary>Matches requested font families and supplies ordered fallback chains for <see cref="HarfRustTextSystem"/>.</summary>
internal interface IFontCatalog : IDisposable
{
    /// <summary>Finds the best face for a description.</summary>
    /// <param name="family">The family, or null for the interface font.</param>
    /// <param name="weight">The weight, 1 to 1000.</param>
    /// <param name="italic">Whether an italic is wanted.</param>
    /// <param name="match">The face.</param>
    /// <returns>Whether the face belongs to <paramref name="family"/> (always true for null).</returns>
    bool Match(string? family, int weight, bool italic, out FaceMatch match);

    /// <summary>
    /// Finds the best face for a description that names a face's style (<c>"Bold Italic"</c>): a catalog that knows
    /// style names prefers the face of that name; others match the weight and slant, which the name's words gave.
    /// </summary>
    bool Match(string? family, int weight, bool italic, string? style, out FaceMatch match) => Match(family, weight, italic, out match);

    /// <summary>The ordered fallback list for a family, weight, slant and language.</summary>
    IFallbackList Sort(string family, int weight, bool italic, string? language, bool colour);

    /// <summary>Opens the font face identified by <paramref name="path"/> and <paramref name="index"/>.</summary>
    FontFace? OpenFace(string path, int index) => FontFace.Open(path, index);
}

/// <summary>
/// A font catalog that indexes application-provided fonts added through <see cref="global::Fuju.Typography.ITextSystem.AddFont"/>.
/// </summary>
internal interface IMutableFontCatalog : IFontCatalog
{
    /// <summary>Notifies the catalog that an in-memory face was opened by <see cref="HarfRustTextSystem.AddFont"/>.</summary>
    void OnFontAdded(global::Fuju.Typography.FontFaceInfo info, string path, FontFace face);
}
