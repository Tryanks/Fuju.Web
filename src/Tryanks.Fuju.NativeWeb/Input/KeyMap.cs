using System.Text;
using Fuju.Platform;

namespace Tryanks.Fuju.NativeWeb.Input;

/// <summary>
/// Translates a browser keyboard event's <c>code</c> and <c>key</c> into the contract's <see cref="KeyCode"/> and
/// <see cref="Key"/>. Both enumerations take their member names from the W3C UI Events values, which browsers
/// report, so most of the work is a lookup by name (<c>KeyMap.g.cs</c>). Allocates nothing.
/// </summary>
internal static partial class KeyMap
{
    /// <summary>The physical key of a <c>code</c> value; <see cref="KeyCode.Unidentified"/> for values the contract does not name.</summary>
    public static KeyCode Code(ReadOnlySpan<char> code) => code.IsEmpty ? KeyCode.Unidentified : CodeFromName(code);

    /// <summary>
    /// The logical key of a <c>key</c> value: one character as <see cref="Key.FromCodePoint"/>, else a named key.
    /// </summary>
    /// <param name="key">The event's <c>key</c>.</param>
    /// <param name="code">The event's <c>code</c>, for shortcuts on layouts without Latin letters.</param>
    /// <param name="modifiers">The modifiers held.</param>
    /// <remarks>
    /// While <c>Control</c> or <c>Meta</c> is held, a letter key whose character is not a Latin letter (a Cyrillic or
    /// Greek layout) reports the Latin letter of its physical position, which is what browsers and the systems match
    /// shortcuts against. A key that produces several characters reports the first. <c>Dead</c> and <c>Process</c>
    /// are named keys.
    /// </remarks>
    public static Key Key(ReadOnlySpan<char> key, ReadOnlySpan<char> code, KeyModifiers modifiers)
    {
        if (key.IsEmpty)
            return global::Fuju.Key.FromNamed(NamedKey.Unidentified);

        if (Rune.DecodeFromUtf16(key, out Rune first, out int consumed) != System.Buffers.OperationStatus.Done)
            return global::Fuju.Key.FromNamed(NamedKey.Unidentified);

        if (consumed != key.Length)
        {
            // Several code points: a W3C key name, or the text of a key that produces more than one character,
            // which reports its first.
            NamedKey named = NamedFromName(key);
            if (named != NamedKey.Unidentified || key.SequenceEqual("Unidentified"))
                return global::Fuju.Key.FromNamed(named);
        }

        int codePoint = first.Value;
        if ((modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0 && !IsAsciiLetter(codePoint) && Rune.IsLetter(first))
        {
            int latin = LatinLetter(code);
            if (latin != 0)
                codePoint = (modifiers & KeyModifiers.Shift) != 0 ? latin - 32 : latin;
        }

        // Control characters are not characters of the contract; browsers do not report them as keys.
        return codePoint >= 0x20 && codePoint != 0x7F
            ? global::Fuju.Key.FromCodePoint(codePoint)
            : global::Fuju.Key.FromNamed(NamedKey.Unidentified);
    }

    /// <summary>The modifiers of the contract from the bits <c>fuju_nativeweb.lib.js</c> sends (the same values).</summary>
    public static KeyModifiers Modifiers(int bits) =>
        (KeyModifiers)bits & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.CapsLock | KeyModifiers.NumLock);

    private static bool IsAsciiLetter(int codePoint) => (uint)((codePoint | 0x20) - 'a') <= 'z' - 'a';

    /// <summary>The lowercase Latin letter of a <c>KeyA</c>..<c>KeyZ</c> code, or zero.</summary>
    private static int LatinLetter(ReadOnlySpan<char> code) =>
        code.Length == 4 && code.StartsWith("Key") && code[3] >= 'A' && code[3] <= 'Z' ? code[3] + 32 : 0;

    // Values some browsers still report besides the standard ones.
    private static KeyCode CodeFromAlias(ReadOnlySpan<char> code) => code switch
    {
        "OSLeft" => KeyCode.MetaLeft,
        "OSRight" => KeyCode.MetaRight,
        "VolumeDown" => KeyCode.AudioVolumeDown,
        "VolumeUp" => KeyCode.AudioVolumeUp,
        "VolumeMute" => KeyCode.AudioVolumeMute,
        _ => KeyCode.Unidentified,
    };

    private static NamedKey NamedFromAlias(ReadOnlySpan<char> key) => key switch
    {
        "OS" => NamedKey.Meta,
        "Apps" => NamedKey.ContextMenu,
        "Esc" => NamedKey.Escape,
        "Del" => NamedKey.Delete,
        _ => NamedKey.Unidentified,
    };
}
