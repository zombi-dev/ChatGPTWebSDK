using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Codex;

public sealed record CodexOptions
{
    public string Executable { get; init; } = "codex";
    public string? WorkingDirectory { get; init; }
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(60);
    public int MaxFrameCharacters { get; init; } = 8 * 1024 * 1024;
    public int EventBufferCapacity { get; init; } = 512;
    internal void Validate()
    {
        if (RequestTimeout <= TimeSpan.Zero || RequestTimeout > TimeSpan.FromMinutes(30) ||
            MaxFrameCharacters is < 1024 or > 64 * 1024 * 1024 || EventBufferCapacity is < 1 or > 16384)
            throw new ArgumentOutOfRangeException(nameof(CodexOptions));
    }
}

public sealed class CodexRpcException(string operation, int? rpcCode) : SdkException(
    $"Codex rejected {operation} (RPC {rpcCode}). Check the CLI version, login and thread permissions.",
    rpcCode == -32601 ? "codex_method_unsupported" : "codex_request_failed")
{
    public int? RpcCode { get; } = rpcCode;
}

/// <summary>One app-server connection. In-flight calls are never replayed after disconnect.</summary>
internal sealed class CodexConnection : IAsyncDisposable
{
    private readonly CodexOptions _options;
    private readonly Process? _process;
    private readonly TextWriter _input;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly ConcurrentDictionary<string, Channel<JsonObject>> _streams = new(StringComparer.Ordinal);
    private readonly Task _reader;
    private readonly Task _stderr;
    private int _disposed;
    private long _nextId;
    private Exception? _failure;

    internal static CodexConnection Launch(CodexOptions options)
    {
        options.Validate();
        var info = new ProcessStartInfo(options.Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = options.WorkingDirectory ?? Environment.CurrentDirectory,
            ArgumentList = { "app-server", "--listen", "stdio://" }
        };
        var process = Process.Start(info) ?? throw new SdkException("Could not launch Codex.", "codex_launch_failed");
        return new(process.StandardInput, process.StandardOutput, options, process);
    }

    internal CodexConnection(TextWriter input, TextReader output, CodexOptions options, Process? process = null)
    {
        options.Validate();
        (_input, _process, _options) = (input, process, options);
        _stderr = process is null ? Task.CompletedTask : process.StandardError.BaseStream.CopyToAsync(Stream.Null, _stop.Token);
        _reader = PumpAsync(output);
    }

    internal async Task InitializeAsync(CancellationToken ct)
    {
        await RequestAsync("initialize", new
        {
            clientInfo = new { name = "chatgpt_web_sdk", title = "ChatGPT Web SDK", version = typeof(CodexConnection).Assembly.GetName().Version!.ToString(3) },
            capabilities = new { experimentalApi = true }
        }, ct).ConfigureAwait(false);
        await WriteAsync(new { method = "initialized" }, ct).ConfigureAwait(false);
    }

    private void Check()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (Volatile.Read(ref _failure) is { } failure) throw failure;
    }

    private async Task WriteAsync(object frame, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(frame);
        if (line.Length > _options.MaxFrameCharacters) throw new SdkException("Codex request is too large.", "event_too_large");
        await _write.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Check();
            await _input.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await _input.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            Fail(Disconnected());
            throw;
        }
        finally { _write.Release(); }
    }

    internal async Task<JsonObject> RequestAsync(string method, object parameters, CancellationToken ct)
    {
        Check();
        ct.ThrowIfCancellationRequested();
        var id = Interlocked.Increment(ref _nextId);
        var pending = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = pending;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        deadline.CancelAfter(_options.RequestTimeout);
        try
        {
            await WriteAsync(new { id, method, @params = parameters }, deadline.Token).ConfigureAwait(false);
            var frame = await pending.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
            if (frame["error"] is { } error) throw new CodexRpcException(method, error.Number<int>("code"));
            return frame["result"] as JsonObject ?? throw JsonFields.Invalid();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Check();
            throw new SdkException("Codex timed out. Check the thread before repeating a mutation.", "codex_timeout");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    internal ChannelReader<JsonObject> Subscribe(string thread)
    {
        Check();
        var channel = Channel.CreateBounded<JsonObject>(new BoundedChannelOptions(_options.EventBufferCapacity)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait
        });
        if (!_streams.TryAdd(thread, channel)) throw new SdkException("A stream is already active on this thread.", "thread_busy");
        try { Check(); return channel.Reader; }
        catch { Unsubscribe(thread); throw; }
    }
    internal void Unsubscribe(string thread)
    {
        if (_streams.TryRemove(thread, out var channel)) channel.Writer.TryComplete();
    }

    private async Task PumpAsync(TextReader output)
    {
        try
        {
            await foreach (var line in BoundedLines.ReadAsync(output, _options.MaxFrameCharacters, _stop.Token).ConfigureAwait(false))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var frame = JsonFields.Parse(line);
                if (frame.Text("method") is not null)
                {
                    if (frame["id"] != null)
                    {
                        // Never silently approve command execution, writes, permission upgrades or tool calls.
                        await WriteAsync(new { id = frame["id"], error = new { code = -32601, message = "Interactive request unavailable" } },
                            _stop.Token).ConfigureAwait(false);
                    }
                    else if (frame["params"].Text("threadId") is { } thread && _streams.TryGetValue(thread, out var channel) &&
                        !channel.Writer.TryWrite(frame))
                        channel.Writer.TryComplete(new SdkException("Codex event buffer full. Read the thread to reconcile.", "codex_buffer_full"));
                }
                else if (frame.Number<long>("id") is long id && _pending.TryGetValue(id, out var pending)) pending.TrySetResult(frame);
            }
        }
        catch (SdkException error) { Fail(error); }
        catch (Exception) { Fail(Disconnected()); }
        finally { Fail(Disconnected()); }
    }

    private static SdkException Disconnected() => new("Codex disconnected. Reopen the connection and read the thread before resuming.", "codex_disconnected");
    private void Fail(Exception reason)
    {
        if (Interlocked.CompareExchange(ref _failure, reason, null) != null) return;
        foreach (var p in _pending.Values) p.TrySetException(reason);
        foreach (var c in _streams.Values) c.Writer.TryComplete(reason);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Fail(Disconnected());
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_process != null)
        {
            try
            {
                _process.StandardInput.Close();
                try { await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
                catch (TimeoutException) { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
            }
            catch (InvalidOperationException) { }
            finally { _process.Dispose(); }
        }
        try { await Task.WhenAll(_reader, _stderr).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or TimeoutException) { }
        _stop.Dispose();
    }
}
