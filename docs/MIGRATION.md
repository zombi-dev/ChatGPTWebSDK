# Migrating to 2.1

## From 2.0

Update your SDK packages together to 2.1.0. Existing plan, Codex, proxy, website and platform calls keep their authentication paths. Keep `api.Chat(conversationId)` for saved server conversations. Choose `api.OpenChat(model, thread, userId)` for a new local text thread. The methods never exchange transcripts automatically.

[API key chat](GUIDE.md#chat-with-an-api-key) defaults to OpenAI Responses. Custom roots default to Chat Completions and now accept an omitted trailing slash. Pass an explicit protocol when required. Use one session per provider account. API keys must contain printable ASCII without whitespace. The CLI's `--api` example still sends a single OpenAI request. Use `--api-chat` for interactive messages.

## From 1.x to 2.0

Upgrade the core SDK and your chosen integration together. Back up private session files first. Use a new directory for temporary test state and keep your existing account, user and thread keys when reconnecting to a saved chat.

| 1.x usage | 2.0 change |
| --- | --- |
| Clicking the authentication extension | The popup offers **Continue with ChatGPT**. Start `ChatGptPlan.SignInWithExtensionAsync` locally first. The legacy export moved under **Advanced**. It still works with `WebSession.Connect`. |
| Automatic streaming with a signed-in account | Opt in to [local plan threads](BROWSER.md#stream-with-your-signed-in-browser) with `plan.Chat()` or `web.PlanChat(plan)`. They use the Responses API and local history. Existing website IDs stay with `web.Chat()`. |
| Browser package and modes | Browser settings now live in the core package under `ChatGPTWebSdk.Browser`. Use `WebExecutionMode` in the core and `ChatGPTWebMode` in either OpenAI integration. `Hybrid` (1), `BrowserOnly` (2) and the default `ApiOnly` (3) retain their numeric values. See [browser setup](BROWSER.md). |
| Challenge handling | The native client reports `WebChallengeException` with a stage. Hybrid can use an ordinary interactive turn when verification is requested before submission. The former challenge solver, interception and token reuse are removed. |
| `ExternalApi` (0) | Retained for native integrations with application-provided authorization. Native mode never launches a browser. |
| `WarmUpAsync` | Reads the model catalog in ApiOnly. In Hybrid it also opens the interactive session. In BrowserOnly it waits for a signed-in profile. No prompt is sent. |
| `ChatGPTWeb.Initialize` and `CreateClient` | Still supported for the OpenAI integrations. Prefer an owned `WebSession` for a service with multiple users. `runtime.Session()` exposes the same web store. |
| `ChatGPTWebSdk.Native` | Retains official OpenAI 2.14.0 with ClientModel 1.15.x. The alternative replacement package provides its own OpenAI assembly. Never load both. |
| Default family restrictions | Session, proxy and runtime clients accept advertised models by default. Legacy low-level policy remains selectable with `IgnoreModelRestrictions = false`. Availability and allowed effort values come from the service. |
| Codex OAuth chat replay | Still available. Use `CodexClient` for real CLI threads, persisted goals and native Codex MCP. OAuth replay IDs cannot be resumed as CLI thread IDs. |
| Prompt-based MCP | Still supported for web chats. Prefer `chat.Tools` for direct calls or `ApiTurn.Tools` for platform-native remote MCP. A Dot never runs tools based on message text. Standalone clients enforce allowlists and deny tools requiring an approval callback. |
| Proxy `httpDriver` and `browser` | Use `dotNet` with `mode` set to `apiOnly`, `hybrid`, `browserOnly` or `externalApi`. Interactive modes require one trusted client. Use `browser.driverPath` and optionally `browser.executablePath`. Remote debugging, profile import, browser bundles, headless live operation and challenge retries are removed. |
| Per-platform downloads | One managed DLL archive, one proxy archive and three NuGet packages. QuickStart is in the DLL archive. Optional extensions are separate. |

## Move one chat

```csharp
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Storage;

await using var web = WebSession.Connect(export, "alice", new FileConversationStore(".sessions"));
var chat = web.Chat("support");
var models = await web.GetModelsAsync(ct: ct);
var model = models.FirstOrDefault(m => m.IsDefault) ?? models.First();
var result = await chat.SendAsync("Continue the investigation", model, ct: ct);
```

This example uses the default account. If the original application used a named account, construct `WebSession` with the same `ConversationScope` and credential provider. `WebSession.Connect` uses memory unless a store is passed. Application-defined thread names beginning with `__sdk_` are reserved. `web.OpenAsync(id)` binds an existing remote chat to a new local thread by default. `ReadShareAsync` returns a read-only snapshot. Opening a link never grants permission to read a chat.

## Moving a redesigned chat

Inspect `ConversationState.ConversationOrigin` when opening a remote conversation. Use a preset from `web.GetModelPickerAsync` when the origin is `tpp`. The session keeps the origin across turns and enforces the same choice for follow-ups. If a saved 1.x thread lacks origin metadata, call `RefreshAsync` on an idle linked chat to adopt its active remote branch. Reconcile uncertain work first. For a chat with locally mediated MCP history, use a fresh binding to read the remote branch separately. For a new binding, use `web.OpenAsync` and the [merged picker example](GUIDE.md#use-the-merged-chat-picker). The drop-in model string alone cannot describe a group, effort and service tier. Use the typed web client for that selection.

## Retry and privacy changes

Only safe, bodyless reads have an automatic retry budget. An interrupted message or tool call can have taken effect remotely. Reconcile saved state before submitting any new work. A cancelled stream is never moved to another backend. Treat explicit result fields and the local store as private even when `ToString()` is redacted.

See [the backend guide](GUIDE.md), [official SDK integration](NATIVE_SDK.md), [authentication](AUTHENTICATION.md) and [verification](VERIFICATION.md) for working examples and coverage limits.
