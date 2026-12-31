using Fuju.Platform;

namespace Tryanks.Fuju.Web;

/// <summary>The two formats a browser supplies on a paste, and their availability without requesting the data.</summary>
internal enum ClipboardRead : byte
{
    Text,
    Html,
    HasText,
    HasHtml,
}

/// <summary>The same clipboard contract in the page and across the socket.</summary>
internal abstract class BrowserClipboard : IClipboard
{
    protected abstract ValueTask<string?> Read(ClipboardRead kind, CancellationToken cancellationToken);

    public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default) =>
        GetFormatAsync("text/plain", cancellationToken);

    public ValueTask<string?> GetFormatAsync(string mimeType, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(mimeType);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<string?>(cancellationToken);
        return Format(mimeType) is { } kind ? Read(kind, cancellationToken) : ValueTask.FromResult<string?>(null);
    }

    public async ValueTask<bool> HasFormatAsync(string mimeType, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(mimeType);
        cancellationToken.ThrowIfCancellationRequested();
        if (Format(mimeType) is not { } kind)
            return false;
        return await Read(kind == ClipboardRead.Html ? ClipboardRead.HasHtml : ClipboardRead.HasText,
            cancellationToken).ConfigureAwait(true) == "1";
    }

    private static ClipboardRead? Format(string mimeType)
    {
        ReadOnlySpan<char> name = mimeType.AsSpan();
        int separator = name.IndexOf(';');
        if (separator >= 0)
            name = name[..separator];
        name = name.Trim();
        if (name.Equals("text/html", StringComparison.OrdinalIgnoreCase))
            return ClipboardRead.Html;
        return name.Equals("text/plain", StringComparison.OrdinalIgnoreCase) ? ClipboardRead.Text : null;
    }

    /// <inheritdoc/>
    public bool SupportsFiles => true;

    /// <summary>
    /// The files of the paste the user has just made. A browser gives a page files only with its <c>paste</c> event, and
    /// has no means to write them, so <see cref="IClipboard.SetFilesAsync"/> stays false.
    /// </summary>
    public ValueTask<StorageItem[]?> GetFilesAsync(CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<StorageItem[]?>(cancellationToken) : ReadFiles(cancellationToken);

    protected abstract ValueTask<StorageItem[]?> ReadFiles(CancellationToken cancellationToken);

    public abstract ValueTask<bool> SetTextAsync(string text);

    public abstract ValueTask<bool> SetContentAsync(ClipboardContent content);
}
