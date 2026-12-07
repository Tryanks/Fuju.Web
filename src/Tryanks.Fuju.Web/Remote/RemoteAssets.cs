namespace Tryanks.Fuju.Web.Remote;

/// <summary>The files the package's build files put beside a desktop application for the page it serves.</summary>
internal static class RemoteAssets
{
    /// <summary>
    /// The fonts to register, in order: those <c>fuju-fonts.json</c> lists (the bundled interface font, then the
    /// application's <c>FujuWebFont</c> items), relative to <paramref name="directory"/>.
    /// </summary>
    public static List<string> FontFiles(string directory)
    {
        var files = new List<string>();
        string manifest = Path.Combine(directory, "fuju-fonts.json");
        if (!File.Exists(manifest))
            return files;
        var reader = new System.Text.Json.Utf8JsonReader(File.ReadAllBytes(manifest));
        if (!reader.Read() || reader.TokenType != System.Text.Json.JsonTokenType.StartArray)
            return files;
        while (reader.Read() && reader.TokenType == System.Text.Json.JsonTokenType.String)
        {
            string? url = reader.GetString();
            if (string.IsNullOrEmpty(url) || url.Contains("..", StringComparison.Ordinal))
                continue;
            string path = Path.Combine(directory, url.StartsWith("./", StringComparison.Ordinal) ? url[2..] : url);
            if (File.Exists(path))
                files.Add(path);
        }

        return files;
    }
}
