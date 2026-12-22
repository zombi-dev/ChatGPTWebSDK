# Changelog

## 2.1.0

### Added

- Use `ApiSession.OpenChat` for multi-turn, in-memory text chat with an API key. OpenAI Responses is the default. Gemini, OpenRouter, Claude compatibility and custom roots use Chat Completions by default. Both protocols support regular and streamed replies.
- Keep chat history separate across users, threads, models, protocols and temporary chats. Choose `WebSession.ApiChat` to reuse the application's owner scope or `ApiChat.FromClient` for another provider's authenticated `IChatClient`.
- Use `ChatGPTOfficial.CreateCompatibleClient` with either .NET integration. Try `--api-chat` from the Native example or the DLL bundle's QuickStart.

### Fixed

- Supply the message type on Responses follow-ups for servers that require it. Preserve nested provider paths with or without a trailing slash. Never save a partial reply after cancellation or an interrupted stream.
- Exclude old proxy output when switching build directories. Reject release archives that contain nested build output.

### Security

- Build the consent URL from local registration state before receiving extension requests. Check that only one concurrent submission of a valid code receives the redirect and that the callback remains mandatory.

### Verification

- Added provider, package and loopback sign-in tests. Checked live local inference over both protocols using a key-protected llama.cpp server. [Scope and results](docs/VERIFICATION.md#210-api-key-chat).

## 2.0.0

The planned 1.8.0 and 1.9.0 updates were combined into this major release. Neither version was publicly released.

### Added

- Sign in with ChatGPT through your system browser or pair the Chromium or Firefox extension. The SDK checks the issued identity and plan permission, keeps session tokens in memory and serializes refreshes.
- Use `plan.Chat()` or `web.PlanChat(plan)` for automatic Responses streaming, local follow-ups, isolated temporary threads, model and reasoning selection and single-turn inline files. Website chats require separate web access.
- Rewritten visible BrowserOnly and Hybrid sessions using local ChromeDriver. APIOnly stays the default. The SDK tracks browser progress and actual message IDs and handles cancellation without retrying uncertain writes.
- Browser sign-in failures preserve the last observed stage. The plan reader accepts a missing SSE media type only on a valid stream and requires completed text before committing history. A Dot activity overview retains topics when its optional header is absent.
- Hybrid can verify a user-submitted turn against private history. Native verification diagnostics identify the stage and requested checks without exposing challenge data.

- `WebSession` and owner-scoped `WebConversation` clients with validated chat IDs, share and Dot links, branch refresh, temporary and project contexts, file uploads and downloads.
- A merged model picker, typed project and chat pages, edit revisions, stream status, star controls and safe recovery when the web service hands off an SSE turn.
- Dot profiles and room settings, message history, revisions and deletions, activity, option pickers, file metadata, explicit read receipts and authorized sends with reconciliation.
- Native Codex app-server threads, goals, turn and model discovery, JSONL events, interruption, limits and MCP calls.
- OpenAI Responses sessions with HTTP, SSE, WebSockets, resumable background requests, function outputs and remote MCP. Local MCP scopes enforce server selection, approvals and pending outcomes.
- Account capabilities, plan variants, service-reported limits, daily reports and storage usage. Approximate plan periods require opt-in.

### Changed

- SDK requests use managed .NET transports. Automatic retries are limited to eligible reads. Authenticated requests stay on the configured origin. Streaming and uploads have cancellation and size limits.
- The official .NET package and replacement assembly remain separate integration options. The native example and package guides cover both basic and advanced scenarios.
- HAR import processes one entry at a time. Reports show known templates. Imported browser identity hints are ignored. Distribution checks cover package consumers, the extracted example and release checksums.

### Removed

- The 1.x Playwright implementation, browser bundles, legacy HTTP driver selection, interception of verification headers and local verification solvers. Applications must handle service challenges explicitly.

See the [migration guide](docs/MIGRATION.md), [release notes](docs/RELEASE_NOTES.md), [capture coverage](docs/HAR_COVERAGE.md) and [verification record](docs/VERIFICATION.md).

## 1.7.1 and earlier

The last 1.x release added document and ZIP attachment support. See [1.7.1](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v1.7.1) and the [release archive](https://github.com/zombi-dev/ChatGPTWebSDK/releases) for earlier versions.
