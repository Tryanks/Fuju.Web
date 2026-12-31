using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// What a page does for the application at the application's request: its clipboard, its file pickers and the files
/// they give, and opening links (<see cref="RemoteProtocol.ClipboardWrite"/> to <see cref="RemoteProtocol.DownloadOpen"/>).
/// </summary>
/// <remarks>
/// <para>
/// Every request has a number; the page answers each once, a long answer in parts. The answers are read on the
/// connection's thread, and only those the application waits for are kept: an answer to nothing pending is dropped,
/// and one that is larger than its request allows ends the connection, so a page cannot make the application hold more
/// than it asked for. Bytes come from the page in chunks the application asks for (<see cref="RemoteProtocol.FileRead"/>,
/// within <see cref="RemoteProtocol.MaxPageMessage"/>) and go to it in chunks it acknowledges, a few at a time.
/// </para>
/// <para>
/// Requests may be made from any thread (a stream read from the thread pool); the tasks complete on the connection's
/// thread, and their continuations run where the awaiting code asked (the UI thread for code that awaits there). When the
/// connection ends every pending request fails at once: reads with an <see cref="IOException"/>, pickers as cancelled,
/// the clipboard and links with <see langword="false"/> or <see langword="null"/>.
/// </para>
/// </remarks>
internal sealed class RemoteServices
{
    /// <summary>The longest text a clipboard read takes: 8 million UTF-16 units.</summary>
    internal const int MaxClipboardChars = 8 * 1024 * 1024;

    /// <summary>The longest text a file answer takes (a list of the files picked, an error).</summary>
    internal const int MaxAnswerChars = 4 * 1024 * 1024;

    private readonly IRemoteChannel _channel;
    private readonly Action<string> _fail;
    private readonly ConcurrentDictionary<int, Pending> _pending = new();
    private readonly Lock _sending = new();
    private readonly MessageWriter _writer = new();
    private int _nextRequest;
    private volatile int _features = -1;
    private volatile bool _ended;

    /// <param name="channel">The connection's channel.</param>
    /// <param name="fail">Ends the connection because the page broke the protocol; any thread.</param>
    public RemoteServices(IRemoteChannel channel, Action<string> fail)
    {
        _channel = channel;
        _fail = fail;
    }

    /// <summary>The page's file pickers (<see cref="RemoteProtocol.PageFeatures"/>); none until it said.</summary>
    public WebFiles.Features FilePickers => _features < 0 ? WebFiles.Features.None : (WebFiles.Features)_features;

    /// <summary>Whether the connection has ended.</summary>
    public bool HasEnded => _ended;

    /// <summary>How many requests wait for an answer; for the tests.</summary>
    internal int PendingCount => _pending.Count;

    // ---- Requests ----

    /// <summary>Starts a request: its number, and the task its answer completes.</summary>
    internal int Begin<T>(Pending<T> pending)
    {
        int request = Interlocked.Increment(ref _nextRequest) & int.MaxValue;
        _pending[request] = pending;
        if (_ended && _pending.TryRemove(request, out _))
            pending.End();
        return request;
    }

    /// <summary>Forgets a request the application no longer waits for; the page's answer to it is dropped.</summary>
    internal void Forget(int request, bool tellPage)
    {
        if (_pending.TryRemove(request, out _) && tellPage)
            Send(w => w.Start(RemoteProtocol.FileCancel).I32(request));
    }

    /// <summary>Writes a message and queues it; any thread. Nothing is sent once the connection has ended.</summary>
    internal void Send(Action<MessageWriter> write)
    {
        lock (_sending)
        {
            if (_ended)
                return;
            write(_writer);
            _channel.Send(_writer.Written);
        }
    }

    /// <summary>The page's clipboard: writes; see <see cref="RemoteClipboard"/>.</summary>
    public Task<bool> WriteClipboard(string text, string? html)
    {
        var pending = new BoolPending();
        int request = Begin(pending);
        Send(w =>
        {
            w.Start(RemoteProtocol.ClipboardWrite).I32(request).U8(html is null ? 0 : 1);
            LongString(w, text);
            if (html is not null)
                LongString(w, html);
        });
        return pending.Task;
    }

    /// <summary>The page's clipboard: writes a PNG file.</summary>
    public Task<bool> WriteClipboardImage(ReadOnlyMemory<byte> png)
    {
        var pending = new BoolPending();
        int request = Begin(pending);
        Send(w => w.Start(RemoteProtocol.ClipboardWriteImage).I32(request).Bytes(png.Span));
        return pending.Task;
    }

    /// <summary>The page's clipboard: reads; see <see cref="RemoteClipboard"/>.</summary>
    public Task<string?> ReadClipboard(ClipboardRead kind, CancellationToken cancellationToken)
    {
        var pending = new TextPending(MaxClipboardChars);
        int request = Begin(pending);
        if (cancellationToken.CanBeCanceled)
            pending.Registration = cancellationToken.Register(() => { Forget(request, tellPage: false); pending.Cancel(cancellationToken); });
        Send(w => w.Start(RemoteProtocol.ClipboardRead).I32(request).U8((byte)kind));
        return pending.Task;
    }

    /// <summary>Opens a link in the page's browser; the result is whether the browser opened it.</summary>
    public Task<bool> OpenUri(string uri)
    {
        var pending = new BoolPending();
        int request = Begin(pending);
        Send(w =>
        {
            w.Start(RemoteProtocol.OpenUri).I32(request);
            LongString(w, uri);
        });
        return pending.Task;
    }

    /// <summary>Starts a file request whose answer is the WebAssembly build's file answer.</summary>
    internal int BeginFile(CancellationToken cancellationToken, bool tellPageOnCancel, out Task<WebFiles.Answer> answer)
    {
        var pending = new AnswerPending();
        int request = Begin(pending);
        if (cancellationToken.CanBeCanceled)
        {
            pending.Registration = cancellationToken.Register(() =>
            {
                Forget(request, tellPageOnCancel);
                pending.Cancel(cancellationToken);
            });
        }

        answer = pending.Task;
        return request;
    }

    /// <summary>Asks for <paramref name="count"/> bytes of a snapshot from <paramref name="offset"/>.</summary>
    internal Task<byte[]> ReadChunk(int snapshot, long offset, int count)
    {
        var pending = new DataPending(count);
        int request = Begin(pending);
        Send(w =>
        {
            w.Start(RemoteProtocol.FileRead).I32(request).I32(snapshot);
            Span<byte> eight = stackalloc byte[8];
            BinaryPrimitives.WriteDoubleLittleEndian(eight, offset);
            w.Bytes(eight).I32(count);
        });
        return pending.Task;
    }

    internal static void LongString(MessageWriter w, string text) => w.I32(text.Length).Chars(text);

    // ---- From the connection's thread ----

    /// <summary>An answer from the page; any thread. A malformed one ends the connection.</summary>
    public void Receive(ReadOnlySpan<byte> message)
    {
        try
        {
            switch (message[0])
            {
                case RemoteProtocol.ClipboardAnswer:
                    Need(message, RemoteProtocol.ClipboardAnswerHeader);
                    Deliver(Int(message, 4), message[1], 0, 0, message[2] != 0, Units(message, RemoteProtocol.ClipboardAnswerHeader), default);
                    break;
                case RemoteProtocol.FileAnswer:
                {
                    Need(message, RemoteProtocol.FileAnswerHeader);
                    double number = BinaryPrimitives.ReadDoubleLittleEndian(message[16..]);
                    if (!double.IsFinite(number))
                        throw new RemoteProtocolException("A number that is not finite.");
                    Deliver(Int(message, 4), Int(message, 8), Int(message, 12), number, message[1] != 0, Units(message, RemoteProtocol.FileAnswerHeader), default);
                    break;
                }
                case RemoteProtocol.FileData:
                    Need(message, RemoteProtocol.FileDataHeader);
                    Deliver(Int(message, 4), 0, 0, 0, true, default, message[RemoteProtocol.FileDataHeader..]);
                    break;
                case RemoteProtocol.UriAnswer:
                    Need(message, 8);
                    Deliver(Int(message, 4), message[1], 0, 0, true, default, default);
                    break;
                case RemoteProtocol.PageFeatures:
                    Need(message, 8);
                    _features = Int(message, 4) & 7;
                    break;
                default:
                    throw new RemoteProtocolException("A message of an unknown kind.");
            }
        }
        catch (RemoteProtocolException e)
        {
            _fail(e.Message);
        }
    }

    private void Deliver(int request, int status, int handle, double number, bool last, ReadOnlySpan<char> text, ReadOnlySpan<byte> data)
    {
        if (!_pending.TryGetValue(request, out Pending? pending))
            return; // Forgotten, or never asked for: dropped.
        if (!pending.Accept(status, handle, number, last, text, data))
            throw new RemoteProtocolException("An answer larger than its request.");
        if (last && _pending.TryRemove(request, out _))
            pending.Complete();
    }

    private static void Need(ReadOnlySpan<byte> message, int length)
    {
        if (message.Length < length)
            throw new RemoteProtocolException("A message shorter than its header.");
    }

    private static int Int(ReadOnlySpan<byte> message, int at) => BinaryPrimitives.ReadInt32LittleEndian(message[at..]);

    private static ReadOnlySpan<char> Units(ReadOnlySpan<byte> message, int at)
    {
        ReadOnlySpan<byte> bytes = message[at..];
        if ((bytes.Length & 1) != 0)
            throw new RemoteProtocolException("Text of an odd length.");
        return BitConverter.IsLittleEndian ? MemoryMarshal.Cast<byte, char>(bytes) : Swapped(bytes);
    }

    private static char[] Swapped(ReadOnlySpan<byte> bytes)
    {
        var chars = new char[bytes.Length / 2];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i * 2)..]);
        return chars;
    }

    /// <summary>The connection ended: every pending request fails, and none is sent from now on. Any thread.</summary>
    public void End()
    {
        lock (_sending)
            _ended = true;
        foreach (int request in _pending.Keys)
        {
            if (_pending.TryRemove(request, out Pending? pending))
                pending.End();
        }
    }

    // ---- What a request waits for ----

    internal abstract class Pending
    {
        public CancellationTokenRegistration Registration { get; set; }

        /// <summary>Takes a part of the answer; false when it is more than the request allows. Connection's thread.</summary>
        public abstract bool Accept(int status, int handle, double number, bool last, ReadOnlySpan<char> text, ReadOnlySpan<byte> data);

        /// <summary>The whole answer has come.</summary>
        public abstract void Complete();

        /// <summary>The connection ended before it came.</summary>
        public abstract void End();
    }

    internal abstract class Pending<T> : Pending
    {
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _completion.Task;

        protected void SetResult(T result)
        {
            Registration.Dispose();
            _completion.TrySetResult(result);
        }

        protected void SetException(Exception exception)
        {
            Registration.Dispose();
            _completion.TrySetException(exception);
        }

        public void Cancel(CancellationToken cancellationToken) => _completion.TrySetCanceled(cancellationToken);

        protected void SetCanceled() => _completion.TrySetCanceled();
    }

    /// <summary>Whether the page did it: a clipboard write, a link.</summary>
    private sealed class BoolPending : Pending<bool>
    {
        private bool _done;

        public override bool Accept(int status, int handle, double number, bool last, ReadOnlySpan<char> text, ReadOnlySpan<byte> data)
        {
            _done = status is 1 or 2;
            return text.IsEmpty && data.IsEmpty;
        }

        public override void Complete() => SetResult(_done);

        public override void End() => SetResult(false);
    }

    /// <summary>Text in parts: a clipboard read.</summary>
    private sealed class TextPending(int maxChars) : Pending<string?>
    {
        private readonly StringBuilder _text = new();
        private bool _read;

        public override bool Accept(int status, int handle, double number, bool last, ReadOnlySpan<char> text, ReadOnlySpan<byte> data)
        {
            if (!data.IsEmpty || _text.Length + text.Length > maxChars)
                return false;
            _read = status == 1;
            _text.Append(text);
            return true;
        }

        public override void Complete() => SetResult(_read ? _text.ToString() : null);

        public override void End() => SetResult(null);
    }

    /// <summary>The file answer of the WebAssembly build, its text in parts: a picker's items, a handle, a status.</summary>
    private sealed class AnswerPending : Pending<WebFiles.Answer>
    {
        private readonly StringBuilder _text = new();
        private int _status, _handle;
        private double _number;

        public override bool Accept(int status, int handle, double number, bool last, ReadOnlySpan<char> text, ReadOnlySpan<byte> data)
        {
            if (!data.IsEmpty || _text.Length + text.Length > MaxAnswerChars)
                return false;
            (_status, _handle, _number) = (status, handle, number);
            _text.Append(text);
            return true;
        }

        public override void Complete() => SetResult(new WebFiles.Answer(_status, _handle, _number, _text.ToString()));

        public override void End() => SetException(new IOException("The page that gave this file is no longer connected."));
    }

    /// <summary>A chunk of a file: exactly as many bytes as were asked for, fewer only at its end.</summary>
    private sealed class DataPending(int count) : Pending<byte[]>
    {
        private byte[]? _data;
        private Exception? _error;

        public override bool Accept(int status, int handle, double number, bool last, ReadOnlySpan<char> text, ReadOnlySpan<byte> data)
        {
            if (data.Length > count)
                return false;
            if (status < 0)
            {
                // The page could not read it (FileAnswer with a failure status).
                var answer = new WebFiles.Answer(status, 0, 0, text.Length > 0 ? new string(text) : "");
                try
                {
                    WebFiles.ThrowIfFailed(answer);
                }
                catch (Exception e)
                {
                    _error = e;
                }

                return true;
            }

            _data = data.ToArray();
            return true;
        }

        public override void Complete()
        {
            if (_error is not null)
                SetException(_error);
            else
                SetResult(_data ?? []);
        }

        public override void End() => SetException(new IOException("The page that gave this file is no longer connected."));
    }
}
