using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace Tryanks.Fuju.Web.Remote;

/// <summary>
/// A page's WebSocket: sends what the UI thread queued, in order, on a task of its own, and hands what the page sends to
/// its <see cref="RemotePlatform"/>. Nothing here runs on the UI thread or throws into it.
/// </summary>
internal sealed class SocketChannel(WebSocket socket, long maxQueuedBytes) : IRemoteChannel
{
    private readonly ConcurrentQueue<(byte[] Buffer, int Length)> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private long _queuedBytes;
    private volatile bool _closing;
    private volatile bool _dead;
    private Task _sending = Task.CompletedTask;

    /// <summary>Completes once the sending side has stopped: what was queued was sent, or the connection is gone.</summary>
    public Task Sent => _sending;

    /// <summary>
    /// Tells the page why the connection ends (<see cref="RemoteProtocol.Bye"/>) and closes it once that is sent, unless
    /// it is closing already (the page has its Bye then); any thread.
    /// </summary>
    public void SayBye(string reason)
    {
        if (_closing || _dead)
            return;
        var bye = new MessageWriter();
        bye.Start(RemoteProtocol.Bye).String(reason);
        Send(bye.Written);
        Close();
    }

    /// <inheritdoc/>
    public void Send(ReadOnlySpan<byte> message)
    {
        if (_closing || _dead)
            return;
        // A page that stops reading is gone: frames are paced by the page, so only a page that never answers lets this grow.
        if (Interlocked.Add(ref _queuedBytes, message.Length) > maxQueuedBytes)
        {
            Abort();
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(message.Length);
        message.CopyTo(buffer);
        _queue.Enqueue((buffer, message.Length));
        _signal.Release();
    }

    /// <inheritdoc/>
    public void Close()
    {
        _closing = true;
        _signal.Release();
    }

    /// <summary>Drops the connection now.</summary>
    public void Abort()
    {
        _dead = true;
        socket.Abort();
        _signal.Release();
    }

    /// <summary>Receives until the page leaves or the connection fails, then tells <paramref name="platform"/>.</summary>
    public async Task RunAsync(RemotePlatform platform, CancellationToken stopping)
    {
        Task sending = _sending = SendLoopAsync();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(RemoteProtocol.MaxPageMessage);
        try
        {
            while (!_dead)
            {
                int length = 0;
                ValueWebSocketReceiveResult result;
                do
                {
                    if (length == RemoteProtocol.MaxPageMessage)
                        throw new RemoteProtocolException("A message longer than the protocol allows.");
                    result = await socket.ReceiveAsync(buffer.AsMemory(length, RemoteProtocol.MaxPageMessage - length), stopping).ConfigureAwait(false);
                    length += result.Count;
                }
                while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);

                if (result.MessageType == WebSocketMessageType.Close)
                    break;
                if (result.MessageType != WebSocketMessageType.Binary)
                    throw new RemoteProtocolException("A text message.");
                platform.Receive(buffer.AsSpan(0, length));
            }
        }
        catch (RemoteProtocolException e)
        {
            platform.Fail(e.Message);
        }
        catch (Exception)
        {
            // The connection failed or the server stopped.
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            platform.Disconnected();
            Close();
            await sending.ConfigureAwait(false);
        }
    }

    private async Task SendLoopAsync()
    {
        try
        {
            while (true)
            {
                await _signal.WaitAsync().ConfigureAwait(false);
                if (_dead)
                    break;
                while (_queue.TryDequeue(out (byte[] Buffer, int Length) message))
                {
                    try
                    {
                        if (!_dead)
                            await socket.SendAsync(message.Buffer.AsMemory(0, message.Length), WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Add(ref _queuedBytes, -message.Length);
                        ArrayPool<byte>.Shared.Return(message.Buffer);
                    }
                }

                if (_closing && _queue.IsEmpty)
                {
                    if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        // Ours: the close is a courtesy to the page; a page that does not take it is dropped.
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
                    }

                    break;
                }
            }
        }
        catch (Exception)
        {
            // The page is gone; the receiving side reports it.
        }
        finally
        {
            _dead = true;
            while (_queue.TryDequeue(out (byte[] Buffer, int Length) left))
                ArrayPool<byte>.Shared.Return(left.Buffer);
            socket.Abort();
        }
    }
}
