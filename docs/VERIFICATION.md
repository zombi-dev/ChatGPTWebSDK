# Verification for 2.0.0

Use `pwsh -NoProfile -File ./build.ps1 -BuildRoot artifacts/build` from a clean checkout with .NET 8 and 10, Node.js and PowerShell installed. The main test command is `./test.ps1`. The build runs the offline native example, builds release packages, checks archive paths and checksums, compiles the extracted QuickStart and tests all three package choices in fresh consumers. The core and both integrations target .NET 8. The proxy and development tools target .NET 10.

## What each test proves

| Surface | Evidence | Boundary |
| --- | --- | --- |
| ChatGPT | Authorized read-only discovery of models, default and explicit workspace plans and Codex usage windows | A live temporary-chat attempt required service verification before message submission. No successful live generation or edit is claimed for this version. |
| Redesigned chats | Authorized read-only picker, filtered list, remote graph, turn window, stream status, edit revision, Dot discovery, project sidebar, project pages and a second cursor page. Plan history, daily usage and file storage reads succeeded. | No live star, archive, deletion or merged message submission. The result of an individual read applies to the account tested. |
| Dots | Live profile by ID and thread, verified room, first page, topics and thread list. A missing activity header returned HTTP 404. Two private captures were reduced to synthetic response shapes for local replay of 12 pages with 384 message entries, including overlap, and a send acknowledgement. | Sending, read receipts, attachment retrieval and streams use fixture coverage. No live Dot mutation was performed. A replayed page count is not a unique message count. |
| Codex | CLI 0.179.0 app-server handshake, account discovery, usage, model and effort catalogs, thread reads and a turn page | Goal transitions, interruptions, permissions, native tool calls and interleaved replies are exercised with a protocol peer. No live goal or thread changes were requested. |
| OpenAI platform | Local HTTP fixtures and a real loopback WebSocket exchange with fragmented responses, reuse, failure and replay handling | No billable platform key was used. Hosted responses, remote MCP, background cancellation and resumption still need a live acceptance run. |
| Accounts | Synthetic Free, Plus, Pro and variant responses, unknown plans, disabled models and missing limits | One authorized web session and the installed Codex login were available. No claim of live acceptance for each tier. |
| MCP | Local HTTP, real stdio test server, tools, scoped policy, malformed arguments, approvals, pending outcomes and duplicate IDs | An arbitrary third-party server can have additional authentication and transport requirements. |
| Packaging | Local Linux builds, upstream public-signature comparison, archive and package consumers and extension checks | The Windows and macOS workflows and actual installation of each extension require separate verification. |

## Local replay of the redesigned interface

All **31 of 31** captured replies completed through a local handler. The decoder finished 21 directly. Ten used an explicit handoff and a later matching history graph. For 29 replies the final assistant ID and exact text could be checked against a graph, including the ten recovered from history. Two had no corresponding graph for that check. Only synthetic requests were passed to the handler. This verifies decoding and state transitions without testing live generation or the timing of server-side completion.

The full merged catalog resolved 86 of 86 presets across 25 models. All 25 merged turns matched an advertised group, model, effort and service tier, including nine in the `latest` group. The dedicated catalog returned 70 resolvable presets across 12 models in each of two responses. It matched only 13 of the 25 full selections. All 30 recent-history windows parsed, yielding 236 visible text entries across overlapping windows. The plan-history response marked all 11 periods approximate. Defaults exposed zero periods and explicit opt-in exposed 11. The daily usage parser handled seven days. The repository uses independent synthetic tests for these shapes, including stream identity and failure cases.

In a local Linux comparison on a 136,503,641-byte archive, peak CLI process memory fell from 379,496 KiB to 89,552 KiB after switching to entry-at-a-time parsing. Both runs found 866 relevant HTTP entries and 31 turns. The first measured pair took 4.69 and 5.49 seconds respectively. This single comparison is evidence of reduced memory use on the sample. Timing varies with machine load.

## Repeat the read checks

```sh
dotnet run --project examples/Native -- --check
dotnet run --project examples/Native -- --codex-check
dotnet run --project examples/Native -- --discover
dotnet run --project examples/Native -- --dot
```

The first command is offline. The second starts your signed-in Codex CLI and reads available models. The third uses `CHATGPT_WEB_AUTH` to count available merged choices and the first project and Dot pages. The last requires `CHATGPT_WEB_AUTH` and `CHATGPT_DOT_URL` and reads a room without sending a message or a read receipt. Supply secrets privately.

`--web` submits a temporary test prompt if the service permits it. `--api` submits a platform request using `OPENAI_API_KEY` and `OPENAI_MODEL` and can incur charges. Choose those flags only for an authorized account. Confirm any uncertain result before starting a new test.

## Release checks

Use `dotnet list ChatGPTWebSdk.sln package --vulnerable --include-transitive` and inspect all reported packages. Verify `SHA256SUMS.txt` against the archives before using them. The GitHub workflow also checks release metadata and the tested commit. Release artifacts never require including captures, cookies, user configuration or browser binaries.

Earlier results for the browser-based and pre-2.0 implementations apply only to their respective versions. See [the 1.7.1 verification record](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v1.7.1/docs/VERIFICATION.md).
