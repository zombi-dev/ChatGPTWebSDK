using System.Net;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Browser;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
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
          const article=document.createElement('article');
          article.innerHTML='<div data-message-author-role=assistant data-message-id="reply-'+count+'"><div class=markdown>Hello</div></div><button data-testid=stop-button>Stop</button>';
          thread.append(article);
          const stop=article.querySelector('button');
          stop.onclick=()=>{fetch('/stopped',{method:'POST'});stop.remove();};
          if(text==='slow')return;
          if(text==='broken'){article.insertAdjacentHTML('beforeend','<div role=alert>private error</div>');return;}
          setTimeout(()=>{
            article.querySelector('.markdown').textContent='Hello '+count+(file?' with '+file.size+' bytes':'');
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

    private sealed class NoNativeRequests : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A browser-only request reached the native backend.");
    }

    private static WebSession Create(WebApplication server, HttpClient http, Action<BrowserStage>? progress = null) =>
        new(new StaticWebCredentialProvider("other", new()), new("demo", "person"), new()
        {
            Mode = WebExecutionMode.BrowserOnly,
            BaseUri = new(server.Urls.Single() + "/"),
            Browser = new() { HeadlessTest = true, Timeout = TimeSpan.FromSeconds(10), ResponseTimeout = TimeSpan.FromSeconds(10),
                ExecutablePath = Environment.GetEnvironmentVariable("CHATGPT_WEB_TEST_BINARY"),
                PollInterval = TimeSpan.FromMilliseconds(70), StageChanged = progress }
        }, http: http);

    private static async Task<WebApplication> StartSiteAsync(string html, TaskCompletionSource? stopped = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/", () => Results.Content(html, "text/html"));
        app.MapGet("/backend-api/models", () => Results.Json(new { models = new[] { new { slug = "beta", thinking_efforts = new[] { "high" } } } }));
        app.MapPost("/stopped", () => { stopped?.TrySetResult(); return Results.Ok(); });
        await app.StartAsync();
        return app;
    }
}
