# Archive notice
I am currently dealing with much bigger tasks so I don't have enough time to do this right now. I will get back to working on this sometime in the future. **(forks are welcome)**

# Notice!
This was designed by zombi.dev and made with GPT 6.1 Sol (max). This means it is made of a high standard by a smart AI model, and it is personally used, verified, and tested by me (a human), so issues are not expected.

# ChatGPT Web SDK for C#

## 1. Download the authentication extension

**Optional for plan sign-in, ChatGPT web and Dots.** Choose [Chromium ZIP](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/chatgpt-web-sdk-auth-chromium-2.0.0.zip), [Firefox XPI](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/chatgpt-web-sdk-auth-firefox-2.0.0.xpi) or [Firefox ZIP](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/chatgpt-web-sdk-auth-firefox-2.0.0.zip) from the 2.0 release. See [installation and private storage](docs/AUTHENTICATION.md). The Firefox package is unsigned.

Choose **Continue with ChatGPT** to pair a local app with your signed-in browser. You can also use the system browser without the extension. Only **Advanced → Copy web credentials** exports a sensitive web session. Keep that export in a secret manager.

## 2. Download the library

Get the [2.0 DLL archive with QuickStart](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk-DLLs-2.0.0.zip) or choose packages for .NET 8 and later. Tagged download links become available when the release is published. Check [published versions](https://github.com/zombi-dev/ChatGPTWebSDK/releases) or [build locally](#build-and-verify).

| Package | Use it for |
| --- | --- |
| [ChatGPTWebSdk](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk.2.0.0.nupkg) | Core clients, Dots, Codex, HTTP, SSE, WebSocket and MCP |
| [ChatGPTWebSdk.Native](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk.Native.2.0.0.nupkg) | Core plus the unmodified [official .NET SDK](docs/NATIVE_SDK.md) |
| [ChatGPTWebSdk.OpenAI](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk.OpenAI.2.0.0.nupkg) | Core plus replacement `OpenAI.dll` for compatible 2.14.0 clients |

Download the core package and at most one integration. Place them in the same local NuGet source. Keep nuget.org enabled for dependencies. Verify downloads using [SHA256SUMS.txt](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/SHA256SUMS.txt).

## 3. Quick start

```sh
dotnet new console -n MyChat -f net8.0
cd MyChat
dotnet nuget add source "/absolute/path/to/packages" --name ChatGPTWebSdk-local
dotnet add package ChatGPTWebSdk --version 2.0.0
```

For eligible ChatGPT plans, run the first example and approve access in your browser. Requests count against your [plan usage](https://chatgpt.com/settings/usage). For website chats, configure `CHATGPT_WEB_AUTH` privately. The separate platform example uses `OPENAI_API_KEY` and `OPENAI_MODEL`.

## 4. Example code

### Stream with your ChatGPT plan

```csharp
using ChatGPTWebSdk.Plan;

var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "MyApp", "sdk-plan-registration.json");
using var plan = await ChatGptPlan.SignInAsync("MyApp", file);
var chat = plan.Chat("support", userId: "alice");
await foreach (var delta in chat.StreamAsync("Give me a short greeting."))
    Console.Write(delta);
```

Your browser handles consent. The SDK sends messages automatically. A plan thread keeps its text history in the SDK and never creates a chat in the website sidebar. Use `temporary: true` for a separate memory-only thread. Already using a `WebSession`? Call `web.PlanChat(plan, "support")` to use its application scope and store. See [extension pairing, attachments and limits](docs/BROWSER.md#stream-with-your-signed-in-browser).

### ChatGPT web

```csharp
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;

var export = Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH")
    ?? throw new InvalidOperationException("Configure CHATGPT_WEB_AUTH privately.");
await using var web = WebSession.Connect(export, userId: "alice");
var models = await web.GetModelsAsync();
var model = models.FirstOrDefault(m => m.IsDefault) ?? models.First();
var chat = web.Chat("support");
try
{
    var answer = await chat.SendAsync("Give me a short greeting.", model);
    Console.WriteLine(answer.Text);
}
catch (WebChallengeException)
{
    Console.Error.WriteLine("ChatGPT requires additional verification.");
}
```

The next `chat.SendAsync` appends to the same conversation. Pass a `FileConversationStore` to persist a binding across restarts. Web endpoints are unofficial. The default `ApiOnly` mode reports verification requirements without starting a browser. The SDK never solves a challenge or retries an uncertain write.

### OpenAI platform with streaming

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

Run `dotnet run --project examples/Native -- --check` in a source checkout for a credential-free check. [The runnable example](examples/Native/Program.cs) also has read-only `--codex-check`, `--discover` and `--dot` options. `--plan` and `--plan-extension` check streaming and follow-ups with three synthetic turns on your plan. `--api` and `--web` submit live requests to their respective services.

## What changed in 2.0

**Choose your execution mode.** `ApiOnly` uses native C# networking by default. `WebSession.Connect(export, WebExecutionMode.Hybrid)` keeps native reads and allows interactive turns. `WebSession.Interactive()` selects `BrowserOnly` and prompts for sign-in on first use. Both interactive modes use a visible local Chromium browser and matching ChromeDriver. See [setup and examples](docs/BROWSER.md).

**Live testing** confirmed plan sign-in in Firefox, automatic streaming, isolated threads, follow-ups, image and PDF input, reasoning selection and local cancellation. Codex generation and private web history reads also worked. The website required additional verification for automated sends. See [test coverage and limitations](docs/VERIFICATION.md).

The SDK uses managed HTTP, SSE, WebSockets and explicit stdio clients. Start with the [migration guide](docs/MIGRATION.md) for changes to authentication, package references, state and model selection.

| Task | Where to start |
| --- | --- |
| ChatGPT plan sign-in | `ChatGptPlan.SignInAsync`, `SignInWithExtensionAsync` and [local threads](docs/BROWSER.md#stream-with-your-signed-in-browser) |
| ChatGPT threads, share links and chat IDs | `web.Chat`, `web.OpenAsync`, `web.ReadShareAsync` and [chat codes](docs/GUIDE.md#open-a-chat-code) |
| Redesigned ChatGPT chats | [Merged model picker, recent messages, stars and stream handoffs](docs/GUIDE.md#use-the-merged-chat-picker) |
| Projects, temporary chats and attachments | [Conversation and file examples](docs/GUIDE.md#keep-a-chatgpt-conversation-per-user) |
| Dots | [Open a verified room](docs/GUIDE.md#dots), page through history, watch changes, download attachments and query activity |
| Codex threads, Goal Mode, MCP and CLI events | [Codex app-server](docs/GUIDE.md#codex-threads-and-goals) or [OAuth HTTP](docs/OAUTH.md) |
| Tool calls | [Direct MCP, remote MCP and approvals](docs/MCP.md) and [reviewed function results](docs/GUIDE.md#review-a-function-request) |
| Free, Plus and Pro variants | [Account discovery and usage](docs/GUIDE.md#account-capabilities-and-diagnostics) with unknown values preserved |
| Platform requests | [Typed Responses examples](docs/GUIDE.md#send-a-platform-request), [353 REST operations](docs/official-operations.md) and [specification version](docs/SPEC.md) |

**Availability matters.** A Dot send needs an authorized per-message provider. Dot notifications and polling expose activity and message changes. Token-by-token Dot generation, outgoing Dot attachments, picker submissions and room settings changes remain unverified. Usage estimates are opt-in. See [coverage and live test boundaries](docs/VERIFICATION.md) and the [capture matrix](docs/HAR_COVERAGE.md).

## OpenAI-compatible applications

Use [the official SDK integration](docs/NATIVE_SDK.md) to keep the upstream package. Alternatively reference `ChatGPTWebSdk.OpenAI` and remove the upstream `OpenAI` package. With the replacement assembly, initialize the web runtime explicitly.

```csharp
using OpenAI;

using var runtime = ChatGPTWeb.Initialize(Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH")!);
var client = runtime.CreateClient(threadId: "support");
await using var session = runtime.Session();
var model = (await session.GetModelsAsync()).First();
var reply = await client.GetChatClient(model.Id).CompleteChatAsync("Hello");
Console.WriteLine(reply.Value.Content[0].Text);
```

The compatibility assembly preserves the OpenAI 2.14.0 API surface. Only operations with a verified web mapping can run against ChatGPT. Unsupported operations return an explicit error. The [platform catalog](docs/SPEC.md) is separate from the web mappings.

## Optional HTTP proxy

Download the [proxy ZIP](https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v2.0.0/ChatGPTWebSdk-Proxy-2.0.0.zip) or run from source with .NET 10. Store a private copy of [the example configuration](examples/proxy-config.example.json) outside the checkout. Set `CHATGPT_WEB_CONFIG` to its path. See [private HAR import](docs/HAR_GUIDE.md) for local migration.

```sh
dotnet run --project src/ChatGPTWebSdk.Proxy --no-launch-profile
```

The proxy defaults to `http://127.0.0.1:5088/v1/`. Authenticate with the generated proxy key. Each key binds an account and application user. `X-ChatGPT-Thread-Id` selects a local thread. Separate accounts require separate credentials. Keep this endpoint private and use TLS for remote access.

## Build and verify

Use the .NET 10 SDK, .NET 8 runtime and targeting pack, Node.js and PowerShell 7. Release builds run tests before packaging and include the example checks.

```powershell
./build.ps1 -BuildRoot artifacts/build
./tools/Publish-Release.ps1 -ValidateOnly
```

Find packages, extensions, DLLs, the proxy and checksums in `artifacts/dist/2.0.0/release`. See [release notes](docs/RELEASE_NOTES.md), [changelog](CHANGELOG.md), [CI and publishing](docs/RELEASING.md), [daily monitoring](docs/MONITORING.md), [security](SECURITY.md), [contributing](CONTRIBUTING.md) and [references](docs/REFERENCES.md).

This community project is independent of OpenAI. Use accounts and tools you are authorized to access. Respect service controls and rate limits.

## Star History

<a href="https://www.star-history.com/?repos=zombi-dev%2Fchatgptwebsdk&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=zombi-dev/chatgptwebsdk&type=date&theme=dark&legend=top-left" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=zombi-dev/chatgptwebsdk&type=date&legend=top-left" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=zombi-dev/chatgptwebsdk&type=date&legend=top-left" />
 </picture>
</a>
