using Fuju.Platform;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The file pickers of the browser the page is open in, as in WebAssembly (<c>WebWindow.FilePicker.cs</c>): the File
/// System Access API's where the browser has it (Chromium), otherwise an <c>&lt;input type="file"&gt;</c> to open and a
/// download to save.
/// </summary>
/// <remarks>
/// <para>
/// The page shows the picker when the application's request arrives, a round trip after the user's click or key; the
/// browser allows it for some time after the gesture (five seconds in Chromium, Firefox and WebKit). A picker asked for
/// later than that, or without a gesture, shows nothing and answers as cancelled, with a warning in the page's console.
/// The picker cannot be closed from the application: cancelling the token completes the task as cancelled, and what the
/// user then chooses is dropped. The bytes of the files go over the connection in chunks (<see cref="RemoteFiles"/>);
/// the items keep working while the page stays connected.
/// </para>
/// </remarks>
internal sealed partial class RemoteWindow : IPlatformFilePicker
{
    /// <inheritdoc/>
    /// <remarks>Open and save always (an <c>&lt;input type="file"&gt;</c> and a download where the browser has no File System Access API); a folder only with <c>showDirectoryPicker</c>.</remarks>
    public bool SupportsFilePicker(FilePickerKind kind) =>
        kind != FilePickerKind.Folder || (_platform.Services.FilePickers & WebFiles.Features.FolderPicker) != 0;

    /// <inheritdoc/>
    /// <remarks>A save picker without <c>showSaveFilePicker</c> answers as cancelled: saving there goes through <see cref="SaveAsync"/>, which offers a download.</remarks>
    public Task<StorageItem[]?> PickAsync(FilePickerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<StorageItem[]?>(cancellationToken);
        RemoteServices services = _platform.Services;
        if (_closed || services.HasEnded)
            return Task.FromCanceled<StorageItem[]?>(new CancellationToken(canceled: true));
        int startIn = request.StartIn switch
        {
            RemoteFileItem file when file.Services == services => file.HandleId,
            RemoteFolderItem folder when folder.Services == services => folder.HandleId,
            _ => 0,
        };
        int kind = request.Kind switch
        {
            FilePickerKind.Save => 1,
            FilePickerKind.Folder => 2,
            _ => 0,
        };
        string options = WebFilePickerOptions.Json(request);
        string accept = WebFilePickerOptions.Accept(request.Types);
        int id = services.BeginFile(cancellationToken, tellPageOnCancel: true, out Task<WebFiles.Answer> answer);
        bool multiple = request.AllowsMultiple;
        services.Send(w =>
        {
            w.Start(RemoteProtocol.FilePick).I32(id).U8(kind).U8(multiple ? 1 : 0).I32(startIn);
            RemoteServices.LongString(w, options);
            RemoteServices.LongString(w, accept);
        });
        GC.KeepAlive(request);
        return Picked(services, answer, request.Kind == FilePickerKind.Folder);
    }

    // The task completes on the UI thread, as the contract says, when the picker was asked for there.
    private static async Task<StorageItem[]?> Picked(RemoteServices services, Task<WebFiles.Answer> answer, bool folder)
    {
        try
        {
            return await RemoteFiles.ItemsAsync(services, answer, folder).ConfigureAwait(true);
        }
        catch (IOException) when (services.HasEnded)
        {
            throw new TaskCanceledException("The page is no longer connected.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// With <c>showSaveFilePicker</c>: asks where, then writes into the chosen file. Without it: <paramref name="write"/>
    /// writes into a download the page collects, which it offers under the suggested name once written and flushed; the
    /// returned file reads back what was saved and is read only. A download <paramref name="write"/> fails or the token
    /// cancels is not offered: nothing of it has reached the user's disk. The browser does not tell the page whether the
    /// user kept the download, so the result is never null for a cancel there.
    /// </remarks>
    public async Task<FileItem?> SaveAsync(FilePickerRequest request, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(write);
        RemoteServices services = _platform.Services;
        if ((services.FilePickers & WebFiles.Features.SavePicker) != 0)
        {
            StorageItem[]? chosen = await PickAsync(request, cancellationToken).ConfigureAwait(true);
            if (chosen is not [FileItem file, ..])
                return null;
            // As the contract's default writes a file: open, write, flush, dispose.
            Stream stream = await file.OpenWriteAsync(cancellationToken).ConfigureAwait(true);
            await using (stream.ConfigureAwait(true))
            {
                await write(stream, cancellationToken).ConfigureAwait(true);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(true);
            }

            return file;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_closed || services.HasEnded)
            throw new TaskCanceledException();
        string name = request.SuggestedName is { Length: > 0 } suggested ? suggested : "download";
        RemoteWriteStream download = await RemoteFiles.OpenWriteAsync(services, (w, id) =>
        {
            w.Start(RemoteProtocol.DownloadOpen).I32(id);
            RemoteServices.LongString(w, name);
        }, cancellationToken).ConfigureAwait(true);
        try
        {
            await write(download, cancellationToken).ConfigureAwait(true);
            await download.FlushAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            // Nothing is offered: the page drops what it collected.
            download.Abort();
            throw;
        }

        await download.DisposeAsync().ConfigureAwait(true);
        return new RemoteFileItem(services, new RemoteObject(services, download.Closed.Handle), name, writable: false);
    }
}
