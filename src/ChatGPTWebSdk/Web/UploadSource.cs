using System.Buffers;
using System.Net;
using System.Security.Cryptography;

namespace ChatGPTWebSdk.Web;

/// <summary>Freeze the byte range, never take ownership of the caller's stream, and cap non-seekable inputs.</summary>
internal sealed class UploadSource : IDisposable
{
    private readonly Stream _stream;
    private readonly long _start;
    private readonly bool _owned;
    public long Length { get; }

    private UploadSource(Stream stream, bool owned)
    {
        (_stream, _owned, _start) = (stream, owned, stream.Position);
        Length = stream.Length - _start;
    }

    public static async Task<UploadSource> PrepareAsync(Stream stream, long limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!stream.CanRead || limit <= 0) throw new ArgumentException("Provide a readable stream and a positive byte limit.");
        if (stream.CanSeek)
        {
            var source = new UploadSource(stream, false);
            if (source.Length < 0 || source.Length > limit) throw new ArgumentException("Invalid upload length or MaxBytes exceeded.");
            return source;
        }
        var data = new MemoryStream();
        try
        {
            await CopyAsync(stream, data, limit, false, ct).ConfigureAwait(false);
            data.Position = 0;
            return new(data, true);
        }
        catch { data.Dispose(); throw; }
    }

    public async Task<string> HashAsync(CancellationToken ct)
    {
        try { return Convert.ToHexString(await SHA256.HashDataAsync(_stream, ct).ConfigureAwait(false)); }
        finally { _stream.Position = _start; }
    }

    public Stream Stream => _stream;
    public HttpContent Content() => new RangeContent(_stream, Length);
    public void Dispose() { if (_owned) _stream.Dispose(); }

    private static async Task CopyAsync(Stream input, Stream output, long remaining, bool exact, CancellationToken ct)
    {
        var chunk = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (!exact || remaining > 0)
            {
                var size = exact ? (int)Math.Min(remaining, chunk.Length) : chunk.Length;
                int count = await input.ReadAsync(chunk.AsMemory(0, size), ct).ConfigureAwait(false);
                if (count == 0)
                {
                    if (exact) throw new EndOfStreamException("File data changed during upload.");
                    break;
                }
                if (count > remaining) throw new ArgumentException("Upload exceeds MaxBytes.");
                await output.WriteAsync(chunk.AsMemory(0, count), ct).ConfigureAwait(false);
                remaining -= count;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(chunk, clearArray: true); }
    }

    private sealed class RangeContent(Stream input, long count) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = count; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            CopyAsync(input, stream, count, true, CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct) =>
            CopyAsync(input, stream, count, true, ct);
    }
}
