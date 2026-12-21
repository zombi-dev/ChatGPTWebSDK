using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Dots;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

// Synthetic room shapes. No copied identifiers, signed URLs, profile data or conversations.
public sealed class DotSessionTests
{
    private static WebSession Session(HttpClient http, DotOptions? options = null, IConversationStore? store = null, string user = "user") =>
        new(new StaticWebCredentialProvider("account", new() { AccessToken = "synthetic" }), new("account", user),
            http: http, dots: options, store: store);

    private sealed class Rooms : HttpMessageHandler
    {
        public JsonObject Profile = JsonFields.Parse("""
        {"id":"dot~id","messaging_room_id":"room","active_root_thread_id":"root","model_options":["auto",{"slug":"fast"}],"model_picker_enabled":true}
        """);
        public JsonObject Room = JsonFields.Parse("""
        {"id":"room","aeon_id":"dot~id","membership_status":"active","members":[{"account_user_id":"person"},{"account_user_id":"bot","aeon_id":"dot~id"}]}
        """);
        public Func<string,int,JsonObject>? Page;
        public int Reads, Posts, Receipts;
        public bool LoseResponse;
        public string LiveRoom = "room";
        public HttpStatusCode? ActivityError;
        public Guid? LastSent;
        public static JsonObject Message(string id, string sender = "bot", bool deleted = false) => new()
        {
            ["id"] = id, ["role"] = "user", ["account_user_id"] = sender, ["created_at"] = "2026-01-01T10:00:00Z",
            ["content"] = JsonFields.Parse("""{"text":"private","attachments":[{"type":"file","file_id":"f","file":{"name":"test","image_metadata":{"width":40,"height":20}}}]}"""),
            ["reply_to"] = new JsonObject { ["message_id"] = "prev" },
            ["deleted_at"] = deleted ? "2026-01-01T11:00:00Z" : null, ["preview"] = "preview"
        };
        public static JsonObject Batch(params JsonNode[] messages) => new() { ["items"] = new JsonArray(messages) };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!;
            if (request.Method == HttpMethod.Get) Assert.False(request.Headers.Contains("OpenAI-Sentinel-Token"));
            switch (url.AbsolutePath)
            {
                case "/backend-api/tbo/by-thread/root":
                case "/backend-api/tbo/dot~id": return FakeWebHandler.Json(Profile);
                case "/backend-api/tbo/dot~id/threads": return FakeWebHandler.Json(JsonFields.Parse("""{"items":[{"thread_id":"root","is_dot_managed":true}],"cursor":"next"}"""));
                case "/backend-api/tbo/dot~id/activity/header" when ActivityError.HasValue: return new(ActivityError.Value);
                case "/backend-api/messaging/rooms/room/live":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Assert.Null(request.Content);
                    var ready = new JsonObject { ["room_id"] = LiveRoom, ["type"] = "calpico-room-live-ready", ["version"] = 1 };
                    return new(HttpStatusCode.OK) { Content = new StringContent("data: " + ready.ToJsonString() +
                        "\r\n\r\ndata: {\"type\":\"new-event\"}\n\n", System.Text.Encoding.UTF8, "text/event-stream") };
                case "/backend-api/messaging/rooms/room/browser-activity/cursor":
                    Assert.Equal(HttpMethod.Post,request.Method);
                    Assert.Equal("?message_id=m",url.Query);
                    return new(HttpStatusCode.OK) { Content = new StringContent("""
                    {"type":"future"}
                    {"type":"browser-cursor-target","payload":{"x":2.5,"y":4.5,"sequence":1,"tab_id":"private"}}
                    """, System.Text.Encoding.UTF8, "application/x-ndjson") };
                case "/backend-api/messaging/rooms/room/browser-activity":
                    Assert.Contains("min_updated_at=", url.Query);
                    return FakeWebHandler.Json(JsonFields.Parse("""{"turn_ended":true,"activity_title":"private","preview_url":"private"}"""));
                case "/backend-api/tbo/dot~id/channels/slack":
                    return FakeWebHandler.Json(JsonFields.Parse("""{"connection":null,"workspaces":[]}"""));
                case "/backend-api/tbo/dot~id/channels/email":
                    return FakeWebHandler.Json(JsonFields.Parse("""{"aeon_id":"dot~id","status":"active","email_address":"private"}"""));
                case "/backend-api/tbo/dot~id/activity/header": return FakeWebHandler.Json(JsonFields.Parse("""{"text":"status","should_shimmer_dot_name":true}"""));
                case "/backend-api/tbo/dot~id/activity/topics": return FakeWebHandler.Json(JsonFields.Parse("""{"data":[{"id":"topic","status":"active"}]}"""));
                case "/backend-api/messaging/rooms/room": return FakeWebHandler.Json(Room);
                case "/backend-api/messaging/rooms/room/read":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Receipts++;
                    return new(HttpStatusCode.NoContent);
                case "/backend-api/messaging/rooms/room/messages" when request.Method == HttpMethod.Get:
                    return FakeWebHandler.Json(Page?.Invoke(url.Query, ++Reads) ?? Batch());
                case "/backend-api/messaging/rooms/room/messages":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    Posts++;
                    Assert.Equal("synthetic-once", request.Headers.GetValues("OpenAI-Sentinel-Token").Single());
                    var body = await request.Content!.ReadFromJsonAsync<JsonObject>(ct);
                    Assert.Equal(body.Required("request_id"), body.Required("idempotency_token"));
                    Assert.Equal("hello", body!["content"].Text("text"));
                    LastSent = Guid.Parse(body.Required("request_id"));
                    if (LoseResponse) throw new HttpRequestException();
                    var result = Message("accepted","person");
                    result["request_id"] = LastSent.ToString();
                    return FakeWebHandler.Json(result);
                default: throw new InvalidOperationException("Unknown fixture endpoint");
            }
        }
    }

    [Fact]
    public async Task OpenFromThreadReadOldestFirstAndMarkReadOnlyOnDemand()
    {
        var fixture = new Rooms { Page = (query, _) => query.Contains("before=a") ? Rooms.Batch() :
            query.Contains("before=b") ? Rooms.Batch(Rooms.Message("a", "person"), Rooms.Message("b")) :
                Rooms.Batch(Rooms.Message("b"), Rooms.Message("c", deleted:true), Rooms.Message("d")) };
        using var http = new HttpClient(fixture);
        await using var web = Session(http);
        var room = await web.Dots.OpenByThreadAsync("root");
        Assert.True(room.Profile.ModelPickerEnabled);
        Assert.Equal(["auto","fast"], room.Profile.Models.Select(m => m.Id));
        var messages = await room.GetHistoryAsync();
        Assert.Equal(["a","b","d"], messages.Select(m => m.Id));
        Assert.Equal(DotAuthor.Person, messages[0].Author);
        Assert.Equal(DotAuthor.Dot, messages[1].Author);
        Assert.Equal(40, Assert.Single(messages[1].Files).Width);
        Assert.Equal("prev", messages[2].ReplyTo);
        Assert.DoesNotContain("private", messages[1].ToString());
        Assert.True((await room.GetActivityAsync()).Active);
        Assert.Equal("active", Assert.Single((await room.GetTopicsAsync()).Items).Status);
        Assert.True(Assert.Single((await room.GetThreadsAsync()).Items).Managed);
        Assert.Equal(0, fixture.Receipts);
        await room.MarkReadAsync(messages[^1].CreatedAt);
        Assert.Equal(1, fixture.Receipts);
    }

    [Theory]
    [InlineData("profile")]
    [InlineData("id")]
    [InlineData("missing")]
    [InlineData("membership_status")]
    [InlineData("members")]
    [InlineData("aeon_id")]
    public async Task MustVerifyProfileAndRoomBeforeBinding(string field)
    {
        var fixture = new Rooms();
        if (field == "profile") fixture.Profile["id"] = "wrong";
        else if (field == "missing") fixture.Profile.Remove("messaging_room_id");
        else if (field == "members") fixture.Room["members"] = new JsonArray();
        else fixture.Room[field] = "wrong";
        using var http = new HttpClient(fixture);
        await using var web = Session(http);
        await Assert.ThrowsAnyAsync<SdkException>(() => web.Dots.OpenAsync("https://chatgpt.com/dots/dot~id"));
        Assert.Equal(0, fixture.Posts);
    }

    [Fact]
    public async Task SharedStoreRejectsCrossUserBinding()
    {
        using var http = new HttpClient(new Rooms());
        var store = new InMemoryConversationStore();
        await using var alice = Session(http, store:store);
        await using var bob = Session(http, store:store, user:"bob");
        await alice.Dots.OpenAsync("dot~id");
        await Assert.ThrowsAnyAsync<SdkException>(() => bob.Dots.OpenAsync("dot~id"));
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task PickerRepliesAreTypedAndDeletedChoicesStayPrivate(bool deleted)
    {
        var prompt = Rooms.Message("prompt", deleted: deleted);
        prompt["message_metadata"] = JsonFields.Parse("""{"option_picker":{"options":["sensitive","two"]}}""");
        var reply = Rooms.Message("reply", "person", deleted);
        reply["message_metadata"] = JsonFields.Parse("""{"option_picker":{"selection":1}}""");
        using var http = new HttpClient(new Rooms { Page = (_,_) => Rooms.Batch(prompt, reply) });
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        var page = await room.GetPageAsync();
        Assert.Equal(!deleted, page.Items[0].HasOptionPicker);
        Assert.Equal(deleted ? null : "sensitive", page.Items[0].OptionPicker?.Options.First());
        Assert.Equal(deleted ? null : (int?)1, page.Items[1].OptionPicker?.Selection);
        Assert.DoesNotContain("sensitive", page.Items[0].OptionPicker?.ToString() ?? "");
        Assert.DoesNotContain("prompt", page.ToString());
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task RejectCrossRoomMessages(bool envelope)
    {
        var row = Rooms.Message("test");
        var page = Rooms.Batch(row);
        (envelope ? page : row)["room_id"] = "someone-else";
        using var http = new HttpClient(new Rooms { Page = (_,_) => page });
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        Assert.Equal("dot_room_mismatch", (await Assert.ThrowsAsync<SdkException>(() => room.GetPageAsync())).Code);
    }

    [Fact]
    public async Task WatchCanCatchUpAndReportsEditsAndDeletions()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var fixture = new Rooms { Page = (query, read) =>
        {
            if (read == 1) return Rooms.Batch(Rooms.Message("1"), Rooms.Message("2"));
            if (!query.Contains("before=")) return Rooms.Batch(Rooms.Message("3"), Rooms.Message("4"));
            var updated = Rooms.Message("1");
            updated["updated_at"] = "2026-01-01T14:00:00Z";
            return Rooms.Batch(updated, Rooms.Message("2", deleted:true));
        } };
        using var http = new HttpClient(fixture);
        await using var web = Session(http, new() { PollInterval = TimeSpan.FromSeconds(1) });
        var room = await web.Dots.OpenAsync("dot~id");
        var events = await room.WatchAsync(ct:deadline.Token).Take(4).ToListAsync(deadline.Token);
        Assert.Equal([DotEventKind.Updated, DotEventKind.Deleted, DotEventKind.Created, DotEventKind.Created], events.Select(e=>e.Kind));
        Assert.Null(events[1].Message.Text);
        Assert.Empty(events[1].Message.Files);
        Assert.Equal(3, fixture.Reads);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task NonAdvancingHistoryCannotLoopOrSilentlyTruncate(bool repeat)
    {
        using var http = new HttpClient(new Rooms { Page = (_, read) => Rooms.Batch(Rooms.Message(repeat ? "a" : $"m{read}")) });
        await using var web = Session(http, new() { MaxHistoryPages = 2 });
        var room = await web.Dots.OpenAsync("dot~id");
        Assert.Equal(repeat ? "cursor_repeated" : "history_limit", (await Assert.ThrowsAsync<SdkException>(() => room.GetHistoryAsync())).Code);
    }

    [Theory, InlineData("missing"), InlineData("empty"), InlineData("invalid"), InlineData("paused"), InlineData("admin")]
    public async Task NeverInventAuthorizationOrSendWhilePaused(string reason)
    {
        var fixture = new Rooms();
        fixture.Profile["is_paused"] = reason == "paused";
        fixture.Profile["is_admin_paused"] = reason == "admin";
        using var http = new HttpClient(fixture);
        await using var web = Session(http, new() { AuthorizeMessage = reason == "missing" ? null :
            (_,_,_) => ValueTask.FromResult(reason == "invalid" ? "x\ny" : reason == "empty" ? "" : "synthetic-once") });
        var room = await web.Dots.OpenAsync("dot~id");
        await Assert.ThrowsAnyAsync<SdkException>(() => room.SendAsync("hello"));
        Assert.Equal(0, fixture.Posts);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task SendExactlyOnceAndReconcileByRequestId(bool disconnect)
    {
        var fixture = new Rooms { LoseResponse = disconnect };
        using var http = new HttpClient(fixture);
        int calls = 0;
        await using var web = Session(http, new() { AuthorizeMessage = (_,_,_) => { calls++; return ValueTask.FromResult("synthetic-once"); } });
        var room = await web.Dots.OpenAsync("dot~id");
        var id = Guid.NewGuid();
        if (disconnect)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => room.SendAsync("hello", id));
            await Assert.ThrowsAsync<ConversationReconciliationException>(() => room.SendAsync("hello"));
            await Assert.ThrowsAsync<ConversationReconciliationException>(() => room.ReconcileAsync());
            var accepted = Rooms.Message("accepted", "person");
            accepted["request_id"] = id.ToString();
            fixture.Page = (query,_) => query.Contains("before=") ? Rooms.Batch() : Rooms.Batch(accepted);
            int reads = fixture.Reads;
            Assert.Equal(id, (await room.ReconcileAsync())!.RequestId);
            Assert.Equal(reads + 1, fixture.Reads);
        }
        else Assert.Equal(id, (await room.SendAsync("hello", id)).RequestId);
        Assert.Null(await room.ReconcileAsync());
        Assert.Equal(1, fixture.Posts);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task RoomMcpEnforcesPolicyAndCallIdsWithoutPostingText()
    {
        var fixture = new Rooms();
        using var http = new HttpClient(fixture);
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        var server = new McpServerConfiguration
        {
            Label = "math", Command = "node", Arguments = [Path.Combine(AppContext.BaseDirectory,"Fixtures","mcp-server.mjs")],
            Transport = McpWebTransport.Stdio, AllowedTools = ["add"]
        };
        room.Tools.Configure(new() { Servers = [server] });
        Assert.Equal("add", Assert.Single(await room.Tools.ListAsync()).Tool.Name);
        Assert.Empty(await web.Chat().Tools.ListAsync());
        var args = new JsonObject { ["a"] = 1, ["b"] = 2 };
        var sum = await room.Tools.CallAsync("math", "add", args, "call1");
        Assert.Contains("3", sum.ToJsonString());
        Assert.Equal("mcp_duplicate_call", (await Assert.ThrowsAsync<SdkException>(() => room.Tools.CallAsync("math", "add", args, "call1"))).Code);
        Assert.Equal("mcp_tool_denied", (await Assert.ThrowsAsync<SdkException>(() => room.Tools.CallAsync("math","echo",args))).Code);
        Assert.Empty(await room.Tools.PendingAsync());
        Assert.Equal(0, fixture.Posts);
    }

    [Fact]
    public async Task AShareDoesNotBindOrOverwritePersonalHistory()
    {
        int reads = 0;
        using var http = new HttpClient(new RecordingHandler((request,_) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            reads++;
            return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse(request.RequestUri!.AbsolutePath switch
            {
                "/backend-api/share/s" => """{"title":"snapshot"}""",
                "/backend-api/conversation/c" => """{"id":"c","current_node":"a","mapping":{"a":{"message":{"id":"a","author":{"role":"assistant"},"content":{"content_type":"text","parts":["answer"]}}}}}""",
                _ => """{"id":"wrong"}"""
            })));
        }));
        await using var web = Session(http);
        Assert.Equal("snapshot", (await web.ReadShareAsync("https://chatgpt.com/share/s")).Text("title"));
        Assert.Null((await web.Chat().GetStateAsync()).ConversationId);
        await Assert.ThrowsAsync<ArgumentException>(() => web.OpenAsync("https://chatgpt.com/share/s"));
        var chat = await web.OpenAsync("https://chatgpt.com/c/c");
        Assert.Equal("answer", Assert.Single((await chat.GetStateAsync()).History).Text);
        await web.OpenAsync("c");
        Assert.Equal(2, reads);
        Assert.Equal("conversation_mismatch", (await Assert.ThrowsAsync<SdkException>(() => web.OpenAsync("mismatch"))).Code);
    }

    [Fact]
    public async Task NativeEventStreamsExposeOnlyObservedFields()
    {
        var fixture = new Rooms();
        fixture.Room["user_room_settings"] = new JsonObject { ["notification_setting"] = "mentions" };
        using var http = new HttpClient(fixture);
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        Assert.Equal("mentions",room.Settings.NotificationSetting);
        Assert.Throws<ArgumentException>(() => web.Chat(room.Scope.ThreadId));
        var notifications = await room.SubscribeAsync().ToListAsync();
        Assert.Equal([DotNotificationKind.Ready, DotNotificationKind.Unknown], notifications.Select(n => n.Kind));
        var cursor = Assert.Single(await room.WatchCursorAsync("m").ToListAsync());
        Assert.Equal(2.5, cursor.X);
        Assert.Equal(4.5, cursor.Y);
        Assert.DoesNotContain("private",cursor.ToString());
        var activity = await room.GetBrowserActivityAsync("m", DateTimeOffset.UnixEpoch);
        Assert.True(activity.TurnEnded);
        Assert.DoesNotContain("private",activity.ToString());
        Assert.False((await room.GetSlackStatusAsync()).ConnectionPresent);
        Assert.Equal("active",(await room.GetEmailStatusAsync()).Status);
        Assert.Equal(0,fixture.Receipts);
    }

    [Fact]
    public async Task RejectOtherRoomsEvenOnReadyEvents()
    {
        using var http = new HttpClient(new Rooms { LiveRoom = "other" });
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        var error = await Assert.ThrowsAsync<SdkException>(async () => await room.SubscribeAsync().ToListAsync());
        Assert.Equal("dot_room_mismatch", error.Code);
    }

    [Theory, InlineData(401), InlineData(403), InlineData(404), InlineData(500)]
    public async Task OptionalActivityOnlyTreatsNotFoundAsAbsent(int status)
    {
        using var http = new HttpClient(new Rooms { ActivityError = (HttpStatusCode)status });
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        if (status == 404) Assert.Null(await room.TryGetActivityAsync());
        else Assert.Equal((HttpStatusCode)status, (await Assert.ThrowsAsync<SdkException>(() => room.TryGetActivityAsync())).StatusCode);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task ActivityTopicsRemainAvailableWithoutAHeader(bool absent)
    {
        var handler = new Rooms { ActivityError = absent ? HttpStatusCode.NotFound : null };
        using var http = new HttpClient(handler);
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        var result = await room.GetActivityOverviewAsync();
        Assert.Equal(absent, result.Header is null);
        Assert.Equal("topic", Assert.Single(result.Topics.Items).Id);
        Assert.Equal(0, handler.Receipts);
        if (absent)
            Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAsync<SdkException>(() => room.GetActivityAsync())).StatusCode);
    }

    [Theory, InlineData(401), InlineData(403), InlineData(429), InlineData(500)]
    public async Task ActivityOverviewPreservesServiceErrors(int status)
    {
        using var http = new HttpClient(new Rooms { ActivityError = (HttpStatusCode)status });
        await using var web = Session(http);
        var room = await web.Dots.OpenAsync("dot~id");
        Assert.Equal((HttpStatusCode)status, (await Assert.ThrowsAsync<SdkException>(() => room.GetActivityOverviewAsync())).StatusCode);
    }
}
