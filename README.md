<p align="center">
  <img src="docs/images/banner.png" width="100%" alt="ChatGPT Web SDK for C#">
</p>

<p align="center">
  <a href="#install"><strong>Install</strong></a> &nbsp;·&nbsp;
  <a href="#quickstart"><strong>Quickstart</strong></a> &nbsp;·&nbsp;
  <a href="docs/GUIDE.md">Developer guide</a> &nbsp;·&nbsp;
  <a href="docs/MIGRATION.md">Migrate from 1.x</a> &nbsp;·&nbsp;
  <a href="https://github.com/zombi-dev/ChatGPTWebSDK/releases">Releases</a>
</p>

<p align="center">
  <a href="https://github.com/zombi-dev/ChatGPTWebSDK/releases/latest"><img alt="Latest published release" src="https://img.shields.io/github/v/release/zombi-dev/ChatGPTWebSDK?label=release&amp;color=15766a"></a>
  <a href="#install"><img alt=".NET 8 or later" src="https://img.shields.io/badge/.NET-8%2B-6044b5"></a>
  <a href="docs/NATIVE_SDK.md"><img alt="OpenAI .NET compatibility target 2.14.0" src="https://img.shields.io/badge/OpenAI_.NET-2.14.0-234a66"></a>
  <a href="https://github.com/zombi-dev/ChatGPTWebSDK/releases"><img alt="GitHub release asset downloads" src="https://img.shields.io/github/downloads/zombi-dev/ChatGPTWebSDK/total?color=3677aa"></a>
  <a href="#license"><img alt="Project license MIT" src="https://img.shields.io/badge/code-MIT-167566"></a>
</p>

**ChatGPT Web SDK for C#** streams replies, handles images and PDFs, and keeps each user’s chats separate. Connect an eligible ChatGPT plan, work with Codex, or keep using the official OpenAI .NET library.

> [!IMPORTANT]
> **Where are my chats?** After browser sign-in, the SDK streams replies using your plan. Your app keeps the history. These threads stay out of the ChatGPT sidebar. [Automated website sends remain unverified.](#verified-support)

<p align="center">
  <a href="docs/images/threads.png"><picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/images/threads.png">
    <img src="docs/images/threads.gif" width="820" alt="A regular chat names a ship Aurora. A temporary chat names it Vega. The regular chat remembers Aurora.">
  </picture></a>
</p>

<p align="center"><strong>One thread name, two histories.</strong> Live <a href="examples/PlanThreads/Program.cs">C# demo</a> with sample prompts. The first thread remembers Aurora.<br><a href="docs/images/threads.png">Still image</a> &nbsp;·&nbsp; <a href="#run-the-demo">Run it yourself</a> &nbsp;·&nbsp; <a href="docs/VERIFICATION.md">How we tested</a></p>

## Install

Download [v2.0.0](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v2.0.0) or [build from source](#build-and-verify). All three NuGet packages are available from GitHub Releases.

### 1. Choose how to sign in

Your **default browser** works without an extension. Install **ChatGPT Web SDK Auth** to choose a different signed-in profile.

| Extension | Installation |
| --- | --- |
| [Chromium ZIP][chromium] | Extract and [load unpacked](docs/AUTHENTICATION.md#install-in-chromium-browsers) in Chrome, Edge or Chromium. |
| [Firefox XPI][xpi] · [ZIP][firefox] | [Load a temporary add-on](docs/AUTHENTICATION.md#install-in-firefox). The unsigned build lasts until Firefox restarts. |

<p align="center">
  <a href="docs/images/extension-light.png"><img src="docs/images/extension-light.png" width="290" alt="ChatGPT Web SDK Auth in light mode with an empty pairing field"></a>
  &nbsp;
  <a href="docs/images/extension-dark.png"><img src="docs/images/extension-dark.png" width="290" alt="ChatGPT Web SDK Auth in dark mode with Continue with ChatGPT"></a>
</p>

<p align="center"><em>The packaged Chromium extension, captured in a clean browser profile.</em></p>

<details>
<summary><strong>Pair the extension with a local app</strong></summary>

1. From the source checkout, run `dotnet run --project examples/Native -- --plan-extension` in a private terminal.
2. Enter the single-use code from the terminal into the extension on the same computer.
3. Select **Continue with ChatGPT**, check the app name and permissions, and choose your account. The example sends three synthetic turns.

Pairing needs no clipboard export. The separate **Advanced** action copies sensitive website credentials. Keep all codes and credentials private. [Authentication guide](docs/AUTHENTICATION.md)

</details>

### 2. Get the library

Start with the **core package**. Add at most one OpenAI integration. Put the `.nupkg` files in the same folder.

| NuGet download | Purpose |
| --- | --- |
| [**ChatGPTWebSdk**][core] | Use plan chat, website reads, Dots, Codex, MCP or the platform API. |
| [ChatGPTWebSdk.<wbr>Native][native] | Keep the [official OpenAI .NET library](docs/NATIVE_SDK.md) in your app. |
| [ChatGPTWebSdk.<wbr>OpenAI][replacement] | Replace `OpenAI.dll` in a 2.14.0 app. Remove the original package first. |

Prefer binaries? Download the [DLLs and QuickStart][dlls] or the [.NET 10 HTTP proxy][proxy]. Check files against [SHA256SUMS.txt][sums].

## Quickstart

Use the .NET 8 SDK or later. Replace the path below with the folder containing the downloaded packages. This setup adds a source only to the new project and keeps nuget.org enabled for dependencies.

```sh
dotnet new console -n MyChat
cd MyChat
dotnet new nugetconfig
dotnet nuget add source "/path/to/packages" -n WebSdk --configfile nuget.config
dotnet add package ChatGPTWebSdk --version 2.0.0
```

Replace `Program.cs` with this example, then run `dotnet run`. Approve access in your browser. These two messages count toward your [ChatGPT plan usage](https://chatgpt.com/settings/usage).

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

<details>
<summary><strong>Select a model, attach a PDF and isolate a temporary turn</strong></summary>

Add this after the quickstart with a sample `report.pdf` in the working directory.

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

<details>
<summary><strong>Stream with a separate OpenAI platform API key</strong></summary>

This standalone example uses platform billing. Set both environment variables privately.

```csharp
using ChatGPTWebSdk.OpenAI;

using var api = new ApiSession(Environment.GetEnvironmentVariable("OPENAI_API_KEY")!);
var turn = new ApiTurn(Environment.GetEnvironmentVariable("OPENAI_MODEL")!, "Hello");
await foreach (var item in api.StreamAsync(turn))
{
    if (item.Kind == ResponseEventKind.Text) Console.Write(item.Delta);
    if (item.IsTerminal && item.Kind != ResponseEventKind.Completed)
        throw new InvalidOperationException($"Response ended with {item.Kind}.");
}
```

[Responses, WebSockets and function calls](docs/GUIDE.md#send-a-platform-request) · [REST catalog](docs/official-operations.md)

</details>

### Run the demo

From a source checkout, run the three-turn example shown above. It uses your ChatGPT plan and prints the actual replies. Omit `--live` for usage instructions without signing in.

```sh
dotnet run --project examples/PlanThreads -- --live
```

[More runnable examples](examples/Native/Program.cs) include an offline `--check` and read-only `--codex-check`, `--discover` and `--dot` options.

## What you can build

| Conversations | Integrations |
| :--- | :--- |
| **[Multi-user chat](docs/GUIDE.md#keep-a-chatgpt-conversation-per-user)**<br>Keep one thread per user. Save text history in a private store or use isolated temporary chats. | **[Codex work sessions](docs/GUIDE.md#codex-threads-and-goals)**<br>Start or resume CLI threads, follow turn events, inspect goals and interrupt work. |
| **[Dots](docs/GUIDE.md#dots)**<br>Discover rooms, page through messages, follow edits and read topics even when the activity header is absent. | **[MCP tools](docs/MCP.md)**<br>Connect over stdio or HTTP. Scope tools to a chat or message and approve calls before they run. |
| **[ChatGPT history](docs/GUIDE.md#open-a-chat-code)**<br>Open an authorized chat ID, read a shared snapshot or inspect a project conversation. | **[Platform integrations](docs/NATIVE_SDK.md)**<br>Keep upstream OpenAI clients, stream Responses over SSE or WebSocket, and review function calls. |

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

These modes control **website sessions**. For plan generation, use `plan.Chat()` directly or opt into `web.PlanChat(plan, "voyage")` on an existing session in the first three modes. Plan access uses the [public Responses API](https://developers.openai.com/siwc/token-sharing-open-source/models-and-inference) and does not import website history.

| Mode | How it reaches the website |
| --- | --- |
| **`ApiOnly`** (default) | Native HTTP and SSE. No browser opens. The SDK reports required verification before sending. |
| **`Hybrid`** | Starts natively. If verification is required before sending, the SDK can open a visible browser for the turn. |
| **`BrowserOnly`** | Uses the composer in a visible, isolated browser. Sign in interactively to read page updates. |
| `ExternalApi` | Native HTTP with authorization supplied by your application. Kept for 1.x integrations. |

Hybrid and BrowserOnly need local Chrome or Chromium and a matching ChromeDriver. The SDK never disguises automation or bypasses verification. [Browser setup](docs/BROWSER.md) · [Proxy configuration](docs/BROWSER.md#openai-compatibility-and-proxy) · [Recovery](docs/BROWSER.md#limits-and-recovery)

## Verified support

| Surface | What we verified for 2.0.0 |
| --- | --- |
| **ChatGPT plan** | Live sign-in, SSE, follow-ups, temporary isolation, model and reasoning selection, PNG and PDF input, and local cancellation. Server-side cancellation remains unconfirmed. |
| **Website chats** | Authorized history reads worked. Verification blocked native sends for ordinary and temporary chats. Browser controls stopped before a confirmed send. |
| **Dots and Codex** | Live Dot reads and Codex text, image and interruption checks passed. Dot sends need separate per-message authorization. Outgoing Dot attachments and token streaming remain unverified. |
| **Desktop browsers** | Live Firefox pairing. Chromium popup and browser controls tested against local fixtures. No mobile acceptance run. |
| **Platforms** | [Hosted tests passed](https://github.com/zombi-dev/ChatGPTWebSDK/actions/runs/51070420359) on Linux, Windows and macOS 15 (Intel and Apple silicon). Only Linux ran the 11 Chromium tests. Live sign-in and generation were tested on Linux. |

Model access varies by plan and workspace. We tested Free, Plus and Pro variants with fixtures and ran live checks on one account. [Verification record](docs/VERIFICATION.md) · [Plan API limits](https://developers.openai.com/siwc/token-sharing-open-source/preview-limitations) · [GitHub Actions](https://github.com/zombi-dev/ChatGPTWebSDK/actions/workflows/tests.yml)

## Build and verify

Use the .NET 10 SDK, .NET 8 runtime and targeting pack, Node.js 22+ and PowerShell 7. Run both commands from the repository root.

```powershell
./build.ps1 -BuildRoot artifacts/build
./tools/Publish-Release.ps1 -ValidateOnly
```

The build runs tests before packaging. Find the local NuGet source, archives and checksums in `artifacts/dist/2.0.0/release`. [Build and release checks](docs/RELEASING.md) · [Contributing](CONTRIBUTING.md) · [Report a security issue](SECURITY.md)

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

[chromium]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/chatgpt-web-sdk-auth-chromium-2.0.0.zip
[xpi]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/chatgpt-web-sdk-auth-firefox-2.0.0.xpi
[firefox]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/chatgpt-web-sdk-auth-firefox-2.0.0.zip
[core]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk.2.0.0.nupkg
[native]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk.Native.2.0.0.nupkg
[replacement]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk.OpenAI.2.0.0.nupkg
[dlls]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk-DLLs-2.0.0.zip
[proxy]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk-Proxy-2.0.0.zip
[sums]: https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/SHA256SUMS.txt

# Notice!
This was designed by zombi.dev and originally made with GPT 6.1 Sol (max), then rewrote by GPT 6.3 Astra (max). This means it is made of a high standard by a smart AI model, and it is personally used, verified, and tested by me (a human), so issues are not expected.
