namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// The files a page's pickers, drops and pastes give: each is a handle the page keeps (a <c>File</c>, or a File System
/// Access handle) while the application holds the item and the connection lasts, and the application reads and writes it
/// through the page, in chunks.
/// </summary>
/// <remarks>
/// <para>
/// <b>Reading</b> opens a snapshot of the file in the page (its size is the stream's length) and asks for chunks of
/// <see cref="RemoteProtocol.FileChunk"/> bytes as the stream is read, <see cref="ReadAhead"/> at most at a time: the
/// page sends nothing it was not asked for, and the application holds no more than it asked for. The stream seeks.
/// <b>Writing</b> sends chunks of up to <see cref="WriteChunk"/> bytes and waits for the page to have written the oldest
/// once <see cref="WritesAhead"/> are on the way, so neither side buffers more than that.
/// </para>
/// <para>
/// A file cannot be remembered for a later run (<see cref="StorageItem.Remember"/> returns <see langword="null"/>): the
/// handle belongs to one page. When the connection ends, pending and later reads and writes fail with an
/// <see cref="IOException"/>.
/// </para>
/// </remarks>
internal static class RemoteFiles
{
    /// <summary>How many chunks a read stream asks for ahead of what has been read.</summary>
    internal const int ReadAhead = 4;

    /// <summary>The largest chunk a write stream sends.</summary>
    internal const int WriteChunk = 256 * 1024;

    /// <summary>How many chunks a write stream sends before the page has written the oldest.</summary>
    internal const int WritesAhead = 4;

    /// <summary>The items of a file answer: entries of a kind (d, f or b), the page's handle and the name, apart by NUL.</summary>
    internal static StorageItem[] Items(RemoteServices services, string text)
    {
        var items = new List<StorageItem>();
        foreach (Range range in text.AsSpan().Split('\0'))
        {
            ReadOnlySpan<char> entry = text.AsSpan()[range];
            int slash = entry.IndexOf('/');
            if (entry.Length < 3 || slash < 2 || !int.TryParse(entry[1..slash], out int id))
                continue;
            string name = entry[(slash + 1)..] is { Length: > 0 } n ? new string(n) : "file";
            var held = new RemoteObject(services, id);
            items.Add(entry[0] switch
            {
                'd' => new RemoteFolderItem(services, held, name),
                'f' => new RemoteFileItem(services, held, name, writable: true),
                _ => new RemoteFileItem(services, held, name, writable: false),
            });
        }

        return [.. items];
    }

    /// <summary>What a request for items answered: the items, null when cancelled; throws what failed.</summary>
    internal static async Task<StorageItem[]?> ItemsAsync(RemoteServices services, Task<WebFiles.Answer> task, bool folder = false)
    {
        WebFiles.Answer answer = await task.ConfigureAwait(false);
        WebFiles.ThrowIfFailed(answer, folder);
        if (answer.Status != 0)
            return null;
        StorageItem[] items = Items(services, answer.Text);
        return items.Length == 0 ? null : items;
    }

    internal static void ThrowIfEnded(RemoteServices services)
    {
        if (services.HasEnded)
            throw new IOException("The page that gave this file is no longer connected.");
    }

    /// <summary>Opens a read stream on a file or a snapshot the page keeps.</summary>
    internal static async Task<Stream> OpenReadAsync(RemoteServices services, int id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfEnded(services);
        int request = services.BeginFile(cancellationToken, tellPageOnCancel: false, out Task<WebFiles.Answer> task);
        services.Send(w => w.Start(RemoteProtocol.FileOpenRead).I32(request).I32(id));
        WebFiles.Answer answer = await task.ConfigureAwait(false);
        WebFiles.ThrowIfFailed(answer);
        return new RemoteReadStream(services, answer.Handle, (long)Math.Max(0, answer.Number));
    }

    /// <summary>Opens a write stream on what an opening request answered.</summary>
    internal static async Task<RemoteWriteStream> OpenWriteAsync(RemoteServices services, Action<MessageWriter, int> open, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfEnded(services);
        int request = services.BeginFile(cancellationToken, tellPageOnCancel: false, out Task<WebFiles.Answer> task);
        services.Send(w => open(w, request));
        WebFiles.Answer answer = await task.ConfigureAwait(false);
        WebFiles.ThrowIfFailed(answer);
        return new RemoteWriteStream(services, answer.Handle);
    }
}

/// <summary>A browser object the page holds for the application, let go of when the application no longer refers to it.</summary>
internal sealed class RemoteObject(RemoteServices services, int id)
{
    public int Id { get; } = id;

    ~RemoteObject() => services.Send(w => w.Start(RemoteProtocol.FileRelease).I32(Id));
}

/// <summary>A file a page's picker gave: a File System Access handle (writable) or a <c>File</c> (read only).</summary>
internal sealed class RemoteFileItem(RemoteServices services, RemoteObject held, string name, bool writable) : FileItem(name, null)
{
    /// <summary>The page's handle.</summary>
    public int HandleId => held.Id;

    internal RemoteServices Services => services;

    /// <inheritdoc/>
    public override bool CanWrite => writable;

    /// <inheritdoc/>
    public override async Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default)
    {
        Stream stream = await RemoteFiles.OpenReadAsync(services, held.Id, cancellationToken).ConfigureAwait(false);
        GC.KeepAlive(held);
        return stream;
    }

    /// <inheritdoc/>
    public override async Task<Stream> OpenWriteAsync(CancellationToken cancellationToken = default)
    {
        if (!writable)
            throw new UnauthorizedAccessException("The browser gave " + Name + " for reading only.");
        Stream stream = await RemoteFiles.OpenWriteAsync(services, (w, request) => w.Start(RemoteProtocol.FileOpenWrite).I32(request).I32(held.Id), cancellationToken)
            .ConfigureAwait(false);
        GC.KeepAlive(held);
        return stream;
    }
}

/// <summary>A folder a page's picker gave (a File System Access directory handle).</summary>
internal sealed class RemoteFolderItem(RemoteServices services, RemoteObject held, string name) : FolderItem(name, null)
{
    /// <summary>The page's handle.</summary>
    public int HandleId => held.Id;

    internal RemoteServices Services => services;

    /// <inheritdoc/>
    public override async IAsyncEnumerable<StorageItem> GetItemsAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RemoteFiles.ThrowIfEnded(services);
        int request = services.BeginFile(cancellationToken, tellPageOnCancel: false, out Task<WebFiles.Answer> task);
        services.Send(w => w.Start(RemoteProtocol.FolderList).I32(request).I32(held.Id));
        StorageItem[] items = await RemoteFiles.ItemsAsync(services, task, folder: true).ConfigureAwait(false) ?? [];
        GC.KeepAlive(held);
        foreach (StorageItem item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }

    /// <inheritdoc/>
    public override async Task<FileItem> CreateFileAsync(string name, CancellationToken cancellationToken = default)
    {
        ValidateName(name);
        cancellationToken.ThrowIfCancellationRequested();
        RemoteFiles.ThrowIfEnded(services);
        int request = services.BeginFile(cancellationToken, tellPageOnCancel: false, out Task<WebFiles.Answer> task);
        services.Send(w =>
        {
            w.Start(RemoteProtocol.FolderCreateFile).I32(request).I32(held.Id);
            RemoteServices.LongString(w, name);
        });
        StorageItem[]? items = await RemoteFiles.ItemsAsync(services, task, folder: true).ConfigureAwait(false);
        GC.KeepAlive(held);
        return items is [FileItem file, ..] ? file : throw new IOException("The browser did not create " + name + ".");
    }
}

/// <summary>Reads a snapshot of a file the page keeps, chunk by chunk, a few chunks ahead.</summary>
internal sealed class RemoteReadStream(RemoteServices services, int snapshot, long length) : Stream
{
    private readonly Queue<(long Offset, Task<byte[]> Chunk)> _ahead = new();
    private byte[] _current = [];
    private int _currentAt;
    private long _position;
    private long _nextRequest;
    private bool _closed;

    public override bool CanRead => !_closed;

    public override bool CanSeek => !_closed;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        long target = origin switch
        {
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => length + offset,
            _ => offset,
        };
        ArgumentOutOfRangeException.ThrowIfNegative(target, nameof(offset));
        if (target != _position)
        {
            // What was asked ahead is for another place: its answers are dropped as they come.
            _ahead.Clear();
            _current = [];
            _currentAt = 0;
            _position = _nextRequest = target;
        }

        return _position;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    // The chunks complete on the connection's thread, so waiting for one here does not need the thread that waits.
    public override int Read(Span<byte> buffer)
    {
        byte[] rented = new byte[buffer.Length];
        int read = ReadAsync(rented.AsMemory(), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        rented.AsSpan(0, read).CopyTo(buffer);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || _position >= length)
            return 0;
        if (_currentAt >= _current.Length)
        {
            RemoteFiles.ThrowIfEnded(services);
            Ask();
            (long offset, Task<byte[]> chunk) = _ahead.Peek();
            byte[] bytes = await chunk.WaitAsync(cancellationToken).ConfigureAwait(false);
            _ahead.Dequeue();
            int expected = (int)Math.Min(RemoteProtocol.FileChunk, length - offset);
            if (bytes.Length != expected)
                throw new IOException("The file changed while it was read.");
            _current = bytes;
            _currentAt = (int)(_position - offset);
            Ask();
        }

        int count = Math.Min(buffer.Length, _current.Length - _currentAt);
        _current.AsSpan(_currentAt, count).CopyTo(buffer.Span);
        _currentAt += count;
        _position += count;
        return count;
    }

    // Keeps ReadAhead chunks asked for beyond what is being read.
    private void Ask()
    {
        while (_ahead.Count < RemoteFiles.ReadAhead && _nextRequest < length)
        {
            int count = (int)Math.Min(RemoteProtocol.FileChunk, length - _nextRequest);
            _ahead.Enqueue((_nextRequest, services.ReadChunk(snapshot, _nextRequest, count)));
            _nextRequest += count;
        }
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_closed && disposing)
        {
            _closed = true;
            _ahead.Clear();
            services.Send(w => w.Start(RemoteProtocol.FileRelease).I32(snapshot));
        }

        base.Dispose(disposing);
    }
}

/// <summary>Writes a file, or a download, the page keeps open: chunks the page acknowledges once written.</summary>
internal sealed class RemoteWriteStream(RemoteServices services, int writer) : Stream
{
    private readonly Queue<Task<WebFiles.Answer>> _ahead = new();
    private long _written;
    private bool _closed;

    /// <summary>What the page answered when it closed the writer: for a download, the handle of what it saved.</summary>
    public WebFiles.Answer Closed { get; private set; }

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

    // The acknowledgements complete on the connection's thread, so waiting for one here does not need this thread.
    public override void Write(ReadOnlySpan<byte> buffer) => WriteAsync(buffer.ToArray(), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        while (!buffer.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RemoteFiles.ThrowIfEnded(services);
            while (_ahead.Count >= RemoteFiles.WritesAhead)
                WebFiles.ThrowIfFailed(await _ahead.Dequeue().WaitAsync(cancellationToken).ConfigureAwait(false));
            ReadOnlyMemory<byte> chunk = buffer[..Math.Min(buffer.Length, RemoteFiles.WriteChunk)];
            int request = services.BeginFile(CancellationToken.None, tellPageOnCancel: false, out Task<WebFiles.Answer> written);
            services.Send(w => w.Start(RemoteProtocol.FileWrite).I32(request).I32(writer).Bytes(chunk.Span));
            _ahead.Enqueue(written);
            _written += chunk.Length;
            buffer = buffer[chunk.Length..];
        }
    }

    public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        while (_ahead.Count > 0)
            WebFiles.ThrowIfFailed(await _ahead.Dequeue().WaitAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Closes the writer without saving what was written (a download is not offered).</summary>
    public void Abort()
    {
        if (_closed)
            return;
        _closed = true;
        _ahead.Clear();
        services.Send(w => w.Start(RemoteProtocol.FileClose).I32(0).I32(writer).U8(1));
    }

    public override async ValueTask DisposeAsync()
    {
        if (_closed)
            return;
        try
        {
            await FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            Abort();
            throw;
        }

        _closed = true;
        RemoteFiles.ThrowIfEnded(services);
        int request = services.BeginFile(CancellationToken.None, tellPageOnCancel: false, out Task<WebFiles.Answer> closed);
        services.Send(w => w.Start(RemoteProtocol.FileClose).I32(request).I32(writer).U8(0));
        WebFiles.Answer answer = await closed.ConfigureAwait(false);
        WebFiles.ThrowIfFailed(answer);
        Closed = answer;
        GC.SuppressFinalize(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (!_closed && disposing)
        {
            // Closes without waiting: what was written is saved once the page has it.
            _closed = true;
            services.Send(w => w.Start(RemoteProtocol.FileClose).I32(0).I32(writer).U8(0));
        }

        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
