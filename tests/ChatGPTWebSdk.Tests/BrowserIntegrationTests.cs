using System.Net;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Browser;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Dots;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace ChatGPTWebSdk.Tests;

/// <summary>Real local Chromium and WebDriver. The web service is a loopback UI fixture, never a live account.</summary>
public sealed class BrowserIntegrationTests
{
    private sealed class BrowserFactAttribute : FactAttribute
    {
        public BrowserFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("CHATGPT_WEB_TEST_BROWSER") != "1")
                Skip = "Set CHATGPT_WEB_TEST_BROWSER=1 with matching Chrome and ChromeDriver to run loopback integration tests.";
        }
    }

    private const string Page = """
        <!DOCTYPE html><html lang=en><body>
        <header><button data-testid="profile-button">Profile</button>
        <button data-testid="temporary-chat-button" aria-pressed="false" onclick="temp=true;this.setAttribute('aria-pressed','true')">Temporary chat</button>
        <button data-model-slug="alpha" onclick="document.querySelector('#models').hidden=false">Alpha</button>
        <div hidden id="models"><button role=option data-model-slug="beta"
          onclick="document.querySelector('header > [data-model-slug]').dataset.modelSlug='beta'; this.parentElement.hidden=true">Beta</button></div>
        <button data-thinking-effort="low" onclick="document.querySelector('#efforts').hidden=false">Low</button>
        <div hidden id="efforts"><button role=option data-thinking-effort=high
          onclick="document.querySelector('header > [data-thinking-effort]').dataset.thinkingEffort='high';this.parentElement.hidden=true">High</button></div>
        </header>
        <main><div id=thread></div><form onsubmit="return false">
        <textarea id="prompt-textarea"></textarea><input type=file>
        <button type=button data-testid="send-button">Send</button></form></main>
        <script>
        const editor=document.querySelector('textarea'), picker=document.querySelector('input'), thread=document.querySelector('#thread');
        let temp=new URLSearchParams(location.search).get('temporary-chat')==='true';
        if (temp) document.querySelector('header').insertAdjacentHTML('beforeend','<span data-testid=temporary-chat-indicator>Temporary chat</span>');
        picker.onchange=()=>picker.insertAdjacentHTML('afterend','<span data-testid=attachment>Attached</span>');
        let count=0;
        document.querySelector('[data-testid=send-button]').onclick=()=>{
          count++;
          if(!temp)history.replaceState(null,'','/c/demo');
          let text=editor.value;
          editor.value='';
          const file=picker.files[0];
          picker.value='';
          document.querySelector('[data-testid=attachment]')?.remove();
          const user=document.createElement('div');
          user.dataset.messageAuthorRole='user';user.dataset.messageId='user-'+count;user.innerText=text;thread.append(user);
          const nonce=text.match(/\[\[final:([0-9a-f]{24})\]\]/)?.[1];
          const article=document.createElement('article');
          article.innerHTML='<div data-message-author-role=assistant data-message-id="reply-'+count+'"><div class=markdown>Hello</div></div><button data-testid=stop-button>Stop</button>';
          thread.append(article);
          const stop=article.querySelector('button');
          if (nonce) article.querySelector('.markdown').textContent='';
          stop.onclick=()=>{fetch('/stopped',{method:'POST'});stop.remove();};
          if(text==='slow')return;
          if(text==='broken'){article.insertAdjacentHTML('beforeend','<div role=alert>private error</div>');return;}
          setTimeout(()=>{
            const tool='[[mcp:'+nonce+']]'+JSON.stringify([{id:'one',server:'calculator',name:'add',arguments:{a:2,b:3}}])+'[[/mcp:'+nonce+']]';
            article.querySelector('.markdown').textContent=nonce ? (count===1 ? tool : '[[final:'+nonce+']]5') : 'Hello '+count+(file?' with '+file.size+' bytes':'');
            stop.remove();
            article.insertAdjacentHTML('beforeend','<button data-testid=copy-turn-action-button>Copy</button>');
          },450);
        };
        </script></body></html>
        """;

    [BrowserFact]
    public async Task BrowserOnlyUsesVisibleControlsAndPersistsReturnedIds()
    {
        await using var server = await StartSiteAsync(Page);
        var stages = new List<BrowserStage>();
        using var native = new HttpClient(new NoNativeRequests());
        await using var session = Create(server, native, stages.Add);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var ct = timeout.Token;
        await session.SignInAsync(ct);
        Assert.Equal(WebExecutionMode.BrowserOnly, session.Mode);
        var model = Assert.Single(await session.GetModelsAsync(ct));
        var chat = session.Chat();
        var events = new List<WebChatEvent>();
        await foreach (var e in chat.StreamAsync(WebInputMessage.User("unicode 🎵 ' \" \nsecond line"), model, ReasoningEffort.High, ct: ct))
            events.Add(e);
        Assert.Equal("Hello 1", events.Last().Response?.Text);
        Assert.Contains(events, e => e.Update.Text == "Hello");
        var state = await chat.GetStateAsync(ct);
        Assert.Equal("demo", state.ConversationId);
        Assert.Equal("user-1", state.History[0].Id);
        Assert.Equal("reply-1", state.ParentMessageId);
        Assert.True(state.BrowserManaged);
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, [1, 2, 3], ct);
            var result = await chat.SendAsync(WebInputMessage.WithBrowserFile("attached", path), model, ct: ct);
            Assert.Equal("Hello 2 with 3 bytes", result.Text);
            Assert.DoesNotContain(path, System.Text.Json.JsonSerializer.Serialize(await chat.GetStateAsync(ct)));
        }
        finally { File.Delete(path); }
        Assert.Contains(BrowserStage.SelectModel, stages);
        Assert.Contains(BrowserStage.SelectReasoning, stages);
        Assert.Contains(BrowserStage.Uploading, stages);
        Assert.Single(stages, s => s == BrowserStage.Starting);
        var temporary = session.Chat("other", new() { TemporaryChat = true });
        Assert.Equal("Hello 1", (await temporary.SendAsync("one", ct)).Text);
        Assert.Equal("Hello 2", (await temporary.SendAsync("two", ct)).Text);
        Assert.StartsWith("browser-temp-", (await temporary.GetStateAsync(ct)).ConversationId);
    }

    [BrowserFact]
    public async Task TempModeRequiresPositiveControlStateAndStaysTabLocal()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new HttpClient(new NoNativeRequests());
        await using var session = Create(server, native);
        var chat = session.Chat("temp", new() { TemporaryChat = true });
        var response = await chat.SendAsync("test");
        Assert.StartsWith("browser-temp-", response.Response.ConversationId);
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(async () => await session.Client.Transport
            .GetConversationAsync("demo", response.Response.ConversationId));
        var attempt = await Assert.ThrowsAsync<SdkException>(() => session.Chat("other").SendAsync("switch"));
        Assert.Equal("browser_temporary_active", attempt.Code);
        Assert.Equal("Hello 2", (await chat.SendAsync("next")).Text);
    }

    [BrowserFact]
    public async Task DisposingPartialReplyStopsOnlyItsTurnAndLeavesReconciliation()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = await StartSiteAsync(Page, stopped);
        using var native = new HttpClient(new NoNativeRequests());
        await using var session = Create(server, native);
        var chat = session.Chat();
        await foreach (var e in chat.StreamAsync("slow"))
            if (e.Update.Text == "Hello") break;
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var state = await chat.GetStateAsync();
        Assert.True(state.RequiresReconciliation);
        Assert.Equal("user-1", Assert.Single(state.PendingMessages).Id);
        await Assert.ThrowsAsync<ConversationReconciliationException>(() => chat.SendAsync("duplicate"));
    }

    [BrowserFact]
    public async Task DisposingSessionWhileReaderIsPausedReleasesTheBrowser()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new HttpClient(new NoNativeRequests());
        await using var session = Create(server, native);
        await using var reader = session.Chat().StreamAsync("slow").GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.MoveNextAsync().AsTask());
    }

    [BrowserFact]
    public async Task FailureAfterSubmissionDoesNotExposePageOrAllowResubmission()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new HttpClient(new NoNativeRequests());
        await using var session = Create(server, native);
        var chat = session.Chat();
        var error = await Assert.ThrowsAsync<SdkException>(() => chat.SendAsync("broken"));
        Assert.Equal("browser_generation_failed", error.Code);
        Assert.DoesNotContain("private", error.ToString());
        Assert.True((await chat.GetStateAsync()).RequiresReconciliation);
    }

    [BrowserFact]
    public async Task LoginInspectionFailurePreservesStageWithoutDriverDetails()
    {
        const string signIn = """
            <button data-testid="login-button">Sign in</button>
            <script>
              const query = document.querySelectorAll.bind(document);
              let inspected = false;
              document.querySelectorAll = selector => {
                if (selector.includes('login-button')) {
                  if (inspected) throw new Error('private-page-data');
                  inspected = true;
                }
                return query(selector);
              };
            </script>
            """;
        await using var server = await StartSiteAsync(signIn);
        using var native = new HttpClient(new NoNativeRequests());
        var stages = new List<BrowserStage>();
        await using var session = Create(server, native, stages.Add);
        var chat = session.Chat();
        var error = await Assert.ThrowsAsync<BrowserInteractionException>(() => chat.SendAsync("never sent"));
        Assert.Equal(BrowserStage.SignInRequired, error.Stage);
        Assert.Equal("browser_script_failed", error.Code);
        Assert.DoesNotContain("private-page-data", error.ToString());
        Assert.DoesNotContain(BrowserStage.Submitting, stages);
        Assert.DoesNotContain(BrowserStage.VerificationRequired, stages);
        Assert.False((await chat.GetStateAsync()).RequiresReconciliation);
    }

    [BrowserFact]
    public async Task UserCanCancelInteractiveVerificationWithoutPendingTurn()
    {
        await using var server = await StartSiteAsync("<title>Just a moment</title><div id=challenge-stage>Verification</div>");
        using var native = new HttpClient(new NoNativeRequests());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stages = new List<BrowserStage>();
        await using var session = Create(server, native, s => { stages.Add(s); if (s == BrowserStage.VerificationRequired) cts.Cancel(); });
        var chat = session.Chat();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.SendAsync("private", cts.Token));
        Assert.Contains(BrowserStage.VerificationRequired, stages);
        Assert.DoesNotContain(BrowserStage.Submitting, stages);
        Assert.False((await chat.GetStateAsync()).RequiresReconciliation);
    }

    [BrowserFact]
    public async Task HybridPreflightWaitsForExplicitAccountPairing()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new FakeWebHandler { Requirements = new() { ["turnstile"] = new System.Text.Json.Nodes.JsonObject { ["required"] = true } } };
        using var http = new HttpClient(native);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stages = new List<BrowserStage>();
        await using var session = new WebSession(new StaticWebCredentialProvider("demo", new() { AccessToken = "fixture" }),
            new("demo", "person"), new()
            {
                Mode = WebExecutionMode.Hybrid, BaseUri = new(server.Urls.Single() + "/"),
                Browser = new() { HeadlessTest = true, ExecutablePath = Environment.GetEnvironmentVariable("CHATGPT_WEB_TEST_BINARY"),
                    StageChanged = s => { stages.Add(s); if (s == BrowserStage.ConfirmAccount) stop.Cancel(); } }
            }, http: http);
        var chat = session.Chat();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.SendAsync("private", stop.Token));
        Assert.Contains(BrowserStage.ConfirmAccount, stages);
        Assert.DoesNotContain(BrowserStage.Submitting, stages);
        Assert.Empty(native.Turns);
        Assert.False((await chat.GetStateAsync()).RequiresReconciliation);
    }

    [BrowserFact]
    public async Task UnknownSelectionNeverSendsWithADifferentModel()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new HttpClient(new NoNativeRequests());
        var stages = new List<BrowserStage>();
        await using var session = Create(server, native, stages.Add);
        var chat = session.Chat();
        var error = await Assert.ThrowsAsync<BrowserInteractionException>(() =>
            chat.SendAsync("test", WebConversation.Automatic with { Id = "unavailable" }));
        Assert.Equal("browser_selection_unavailable", error.Code);
        Assert.DoesNotContain(BrowserStage.Submitting, stages);
        Assert.False((await chat.GetStateAsync()).RequiresReconciliation);
    }

    [BrowserFact]
    public async Task BrowserMcpRequiresConsentAndKeepsToolOutputOutOfClientText()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new HttpClient(new NoNativeRequests());
        var calculator = new McpBridgeTests.Server();
        var tools = new McpScopeOptions { Servers = [new() { Label = "calculator", Client = calculator }] };
        await using (var disabled = Create(server, native))
        {
            var e = await Assert.ThrowsAsync<SdkException>(() => disabled.Chat().SendAsync("add", WebConversation.Automatic, tools: tools));
            Assert.Equal("browser_mcp_consent_required", e.Code);
            Assert.Empty(calculator.Calls);
        }
        await using var session = Create(server, native, allowVisibleMcp: true);
        var reply = await session.Chat().SendAsync("Add 2 and 3", WebConversation.Automatic, tools: tools);
        Assert.Equal("5", reply.Text);
        Assert.Single(calculator.Calls);
    }

    [BrowserFact]
    public async Task BrowserReadsDotRoomWithoutCallingNativeSendAuthorization()
    {
        await using var server = await StartSiteAsync(Page);
        using var native = new HttpClient(new NoNativeRequests());
        await using var session = Create(server, native, dots: new() { AuthorizeMessage = (_, _, _) => throw new InvalidOperationException() });
        var profile = Assert.Single((await session.Dots.ListAsync()).Items);
        var room = await session.Dots.OpenAsync(profile.Id);
        Assert.False(room.HasSendAuthorization);
        var entry = Assert.Single((await room.GetPageAsync()).Items);
        Assert.Equal(DotAuthor.Dot, entry.Author);
        Assert.Equal("example", entry.Text);
        await Assert.ThrowsAsync<UnsupportedWebFeatureException>(() => room.SendAsync("no send"));
        var items = new List<ConversationSummary>();
        await foreach (var chat in session.ListAccountChatsAsync()) items.Add(chat);
        Assert.Equal("demo", Assert.Single(items).Id);
    }

    private sealed class NoNativeRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A browser-only request reached the native backend.");
    }

    private static WebSession Create(WebApplication server, HttpClient http, Action<BrowserStage>? progress = null,
        bool allowVisibleMcp = false, DotOptions? dots = null) =>
        new(new StaticWebCredentialProvider("other", new()), new("demo", "person"), new()
        {
            Mode = WebExecutionMode.BrowserOnly,
            BaseUri = new(server.Urls.Single() + "/"),
            Browser = new() { AllowVisibleMcp = allowVisibleMcp, HeadlessTest = true, Timeout = TimeSpan.FromSeconds(10), ResponseTimeout = TimeSpan.FromSeconds(10),
                ExecutablePath = Environment.GetEnvironmentVariable("CHATGPT_WEB_TEST_BINARY"),
                PollInterval = TimeSpan.FromMilliseconds(70), StageChanged = progress }
        }, http: http, dots: dots);

    private static async Task<WebApplication> StartSiteAsync(string html, TaskCompletionSource? stopped = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/", () => Results.Content(html, "text/html"));
        app.MapGet("/backend-api/models", () => Results.Json(new { models = new[] { new { slug = "beta", thinking_efforts = new[] { "high" } } } }));
        var dot = new { id = "dot~id", messaging_room_id = "room" };
        app.MapGet("/backend-api/tbo", () => Results.Json(new { items = new[] { dot } }));
        app.MapGet("/backend-api/tbo/dot~id", () => Results.Json(dot));
        app.MapGet("/backend-api/messaging/rooms/room", () => Results.Json(new { id = "room", aeon_id = dot.id,
            membership_status = "active", members = new[] { new { account_user_id = "bot", aeon_id = dot.id } } }));
        app.MapGet("/backend-api/messaging/rooms/room/messages", () => Results.Json(new
        {
            items = new[] { new { id = "item", role = "user", account_user_id = "bot", created_at = "2026-01-01T12:00:00Z", content = new { text = "example" } } }
        }));
        app.MapGet("/backend-api/conversations", () => Results.Json(new { items = new[] { new { id = "demo" } }, total = 1 }));
        app.MapPost("/stopped", () => { stopped?.TrySetResult(); return Results.Ok(); });
        await app.StartAsync();
        return app;
    }
}
