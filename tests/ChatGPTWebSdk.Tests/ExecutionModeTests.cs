using System.Net;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Browser;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Proxy;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;
using OpenAI;

namespace ChatGPTWebSdk.Tests;

public sealed class ExecutionModeTests
{
    private static readonly ConversationScope Owner = new("account", "person");
    private static readonly BrowserOptions NoBrowser = new() { DriverPath = "no-such-driver-" + Guid.NewGuid() };
    private static WebClientOptions Options(WebExecutionMode mode) => new() { Mode = mode, Browser = NoBrowser };

    [Fact]
    public async Task DefaultsAreNativeAndDoNotRequireBrowserSettings()
    {
        using var handler = new FakeWebHandler();
        await using var client = handler.Client(options: new() { Browser = new() { DriverPath = "" } });
        Assert.Equal(WebExecutionMode.APIOnly, client.Transport.Mode);
        Assert.Equal(WebExecutionMode.ApiOnly, new ProxyConfiguration().ExecutionMode);
        Assert.Equal(ChatGPTWebMode.ApiOnly, new ChatGPTWebRuntimeOptions().Mode);
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => client.Transport.SignInAsync("account"));
        var reply = await client.SendAsync(Owner, "test", "auto");
        Assert.NotEmpty(reply.Text);
        Assert.Single(handler.Turns);
    }

    [Theory]
    [InlineData("apiOnly", 3)]
    [InlineData("APIOnly", 3)]
    [InlineData("Hybrid", 1)]
    [InlineData("browserOnly", 2)]
    [InlineData("ExternalApi", 0)]
    public async Task ModeNamesAndNumericValuesMatchAllPackages(string name, int number)
    {
        var config = new ProxyConfiguration { Mode = name };
        Assert.Equal((WebExecutionMode)number, config.ExecutionMode);
        await using var runtime = new ChatGPTWebRuntime(new()
        {
            Mode = (ChatGPTWebMode)number, Browser = NoBrowser,
            Credentials = number == 2 ? null : new StaticWebCredentialProvider("default", new()),
            ConversationStore = new InMemoryConversationStore()
        });
        Assert.Equal(config.ExecutionMode, runtime.Session().Mode);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("browser")]
    [InlineData("Hybrid,ApiOnly")]
    [InlineData("")]
    public void ProxyRejectsAmbiguousModes(string mode) =>
        Assert.Throws<InvalidDataException>(() => new ProxyConfiguration { Mode = mode }.ExecutionMode);

    [Theory]
    [InlineData("https://chatgpt.com.attacker.example/")]
    [InlineData("http://chatgpt.com/")]
    [InlineData("https://someone@chatgpt.com/")]
    [InlineData("https://chatgpt.com/other")]
    [InlineData("https://chatgpt.com/?q=1")]
    [InlineData("https://chatgpt.com:8080/")]
    [InlineData("https://chatgpt.com/#x")]
    [InlineData("http://user@127.0.0.1/")]
    public void BrowserRejectsUnexpectedOrigin(string origin)
    {
        using var fake = new FakeWebHandler();
        Assert.Throws<ArgumentException>(() => fake.Client(options: new() { Mode = WebExecutionMode.BrowserOnly, BaseUri = new(origin) }));
    }

    [Fact]
    public void LiveBrowserCannotUseFixtureSettings()
    {
        using var fake = new FakeWebHandler();
        Assert.Throws<ArgumentException>(() => fake.Client(options: new()
            { Mode = WebExecutionMode.Hybrid, Browser = new() { HeadlessTest = true } }));
    }

    [Theory]
    [InlineData(WebExecutionMode.ApiOnly)]
    [InlineData(WebExecutionMode.ExternalApi)]
    public async Task RequirementsListContainsOnlyPublicNames(WebExecutionMode mode)
    {
        using var fake = new FakeWebHandler { Requirements = new()
        {
            ["turnstile"] = new JsonObject { ["required"] = true, ["data"] = "secret" },
            ["proofofwork"] = new JsonObject { ["required"] = true },
            ["so"] = new JsonObject { ["required"] = true },
            ["arkose"] = new JsonObject { ["required"] = false }
        }};
        await using var client = fake.Client(options: Options(mode));
        var e = await Assert.ThrowsAsync<WebChallengeException>(() => client.SendAsync(Owner, "private", "auto"));
        Assert.Equal(WebChallengeStage.Requirements, e.Stage);
        Assert.Equal(new[] { "turnstile", "proofofwork", "so" }, e.RequiredChallenges);
        Assert.DoesNotContain("secret", e.ToString());
        Assert.DoesNotContain("private", e.ToString());
        Assert.False((await client.GetStateAsync(Owner)).RequiresReconciliation);
        Assert.Empty(fake.Turns);
    }

    [Fact]
    public async Task MalformedRequirementsAreNotAnInvitationToOpenABrowser()
    {
        using var fake = new FakeWebHandler { Requirements = new() { ["turnstile"] = new JsonObject { ["required"] = "unexpected" } } };
        await using var client = fake.Client(options: Options(WebExecutionMode.Hybrid));
        var e = await Assert.ThrowsAsync<SdkException>(() => client.SendAsync(Owner, "test", "auto"));
        Assert.Equal("unsupported_requirements_format", e.Code);
        Assert.Empty(fake.Turns);
    }

    [Fact]
    public async Task HybridUsesNativeWhenAuthorized()
    {
        using var fake = new FakeWebHandler();
        await using var client = fake.Client(options: Options(WebExecutionMode.Hybrid));
        var response = await client.SendAsync(Owner, "test", "auto");
        Assert.Single(fake.Turns);
        Assert.NotEmpty(response.Text);
        Assert.False((await client.GetStateAsync(Owner)).BrowserManaged);
    }

    [Theory]
    [InlineData(401, "authentication_required")]
    [InlineData(403, "web_access_denied")]
    [InlineData(429, "rate_limit_exceeded")]
    [InlineData(500, "http_500")]
    public async Task HybridNeverReplaysASentRequest(int status, string code)
    {
        using var fake = new FakeWebHandler { TurnFailure = (HttpStatusCode)status };
        await using var client = fake.Client(options: Options(WebExecutionMode.Hybrid));
        var e = await Assert.ThrowsAsync<SdkException>(() => client.SendAsync(Owner, "private", "auto"));
        Assert.Equal(code, e.Code);
        Assert.Single(fake.Turns);
        Assert.Equal(status == 500, (await client.GetStateAsync(Owner)).RequiresReconciliation);
    }

    [Theory]
    [InlineData(WebExecutionMode.BrowserOnly)]
    [InlineData(WebExecutionMode.Hybrid)]
    public async Task FailedLaunchBeforeSubmitClearsPendingState(WebExecutionMode mode)
    {
        using var fake = new FakeWebHandler { Requirements = new() { ["turnstile"] = new JsonObject { ["required"] = true } } };
        await using var client = fake.Client(options: Options(mode));
        var e = await Assert.ThrowsAsync<BrowserInteractionException>(() => client.SendAsync(Owner, "private", "auto"));
        Assert.Equal(BrowserStage.Starting, e.Stage);
        Assert.DoesNotContain(NoBrowser.DriverPath, e.ToString());
        Assert.Empty(fake.Turns);
        var state = await client.GetStateAsync(Owner);
        Assert.False(state.RequiresReconciliation);
        Assert.Empty(state.PendingMessages);
        Assert.Empty(state.History);
    }

    [Fact]
    public async Task BrowserOnlyRejectsNonUiWritesWithoutInvokingAuth()
    {
        using var http = new HttpClient(new FakeWebHandler());
        await using var transport = new ChatGptWebTransport(http, new StaticWebCredentialProvider("unknown", new()), Options(WebExecutionMode.BrowserOnly));
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => transport.DeleteConversationAsync("account", "chat"));
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => transport.UploadFileAsync("account", Stream.Null, new() { FileName = "file" }));
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => transport.SendJsonAsync("account", HttpMethod.Get, "api/auth/session"));
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => transport.SendJsonAsync("account", HttpMethod.Get, "backend-api/sentinel/chat-requirements"));
    }

    [Fact]
    public async Task LocalBrowserFilesCannotLeakIntoNativeRequestsOrJson()
    {
        var file = Path.GetTempFileName();
        try
        {
            var input = WebInputMessage.WithBrowserFile("hello", file);
            Assert.DoesNotContain(Path.GetFileName(file), System.Text.Json.JsonSerializer.Serialize(input));
            using var fake = new FakeWebHandler();
            await using var client = fake.Client();
            await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => client.SendAsync(Owner,
                new WebTurnRequest { Model = "auto", Messages = [input] }));
            Assert.Empty(fake.Turns);
        }
        finally { File.Delete(file); }
    }

    private static JsonObject Graph(string text = "hello", int index = 1)
    {
        using var fake = new FakeWebHandler();
        var graph = fake.CompletedRemote(new() { ["messages"] = new JsonArray(new JsonObject
        {
            ["id"] = "input-" + index,
            ["content"] = new JsonObject { ["parts"] = new JsonArray(JsonValue.Create(text)) }
        }) }, index);
        graph["conversation_id"] = "chat";
        graph["mapping"]!["assistant-" + index]!["message"]!["metadata"] =
            new JsonObject { ["model_slug"] = "beta", ["thinking_effort"] = "high" };
        return graph;
    }

    [Fact]
    public async Task ExplicitHandoffConfirmsOnlyNewTurnsAndRequiresMatchingHistory()
    {
        var graph = Graph();
        using var fake = new FakeWebHandler { Remote = graph };
        await using var client = fake.Client(options: Options(WebExecutionMode.Hybrid));
        var chat = new WebSession(client, Owner).Chat();
        var first = await chat.ConfirmBrowserTurnAsync("https://chatgpt.com/c/chat", "hello", "beta", new("high"));
        Assert.Equal("Hello world", first.Text);
        Assert.Equal("assistant-1", first.Response.MessageId);
        await Assert.ThrowsAsync<SdkException>(() => chat.ConfirmBrowserTurnAsync("chat", "hello"));
        var next = Graph("follow-up", 2);
        next["mapping"]!["input-2"]!["parent"] = "assistant-1";
        graph["mapping"]!["input-2"] = next["mapping"]!["input-2"]!.DeepClone();
        graph["mapping"]!["assistant-2"] = next["mapping"]!["assistant-2"]!.DeepClone();
        graph["current_node"] = "assistant-2";
        var follow = await chat.ConfirmBrowserTurnAsync("chat", "follow-up");
        Assert.Equal(first.Response.Id, follow.Response.PreviousResponseId);
        Assert.Equal(4, (await chat.GetStateAsync()).History.Count);
        Assert.Empty(fake.Turns);
    }

    [Theory]
    [InlineData("unconfirmed")]
    [InlineData("different")]
    [InlineData("unfinished")]
    [InlineData("model")]
    [InlineData("effort")]
    [InlineData("temporary")]
    [InlineData("hidden")]
    [InlineData("wrong-conversation")]
    public async Task ExplicitHandoffFailsClosed(string reason)
    {
        var graph = Graph();
        var reply = graph["mapping"]!["assistant-1"]!["message"]!;
        if (reason == "unconfirmed") reply["end_turn"] = false;
        if (reason == "unfinished") reply["status"] = "in_progress";
        if (reason == "wrong-conversation") graph["conversation_id"] = "different";
        if (reason == "temporary") graph["is_temporary_chat"] = true;
        if (reason == "hidden") reply["metadata"]!["is_visually_hidden_from_conversation"] = true;
        using var fake = new FakeWebHandler { Remote = graph };
        await using var client = fake.Client(options: Options(WebExecutionMode.Hybrid));
        await Assert.ThrowsAsync<SdkException>(() => client.ConfirmBrowserTurnAsync(Owner, "chat",
            reason == "different" ? "wrong" : "hello", reason == "model" ? "other" : "beta", reason == "effort" ? "low" : "high"));
        var state = await client.GetStateAsync(Owner);
        Assert.Null(state.ConversationId);
        Assert.Empty(state.History);
        Assert.Empty(fake.Turns);
    }
}
