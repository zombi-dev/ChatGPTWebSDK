# Choosing a ChatGPT web mode in 2.0

`ApiOnly` is the default. Choose a mode once for each client. A mode never switches to the paid OpenAI platform or Codex. All three use the same conversation store, thread keys and cancellation tokens.

| Mode | Login | What happens when you send |
| --- | --- | --- |
| `ApiOnly` or `APIOnly` | Existing authorized web credentials | Managed .NET HTTP and server-sent events. No browser starts. Verification requirements surface as a typed error. |
| `Hybrid` | Native credentials and, when needed, interactive sign-in | Starts natively. An explicit verification requirement before submission can hand the entire turn to the visible ChatGPT composer. Confirm the same account and workspace in the window. Reads continue to use the native client. |
| `BrowserOnly` | Interactive sign-in in an isolated browser | Uses the visible ChatGPT interface. Selected reads run in the page using the website's existing same-origin session. No native web credentials are requested. |
| `ExternalApi` | Caller-managed authorization | Legacy native option. Retains the 1.x value and explicit provider hooks. |

Do not use a browser mode where the service or your organization prohibits automated access. A website may require verification or decline an automated session. The SDK waits for the user. It does not solve challenges, disguise automation, copy cookies, extract verification answers, or try a different browser automatically.

## Run a temporary chat

Install a current [Chrome or Chromium and matching ChromeDriver](https://developer.chrome.com/docs/chromedriver/downloads/version-selection). Put the driver on your trusted `PATH` or set `BrowserOptions.DriverPath`. Use an absolute `ExecutablePath` if automatic browser detection fails. The driver uses local loopback and a disposable profile. Use a workstation with a display, a private user account and no untrusted local processes. The client closes its own session on disposal. The SDK ships neither executable. Native mode has no browser prerequisites.

```csharp
using ChatGPTWebSdk.Browser;
using ChatGPTWebSdk.Conversations;

using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
var ct = timeout.Token;
await using var web = WebSession.Interactive(new BrowserOptions
{
    StageChanged = stage => Console.WriteLine(stage),
    Timeout = TimeSpan.FromMinutes(10),
    ResponseTimeout = TimeSpan.FromMinutes(5)
});

await web.SignInAsync(ct);
var chat = web.Chat("demo", new() { TemporaryChat = true });
await foreach (var item in chat.StreamAsync("Reply with the word orange.", ct))
{
    if (item.Response is { } final) Console.WriteLine(final.Text);
}
var next = await chat.SendAsync("Which word did you just use?", ct);
Console.WriteLine(next.Text);
```

Click through ordinary sign-in and verification yourself. The SDK needs a signed-in profile and composer on the expected origin. `auto` keeps the current browser choice. For a specific model use a `ModelInfo` and a supported `ReasoningEffort`. The selection must be observable on the page or the SDK refuses to send. If the selector or its text differs, choose the setting yourself and omit explicit controls. This does not certify a particular model. Browser-only model and Dot reads can be denied when the site requires additional authorization.

Browser streaming uses visible text snapshots. Check `Update.IsTextReplacement` before appending a delta or render `Update.Text` as the current snapshot. Markdown formatting can differ from native SSE. A rendered answer needs its own message ID, a completion control and stable text. The SDK does not infer completion from idle time alone.

## Use native reads with an interactive turn

```csharp
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Web;

var auth = Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH")
    ?? throw new InvalidOperationException("Configure a private web credential.");
await using var web = WebSession.Connect(auth, WebExecutionMode.Hybrid);
var chat = web.Chat("project-notes");
var result = await chat.SendAsync("Summarize the next steps in two sentences.");
Console.WriteLine(result.Text);
```

Once a conversation has submitted a browser turn, follow-ups remain browser-managed. An explicit `WebInputMessage.WithBrowserFile("Describe the image", path)` with `chat.SendAsync(message, WebConversation.Automatic)` selects a browser turn directly in Hybrid. The file picker expects one local file and a text prompt. The SDK never accepts a local path through a proxy request or persists the path in history. Uploads occur through the site and may finish even if a later step is cancelled. Check the visible draft.

## Confirm a turn you submitted yourself

If ordinary verification cannot complete in WebDriver, use a regular signed-in browser yourself. This optional Hybrid method does not control that browser. Open a new regular chat, send the exact text, wait for the answer and use the private `/c/…` link. No public share is needed.

```csharp
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Web;

var auth = Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH")
    ?? throw new InvalidOperationException("Configure a private web credential.");
await using var web = WebSession.Connect(auth, WebExecutionMode.Hybrid);
var chat = web.Chat("manual");
var code = Console.ReadLine() ?? throw new InvalidOperationException();
var reply = await chat.ConfirmBrowserTurnAsync(code, "Reply with only the word orange.");
Console.WriteLine(reply.Text);
```

This reads the current branch with the authorized native session. It checks the conversation identity, previous history, exact appended input and completed final answer. Optional expected model and effort must match the returned metadata. Use the same thread and chat code for the next manually sent turn. It cannot import a pending SDK send, entire preexisting history, a public share, a tool loop, project or temporary chat. Use `OpenAsync` to link existing history. Confirmation verifies what is in history and cannot prove when a user sent it. It performs no send, polling or live streaming.

## OpenAI compatibility and proxy

The same settings work in either OpenAI integration. For the replacement package import `OpenAI`. For `ChatGPTWebSdk.Native` import `ChatGPTWebSdk.Native`. Use only one integration in a process.

```csharp
using OpenAI;

await using var runtime = ChatGPTWeb.InitializeBrowser(temporaryChat: true);
await runtime.WarmUpAsync();
var client = runtime.CreateClient(threadId: "example").GetChatClient("auto");
var result = await client.CompleteChatAsync("Reply with OK.");
Console.WriteLine(result.Value.Content[0].Text);
```

Use `ChatGPTWebRuntimeOptions.Mode = ChatGPTWebMode.Hybrid` and set `Credentials` for Hybrid. `WarmUpAsync` explicitly starts the browser in interactive modes. Without warmup, initialization is lazy. Keep proxy clients and client-side HTTP retries disabled for writes.

The proxy accepts `CHATGPT_WEB_MODE` in environment configuration or `mode` in the JSON file. Interactive modes require one trusted client and one account. Keep the proxy on loopback. It opens the window on the proxy machine. A minimal BrowserOnly configuration follows. Replace the example key with a random private key.

```json
{
  "mode": "browserOnly",
  "browser": { "driverPath": "chromedriver", "timeout": "00:10:00" },
  "accounts": [{ "id": "personal" }],
  "clients": [{ "apiKey": "REPLACE_WITH_A_RANDOM_SECRET", "accountId": "personal", "userId": "owner" }]
}
```

## Limits and recovery

- Native SSE, project management, merged picker tiers, edit and regenerate, standalone file operations and authorized Dot message/event operations have distinct protocol mappings. BrowserOnly supports ordinary text appends, local file input, UI streaming, visible model and effort selection and a restricted set of same-origin reads. It refuses unsupported writes and raw captured requests. Browser temporary chat needs an unambiguous indicator. Its local handle works only in the current tab and cannot resume via the native history endpoint.
- Hybrid keeps native Dot authorization and MCP settings. The interactive path never authorizes Dot writes. UI-based MCP requires explicit `BrowserOptions.AllowVisibleMcp = true`. This makes the textual tool manifest, calls and results visible in the website conversation. Rendered formatting can change, so use explicit tool approvals. Do not infer that a tool ran from a displayed command.
- One browser workspace serializes page operations. Dispose stream enumerators when stopping. During a send, cancellation requests Stop only when it can match the submitted user message. `StopUnconfirmed` means the service may continue. After uncertain submission use `ReconcileAsync` against authorized history. Avoid sending a second copy. If no remote ID was observed, verify the conversation in the website before taking any recovery action.
- `BrowserInteractionException.Stage` and `BrowserOptions.StageChanged` identify setup, sign-in, account confirmation, verification, selection, submission and streaming. Callbacks run inline. Keep them short. Neither prompts nor credentials are emitted by the progress API. If verification loops, cancel the operation or let the configured interaction timeout expire. Do not retry verification in a loop.
- `WebChallengeException.Stage == WebChallengeStage.Requirements` identifies the service's pre-submission checks. A current model catalog does not guarantee permission to generate. HTTP 401 calls for a new login, 403 requires checking access and HTTP 429 requires waiting for the service's retry interval. An unknown requirement format is reported separately. See [live verification](VERIFICATION.md) for the tested boundary.
