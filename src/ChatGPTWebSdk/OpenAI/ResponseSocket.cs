using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.OpenAI;

/// <summary>A reusable socket for one sequential chain. Abandoning an unconfirmed turn invalidates the connection.</summary>
public sealed class ResponseSocket : IDisposable
{
    private readonly WebSocket _socket;
    private readonly IReadOnlyList<RemoteMcp> _tools;
    private int _busy;
    internal ResponseSocket(WebSocket socket, IReadOnlyList<RemoteMcp> tools) => (_socket, _tools) = (socket, tools);
    public void Dispose() => _socket.Dispose();

    public async IAsyncEnumerable<ResponseEvent> StreamAsync(ApiTurn turn, string? previousResponseId = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (turn.Background) throw new ArgumentException("Use HTTP for background responses.");
        var body = new ResponseRequest { Model = turn.Model, Input = turn.Input(), Effort = turn.Effort,
            Tools = turn.Tools ?? _tools, Functions = turn.Functions, PreviousResponseId = previousResponseId }.ToJson();
        body.Remove("stream");
        body["type"] = "response.create";
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new SdkException("Wait for the current socket response to finish.", "socket_busy");
        bool terminal = false;
        try
        {
            if (_socket.State != WebSocketState.Open) throw new SdkException("Reconnect before sending a new turn.", "socket_closed");
            await _socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(body).AsMemory(), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            await foreach (var item in ResponseEvent.Decode(Frames(ct), ct: ct).ConfigureAwait(false))
            {
                terminal = item.IsTerminal;
                yield return item;
            }
        }
        finally
        {
            if (!terminal) _socket.Abort();
            Volatile.Write(ref _busy, 0);
        }
    }

    private async IAsyncEnumerable<ServerSentEvent> Frames([EnumeratorCancellation] CancellationToken ct)
    {
        byte[] block = new byte[16384];
        using var frame = new MemoryStream();
        while (true)
        {
            var chunk = await _socket.ReceiveAsync(block.AsMemory(), ct).ConfigureAwait(false);
            if (chunk.MessageType == WebSocketMessageType.Close) yield break;
            if (chunk.MessageType != WebSocketMessageType.Text || frame.Length + chunk.Count > 8 * 1024 * 1024)
                throw new SdkException("Unexpected socket frame or message size.", "invalid_socket_frame");
            frame.Write(block, 0, chunk.Count);
            if (!chunk.EndOfMessage) continue;
            yield return new(Encoding.UTF8.GetString(frame.GetBuffer(), 0, (int)frame.Length));
            frame.SetLength(0);
        }
    }
}
