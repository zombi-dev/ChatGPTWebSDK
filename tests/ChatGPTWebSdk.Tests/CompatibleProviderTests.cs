using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using ChatGPTWebSdk.OpenAI;
#if CHATGPTWEB_NATIVE
using ChatGPTWebSdk.Native;
#else
using OpenAI;
#endif

namespace ChatGPTWebSdk.Tests;

public sealed class CompatibleProviderTests
{
    [Theory, InlineData(false), InlineData(true)]
    public async Task OfficialClientUsesOnlyTheSelectedApiRoot(bool stream)
    {
        const string provider = "https://provider.invalid/nested/v1";
        int calls = 0;
        using var http = new HttpClient(new RecordingHandler((request, _) =>
        {
            calls++;
            Assert.Equal(provider + "/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer provider-key", request.Headers.Authorization?.ToString());
            var json = """{"object":"chat.completion","created":1,"id":"cc","model":"m","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"ok"}}]}""";
            if (stream) json = "data: " + json.Replace("\"message\":", "\"delta\":") + "\n\ndata: [DONE]\n\n";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(json, Encoding.UTF8, stream ? "text/event-stream" : "application/json") });
        }));
        var client = ChatGPTOfficial.CreateCompatibleClient("provider-key", new Uri(provider),
            new() { Transport = new HttpClientPipelineTransport(http) }).GetChatClient("m");
        var text = "";
        if (stream)
            await foreach (var update in client.CompleteChatStreamingAsync("test"))
                text += string.Concat(update.ContentUpdate.Select(p => p.Text));
        else text = (await client.CompleteChatAsync("test")).Value.Content[0].Text;
        Assert.Equal("ok", text);
        Assert.Equal(1, calls);
        Assert.Equal(ApiEndpoints.OpenAI, ApiEndpoints.Normalize(ChatGPTOfficial.CreateClient("other-key").Endpoint));
    }

    [Fact]
    public void ConflictingAndInsecureDestinationsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => ChatGPTOfficial.CreateCompatibleClient("fixture", ApiEndpoints.Gemini,
            new() { Endpoint = ApiEndpoints.OpenRouter }));
        Assert.Throws<ArgumentException>(() => ChatGPTOfficial.CreateCompatibleClient("fixture", new Uri("http://provider.invalid/v1")));
        Assert.Throws<ArgumentException>(() => ChatGPTOfficial.CreateCompatibleClient(" ", ApiEndpoints.OpenRouter));
    }
}
