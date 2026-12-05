using HarfRustApi = Tryanks.Fuju.NativeWeb.HarfRust.Interop.HarfRust;
using Fuju.Typography;
using Fuju.Typography.Unicode;

namespace Tryanks.Fuju.NativeWeb.HarfRust;

/// <summary>
/// The languages the text system tells fontconfig (to order fallback faces) and HarfRust (for localised forms), by the
/// script of the text. A language the text states (<see cref="global::Fuju.Typography.ShapingRun.Language"/>) decides Han and goes
/// to HarfRust as it is; otherwise it is inferred: from the script, and for Han from the paragraph (kana make it
/// Japanese, Hangul Korean) or else the locale (<c>LC_ALL</c>, <c>LC_CTYPE</c>, <c>LANG</c>).
/// </summary>
internal static unsafe class Languages
{
    public const byte None = 0;
    public const byte Emoji = 1;
    private const byte Japanese = 2;
    private const byte Korean = 3;
    private const byte SimplifiedChinese = 4;
    private const byte TraditionalChinese = 5;
    private const byte HongKongChinese = 6;

    private static readonly string?[] s_tags =
    [
        null, "und-zsye", "ja", "ko", "zh-cn", "zh-tw", "zh-hk",
        "ar", "he", "th", "lo", "km", "my", "hi", "bn", "ta", "te", "kn", "ml", "gu", "pa", "or", "si", "bo", "am", "ka",
        "hy", "syr", "dv", "el",
    ];

    private static readonly nint[] s_harfRust = new nint[s_tags.Length];
    private static Dictionary<string, nint>? s_harfRustByTag;   // Made on the first stated language.
    private static byte s_localeHan = 255;

    /// <summary>The language for a script run of a paragraph.</summary>
    public static byte For(UnicodeScript script, ReadOnlySpan<char> paragraph) => script switch
    {
        UnicodeScript.Han => HanLanguage(paragraph),
        UnicodeScript.Hiragana or UnicodeScript.Katakana => Japanese,
        UnicodeScript.Hangul => Korean,
        UnicodeScript.Bopomofo => TraditionalChinese,
        UnicodeScript.Arabic => 7,
        UnicodeScript.Hebrew => 8,
        UnicodeScript.Thai => 9,
        UnicodeScript.Lao => 10,
        UnicodeScript.Khmer => 11,
        UnicodeScript.Myanmar => 12,
        UnicodeScript.Devanagari => 13,
        UnicodeScript.Bengali => 14,
        UnicodeScript.Tamil => 15,
        UnicodeScript.Telugu => 16,
        UnicodeScript.Kannada => 17,
        UnicodeScript.Malayalam => 18,
        UnicodeScript.Gujarati => 19,
        UnicodeScript.Gurmukhi => 20,
        UnicodeScript.Oriya => 21,
        UnicodeScript.Sinhala => 22,
        UnicodeScript.Tibetan => 23,
        UnicodeScript.Ethiopic => 24,
        UnicodeScript.Georgian => 25,
        UnicodeScript.Armenian => 26,
        UnicodeScript.Syriac => 27,
        UnicodeScript.Thaana => 28,
        UnicodeScript.Greek => 29,
        _ => None,
    };

    /// <summary>
    /// The language that decides the face of Han ideographs for a stated language (<see cref="ShapingRun.Language"/>):
    /// Japanese, Korean, Simplified, Traditional or Hong Kong Chinese; <see cref="None"/> for any other tag or none.
    /// </summary>
    public static byte HanFor(string? tag)
    {
        if (tag is null || tag.Length < 2)
            return None;
        if (Starts(tag, "ja"))
            return Japanese;
        if (Starts(tag, "ko"))
            return Korean;
        if (!Starts(tag, "zh") && !Starts(tag, "yue") && !Starts(tag, "cmn"))
            return None;
        if (Has(tag, "-Hant") || Has(tag, "-TW"))
            return Has(tag, "-HK") || Has(tag, "-MO") ? HongKongChinese : TraditionalChinese;
        if (Has(tag, "-HK") || Has(tag, "-MO"))
            return HongKongChinese;
        return Starts(tag, "yue") && !Has(tag, "-Hans") ? HongKongChinese : SimplifiedChinese;

        static bool Starts(string tag, string language) =>
            tag.StartsWith(language, StringComparison.OrdinalIgnoreCase) && (tag.Length == language.Length || tag[language.Length] == '-');

        static bool Has(string tag, string part) =>
            tag.Contains(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>HarfRust's language for a stated BCP 47 tag, looked up once per tag.</summary>
    public static nint HarfRustLanguage(string tag)
    {
        s_harfRustByTag ??= new Dictionary<string, nint>(StringComparer.Ordinal);
        if (s_harfRustByTag.TryGetValue(tag, out nint value))
            return value;
        Span<byte> bytes = stackalloc byte[64];
        int length = System.Text.Encoding.ASCII.GetBytes(tag, bytes);
        fixed (byte* p = bytes)
            value = HarfRustApi.hr_language_from_string(p, length);
        s_harfRustByTag[tag] = value;
        return value;
    }

    /// <summary>The BCP 47 tag of a language, or null for none.</summary>
    public static string? Tag(byte language) => s_tags[language];

    /// <summary>HarfRust's language for a buffer; its default language for none.</summary>
    public static nint HarfRustLanguage(byte language)
    {
        nint value = s_harfRust[language];
        if (value != 0)
            return value;
        string? tag = s_tags[language];
        if (tag is null || language == Emoji)
        {
            value = HarfRustApi.hr_language_get_default();
        }
        else
        {
            Span<byte> bytes = stackalloc byte[16];
            int length = System.Text.Encoding.ASCII.GetBytes(tag, bytes);
            fixed (byte* p = bytes)
                value = HarfRustApi.hr_language_from_string(p, length);
        }

        s_harfRust[language] = value;
        return value;
    }

    private static byte HanLanguage(ReadOnlySpan<char> paragraph)
    {
        foreach (char c in paragraph)
        {
            if (c is >= '぀' and <= 'ヿ' or >= 'ㇰ' and <= 'ㇿ' or >= 'ｦ' and <= 'ﾟ')
                return Japanese;
            if (c is >= '가' and <= '힣' or >= 'ᄀ' and <= 'ᇿ' or >= '㄰' and <= '㆏')
                return Korean;
        }

        if (s_localeHan == 255)
            s_localeHan = LocaleHan();
        return s_localeHan;
    }

    private static byte LocaleHan()
    {
        string? locale = Environment.GetEnvironmentVariable("LC_ALL");
        if (string.IsNullOrEmpty(locale))
            locale = Environment.GetEnvironmentVariable("LC_CTYPE");
        if (string.IsNullOrEmpty(locale))
            locale = Environment.GetEnvironmentVariable("LANG");
        if (string.IsNullOrEmpty(locale))
            return SimplifiedChinese;
        if (locale.StartsWith("ja", StringComparison.Ordinal))
            return Japanese;
        if (locale.StartsWith("ko", StringComparison.Ordinal))
            return Korean;
        if (locale.StartsWith("zh_TW", StringComparison.Ordinal) || locale.StartsWith("zh-TW", StringComparison.Ordinal))
            return TraditionalChinese;
        if (locale.StartsWith("zh_HK", StringComparison.Ordinal) || locale.StartsWith("zh-HK", StringComparison.Ordinal))
            return HongKongChinese;
        return SimplifiedChinese;
    }
}

/// <summary>HarfRust's script values for the core's scripts, looked up once each.</summary>
internal static class Scripts
{
    private static readonly uint[] s_values = new uint[256];

    public static uint ToHarfRust(UnicodeScript script)
    {
        uint value = s_values[(byte)script];
        if (value == 0)
        {
            uint tag = UnicodeProperties.GetIso15924Code(script);
            value = tag == 0 ? HarfRustApi.Tag('Z', 'z', 'z', 'z') : HarfRustApi.hr_script_from_iso15924_tag(tag);
            s_values[(byte)script] = value;
        }

        return value;
    }
}

/// <summary>
/// The clusters a font is chosen for: a character with what must stay in its face (combining marks, joiners and the
/// characters they join, variation selectors, emoji modifiers and tags, the keycap mark, the second regional
/// indicator of a flag). An approximation of grapheme clusters from the bidirectional class and a few ranges, so that
/// the text system needs no grapheme tables; it errs towards shorter clusters, which only means more fallback lookups.
/// </summary>
internal static class Clusters
{
    /// <summary>The end of the cluster starting at <paramref name="start"/>, at most <paramref name="end"/>.</summary>
    public static int Next(ReadOnlySpan<char> text, int start, int end)
    {
        int first = HarfRustTextSystem.CodePointAt(text, start);
        int i = start + (first > 0xFFFF ? 2 : 1);
        bool regional = IsRegionalIndicator(first);
        while (i < end)
        {
            int cp = HarfRustTextSystem.CodePointAt(text, i);
            int width = cp > 0xFFFF ? 2 : 1;
            if (cp == 0x200D)
            {
                // A joiner keeps the next character with it (emoji sequences, conjuncts).
                i += width;
                if (i < end)
                    i += HarfRustTextSystem.CodePointAt(text, i) > 0xFFFF ? 2 : 1;
                continue;
            }

            if (regional && IsRegionalIndicator(cp))
            {
                i += width;
                regional = false;
                continue;
            }

            if (IsExtending(cp))
            {
                i += width;
                continue;
            }

            break;
        }

        return Math.Min(i, end);
    }

    /// <summary>Whether a cluster asks for emoji presentation.</summary>
    public static bool IsEmojiPresentation(ReadOnlySpan<char> text, int start, int end, int first)
    {
        bool variationText = false;
        for (int i = start; i < end; i++)
        {
            char c = text[i];
            if (c == '️' || c == '⃣')
                return true;
            if (c == '︎')
                variationText = true;
        }

        return !variationText && (UnicodeProperties.IsEmojiPresentation(first) || IsRegionalIndicator(first));
    }

    /// <summary>Characters a face need not have for the cluster to count as covered.</summary>
    public static bool IsIgnorable(int cp) =>
        cp is 0x200C or 0x200D or 0x200B or 0x2060 or 0xFEFF or >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF
            or >= 0x200E and <= 0x200F or >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 or 0x00AD;

    private static bool IsExtending(int cp) =>
        cp is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF or >= 0x1F3FB and <= 0x1F3FF or >= 0xE0020 and <= 0xE007F
            or 0x20E3 or 0x200C
        || UnicodeProperties.GetBidiClass(cp) == BidiClass.NonspacingMark;

    private static bool IsRegionalIndicator(int cp) => cp is >= 0x1F1E6 and <= 0x1F1FF;
}
