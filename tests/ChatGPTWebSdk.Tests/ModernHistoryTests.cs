using System.Text.Json.Nodes;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class ModernHistoryTests
{
    private static WebSession Session(HttpClient http) => new(new StaticWebCredentialProvider("test", new() { AccessToken = "test" }),
        new("test", "reader"), new() { FetchRequirements = false }, http: http);

    private static JsonObject Graph() => JsonFields.Parse("""
        {"conversation_id":"chat","current_node":"answer","conversation_origin":"tpp","mapping":{
            "first":{"parent":null,"message":{"id":"first","author":{"role":"user"},"content":{"content_type":"text","parts":["question"]}}},
            "answer":{"parent":"first","message":{"id":"answer","author":{"role":"assistant"},"content":{"content_type":"text","parts":["yes"]}}}}}
        """);

    private static JsonObject Window() => JsonFields.Parse("""
        {"conversation_id":"chat","current_node":"answer","is_starred":true,"conversation_origin":"tpp",
         "page_info":{"start_cursor":"previous","end_cursor":"next","has_previous_page":true,"has_next_page":false},
         "messages":[{"id":"msg","author":{"role":"assistant"},"channel":"final","recipient":"all",
         "metadata":{"model_slug":"example","thinking_effort":"max","attachments":[{"id":"file","name":"private"}]},
         "content":{"content_type":"multimodal_text","parts":["hello ",{"url":"private"},"world"]}}]}
        """);

    [Fact]
    public async Task RefreshImportsOriginAndParentOnlyForConfirmedIdleBranch()
    {
        var graph = Graph();
        graph.Remove("conversation_origin");
        using var http = new HttpClient(new RecordingHandler((_, _) => Task.FromResult(FakeWebHandler.Json(graph))));
        await using var session = Session(http);
        var chat = session.Chat();
        await session.Client.LinkAsync(chat.Scope, "chat");
        Assert.Null((await chat.GetStateAsync()).ConversationOrigin);
        graph["conversation_origin"] = "tpp";
        graph["current_node"] = "followup";
        graph["mapping"]!["followup"] = JsonFields.Parse("""
            {"parent":"answer","message":{"id":"followup","author":{"role":"assistant"},"status":"in_progress",
              "content":{"content_type":"text","parts":["next"]}}}
            """);
        await Assert.ThrowsAsync<SdkException>(() => chat.RefreshAsync());
        Assert.Equal("answer", (await chat.GetStateAsync()).ParentMessageId);
        graph["mapping"]!["followup"]!["message"]!["status"] = "finished_successfully";
        await chat.RefreshAsync();
        var refreshed = await chat.GetStateAsync();
        Assert.Equal("tpp", refreshed.ConversationOrigin);
        Assert.Equal("followup", refreshed.ParentMessageId);
        Assert.Equal("next", refreshed.History.Last().Text);
        graph["conversation_id"] = "other";
        await Assert.ThrowsAsync<SdkException>(() => chat.RefreshAsync());
        Assert.Equal("chat", (await chat.GetStateAsync()).ConversationId);
    }

    [Fact]
    public async Task ViewsDoNotOverwriteTheBoundGraph()
    {
        using var http = new HttpClient(new RecordingHandler((req, _) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            var uri = req.RequestUri!;
            if (uri.AbsolutePath == "/backend-api/conversation/chat") return Task.FromResult(FakeWebHandler.Json(Graph()));
            if (uri.AbsolutePath == "/backend-api/conversations/chat")
            {
                Assert.Contains("num_turns=10", uri.Query);
                Assert.Contains("include_has_versions=true", uri.Query);
                return Task.FromResult(FakeWebHandler.Json(Window()));
            }
            if (uri.AbsolutePath.EndsWith("/stream_status"))
                return Task.FromResult(FakeWebHandler.Json(new JsonObject { ["status"] = "COMPLETE" }));
            Assert.Equal("/backend-api/conversation/chat/messages/first/edit-revision", uri.AbsolutePath);
            Assert.Contains("expected_current_node=answer", uri.Query);
            Assert.Contains("mode=replace_latest", uri.Query);
            return Task.FromResult(FakeWebHandler.Json(new JsonObject { ["history_revision"] = "opaque", ["parent_message_id"] = "root" }));
        }));
        await using var web = Session(http);
        var chat = web.Chat();
        await web.Client.LinkAsync(chat.Scope, "chat");
        var page = await chat.GetWindowAsync();
        Assert.True(page.Starred);
        Assert.True(page.HasPreviousPage);
        Assert.False(page.HasNextPage);
        Assert.Equal("previous", page.StartCursor);
        var message = Assert.Single(page.Messages);
        Assert.Equal("max", message.Effort);
        Assert.Equal("hello world", message.Text);
        Assert.DoesNotContain("hello", message.ToString());
        Assert.Equal("file", Assert.Single(message.Attachments).Id);
        Assert.Equal("COMPLETE", await chat.GetStreamStatusAsync());
        var revision = await chat.GetEditRevisionAsync("first");
        Assert.DoesNotContain("opaque", revision.ToString());
        Assert.Equal("opaque", revision.HistoryRevision);
        await Assert.ThrowsAsync<ArgumentException>(() => chat.GetEditRevisionAsync("answer"));
        Assert.Equal(2, (await chat.GetStateAsync()).History.Count);
    }

    [Theory]
    [InlineData("channel","analysis")]
    [InlineData("recipient","tool")]
    [InlineData("role","system")]
    [InlineData("role","tool")]
    [InlineData("content_type","thoughts")]
    [InlineData("content_type","reasoning_recap")]
    [InlineData("hidden","true")]
    public void SuppressNonVisibleContent(string field, string value)
    {
        var data = Window();
        var m = data["messages"]![0]!;
        switch (field)
        {
            case "hidden": m["metadata"]!["is_visually_hidden_from_conversation"] = true; break;
            case "content_type": m["content"]![field] = value; break;
            case "role": m["author"]![field] = value; break;
            default: m[field] = value; break;
        }
        Assert.Empty(ChatWindow.FromWeb(data, "chat").Messages);
    }

    [Fact]
    public void MismatchedWindowRejected() =>
        Assert.Equal("conversation_mismatch", Assert.Throws<SdkException>(() => ChatWindow.FromWeb(Window(), "other")).Code);

    [Theory]
    [InlineData(true,true)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public async Task StarMutationRequiresConfirmation(bool starred, bool success)
    {
        int patches = 0;
        using var http = new HttpClient(new RecordingHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get) return FakeWebHandler.Json(Graph());
            Assert.Equal(HttpMethod.Patch, req.Method);
            Assert.Equal("/backend-api/conversation/chat", req.RequestUri!.AbsolutePath);
            Assert.Equal(starred, JsonFields.Parse(await req.Content!.ReadAsStringAsync(ct)).Number<bool>("is_starred"));
            patches++;
            return FakeWebHandler.Json(new JsonObject { ["success"] = success });
        }));
        await using var web = Session(http);
        var chat = web.Chat();
        await web.Client.LinkAsync(chat.Scope, "chat");
        if (success) await chat.StarAsync(starred);
        else Assert.Equal("star_unconfirmed", (await Assert.ThrowsAsync<SdkException>(() => chat.StarAsync(starred))).Code);
        Assert.Equal(1, patches);
    }

    [Fact]
    public async Task AccountFiltersPreserveOffsetsDespitePageOverlap()
    {
        int pages = 0;
        using var http = new HttpClient(new RecordingHandler((req, _) =>
        {
            var query = req.RequestUri!.Query;
            Assert.Contains("conversation_origin=tpp", query);
            Assert.Contains("is_starred=true", query);
            Assert.Contains("is_archived=false", query);
            Assert.Contains("offset=" + (3 + 2 * pages), query);
            string[] ids = pages++ == 0 ? ["a", "b"] : ["b", "c"];
            var items = new JsonArray();
            foreach (string id in ids) items.Add(new JsonObject { ["id"] = id, ["conversation_origin"] = "tpp", ["is_starred"] = true });
            return Task.FromResult(FakeWebHandler.Json(new JsonObject { ["items"] = items, ["total"] = 7 }));
        }));
        await using var web = Session(http);
        var rows = new List<string>();
        await foreach (var row in web.ListAccountChatsAsync(new WebConversationQuery
            { Offset = 3, Limit = 2, ConversationOrigin = "tpp", Starred = true, Archived = false }))
        {
            Assert.Equal("tpp", row.Origin);
            Assert.True(row.Starred);
            rows.Add(row.Id);
        }
        Assert.Equal(["a", "b", "c"], rows);
        Assert.Equal(2, pages);
    }

    [Fact]
    public async Task UnlinkedChatDoesNotIssueARequest()
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => throw new InvalidOperationException()));
        await using var web = Session(http);
        var chat = web.Chat();
        await Assert.ThrowsAsync<SdkException>(() => chat.GetWindowAsync());
        await Assert.ThrowsAsync<SdkException>(() => chat.StarAsync());
        await Assert.ThrowsAsync<SdkException>(() => chat.GetStreamStatusAsync());
        await Assert.ThrowsAsync<SdkException>(() => chat.GetEditRevisionAsync("first"));
    }
}
