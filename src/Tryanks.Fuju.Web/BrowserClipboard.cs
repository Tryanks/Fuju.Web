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
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<StorageItem[]?>(cancellationToken) : ReadFiles(image: false, cancellationToken);

    /// <summary>The files of the paste just made, or, for <paramref name="image"/>, the clipboard's image as one PNG file.</summary>
    protected abstract ValueTask<StorageItem[]?> ReadFiles(bool image, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the clipboard carries images: read from a paste the user makes, in any context, and at other times, as
    /// written, through the asynchronous Clipboard API, which a page over plain HTTP does not have.
    /// </summary>
    public bool SupportsImages => true;

    public ValueTask<byte[]?> GetImageAsync(CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<byte[]?>(cancellationToken) : ReadImage(cancellationToken);

    private async ValueTask<byte[]?> ReadImage(CancellationToken cancellationToken)
    {
        try
        {
            return await ReadFiles(image: true, cancellationToken).ConfigureAwait(true) is [FileItem png, ..]
                ? await png.ReadAllBytesAsync(cancellationToken).ConfigureAwait(true)
                : null;
        }
        catch (IOException)
        {
            return null; // The page went away while it was read.
        }
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', (byte)'\r', (byte)'\n', 0x1A, (byte)'\n'];

    public ValueTask<bool> SetImageAsync(ReadOnlyMemory<byte> png) =>
        png.Span.StartsWith(PngSignature) ? WriteImage(png) : ValueTask.FromResult(false);

    protected abstract ValueTask<bool> WriteImage(ReadOnlyMemory<byte> png);

    public abstract ValueTask<bool> SetTextAsync(string text);

    public abstract ValueTask<bool> SetContentAsync(ClipboardContent content);
}
