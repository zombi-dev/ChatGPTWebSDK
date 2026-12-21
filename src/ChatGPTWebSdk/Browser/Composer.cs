using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Browser;

internal sealed partial class BrowserWorkspace
{
    // Operate on the visible, current page only. Never read input fields from a login form.
    private const string Inspect = """
        const [origin, selector, submit, op, option] = arguments;
        if (location.origin !== origin) return {error:'origin'};
        const shown = e => e && e.getClientRects().length && getComputedStyle(e).visibility !== 'hidden';
        const all = s => [...document.querySelectorAll(s)].filter(shown);
        const one = s => all(s)[0];
        const editor = one(selector);
        const send = one(submit);
        const stop = one('[data-testid=stop-button],button[aria-label="Stop streaming"],button[aria-label="Stop generating"]');
        const root = document.querySelector('main') || document;
        const msgs = [...root.querySelectorAll('[data-message-author-role][data-message-id]')].filter(shown);
        const users = msgs.filter(e => e.dataset.messageAuthorRole === 'user');
        const user = users.at(-1);
        const assistant = msgs.findLast(e => e.dataset.messageAuthorRole === 'assistant' && user && (user.compareDocumentPosition(e) & 4));
        const container = assistant?.closest('article,[data-testid^=conversation-turn-]') || assistant;
        const output = assistant?.querySelector('.markdown') || assistant;
        const path = location.pathname;
        const chat = path.match(/\/c\/([a-zA-Z0-9_-]+)\/?$/)?.[1] ?? null;
        const project = path.match(/^\/g\/([a-zA-Z0-9_-]+)/)?.[1] ?? null;
        const temp = !!one('[data-testid=temporary-chat-indicator],[data-testid=temporary-chat-button][aria-pressed=true],[data-testid=temporary-chat-toggle][aria-checked=true],button[aria-label="Turn off temporary chat" i]')
            || all('header [role=status], [role=banner] [role=status]').some(e=>/^temporary chat$/i.test(e.innerText.trim()));
        const model = one('[data-testid=model-switcher-dropdown-button],button[data-model-slug],button[aria-label^="Model selector"]');
        const effort = one('[data-testid=reasoning-effort-button],button[data-thinking-effort],button[aria-label^="Thinking time"]');
        const selection = (e,attr) => e?.getAttribute(attr) || e?.innerText?.trim() || null;
        const draft = editor && (editor.value ?? editor.innerText);
        const rendered = s => s?.trim().replace(/[ \t]+\n/g,'\n').replaceAll('\u00a0',' ');
        const attached = !!one('[data-testid^=attachment], [data-testid^=file-thumbnail], [data-testid=remove-file-button],button[aria-label^="Remove file"]');
        if (op === 'picker') {
          const [which,want] = option;
          const picker = which==='model' ? model : effort;
          const attr = which==='model' ? 'data-model-slug' : 'data-thinking-effort';
          const items=all('[role=menuitem],[role=menuitemradio],[role=option]');
          const choice=items.find(e=>[e.getAttribute(attr),e.dataset.testid,e.innerText.trim()].some(v=>v && [want,'model-switcher-'+want,'reasoning-effort-'+want].includes(v.toLowerCase())));
          if (choice && !choice.disabled && choice.getAttribute('aria-disabled')!=='true') choice.click();
          else if (picker && picker.getAttribute('aria-expanded')!=='true' && items.length===0) picker.click();
          return {};
        }
        if (op==='temporary') {
          const toggle = one('[data-testid=temporary-chat-button],[data-testid=temporary-chat-toggle],button[aria-label="Turn on temporary chat" i]');
          if (!temp && toggle && !stop && !draft?.trim()) {toggle.click();return {clicked:true};}
          return {clicked:false};
        }
        if (op==='file') return {input:document.querySelector('input[type=file]:not(:disabled)')};
        if (op==='insert') {
          if (!editor || !editor.closest('form,main,[role=main]') || draft?.trim() || stop) return {error:'draft'};
          editor.focus();
          if (editor.tagName==='TEXTAREA') {
            Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(editor,option);
            editor.dispatchEvent(new Event('input',{bubbles:true}));
          } else if (!editor.isContentEditable || !document.execCommand('insertText',false,option)) return {error:'editor'};
          return {};
        }
        if (op==='stop') {
          if (stop && user?.dataset.messageId===option) {stop.click();return {clicked:true};}
          return {clicked:false};
        }
        const failed = one('[data-testid=conversation-error],[data-testid=error-message],main [role=alert]:not(:empty)');
        const finished = !!container && [...container.querySelectorAll('[data-testid=copy-turn-action-button],[data-testid=good-response-turn-action-button],button[aria-label^="Copy response"]')].some(shown);
        const challenge = !!one('#challenge-running,#challenge-stage,iframe[src*="challenges.cloudflare.com"]');
        return {chat,project,temp,path,model:selection(model,'data-model-slug'),effort:selection(effort,'data-thinking-effort'),
          ready:!!editor, draft:!!draft?.trim(), matches:op==='send' && rendered(draft)===rendered(option),
          attached,busy:!!stop,failed:!!failed,challenge,finished,
          send:op==='send' && send && !send.disabled && send.getAttribute('aria-disabled')!=='true' ? send : null,
          user:user?.dataset.messageId ?? null, userMatches:op==='read' && rendered((user?.querySelector('.whitespace-pre-wrap') ?? user)?.innerText)===rendered(option),
          assistant:assistant?.dataset.messageId ?? null, text:op==='read' ? output?.innerText : null};
        """;

    private async Task<JsonNode> InspectAsync(string op, object? argument, CancellationToken ct)
    {
        var page = await Driver.ScriptAsync(Inspect,
            [_origin, options.ComposerSelector, options.SendButtonSelector, op, argument], ct).ConfigureAwait(false);
        if (page.Text("error") is not null)
            throw new SdkException("The current page, composer or draft changed. Check the browser before continuing.", "browser_page_changed");
        return page;
    }

    private string? _temporaryHandle;
    private static bool Flag(JsonNode page, string key) => page.Number<bool>(key) == true;

    private static bool LocationMatches(JsonNode page, BrowserTurn turn)
    {
        if (turn.Temporary != Flag(page, "temp")) return false;
        if (turn.Gizmo == null && page.Text("project") != null) return false;
        if (turn.Gizmo != null && page.Text("project") is null) return false;
        if (turn.Gizmo != null && page.Text("project") != turn.Gizmo &&
            !page.Required("project").StartsWith(turn.Gizmo + "-", StringComparison.Ordinal)) return false;
        if (turn.Temporary) return page.Text("chat") == null && (turn.Gizmo != null || page.Text("path") == "/");
        return page.Text("chat") == turn.Conversation && (turn.Conversation != null || turn.Gizmo != null || page.Text("path") == "/");
    }

    private static bool Selected(JsonNode page, string key, string value) =>
        string.Equals(page.Text(key), value, StringComparison.OrdinalIgnoreCase) ||
        key == "model" && string.Equals(page.Text(key)?.Replace(" ", "-"), value, StringComparison.OrdinalIgnoreCase);

    private async Task<JsonNode> SelectAsync(JsonNode page, string key, string value, CancellationToken ct)
    {
        if (Selected(page, key, value)) return page;
        Report(key == "model" ? BrowserStage.SelectModel : BrowserStage.SelectReasoning);
        for (int i = 0; i < 10; i++)
        {
            if (i < 3) await InspectAsync("picker", new[] { key, value.ToLowerInvariant() }, ct).ConfigureAwait(false);
            await Task.Delay(options.PollInterval, ct).ConfigureAwait(false);
            page = await InspectAsync("inspect", null, ct).ConfigureAwait(false);
            if (Selected(page, key, value)) return page;
        }
        throw new BrowserInteractionException(_stage!.Value,
            "The requested browser selection could not be verified. Choose an available model or effort in the UI and use auto with no explicit effort.",
            "browser_selection_unavailable");
    }

    private async Task<string?> PrepareAsync(BrowserTurn turn, CancellationToken ct)
    {
        await WaitForSignInAsync(ct).ConfigureAwait(false);
        var page = await InspectAsync("inspect", null, ct).ConfigureAwait(false);
        if (_temporaryHandle != null && turn.Conversation != _temporaryHandle && Flag(page, "temp"))
            throw new SdkException("This browser has an open temporary chat. Use a second WebSession or close this session first.", "browser_temporary_active");
        if (Flag(page, "busy") || Flag(page, "draft") || Flag(page, "attached"))
            throw new SdkException("The browser has a draft, attachment or active response. Finish or discard it first.", "browser_busy");
        if (turn.Temporary && turn.Conversation != null && turn.Conversation != _temporaryHandle)
            throw new SdkException("The temporary chat is no longer open. Start a new temporary thread.", "browser_temporary_closed");
        if (!LocationMatches(page, turn) || turn.Conversation == null && page.Text("user") != null)
        {
            if (turn.Temporary && turn.Conversation != null)
                throw new SdkException("The temporary tab changed. Start a new temporary thread.", "browser_temporary_closed");
            var path = turn.Gizmo != null ? "g/" + turn.Gizmo + "/" : "";
            path += turn.Conversation != null ? "c/" + turn.Conversation :
                turn.Gizmo?.StartsWith("g-p-", StringComparison.Ordinal) == true ? "project" : "";
            if (turn.Temporary) path += "?temporary-chat=true";
            _temporaryHandle = null;
            bool toggled = turn.Temporary && turn.Gizmo == null && page.Text("path") == "/" && page.Text("user") == null &&
                Flag(await InspectAsync("temporary", null, ct).ConfigureAwait(false), "clicked");
            if (!toggled) await NavigateAsync(new Uri(origin, path), ct).ConfigureAwait(false);
            await WaitForSignInAsync(ct).ConfigureAwait(false);
        }

        var timer = Stopwatch.StartNew();
        do
        {
            page = await InspectAsync("inspect", null, ct).ConfigureAwait(false);
            if (LocationMatches(page, turn) && page.Text("assistant") == turn.Parent &&
                (turn.Conversation != null || page.Text("user") == null) && Flag(page, "ready")) break;
            if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new SdkException(
                "Could not verify the chat, temporary indicator, project or parent message. Refresh the linked chat before appending.",
                "browser_conversation_mismatch");
            await Task.Delay(options.PollInterval, ct).ConfigureAwait(false);
        } while (true);

        if (turn.Model != "auto") page = await SelectAsync(page, "model", turn.Model, ct).ConfigureAwait(false);
        if (turn.Effort is { } effort) page = await SelectAsync(page, "effort", effort, ct).ConfigureAwait(false);
        if (!LocationMatches(page, turn) || page.Text("assistant") != turn.Parent ||
            turn.Conversation == null && page.Text("user") != null)
            throw new SdkException("The selected chat changed before composing.", "browser_conversation_mismatch");
        var prior = page.Text("user");
        if (Flag(page, "attached") || Flag(page, "draft") || Flag(page, "busy")) throw new SdkException("Browser draft is occupied.", "browser_busy");
        if (turn.File != null)
        {
            Report(BrowserStage.Uploading);
            var file = await InspectAsync("file", null, ct).ConfigureAwait(false);
            var input = file["input"].Text(LocalWebDriver.ElementKey) ?? throw new UnsupportedWebFeatureException("file picker on this page");
            await Driver.PostAsync($"element/{Uri.EscapeDataString(input)}/value",
                new { text = turn.File }, ct).ConfigureAwait(false);
        }
        await InspectAsync("insert", turn.Text, ct).ConfigureAwait(false);
        timer.Restart();
        while (timer.Elapsed < (turn.File != null ? options.Timeout : TimeSpan.FromSeconds(12)))
        {
            page = await InspectAsync("send", turn.Text, ct).ConfigureAwait(false);
            if (!LocationMatches(page, turn) || page.Text("user") != prior || page.Text("assistant") != turn.Parent ||
                Flag(page, "busy") || Flag(page, "failed") || turn.Model != "auto" && !Selected(page, "model", turn.Model) ||
                turn.Effort != null && !Selected(page, "effort", turn.Effort))
                throw new SdkException("Chat state changed before submission. Inspect the browser draft.", "browser_page_changed");
            if (Flag(page, "matches") && Flag(page, "attached") == (turn.File != null) &&
                page["send"].Text(LocalWebDriver.ElementKey) is { } button)
            {
                Report(BrowserStage.Submitting);
                ct.ThrowIfCancellationRequested();
                turn.MayHaveSubmitted = true;
                await Driver.PostAsync($"element/{Uri.EscapeDataString(button)}/click", new { }, ct).ConfigureAwait(false);
                return prior;
            }
            await Task.Delay(options.PollInterval, ct).ConfigureAwait(false);
        }
        throw TimeoutFailure();
    }

    internal async IAsyncEnumerable<ServerSentEvent> RunAsync(BrowserTurn turn, [EnumeratorCancellation] CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        // A caller can pause at any yield. Keep the page lease with a cancellable producer so that
        // disposing the session never waits for the caller to request another item.
        var queue = Channel.CreateBounded<ServerSentEvent>(new BoundedChannelOptions(1)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        var producer = ProduceAsync(queue.Writer, turn, lifetime.Token);
        try
        {
            await foreach (var item in queue.Reader.ReadAllAsync(lifetime.Token).ConfigureAwait(false))
            {
                lifetime.Token.ThrowIfCancellationRequested();
                yield return item;
            }
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }
    }

    private async Task ProduceAsync(ChannelWriter<ServerSentEvent> writer, BrowserTurn turn, CancellationToken ct)
    {
        try
        {
            await foreach (var item in ReadPageAsync(turn, ct).ConfigureAwait(false))
                await writer.WriteAsync(item, ct).ConfigureAwait(false);
            writer.TryComplete();
        }
        catch (Exception e) { writer.TryComplete(e); }
    }

    private async IAsyncEnumerable<ServerSentEvent> ReadPageAsync(BrowserTurn turn, [EnumeratorCancellation] CancellationToken ct)
    {
        await EnterAsync(turn.Account, ct).ConfigureAwait(false);
        bool complete = false;
        try
        {
            string? prior = await PrepareAsync(turn, ct).ConfigureAwait(false);
            Report(BrowserStage.Streaming);
            var timer = Stopwatch.StartNew();
            string? lastText = null, replyId = null, conversation = turn.Conversation;
            bool stable = false;
            while (timer.Elapsed < options.ResponseTimeout)
            {
                await Task.Delay(options.PollInterval, ct).ConfigureAwait(false);
                var page = await InspectAsync("read", turn.Text, ct).ConfigureAwait(false);
                if (Flag(page, "challenge")) { Report(BrowserStage.VerificationRequired); continue; }
                Report(BrowserStage.Streaming);
                if (Flag(page, "failed")) throw new SdkException("ChatGPT displayed a generation error. Review the page before retrying.", "browser_generation_failed");
                if (page.Text("user") is not { } current || current == prior) continue;
                if (!Flag(page, "userMatches") || turn.UserMessageId != null && current != turn.UserMessageId)
                    throw new SdkException("The visible user message differs from the submitted turn.", "browser_turn_mismatch");
                var first = turn.UserMessageId == null;
                if (turn.Temporary && Flag(page, "temp") && page["chat"] == null)
                    conversation ??= _temporaryHandle = "browser-temp-" + Guid.NewGuid().ToString("N");
                else if (!turn.Temporary && page.Text("chat") is { } chat)
                {
                    if (conversation != null && conversation != chat) throw new SdkException("The browser changed chats.", "conversation_mismatch");
                    conversation = JsonFields.Identifier(chat);
                }
                else continue;
                turn.UserMessageId = JsonFields.Identifier(current);
                if (first) yield return BrowserTurn.Snapshot(conversation, null, null);
                if (page.Text("assistant") is not { } assistant || page.Text("text") is not { Length: > 0 } text) continue;
                if (replyId != null && replyId != assistant || assistant == turn.Parent)
                    throw new SdkException("The active response changed during generation.", "browser_turn_mismatch");
                replyId = JsonFields.Identifier(assistant);
                if (text.Length > turn.Limit) throw new SdkException("Browser response exceeds the configured limit.", "response_too_large");
                var done = Flag(page, "finished") && !Flag(page, "busy");
                if (done && stable && text == lastText)
                {
                    complete = true;
                    Report(BrowserStage.Completed);
                    yield return new("[DONE]", "browser");
                    yield break;
                }
                stable = done;
                if (text == lastText) continue;
                lastText = text;
                yield return BrowserTurn.Snapshot(conversation, replyId, text);
            }
            throw new BrowserInteractionException(_stage!.Value, "ChatGPT has not confirmed completion. Check the pending conversation.", "browser_response_timeout");
        }
        finally
        {
            try { if (!complete && turn.MayHaveSubmitted) await StopAsync(turn.UserMessageId).ConfigureAwait(false); }
            finally { _gate.Release(); }
        }
    }

    private async Task StopAsync(string? user)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        Report(BrowserStage.Stopping);
        if (user != null)
        {
            try
            {
                var result = await InspectAsync("stop", user, timeout.Token).ConfigureAwait(false);
                if (Flag(result, "clicked")) return;
            }
            catch (Exception e) when (e is SdkException or OperationCanceledException) { /* Preserve the original stream failure. */ }
        }
        Report(BrowserStage.StopUnconfirmed);
    }
}
