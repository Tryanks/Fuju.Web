using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Interop;

namespace Tryanks.Fuju.NativeWeb;

/// <summary>
/// The page's clipboard for text, and HTML beside it.
/// </summary>
/// <remarks>
/// <para>
/// In a secure context the asynchronous Clipboard API does the work (<c>navigator.clipboard.readText</c> and
/// <c>writeText</c>); browsers allow it while the page handles user input, and some ask the user first (Firefox
/// shows a paste prompt, Chrome a permission prompt for reading).
/// </para>
/// <para>
/// Pages served over plain HTTP have no asynchronous Clipboard API. There, writing goes through
/// <c>document.execCommand('copy')</c>, whose <c>copy</c> event this platform answers with the text, and reading
/// works only from the handler of a key press: the key keeps its default action, the browser's own paste follows
/// in the same task, and its <c>paste</c> event carries the clipboard's text. <see cref="GetTextAsync"/> called
/// at any other time returns <see langword="null"/> there.
/// </para>
/// <para>
/// Content with <c>text/html</c> is written as one clipboard item of <c>text/plain</c> and <c>text/html</c>
/// (<c>navigator.clipboard.write</c>); over plain HTTP the copy event carries both. Browsers refuse most other types,
/// so content's other formats are not written.
/// </para>
/// </remarks>
internal sealed unsafe class NativeWebClipboard : IClipboard
{
    private readonly Dictionary<int, TaskCompletionSource<string?>> _reads = [];
    private readonly Dictionary<int, TaskCompletionSource<bool>> _writes = [];
    private int _nextRequest;

    public NativeWebClipboard(NativeWebPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(platform);
    }

    /// <inheritdoc />
    public ValueTask<string?> GetTextAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<string?>(cancellationToken);
        int request = ++_nextRequest;
        if (Browser.fuju_nativeweb_clipboard_read(request) < 0)
            return ValueTask.FromResult<string?>(null);
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reads.Add(request, completion);
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(static state =>
            {
                var (clipboard, id) = ((NativeWebClipboard, int))state!;
                if (clipboard._reads.Remove(id, out TaskCompletionSource<string?>? pending))
                    pending.TrySetCanceled();
            }, (this, request));
        }
        return new ValueTask<string?>(completion.Task);
    }

    /// <inheritdoc />
    public ValueTask<bool> SetTextAsync(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int request = ++_nextRequest;
        int result;
        fixed (char* chars = text)
            result = Browser.fuju_nativeweb_clipboard_write(request, chars, text.Length);
        if (result != 0)
            return ValueTask.FromResult(result > 0);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _writes.Add(request, completion);
        return new ValueTask<bool>(completion.Task);
    }

    /// <inheritdoc />
    public ValueTask<bool> SetContentAsync(ClipboardContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string? html = content.Get("text/html");
        if (html is null)
            return SetTextAsync(content.Text); // Browsers write no other type but text/plain and text/html.
        string text = content.Text;
        int request = ++_nextRequest;
        int result;
        fixed (char* chars = text)
        fixed (char* markup = html)
            result = Browser.fuju_nativeweb_clipboard_write_html(request, chars, text.Length, markup, html.Length);
        if (result != 0)
            return ValueTask.FromResult(result > 0);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _writes.Add(request, completion);
        return new ValueTask<bool>(completion.Task);
    }

    /// <summary>A clipboard request finished. Status 0: refused or empty; 1: text read; 2: text written.</summary>
    internal void Complete(int request, int status, ReadOnlySpan<char> text)
    {
        if (_reads.Remove(request, out TaskCompletionSource<string?>? read))
            read.TrySetResult(status == 1 ? new string(text) : null);
        else if (_writes.Remove(request, out TaskCompletionSource<bool>? write))
            write.TrySetResult(status == 2);
    }
}
