using System.Text;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>The head of an HTTP/1.1 request: what the server needs of it, read without a web server.</summary>
internal sealed class HttpRequest
{
    private readonly Dictionary<string, string> _headers;
    private readonly string _query;

    private HttpRequest(string method, string path, string query, Dictionary<string, string> headers)
    {
        Method = method;
        Path = path;
        _query = query;
        _headers = headers;
    }

    public string Method { get; }

    /// <summary>The path, without the query.</summary>
    public string Path { get; }

    /// <summary>A header's value (the first of its name), or null.</summary>
    public string? Header(string name) => _headers.TryGetValue(name, out string? value) ? value : null;

    /// <summary>A query parameter's value, decoded, or null.</summary>
    public string? Query(string name)
    {
        foreach (string part in _query.Split('&'))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            string key = equals < 0 ? part : part[..equals];
            if (key == name)
                return Uri.UnescapeDataString(equals < 0 ? "" : part[(equals + 1)..].Replace('+', ' '));
        }

        return null;
    }

    /// <summary>Reads a request's head from <paramref name="stream"/>; null when it is not one.</summary>
    public static async Task<HttpRequest?> ReadAsync(Stream stream, int maxLength, CancellationToken cancellation)
    {
        var buffer = new byte[maxLength];
        int length = 0;
        int end = -1;
        while (end < 0)
        {
            if (length == buffer.Length)
                return null;
            int read = await stream.ReadAsync(buffer.AsMemory(length), cancellation).ConfigureAwait(false);
            if (read == 0)
                return null;
            int from = Math.Max(0, length - 3);
            length += read;
            end = buffer.AsSpan(from, length - from).IndexOf("\r\n\r\n"u8);
            if (end >= 0)
                end += from;
        }

        return Parse(Encoding.Latin1.GetString(buffer, 0, end));
    }

    /// <summary>Parses a request's head (without the empty line that ends it).</summary>
    internal static HttpRequest? Parse(string head)
    {
        string[] lines = head.Split("\r\n");
        string[] start = lines[0].Split(' ');
        if (start.Length != 3 || !start[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || !start[1].StartsWith('/'))
            return null;
        string target = start[1];
        int question = target.IndexOf('?', StringComparison.Ordinal);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
                return null;
            headers.TryAdd(lines[i][..colon].Trim(), lines[i][(colon + 1)..].Trim());
        }

        return new HttpRequest(start[0], question < 0 ? target : target[..question], question < 0 ? "" : target[(question + 1)..], headers);
    }
}
