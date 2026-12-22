> **Version note** — The planned 1.8.0 and 1.9.0 updates were never publicly released. Their work is included in 2.0.0.

# v2.0.0

Build ChatGPT, Dot, Codex and OpenAI clients in C# without shipping a browser. Choose an explicit backend and keep each user’s conversation state separate. Start with the [migration guide](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.0.0/docs/MIGRATION.md) and [examples](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.0.0/docs/GUIDE.md).

## Sign in with ChatGPT

Use a regular browser or the new Chromium and Firefox popup to connect an eligible plan. After consent, the SDK sends prompts and streams replies in C#. The user can stay in their usual browser profile. The extension passes a single-use code to the local app. The advanced web export is a separate action.

- `ChatGptPlan` reads the authorized model catalog, checks reasoning choices and streams through the public Responses API. `WebSession.PlanChat` keeps application accounts, users and threads separate.
- Inline image and document input lasts one turn. Regular threads can keep text history in your chosen store. Temporary threads use separate in-memory history. Plan requests never create website sidebar entries or fall back to another billing route.
- Live checks covered complete replies and follow-ups, an intervening temporary thread, PNG and PDF inputs, low reasoning effort and local stream cancellation. Try the [three-turn C# example](https://github.com/zombi-dev/ChatGPTWebSDK/tree/v2.0.0/examples/PlanThreads) to see how two threads with the same name keep separate histories. See [the verification record](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.0.0/docs/VERIFICATION.md).

## Execution modes

- `ApiOnly` is the default. `Hybrid` can move a turn to a visible browser when verification is required before submission. `BrowserOnly` uses a new WebDriver client with ordinary interactive sign-in and progress events. Both OpenAI integrations and the proxy use the same mode names.
- [Browser setup](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.0.0/docs/BROWSER.md) covers optional local prerequisites, temporary chats, visible model controls, attachment input and explicit read-back of user-submitted turns. The SDK preserves pending state if a submission may have happened.
- Live tests confirmed Codex generation and a user-submitted ChatGPT reply read through Hybrid. The web service required verification during native generation and blocked the automated browser on temporary chat navigation. The ordinary-chat browser control also stopped before submission. Automated website generation remains unverified. Browser errors now preserve the last sign-in stage without exposing driver details.

## Conversations and Dots

- Open ChatGPT links and IDs, read shared snapshots and discover projects. Use the merged picker to select an available model, reasoning effort and service tier. Inspect recent messages without replacing the saved branch.
- Recover a handed-off reply from matching remote history. The SDK checks the pending turn before accepting a final message and never resubmits an uncertain request.
- Discover Dots, verify room membership, read messages and attachments, watch revisions and receive activity events. A missing optional activity header no longer prevents reading topics. Sends require separate per-message authorization.

## Codex, OpenAI and tools

- Start or resume Codex threads through the installed CLI, manage goals, inspect turns and interrupt work. Use native Codex MCP, application-selected tools or platform remote MCP with explicit approvals.
- Stream OpenAI Responses over SSE or WebSocket, review function calls, submit results and resume eligible background responses. Choose either the official .NET integration or the replacement assembly.
- Inspect actual plan and usage reports. Approximate periods are opt-in and unknown limits stay unknown.

## Breaking changes and checks

The old Playwright package, browser bundles and local challenge solving have been removed. Interactive modes use a locally installed matching browser and driver. A protected web operation may still require additional authorization. ChatGPT web and Dot endpoints are unofficial. [Verification](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.0.0/docs/VERIFICATION.md) distinguishes authorized reads, offline replay and features awaiting live testing.

Download the core NuGet package and at most one integration, or use the DLL archive with QuickStart. The proxy, Chromium and Firefox packages are separate. Verify downloads using `SHA256SUMS.txt`. The Firefox XPI is unsigned.
