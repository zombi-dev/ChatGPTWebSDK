using System.Runtime.CompilerServices;
using System.Text.Json;

namespace ChatGPTWebSdk.Capture;

/// <summary>Scan log.entries once. Keep only the current entry and incomplete JSON tokens in memory.</summary>
internal sealed class HarEntries
{
    private const int MaxBuffer = 64 * 1024 * 1024;
    private JsonReaderState _state;
    private bool _logProperty, _inLog, _entriesProperty, _inEntries, _found;
    private int _entryStart = -1, _offset;

    public static async IAsyncEnumerable<JsonElement> ReadAsync(Stream input,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var parser = new HarEntries();
        byte[] buffer = new byte[64 * 1024];
        int count = 0;
        try
        {
            // A BOM can itself span several reads from a non-seekable source.
            while (count < 3)
            {
                var read = await input.ReadAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (buffer.AsSpan(0, count).StartsWith("\uFEFF"u8)) parser._offset = 3;
            bool final = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using var document = parser.Next(buffer.AsMemory(0, count), final);
                if (document != null)
                {
                    yield return document.RootElement;
                    continue;
                }
                if (final) break;
                int discard = parser._entryStart < 0 ? parser._offset : parser._entryStart;
                count -= discard;
                if (discard > 0)
                {
                    Buffer.BlockCopy(buffer, discard, buffer, 0, count);
                    parser._offset -= discard;
                    if (parser._entryStart >= 0) parser._entryStart = 0;
                }
                if (count == buffer.Length)
                {
                    if (count == MaxBuffer) throw new InvalidDataException("A single HAR entry or JSON token exceeds the 64 MiB reader buffer.");
                    var larger = new byte[buffer.Length * 2];
                    buffer.CopyTo(larger, 0);
                    Array.Clear(buffer);
                    buffer = larger;
                }
                int added = await input.ReadAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
                final = added == 0;
                count += added;
            }
            if (!parser._found || parser._inEntries) throw Invalid();
        }
        finally { Array.Clear(buffer); }
    }

    private JsonDocument? Next(ReadOnlyMemory<byte> data, bool final)
    {
        try
        {
            var reader = new Utf8JsonReader(data.Span[_offset..], final, _state);
            while (reader.Read())
            {
                var depth = reader.CurrentDepth;
                var token = reader.TokenType;
                if (_inEntries)
                {
                    if (depth == 2 && token == JsonTokenType.EndArray) _inEntries = false;
                    else if (depth == 3)
                    {
                        if (token == JsonTokenType.StartObject) _entryStart = _offset + (int)reader.TokenStartIndex;
                        else if (token == JsonTokenType.EndObject)
                        {
                            _offset += (int)reader.BytesConsumed;
                            _state = reader.CurrentState;
                            int start = _entryStart;
                            _entryStart = -1;
                            return JsonDocument.Parse(data[start.._offset]);
                        }
                        else throw Invalid();
                    }
                    continue;
                }
                if (_logProperty)
                {
                    if (token != JsonTokenType.StartObject) throw Invalid();
                    _logProperty = false;
                    _inLog = true;
                }
                else if (_entriesProperty)
                {
                    if (_found || token != JsonTokenType.StartArray) throw Invalid();
                    _entriesProperty = false;
                    _found = _inEntries = true;
                }
                else if (depth == 1 && token == JsonTokenType.EndObject) _inLog = false;
                else if (depth == 1 && token == JsonTokenType.PropertyName && reader.ValueTextEquals("log"u8)) _logProperty = true;
                else if (_inLog && depth == 2 && token == JsonTokenType.PropertyName && reader.ValueTextEquals("entries"u8)) _entriesProperty = true;
            }
            _offset += (int)reader.BytesConsumed;
            _state = reader.CurrentState;
            return null;
        }
        catch (JsonException) { throw Invalid(); }
    }

    private static InvalidDataException Invalid() => new("Expected a valid HAR with a log.entries array.");
}
