# Migrating from 1.x to 2.0

Upgrade the core SDK and your chosen integration together. Back up private session files first. Use a new directory for temporary test state and keep your existing account, user and thread keys when reconnecting to a saved chat.

| 1.x usage | 2.0 change |
| --- | --- |
| `ChatGPTWebSdk.Browser`, `Hybrid`, `BrowserOnly`, browser launch settings or browser bundles | Remove these. The SDK uses managed HTTP and has no browser driver. Use `ChatGPTWebMode.ApiOnly` or an explicit platform or Codex client. |
| Local challenge solver or browser fallback | Removed. A service challenge raises `WebChallengeException`. Use only credentials authorized for that request. The SDK never attempts automatic interactive verification. |
| `ExternalApi`, legacy numeric mode 0 | Remains accepted. Both web modes share the same native transport. Explicit provider hooks are available in either mode. Reconfigure saved browser modes instead of casting their old numeric values. |
| `WarmUpAsync` | Performs a model read in `ApiOnly` mode. It cannot preauthorize generation. |
| `ChatGPTWeb.Initialize` and `CreateClient` | Still supported for the OpenAI integrations. Prefer an owned `WebSession` for a service with multiple users. `runtime.Session()` exposes the same web store. |
| `ChatGPTWebSdk.Native` | Retains official OpenAI 2.14.0 with ClientModel 1.15.x. The alternative replacement package provides its own OpenAI assembly. Never load both. |
| Default family restrictions | Session, proxy and runtime clients accept advertised models by default. Legacy low-level policy remains selectable with `IgnoreModelRestrictions = false`. Availability and allowed effort values come from the service. |
| Codex OAuth chat replay | Still available. Use `CodexClient` for real CLI threads, persisted goals and native Codex MCP. OAuth replay IDs cannot be resumed as CLI thread IDs. |
| Prompt-based MCP | Still supported for web chats. Prefer `chat.Tools` for direct calls or `ApiTurn.Tools` for platform-native remote MCP. A Dot never runs tools based on message text. Standalone clients enforce allowlists and deny tools requiring an approval callback. |
| Proxy `httpDriver` or `browser` settings | Use `dotNet` and remove browser settings. Non-loopback connections require HTTPS. |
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
