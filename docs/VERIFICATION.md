# Verification

## 2.1.0 API-key chat

The Linux x64 release check covers 2,220 automated cases. That includes 1,990 core and drop-in tests, 33 Native integration tests, 169 automation tests and 28 extension tests. Live ChatGPT account results below apply to 2.0.0.

| Check | Result |
| --- | --- |
| Real inference | An isolated, CPU-only [llama.cpp](https://github.com/ggml-org/llama.cpp/releases/tag/b13604) server required an ephemeral key and ran [SmolLM2 135M Instruct Q4_K_M](https://huggingface.co/bartowski/SmolLM2-135M-Instruct-GGUF) on loopback. Both Chat Completions and Responses returned a normal answer, seven streamed text fragments and a contextual third answer. An incorrect key returned HTTP 401. No public inference service was contacted. |
| Protocol compatibility | The first Responses follow-up returned 400 because the server required an explicit `type` on assistant input. Sending `type: "message"` on all Responses history entries fixed it. Tests also cover plain Chat Completions messages, errors, missing completion markers, cancellation, redirects and provider key rotation. |
| Provider coverage | OpenAI, Gemini, OpenRouter and Claude compatibility roots were checked against documented formats and local fixtures. No billable cloud account was used. `IChatClient` was exercised with a local implementation. Server capabilities vary. |
| Package safety | Switching the local build root exposed 25 stale JSON files in a proxy build. Repeating the publish after the exclusions left zero nested build files. The distribution check now rejects them. |
| Pairing | The [pairing review](#extension-pairing-review) covers the three CodeQL paths and the redirect boundary. |

The [API chat recording](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/docs/images/key-chat.gif) shows the real `--api-chat custom` example with three sample prompts. Only the terminal window was recorded. The server ran separately with a temporary key. Neither the model nor the server is bundled.

To repeat the text check, run an authenticated server that supports both routes. Set `AI_BASE_URL` to its versioned API root, `AI_MODEL` to an advertised model and `AI_API_KEY` privately. Run `dotnet run --project examples/Native -- --api-chat custom` and then `--api-chat custom-responses`. Ask for the capitals of France and Italy, then ask “And Spain?” Verify a complete answer on each turn. Repeat with `/clear` to start again. A small model can give an incorrect answer even when transport and history are correct.

### Extension pairing review

We traced the three [CodeQL warnings](https://codeql.github.com/codeql-query-help/csharp/cs-user-controlled-bypass/) in the previous build to the call that constructed the consent URL. Alert 2 tracked the form media type, alert 3 the HTTP method and alert 4 the request path. Each check rejected unsuitable requests. None supplied the destination, selected the account or allowed a request to skip the single-use code check.

[PlanAuthorization](../src/ChatGPTWebSdk/Plan/PlanAuthorization.cs) now constructs the destination from local registration and application state before showing a pairing code. The loopback listener releases that URL once, after checking the exact request and comparing the entire form body with the expected random value in fixed time. The separate OAuth callback still validates state. Token exchange uses PKCE, followed by identity, account and scope checks before plan use.

[Loopback tests](../tests/ChatGPTWebSdk.Tests/PlanLoginTests.cs) cover malformed requests, an incorrect form field with the right value, forwarded headers, simultaneous submissions of one code, sequential replay and the required callback. A single submission received the expected redirect in the concurrent test. These checks use synthetic credentials.

The first Ubuntu run exposed an intermittent early connection close during a simultaneous second POST. The loopback handler now tells clients to close the connection and specifies the response length. We reproduced the failure locally before the fix. Afterward, 10,000 synthetic two-request trials passed on Linux across .NET 10.0.12 and 10.0.16, including the follow-up callback.

### Hosted results for 2.1.0

[GitHub Actions](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114256669) tested the [tagged commit](https://github.com/zombi-dev/ChatGPTWebSDK/commit/3eb1670c1f3eba3ad6e4341568e99ce5b8dda8c4) on all four platforms. GitHub reported three Apple silicon capacity timeouts before a runner picked up the job. The successful run kept the original matrix and all test requirements.

| Runner | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| [Ubuntu 26.04](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114256669/job/157878845381) | 2,220 | 0 | 0 |
| [Windows Server 2025](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114256669/job/157878846356) | 2,209 | 0 | 11 |
| [macOS 15 on Intel](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114256669/job/157878944384) | 2,209 | 0 | 11 |
| [macOS 15 on Apple silicon](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114256669/job/157878844686) | 2,209 | 0 | 11 |

The 11 Chromium tests run only on Linux against loopback fixtures. [CodeQL](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114252537) reported zero findings for C#, JavaScript/TypeScript, Python and Actions. GitHub marked all three pairing alerts fixed. No alerts were dismissed.

### Published files for 2.1.0

The [build](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51114256669/job/157883807309) produced the eight archives. The [publisher](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51126289073) added the [SHA-256 manifest](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/SHA256SUMS.txt) and published the [immutable release](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v2.1.0). All eight anonymous downloads matched the hosted build byte for byte and passed the manifest checks. GitHub CLI verified the signed release attestation and each of the nine uploaded files, including the manifest. Separately, both GitHub source archives matched all 3,509 files in the tag.

To verify a downloaded file from any directory, substitute its filename in the second command.

```sh
gh release verify v2.1.0 --repo zombi-dev/ChatGPTWebSDK
gh release verify-asset v2.1.0 ChatGPTWebSdk.2.1.0.nupkg --repo zombi-dev/ChatGPTWebSDK
```

- Fresh .NET 8 consumer projects restored and ran each downloaded NuGet package. The replacement contained all 8,767 checked public and protected signatures from OpenAI .NET 2.14.0. The downloaded DLL bundle compiled QuickStart and passed the local inference check over both protocols. The proxy started in all four modes and rejected requests without its key.
- A clean Chromium profile loaded the published extension. A wrong code returned 403, a valid code returned 303 and replay returned 400. The browser stopped before external sign-in. The Firefox package passed lint and remains unsigned. The live Firefox login below was performed with 2.0.0.
- The public GitHub README rendered at desktop and mobile widths with all 15 images, both animations, both reduced-motion stills and all nine release links. All five C# examples compiled on .NET 8 and .NET 10 with the public package. The local MCP example returned 42 on both. No billable API requests were made.

## 2.0.0 baseline

Use `pwsh -NoProfile -File ./build.ps1 -BuildRoot artifacts/build` from a clean checkout with .NET 8 and 10, Node.js and PowerShell installed. The main test command is `./test.ps1`. The build runs the offline native example, builds release packages, checks archive paths and checksums, compiles the extracted QuickStart and tests all three package choices in fresh consumers. The core and both integrations target .NET 8. The proxy and development tools target .NET 10.

## Hosted results for 2.0.0

[GitHub Actions](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359) tested [the release commit](https://github.com/zombi-dev/ChatGPTWebSDK/commit/8c6f546a06b32407343dee2b35f0a16cd69074bf) on four runners. The counts include the C# SDK, OpenAI .NET integration, automation and extension suites.

| Runner | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| [Ubuntu 26.04](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359/job/157689284717) | 2,151 | 0 | 0 |
| [Windows Server 2025](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359/job/157689284990) | 2,140 | 0 | 11 |
| [macOS 15 on Intel](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359/job/157689285190) | 2,140 | 0 | 11 |
| [macOS 15 on Apple silicon](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359/job/157700384137) | 2,140 | 0 | 11 |

Linux alone ran the 11 Chromium and ChromeDriver tests against a local web fixture. The other three runners skipped those tests by design. GitHub could not allocate an Apple silicon runner on the first attempt. The retry passed on the same commit.

Live ChatGPT plan sign-in, generation and Firefox pairing were tested on Linux x64. Windows and macOS still need live browser and account checks. Mobile browsers and devices remain untested. The Firefox extension is unsigned and must be reloaded after restarting Firefox.

## Published packages

The [release workflow](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51075292323) published [v2.0.0](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v2.0.0) from the tested commit. An anonymous download of each of the eight archives matched the hosted build byte for byte. All eight matched [SHA256SUMS.txt](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/SHA256SUMS.txt). GitHub CLI verified the release attestation and all nine uploaded files, including the checksum file.

- Installed each GitHub-hosted NuGet package in a clean .NET 8 consumer on Linux. The three package manifests point to the release commit. Compiled QuickStart from the DLL archive and all four README examples from a fresh package cache. The local MCP example returned 42.
- Compared the public replacement assembly with OpenAI .NET 2.14.0. All 8,767 public and protected signatures were present. Checked all four proxy modes on loopback, including rejection of unauthenticated requests.
- Checked the downloaded SDK's extension pairing on loopback. An incorrect code was rejected, the correct code redirected once to the fixed sign-in service, and a replay was rejected. The test stopped before account sign-in.

The packages are distributed as GitHub release assets. The [installation guide](../README.md#quickstart) configures a project-local NuGet source. To check a download from the repository checkout, run `gh release verify v2.0.0` and then `gh release verify-asset v2.0.0 ./ChatGPTWebSdk.2.0.0.nupkg` with your downloaded filename.

## Live generation checks, December 21–22, 2026

**Plan access succeeded.** With the user's approval, the system browser and the temporary Firefox extension each completed OpenAI sign-in. The catalog showed nine eligible models for the tested account. The SDK sent synthetic prompts without manual message entry or chat links. Both runs delivered four text updates each for a regular and a temporary local thread. A follow-up recalled the regular thread's value after the intervening temporary turn. The paired run used a BrowserOnly session for the regular thread and Hybrid for the temporary thread. It also completed a low-effort turn and interrupted another stream locally. No server-side cancellation was confirmed.

A fresh ApiOnly session with explicit plan access identified a synthetic PNG's color, read a random identifier from a one-page PDF in a temporary thread and recalled the color in the first thread. Both threads used the same local name. The response stream delivered one text update for the image and three for the PDF. No captured traffic or platform API key was used for those requests.

**README demo.** Run `dotnet run --project examples/PlanThreads -- --live` from the source checkout to repeat the [three-turn example](https://github.com/zombi-dev/ChatGPTWebSDK/tree/v2.0.0/examples/PlanThreads). It uses your plan. In the recorded run the regular thread answered “Aurora”, the temporary thread answered “Vega” and the regular thread recalled “Aurora”. The animation replays the terminal output from after sign-in at the recorded pace, with a pause at the end. The popup screenshots show the packaged Chromium extension in a clean profile with empty fields.

**Website generation is still unconfirmed.** These are distinct routes. The plan tests used [OpenAI's public Responses endpoint](https://developers.openai.com/siwc/token-sharing-open-source/models-and-inference) with local context. They did not create website conversations. Neither a public share nor pasting a private URL is necessary for the plan route.

| Website control | Ordinary conversation | Temporary conversation |
| --- | --- | --- |
| ApiOnly | Account recognized. HTTP 200 requirements requested Turnstile, proof of work and observer checks before submission. | Same result before submission. |
| Hybrid | Native preflight requested a browser handoff. | Same handoff. Neither handoff proves submission. |
| BrowserOnly | A fresh regular-first control stopped at sign-in with a generic driver failure before the SDK confirmed readiness. | An earlier session reached the signed-in composer and encountered verification during temporary-chat navigation. |

The matching preflight results rule out a temporary-chat-only explanation for native requests on this account. Account discovery succeeded. It does not guarantee permission to generate. The browser results cannot identify which browser signal mattered, whether the website would accept a fully signed-in regular turn, or whether a different account would behave the same way. The SDK now preserves the last browser stage and distinguishes dialogs, page errors and timeouts. No verification was suppressed.

**Two implementation issues were reproducible.** An HTTP 200 plan stream omitted its media type. The plan reader now accepts that case while requiring a valid SSE stream, text and a matching completion event. Explicit HTML, malformed data, interrupted streams and mismatched response IDs fail. Separately, the optional Dot activity header returned 404. A fresh read using `GetActivityOverviewAsync` returned topics with a missing header. Other errors and the strict header method retain their original behavior.

## What each test proves

| Surface | Evidence | Boundary |
| --- | --- | --- |
| ChatGPT plan | Live default browser and paired Firefox sign-in, model selection, streaming, follow-ups, local temporary isolation, PNG, PDF, low effort and local cancellation. Synthetic tests also cover a real loopback callback, signed fixture identities, wrong accounts, single-use pairing and refresh failures. | Local plan threads only. No live coverage of every model, attachment format, membership tier, or workspace. |
| ChatGPT ApiOnly | A current session returned HTTP 200 for account, 31 regular models, Dot list and requirements. The requirements response requested Turnstile, proof of work and the observer check. | `WebChallengeException` occurred before the conversation write. No automatic web generation, edit or upload was confirmed. |
| BrowserOnly | Real local Chromium against a loopback page tested signed-in detection, streaming, two turns, attachment selection, model and effort changes, temporary chats, read-only Dot access, one full opt-in MCP tool loop, failures, cancellation and disposal with a paused reader. Live Chromium reached the signed-in composer and then verification on temporary navigation. | The service did not allow the automated temporary turn to proceed. No browser generation is claimed. |
| Hybrid | Native-first routing, preflight handoff, account confirmation and single-submit guards were tested locally. A private link from an ordinary browser was checked with authorized live history. `ConfirmBrowserTurnAsync` confirmed exactly one user-submitted synthetic prompt, its finished reply and the returned model. | The user submitted the live prompt. This is a read-back test. WebDriver generation and browser-based MCP remain unverified against ChatGPT. |
| Redesigned chats | Authorized read-only picker, filtered list, remote graph, turn window, stream status, edit revision, Dot discovery, project sidebar, project pages and a second cursor page. Plan history, daily usage and file storage reads succeeded. | No live star, archive, deletion or merged message submission. The result of an individual read applies to the account tested. |
| Dots | Live profile by ID and thread, verified room, first page, topics and thread list. A missing activity header returned HTTP 404. Two private captures were reduced to synthetic response shapes for local replay of 12 pages with 384 message entries, including overlap, and a send acknowledgement. | Sending, read receipts, attachment retrieval and streams use fixture coverage. No live Dot mutation was performed. A replayed page count is not a unique message count. |
| Codex | CLI app-server handshake, account, usage, model and effort catalogs and thread reads. A fresh ephemeral thread using the advertised default and low effort streamed a random word, recalled it, identified a red image and reported interruption of turn four. | This validates the Codex backend. Goal transitions, permissions and native tool calls use a protocol peer. |
| OpenAI platform | Local HTTP fixtures and a real loopback WebSocket exchange with fragmented responses, reuse, failure and replay handling | No billable platform key was used. Hosted responses, remote MCP, background cancellation and resumption still need a live acceptance run. |
| Accounts | Synthetic Free, Plus, Pro and variant responses, unknown plans, disabled models and missing limits | One authorized web session and the installed Codex login were available. No claim of live acceptance for each tier. |
| MCP | Local HTTP, real stdio test server, tools, scoped policy, malformed arguments, approvals, pending outcomes and duplicate IDs | An arbitrary third-party server can have additional authentication and transport requirements. |
| Packaging | Linux builds, upstream public-signature comparison, archive and package consumers and extension checks | The signature check establishes API coverage. Applications should test behavior on their own runtime and backend. |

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

`--plan` opens the system browser. `--plan-extension` pairs the installed extension. Each submits three synthetic turns on the selected plan. See [plan sign-in](BROWSER.md#stream-with-your-signed-in-browser). `--web` submits a temporary test prompt if the service permits it. `--api` submits a platform request using `OPENAI_API_KEY` and `OPENAI_MODEL` and can incur charges. Choose those flags only for an authorized account. Confirm any uncertain result before starting a new test.

## Browser checks

Linux CI sets `CHATGPT_WEB_TEST_BROWSER=1` with matching Chrome and ChromeDriver on PATH. For local Chromium, set `CHATGPT_WEB_TEST_BINARY` to its absolute path. Run `dotnet test tests/ChatGPTWebSdk.Tests -c Release --filter FullyQualifiedName~BrowserIntegrationTests`. These tests use a real headless browser restricted to a local fixture and no sign-in. Without the opt-in they are skipped. The live path is always visible.

Run `dotnet run --project examples/Native -- --browser` for an interactive temporary chat or `--hybrid` with a private web export. Append `--regular` to `--web`, `--browser` or `--hybrid` to explicitly allow a saved website conversation. `--confirm` reads one regular turn you submitted yourself and requires a private chat URL. The examples use synthetic prompts, avoid printing private text and never create a public share.

## Release checks

Use `dotnet list ChatGPTWebSdk.sln package --vulnerable --include-transitive` and inspect all reported packages. Verify `SHA256SUMS.txt` against the archives before using them. The GitHub workflow also checks release metadata and the tested commit. Release artifacts never require including captures, cookies, user configuration or browser binaries.

Earlier results for the browser-based and pre-2.0 implementations apply only to their respective versions. See [the 1.7.1 verification record](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v1.7.1/docs/VERIFICATION.md).
