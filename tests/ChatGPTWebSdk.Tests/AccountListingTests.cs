using System.Text.Json.Nodes;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class AccountListingTests
{
    private static WebSession Session(HttpClient http) => new(new StaticWebCredentialProvider("test", new() { AccessToken = "test" }),
        new("test", "reader"), http: http);

    [Fact]
    public async Task DotDiscoveryDoesNotOpenOrReadRooms()
    {
        int calls = 0;
        using var http = new HttpClient(new RecordingHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/backend-api/tbo", request.RequestUri!.AbsolutePath);
            Assert.Contains("include_room_preview=false", request.RequestUri.Query);
            if (calls++ > 0)
            {
                Assert.Contains("cursor=next%26more", request.RequestUri.Query);
                return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse("""{"items":[]}""")));
            }
            return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse("""
                {"items":[{"id":"dot~one","is_primary":true,"display_name":"private","has_user_message":false,
                 "model_options":[{"slug":"new","thinking_efforts":["standard"]}]}],"cursor":"next&more"}
                """)));
        }));
        await using var session = Session(http);
        var first = await session.Dots.ListAsync();
        var dot = Assert.Single(first.Items);
        Assert.True(dot.IsPrimary);
        Assert.False(dot.HasUserMessage);
        Assert.Null(dot.RoomId);
        Assert.Equal("new", Assert.Single(dot.Models).Id);
        Assert.DoesNotContain("private", first.ToString());
        Assert.Empty((await session.Dots.ListAsync(first.Cursor)).Items);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task SidebarPreviewsAndChatPagesUseDistinctCursors()
    {
        using var http = new HttpClient(new RecordingHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var uri = request.RequestUri!;
            Assert.Contains("include_local_thread_placeholders=false", uri.Query);
            if (uri.AbsolutePath.EndsWith("/sidebar"))
            {
                Assert.Contains("conversations_per_gizmo=3", uri.Query);
                return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse("""
                    {"cursor":"next-project","items":[{"gizmo":{"gizmo":{"id":"g-p-one","display":{"name":"private"}},
                    "has_tpp_conversation":true},"conversations":{"cursor":"chat&next","items":[{"id":"first","gizmo_id":"g-p-one"}]}}]}
                    """)));
            }
            Assert.Equal("/backend-api/gizmos/g-p-one/conversations", uri.AbsolutePath);
            Assert.Contains("cursor=chat%26next", uri.Query);
            return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse("""
                {"items":[{"gizmo_id":"g-p-one","id":"second","conversation_origin":"tpp"}]}
                """)));
        }));
        await using var session = Session(http);
        var page = await session.ListProjectsAsync(conversationsPerProject: 3);
        Assert.Equal("next-project", page.Cursor);
        var project = Assert.Single(page.Items);
        Assert.True(project.HasMergedChats);
        Assert.DoesNotContain("private", project.ToString());
        Assert.Equal("first", Assert.Single(project.RecentChats.Items).Id);
        var next = await session.ListProjectChatsAsync(project.Id, project.RecentChats.Cursor);
        Assert.Null(next.Cursor);
        Assert.Equal("tpp", Assert.Single(next.Items).Origin);
    }

    [Fact]
    public async Task CrossProjectRowsAreRejected()
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => Task.FromResult(FakeWebHandler.Json(
            JsonFields.Parse("""{"items":[{"gizmo_id":"g-p-other","id":"second"}]}""")))));
        await using var session = Session(http);
        var ex = await Assert.ThrowsAsync<SdkException>(() => session.ListProjectChatsAsync("g-p-one"));
        Assert.Equal("project_binding_conflict", ex.Code);
    }

    [Theory]
    [InlineData("dots")]
    [InlineData("projects")]
    [InlineData("chats")]
    public async Task RefuseRepeatedCursors(string resource)
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => Task.FromResult(FakeWebHandler.Json(
            JsonFields.Parse("""{"items":[],"cursor":"same"}""")))));
        await using var session = Session(http);
        Task Work() => resource switch
        {
            "dots" => session.Dots.ListAsync("same"),
            "projects" => session.ListProjectsAsync("same"),
            _ => session.ListProjectChatsAsync("g-p-one", "same")
        };
        Assert.Equal("cursor_repeated", (await Assert.ThrowsAsync<SdkException>(Work)).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task InvalidPageSizesCannotMakeNetworkRequests(int limit)
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => throw new InvalidOperationException()));
        await using var session = Session(http);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.Dots.ListAsync(limit: limit));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ListProjectsAsync(limit: limit));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ListProjectChatsAsync("g-p-one", limit: limit));
    }
}
