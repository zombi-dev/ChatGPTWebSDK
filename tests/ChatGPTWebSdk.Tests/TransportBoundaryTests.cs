using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class TransportBoundaryTests
{
    private sealed class ChunkReader(string text, int width) : StringReader(text)
    {
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(width, buffer.Length)], cancellationToken);
    }

    public static IEnumerable<object[]> FrameSplits() =>
        from separator in new[] { "\r", "\n", "\r\n" }
        from size in new[] { 1, 2, 3, 4, 5, 7, 16, 32, 4095, 4096 } select new object[] { separator, size };

    [Theory, MemberData(nameof(FrameSplits))]
    public async Task LineLimitsHoldAcrossArbitraryReadBoundaries(string separator, int size)
    {
        var lines = new[] { "", "a", "🚀", new string('x',4095), "", "last" };
        using var reader = new ChunkReader(string.Join(separator, lines),size);
        Assert.Equal(lines, await BoundedLines.ReadAsync(reader,4095,default).ToListAsync());
        using var oversized = new ChunkReader(new string('z',4096) + separator, size);
        var error = await Assert.ThrowsAsync<SdkException>(async () => await BoundedLines.ReadAsync(oversized,4095,default).ToListAsync());
        Assert.Equal("event_too_large",error.Code);
    }

    [Theory]
    [InlineData(408, 3)]
    [InlineData(429, 3)]
    [InlineData(502, 3)]
    [InlineData(503, 3)]
    [InlineData(504, 3)]
    [InlineData(200, 1)]
    [InlineData(400, 1)]
    [InlineData(401, 1)]
    [InlineData(403, 1)]
    [InlineData(404, 1)]
    [InlineData(409, 1)]
    [InlineData(500, 1)]
    [InlineData(429, 1, true)]
    [InlineData(503, 1, true)]
    [InlineData(429, 1, false, 600)]
    public async Task RetriesHonorThrottlesAndVerification(int status, int expected, bool challenge = false, int delay = 0)
    {
        var calls = 0;
        using var http = new HttpClient(new RecordingHandler((_, _) => {
            calls++;
            var response = new HttpResponseMessage((HttpStatusCode)status);
            if (challenge) response.Headers.Add("cf-mitigated","challenge");
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(delay));
            return Task.FromResult(response);
        }));
        using var result = await NativeHttp.ReadAsync(http, () => new(HttpMethod.Get,"https://example.test/"), new(),default);
        Assert.Equal(expected, calls);
        Assert.Equal(status,(int)result.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(delay), NativeHttp.RetryAfter(result));
    }

    [Theory, InlineData("POST"), InlineData("DELETE"), InlineData("PATCH"), InlineData("PUT")]
    public async Task RetryPathCannotIssueMutations(string method)
    {
        using var http = new HttpClient(new RecordingHandler((_,_) => throw new Exception("Unexpected network access.")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => NativeHttp.ReadAsync(http,
            () => new(new HttpMethod(method), "https://example.test/"),new(),default));
    }

    [Theory]
    [InlineData("http://example.test/")]
    [InlineData("https://user@example.test/")]
    [InlineData("https://example.test/?token=x")]
    [InlineData("https://example.test/#path")]
    [InlineData("file:///home/")]
    [InlineData("https://example.test/base")]
    public void CredentialOriginsMustBeUnambiguous(string origin) =>
        Assert.Throws<ArgumentException>(() => HttpProtocol.RelativeUri(new(origin), "test"));

    [Fact]
    public void ModelRecordsDoNotRenderInputsByDefault()
    {
        var body = new JsonObject { ["key"] = "private" };
        object[] records = [new ServerSentEvent("private"), new WebRequestContext("private",body,null),
            new WebSentinelChallengeContext("private",body,body), WebInputMessage.User("private"),
            new ConversationScope("private","private"), new StoredMessage("private","user","private"),
            new WebUploadedFile("private","private","private",1), new WebStreamUpdate(null,null,"private","private",false,false,body)];
        Assert.All(records,item => Assert.DoesNotContain("private",item.ToString()));
    }

    private sealed class NoSeek(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task UploadHashesAndSendsOnlyTheCallerRange(bool seekable)
    {
        var payload = Encoding.UTF8.GetBytes("abc");
        using Stream data = seekable ? new MemoryStream(Encoding.UTF8.GetBytes("xyzabc")) { Position = 3 } : new NoSeek(payload);
        using var handler = new FileWebHandler();
        using var http = new HttpClient(handler);
        await using var session = new WebSession(new StaticWebCredentialProvider("account", new() { AccessToken = "synthetic" }),
            new("account","user"), new(), http:http);
        var chat = session.Chat();
        var options = new WebFileUploadOptions { FileName = "test.txt", MaxBytes = 3 };
        var file = await chat.UploadAsync(data, options);
        Assert.True(data.CanRead);
        Assert.Equal(3, file.SizeBytes);
        Assert.Equal(payload, Assert.Single(handler.Uploads).Bytes);
        using var repeat = new MemoryStream(payload);
        Assert.Equal(file, await chat.UploadAsync(repeat, options));
        Assert.Single(handler.Uploads);
        using Stream oversized = seekable ? new MemoryStream(new byte[4]) : new NoSeek(new byte[4]);
        await Assert.ThrowsAsync<ArgumentException>(() => chat.UploadAsync(oversized, options));
        Assert.Single(handler.Creations);
        await Assert.ThrowsAsync<SdkException>(() => chat.DownloadAsync("unknown",Stream.Null));
    }

    [Fact]
    public async Task SeekableInputNeedsNoFullSizeCopyAndRejectsTruncation()
    {
        using var input = new MemoryStream(new byte[131072]);
        using var source = await UploadSource.PrepareAsync(input,input.Length,default);
        Assert.Same(input,source.Stream);
        input.SetLength(12);
        using var content = source.Content();
        Assert.Equal(131072,content.Headers.ContentLength);
        await Assert.ThrowsAsync<HttpRequestException>(() => content.CopyToAsync(Stream.Null));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task StandaloneMcpRespectsToolPolicy(bool approval)
    {
        var allowed = new[] { "add" };
        await using var client = await McpWebClient.ConnectAsync(new() { Label = "fixture", Command = "node",
            Arguments = [Path.Combine(AppContext.BaseDirectory,"Fixtures","mcp-server.mjs")], AllowedTools = allowed, RequireApproval = approval });
        allowed[0] = "echo";
        Assert.Equal("add",Assert.Single(await client.ListToolsAsync()).Name);
        await Assert.ThrowsAsync<SdkException>(() => client.CallToolAsync("echo",new()));
        var args = new JsonObject { ["a"] = 1, ["b"] = 6 };
        if (approval) await Assert.ThrowsAsync<SdkException>(() => client.CallToolAsync("add",args));
        else Assert.Contains("7",(await client.CallToolAsync("add",args)).ToJsonString());
    }
}
