using Fuju.Platform;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The clipboard of the browser a page is open in, for that page's windows: text, HTML beside it, and the
/// files of a paste, as <see cref="WebClipboard"/> has them in WebAssembly.
/// </summary>
/// <remarks>
/// <para>
/// <b>Writing.</b> The page writes when the application's request arrives, which is a round trip after the user's key or
/// click. Browsers let a page write the clipboard for some time after the user's gesture (its transient activation, five
/// seconds in Chromium, Firefox and WebKit), so a copy the application makes while it handles the key or the click
/// succeeds. In a secure context (the page on the loopback address) the page uses the asynchronous Clipboard API
/// (<c>navigator.clipboard.write</c> with <c>text/plain</c> and <c>text/html</c>, or <c>writeText</c>), and where the
/// browser refuses it, <c>document.execCommand('copy')</c>. Over plain HTTP from another computer only the latter exists:
/// Chromium and Firefox write through it, WebKit refuses. A write the browser refuses, or one made after the gesture's
/// time, returns <see langword="false"/>.
/// </para>
/// <para>
/// <b>Reading.</b> A paste the user starts (Ctrl+V, or Command+V) is answered from the browser's own <c>paste</c> event,
/// which carries the clipboard's text: the key reaches the application, which reads the clipboard, and the page answers
/// with what the event carried, with no prompt and in any context. A read at another time asks
/// <c>navigator.clipboard.readText</c>, which Chromium answers once the user allows it, Firefox after the user confirms
/// a paste prompt, and WebKit only from its own paste button; over plain HTTP it does not exist and the read returns
/// <see langword="null"/>. The page answers in parts, so text of any length up to
/// <see cref="RemoteServices.MaxClipboardChars"/> arrives whole.
/// </para>
/// <para>
/// <b>Files.</b> The page keeps the files of a paste for five seconds, or until the next key or click, and sends their
/// names when the application asks (<see cref="RemoteServices.MaxAnswerChars"/> at most). Their bytes stay in the
/// browser until the application reads an item, chunk by chunk as from a file picker (<see cref="RemoteFiles"/>), and
/// the page lets go of a file once the application holds its item no longer. Nothing is stored on the application's side.
/// </para>
/// </remarks>
internal sealed class RemoteClipboard(RemoteServices services) : BrowserClipboard
{
    /// <inheritdoc/>
    protected override ValueTask<string?> Read(ClipboardRead kind, CancellationToken cancellationToken)
    {
        return services.HasEnded ? ValueTask.FromResult<string?>(null) : new ValueTask<string?>(services.ReadClipboard(kind, cancellationToken));
    }

    /// <inheritdoc/>
    protected override async ValueTask<StorageItem[]?> ReadFiles(CancellationToken cancellationToken)
    {
        if (services.HasEnded)
            return null;
        int request = services.BeginFile(cancellationToken, tellPageOnCancel: true, out Task<WebFiles.Answer> answer);
        services.Send(w => w.Start(RemoteProtocol.ClipboardFiles).I32(request));
        try
        {
            return await RemoteFiles.ItemsAsync(services, answer).ConfigureAwait(true);
        }
        catch (IOException)
        {
            return null; // The page went away, or could not list them: there is nothing to paste.
        }
    }

    /// <inheritdoc/>
    public override ValueTask<bool> SetTextAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return services.HasEnded ? ValueTask.FromResult(false) : new ValueTask<bool>(services.WriteClipboard(text, null));
    }

    /// <inheritdoc/>
    public override ValueTask<bool> SetContentAsync(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        // Browsers write no other type but text/plain and text/html.
        return services.HasEnded ? ValueTask.FromResult(false) : new ValueTask<bool>(services.WriteClipboard(content.Text, content.Get("text/html")));
    }
}
