using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Browser;

internal sealed partial class BrowserWorkspace
{
    // Only normal same-origin, read-only data requests. No authentication, verification, share creation or generic scripts.
    internal async Task<JsonNode> ReadJsonAsync(string account, HttpMethod method, string path, JsonNode? body, CancellationToken ct)
    {
        var uri = HttpProtocol.RelativeUri(origin, path);
        string route = uri.AbsolutePath;
        if (method != HttpMethod.Get || body != null || route.Contains('%') || !(route is "/backend-api/models" or "/backend-api/conversations" ||
            route.StartsWith("/backend-api/conversation/", StringComparison.Ordinal) ||
            route.StartsWith("/backend-api/conversations/", StringComparison.Ordinal) ||
            route.StartsWith("/backend-api/gizmos/", StringComparison.Ordinal) ||
            route.StartsWith("/backend-api/projects/", StringComparison.Ordinal) ||
            route is "/backend-api/tpp/models/" ||
            route is "/backend-api/accounts/check" or "/backend-api/accounts/check/v4-2023-04-27" ||
            route.StartsWith("/backend-api/tbo/", StringComparison.Ordinal) || route == "/backend-api/tbo" ||
            route.StartsWith("/backend-api/messaging/rooms/", StringComparison.Ordinal)))
            throw new UnsupportedWebFeatureException("this operation in BrowserOnly mode");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        ct = lifetime.Token;
        await EnterAsync(account, ct).ConfigureAwait(false);
        try
        {
            await WaitForSignInAsync(ct).ConfigureAwait(false);
            const string read = """
                const [origin, path, done] = arguments;
                if (location.origin !== origin) { done({status:0}); return; }
                fetch(path, {credentials:'same-origin',mode:'same-origin',redirect:'error',cache:'no-store',
                             signal:AbortSignal.timeout(25000)}).then(async r => {
                    if (!r.ok || !r.headers.get('Content-Type')?.includes('json')) return done({status:r.status});
                    done({status:r.status,data:await r.json()});
                }).catch(()=>done({status:0}));
                """;
            var result = await Driver.ScriptAsync(read, [_origin, uri.PathAndQuery], ct, true).ConfigureAwait(false);
            int status = result.Number<int>("status") ?? 0;
            if (status == 200 && result["data"] is { } data) return data;
            if (status is 401 or 403)
                throw new SdkException("The browser session cannot authorize this data request. Use Hybrid with current web credentials for native reads.",
                    "browser_read_denied", (System.Net.HttpStatusCode)status);
            if (status is >= 400 and <= 599)
            {
                using var response = new HttpResponseMessage((System.Net.HttpStatusCode)status);
                await HttpProtocol.EnsureSuccessAsync(response, ct).ConfigureAwait(false);
            }
            throw new SdkException("ChatGPT did not return the requested browser data.", "browser_read_failed");
        }
        finally { _gate.Release(); }
    }
}
