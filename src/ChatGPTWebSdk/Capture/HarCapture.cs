using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Capture;

public sealed record CaptureEntry(string Method, string Path, int Status, string? ContentType, bool HasAuthorization, bool HasCookies, bool HasResponseBody);
public sealed record CaptureReport(IReadOnlyList<CaptureEntry> Entries, bool HasFirstTurn, bool HasContinuation, bool HasRequirements, bool HasSession)
{
    public string[] RequiredChallenges { get; init; } = [];
    public bool HasConversationPrepare { get; init; }
    public bool HasFiles { get; init; }
    public bool HasTemporaryChats { get; init; }
    public bool HasProjectChats { get; init; }
    public bool HasMergedChats { get; init; }
    public bool HasDots { get; init; }
    public bool HasRegeneration { get; init; }
}
public sealed class HarImport
{
    public required WebCredentials Credentials { get; init; }
    public required WebEndpointProfile Endpoints { get; init; }
    public required CaptureReport Report { get; init; }
    public override string ToString() => "[HarImport credentials redacted]";
}

/// <summary>Reads captures locally. Never replays captured turns or imports transient challenge tokens.</summary>
public static class HarCapture
{
    // Only static, SDK-defined templates may appear in printable reports.
    private static readonly ILookup<int, string[]> ReportRoutes = WebCapturedOperationsClient.Operations
        .Select(o => o.Path).Concat(["api/auth/session", "backend-api/tbo", "backend-api/tbo/{dot_id}",
            "backend-api/tbo/by-thread/{thread_id}", "backend-api/conversation/{conversation_id}/stream_status",
            "backend-api/conversation/{conversation_id}/messages/{message_id}/edit-revision",
            "backend-api/wham/usage/plan_limit_history", "backend-api/wham/usage/daily-token-usage-breakdown",
            "backend-api/files/library/storage/usage",
            "backend-api/messaging/rooms/{room_id}", "backend-api/messaging/rooms/{room_id}/messages"])
        .Distinct(StringComparer.Ordinal).Select(p => p.Split('/')).OrderBy(p => p.Count(s => s.StartsWith('{')))
        .ToLookup(p => p.Length);

    private static readonly string[] ContextHeaders =
        ["oai-device-id", "oai-language", "accept-language", "OpenAI-Organization", "ChatGPT-Account-Id", "x-oai-mcp-form-version"];

    private static string ReportPath(string path)
    {
        var segments = path.TrimStart('/').Split('/');
        foreach (var route in ReportRoutes[segments.Length])
        {
            int i = 0;
            while (i < segments.Length && (route[i].StartsWith('{') || route[i] == segments[i])) i++;
            if (i == segments.Length) return "/" + string.Join('/', route);
        }
        return "/backend-api/{unmapped}";
    }

    public static async Task<HarImport> ImportAsync(Stream stream, CancellationToken ct = default)
    {
        static JsonElement Field(JsonElement obj, string key) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) ? field : default;
        static string? Text(JsonElement obj, string key) => Field(obj, key) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
        bool merged = false, dots = false;
        string? accessToken = null, cookie = null;
        DateTimeOffset? expiresAt = null;
        var contextHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var summaries = new List<CaptureEntry>();
        var profile = new WebEndpointProfile();
        string sessionPath = profile.Session, turnPath = profile.Conversation, requirementsPath = profile.Requirements, modelsPath = profile.Models, accountsPath = profile.Accounts;
        string? requirementsPrepare = null, requirementsFinalize = null, conversationPrepare = null;
        var challenges = new HashSet<string>();
        bool files = false, temporary = false, regeneration = false, projects = false;
        bool first = false, continuation = false, requirements = false, session = false;
        JsonObject defaults = new(), requirementsBody = new();
        await foreach (var entry in HarEntries.ReadAsync(stream, ct).ConfigureAwait(false))
        {
            var request = Field(entry, "request");
            if (!Uri.TryCreate(Text(request, "url"), UriKind.Absolute, out var uri) ||
                uri.Scheme != "https" || uri.Host is not ("chatgpt.com" or "chat.openai.com") || !uri.IsDefaultPort || uri.UserInfo.Length != 0) continue;
            var path = uri.AbsolutePath;
            if (!(path.StartsWith("/backend-api/", StringComparison.Ordinal) || path == "/api/auth/session")) continue;
            dots |= path == "/backend-api/tbo" || path.StartsWith("/backend-api/tbo/", StringComparison.Ordinal);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Field(request, "headers") is { ValueKind: JsonValueKind.Array } headerArray)
                foreach (var header in headerArray.EnumerateArray())
                    if (Text(header, "name") is { } name && Text(header, "value") is { } value && !value.Any(char.IsControl))
                        headers[name] = value;
            if (headers.TryGetValue("Authorization", out var auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) accessToken = auth[7..];
            var cookies = Field(request, "cookies");
            bool hasCookies = cookies.ValueKind == JsonValueKind.Array && cookies.GetArrayLength() > 0;
            if (headers.TryGetValue("Cookie", out var cookieHeader)) cookie = cookieHeader;
            else if (hasCookies)
                cookie = string.Join("; ", cookies.EnumerateArray()
                    .Where(c => Text(c, "name") is { } name && !name.Any(char.IsControl) && Text(c, "value") is { } value && !value.Any(char.IsControl))
                    .Select(c => Text(c, "name") + "=" + Text(c, "value")));
            foreach (var key in ContextHeaders)
                if (headers.TryGetValue(key, out var value)) contextHeaders[key] = value;
            var response = Field(entry, "response");
            var content = Field(response, "content");
            var responseBody = Field(content, "text");
            bool hasResponse = responseBody.ValueKind == JsonValueKind.String && !responseBody.ValueEquals(""u8);
            var responseText = path == "/api/auth/session" || path.Contains("/chat-requirements", StringComparison.Ordinal)
                ? Text(content, "text") : null;
            if (Text(content, "encoding") == "base64" && responseText is not null)
            {
                try { responseText = Encoding.UTF8.GetString(Convert.FromBase64String(responseText)); }
                catch (FormatException) { responseText = null; }
            }
            var method = Text(request, "method") ?? "";
            var mime = Text(content, "mimeType")?.Split(';', 2)[0].Trim().ToLowerInvariant();
            summaries.Add(new(method is "GET" or "POST" or "PUT" or "DELETE" or "PATCH" or "HEAD" or "OPTIONS" ? method : "OTHER",
                ReportPath(path), Field(response, "status") is { ValueKind: JsonValueKind.Number } status && status.TryGetInt32(out int code) ? code : 0,
                mime is "application/json" or "application/octet-stream" or "text/event-stream" or "application/x-ndjson" or "text/plain" or "text/html" ? mime : null,
                headers.ContainsKey("Authorization"), headers.ContainsKey("Cookie") || hasCookies, hasResponse));
            JsonObject? body = null;
            if (method == "POST" && (path is "/backend-api/conversation" or "/backend-api/f/conversation") && Text(Field(request, "postData"), "text") is { } text)
            {
                try { body = JsonNode.Parse(text) as JsonObject; } catch (JsonException) { }
            }
            if (path == "/api/auth/session")
            {
                session = true; sessionPath = path.TrimStart('/');
                if (!string.IsNullOrWhiteSpace(responseText))
                {
                    try
                    {
                        var sessionBody = JsonNode.Parse(responseText);
                        accessToken = sessionBody?["accessToken"]?.GetValue<string>() ?? accessToken;
                        if (DateTimeOffset.TryParse(sessionBody?["expires"]?.GetValue<string>(), out var parsedExpiry)) expiresAt = parsedExpiry;
                    }
                    catch (JsonException) { }
                }
            }
            if (path == "/backend-api/models" && method == "GET") modelsPath = path.TrimStart('/');
            if (path is "/backend-api/accounts/check" or "/backend-api/accounts/check/v4-2023-04-27") accountsPath = path.TrimStart('/');
            if (path == "/backend-api/f/conversation/prepare") conversationPrepare = path.TrimStart('/');
            if (path == "/backend-api/sentinel/chat-requirements/prepare") { requirements = true; requirementsPrepare = path.TrimStart('/'); }
            if (path == "/backend-api/sentinel/chat-requirements/finalize") requirementsFinalize = path.TrimStart('/');
            if (path.Contains("/chat-requirements", StringComparison.Ordinal) && responseText is not null)
            {
                try
                {
                    var requirementResponse = JsonNode.Parse(responseText);
                    foreach (var name in new[] { "turnstile", "proofofwork", "arkose", "so" })
                        if (requirementResponse?[name]?["required"]?.GetValue<bool>() == true) challenges.Add(name);
                }
                catch (JsonException) { }
            }
            files |= path == "/backend-api/files" && method == "POST";
            if (path == "/backend-api/sentinel/chat-requirements")
            {
                requirements = true; requirementsPath = path.TrimStart('/');
                // 'p' and browser proofs can be transient. Require a provider for each request.
                requirementsBody = new();
            }
            if ((path is "/backend-api/conversation" or "/backend-api/f/conversation") && method == "POST" && body is not null)
            {
                turnPath = path.TrimStart('/');
                if (body["conversation_id"] is null) first = true; else continuation = true;
                merged |= body.Number<bool>("is_merged_picker") == true;
                temporary |= body["history_and_training_disabled"]?.GetValue<bool>() == true;
                projects |= body["gizmo_id"]?.GetValue<string>()?.StartsWith("g-p-", StringComparison.Ordinal) == true;
                regeneration |= body["action"]?.GetValue<string>() == "variant";
                // Copy only protocol defaults, never prompts, IDs, attachments, tools or proof material.
                foreach (var name in new[] { "timezone_offset_min", "timezone", "supports_buffering", "supported_encodings" })
                    if (body[name] is { } value) defaults[name] = value.DeepClone();
            }
        }
        if (WebAuthentication.ReadAccessTokenExpiry(accessToken) is { } tokenExpiry && (expiresAt == null || tokenExpiry < expiresAt))
            expiresAt = tokenExpiry;
        return new()
        {
            Credentials = new() { AccessToken = accessToken, CookieHeader = cookie, ExpiresAt = expiresAt, Headers = contextHeaders },
            Endpoints = new() { Session = sessionPath, Conversation = turnPath, Requirements = requirementsPath, Models = modelsPath, Accounts = accountsPath, ConversationDefaults = defaults, RequirementsBody = requirementsBody,
                RequirementsPrepare = requirementsPrepare, RequirementsFinalize = requirementsFinalize, ConversationPrepare = conversationPrepare },
            Report = new(summaries, first, continuation, requirements, session) { RequiredChallenges = challenges.Order().ToArray(), HasConversationPrepare = conversationPrepare is not null, HasFiles = files, HasTemporaryChats = temporary, HasProjectChats = projects, HasRegeneration = regeneration, HasDots = dots, HasMergedChats = merged }
        };
    }

    public static async Task<WebCredentials> ImportCookiesAsync(Stream stream, string? accessToken = null, CancellationToken ct = default)
    {
        var node = await JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var array = node as JsonArray ?? node?["cookies"] as JsonArray ?? throw new InvalidDataException("Expected a cookie array or an object containing cookies.");
        var cookies = array.Where(c => c?["domain"]?.GetValue<string>()?.TrimStart('.') is "chatgpt.com" or "chat.openai.com" or "openai.com")
            .Where(c => c!["name"]?.GetValue<string>() is not null && c["value"]?.GetValue<string>() is not null)
            .Select(c => c!["name"]!.GetValue<string>() + "=" + c["value"]!.GetValue<string>()).ToArray();
        if (cookies.Length == 0) throw new SdkException("No ChatGPT cookies were found.", "authentication_required");
        return new() { AccessToken = accessToken, CookieHeader = string.Join("; ", cookies) };
    }
}

