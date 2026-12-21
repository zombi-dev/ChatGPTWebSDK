# Changelog

## 2.0.0

The planned 1.8.0 and 1.9.0 updates were combined into this major release. Neither version was publicly released.

### Added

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

- Browser runtime, browser-based modes, Playwright, browser bundles, legacy HTTP driver selection and local verification solvers. Applications must handle service challenges explicitly.

See the [migration guide](docs/MIGRATION.md), [release notes](docs/RELEASE_NOTES.md), [capture coverage](docs/HAR_COVERAGE.md) and [verification record](docs/VERIFICATION.md).

## 1.7.1 and earlier

The last 1.x release added document and ZIP attachment support. See [1.7.1](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v1.7.1) and the [release archive](https://github.com/zombi-dev/ChatGPTWebSDK/releases) for earlier versions.
