# Authentication and session handling

| Backend | How to sign in |
| --- | --- |
| ChatGPT plan | Use `ChatGptPlan.SignInAsync` in your system browser or `SignInWithExtensionAsync` in your chosen browser profile. Both require explicit approval for [plan usage](https://chatgpt.com/settings/usage). |
| API key | Give `ApiSession` a key or credential callback. OpenAI is the default. For [other providers](GUIDE.md#choose-a-provider), use a separate session with a trusted root and the corresponding provider key. |
| Codex threads and goals | Sign in with the installed Codex CLI before starting `CodexClient`. The app-server manages that login. |
| Codex OAuth HTTP | Use an explicit session provider following the [OAuth guide](OAUTH.md). |
| ChatGPT and Dots | Use your own authorized session through `WebSession.Connect` or `IWebCredentialProvider`. An additional verification or per-message authorization requirement can still apply. |

Imported sessions use the SDK’s HTTP identity. Browser user-agent and client hint fields in older exports are ignored for requests. The default web mode uses native HTTP. Interactive website modes and explicit plan sign-in open a browser. Keep private material out of chat, issue reports, command-line arguments, diagnostic output and repositories. If an export was exposed, revoke the affected session and sign in again before generating a replacement.

## Connect a local app

The extension opens a popup. For approved plan access, run `dotnet run --project examples/Native -- --plan-extension` on the same machine, enter the single-use code shown in your private terminal and select **Continue with ChatGPT**. Verify the application's name and requested permissions. Authorization finishes at a loopback callback. Wait for the local app to confirm success. The example will send three synthetic turns using the selected plan. No clipboard export is needed.

Use `--plan` for the same example in the system browser without the extension. [See the C# example and storage details](BROWSER.md#stream-with-your-signed-in-browser). Keep the registration file private. It contains identifiers and a digest of the account binding. Access and refresh tokens stay in memory.

## Install in Chromium browsers

1. Download and extract `chatgpt-web-sdk-auth-chromium-VERSION.zip` from [GitHub Releases](https://github.com/zombi-dev/ChatGPTWebSDK/releases).
2. Open your browser's extensions page, enable Developer mode, select **Load unpacked**, and choose the extracted directory containing `manifest.json`. Examples: `chrome://extensions`, `edge://extensions`, `brave://extensions`, and `vivaldi://extensions`.
3. Pin **ChatGPT Web SDK Auth** to the toolbar if necessary.
4. Open the extension and choose the appropriate action below.

The manifest requires a compatible Chromium extension API equivalent to Chrome 119 or later. Browser policies or vendor restrictions can disable unpacked extensions. The release is an unpacked extension ZIP, not a Chrome Web Store installation.

## Install in Firefox

1. Download `chatgpt-web-sdk-auth-firefox-VERSION.xpi` or extract the Firefox ZIP.
2. In Firefox 140 or later, open `about:debugging#/runtime/this-firefox` and select **Load Temporary Add-on**.
3. Choose the XPI, or the extracted `manifest.json`.
4. Select **ChatGPT Web SDK Auth** in the extensions menu or toolbar.

The packaged XPI is unsigned. A temporary installation lasts until Firefox restarts. Permanent installation in normal Firefox requires Mozilla signing. This repository does not upload your extension or credentials to an add-on store. The manifest also declares Firefox for Android 142 as its minimum for the data-consent field, but live acceptance was performed on desktop Firefox. Installation and browser API restrictions on mobile vary.


## Use a private export

Only for website or Dot access, open your own signed-in ChatGPT tab, click the extension, expand **Advanced · Web session export** and choose **Copy web credentials**. Wait for a successful copy before storing the result. A plan login cannot substitute for this session.

```csharp
using ChatGPTWebSdk.Conversations;

var export = Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH")
    ?? throw new InvalidOperationException("Missing web session.");
await using var web = WebSession.Connect(export, "alice");
var available = await web.GetModelsAsync();
```

The optional extension uses the signed-in session and copies a `cgweb1.` string to your clipboard. Base64url encoding provides no secrecy. It can contain a bearer token, HttpOnly cookies and account metadata. Clear clipboard history and any clipboard sync copies. Store the export in an OS secret manager. Only import a HAR you own and trust. See [capture handling](HAR_GUIDE.md).

An application can supply `WebCredentials` and `StaticWebCredentialProvider` instead. Use `IWebCredentialProvider` for rotation across accounts. Keep account scopes stable. When the available cookie session cannot refresh an expired token, obtain a new sign-in from the user. Avoid logging full exception bodies, exporting private state to support services or sharing a credential store across tenants.

## Service verification

`ApiOnly` uses managed HTTP by default. `ExternalApi` retains application-provided authorization hooks. `WarmUpAsync` checks the model catalog in ApiOnly. Successful discovery does not preauthorize a future turn. Inspect `WebChallengeException.Stage` and `RequiredChallenges`. An HTTP 401, a service verification requirement and a rate limit have different recovery paths.

`BrowserOnly` uses a new visible session. No private export or extension is required. `Hybrid` uses web credentials for native calls and asks you to sign in and confirm the matching account when switching to the browser. Complete verification yourself in the browser. The SDK does not collect challenge answers or retry an uncertain write. If an automated session is refused, `ConfirmBrowserTurnAsync` can read back a turn submitted by the user in an ordinary browser. See [execution modes](BROWSER.md).

A Dot write requires separate authorization through `DotOptions.AuthorizeMessage`. A browser login does not grant that permission. See the [backend guide](GUIDE.md).
