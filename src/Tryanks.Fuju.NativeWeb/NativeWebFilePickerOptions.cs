using System.Text;
using System.Text.Json;
using Fuju.Platform;

namespace Tryanks.Fuju.NativeWeb;

/// <summary>What a <see cref="FilePickerRequest"/> becomes for the browser's two kinds of picker.</summary>
internal static class NativeWebFilePickerOptions
{
    /// <summary>
    /// The options of <c>showOpenFilePicker</c>, <c>showSaveFilePicker</c> or <c>showDirectoryPicker</c>, as JSON.
    /// </summary>
    /// <remarks>
    /// Each file type is a <c>types</c> entry whose <c>accept</c> maps its media types (or <c>*/*</c> where it has
    /// none) to its extensions; the picker shows the files any of them allows, without its "All files" choice unless a
    /// type allows every file. Extensions the API refuses (longer than 16 characters with the dot, or with characters
    /// other than letters, digits, <c>+</c> and <c>.</c>) and malformed media types are left out, since one would make
    /// the browser refuse the whole picker. A folder is chosen with write access, which the browser asks for at once, so
    /// that files can be created in it later without a click to ask from. <c>startIn</c> is added by the page: it is a
    /// handle, not JSON.
    /// </remarks>
    public static string Json(FilePickerRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            if (request.Kind == FilePickerKind.Folder)
            {
                json.WriteString("mode", "readwrite");
            }
            else
            {
                if (request.Kind == FilePickerKind.Open)
                    json.WriteBoolean("multiple", request.AllowsMultiple);
                if (request.Kind == FilePickerKind.Save && request.SuggestedName is { Length: > 0 } name)
                    json.WriteString("suggestedName", name);
                WriteTypes(json, request.Types);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void WriteTypes(Utf8JsonWriter json, FileType[] types)
    {
        bool anyFile = types.Length == 0;
        int written = 0;
        foreach (FileType type in types)
        {
            if (type.IsAnyFile)
            {
                anyFile = true;
                continue;
            }

            List<string> extensions = Extensions(type);
            List<string> mediaTypes = MediaTypes(type);
            if (extensions.Count == 0 && mediaTypes.Count == 0)
                continue;
            if (written++ == 0)
                json.WriteStartArray("types");
            json.WriteStartObject();
            json.WriteString("description", type.Name);
            json.WriteStartObject("accept");
            if (mediaTypes.Count == 0)
                mediaTypes.Add("*/*");
            foreach (string mediaType in mediaTypes)
            {
                json.WriteStartArray(mediaType);
                foreach (string extension in extensions)
                    json.WriteStringValue(extension);
                json.WriteEndArray();
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        if (written > 0)
            json.WriteEndArray();
        json.WriteBoolean("excludeAcceptAllOption", written > 0 && !anyFile);
    }

    /// <summary>
    /// The <c>accept</c> attribute of an <c>&lt;input type="file"&gt;</c>: every type's extensions (with the dot) and
    /// media types; empty, for every file, when there are none or a type allows every file.
    /// </summary>
    public static string Accept(FileType[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        var accept = new StringBuilder();
        foreach (FileType type in types)
        {
            if (type.IsAnyFile)
                return "";
            foreach (string extension in type.Extensions)
                Append(accept, "." + extension);
            foreach (string mediaType in type.MediaTypes)
                Append(accept, mediaType);
        }

        return accept.ToString();
    }

    private static void Append(StringBuilder accept, string value)
    {
        if (value.Contains(',', StringComparison.Ordinal))
            return;
        if (accept.Length > 0)
            accept.Append(',');
        accept.Append(value);
    }

    /// <summary>The type's extensions with the dot, as the File System Access API accepts them.</summary>
    private static List<string> Extensions(FileType type)
    {
        var extensions = new List<string>(type.Extensions.Length);
        foreach (string extension in type.Extensions)
        {
            string dotted = "." + extension;
            if (dotted.Length <= 16 && !dotted.EndsWith('.') && IsExtension(dotted) && !extensions.Contains(dotted))
                extensions.Add(dotted);
        }

        return extensions;

        static bool IsExtension(string value)
        {
            foreach (char c in value)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '.'))
                    return false;
            }

            return true;
        }
    }

    /// <summary>The type's media types of the form <c>type/subtype</c>, each part an HTTP token.</summary>
    private static List<string> MediaTypes(FileType type)
    {
        var mediaTypes = new List<string>(type.MediaTypes.Length);
        foreach (string mediaType in type.MediaTypes)
        {
            string trimmed = mediaType.Trim();
            int slash = trimmed.IndexOf('/');
            if (slash > 0 && IsToken(trimmed.AsSpan(0, slash)) && IsToken(trimmed.AsSpan(slash + 1)) && !mediaTypes.Contains(trimmed))
                mediaTypes.Add(trimmed);
        }

        return mediaTypes;

        static bool IsToken(ReadOnlySpan<char> value)
        {
            if (value.IsEmpty)
                return false;
            foreach (char c in value)
            {
                if (!char.IsAsciiLetterOrDigit(c) && "!#$%&'*+-.^_`|~".IndexOf(c) < 0)
                    return false;
            }

            return true;
        }
    }
}
