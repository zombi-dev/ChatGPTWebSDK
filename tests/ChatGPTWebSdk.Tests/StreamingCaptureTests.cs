using System.Text;
using System.Text.Json;
using ChatGPTWebSdk.Capture;

namespace ChatGPTWebSdk.Tests;

public sealed class StreamingCaptureTests
{
    private sealed class Fragmented(byte[] bytes, int size) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
        public override ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken ct = default) =>
            base.ReadAsync(target[..Math.Min(size, target.Length)], ct);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(7, true)]
    [InlineData(17, false)]
    [InlineData(2048, true)]
    [InlineData(65536, false)]
    public async Task ReadOneEntryAtATimeIncludingSplitPreambles(int chunk, bool preamble)
    {
        var archive = """
            {"other":{"entries":["ignore"]},"log":{"creator":{"entries":[{}]},"entries":[
              {"request":{"url":"https://chatgpt.com/backend-api/f/conversation","method":"POST",
                  "headers":[{"name":"oai-internal","value":"private"},{"name":"User-Agent","value":"private"}],
                  "postData":{"text":"{\"is_merged_picker\":true,\"model\":\"private\"}"}},
               "response":{"status":200,"content":{"text":"hello 🧪"}}},
              {"request":{"method":"GET","url":"https://chatgpt.com/backend-api/tbo?private=secret"}},
              {"request":{"method":"GET","url":"https://chatgpt.com/backend-api/conversation/private/stream_status"}}
            ]},"after":"ignore"}
            """;
        using var input = new Fragmented(Encoding.UTF8.GetBytes((preamble ? "\uFEFF" : "") + archive), chunk);
        var import = await HarCapture.ImportAsync(input);
        Assert.True(import.Report.HasMergedChats);
        Assert.True(import.Report.HasDots);
        Assert.Equal(3, import.Report.Entries.Count);
        Assert.True(import.Report.Entries[0].HasResponseBody);
        Assert.Equal("/backend-api/conversation/{conversation_id}/stream_status", import.Report.Entries[2].Path);
        Assert.Empty(import.Credentials.Headers);
        Assert.DoesNotContain("private", import.Credentials.UserAgent);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(import.Report));
        Assert.True(input.CanRead);
    }

    [Fact]
    public async Task GrowPastSeveralBuffersAndResumeAtNextEntry()
    {
        string Large(string value) => JsonSerializer.Serialize(new
        {
            request = new { method = "GET", url = "https://chatgpt.com/backend-api/models" },
            response = new { status = 200, content = new { text = value } }
        });
        var data = "{\"log\":{\"entries\":[" + Large("first") + "," + Large(new string('x', 260000)) + "," + Large("") + "]}}";
        using var stream = new Fragmented(Encoding.UTF8.GetBytes(data), 7919);
        var result = await HarCapture.ImportAsync(stream);
        Assert.Equal([true, true, false], result.Report.Entries.Select(row => row.HasResponseBody));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"log":{"entries":{}}}""")]
    [InlineData("""{"log":{"entries":[null]}}""")]
    [InlineData("""{"log":{"entries":[{}""")]
    [InlineData("""{"log":{"entries":[],"entries":[]}}""")]
    [InlineData("""{"log":{"entries":[]}}secret""")]
    [InlineData("""{"other":{"log":{"entries":[]}}}""")]
    public async Task RejectMalformedInputWithoutIncludingItInTheError(string text)
    {
        using var input = new Fragmented(Encoding.UTF8.GetBytes(text), 1);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => HarCapture.ImportAsync(input));
        Assert.DoesNotContain("secret", error.ToString());
    }

    [Fact]
    public async Task EmptyArrayIsValid()
    {
        using var input = new Fragmented("""{"log":{"entries":[]}}"""u8.ToArray(), 1);
        Assert.Empty((await HarCapture.ImportAsync(input)).Report.Entries);
    }

    [Fact]
    public async Task DoNotDeriveEndpointsFromUnrecognizedPaths()
    {
        const string capture = """
            {"log":{"entries":[
              {"request":{"url":"https://chatgpt.com/backend-api/private/conversation","method":"POST","postData":{"text":"{}"}}},
              {"request":{"url":"https://chatgpt.com/backend-api/private/models","method":"GET"}},
              {"request":{"url":"https://chatgpt.com/backend-api/accounts/check/private","method":"GET"}},
              {"request":{"url":"https://chatgpt.com/backend-api/private/chat-requirements/prepare","method":"POST"}}]}}
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(capture));
        var result = await HarCapture.ImportAsync(stream);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(result.Endpoints));
        Assert.False(result.Report.HasFirstTurn);
    }

    [Fact]
    public async Task PreCancelledCaptureIsNeverParsed()
    {
        using var stream = new MemoryStream("invalid"u8.ToArray());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HarCapture.ImportAsync(stream, new CancellationToken(true)));
    }
}
