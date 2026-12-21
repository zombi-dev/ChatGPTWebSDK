using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class ModernPickerTests
{
    private static JsonObject Catalog() => JsonFields.Parse("""
    {"default_model_slug":"new-model","eligible_codex_model_slugs":["new-model"],
     "models":[{"slug":"new-model","thinking_efforts":["standard","max","new-effort"],"default_thinking_effort":"standard"},
               {"slug":"old-model","is_active":false}],
     "versions":[{"id":"current","enabled":true,"intelligence_presets":[
        {"model_slug":"new-model","preset_type":"available","thinking_effort":"standard","default_service_tier":"base",
         "service_tier_options":[{"service_tier":"base"},{"service_tier":"other"}]},
        {"model_slug":"new-model","preset_type":"available","thinking_effort":"max"},
        {"model_slug":"new-model","preset_type":"upgrade","thinking_effort":"new-effort"},
        {"model_slug":"old-model","preset_type":"available","thinking_effort":"standard"}]},
        {"id":"old","enabled":false,"intelligence_presets":[{"model_slug":"new-model","preset_type":"available","thinking_effort":"standard"}]}]}
    """);

    private static WebSession Session(HttpClient http) => new(new StaticWebCredentialProvider("test", new() { AccessToken = "test" }),
        new("test", "user"), new() { FetchRequirements = false, Endpoints = WebEndpointProfile.Modern }, http: http);

    [Fact]
    public async Task DiscoverOnlyEnabledChoices()
    {
        using var http = new HttpClient(new RecordingHandler((req, _) =>
        {
            Assert.Equal("/backend-api/models", req.RequestUri!.AbsolutePath);
            Assert.Contains("merged=true", req.RequestUri.Query);
            Assert.Contains("is_gizmo=false", req.RequestUri.Query);
            Assert.Contains("include_icons=false", req.RequestUri.Query);
            Assert.Contains("iim=false", req.RequestUri.Query);
            return Task.FromResult(FakeWebHandler.Json(Catalog()));
        }));
        await using var session = Session(http);
        var catalog = await session.GetModelPickerAsync();
        Assert.Equal("new-model", catalog.DefaultModel);
        Assert.Equal("new-model", Assert.Single(catalog.CodexEligibleModels));
        Assert.Equal(2, catalog.Presets.Count);
        Assert.Equal("standard", catalog.Select("new-model").Effort);
        Assert.Null(catalog.Select("new-model", ReasoningEffort.Max).DefaultTier);
    }

    [Fact]
    public async Task DedicatedPickerIsExplicitAndNeverAResponseFallback()
    {
        using var http = new HttpClient(new RecordingHandler((req, _) =>
        {
            Assert.Equal("/backend-api/tpp/models/", req.RequestUri!.AbsolutePath);
            Assert.DoesNotContain("merged=", req.RequestUri.Query);
            return Task.FromResult(FakeWebHandler.Json(Catalog()));
        }));
        await using var session = Session(http);
        var picker = await session.GetTppModelPickerAsync();
        Assert.Equal("current", picker.Select("new-model").GroupId);
    }

    [Fact]
    public void LatestAndNumberedGroupsAreDistinctEvenForIdenticalEfforts()
    {
        var catalog = Catalog();
        var latest = catalog["versions"]![0]!.DeepClone();
        latest["id"] = "latest";
        catalog["versions"]!.AsArray().Add(latest);
        var picker = WebModelPicker.FromWeb(catalog);
        Assert.Equal("latest", picker.Select("new-model", ReasoningEffort.Standard, "latest").GroupId);
        Assert.Equal("current", picker.Select("new-model", ReasoningEffort.Standard, "current").GroupId);
        Assert.Equal("preset_unavailable", Assert.Throws<SdkException>(() => picker.Select("new-model", ReasoningEffort.Standard)).Code);
    }

    [Theory]
    [InlineData("old-model","standard","current","model_unavailable")]
    [InlineData("new-model","standard","old","preset_unavailable")]
    [InlineData("new-model","new-effort","current","preset_unavailable")]
    [InlineData("new-model","unknown","current","effort_unavailable")]
    public void RejectUnsupportedSelections(string id, string effort, string group, string code)
    {
        var catalog = WebModelPicker.FromWeb(Catalog());
        Assert.Equal(code, Assert.Throws<SdkException>(() => catalog.Select(id, new(effort), group)).Code);
    }

    [Theory]
    [InlineData(null, "base", null)]
    [InlineData("other", "other", "g-p-sample")]
    public async Task PrepareOmitsDraftAndFollowUpOnlyAppends(string? tier, string expected, string? project)
    {
        int sends = 0, prepares = 0;
        using var http = new HttpClient(new RecordingHandler(async (req, ct) =>
        {
            var body = JsonFields.Parse(await req.Content!.ReadAsStringAsync(ct));
            Assert.Equal("tpp", body.Text("conversation_origin"));
            Assert.Equal(true, body.Number<bool>("is_merged_picker"));
            Assert.Equal("new-model", body.Text("model"));
            Assert.Equal("standard", body.Text("thinking_effort"));
            Assert.Equal(expected, body.Text("service_tier"));
            Assert.Equal(project, body.Text("gizmo_id"));
            Assert.Equal(sends == 0 ? "client-created-root" : "assistant-1", body.Text("parent_message_id"));
            if (req.RequestUri!.AbsolutePath.EndsWith("/prepare"))
            {
                prepares++;
                foreach (var key in new[] { "messages", "model_selection", "partial_query", "genui_state_snapshots" })
                    Assert.False(body.ContainsKey(key));
                return FakeWebHandler.Json(new JsonObject());
            }
            Assert.Equal("/backend-api/f/conversation", req.RequestUri.AbsolutePath);
            Assert.Equal(sends == 0 ? null : "conversation-1", body.Text("conversation_id"));
            var selection = body["model_selection"];
            Assert.Equal("merged", selection.Text("picker"));
            Assert.Equal("current", selection.Text("group_id"));
            foreach (var key in new[] { "thinking_effort", "model", "service_tier" }) Assert.Equal(body.Text(key), selection.Text(key));
            Assert.Equal("turn" + sends, Assert.Single(body.Rows("messages"))!["content"]!["parts"]![0]!.GetValue<string>());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(FakeWebHandler.NormalStream(body, ++sends), Encoding.UTF8, "text/event-stream")
            };
        }));
        await using var session = Session(http);
        var chat = session.Chat(context: new() { ProjectId = project });
        var picker = WebModelPicker.FromWeb(Catalog());
        var preset = picker.Select("new-model");
        await chat.SendAsync("turn0", preset, tier);
        await foreach (var _ in chat.StreamAsync(WebInputMessage.User("turn1"), preset, tier)) { }
        Assert.Equal("tpp", (await chat.GetStateAsync()).ConversationOrigin);
        Assert.Equal("conversation_origin_conflict", (await Assert.ThrowsAsync<SdkException>(
            () => chat.SendAsync("wrong", picker.Models.Single()))).Code);
        Assert.Equal(2, sends);
        Assert.Equal(2, prepares);
    }

    [Fact]
    public async Task RejectUnlistedTierBeforeAnyTraffic()
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => throw new InvalidOperationException()));
        await using var session = Session(http);
        var preset = WebModelPicker.FromWeb(Catalog()).Select("new-model");
        Assert.Equal("tier_unavailable", (await Assert.ThrowsAsync<SdkException>(
            () => session.Chat().SendAsync("wrong", preset, "missing"))).Code);
    }

    [Fact]
    public async Task TemporaryChatsUseRegularCatalog()
    {
        using var http = new HttpClient(new RecordingHandler((_, _) => throw new InvalidOperationException()));
        await using var session = Session(http);
        var preset = WebModelPicker.FromWeb(Catalog()).Select("new-model");
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => session.Chat(context: new() { TemporaryChat = true }).SendAsync("test", preset));
    }
}
