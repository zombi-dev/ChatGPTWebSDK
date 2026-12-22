<p align="center">
  <img src="docs/images/banner.png" width="100%" alt="ChatGPT Web SDK for C#">
</p>

<p align="center">
  <strong>One C# chat loop. Your choice of model.</strong><br>
  Stream with your ChatGPT plan, bring an API key or run a model locally.
</p>

<p align="center">
  <a href="https://github.com/zombi-dev/ChatGPTWebSDK/releases/latest"><img alt="Latest published release" src="https://img.shields.io/github/v/release/zombi-dev/ChatGPTWebSDK?label=release&amp;color=15766a"></a>
  <a href="#install"><img alt=".NET 8 or later" src="https://img.shields.io/badge/.NET-8%2B-6044b5"></a>
  <a href="docs/NATIVE_SDK.md"><img alt="OpenAI .NET compatibility target 2.14.0" src="https://img.shields.io/badge/OpenAI_.NET-2.14.0-234a66"></a>
  <a href="https://github.com/zombi-dev/ChatGPTWebSDK/releases"><img alt="GitHub release asset downloads" src="https://img.shields.io/github/downloads/zombi-dev/ChatGPTWebSDK/total?color=3677aa"></a>
  <a href="#license"><img alt="Project license MIT" src="https://img.shields.io/badge/code-MIT-167566"></a>
</p>

<p align="center">
  <a href="#quickstart"><strong>Try it</strong></a> &nbsp;·&nbsp;
  <a href="#install"><strong>Install</strong></a> &nbsp;·&nbsp;
  <a href="#choose-a-provider">Providers</a> &nbsp;·&nbsp;
  <a href="docs/GUIDE.md">Docs</a>
</p>

## Ask a follow-up in two words

Ask about France, then Italy. Now type **“And Spain?”** The SDK sends the earlier turns for you. Give each user a distinct ID to keep their histories separate.

<p align="center">
  <a href="docs/images/key-chat.png"><picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/images/key-chat.png">
    <img src="docs/images/key-chat.gif" width="590" alt="The C# console connects to a local model. After questions about France and Italy, the two-word follow-up And Spain gets Madrid.">
  </picture></a>
  <br><sub>Recorded with the <a href="examples/QuickStart/ApiKeyDemo.cs">C# example</a> and a local, key-protected llama.cpp server. <a href="docs/images/key-chat.png">Still image</a> · <a href="docs/VERIFICATION.md#210-api-key-chat">Test setup</a></sub>
</p>

Try the same conversation with OpenAI. [Install the core package](#install), set the two environment variables privately and paste this into `Program.cs`. Each turn uses your API balance.

```csharp
using ChatGPTWebSdk.OpenAI;
using static System.Environment;

var key = GetEnvironmentVariable("OPENAI_API_KEY")!;
var model = GetEnvironmentVariable("OPENAI_MODEL")!;

using var api = new ApiSession(key);
var chat = api.OpenChat(model, "capitals", userId: "alice");

string[] prompts =
[
    "What is the capital of France?",
    "What about Italy?",
    "And Spain?"
];
foreach (var prompt in prompts)
{
    await foreach (var text in chat.StreamAsync(prompt))
        Console.Write(text);
    Console.WriteLine();
}
```

**[New in 2.1](docs/RELEASE_NOTES.md)** · Switch from OpenAI to [Gemini, OpenRouter or a local server](#choose-a-provider) by changing the key, model and API root. Keep the same `SendAsync` and `StreamAsync` calls. [Prefer your ChatGPT plan?](#use-your-chatgpt-plan)

## Install

Download [v2.1.0 from GitHub Releases](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v2.1.0) or [build from source](#build-and-verify). [Upgrading from 2.0?](docs/MIGRATION.md#from-20)

**Signing in with ChatGPT?** Your default browser is enough. To pick an existing browser profile, download [Chromium ZIP][chromium] or [Firefox XPI][xpi] · [ZIP][firefox]. **Using a key?** Skip the extension.

<details>
<summary><strong>Install and pair the browser extension</strong></summary>

Extract the [Chromium ZIP][chromium] and [load unpacked](docs/AUTHENTICATION.md#install-in-chromium-browsers). In Firefox, [load the temporary add-on](docs/AUTHENTICATION.md#install-in-firefox) again after each restart. The Firefox package is unsigned.

<p align="center">
  <a href="docs/images/extension-light.png"><img src="docs/images/extension-light.png" width="290" alt="ChatGPT Web SDK Auth in light mode with an empty pairing field"></a>
  &nbsp;
  <a href="docs/images/extension-dark.png"><img src="docs/images/extension-dark.png" width="290" alt="ChatGPT Web SDK Auth in dark mode with Continue with ChatGPT"></a>
</p>

<p align="center"><em>The packaged Chromium extension, captured in a clean browser profile.</em></p>

1. From the source checkout, run `dotnet run --project examples/Native -- --plan-extension` in a private terminal.
2. Enter the single-use code from the terminal into the extension on the same computer.
3. Select **Continue with ChatGPT**, check the app name and permissions, and choose your account. The example sends three synthetic turns.

Pairing needs no clipboard export. The separate **Advanced** action copies sensitive website credentials. Keep all codes and credentials private. [Authentication guide](docs/AUTHENTICATION.md)

</details>

**Choose one starting point.** The NuGet packages are hosted on GitHub Releases. Put the packages you need in one folder.

| Download | Best for |
| :--- | :--- |
| **[Core NuGet package][core]** | New .NET 8+ apps. Includes plan chat, API providers, Codex, Dots and MCP. |
| **[DLLs + QuickStart][dlls]** | Trying the interactive chat from a terminal without setting up a NuGet source. |
| **[HTTP proxy][proxy]** | Connecting an existing HTTP client to the website adapter. Requires .NET 10. [Setup](docs/BROWSER.md#openai-compatibility-and-proxy) |

**Already using OpenAI .NET?** Add at most one integration alongside core. [Native][native] keeps the official 2.14.0 package. [OpenAI replacement][replacement] supplies its own `OpenAI.dll`. [Compare the two](docs/NATIVE_SDK.md) · [Verify SHA-256 checksums][sums]

## Quickstart

Set `OPENAI_API_KEY` and `OPENAI_MODEL` in your environment, then run this inside the extracted DLL bundle. The selected provider bills API requests.

```sh
cd QuickStart
dotnet run -- --api-chat
```

**Running from source?** Use `dotnet run --project examples/Native -- --api-chat`. To recreate the recording, [configure a local provider](docs/GUIDE.md#choose-a-provider) and append `custom` to the command.

Type a question. Try a follow-up, then `/clear` to forget local history or `/exit` to leave.

<details>
<summary><strong>Add the NuGet package to a new C# project</strong></summary>

Use the .NET 8 SDK or later. Replace the source path with the folder containing the downloaded packages. Keep nuget.org enabled for dependencies.

```sh
dotnet new console -n MyChat
cd MyChat
dotnet new nugetconfig
dotnet nuget add source "/path/to/packages" -n WebSdk --configfile nuget.config
dotnet add package ChatGPTWebSdk --version 2.1.0
```

Paste the [first example](#ask-a-follow-up-in-two-words) into `Program.cs` and run `dotnet run`.

</details>

## Choose a provider

You decide which account pays for a turn. The SDK never retries a plan or Codex request through a paid API key.

| Access | Where the conversation lives |
| :---: | :--- |
| <img src="docs/images/route-key.svg" width="44" alt=""><br>**API key** | **[OpenAI or another provider](docs/GUIDE.md#chat-with-an-api-key)** · Pick a model and a key. Named chats live in memory. OpenAI also supports [server conversations](docs/GUIDE.md#send-a-platform-request). |
| <img src="docs/images/route-plan.svg" width="44" alt=""><br>**Plan** | **[Sign in with ChatGPT](#use-your-chatgpt-plan)** · Approve access in your browser. Keep the transcript in your app or a private store. |
| <img src="docs/images/route-terminal.svg" width="44" alt=""><br>**Codex** | **[Resume Codex](docs/GUIDE.md#codex-threads-and-goals)** · Use your signed-in CLI and resume a thread by ID. [Codex OAuth](docs/OAUTH.md) is a separate option. |
| <img src="docs/images/route-web.svg" width="44" alt=""><br>**Website** | **[Read your ChatGPT history](#execution-modes)** · Connect an authorized website session to open existing chats, projects and Dots. Automated sends can require verification. |

### API key options

| Provider | Append to `--api-chat` |
| :--- | :--- |
| **OpenAI** | `openai` or omit for the default |
| **Gemini** | `gemini` |
| **OpenRouter** | `openrouter` |
| **Claude** | `claude` for [compatibility testing](https://platform.claude.com/docs/en/api/openai-sdk) |
| **Your server** | `custom` for Chat Completions or `custom-responses` for Responses |

[Find the key and model variables for each provider](docs/GUIDE.md#choose-a-provider). For a custom server, set `AI_BASE_URL`, `AI_API_KEY` and `AI_MODEL`. Include the version prefix in your API root, for example `http://127.0.0.1:8080/v1`.

<details>
<summary><strong>Switch providers in C# or plug in an authenticated IChatClient</strong></summary>

```csharp
using ChatGPTWebSdk.OpenAI;

var key = Environment.GetEnvironmentVariable("GEMINI_API_KEY")!;
var model = Environment.GetEnvironmentVariable("GEMINI_MODEL")!;
using var api = new ApiSession(key, baseUri: ApiEndpoints.Gemini);
var chat = api.OpenChat(model, "voyage");

Console.WriteLine(await chat.SendAsync("Name a research ship."));
Console.WriteLine(await chat.SendAsync("Why that name?"));
```

Use `ApiEndpoints.OpenRouter`, `ApiEndpoints.ClaudeCompatibility` or a trusted API root such as `new Uri("http://127.0.0.1:8080/v1")` with that service's key and model. Custom roots use Chat Completions by default. Set `protocol: ApiChatProtocol.Responses` on `OpenChat` when your server supports it.

For other protocols, supply your provider's own authenticated client to `ApiChat.FromClient(client, model)`. The application owns the client. [Provider guide](docs/GUIDE.md#chat-with-an-api-key) · [Official client integration](docs/NATIVE_SDK.md#connect-a-compatible-api)

</details>

Each API thread keeps completed text in memory. Follow-ups resend that history, which counts toward usage. A cancelled stream leaves the last completed turn intact. Provider retention and billing still apply. [History and limits](docs/GUIDE.md#history-and-billing)

## Use your ChatGPT plan

Give two chats the same name, `voyage`. Make one temporary. The first ship is **Aurora** and the second is **Vega**. Watch what happens when the user returns to the first conversation.

<p align="center">
  <a href="docs/images/threads.png"><picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/images/threads.png">
    <img src="docs/images/threads.gif" width="720" alt="A regular chat names a ship Aurora. A temporary chat names it Vega. The regular chat remembers Aurora.">
  </picture></a>
</p>

<p align="center"><sub>Recorded with an eligible ChatGPT plan. <a href="examples/PlanThreads/Program.cs">Source</a> · <a href="docs/images/threads.png">Still image</a> · <a href="docs/VERIFICATION.md#live-generation-checks-december-2122-2026">Verification</a></sub></p>

From the source checkout, run `dotnet run --project examples/PlanThreads -- --live`. Your browser handles consent. The example sends three sample messages against your [plan allowance](https://chatgpt.com/settings/usage).

> [!IMPORTANT]
> Plan and API-key chats keep history in your app. They do not create ChatGPT sidebar entries. [Automated website sends remain unverified.](#verified-support)

<details>
<summary><strong>Sign in, stream a reply and ask a follow-up in C#</strong></summary>

```csharp
using ChatGPTWebSdk.Plan;

var home = Environment.GetFolderPath(
    Environment.SpecialFolder.LocalApplicationData);
var file = Path.Combine(home, "MyChat", "sdk-plan-registration.json");
using var plan = await ChatGptPlan.SignInAsync("MyChat", file);

var chat = plan.Chat("voyage", userId: "alice");
var prompt = "Suggest a name for a research ship.";
await foreach (var delta in chat.StreamAsync(prompt))
    Console.Write(delta);

Console.WriteLine();
var reason = await chat.SendAsync("Why that name?");
Console.WriteLine(reason);
```

The registration file identifies the app and its linked account. Tokens stay in memory. Use one private file per app and account. A failed request never switches to API-key billing.

</details>

<details>
<summary><strong>Select a model, attach a PDF and isolate a temporary turn</strong></summary>

Add this after the plan example with a sample `report.pdf` in the working directory.

```csharp
var models = await plan.GetModelsAsync();
var model = models.FirstOrDefault(m => m.IsDefault) ?? models.First();
var review = plan.Chat("voyage", temporary: true, userId: "alice");
var report = new PlanAttachment("report.pdf", await File.ReadAllBytesAsync("report.pdf"));

var summary = await review.SendAsync("Summarize the findings.", [report], model);
Console.WriteLine(summary);
```

The plan client accepts PNG, JPEG, WebP, PDF and text files when the model supports them. Send up to eight items totaling 8 MiB per turn. Only the prompt and answer text enter local history. Reattach files when needed. [Model selection, reasoning effort and storage](docs/BROWSER.md#connect-your-app)

</details>

## What you can build

| In your app | With the SDK |
| :--- | :--- |
| **A support inbox** | [Separate customers and threads](docs/GUIDE.md#choose-where-state-lives). Draft a second answer in a temporary chat without changing the first. |
| **A coding assistant** | [Start or resume Codex threads](docs/GUIDE.md#codex-threads-and-goals), follow turn events, inspect goals and interrupt work. |
| **A project reader** | [Open a share link or chat ID](docs/GUIDE.md#open-a-chat-code). Read authorized history and [follow edits in Dots](docs/GUIDE.md#dots). |
| **A tool-enabled app** | [Connect MCP servers](docs/MCP.md) over stdio or HTTP, scope tools to one turn and approve calls before they run. |
| **An OpenAI integration** | [Stream over SSE or WebSocket](docs/GUIDE.md#send-a-platform-request), [review function calls](docs/GUIDE.md#review-a-function-request) or use the [353-operation REST catalog](docs/official-operations.md). |

<details>
<summary><strong>Try a local MCP tool without an account</strong></summary>

Run this C# snippet in a console project with the SDK installed. Set the working directory to this repository’s root and have Node.js on your path. The SDK starts the [local test server](tests/ChatGPTWebSdk.Tests/Fixtures/mcp-server.mjs), exposes only its addition tool, and reads the structured result. No plan or platform request is made.

```csharp
using ChatGPTWebSdk.Mcp;

using var clientTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
var ct = clientTimeout.Token;
await using var tools = await McpWebClient.ConnectAsync(new()
{
    Label = "calculator",
    Command = "node",
    Transport = McpWebTransport.Stdio,
    Arguments = ["tests/ChatGPTWebSdk.Tests/Fixtures/mcp-server.mjs"],
    AllowedTools = ["add"]
}, ct);

var result = await tools.CallToolAsync("add", new() { ["a"] = 17, ["b"] = 25 }, ct);
Console.WriteLine(result["structuredContent"]!["sum"]); // 42
```

[Configure tool permissions and approvals](docs/MCP.md#tool-permissions-and-approval) before connecting a server that can change data.

</details>

## Execution modes

These modes apply to **website sessions**. API keys use native HTTP independently of this setting. For plan generation, use `plan.Chat()` directly or opt into `web.PlanChat(plan, "voyage")` on an existing session in the first three modes. Plan access uses the [public Responses API](https://developers.openai.com/siwc/token-sharing-open-source/models-and-inference) and does not import website history.

| Mode | How it reaches the website |
| --- | --- |
| **`ApiOnly`** (default) | Native HTTP and SSE. No browser opens. The SDK reports required verification before sending. |
| **`Hybrid`** | Starts natively. If verification is required before sending, the SDK can open a visible browser for the turn. |
| **`BrowserOnly`** | Uses the composer in a visible, isolated browser. Sign in interactively to read page updates. |
| `ExternalApi` | Native HTTP with authorization supplied by your application. Kept for 1.x integrations. |

Hybrid and BrowserOnly need local Chrome or Chromium and a matching ChromeDriver. The SDK never disguises automation or bypasses verification. [Browser setup](docs/BROWSER.md) · [Proxy configuration](docs/BROWSER.md#openai-compatibility-and-proxy) · [Recovery](docs/BROWSER.md#limits-and-recovery)

## Verified support

**[2.1.0 passed on Linux, Windows and both Mac architectures.](docs/VERIFICATION.md#hosted-results-for-210)** Linux ran all 2,220 checks, including 11 Chromium tests. [Verify your download](docs/VERIFICATION.md#published-files-for-210)

A key-protected local model answered, streamed and remembered a follow-up over both Chat Completions and Responses. We checked OpenAI, Gemini, OpenRouter and Claude compatibility against documentation and local fixtures. We made no live requests to those providers. [Results and open checks](docs/VERIFICATION.md#210-api-key-chat)

<details>
<summary><strong>See 2.0.0 live account results and platform limits</strong></summary>

| Surface | What we verified for 2.0.0 |
| --- | --- |
| **ChatGPT plan** | Live sign-in, SSE, follow-ups, temporary isolation, model and reasoning selection, PNG and PDF input, and local cancellation. Server-side cancellation remains unconfirmed. |
| **Website chats** | Authorized history reads worked. Verification blocked native sends for ordinary and temporary chats. Browser controls stopped before a confirmed send. |
| **Dots and Codex** | Live Dot reads and Codex text, image and interruption checks passed. Dot sends need separate per-message authorization. Outgoing Dot attachments and token streaming remain unverified. |
| **Desktop browsers** | Live Firefox pairing. Chromium popup and browser controls tested against local fixtures. No mobile acceptance run. |
| **Platforms** | [Hosted tests passed](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359) on Linux, Windows and macOS 15 (Intel and Apple silicon). Only Linux ran the 11 Chromium tests. Live sign-in and generation were tested on Linux. |

Model access varies by plan and workspace. We tested Free, Plus and Pro variants with fixtures and ran live checks on one account. [Verification record](docs/VERIFICATION.md) · [Plan API limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations) · [GitHub Actions](https://github.com/zombi-dev/ChatGPTWebSDK/actions/workflows/tests.yml)

</details>

## Build and verify

Use the .NET 10 SDK, .NET 8 runtime and targeting pack, Node.js 22+ and PowerShell 7. Run both commands from the repository root.

```powershell
./build.ps1 -BuildRoot artifacts/build
./tools/Publish-Release.ps1 -ValidateOnly
```

The build runs tests before packaging. Find the local NuGet source, archives and checksums in `artifacts/dist/2.1.0/release`. [Build and release checks](docs/RELEASING.md) · [Contributing](CONTRIBUTING.md) · [Report a security issue](SECURITY.md)

## Documentation

[Developer guide](docs/GUIDE.md) · [Sign-in](docs/AUTHENTICATION.md) · [Migration](docs/MIGRATION.md) · [MCP](docs/MCP.md) · [Codex OAuth](docs/OAUTH.md) · [API specification](docs/SPEC.md) · [References](docs/REFERENCES.md)

[Release notes](docs/RELEASE_NOTES.md) · [Changelog](CHANGELOG.md) · [Monitoring](docs/MONITORING.md) · [Capture coverage](docs/HAR_COVERAGE.md) · [Report a bug](https://github.com/zombi-dev/ChatGPTWebSDK/issues/new)

## License

Project code is available under the [MIT license](LICENSE). The core NuGet package includes Apache-2.0 material. See the notices for [OpenAI .NET](third_party/openai-dotnet/LICENSE), [OpenAI OAuth](third_party/openai-oauth/LICENSE) and [MCP](third_party/modelcontextprotocol/LICENSE).

This independent community project is unaffiliated with OpenAI. Use only accounts and tools you are authorized to access.

<details>
<summary><strong>Star history</strong></summary>

<a href="https://www.star-history.com/?repos=zombi-dev%2Fchatgptwebsdk&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=zombi-dev/chatgptwebsdk&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=zombi-dev/chatgptwebsdk&type=date&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=zombi-dev/chatgptwebsdk&type=date&legend=top-left" />
 </picture>
</a>

</details>

[chromium]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/chatgpt-web-sdk-auth-chromium-2.1.0.zip
[xpi]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/chatgpt-web-sdk-auth-firefox-2.1.0.xpi
[firefox]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/chatgpt-web-sdk-auth-firefox-2.1.0.zip
[core]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/ChatGPTWebSdk.2.1.0.nupkg
[native]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/ChatGPTWebSdk.Native.2.1.0.nupkg
[replacement]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/ChatGPTWebSdk.OpenAI.2.1.0.nupkg
[dlls]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/ChatGPTWebSdk-DLLs-2.1.0.zip
[proxy]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/ChatGPTWebSdk-Proxy-2.1.0.zip
[sums]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.1.0/SHA256SUMS.txt

# Notice!
This was designed by zombi.dev and originally made with GPT 6.1 Sol (max), then rewrote by GPT 6.3 Astra (max). This means it is made of a high standard by a smart AI model, and it is personally used, verified, and tested by me (a human), so issues are not expected.
