using Fuju.Platform;
using Tryanks.Fuju.NativeWeb.Interop;

namespace Tryanks.Fuju.NativeWeb;

/// <summary>
/// The browser's file pickers: the File System Access API's where the browser has it, otherwise an
/// <c>&lt;input type="file"&gt;</c> to open and a download to save.
/// </summary>
/// <remarks>
/// <para>
/// <b>With the File System Access API</b> (<c>showOpenFilePicker</c>, <c>showSaveFilePicker</c>,
/// <c>showDirectoryPicker</c>), the items wrap the browser's handles: files read and write, folders list their entries
/// and create files, and all of them can be remembered (<see cref="NativeWebPlatform"/> keeps them in IndexedDB).
/// <see cref="FilePickerRequest.StartIn"/> is passed when it is such an item. Without it, the open picker is a hidden
/// <c>&lt;input type="file"&gt;</c> (with <c>accept</c> and <c>multiple</c>) whose files are read only and cannot be
/// remembered; saving offers the content as a download (<see cref="SaveAsync"/>); there is no folder picker.
/// </para>
/// <para>
/// <b>When.</b> A browser shows a picker only while the page handles a click or a key press. The core asks for it
/// synchronously from the handler that runs for the event, and the page asks the browser before the call returns; a
/// picker asked for at any other time (after an <c>await</c>, from a timer) shows nothing and returns as cancelled, with
/// a warning in the console. The browser's picker cannot be closed from the page: cancelling the token completes the
/// task as cancelled at once, and what the user chooses afterwards is ignored. A browser without the
/// <c>&lt;input&gt;</c>'s <c>cancel</c> event never answers when the user cancels that picker. The title is not shown:
/// the browser's pickers have none.
/// </para>
/// </remarks>
internal sealed partial class NativeWebWindow : IPlatformFilePicker
{
    /// <inheritdoc />
    /// <remarks>
    /// Open and save always (an <c>&lt;input type="file"&gt;</c> and a download where the File System Access API is
    /// missing); a folder only with <c>showDirectoryPicker</c>.
    /// </remarks>
    public bool SupportsFilePicker(FilePickerKind kind) =>
        kind != FilePickerKind.Folder || (_platform.Files.Supported & NativeWebFiles.Features.FolderPicker) != 0;

    /// <inheritdoc />
    /// <remarks>
    /// A save picker without <c>showSaveFilePicker</c> answers as cancelled: saving there goes through
    /// <see cref="SaveAsync"/>, which offers a download.
    /// </remarks>
    public unsafe Task<StorageItem[]?> PickAsync(FilePickerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<StorageItem[]?>(cancellationToken);
        if (_closed || _platform.IsStopped)
            return Task.FromCanceled<StorageItem[]?>(new CancellationToken(canceled: true));
        NativeWebFiles files = _platform.Files;
        int startIn = request.StartIn is IWebHandleItem start ? start.HandleId : 0;
        string options = NativeWebFilePickerOptions.Json(request);
        string accept = NativeWebFilePickerOptions.Accept(request.Types);
        int kind = request.Kind switch
        {
            FilePickerKind.Save => 1,
            FilePickerKind.Folder => 2,
            _ => 0,
        };
        int id = files.Begin(cancellationToken, out Task<NativeWebFiles.Answer> answer);
        fixed (char* o = options)
        fixed (char* a = accept)
            Browser.fuju_nativeweb_file_pick(id, kind, request.AllowsMultiple ? 1 : 0, o, options.Length, a, accept.Length, startIn);
        Task<StorageItem[]?> items = files.ItemsAsync(answer, folder: request.Kind == FilePickerKind.Folder);
        GC.KeepAlive(request.StartIn);
        return items;
    }

    /// <inheritdoc />
    /// <remarks>
    /// <para>
    /// With <c>showSaveFilePicker</c>: asks where, then writes into the chosen file, which the application can write again.
    /// </para>
    /// <para>
    /// Without it: <paramref name="write"/> writes into memory, and the content is offered as a download under the
    /// suggested name, which the browser saves where it saves downloads or asks where, as the user has set it. The
    /// returned file holds what was written and is read only. The browser does not tell the page whether the user kept
    /// the download, so the result is never null for a cancel there. Where <paramref name="write"/> completes without
    /// waiting, the download starts while the page still handles the click.
    /// </para>
    /// </remarks>
    public async Task<FileItem?> SaveAsync(FilePickerRequest request, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(write);
        if ((_platform.Files.Supported & NativeWebFiles.Features.SavePicker) != 0)
        {
            StorageItem[]? chosen = await PickAsync(request, cancellationToken).ConfigureAwait(true);
            if (chosen is not [FileItem file, ..])
                return null;
            Stream stream = await file.OpenWriteAsync(cancellationToken).ConfigureAwait(true);
            await using (stream.ConfigureAwait(true))
            {
                await write(stream, cancellationToken).ConfigureAwait(true);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(true);
            }

            return file;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_closed || _platform.IsStopped)
            throw new TaskCanceledException();
        byte[] content;
        using (var buffer = new MemoryStream())
        {
            await write(buffer, cancellationToken).ConfigureAwait(true);
            content = buffer.ToArray();
        }

        cancellationToken.ThrowIfCancellationRequested();
        string name = request.SuggestedName is { Length: > 0 } suggested ? suggested : "download";
        Download(name, content);
        return new WebDownloadedFileItem(name, content);
    }

    private static unsafe void Download(string name, byte[] content)
    {
        fixed (char* n = name)
        fixed (byte* data = content)
            Browser.fuju_nativeweb_file_download(n, name.Length, data, content.Length);
    }
}
