using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Protocol;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatGPTWebSdk.Tests;

public sealed class NativeResponseTests
{
    private const string End = """{"type":"response.completed","sequence_number":3,"response":{"id":"resp_test","status":"completed"}}""";
    private const string Delta = """{"type":"response.output_text.delta","sequence_number":2,"delta":"hello"}""";

    [Fact]
    public async Task RealSocketReusesTheConnectionAcrossFragmentedResponses()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.UseWebSockets();
        var requests = new List<JsonObject>();
        int upgrades = 0;
        server.Map("/v1/responses", async context =>
        {
            Interlocked.Increment(ref upgrades);
            if (context.Request.Headers.Authorization != "Bearer test-key") { context.Response.StatusCode = 401; return; }
            using var ws = await context.WebSockets.AcceptWebSocketAsync();
            var bytes = new byte[8192];
            for (int i = 0; i < 2; i++)
            {
                using var frame = new MemoryStream();
                ValueWebSocketReceiveResult received;
                do {
                    received = await ws.ReceiveAsync(bytes.AsMemory(), ct);
                    frame.Write(bytes, 0, received.Count);
                } while (!received.EndOfMessage);
                requests.Add(JsonNode.Parse(frame.ToArray())!.AsObject());
                foreach (var line in new[] { Delta, End })
                {
                    var message = Encoding.UTF8.GetBytes(line);
                    await ws.SendAsync(message.AsMemory(0, 5), WebSocketMessageType.Text, false, ct);
                    await ws.SendAsync(message.AsMemory(5), WebSocketMessageType.Text, true, ct);
                }
            }
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, ct);
        });
        await server.StartAsync(ct);
        using var session = new ApiSession("test-key", baseUri: new(server.Urls.Single() + "/v1/"));
        using var socket = await session.ConnectSocketAsync(ct);
        string? previous = null;
        for (int i = 0; i < 2; i++)
        {
            var events = await socket.StreamAsync(new("fixture","hello"), previous, ct).ToListAsync(ct);
            Assert.Equal("hello", events[0].Delta);
            Assert.True(events[1].IsTerminal);
            previous = events[1].ResponseId;
        }
        await server.StopAsync(ct);
        Assert.Equal(1, upgrades);
        Assert.Equal("response.create", requests[0].Text("type"));
        Assert.False(requests[0].ContainsKey("stream"));
        Assert.Equal("resp_test", requests[1].Text("previous_response_id"));
    }

    [Fact]
    public async Task ScopedMcpAndFilesArePassedAsNativeParts()
    {
        var bodies = new List<JsonObject>();
        var methods = new List<string>();
        using var http = new HttpClient(new RecordingHandler(async (request, ct) =>
        {
            methods.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            if (request.Content != null) bodies.Add((await request.Content.ReadFromJsonAsync<JsonObject>(ct))!);
            return FakeWebHandler.Json(new JsonObject { ["id"] = "conv_test" });
        }));
        string[] allowed = ["lookup"];
        var primary = new RemoteMcp("account", new("https://tools.example/mcp"), allowed);
        using var api = new ApiSession("fixture", http, [primary]);
        allowed[0] = "write";
        var conversation = await api.CreateChatAsync();
        await conversation.SendAsync(new("model", "input") { FileIds = ["file_1"], ImageIds = ["file_2"], Effort = ReasoningEffort.High });
        var chat = api.Chat(conversation.Id, [primary with { Label = "chat" }]);
        await chat.SendAsync(new("model", "ask"));
        await chat.SendAsync(new("model", "once") { Tools = [primary with { Label = "turn" }] });
        await chat.SendAsync(new("model", "none") { Tools = [] });
        await chat.RespondToApprovalAsync("model", "approval_id", false);
        await chat.GetItemsAsync();
        await chat.DeleteAsync();
        Assert.Equal("POST /v1/conversations", methods[0]);
        Assert.Equal("GET /v1/conversations/conv_test/items", methods[^2]);
        Assert.Equal("DELETE /v1/conversations/conv_test", methods[^1]);
        var body = bodies[1];
        Assert.Equal("conv_test", body.Text("conversation"));
        Assert.Equal("high", body["reasoning"].Text("effort"));
        Assert.Equal("input_file", body["input"]![0]!["content"]![1].Text("type"));
        Assert.Equal("file_2", body["input"]![0]!["content"]![2].Text("file_id"));
        Assert.Equal("lookup", body["tools"]![0]!["allowed_tools"]![0]!.GetValue<string>());
        Assert.Equal("always", body["tools"]![0].Text("require_approval"));
        Assert.Equal("account", body["tools"]![0].Text("server_label"));
        Assert.Equal("chat", bodies[2]["tools"]![0].Text("server_label"));
        Assert.Equal("turn", bodies[3]["tools"]![0].Text("server_label"));
        Assert.Null(bodies[4]["tools"]);
        Assert.False(bodies[5]["input"]![0].Number<bool>("approve"));
    }

    [Theory]
    [InlineData("http://example.org/")]
    [InlineData("https://user@example.org/")]
    [InlineData("https://example.org/?auth=x")]
    [InlineData("https://example.org/#x")]
    [InlineData("file:///tmp/tools")]
    public void RemoteMcpRejectsUnsafeEndpoints(string endpoint) =>
        Assert.Throws<ArgumentException>(() => new ApiSession("fixture", tools: [new("tools", new(endpoint))]));

    [Theory]
    [InlineData("response.created", ResponseEventKind.Created)]
    [InlineData("response.output_text.delta", ResponseEventKind.Text)]
    [InlineData("response.mcp_call_arguments.delta", ResponseEventKind.FunctionArguments)]
    [InlineData("response.function_call_arguments.delta", ResponseEventKind.FunctionArguments)]
    [InlineData("response.mcp_list_tools.in_progress", ResponseEventKind.McpDiscovery)]
    [InlineData("response.mcp_list_tools.failed", ResponseEventKind.McpDiscovery)]
    [InlineData("response.mcp_list_tools.completed", ResponseEventKind.McpDiscovery)]
    [InlineData("response.mcp_call.in_progress", ResponseEventKind.McpProgress)]
    [InlineData("response.mcp_call.completed", ResponseEventKind.McpProgress)]
    [InlineData("response.mcp_call.failed", ResponseEventKind.McpProgress)]
    [InlineData("response.incomplete", ResponseEventKind.Incomplete)]
    [InlineData("response.cancelled", ResponseEventKind.Cancelled)]
    [InlineData("response.failed", ResponseEventKind.Failed)]
    [InlineData("error", ResponseEventKind.Failed)]
    [InlineData("future", ResponseEventKind.Unknown)]
    public void ResponseEventsClassifyWithoutExecuting(string type, ResponseEventKind kind)
    {
        var next = ResponseEvent.Parse(new JsonObject { ["type"] = type, ["delta"] = "private" }.ToJsonString());
        Assert.Equal(kind, next.Kind);
        Assert.DoesNotContain("private", next.ToString());
    }

    [Theory]
    [InlineData("mcp_approval_request", ResponseEventKind.McpApproval)]
    [InlineData("mcp_call", ResponseEventKind.McpResult)]
    [InlineData("mcp_list_tools", ResponseEventKind.McpDiscovery)]
    [InlineData("function_call", ResponseEventKind.FunctionCall)]
    [InlineData("image_generation_call", ResponseEventKind.File)]
    [InlineData("file_search_call", ResponseEventKind.File)]
    [InlineData("other", ResponseEventKind.Unknown)]
    public void OnlyFinishedItemsHaveARecognizedAction(string type, ResponseEventKind kind)
    {
        var json = new JsonObject { ["type"] = "response.output_item.done", ["item"] = new JsonObject { ["type"] = type, ["id"] = "item" } };
        Assert.Equal(kind, ResponseEvent.Parse(json.ToJsonString()).Kind);
        json["type"] = "response.output_item.added";
        Assert.Equal(ResponseEventKind.Unknown, ResponseEvent.Parse(json.ToJsonString()).Kind);
    }

    private static HttpResponseMessage StreamResponse(params string[] lines) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(string.Concat(lines.Select(line => "data: " + line + "\r\n\r\n")), Encoding.UTF8, "text/event-stream")
    };

    [Fact]
    public async Task ResumptionReadsOnlyNewEventsAndNeverReplaysInput()
    {
        using var http = new HttpClient(new RecordingHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/v1/responses/resp_test", request.RequestUri!.AbsolutePath);
            Assert.Contains("starting_after=1", request.RequestUri.Query);
            Assert.Contains("stream=true", request.RequestUri.Query);
            Assert.Null(request.Content);
            return Task.FromResult(StreamResponse("""{"type":"response.created","sequence_number":1}""", Delta, Delta, End));
        }));
        using var api = new ApiSession("test", http);
        var frames = await api.ResumeAsync("resp_test", 1).ToListAsync();
        Assert.Equal([ResponseEventKind.Text, ResponseEventKind.Completed], frames.Select(f => f.Kind));
        Assert.All(frames, f => Assert.Equal("resp_test", f.ResponseId));
    }

    [Theory]
    [InlineData("[DONE]", "response_interrupted")]
    [InlineData("""{"type":"response.completed","response":{"id":"other"}}""", "response_mismatch")]
    [InlineData("""{"type":"response.completed","response":{"id":"resp_test","status":"failed"}}""", "invalid_protocol_response")]
    [InlineData("""{"type":"response.completed"}""", "invalid_protocol_response")]
    [InlineData("private-invalid", "invalid_protocol_response")]
    public async Task InvalidEndCannotBecomeSuccess(string end, string code)
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => Task.FromResult(StreamResponse(Delta, end))));
        using var api = new ApiSession("test", http);
        var error = await Assert.ThrowsAsync<SdkException>(async () => await api.ResumeAsync("resp_test", 0).ToListAsync());
        Assert.Equal(code, error.Code);
        Assert.DoesNotContain("private", error.ToString());
    }
}
