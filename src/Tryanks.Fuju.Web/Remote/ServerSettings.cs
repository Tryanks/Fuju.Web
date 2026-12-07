using System.Buffers;
using System.Text.Json;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The settings of an application served with <see cref="RemoteBrowserServer.Run"/> (<see cref="AppSettings"/>): string
/// values by key, kept in one JSON file (an object of strings) and written whole, through a temporary file renamed over
/// it, each time one changes, so that a process killed at any moment leaves the file as it was before or after the
/// change. Without a file they last for the run. On the UI thread, as the core calls them.
/// </summary>
internal sealed class ServerSettings
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <param name="file">The file, or null to keep the settings in memory.</param>
    public ServerSettings(string? file)
    {
        File = file;
        if (file is not null)
            Load(file);
    }

    /// <summary>The file, or null.</summary>
    public string? File { get; }

    /// <summary>Whether the last write reached the file (false while it could not be written).</summary>
    public bool LastWriteStored { get; private set; } = true;

    public string? Read(string key) => _values.TryGetValue(key, out string? value) ? value : null;

    /// <summary>Stores or removes a value; a file that cannot be written leaves the value in memory for the run.</summary>
    public void Write(string key, string? value)
    {
        if (value is null ? !_values.Remove(key) : _values.TryGetValue(key, out string? old) && old == value)
            return;
        if (value is not null)
            _values[key] = value;
        if (File is not null)
            LastWriteStored = Save(File);
    }

    private void Load(string file)
    {
        byte[] data;
        try
        {
            data = System.IO.File.ReadAllBytes(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // None yet, or unreadable: the application starts with its defaults.
        }

        try
        {
            var reader = new Utf8JsonReader(data, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string key = reader.GetString()!;
                if (!reader.Read())
                    return;
                if (reader.TokenType == JsonTokenType.String)
                    _values[key] = reader.GetString()!;
                else
                    reader.Skip();
            }
        }
        catch (JsonException)
        {
            // A file that is not ours: what was read before the error is kept, the rest is the application's defaults.
        }
    }

    private bool Save(string file)
    {
        string temporary = file + ".tmp";
        try
        {
            if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                foreach (KeyValuePair<string, string> pair in _values.OrderBy(p => p.Key, StringComparer.Ordinal))
                    writer.WriteString(pair.Key, pair.Value);
                writer.WriteEndObject();
            }

            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(buffer.WrittenSpan);
                stream.Flush(flushToDisk: true);
            }

            System.IO.File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
