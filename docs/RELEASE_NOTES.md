# v2.1.0

Bring a provider key to a C# chat. Open a thread, stream a reply and ask a follow-up without managing a list of messages. OpenAI is the default. You can also use a compatible service, a local model server or a provider's own .NET client. [Try the example](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.1.0/docs/GUIDE.md#chat-with-an-api-key).

## API keys and providers

- `ApiSession.OpenChat` uses Responses for OpenAI and Chat Completions on custom roots. Choose either protocol explicitly. Presets cover Gemini, OpenRouter and Anthropic's Claude compatibility endpoint for evaluation.
- `ApiChat.FromClient` accepts an authenticated Microsoft `IChatClient`. `ChatGPTOfficial.CreateCompatibleClient` works in the Native and drop-in packages. Use `--api-chat` in the bundled QuickStart to try the built-in routes.
- Threads retain completed text in memory by user, model and thread. Each request includes the transcript. Clear it with `ClearAsync` or `/clear`. Calls never fall back from a ChatGPT plan or Codex session to API-key billing.

## Reliability

- Explicit message types fix a Responses follow-up failure reproduced with llama.cpp. Interrupted streams and cancelled turns leave the previous history intact.
- The proxy package now excludes stale output from older build directories. New checks exercise the three NuGet consumers and reject nested build output.
- Extension pairing now builds the consent URL before handling requests. Only one submission of a code receives a redirect. Explicit connection closure fixes an intermittent dropped response when two requests arrive together. The OAuth callback and account checks remain mandatory.
- A key-protected local llama.cpp server handled real generation, streaming and follow-ups over both protocols. OpenAI, Gemini, OpenRouter and Claude compatibility were checked with documentation and fixtures only. Automated website generation still depends on service verification. [Verification details](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.1.0/docs/VERIFICATION.md).

## Upgrade

Install the core package and update any integration to 2.1.0. Existing server conversations keep their IDs and original methods. Verify downloads with `SHA256SUMS.txt`. [Migration guide](https://github.com/zombi-dev/ChatGPTWebSDK/blob/v2.1.0/docs/MIGRATION.md) · [Previous release](https://github.com/zombi-dev/ChatGPTWebSDK/releases/tag/v2.0.0)
