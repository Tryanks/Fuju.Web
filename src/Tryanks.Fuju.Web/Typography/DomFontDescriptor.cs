namespace Tryanks.Fuju.Web.Typography;

/// <summary>
/// Browser CSS font properties corresponding to a resolved <see cref="global::Fuju.Typography.FontId"/>.
/// </summary>
internal readonly struct DomFontDescriptor
{
    public DomFontDescriptor(
        string cssFamily,
        int weight,
        bool italic,
        bool syntheticBold,
        bool syntheticItalic,
        bool isFallback,
        string? language,
        string variations = "",
        bool hasOpticalSize = false)
    {
        CssFamily = cssFamily;
        Weight = weight;
        Italic = italic;
        SyntheticBold = syntheticBold;
        SyntheticItalic = syntheticItalic;
        IsFallback = isFallback;
        Language = language;
        Variations = variations;
        HasOpticalSize = hasOpticalSize;
    }

    public string CssFamily { get; }
    public int Weight { get; }
    public bool Italic { get; }
    public bool SyntheticBold { get; }
    public bool SyntheticItalic { get; }
    public bool IsFallback { get; }
    public string? Language { get; }

    /// <summary>The variation axes besides the weight, as CSS's <c>font-variation-settings</c>; empty for none.</summary>
    public string Variations { get; }

    /// <summary>Whether the optical size axis (<c>opsz</c>) follows the font size.</summary>
    public bool HasOpticalSize { get; }
}

/// <summary>
/// Metadata required to register an in-memory font face with the browser's CSS <c>FontFace</c> API.
/// </summary>
internal readonly struct FontFaceRegistration
{
    public FontFaceRegistration(
        string cssFamily,
        byte[] data,
        bool isVariable,
        float minWeight,
        float maxWeight,
        int weight,
        bool italic)
    {
        CssFamily = cssFamily;
        Data = data;
        IsVariable = isVariable;
        MinWeight = minWeight;
        MaxWeight = maxWeight;
        Weight = weight;
        Italic = italic;
    }

    public string CssFamily { get; }
    public byte[] Data { get; }
    public bool IsVariable { get; }
    public float MinWeight { get; }
    public float MaxWeight { get; }
    public int Weight { get; }
    public bool Italic { get; }
}
