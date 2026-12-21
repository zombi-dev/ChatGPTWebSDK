using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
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

    internal async IAsyncEnumerable<JsonObject> ReadDotStreamAsync(string account, string path, bool ndjson,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var value = await GetCredentialsAsync(account, ct).ConfigureAwait(false);
        using var request = Build(value, HttpMethod.Post, path, null);
        request.Headers.Accept.Clear();
        var format = ndjson ? "application/x-ndjson" : "text/event-stream";
        request.Headers.Accept.Add(new(format));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await HttpProtocol.EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        if (!string.Equals(response.Content.Headers.ContentType?.MediaType, format, StringComparison.OrdinalIgnoreCase))
            throw new SdkException("Unexpected room stream format.", "unexpected_content_type");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (ndjson)
        {
            using var reader = new StreamReader(input);
            await foreach (var line in BoundedLines.ReadAsync(reader, _options.MaxEventCharacters, ct).ConfigureAwait(false))
                if (!string.IsNullOrWhiteSpace(line)) yield return JsonFields.Parse(line);
        }
        else
        {
            await foreach (var item in ServerSentEvents.ReadAsync(input, _options.MaxEventCharacters, ct).ConfigureAwait(false))
            {
                if (item.Data == "[DONE]") yield break;
                if (!string.IsNullOrWhiteSpace(item.Data)) yield return JsonFields.Parse(item.Data);
            }
        }
    }
}
