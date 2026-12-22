using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ChatGPTWebSdk.Tests;

public sealed class ApiChatTests
{
    private const string Reply = """{"id":"r","status":"completed","output":[{"type":"reasoning"},{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Hi"},{"type":"output_text","text":"!"}]}]}""";
    private const string Completion = """{"choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"Hi!"}}]}""";
    private const string First = "data: {\"id\":\"cc\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hi\"}}]}\n\n";
    private const string Last = "data: {\"id\":\"cc\",\"choices\":[{\"index\":0,\"delta\":{\"content\":\"!\"},\"finish_reason\":\"stop\"}]}\n\n";
    private const string Text = "data: {\"type\":\"response.output_text.delta\",\"delta\":\"Hi!\"}\n\n";
    private const string End = "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"r\",\"status\":\"completed\"}}\n\n";

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
        { Content = new StringContent(content, Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Events(string content) => new(HttpStatusCode.OK)
        { Content = new StringContent(content, Encoding.UTF8, "text/event-stream") };
    private static HttpClient Transport(List<JsonObject> requests, Func<int, HttpResponseMessage> respond) =>
        new(new RecordingHandler(async (request, ct) =>
        {
            requests.Add(JsonFields.Parse(await request.Content!.ReadAsStringAsync(ct)));
            return respond(requests.Count);
        }));

    [Theory]
    [InlineData(null, null, "https://api.openai.com/v1/responses")]
    [InlineData("https://api.openai.com/v1", ApiChatProtocol.ChatCompletions, "https://api.openai.com/v1/chat/completions")]
    [InlineData("https://other.invalid/custom/v1", null, "https://other.invalid/custom/v1/chat/completions")]
    [InlineData("https://other.invalid:9443/path/", ApiChatProtocol.Responses, "https://other.invalid:9443/path/responses")]
    public async Task TwoFormatsRespectRootCredentialEffortAndHistory(string? root, ApiChatProtocol? protocol, string url)
    {
        int credentials = 0, calls = 0;
        bool responses = url.EndsWith("/responses", StringComparison.Ordinal);
        using var http = new HttpClient(new RecordingHandler(async (request, ct) =>
        {
            Assert.Equal(url, request.RequestUri?.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"Bearer fixture-{++calls}", request.Headers.Authorization?.ToString());
            var raw = await request.Content!.ReadAsStringAsync(ct);
            foreach (var secret in new[] { "fixture-", "local-user", "local-thread" }) Assert.DoesNotContain(secret, raw);
            var body = JsonFields.Parse(raw);
            Assert.Equal("org/model:v1", body.Text("model"));
            var entries = body.Rows(responses ? "input" : "messages");
            if (responses)
            {
                Assert.False(body["store"]!.GetValue<bool>());
                Assert.All(entries, message => Assert.Equal("message", message.Text("type")));
            }
            else
            {
                Assert.False(body.ContainsKey("store"));
                Assert.All(entries, message => Assert.Null(message.Text("type")));
            }
            if (calls == 1)
            {
                Assert.Single(entries);
                Assert.Equal("first", entries[0].Text("content"));
                Assert.False(body["stream"]!.GetValue<bool>());
                Assert.Equal("low", responses ? body["reasoning"].Text("effort") : body.Text("reasoning_effort"));
                return Json(responses ? Reply : Completion);
            }
            Assert.Equal(["user", "assistant", "user"], entries.Select(e => e.Text("role")));
            Assert.Equal(["first", "Hi!", "second"], entries.Select(e => e.Text("content")));
            Assert.True(body["stream"]!.GetValue<bool>());
            Assert.False(body.ContainsKey("reasoning_effort") || body.ContainsKey("reasoning"));
            return Events(responses ? Text + End : First + Last);
        }));
        using var api = new ApiSession(_ => ValueTask.FromResult($"fixture-{++credentials}"), http, baseUri: root == null ? null : new(root));
        ApiChat Open() => api.OpenChat("org/model:v1", "local-thread", "local-user", protocol: protocol);
        Assert.Equal("Hi!", await Open().SendAsync("first", ReasoningEffort.Low));
        Assert.Equal("Hi!", string.Concat(await Open().StreamAsync("second").ToListAsync()));
        Assert.Equal(2, calls);
        Assert.Equal(2, credentials);
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Fact]
    public void NamedRootsUseCompatibilityRoutes()
    {
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/openai/", ApiEndpoints.Gemini.AbsoluteUri);
        Assert.Equal("https://openrouter.ai/api/v1/", ApiEndpoints.OpenRouter.AbsoluteUri);
        Assert.Equal("https://api.anthropic.com/v1/", ApiEndpoints.ClaudeCompatibility.AbsoluteUri);
        foreach (var root in new[] { ApiEndpoints.Gemini, ApiEndpoints.ClaudeCompatibility, ApiEndpoints.OpenRouter })
        {
            using var api = new ApiSession("fixture", baseUri: root);
            Assert.Equal(ApiChatProtocol.ChatCompletions, api.OpenChat("model").Protocol);
        }
    }

    [Theory]
    [InlineData("relative-root")]
    [InlineData("http://unsafe.invalid/v1")]
    [InlineData("https://example.invalid/path?key=private")]
    [InlineData("https://example.invalid/path#private")]
    [InlineData("https://private@example.invalid/v1")]
    [InlineData("file:///private")]
    public void InvalidRoutesFailBeforeAuthentication(string root)
    {
        var failure = Assert.Throws<ArgumentException>(() => new ApiSession(_ => throw new Exception(), baseUri: new(root, UriKind.RelativeOrAbsolute)));
        Assert.DoesNotContain("private", failure.Message);
    }

    [Theory, InlineData(""), InlineData(" "), InlineData("private\nvalue"), InlineData("private value")]
    public async Task InvalidKeysNeverLeaveTheSession(string key)
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => throw new Exception()));
        using var api = new ApiSession(key, http);
        var error = await Assert.ThrowsAsync<SdkException>(() => api.OpenChat("model").SendAsync("prompt"));
        Assert.Equal("authentication_required", error.Code);
        Assert.DoesNotContain("private", error.Message);
    }

    [Fact]
    public async Task LocalTranscriptIsScopedAndCanBeCleared()
    {
        var log = new List<JsonObject>();
        using var http = Transport(log, _ => Json(Reply));
        using var one = new ApiSession("one", http);
        using var two = new ApiSession("two", http);
        var primary = one.OpenChat("m");
        await primary.SendAsync("primary");
        await one.OpenChat("m", "other").SendAsync("secondary");
        await one.OpenChat("m", userId: "different").SendAsync("other-user");
        await one.OpenChat("other").SendAsync("other-model");
        var temp = one.OpenChat("m", temporary: true);
        Assert.True(temp.Temporary);
        await temp.SendAsync("temporary");
        await two.OpenChat("m").SendAsync("different-account");
        await one.OpenChat("m").SendAsync("follow-up");
        await primary.ClearAsync();
        await primary.SendAsync("new topic");
        await temp.SendAsync("follow-up");
        Assert.Equal([1, 1, 1, 1, 1, 1, 3, 1, 3], log.Select(body => body.Rows("input").Count));
        Assert.Equal("primary", log[6].Rows("input")[0].Text("content"));
        Assert.Equal("temporary", log[8].Rows("input")[0].Text("content"));
    }

    [Theory, InlineData(WebExecutionMode.ApiOnly), InlineData(WebExecutionMode.BrowserOnly),
        InlineData(WebExecutionMode.Hybrid), InlineData(WebExecutionMode.ExternalApi)]
    public async Task OptInDoesNotOpenABrowserOrMixAccountHistory(WebExecutionMode mode)
    {
        var log = new List<JsonObject>();
        using var http = Transport(log, _ => Json(Reply));
        using var api = new ApiSession("fixture", http);
        foreach (var (account, user) in new[] { ("a", "j"), ("b", "j"), ("a", "k"), ("a", "j") })
        {
            await using var web = new WebSession(new StaticWebCredentialProvider(account, new()), new(account, user),
                new() { Mode = mode, Browser = new() { DriverPath = "must-not-start" } });
            await web.ApiChat(api, "m").SendAsync("message");
            Assert.Equal(mode, web.Mode);
            Assert.Empty((await web.Chat("default").GetStateAsync()).History);
        }
        await api.OpenChat("m").SendAsync("independent");
        Assert.Equal([1, 1, 1, 3, 1], log.Select(body => body.Rows("input").Count));
    }

    [Theory]
    [InlineData(false, First, "response_interrupted")]
    [InlineData(false, First + "data: {\"error\":{\"message\":\"private\"}}\n\n", "api_error")]
    [InlineData(false, First + "data: {\"choices\":[{\"finish_reason\":\"length\"}]}\n\n", "api_incomplete")]
    [InlineData(false, First + "data: {\"choices\":[{\"finish_reason\":\"content_filter\"}]}\n\n", "api_incomplete")]
    [InlineData(false, First + "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{}]}}]}\n\n", "api_incomplete")]
    [InlineData(false, First + "data: {\"id\":\"other\",\"choices\":[]}\n\n", "response_mismatch")]
    [InlineData(false, First + "data: private\n\n", "invalid_protocol_response")]
    [InlineData(false, "data: [DONE]\n\n", "api_incomplete")]
    [InlineData(true, Text, "response_interrupted")]
    [InlineData(true, Text + "data: {\"type\":\"response.incomplete\"}\n\n", "api_incomplete")]
    [InlineData(true, Text + "data: {\"type\":\"error\",\"message\":\"private\"}\n\n", "api_incomplete")]
    [InlineData(true, Text + "data: {\"type\":\"response.output_item.done\",\"item\":{\"type\":\"function_call\"}}\n\n", "api_incomplete")]
    public async Task BadStreamsNeverAdvanceHistory(bool responses, string sse, string code)
    {
        var requests = new List<JsonObject>();
        using var http = Transport(requests, n => n == 1 ? Events(sse) : Json(responses ? Reply : Completion));
        using var api = new ApiSession("fixture", http, baseUri: responses ? null : ApiEndpoints.OpenRouter);
        var chat = api.OpenChat("model");
        var ex = await Assert.ThrowsAsync<SdkException>(async () => await chat.StreamAsync("private").ToListAsync());
        Assert.Equal(code, ex.Code);
        Assert.DoesNotContain("private", ex.ToString());
        await chat.SendAsync("fresh");
        Assert.Single(requests[1].Rows(responses ? "input" : "messages"));
    }

    [Theory]
    [InlineData(false, """{"choices":[{"message":{"content":"private"},"finish_reason":"length"}]}""")]
    [InlineData(false, """{"choices":[{"message":{"content":"private","tool_calls":[{}]},"finish_reason":"stop"}]}""")]
    [InlineData(false, """{"choices":[{"message":{"role":"user","content":"private"},"finish_reason":"stop"}]}""")]
    [InlineData(false, """{"error":{"message":"private"}}""")]
    [InlineData(false, """{"choices":[]}""")]
    [InlineData(false, "private-invalid-json")]
    [InlineData(true, """{"status":"incomplete","output":[]}""")]
    [InlineData(true, """{"status":"completed","output":[{"type":"function_call"}]}""")]
    [InlineData(true, """{"status":"completed","output":[]}""")]
    public async Task InvalidJsonOrPartialRepliesAreRedactedAndDiscarded(bool responses, string json)
    {
        var log = new List<JsonObject>();
        using var http = Transport(log, n => Json(n == 1 ? json : responses ? Reply : Completion));
        using var api = new ApiSession("fixture", http, baseUri: responses ? null : ApiEndpoints.OpenRouter);
        var chat = api.OpenChat("model");
        var error = await Assert.ThrowsAsync<SdkException>(() => chat.SendAsync("private"));
        Assert.DoesNotContain("private", error.ToString());
        await chat.SendAsync("retry");
        Assert.Single(log[1].Rows(responses ? "input" : "messages"));
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task AbandonedOrCancelledStreamsReleaseTheThread(bool cancel)
    {
        var log = new List<JsonObject>();
        using var http = Transport(log, n => n == 1 ? Events(First + Last) : Json(Completion));
        using var api = new ApiSession("fixture", http, baseUri: ApiEndpoints.Gemini);
        using var source = new CancellationTokenSource();
        var chat = api.OpenChat("model");
        await using (var stream = chat.StreamAsync("discard", ct: source.Token).GetAsyncEnumerator())
        {
            Assert.True(await stream.MoveNextAsync());
            Assert.Equal("Hi", stream.Current);
            if (cancel)
            {
                source.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.MoveNextAsync());
            }
        }
        await chat.SendAsync("fresh").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(log[1].Rows("messages"));
    }

    [Fact]
    public async Task ConcurrentHandlesSerializeOnlyTheSameThread()
    {
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var log = new List<JsonObject>();
        using var http = Transport(log, n => n == 1 ? Events(First + Last) : Json(Completion));
        using var api = new ApiSession("fixture", http, baseUri: ApiEndpoints.Gemini);
        await using var stream = api.OpenChat("m").StreamAsync("first", ct: timer.Token).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        var queued = api.OpenChat("m").SendAsync("later", ct: timer.Token);
        Assert.False(queued.IsCompleted);
        await api.OpenChat("m", "other").SendAsync("parallel", ct: timer.Token);
        Assert.True(await stream.MoveNextAsync());
        Assert.False(await stream.MoveNextAsync());
        Assert.Equal("Hi!", await queued);
        Assert.Equal([1, 1, 3], log.Select(b => b.Rows("messages").Count));
        Assert.Equal("Hi!", log[2].Rows("messages")[1].Text("content"));
    }

    [Fact]
    public async Task DisposedAndInvalidChatsDoNotSendRequests()
    {
        using var api = new ApiSession("fixture");
        Assert.Throws<ArgumentException>(() => api.OpenChat(""));
        Assert.Throws<ArgumentException>(() => api.OpenChat("m", userId: ""));
        Assert.Throws<ArgumentOutOfRangeException>(() => api.OpenChat("m", protocol: (ApiChatProtocol)123));
        var chat = api.OpenChat("m");
        await Assert.ThrowsAsync<ArgumentException>(() => chat.SendAsync(" "));
        Assert.Equal("api_history_limit", (await Assert.ThrowsAsync<SdkException>(() => chat.SendAsync(new string('x', 4 * 1024 * 1024 + 1)))).Code);
        api.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => chat.SendAsync("after"));
        Assert.Throws<ObjectDisposedException>(() => api.OpenChat("m"));
    }

    [Fact]
    public async Task RealHttpHandlesFragmentedSseAndRefusesRedirectsWithoutReplayingOrLeakingErrors()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        int requests = 0, redirected = 0;
        server.MapPost("/proxy/v1/chat/completions", async context =>
        {
            if (context.Request.Headers.Authorization != "Bearer synthetic") { context.Response.StatusCode = 401; return; }
            var input = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: ct);
            switch (Interlocked.Increment(ref requests))
            {
                case 1:
                    context.Response.ContentType = "text/event-stream; charset=utf-8";
                    await context.Response.WriteAsync(": comment\n\ndata: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" + First[..15], ct);
                    await context.Response.Body.FlushAsync(ct);
                    await context.Response.WriteAsync(First[15..] + "data: {\"choices\":[],\"usage\":{}}\n\ndata: [DONE]\n\n", ct);
                    break;
                case 2:
                    context.Response.StatusCode = StatusCodes.Status307TemporaryRedirect;
                    context.Response.Headers.Location = "/unexpected";
                    break;
                case 3:
                    context.Response.StatusCode = 429;
                    context.Response.Headers.RetryAfter = "5";
                    await context.Response.WriteAsync("private error", ct);
                    break;
                default:
                    if (input.Rows("messages").Count != 3) { context.Response.StatusCode = 400; return; }
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(Completion, ct);
                    break;
            }
        });
        server.MapPost("/unexpected", () => Interlocked.Increment(ref redirected));
        await server.StartAsync(ct);
        using var api = new ApiSession("synthetic", baseUri: new Uri(server.Urls.Single() + "/proxy/v1"));
        var chat = api.OpenChat("model");
        Assert.Equal(["Hi"], await chat.StreamAsync("first", ct: ct).ToListAsync(ct));
        var redirect = await Assert.ThrowsAsync<SdkException>(() => chat.SendAsync("second", ct: ct));
        Assert.Equal(HttpStatusCode.TemporaryRedirect, redirect.StatusCode);
        var limited = await Assert.ThrowsAsync<SdkException>(() => chat.SendAsync("third", ct: ct));
        Assert.Equal("rate_limit_exceeded", limited.Code);
        Assert.Equal(TimeSpan.FromSeconds(5), limited.RetryAfter);
        Assert.DoesNotContain("private", limited.ToString());
        Assert.Equal("Hi!", await chat.SendAsync("last", ct: ct));
        Assert.Equal(4, requests);
        Assert.Equal(0, redirected);
        await server.StopAsync(ct);
    }
}
