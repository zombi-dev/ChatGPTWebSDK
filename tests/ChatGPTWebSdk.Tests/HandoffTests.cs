using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class HandoffTests
{
    const string Begin = """{"conversation_id":"chat","type":"resume_conversation_token","token":"private"}""";
    const string Handoff = """{"conversation_id":"chat","type":"stream_handoff","turn_exchange_id":"exchange","options":[{"topic_id":"private","type":"subscribe_ws_topic"}]}""";
    private static readonly ConversationScope Owner = new("test", "user");

    private static JsonObject Remote() => JsonFields.Parse("""
    {"conversation_id":"chat","current_node":"assistant","mapping":{
        "input":{"parent":null,"message":{"id":"input","author":{"role":"user"},"metadata":{"turn_exchange_id":"exchange"}}},
        "assistant":{"parent":"input","message":{"id":"assistant","author":{"role":"assistant"},"channel":"final","recipient":"all",
            "status":"finished_successfully","end_turn":true,"metadata":{"turn_exchange_id":"exchange"},
            "content":{"content_type":"text","parts":["response"]}}}}}
    """);

    private sealed class Handler : HttpMessageHandler
    {
        public JsonObject Graph = Remote();
        public int Reads, Sends;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get)
            {
                Reads++;
                Assert.Equal("/backend-api/conversation/chat", request.RequestUri!.AbsolutePath);
                return Task.FromResult(FakeWebHandler.Json(Graph));
            }
            Sends++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/backend-api/conversation", request.RequestUri!.AbsolutePath);
            var sse = $"data: {Begin}\n\ndata: {Handoff}\n\ndata: [DONE]\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse,Encoding.UTF8,"text/event-stream") });
        }
    }

    private static ChatGptWebClient Client(HttpClient http, int reads) =>
        new(new ChatGptWebTransport(http, new StaticWebCredentialProvider("test", new() { AccessToken = "test" }),
            new() { FetchRequirements = false, HandoffReadLimit = reads }), new InMemoryConversationStore());
    private static WebTurnRequest Turn(bool temporary = false) => new()
        { Model = "test", Messages = [new("input","user","hello")], TemporaryChat = temporary };

    [Fact]
    public void ProtocolSecretsAndTerminalMarkerCannotCompleteHandoff()
    {
        var decoder = new WebStreamDecoder();
        Assert.Null(decoder.Decode(new(Begin)).Raw);
        Assert.Null(decoder.Decode(new(Handoff)).Raw);
        Assert.True(decoder.IsHandedOff);
        Assert.False(decoder.Decode(new("[DONE]")).Completed);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task HistoryConfirmsTheSingleSentTurn(bool temporary)
    {
        var handler = new Handler();
        handler.Graph["is_temporary_chat"] = temporary;
        using var http = new HttpClient(handler);
        await using var client = Client(http, 1);
        var events = new List<WebChatEvent>();
        await foreach (var item in client.StreamAsync(Owner, Turn(temporary))) events.Add(item);
        Assert.Equal("response", string.Concat(events.Select(e => e.Update.Delta)));
        Assert.Equal("assistant", events[^1].Response!.MessageId);
        Assert.All(events, item => Assert.Null(item.Update.Raw));
        Assert.Equal(1, handler.Reads);
        Assert.Equal(1, handler.Sends);
        var state = await client.GetStateAsync(Owner);
        Assert.False(state.RequiresReconciliation);
        Assert.Null(state.PendingTurnExchangeId);
        Assert.Equal(2,state.History.Count);
    }

    [Theory]
    [InlineData("different_reply")]
    [InlineData("different_input")]
    [InlineData("unrelated")]
    [InlineData("busy")]
    [InlineData("failed")]
    [InlineData("wrong_chat")]
    [InlineData("private")]
    [InlineData("analysis")]
    [InlineData("temporary")]
    [InlineData("disabled")]
    public async Task NeverAdoptAnUnconfirmedReplyOrRepeatThePost(string reason)
    {
        var handler = new Handler();
        var final = handler.Graph["mapping"]!["assistant"]!["message"]!;
        switch (reason)
        {
            case "different_reply": final["metadata"]!["turn_exchange_id"] = "other"; break;
            case "different_input": handler.Graph["mapping"]!["input"]!["message"]!["metadata"]!["turn_exchange_id"] = "other"; break;
            case "unrelated": handler.Graph["mapping"]!["assistant"]!["parent"] = null; break;
            case "busy": final["end_turn"] = false; break;
            case "failed": final["status"] = "failed"; break;
            case "wrong_chat": handler.Graph["conversation_id"] = "other"; break;
            case "private": final["metadata"]!["is_visually_hidden_from_conversation"] = true; break;
            case "analysis": final["channel"] = "analysis"; break;
            case "temporary": handler.Graph["is_temporary_chat"] = true; break;
        }
        using var http = new HttpClient(handler);
        await using var client = Client(http, reason == "disabled" ? 0 : 1);
        await Assert.ThrowsAnyAsync<SdkException>(() => client.SendAsync(Owner,Turn()));
        Assert.True((await client.GetStateAsync(Owner)).RequiresReconciliation);
        Assert.Equal(reason == "disabled" ? 0 : 1, handler.Reads);
        await Assert.ThrowsAsync<ConversationReconciliationException>(() => client.SendAsync(Owner,Turn()));
        Assert.Equal(1, handler.Sends);
        if (reason is "different_reply" or "different_input")
            await Assert.ThrowsAsync<SdkException>(() => client.ReconcileAsync(Owner));
        handler.Graph = Remote();
        await client.ReconcileAsync(Owner);
        Assert.False((await client.GetStateAsync(Owner)).RequiresReconciliation);
    }

    [Theory, InlineData(-1), InlineData(361)]
    public void InvalidBudgetFailsBeforeNetworkAccess(int limit)
    {
        using var http = new HttpClient(new Handler());
        Assert.Throws<ArgumentOutOfRangeException>(() => Client(http,limit));
    }
}
