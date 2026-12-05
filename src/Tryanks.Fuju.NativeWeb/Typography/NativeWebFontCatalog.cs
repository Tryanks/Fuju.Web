using Tryanks.Fuju.NativeWeb.HarfRust;
using Tryanks.Fuju.NativeWeb.HarfRust.Interop;
using Fuju.Imaging;
using Fuju.Typography;
using HarfRustApi = Tryanks.Fuju.NativeWeb.HarfRust.Interop.HarfRust;

namespace Tryanks.Fuju.NativeWeb.Typography;

/// <summary>
/// In-memory font catalog for <see cref="HarfRustTextSystem"/> on WebAssembly: tracks fonts added through
/// <see cref="ITextSystem.AddFont"/>, maps CSS generic family names, matches weights and italics, and builds fallback
/// chains without a filesystem or system font database.
/// </summary>
internal sealed unsafe class NativeWebFontCatalog : IMutableFontCatalog
{
    private readonly List<FaceRecord> _faces = [];
    private readonly Dictionary<(string Path, int Index), FontFace> _opened = [];

    private string? _defaultFamily;
    private string? _sansFamily;
    private string? _serifFamily;
    private string? _monospaceFamily;

    /// <inheritdoc/>
    public void OnFontAdded(FontFaceInfo info, string path, FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        bool monospace = IsMonospaceFace(info, face);
        AddRecord(info, path, face, face.HasColourGlyphs, monospace);
    }

    /// <summary>Adds synthetic face metadata for unit testing without requiring native HarfRust binaries.</summary>
    internal void AddFaceForTest(FontFaceInfo info, string path, bool hasColourGlyphs = false, bool isMonospace = false) =>
        AddRecord(info, path, face: null, hasColourGlyphs, isMonospace);

    private void AddRecord(in FontFaceInfo info, string path, FontFace? face, bool hasColourGlyphs, bool isMonospace)
    {
        string keyPath = path;
        if (face is not null)
            _opened[(keyPath, info.Index)] = face;

        bool isSerif = !isMonospace && !hasColourGlyphs && IsSerifFamily(info.Family, info.LegacyFamily);
        var record = new FaceRecord(
            keyPath,
            info.Index,
            info.Family,
            info.LegacyFamily,
            info.Weight,
            info.Italic,
            info.IsVariable,
            hasColourGlyphs,
            isMonospace,
            isSerif,
            face);
        _faces.Add(record);

        string preferred = !string.IsNullOrEmpty(info.Family) ? info.Family : info.LegacyFamily;
        if (string.IsNullOrEmpty(preferred))
            return;

        if (!hasColourGlyphs)
            _defaultFamily ??= preferred;
        if (!hasColourGlyphs && !isSerif && !isMonospace)
        {
            _sansFamily ??= preferred;
            SvgFontFamilies.SansSerif ??= preferred;
        }
        else if (isSerif)
        {
            _serifFamily ??= preferred;
            SvgFontFamilies.Serif ??= preferred;
        }
        else if (isMonospace)
        {
            _monospaceFamily ??= preferred;
            SvgFontFamilies.Monospace ??= preferred;
        }

        // Fall back if the only font loaded so far was serif/monospace/color.
        _defaultFamily ??= preferred;
        SvgFontFamilies.SansSerif ??= _defaultFamily;
    }

    /// <inheritdoc/>
    public FontFace? OpenFace(string path, int index) =>
        _opened.TryGetValue((path, index), out FontFace? face) ? face : null;

    /// <inheritdoc/>
    public bool Match(string? family, int weight, bool italic, out FaceMatch match)
    {
        if (_faces.Count == 0)
        {
            match = default;
            return false;
        }

        string? resolved = ResolveTargetFamily(family, out bool wantsColour, out bool fallbackToDefault);
        FaceRecord? best = null;
        int bestScore = int.MaxValue;

        if (wantsColour)
        {
            foreach (FaceRecord record in _faces)
            {
                if (!record.HasColourGlyphs)
                    continue;
                int score = Score(record, weight, italic);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = record;
                }
            }
        }

        if (best is null && resolved is not null)
        {
            foreach (FaceRecord record in _faces)
            {
                if (!MatchesFamily(record, resolved))
                    continue;
                int score = Score(record, weight, italic);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = record;
                }
            }
        }

        if (best is null && fallbackToDefault)
        {
            foreach (FaceRecord record in _faces)
            {
                int score = (record.HasColourGlyphs ? 100_000 : 0) + Score(record, weight, italic);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = record;
                }
            }
        }

        if (best is null)
        {
            match = default;
            return false;
        }

        match = ToMatch(best);
        return true;
    }

    /// <inheritdoc/>
    public IFallbackList Sort(string family, int weight, bool italic, string? language, bool colour)
    {
        _ = language;
        if (_faces.Count == 0)
            return EmptyFallbackList.Instance;

        string? resolved = ResolveTargetFamily(family, out bool wantsColour, out _);
        wantsColour |= colour;

        var candidates = new List<SortCandidate>(_faces.Count);
        for (int i = 0; i < _faces.Count; i++)
        {
            FaceRecord record = _faces[i];
            int bucket;
            if (wantsColour)
                bucket = record.HasColourGlyphs ? 0 : 1_000_000;
            else if (resolved is not null && MatchesFamily(record, resolved))
                bucket = 0;
            else if (!record.HasColourGlyphs)
                bucket = 500_000;
            else
                bucket = 1_000_000;

            candidates.Add(new SortCandidate(record, bucket + Score(record, weight, italic), i));
        }

        candidates.Sort();

        var ordered = new FaceRecord[candidates.Count];
        for (int i = 0; i < ordered.Length; i++)
            ordered[i] = candidates[i].Record;
        return new WebFallbackList(ordered);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        // FontFace instances are owned and disposed by HarfRustTextSystem._faces.
        _faces.Clear();
        _opened.Clear();
    }

    private string? ResolveTargetFamily(string? family, out bool wantsColour, out bool fallbackToDefault)
    {
        wantsColour = false;
        if (string.IsNullOrWhiteSpace(family))
        {
            fallbackToDefault = true;
            return _defaultFamily;
        }

        string trimmed = family.Trim();
        switch (trimmed.ToLowerInvariant())
        {
            case "sans-serif":
            case "system-ui":
            case "ui-sans-serif":
            case "-apple-system":
            case "blinkmacsystemfont":
            case "sans":
                fallbackToDefault = true;
                return _sansFamily ?? _defaultFamily;

            case "serif":
            case "ui-serif":
                fallbackToDefault = true;
                return _serifFamily ?? _sansFamily ?? _defaultFamily;

            case "monospace":
            case "ui-monospace":
                fallbackToDefault = true;
                return _monospaceFamily ?? _defaultFamily;

            case "emoji":
            case "apple color emoji":
            case "segoe ui emoji":
            case "noto color emoji":
                wantsColour = true;
                fallbackToDefault = true;
                return null;

            default:
                fallbackToDefault = false;
                return trimmed;
        }
    }

    private static bool MatchesFamily(in FaceRecord record, string family) =>
        string.Equals(record.Family, family, StringComparison.OrdinalIgnoreCase)
        || (!string.IsNullOrEmpty(record.LegacyFamily) && string.Equals(record.LegacyFamily, family, StringComparison.OrdinalIgnoreCase));

    private static int Score(in FaceRecord record, int weight, bool italic)
    {
        int weightDistance = record.IsVariable ? 0 : Math.Abs(record.Weight - weight);
        return (record.Italic == italic ? 0 : 10_000) + weightDistance;
    }

    private static FaceMatch ToMatch(in FaceRecord record) =>
        new(record.Path, record.Index, record.Family, record.IsVariable ? 400 : record.Weight, record.Italic);

    private static bool IsSerifFamily(string family, string legacy) =>
        ContainsSerifKeyword(family) || ContainsSerifKeyword(legacy);

    private static bool ContainsSerifKeyword(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        if (name.Contains("sans", StringComparison.OrdinalIgnoreCase))
            return false;
        return name.Contains("serif", StringComparison.OrdinalIgnoreCase)
            || name.Contains("times", StringComparison.OrdinalIgnoreCase)
            || name.Contains("georgia", StringComparison.OrdinalIgnoreCase)
            || name.Contains("garamond", StringComparison.OrdinalIgnoreCase)
            || name.Contains("palatino", StringComparison.OrdinalIgnoreCase)
            || name.Contains("cambria", StringComparison.OrdinalIgnoreCase)
            || name.Contains("baskerville", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMonospaceFace(in FontFaceInfo info, FontFace face)
    {
        if (ContainsMonoKeyword(info.Family) || ContainsMonoKeyword(info.LegacyFamily))
            return true;

        nint font = face.DefaultFont;
        uint narrow = 0, wide = 0;
        if (HarfRustApi.hr_font_get_nominal_glyph(font, 'i', &narrow) != 0
            && HarfRustApi.hr_font_get_nominal_glyph(font, 'W', &wide) != 0)
        {
            int narrowAdvance = HarfRustApi.hr_font_get_glyph_h_advance(font, narrow);
            int wideAdvance = HarfRustApi.hr_font_get_glyph_h_advance(font, wide);
            return narrowAdvance > 0 && narrowAdvance == wideAdvance;
        }

        return false;
    }

    private static bool ContainsMonoKeyword(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        return name.Contains("mono", StringComparison.OrdinalIgnoreCase)
            || name.Contains("courier", StringComparison.OrdinalIgnoreCase)
            || name.Contains("consol", StringComparison.OrdinalIgnoreCase)
            || name.Contains("menlo", StringComparison.OrdinalIgnoreCase)
            || name.Contains("fixed", StringComparison.OrdinalIgnoreCase);
    }

    private readonly struct SortCandidate(FaceRecord record, int priority, int index) : IComparable<SortCandidate>
    {
        public readonly FaceRecord Record = record;
        public readonly int Priority = priority;
        public readonly int Index = index;

        public int CompareTo(SortCandidate other)
        {
            int cmp = Priority.CompareTo(other.Priority);
            return cmp != 0 ? cmp : Index.CompareTo(other.Index);
        }
    }

    private sealed class FaceRecord(
        string path,
        int index,
        string family,
        string legacyFamily,
        int weight,
        bool italic,
        bool isVariable,
        bool hasColourGlyphs,
        bool isMonospace,
        bool isSerif,
        FontFace? face)
    {
        public string Path { get; } = path;
        public int Index { get; } = index;
        public string Family { get; } = family;
        public string LegacyFamily { get; } = legacyFamily;
        public int Weight { get; } = weight;
        public bool Italic { get; } = italic;
        public bool IsVariable { get; } = isVariable;
        public bool HasColourGlyphs { get; } = hasColourGlyphs;
        public bool IsMonospace { get; } = isMonospace;
        public bool IsSerif { get; } = isSerif;
        public FontFace? Face { get; } = face;
    }

    private sealed class WebFallbackList(FaceRecord[] items) : IFallbackList
    {
        public int Count => items.Length;

        public bool Covers(int index, int codePoint) =>
            (uint)index < (uint)items.Length && (items[index].Face?.Covers(codePoint) ?? true);

        public bool Read(int index, out FaceMatch match)
        {
            if ((uint)index >= (uint)items.Length)
            {
                match = default;
                return false;
            }

            match = ToMatch(items[index]);
            return true;
        }
    }

    private sealed class EmptyFallbackList : IFallbackList
    {
        public static readonly EmptyFallbackList Instance = new();
        public int Count => 0;
        public bool Covers(int index, int codePoint) => false;
        public bool Read(int index, out FaceMatch match)
        {
            match = default;
            return false;
        }
    }
}
