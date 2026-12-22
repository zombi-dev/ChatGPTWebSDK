using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Plan;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class PlanTests
{
    private static readonly ModelInfo Model = new("example", "Example", true, [ReasoningEffort.Low], "low", [], null);
    private const string Prefix = "data: {\"type\":\"response.created\",\"response\":{\"id\":\"r\"}}\n\n" +
        "data: {\"type\":\"response.output_text.delta\",\"delta\":\"part\"}\n\n";
    private const string End = "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\",\"id\":\"r\"}}\n\n";
    private static HttpResponseMessage Stream(string data, string? media = null)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(data));
        if (media != null) content.Headers.ContentType = new(media);
        return new(HttpStatusCode.OK) { Content = content };
    }
    private static ChatGptPlan Plan(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        bool expired = false) => new(new HttpClient(new OAuthAuthenticationTests.Handler(send)), "client", "test",
        new("synthetic", "synthetic-refresh", DateTimeOffset.UtcNow.AddHours(expired ? -1 : 1)));

    [Theory, InlineData(null), InlineData("text/event-stream"), InlineData("Text/Event-Stream")]
    public async Task OnlyCompletedSseCommitsHistoryEvenWithoutContentType(string? media)
    {
        var requests = new List<JsonObject>();
        using var plan = Plan(async (req, ct) =>
        {
            Assert.Equal("https://api.openai.com/v1/responses", req.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.False(req.Headers.Contains("Cookie"));
            requests.Add(JsonFields.Parse(await req.Content!.ReadAsStringAsync(ct)));
            return Stream(Prefix + "data: {\"type\":\"response.output_text.delta\",\"delta\":\" two\"}\n\n" + End, media);
        });
        var chat = plan.Chat("thread");
        Assert.Equal(["part", " two"], await chat.StreamAsync("first", Model, ReasoningEffort.Low).ToListAsync());
        Assert.Equal("part two", await plan.Chat("thread").SendAsync("next", Model));
        var initial = requests[0];
        Assert.False(initial["store"]!.GetValue<bool>());
        Assert.True(initial["stream"]!.GetValue<bool>());
        Assert.Equal("low", initial["reasoning"].Text("effort"));
        Assert.Single(initial.Rows("input"));
        Assert.Equal(["user", "assistant", "user"], requests[1].Rows("input").Select(m => m.Text("role")));
        Assert.Equal("part two", requests[1].Rows("input")[1].Text("content"));
        Assert.False(requests[1].ContainsKey("conversation"));
        Assert.False(requests[1].ContainsKey("previous_response_id"));
        Assert.False(requests[1].ContainsKey("reasoning"));
    }

    [Theory]
    [InlineData("<html>challenge</html>", null, "response_interrupted")]
    [InlineData(Prefix + End, "text/html", "unexpected_content_type")]
    [InlineData(Prefix + End, "application/json", "unexpected_content_type")]
    [InlineData(Prefix, null, "response_interrupted")]
    [InlineData(End, null, "plan_incomplete")]
    [InlineData(Prefix + "data: [DONE]\n\n", null, "response_interrupted")]
    [InlineData(Prefix + "data: not_json\n\n", null, "invalid_protocol_response")]
    [InlineData(Prefix + "data: {\"type\":\"response.incomplete\"}\n\n", null, "plan_incomplete")]
    [InlineData(Prefix + "data: {\"type\":\"response.cancelled\"}\n\n", null, "plan_incomplete")]
    [InlineData(Prefix + "data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"subscription_sharing_usage_limit_exceeded\"}}}\n\n", null, "subscription_sharing_usage_limit_exceeded")]
    [InlineData(Prefix + "data: {\"type\":\"error\",\"code\":\"private-text\"}\n\n", null, "plan_request_failed")]
    [InlineData(Prefix + "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"changed\"}}\n\n", null, "response_mismatch")]
    public async Task FailuresNeverSaveOrReplayPartialOutput(string output, string? media, string expected)
    {
        int sent = 0;
        using var plan = Plan((_, _) => { sent++; return Task.FromResult(Stream(output, media)); });
        var store = new InMemoryConversationStore();
        var error = await Assert.ThrowsAsync<SdkException>(() => plan.Chat(store: store).SendAsync("private-text", Model));
        Assert.Equal(expected, error.Code);
        Assert.DoesNotContain("private-text", error.ToString());
        Assert.Equal(1, sent);
        await using var lease = await store.AcquireAsync(new("plan-test", "default"), default);
        Assert.Empty(lease.State.History);
    }

    [Theory, InlineData(WebExecutionMode.ApiOnly), InlineData(WebExecutionMode.BrowserOnly), InlineData(WebExecutionMode.Hybrid)]
    public async Task OptInPreservesWebModeAndSeparatesWebAndPlanHistories(WebExecutionMode mode)
    {
        var counts = new List<int>();
        using var plan = Plan(async (req, ct) =>
        {
            counts.Add(JsonFields.Parse(await req.Content!.ReadAsStringAsync(ct)).Rows("input").Count);
            return Stream(Prefix + End);
        });
        await using var web = new WebSession(new StaticWebCredentialProvider("unused", new()), new("account", "user"),
            new() { Mode = mode, Browser = new() { DriverPath = "never-launched" } });
        await web.PlanChat(plan, "same").SendAsync("regular", Model);
        await web.PlanChat(plan, "same", temporary: true).SendAsync("temp", Model);
        await web.PlanChat(plan, "same").SendAsync("regular2", Model);
        await web.PlanChat(plan, "same", temporary: true).SendAsync("temp2", Model);
        Assert.Equal([1, 1, 3, 3], counts);
        Assert.Equal(mode, web.Mode);
        Assert.Empty((await web.Chat("same").GetStateAsync()).History);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task SharedRegistrationDoesNotMergeApplicationAccountsOrUsers(bool temporary)
    {
        var store = new InMemoryConversationStore();
        var counts = new List<int>();
        using var plan = Plan(async (req, ct) =>
        {
            counts.Add(JsonFields.Parse(await req.Content!.ReadAsStringAsync(ct)).Rows("input").Count);
            return Stream(Prefix + End);
        });
        foreach (var (account, user) in new[] { ("a", "j"), ("b", "j"), ("a", "k"), ("a", "j") })
        {
            await using var web = new WebSession(new StaticWebCredentialProvider(account, new()),
                new(account, user), store: store);
            await web.PlanChat(plan, "thread", temporary).SendAsync("hello", Model);
        }
        Assert.Equal([1, 1, 1, 3], counts);
    }

    [Theory, InlineData("../example.jpg"), InlineData("C:\\file.txt"), InlineData("document\n.pdf"),
        InlineData("audio.wav"), InlineData("https://example.invalid/a.png")]
    public void RejectExternalReferencesAndUnknownMedia(string name) =>
        Assert.Throws<ArgumentException>(() => new PlanAttachment(name, new byte[1]));

    [Fact]
    public async Task InlineAttachmentsAreBoundedAndNeverReplayedOrPersisted()
    {
        var store = new InMemoryConversationStore();
        var bodies = new List<string>();
        using var plan = Plan(async (req, ct) =>
        {
            Assert.Equal("/v1/responses", req.RequestUri!.AbsolutePath);
            bodies.Add(await req.Content!.ReadAsStringAsync(ct));
            return Stream(Prefix + End);
        });
        var chat = plan.Chat(store: store);
        var image = new PlanAttachment("sample.PNG", new byte[] { 1, 2, 3 });
        var file = new PlanAttachment("private.pdf", "%PDF"u8.ToArray());
        Assert.Equal("PlanAttachment", file.ToString());
        await Assert.ThrowsAsync<ArgumentException>(() => chat.SendAsync("input", Enumerable.Repeat(image, 9).ToArray(), Model));
        var large = new PlanAttachment("large.txt", new byte[PlanAttachment.MaxBytes]);
        await Assert.ThrowsAsync<ArgumentException>(() => chat.SendAsync("input", [large, image], Model));
        Assert.Empty(bodies);
        Assert.Equal("part", await chat.SendAsync("describe", [image, file], Model));
        var parts = JsonFields.Parse(Assert.Single(bodies)).Rows("input")[0].Rows("content");
        Assert.Equal("describe", parts[0].Text("text"));
        Assert.Equal("input_image", parts[1].Text("type"));
        Assert.Equal("data:image/png;base64,AQID", parts[1].Text("image_url"));
        Assert.Equal("input_file", parts[2].Text("type"));
        Assert.Equal("private.pdf", parts[2].Text("filename"));
        Assert.Equal("data:application/pdf;base64,JVBERg==", parts[2].Text("file_data"));
        await chat.SendAsync("next", Model);
        Assert.DoesNotContain("base64", bodies[1]);
        Assert.DoesNotContain("private.pdf", bodies[1]);
        await using var lease = await store.AcquireAsync(new("plan-test", "default"));
        Assert.Equal(4, lease.State.History.Count);
        Assert.All(lease.State.History, item => Assert.Null(item.Content));
        Assert.Empty(lease.State.Files);
    }

    [Fact]
    public async Task FailedRefreshCannotBeReplayed()
    {
        var attempts = 0;
        using var plan = Plan((_, _) =>
        {
            attempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }, true);
        Assert.Equal("plan_exchange_failed", (await Assert.ThrowsAsync<SdkException>(() => plan.GetModelsAsync())).Code);
        Assert.Equal("plan_login_required", (await Assert.ThrowsAsync<SdkException>(() => plan.GetModelsAsync())).Code);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task CancelledAndAbandonedTurnsReleaseTheLease()
    {
        using var plan = Plan(async (request, ct) =>
        {
            Assert.Single(JsonFields.Parse(await request.Content!.ReadAsStringAsync(ct)).Rows("input"));
            return Stream(Prefix + End);
        });
        var chat = plan.Chat();
        await foreach (var _ in chat.StreamAsync("abandon", Model)) break;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in chat.StreamAsync("cancel", Model, ct: source.Token)) source.Cancel();
        });
        Assert.Equal("part", await chat.SendAsync("new", Model).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task CatalogExcludesUnlistedAndDisabledModelsAndRespectsEffort()
    {
        using var plan = Plan((r, _) =>
        {
            Assert.Equal("https://api.openai.com/v1/models", r.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { models = new object[] {
                    new { slug = "shown", visibility = "list", supported_reasoning_levels = new[] { new { effort = "low" } } },
                    new { slug = "hidden", visibility = "hide" }, new { slug = "disabled", visibility = "list", is_disabled = true }
                } })
            });
        });
        var model = Assert.Single(await plan.GetModelsAsync());
        Assert.Equal("shown", model.Id);
        Assert.Equal(ReasoningEffort.Low, Assert.Single(model.Efforts));
        Assert.Equal("effort_unavailable", (await Assert.ThrowsAsync<SdkException>(
            () => plan.Chat().SendAsync("input", model, ReasoningEffort.High))).Code);
    }

    [Fact]
    public async Task RefreshIsSerializedAndNeverReplayed()
    {
        int renewals = 0;
        using var plan = Plan(async (request, ct) =>
        {
            if (request.RequestUri!.Host == "auth.openai.com")
            {
                Assert.Null(request.Headers.Authorization);
                var body = await request.Content!.ReadAsStringAsync(ct);
                Assert.Contains("grant_type=refresh_token", body);
                Assert.DoesNotContain("scope=", body);
                Interlocked.Increment(ref renewals);
                await Task.Delay(20, ct);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                { access_token = "new", refresh_token = "rotated", token_type = "Bearer", expires_in = 3600 }) };
            }
            Assert.Equal("new", request.Headers.Authorization!.Parameter);
            return Stream(Prefix + End);
        }, true);
        await Task.WhenAll(Enumerable.Range(0, 6).Select(i => plan.Chat(i.ToString()).SendAsync("test", Model)));
        Assert.Equal(1, renewals);
    }

    [Theory, InlineData(401), InlineData(403), InlineData(429), InlineData(503)]
    public async Task AdmissionFailuresNeverFallBackOrLeakTheBody(int status)
    {
        int attempted = 0;
        using var plan = Plan((_, _) =>
        {
            attempted++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            { Content = JsonContent.Create(new { detail = "private marker" }) });
        });
        var error = await Assert.ThrowsAsync<SdkException>(() => plan.Chat().SendAsync("input", Model));
        Assert.DoesNotContain("private marker", error.ToString());
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Equal(1, attempted);
    }
}
