using Tryanks.Fuju.NativeWeb.Interop;

namespace Tryanks.Fuju.NativeWeb;

/// <summary>
/// The page's side of files: requests to <c>fuju_nativeweb.lib.js</c> (pickers, reads, writes, folder listings, remembered
/// handles) and their answers, which arrive through <see cref="Browser.Callbacks.File"/>.
/// </summary>
/// <remarks>
/// The page holds the browser's objects (a <c>FileSystemHandle</c>, a <c>File</c> from an <c>&lt;input&gt;</c>, an open
/// writable) in a table, and C# holds them by number. A request is a number too; cancelling it completes its task as
/// cancelled at once and tells the page to drop the answer, since nothing the browser shows can be closed from the page.
/// </remarks>
internal sealed class NativeWebFiles
{
    /// <summary>The start of the tokens of <see cref="StorageItem.Remember"/> that name a stored handle.</summary>
    internal const string TokenPrefix = "browser-handle:";

    private readonly NativeWebPlatform _platform;
    private readonly Dictionary<int, Pending> _pending = [];
    private int _nextRequest;
    private Features? _features;

    public NativeWebFiles(NativeWebPlatform platform) => _platform = platform;

    /// <summary>The parts of the File System Access API the page has.</summary>
    [Flags]
    internal enum Features
    {
        None = 0,
        OpenPicker = 1,
        SavePicker = 2,
        FolderPicker = 4,
    }

    /// <summary>What the page offers, asked once: it does not change while the page runs.</summary>
    public Features Supported => _features ??= (Features)Browser.fuju_nativeweb_file_features();

    /// <summary>The IndexedDB database the application's remembered handles are kept in, named after the application.</summary>
    internal string Database => _platform.StorageName("files");

    /// <summary>An answer of the page.</summary>
    internal readonly struct Answer(int status, int handle, double number, string text)
    {
        /// <summary>0 done, 1 nothing (cancelled, gone), below 0 an error.</summary>
        public int Status { get; } = status;

        /// <summary>The page's number for what the answer holds: bytes, a writable.</summary>
        public int Handle { get; } = handle;

        /// <summary>A size.</summary>
        public double Number { get; } = number;

        /// <summary>Items, or an error's message.</summary>
        public string Text { get; } = text;
    }

    /// <summary>Starts a request: its number, which the call into the page takes, and the task the answer completes.</summary>
    public int Begin(CancellationToken cancellationToken, out Task<Answer> answer)
    {
        int request = ++_nextRequest;
        var pending = new Pending(new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously));
        _pending.Add(request, pending);
        if (cancellationToken.CanBeCanceled)
        {
            pending.Registration = cancellationToken.Register(static state =>
            {
                var (files, id, token) = ((NativeWebFiles, int, CancellationToken))state!;
                files.Cancel(id, token);
            }, (this, request, cancellationToken));
        }

        answer = pending.Completion.Task;
        return request;
    }

    private void Cancel(int request, CancellationToken token)
    {
        if (!_pending.Remove(request, out Pending? pending))
            return;
        if (!_platform.IsDisconnected)
            Browser.fuju_nativeweb_file_cancel(request);
        pending.Completion.TrySetCanceled(token);
    }

    /// <summary>The page answered a request.</summary>
    internal void Complete(int request, int status, int handle, double number, ReadOnlySpan<char> text)
    {
        if (!_pending.Remove(request, out Pending? pending))
            return;
        pending.Registration.Dispose();
        pending.Completion.TrySetResult(new Answer(status, handle, number, text.IsEmpty ? "" : new string(text)));
    }

    /// <summary>Cancels every request: the platform is going.</summary>
    internal void CancelAll()
    {
        foreach (Pending pending in _pending.Values)
        {
            pending.Registration.Dispose();
            pending.Completion.TrySetCanceled();
        }

        _pending.Clear();
    }

    /// <summary>Throws the exception an error answer stands for.</summary>
    internal static void ThrowIfFailed(in Answer answer, bool folder = false)
    {
        if (answer.Status >= 0)
            return;
        string message = answer.Text.Length > 0 ? answer.Text : "The browser refused the file operation.";
        throw answer.Status switch
        {
            -2 => new UnauthorizedAccessException(message),
            -3 when folder => new DirectoryNotFoundException(message),
            -3 => new FileNotFoundException(message),
            _ => new IOException(message),
        };
    }

    /// <summary>
    /// The items of an answer: entries separated by NUL, each a kind (<c>f</c> a file handle, <c>d</c> a folder
    /// handle, <c>b</c> a file without a handle), the page's number for it, <c>/</c> and the name.
    /// </summary>
    internal StorageItem[] Items(string text)
    {
        var items = new List<StorageItem>();
        foreach (Range range in text.AsSpan().Split('\0'))
        {
            ReadOnlySpan<char> entry = text.AsSpan()[range];
            int slash = entry.IndexOf('/');
            if (entry.Length < 3 || slash < 2 || !int.TryParse(entry[1..slash], out int id))
                continue;
            string name = entry[(slash + 1)..] is { Length: > 0 } n ? new string(n) : "file";
            var reference = new BrowserObject(_platform, id);
            items.Add(entry[0] switch
            {
                'd' => new WebFolderItem(this, reference, name),
                'f' => new WebHandleFileItem(this, reference, name),
                _ => new WebBlobFileItem(this, reference, name),
            });
        }

        return [.. items];
    }

    /// <summary>Reads a file held by number into a new array.</summary>
    internal async Task<byte[]> ReadAsync(int id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int request = Begin(cancellationToken, out Task<Answer> task);
        Browser.fuju_nativeweb_file_read(request, id);
        Answer answer = await task.ConfigureAwait(true);
        ThrowIfFailed(answer);
        if (answer.Number > Array.MaxLength)
        {
            Browser.fuju_nativeweb_file_release(answer.Handle);
            throw new IOException("The file is too large to read into memory.");
        }

        return Take(answer.Handle, (int)answer.Number);
    }

    /// <summary>Copies the bytes a read left in the page into a new array.</summary>
    private static unsafe byte[] Take(int id, int length)
    {
        byte[] bytes = GC.AllocateUninitializedArray<byte>(length);
        fixed (byte* destination = bytes)
            Browser.fuju_nativeweb_file_take(id, destination, bytes.Length);
        return bytes;
    }

    /// <summary>The items a request answers with, or null when it answered nothing.</summary>
    internal async Task<StorageItem[]?> ItemsAsync(Task<Answer> task, bool folder = false)
    {
        Answer answer = await task.ConfigureAwait(true);
        ThrowIfFailed(answer, folder);
        if (answer.Status != 0)
            return null;
        StorageItem[] items = Items(answer.Text);
        return items.Length == 0 ? null : items;
    }

    /// <summary>
    /// A token for a handle: stored in the application's IndexedDB database under a new key, which the token carries.
    /// Null when the page cannot store it.
    /// </summary>
    internal unsafe string? Remember(int id)
    {
        if (_platform.IsDisconnected)
            return null;
        string key = Guid.NewGuid().ToString("N");
        string database = Database;
        int stored;
        fixed (char* k = key)
        fixed (char* d = database)
            stored = Browser.fuju_nativeweb_file_remember(id, k, key.Length, d, database.Length);
        return stored != 0 ? TokenPrefix + key : null;
    }

    /// <summary>The item a token of <see cref="Remember"/> names, or null.</summary>
    internal async Task<StorageItem?> RestoreAsync(string token, CancellationToken cancellationToken)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal) || _platform.IsDisconnected)
            return null;
        cancellationToken.ThrowIfCancellationRequested();
        Answer answer = await Restore(token[TokenPrefix.Length..], cancellationToken).ConfigureAwait(true);
        if (answer.Status != 0 || Items(answer.Text) is not [IWebHandleItem item and StorageItem restored])
            return null;
        item.Token = token;
        return restored;
    }

    private unsafe Task<Answer> Restore(string key, CancellationToken cancellationToken)
    {
        string database = Database;
        int request = Begin(cancellationToken, out Task<Answer> task);
        fixed (char* k = key)
        fixed (char* d = database)
            Browser.fuju_nativeweb_file_restore(request, k, key.Length, d, database.Length);
        return task;
    }

    private sealed class Pending(TaskCompletionSource<Answer> completion)
    {
        public TaskCompletionSource<Answer> Completion { get; } = completion;

        public CancellationTokenRegistration Registration { get; set; }
    }
}

/// <summary>A browser object the page holds for C#, let go of when C# no longer refers to it.</summary>
internal sealed class BrowserObject(NativeWebPlatform platform, int id)
{
    public int Id { get; } = id;

    ~BrowserObject()
    {
        // Finalizers run on the page's one thread in the browser runtime.
        if (!platform.IsDisconnected)
            Browser.fuju_nativeweb_file_release(Id);
    }
}

/// <summary>An item over a <c>FileSystemHandle</c>, which can be remembered and started in.</summary>
internal interface IWebHandleItem
{
    /// <summary>The page's number for the handle.</summary>
    int HandleId { get; }

    /// <summary>The token <see cref="StorageItem.Remember"/> gave or the item was restored from, if any.</summary>
    string? Token { get; set; }
}

/// <summary>
/// A file the File System Access API gave (<c>FileSystemFileHandle</c>): read through <c>getFile()</c>, written through
/// <c>createWritable()</c>, after the browser's permission prompt where the page does not have access yet.
/// </summary>
/// <remarks>
/// <para>
/// Reading loads the whole file into memory and returns a <see cref="MemoryStream"/> over it. Writing returns a stream
/// that sends each write to the browser's writable stream, which writes into a temporary file and replaces the file
/// with it when the stream is disposed. Use the asynchronous methods: <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>
/// completes when the browser has written, <see cref="Stream.FlushAsync(CancellationToken)"/> when everything written
/// so far has, and <see cref="Stream.DisposeAsync"/> when the file is saved, each throwing the browser's error. The
/// synchronous <see cref="Stream.Write(ReadOnlySpan{byte})"/> queues the bytes and returns, its error surfacing at the
/// next asynchronous call; <see cref="Stream.Flush"/> does nothing; <see cref="Stream.Dispose()"/> saves the file
/// without waiting, and an error then goes unreported. The page cannot wait for the browser on its one thread.
/// </para>
/// <para>
/// A file that was opened (not saved) has read access only: its first write asks the user, which the browser allows
/// only shortly after a click or a key press, so write it from an input handler. Outside one the write throws
/// <see cref="UnauthorizedAccessException"/>. A remembered item restored in a later run asks the same way on its first
/// read or write.
/// </para>
/// </remarks>
internal sealed class WebHandleFileItem(NativeWebFiles files, BrowserObject handle, string name) : FileItem(name, null), IWebHandleItem
{
    public int HandleId => handle.Id;

    public string? Token { get; set; }

    public override bool CanWrite => true;

    public override Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) => Read(cancellationToken);

    private async Task<Stream> Read(CancellationToken cancellationToken)
    {
        byte[] bytes = await files.ReadAsync(handle.Id, cancellationToken).ConfigureAwait(true);
        GC.KeepAlive(handle);
        return new MemoryStream(bytes, writable: false);
    }

    public override async Task<Stream> OpenWriteAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int request = files.Begin(cancellationToken, out Task<NativeWebFiles.Answer> task);
        Browser.fuju_nativeweb_file_write_open(request, handle.Id);
        NativeWebFiles.Answer answer = await task.ConfigureAwait(true);
        NativeWebFiles.ThrowIfFailed(answer);
        GC.KeepAlive(handle);
        return new WebWriteStream(files, answer.Handle);
    }

    public override string? Remember() => Token ??= files.Remember(handle.Id);
}

/// <summary>
/// A file the browser gave without a handle (a <c>File</c> from an <c>&lt;input type="file"&gt;</c>): read only, and
/// not kept across runs. Reading loads the whole file into memory.
/// </summary>
internal sealed class WebBlobFileItem(NativeWebFiles files, BrowserObject file, string name) : FileItem(name, null)
{
    public override bool CanWrite => false;

    public override Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) => Read(cancellationToken);

    private async Task<Stream> Read(CancellationToken cancellationToken)
    {
        byte[] bytes = await files.ReadAsync(file.Id, cancellationToken).ConfigureAwait(true);
        GC.KeepAlive(file);
        return new MemoryStream(bytes, writable: false);
    }

    public override Task<Stream> OpenWriteAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<Stream>(new UnauthorizedAccessException("The browser gave " + Name + " for reading only."));
}

/// <summary>
/// A file saved as a download: its content as it was written, read only. The browser does not tell the page whether the
/// user kept the download, nor where it went.
/// </summary>
internal sealed class WebDownloadedFileItem(string name, byte[] content) : FileItem(name, null)
{
    public override bool CanWrite => false;

    public override Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested
            ? Task.FromCanceled<Stream>(cancellationToken)
            : Task.FromResult<Stream>(new MemoryStream(content, writable: false));

    public override Task<Stream> OpenWriteAsync(CancellationToken cancellationToken = default) =>
        Task.FromException<Stream>(new UnauthorizedAccessException(Name + " was saved as a download, which the page cannot write again."));
}

/// <summary>
/// A folder the File System Access API gave (<c>FileSystemDirectoryHandle</c>), chosen with write access: it lists its
/// entries and creates files.
/// </summary>
internal sealed class WebFolderItem(NativeWebFiles files, BrowserObject handle, string name) : FolderItem(name, null), IWebHandleItem
{
    public int HandleId => handle.Id;

    public string? Token { get; set; }

    public override async IAsyncEnumerable<StorageItem> GetItemsAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int request = files.Begin(cancellationToken, out Task<NativeWebFiles.Answer> task);
        Browser.fuju_nativeweb_folder_list(request, handle.Id);
        StorageItem[] items = await files.ItemsAsync(task, folder: true).ConfigureAwait(true) ?? [];
        GC.KeepAlive(handle);
        foreach (StorageItem item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    public override async Task<FileItem> CreateFileAsync(string name, CancellationToken cancellationToken = default)
    {
        ValidateName(name);
        cancellationToken.ThrowIfCancellationRequested();
        StorageItem[]? items = await files.ItemsAsync(Create(name, cancellationToken), folder: true).ConfigureAwait(true);
        GC.KeepAlive(handle);
        return items is [FileItem file, ..] ? file : throw new IOException("The browser did not create " + name + ".");
    }

    private unsafe Task<NativeWebFiles.Answer> Create(string name, CancellationToken cancellationToken)
    {
        int request = files.Begin(cancellationToken, out Task<NativeWebFiles.Answer> task);
        fixed (char* text = name)
            Browser.fuju_nativeweb_folder_create_file(request, handle.Id, text, name.Length);
        return task;
    }

    public override string? Remember() => Token ??= files.Remember(handle.Id);
}

/// <summary>
/// Writes into a browser writable stream (<c>FileSystemWritableFileStream</c>); see <see cref="WebHandleFileItem"/>
/// for what the synchronous methods do.
/// </summary>
internal sealed class WebWriteStream(NativeWebFiles files, int id) : Stream
{
    private long _written;
    private bool _closed;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => !_closed;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _written;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override unsafe void Write(ReadOnlySpan<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        fixed (byte* data = buffer)
            Browser.fuju_nativeweb_writable_write(0, id, data, buffer.Length);
        _written += buffer.Length;
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override unsafe ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_closed)
            return ValueTask.FromException(new ObjectDisposedException(nameof(WebWriteStream)));
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        int request = files.Begin(cancellationToken, out Task<NativeWebFiles.Answer> task);
        fixed (byte* data = buffer.Span)
            Browser.fuju_nativeweb_writable_write(request, id, data, buffer.Length);
        _written += buffer.Length;
        return new ValueTask(Settle(task));
    }

    public override void Flush()
    {
    }

    public override Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_closed || cancellationToken.IsCancellationRequested)
            return cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;
        int request = files.Begin(cancellationToken, out Task<NativeWebFiles.Answer> task);
        Browser.fuju_nativeweb_writable_flush(request, id);
        return Settle(task);
    }

    public override async ValueTask DisposeAsync()
    {
        if (_closed)
            return;
        _closed = true;
        int request = files.Begin(CancellationToken.None, out Task<NativeWebFiles.Answer> task);
        Browser.fuju_nativeweb_writable_close(request, id);
        await Settle(task).ConfigureAwait(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (!_closed && disposing)
        {
            _closed = true;
            Browser.fuju_nativeweb_writable_close(0, id);
        }

        base.Dispose(disposing);
    }

    private static async Task Settle(Task<NativeWebFiles.Answer> task) => NativeWebFiles.ThrowIfFailed(await task.ConfigureAwait(true));

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
