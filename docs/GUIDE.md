# Working with the native clients

The examples use .NET 8, C# 12, implicit usings and a caller-owned `CancellationToken ct`. Credentials and identifiers such as `apiKey`, `export`, `model` and `threadId` come from your application. Use the [runnable example](https://github.com/zombi-dev/ChatGPTWebSDK/tree/main/examples/Native) to try the clients individually. Keep one session per credential boundary. Dispose owned clients and finish each stream before sending a follow-up.

## Choose where state lives

| Client | Authentication | Conversation state |
| --- | --- | --- |
| `ChatGptPlan` | [Browser consent or extension pairing](BROWSER.md#stream-with-your-signed-in-browser) | Local text history scoped to the verified account, user and thread. Temporary threads use a separate in-memory store. |
| `ApiSession.OpenChat` | API key or async credential delegate | Text history in this session, scoped to user, thread, model, protocol and temporary status |
| `ApiChat.FromClient` | Your authenticated `IChatClient` | One independent text thread per handle |
| `ApiSession.Chat` | Platform API key or async credential delegate | Server conversation ID or previous response ID |
| `WebSession` | Authorized ChatGPT session | Owner-scoped local binding to a ChatGPT conversation graph |
| `web.Dots` | Same web session, plus separate permission for sends | Verified room membership, message IDs, cursors and settings |
| `CodexClient` | Installed and signed-in Codex CLI | App-server threads, turns and goals |
| `ChatGPTCodex` | Explicit OAuth session | Bounded local replay via [OAuth](OAUTH.md) |

Never transfer an ID, model choice or credential between these services. ChatGPT subscriptions and platform billing are independent. The web protocols are unofficial and can change. The default `ApiOnly` client uses managed HTTP. [Hybrid and BrowserOnly](BROWSER.md) opt into a visible browser. The SDK never silently switches backends.

## Chat with an API key

Select a provider at construction. A plain `new ApiSession(apiKey)` uses OpenAI Responses. Use the API root and key issued by a different provider to connect to its Chat Completions service. There is no implicit model lookup, account switch or fallback after an error.

```csharp
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Accounts;

using var api = new ApiSession(apiKey);
var chat = api.OpenChat(model, thread: "voyage", userId: "alice");
var name = await chat.SendAsync("Name our research ship.", ct: ct);
Console.WriteLine(name);
await foreach (var text in chat.StreamAsync("Explain the name.", ct: ct))
    Console.Write(text);

var draft = api.OpenChat(model, "voyage", "alice", temporary: true);
await draft.SendAsync("Suggest an alternative.", ct: ct);
await draft.ClearAsync(ct);
```

### Choose a provider

Use `dotnet run --project examples/Native -- --api-chat` from the source checkout. In the extracted DLL bundle, replace `examples/Native` with `QuickStart`. Append one of these names to `--api-chat`. Supply the listed environment variables through your app or shell's secret store. Type `/clear` to reset history and `/exit` to quit. No browser or ChatGPT login is required. Each message can incur provider charges.

| Argument | C# API root | Key and model variables |
| --- | --- | --- |
| `openai` (default) | [`ApiEndpoints.OpenAI`](https://developers.openai.com/api/docs/guides/conversation-state) | `OPENAI_API_KEY`, `OPENAI_MODEL` |
| `gemini` | [`ApiEndpoints.Gemini`](https://ai.google.dev/gemini-api/docs/openai) | `GEMINI_API_KEY`, `GEMINI_MODEL` |
| `openrouter` | [`ApiEndpoints.OpenRouter`](https://openrouter.ai/docs/quickstart) | `OPENROUTER_API_KEY`, `OPENROUTER_MODEL` |
| `claude` | [`ApiEndpoints.ClaudeCompatibility`](https://platform.claude.com/docs/en/api/openai-sdk) for evaluation | `ANTHROPIC_API_KEY`, `ANTHROPIC_MODEL` |
| `custom` | Your Chat Completions root | `AI_BASE_URL`, `AI_API_KEY`, `AI_MODEL` |
| `custom-responses` | Your Responses root | `AI_BASE_URL`, `AI_API_KEY`, `AI_MODEL` |

```csharp
using var gemini = new ApiSession(geminiKey, baseUri: ApiEndpoints.Gemini);
var answer = await gemini.OpenChat(geminiModel).SendAsync("Hello!", ct: ct);

using var local = new ApiSession(localKey, baseUri: new Uri("http://127.0.0.1:8080/v1"));
var other = local.OpenChat(localModel, protocol: ApiChatProtocol.Responses);
await foreach (var token in other.StreamAsync("Write a label.", ct: ct))
    Console.Write(token);
```

Each session sends a bearer key to one trusted root. Use HTTPS, or HTTP on loopback for a local server. Include the API path prefix and omit the operation name, query, fragment and user information. Both forms of the trailing slash work. Never take the root from an untrusted message. The built-in HTTP transport disables cookies and redirects. If you inject an `HttpClient`, set the same policy and keep its default headers free of other credentials. A credential delegate may refresh a key within one account. Create a new session if the account changes.

If the provider offers `GET /models`, use `await api.GetModelsAsync(ct)`. Otherwise pass the exact model ID from its dashboard. Set `protocol: ApiChatProtocol.ChatCompletions` or `ApiChatProtocol.Responses` explicitly to override selection. The SDK appends `chat/completions` or `responses` respectively. Text chat maps optional `ReasoningEffort` to `reasoning_effort` or `reasoning.effort`. Leave it unset unless the selected model supports it. For file inputs, tool calls and server conversations, use the [lower-level platform API](#send-a-platform-request) where available. `OpenChat` never runs tools, including those configured on the session for server-managed turns.

### Use a provider's own SDK

For a provider with another authentication or message format, configure its [Microsoft.Extensions.AI client](https://learn.microsoft.com/en-us/dotnet/ai/ichatclient) with the provider's key. Pass a stateless chat client that accepts message history. The application owns that client, its logging, exceptions and retry policy.

```csharp
using ChatGPTWebSdk.OpenAI;
using Microsoft.Extensions.AI;

static ApiChat StartThread(IChatClient authenticatedClient, string model) =>
    ApiChat.FromClient(authenticatedClient, model);
```

Keep the returned handle for follow-ups. Each call to `FromClient` starts an isolated history. This text adapter needs a `Stop` finish reason for streams. It excludes reasoning and usage content and rejects non-text calls. It accepts none, low, medium, high and extra-high reasoning efforts when supported.

### History and billing

- Reopening the same named API chat on the same session resumes its in-memory history. Each turn sends all completed text pairs plus the new prompt, so context and cost grow with the conversation. Limit input and reply size to 4,194,304 characters each. Provider token limits can be lower.
- Use `temporary: true` to get a separate in-memory thread, even with the same name. `ClearAsync` clears that transcript. Dispose the session to release cached threads. Responses requests set `store: false`. Local history controls do not change provider logging or data retention.
- `web.ApiChat(api, model, "voyage")` scopes history to the web session’s account and user. It uses the supplied API key exclusively. Website credentials, conversation IDs, prompts and model settings stay separate. This selection works across web execution modes and never starts a browser.
- Finish reading a stream before the next turn. A cancelled or interrupted turn adds nothing to local history. Remote work may already have started. Check the provider before resending. See [streaming Responses](https://developers.openai.com/api/docs/guides/streaming-responses) and [Chat Completions](https://developers.openai.com/api/reference/resources/chat/subresources/completions/methods/create) for the wire formats.

## Send a platform request

```csharp
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Accounts;

using var api = new ApiSession(apiKey);
var turn = new ApiTurn(model, "Summarize the open questions");
var response = await api.SendAsync(turn, ct: ct);
var followUp = await api.SendAsync(new ApiTurn(model, "Which one matters most?"),
    response["id"]!.GetValue<string>(), ct);
```

For persistent [server conversations](https://developers.openai.com/api/docs/guides/conversation-state), use `var chat = await api.CreateChatAsync(ct: ct)`, save `chat.Id` and call `api.Chat(id)` on restart. Use `chat.GetItemsAsync(after, ct)` for another page and `chat.DeleteAsync(ct)` when removal is explicitly requested. Do not also set a previous response ID. Serialize writes for the same server conversation across your application. Different conversations can run independently.

```csharp
var longTurn = new ApiTurn(model, "Summarize the supplied document")
{
    FileIds = [documentId],
    Background = true
};
long? after = null;
string? responseId = null;
await foreach (var change in api.StreamAsync(longTurn, ct: ct))
{
    responseId ??= change.ResponseId;
    if (change.Kind == ResponseEventKind.Text) Console.Write(change.Delta);
    if (change.IsTerminal && change.Kind != ResponseEventKind.Completed)
        throw new InvalidOperationException($"Response ended with {change.Kind}.");
    after = change.Sequence ?? after;
}
```

Persist the response ID and last processed sequence number together. After a connection failure, use `api.ResumeAsync(responseId, after.Value, newToken)` on an eligible [background stream](https://developers.openai.com/api/docs/guides/background). Preserve the checkpoint across reconnects. EOF alone is never success. Cancelling local enumeration stops reading. `await api.CancelAsync(responseId, ct)` explicitly requests cancellation of a background response. Check model and data retention requirements before enabling background mode.

For sequential [WebSocket responses](https://developers.openai.com/api/docs/guides/websocket-mode), open `using var socket = await api.ConnectSocketAsync(ct)` and iterate `socket.StreamAsync(turn, previousResponseId, ct)`. Only one turn can be in flight per socket. After abandoning a turn, reconnect and verify the prior outcome before starting more work. Use HTTP for background runs. Configure image input with `ApiTurn.ImageIds`. `api.Client.Operations` exposes the pinned REST catalog, including file endpoints. Dispose low-level results and streams.

## Review a function request

This example allows only a fixed, read-only operation without arguments. Check the full JSON against the declared schema and host policy before any real action. The SDK exposes partial arguments for display. Only a completed output item can represent a function request.

```csharp
using System.Text.Json.Nodes;
using ChatGPTWebSdk.OpenAI;

var status = new ApiFunction("status", new JsonObject
{
    ["type"] = "object", ["properties"] = new JsonObject(),
    ["additionalProperties"] = false, ["required"] = new JsonArray()
});
var request = new ApiTurn(model, "Check the service status") { Functions = [status] };
var conversation = await api.CreateChatAsync(ct: ct);
var outputs = new List<FunctionOutput>();
await foreach (var item in conversation.StreamAsync(request, ct))
{
    if (item.IsTerminal && item.Kind != ResponseEventKind.Completed)
        throw new InvalidOperationException("Incomplete request.");
    if (item.Kind != ResponseEventKind.FunctionCall) continue;
    if (item.Tool != "status" || item.CallId is null ||
        JsonNode.Parse(item.Arguments ?? "null") is not JsonObject { Count: 0 })
        throw new InvalidOperationException("Unexpected call.");
    outputs.Add(new FunctionOutput(item.CallId, "Example service is online"));
}
if (outputs.Count > 0)
    await conversation.SubmitToolOutputsAsync(request, outputs, ct);
```

Return outputs for the entire group using the original call IDs. For a previous-response chain, use `api.SubmitToolOutputsAsync(request, responseId, outputs, ct)`. Inspect further tool calls and bound the number of rounds in your application. See [function calling](https://developers.openai.com/api/docs/guides/function-calling) and [remote and local MCP with approval](MCP.md).

## Keep a ChatGPT conversation per user

```csharp
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

await using var web = WebSession.Connect(export, userId, new FileConversationStore(".sessions"));
var models = await web.GetModelsAsync(ct);
var selected = models.FirstOrDefault(m => m.IsDefault) ?? models.First();
var chat = web.Chat("support");
var reply = await chat.SendAsync("Identify the next step", selected, ct: ct);
await foreach (var item in chat.StreamAsync(WebInputMessage.User("Explain that step"), selected, ct: ct))
    Console.Write(item.Update.Delta);
```

Use separate account IDs, application user IDs and stable thread names. Resolve the user from your authenticated principal. With a shared store an existing remote binding cannot silently move between users. Keep `.sessions` private and outside your web root. Default in-memory state ends on disposal. To create project or temporary chats, use `web.Chat("project", new() { ProjectId = projectId })` or `web.Chat("scratch", new() { TemporaryChat = true })`. Temporary content stays in memory. Projects and temporary mode are mutually exclusive. A web challenge or a disabled feature ends the request without a fallback.

`chat.GetStateAsync` returns saved history and branch information. Use `chat.RefreshAsync(ct)` to adopt changes made in the web interface for an idle, persistent chat without locally mediated MCP history. `EditAsync(messageId, newText, selected.Id, ct)` and `RegenerateAsync(selected.Id, ct)` operate on a linked chat. Review the graph after editing. Rename, archive and delete are explicit mutations. For uncertain sends, call `chat.ReconcileAsync(ct)`. Do not resend if reconciliation cannot establish the outcome. `web.ListAccountChatsAsync` is an account-wide operation for a trusted account owner.

### Open a chat code

```csharp
var code = ChatCode.Parse(input);
switch (code.Kind)
{
    case ChatKind.Conversation:
        var linked = await web.OpenAsync(input, ct: ct);
        break;
    case ChatKind.Share:
        var snapshot = await web.ReadShareAsync(input, ct);
        break;
    case ChatKind.Dot:
        var linkedRoom = await web.Dots.OpenAsync(input, ct);
        break;
}
```

Bare IDs select conversations. Use `web.Dots.OpenAsync(dotId)` for a bare Dot ID. Supported links include `/c/id`, `/g/gizmo/c/id`, `/share/id` and `/dots/id` on recognized ChatGPT HTTPS hosts. Share snapshots are read-only. Links never grant additional access. Use `ChatCode.TryParse` to validate untrusted input locally. A project link resolves its conversation ID. Set project context explicitly when creating a fresh project chat.

### Upload and attach a file

```csharp
await using var file = File.OpenRead("report.pdf");
var upload = await chat.UploadAsync(file, new WebFileUploadOptions
{
    FileName = "report.pdf", MimeType = "application/pdf", MaxBytes = 16 * 1024 * 1024
}, ct);
var summary = await chat.SendAsync(upload.ToMessage("Summarize this report"), selected, ct: ct);
```

For images, provide the real MIME type, width and height. Use `chat.DownloadAsync(fileId, destination, ct)` to write to a caller-owned stream. Signed URLs are transient secrets. Seekable uploads use the remaining byte range and require stable content until completion. Non-seekable uploads are buffered up to the configured limit.

## Dots

```csharp
var availableDots = await web.Dots.ListAsync(ct: ct);
var room = await web.Dots.OpenAsync(dotUrl, ct);
var profile = room.Profile;
var settings = room.Settings;
var page = await room.GetPageAsync(ct: ct);
var activity = await room.GetActivityOverviewAsync(ct: ct);
var header = activity.Header;
var threads = await room.GetThreadsAsync(ct: ct);
var topics = activity.Topics;
await foreach (var change in room.WatchAsync(includeCurrentPage: true, ct: ct))
{
    // Upsert by message ID or remove on a deletion. Keep message content private.
    var message = change.Message;
    var choices = message.OptionPicker?.Options;
    var selection = message.OptionPicker?.Selection;
}
```

- `ListAsync` is for a trusted account owner. Its first page includes primary status where available. Send a non-null `availableDots.Cursor` to the next call. Discovery requests no room previews. Select a profile ID or a Dot URL explicitly before opening a room.
- Use `web.Dots.GetAsync` for just the profile, `FindByThreadAsync` or `OpenByThreadAsync` for a root thread. Binding validates membership and reserves a separate store scope. Profile and settings are snapshots. Refresh by reopening.
- `GetPageAsync(page.Cursor, ct)` walks older messages. `GetHistoryAsync` merges overlap and removes tombstones. `WatchAsync` polls with bounded catch-up for new messages and recent revisions. Persist IDs and re-read overlapping history after disconnects. A repeated cursor or a page limit is reported explicitly.
- `SubscribeAsync` reads the room SSE channel once. The observed ready event establishes subscription only. Unknown notification types are preserved by name. `WatchCursorAsync(messageId, ct)` reads NDJSON cursor updates for remote activity. Neither channel promises token-by-token Dot responses.
- Check `HasBrowserActivity` before `GetBrowserActivityAsync(message.Id, message.UpdatedAt, ct)`. `GetActivityOverviewAsync` returns topics with a nullable header. A missing header means the current status is unknown. `TryGetActivityAsync` returns null for HTTP 404 and `GetActivityAsync` preserves the HTTP error. Slack and email status calls expose limited metadata. Never expose service URLs or private identifiers in diagnostics.
- `message.Files` contains attachment metadata. Download a selected file with `room.DownloadAsync(file.Id, destination, ct)`. Explicitly mark messages read with `room.MarkReadAsync(through, ct)`. Simply reading the SDK history never sends a receipt.
- `room.Tools` supports application-selected MCP calls. A model or another room participant cannot cause the SDK to run tools by writing a command in chat. Use a different scope for each room.

### Configure sending

```csharp
using ChatGPTWebSdk.Dots;
using ChatGPTWebSdk.Web;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Storage;

var credentials = new StaticWebCredentialProvider("account", WebAuthentication.Import(export));
await using var session = new WebSession(credentials, new ConversationScope("account", userId),
    store: new FileConversationStore(".sessions"),
    dots: new DotOptions
    {
        PageSize = 32, MaxHistoryPages = 1000, PollInterval = TimeSpan.FromSeconds(5),
        AuthorizeMessage = authorizeOneMessage
    });
var target = await session.Dots.OpenAsync(dotUrl, ct);
var acknowledgement = await target.SendAsync("What changed?", Guid.NewGuid(), ct);
```

`authorizeOneMessage` is an application-provided `Func<ConversationScope, Guid, CancellationToken, ValueTask<string>>` for an authorized single request. A session export alone is insufficient. `HasSendAuthorization` indicates callback configuration only. The SDK does not generate or replay challenge answers. If unavailable, leave the callback unset and use read features. The returned message acknowledges the human submission. Observe replies through history or polling. After an uncertain write call `target.ReconcileAsync(ct)` to match the saved request ID before another submission. No automatic replay. Option picker submission, room setting changes and outgoing Dot attachments lack verified write contracts.

## Codex threads and goals

```csharp
using ChatGPTWebSdk.Codex;

await using var cli = await CodexClient.StartAsync(ct: ct);
var plan = await cli.GetPlanAsync(ct);
var limits = await cli.GetLimitsAsync(ct: ct);
await foreach (var modelInfo in cli.ListModelsAsync(ct: ct))
{
    var choices = modelInfo.Efforts;
}
var thread = await cli.StartThreadAsync(ct: ct);
var goal = await thread.SetGoalAsync("Review the test plan", tokenBudget: 8000, ct: ct);
await foreach (var item in thread.StreamAsync("Find gaps in the plan", ct: ct))
    if (item.Kind == CodexEventKind.TextDelta) Console.Write(item.Text);
await thread.PauseGoalAsync(ct: ct);
```

Explicitly starting the [Codex app-server](https://learn.chatgpt.com/docs/app-server) uses the installed CLI over stdio. Supply `CodexOptions` to choose a trusted executable, working directory, timeout and frame limits. The client requests a read-only sandbox and rejects unsolicited permission escalations. Use a trusted project directory. Goal operations require a compatible installed CLI. `GetGoalAsync` can return null. Resume a paused goal with `PauseGoalAsync(false, ct)` or remove it with `ClearGoalAsync(ct)`. Goals live on a Codex thread.

Use `ListThreadsAsync`, `ReadThreadAsync` and `ReadTurnsAsync` to inspect persisted work. Continue with `ResumeAsync` or create a separate branch with `ForkAsync`. Call `InterruptAsync` for an active turn when needed. After a process failure, start a new client, read persisted state and resolve the outcome before starting another turn. `ListMcpServersAsync` and `thread.CallMcpToolAsync` use the CLI's own configuration. For a separate `codex exec --json` process, iterate `CodexEvent.ReadJsonLinesAsync(stdout, ct: ct)`. Keep stderr out of application logs.

## Account capabilities and diagnostics

`web.GetAccountAsync(workspaceId, ct)` selects an explicit workspace. Omit the ID to use the service default. Unknown plans remain unknown with their raw label available. Free, Plus, Pro and reported Pro variants do not imply a fixed model list or allowance. Use `GetModelsAsync` or `ListModelsAsync` per backend. Only select reasoning efforts a model advertises. Omit the effort when unknown. The platform model endpoint may omit capability details.

`web.GetAllowancesAsync` reads reported feature counts. An empty result means no reported counts. `web.GetCodexUsageAsync` and `cli.GetLimitsAsync` expose usage windows, reset times and source. `cli.GetUsageAsync` excludes estimates by default. Set `includeEstimates: true` to expose separately labelled estimates when provided. Never treat cost estimates as a remaining chat quota. Avoid displaying unknown values as zero.

Catch `SdkException` and inspect `Code`, `StatusCode` and `RetryAfter`. Handle `OperationCanceledException` separately. Native HTTP has a bounded retry budget for eligible bodyless GETs with backoff and Retry-After. A delay beyond the budget surfaces the response to the caller. The `ChatGPTWebSdk` activity source records status and retry information. Configure external logging separately. Never log message objects, tokens, private paths, signed URLs or tool arguments. See [authentication](AUTHENTICATION.md) and [verification](VERIFICATION.md).

## Use the merged chat picker

The redesigned ChatGPT interface can offer a separate catalog for conversations with origin `tpp`. The available model, effort and service tier form one selection. Fetch them for the signed-in account. `GetModelPickerAsync` requests the full merged catalog, including the `latest` group when offered. `GetTppModelPickerAsync` selects the narrower dedicated catalog explicitly. The following example expects the caller to pass the model ID, group ID and effort they chose from the picker.

```csharp
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Web;

await using var web = WebSession.Connect(export, userId);
var picker = await web.GetModelPickerAsync(ct);
var preset = picker.Select(model, new ReasoningEffort(effort), groupId);
var conversation = web.Chat("research");
var reply = await conversation.SendAsync("Explain the trade-offs.", preset, ct: ct);
var window = await conversation.GetWindowAsync(numTurns: 10, ct: ct);
await foreach (var part in conversation.StreamAsync(WebInputMessage.User("Give one example."), preset, ct: ct))
{
    if (part.Update.IsTextReplacement) Console.WriteLine();
    Console.Write(part.Update.Delta);
}
```

- Present `picker.Presets` directly if a group has several lanes. Choose a listed preset or pass an explicit group to `Select`. Omit `serviceTier` for the advertised default. Select a different listed tier only with the user's agreement. The service enforces access and capacity.
- Use the same kind of picker on subsequent turns, including attachments and tool rounds. For existing chats, inspect `(await conversation.GetStateAsync(ct)).ConversationOrigin`. Use a regular `ModelInfo` from `GetModelsAsync` for temporary or classic chats. A mismatched picker raises `conversation_origin_conflict`. To change the type of chat, use a new thread.
- The history window includes visible text, attachment metadata, available paging flags and message IDs. It never changes the local branch. Use `GetStreamStatusAsync` for a status snapshot. `GetEditRevisionAsync(userMessageId)` reads the revision at the saved parent node. It does not write an edit. Native edit and regeneration use the existing branch protocol. Test them on disposable chats before relying on a new service version.
- `StarAsync()` and `StarAsync(false)` explicitly change the star. `ListAccountChatsAsync(new WebConversationQuery { Starred = true, ConversationOrigin = "tpp", Order = "updated" })` pages through the account's starred merged chats. Use `ExcludeConversationOrigin` to omit a group.
- `ListProjectsAsync` returns sidebar entries with independent `RecentChats.Cursor` values. Use `ListProjectChatsAsync(project.Id, project.RecentChats.Cursor)` to continue a project's previews. Stop when the cursor is null. Start from the beginning by omitting the cursor. Keep account lists and titles private.

### When a reply leaves SSE

An explicit stream handoff means generation may continue on the server. The SDK reads the same conversation graph immediately and then every ten seconds, up to 13 reads by default. Set `WebClientOptions.HandoffReadLimit` and `HandoffReadInterval` to tune this behavior. Zero reads leaves the turn pending. The SDK checks the submitted message IDs, turn exchange, active branch, final status and any already displayed prefix. It emits only the remaining text when confirmed. It never posts a second copy. An inconclusive result needs `ReconcileAsync` before another turn. Keep the same store and scope. A normal end of input without confirmed completion is an error.

### Read historical usage

`web.GetPlanLimitHistoryAsync(days: 7, ct: ct)` returns the service's coverage and as-of time. If `Source` is `Estimated`, periods are withheld unless the caller sets `includeEstimates: true`. Check each period's `AccountingComplete` separately. `UsedBasisPoints` divides by 100 to give `UsedPercent`. No plan-specific quota is inferred.

`web.GetDailyUsageAsync(start, end, ct)` takes two `DateOnly` values and preserves the service's `Units` alongside model and product breakdowns. A percentage is never a token count. `web.GetLibraryUsageAsync(ct)` exposes reported byte limits and file-type and source totals. Missing data remains unknown. Account and feature availability can differ.
