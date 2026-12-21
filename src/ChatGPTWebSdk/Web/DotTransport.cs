using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Web;

public sealed partial class ChatGptWebTransport
{
    internal async Task<JsonNode> PostDotAsync(string account, string path, JsonObject body, string authorization, CancellationToken ct)
    {
        var value = await GetCredentialsAsync(account, ct).ConfigureAwait(false);
        using var request = Build(value, HttpMethod.Post, path, body);
        request.Headers.Remove("OpenAI-Sentinel-Token");
        request.Headers.Add("OpenAI-Sentinel-Token", authorization);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        return await HttpProtocol.ReadJsonAsync(response, ct).ConfigureAwait(false);
    }
}
