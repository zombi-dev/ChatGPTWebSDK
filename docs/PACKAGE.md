# ChatGPT Web SDK for C# 2.1

Build a chat client on .NET 8 or later. Choose an explicit backend. The default `ApiOnly` mode requires no browser. Opt into `Hybrid` or `BrowserOnly` for an interactive workflow with locally installed Chrome or Chromium and a matching ChromeDriver.

| Package | Choose it when |
| --- | --- |
| `ChatGPTWebSdk` | You want the standalone C# clients for ChatGPT, Dots, the OpenAI API, Codex or MCP. |
| `ChatGPTWebSdk.Native` | Your application already references OpenAI 2.14.0 and needs additional backends. |
| `ChatGPTWebSdk.OpenAI` | You need the replacement `OpenAI.dll` with compatible client constructors. |

Reference only one OpenAI integration. Both depend on the core package. Keep the core and the integration on the same version.

## Stream with an API key

Supply `OPENAI_API_KEY` and `OPENAI_MODEL` privately. OpenAI Responses is the default.

```csharp
using ChatGPTWebSdk.OpenAI;

using var api = new ApiSession(Environment.GetEnvironmentVariable("OPENAI_API_KEY")!);
var chat = api.OpenChat(Environment.GetEnvironmentVariable("OPENAI_MODEL")!, "voyage");
await foreach (var token in chat.StreamAsync("Suggest a name for a ship."))
    Console.Write(token);
Console.WriteLine();
Console.WriteLine(await chat.SendAsync("Why that name?"));
```

Use `new ApiSession(providerKey, baseUri: ApiEndpoints.Gemini)` or a trusted API root for another Chat Completions provider. For a provider with its own authenticated `IChatClient`, use `ApiChat.FromClient(client, model)`. Each API chat sends its completed local text history with each turn. Provider usage may be billed. See [keys, providers and local models](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/docs/GUIDE.md#chat-with-an-api-key).

## Stream with your ChatGPT plan

```csharp
using ChatGPTWebSdk.Plan;

var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "MyApp", "sdk-plan-registration.json");
using var plan = await ChatGptPlan.SignInAsync("MyApp", file);
var chat = plan.Chat("support", userId: "alice");
await foreach (var delta in chat.StreamAsync("Give me a short greeting."))
    Console.Write(delta);
```

For eligible accounts your browser handles consent and subsequent requests use your [ChatGPT plan](https://chatgpt.com/settings/usage). The SDK sends messages automatically. A plan thread keeps its text history in the SDK and never creates a chat in the website sidebar. Use `temporary: true` for a separate memory-only thread. Already using a `WebSession`? Call `web.PlanChat(plan, "support")` to use its application scope and store. See [extension pairing, attachments and limits](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/docs/BROWSER.md#stream-with-your-signed-in-browser).

## Low-level platform request

Set `OPENAI_API_KEY` and `OPENAI_MODEL` through your application's secret manager and configuration. This example uses the paid platform API.

```csharp
using ChatGPTWebSdk.OpenAI;

using var api = new ApiSession(Environment.GetEnvironmentVariable("OPENAI_API_KEY")!);
var turn = new ApiTurn(Environment.GetEnvironmentVariable("OPENAI_MODEL")!, "Hello");
await foreach (var change in api.StreamAsync(turn))
{
    if (change.Kind == ResponseEventKind.Text) Console.Write(change.Delta);
    if (change.IsTerminal && change.Kind != ResponseEventKind.Completed)
        throw new InvalidOperationException($"Response ended with {change.Kind}.");
}
```

## Other backends

- `WebSession.Interactive()` opens an isolated browser on first use. `WebSession.Connect(export, WebExecutionMode.Hybrid)` keeps native reads and supports interactive verification. See [browser setup and limitations](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/docs/BROWSER.md).
- `WebSession.Connect(export, userId)` uses an authorized ChatGPT session. Call `GetModelsAsync` before selecting a model. ChatGPT web routes are unofficial and can require additional verification. The SDK reports those requirements.
- `web.Dots.OpenAsync(link)` opens a verified room. Check `HasSendAuthorization` before attempting a message. History, live notifications, recent changes and tool calls have separate APIs.
- `await CodexClient.StartAsync()` uses the installed Codex CLI and its existing sign-in. Goal controls and some usage reports depend on the installed app-server version.

Store all credentials outside source control. Never log private events or raw responses. This community project is independent of OpenAI.

[Examples and migration](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/docs/MIGRATION.md) · [Backend guide](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/docs/GUIDE.md) · [Security](https://github.com/zombi-dev/ChatGPTWebSDK/blob/main/SECURITY.md)
