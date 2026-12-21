using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Browser;

namespace ChatGPTWebSdk.Web;

public sealed partial class ChatGptWebTransport(HttpClient http, IWebCredentialProvider credentials, WebClientOptions? options = null) : IAsyncDisposable
{
    private readonly BrowserWorkspace? _browser = CreateBrowser(options);
    public WebExecutionMode Mode => _options.Mode;

    private static BrowserWorkspace? CreateBrowser(WebClientOptions? options)
    {
        if (options == null || options.Mode is WebExecutionMode.ApiOnly or WebExecutionMode.ExternalApi) return null;
        if (options.Mode is not (WebExecutionMode.Hybrid or WebExecutionMode.BrowserOnly))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown web execution mode.");
        ArgumentNullException.ThrowIfNull(options.Browser);
        options.Browser.Validate(options.BaseUri);
        return new(options.BaseUri, options.Browser, options.Mode == WebExecutionMode.Hybrid);
    }

    public Task SignInAsync(string account, CancellationToken ct = default) =>
        (_browser ?? throw new UnsupportedWebFeatureException("interactive sign-in in native mode")).SignInAsync(account, ct);

    public ValueTask DisposeAsync() => _browser?.DisposeAsync() ?? ValueTask.CompletedTask;

    private void RequireNative(string operation)
    {
        if (Mode == WebExecutionMode.BrowserOnly) throw new UnsupportedWebFeatureException(operation + " in BrowserOnly mode");
    }
    private readonly WebClientOptions _options = options ?? new();
    internal (int Reads, TimeSpan Interval) HandoffPolicy { get; } = ValidateHandoff(options);
    private static (int, TimeSpan) ValidateHandoff(WebClientOptions? settings)
    {
        settings ??= new();
        if (settings.HandoffReadLimit is < 0 or > 360 || settings.HandoffReadInterval < TimeSpan.FromSeconds(1) ||
            settings.HandoffReadInterval > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(settings), "Use 0-360 handoff reads and intervals between one second and five minutes.");
        return (settings.HandoffReadLimit, settings.HandoffReadInterval);
    }
    public WebModelPolicy ModelPolicy { get; } = new(options?.IgnoreModelRestrictions ?? true);
    private readonly ConcurrentDictionary<string, (string Fingerprint, WebCredentials Credentials)> _refreshed = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _authLocks = new();
    private readonly ConcurrentDictionary<string, (string Source, WebCredentials Credentials)> _authorizedCredentials = new();
    private static string CookieFingerprint(WebCredentials value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(value.CookieHeader + "\n" + System.Text.Json.JsonSerializer.Serialize(value.Cookies))));
    private static string CredentialFingerprint(WebCredentials value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(CookieFingerprint(value) + "\n" + value.AccessToken + "\n" + value.ExpiresAt?.UtcTicks + "\n" + value.UserAgent + "\n" +
            System.Text.Json.JsonSerializer.Serialize(value.Headers.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)))));

    private async Task<WebCredentials> GetCredentialsAsync(string account, CancellationToken ct, WebCredentials? source = null)
    {
        RequireNative("native authentication");
        var value = source ?? await credentials.GetAsync(account, ct).ConfigureAwait(false);
        if (_authorizedCredentials.TryGetValue(account, out var cachedAuth) && cachedAuth.Source == CredentialFingerprint(value) && (cachedAuth.Credentials.ExpiresAt is null || cachedAuth.Credentials.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))) return cachedAuth.Credentials;
        if (!string.IsNullOrWhiteSpace(value.AccessToken) && (value.ExpiresAt is null || value.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))) return value;
        if (string.IsNullOrWhiteSpace(value.CookieHeader) && value.Cookies.Count == 0) throw new SdkException("A current access token or session cookies are required.", "authentication_required");
        var fingerprint = CredentialFingerprint(value);
        var gate = _authLocks.GetOrAdd(account, _ => new(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_refreshed.TryGetValue(account, out var cached) && cached.Fingerprint == fingerprint && cached.Credentials.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1)) return cached.Credentials;
            using var response = await NativeHttp.ReadAsync(http, () => Build(value, HttpMethod.Get, _options.Endpoints.Session, null, authorize: false),
                _options.ReadRetries, ct).ConfigureAwait(false);
            var session = await HttpProtocol.ReadJsonAsync(response, ct).ConfigureAwait(false);
            var token = session["accessToken"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(token)) throw new SdkException("Session endpoint did not return an access token. Sign in and refresh the credentials.", "authentication_required");
            var expiry = WebAuthentication.ReadAccessTokenExpiry(token);
            if (DateTimeOffset.TryParse(session.Text("expires"), out var sessionEnd) && (expiry is null || sessionEnd < expiry))
                expiry = sessionEnd;
            expiry ??= DateTimeOffset.UtcNow.AddMinutes(5);
            if (expiry <= DateTimeOffset.UtcNow)
                throw new SdkException("The refreshed session has expired. Sign in again.", "authentication_required");
            var refreshed = new WebCredentials { AccessToken = token, CookieHeader = value.CookieHeader, Cookies = value.Cookies, UserAgent = value.UserAgent, Headers = value.Headers, ExpiresAt = expiry, SentinelSession = value.SentinelSession };
            _refreshed[account] = (fingerprint, refreshed);
            return refreshed;
        }
        finally { gate.Release(); }
    }

    private HttpRequestMessage Build(WebCredentials value, HttpMethod method, string path, JsonNode? body, bool authorize = true) =>
        BuildRequest(value, method, path, body, _options.BaseUri, authorize);

    internal static HttpRequestMessage BuildRequest(WebCredentials value, HttpMethod method, string path, JsonNode? body, Uri baseUri, bool authorize = true)
    {
        var request = new HttpRequestMessage(method, HttpProtocol.RelativeUri(baseUri, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("User-Agent", value.UserAgent);
        request.Headers.Add("Origin", baseUri.GetLeftPart(UriPartial.Authority));
        request.Headers.Referrer = baseUri;
        if (authorize && value.AccessToken is not null) request.Headers.Authorization = new("Bearer", value.AccessToken);
        var cookieHeader = value.Cookies.Count > 0 ? WebAuthentication.CookieHeader(value.Cookies, request.RequestUri!) : value.CookieHeader;
        if (!string.IsNullOrWhiteSpace(cookieHeader)) request.Headers.Add("Cookie", cookieHeader);
        foreach (var header in value.Headers) AddContextHeader(request, header.Key, header.Value);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static void AddContextHeader(HttpRequestMessage request, string name, string value)
    {
        if (name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Host", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Origin", StringComparison.OrdinalIgnoreCase) || name.Equals("Referer", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Header '{name}' is managed by the transport.");
        request.Headers.Remove(name);
        request.Headers.Add(name, value);
    }

    private async Task<HttpResponseMessage> DispatchAsync(WebCredentials value, HttpMethod method, string path,
        JsonNode? body, bool authorize, CancellationToken ct)
    {
        if (method == HttpMethod.Get && body is null)
            return await NativeHttp.ReadAsync(http, () => Build(value, method, path, null, authorize), _options.ReadRetries, ct).ConfigureAwait(false);
        using var request = Build(value, method, path, body, authorize);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    public async Task<JsonNode> SendJsonAsync(string account, HttpMethod method, string relativePath, JsonNode? body = null, CancellationToken ct = default)
    {
        if (Mode == WebExecutionMode.BrowserOnly)
            return await _browser!.ReadJsonAsync(account, method, relativePath, body, ct).ConfigureAwait(false);
        var value = await GetCredentialsAsync(account, ct).ConfigureAwait(false);
        using var response = await DispatchAsync(value, method, relativePath, body, true, ct).ConfigureAwait(false);
        return await HttpProtocol.ReadJsonAsync(response, ct).ConfigureAwait(false);
    }

    public Task<JsonNode> GetModelsAsync(string account, CancellationToken ct = default) => SendJsonAsync(account, HttpMethod.Get, _options.Endpoints.Models, ct: ct);
    public Task<JsonNode> GetAccountsAsync(string account, CancellationToken ct = default) => SendJsonAsync(account, HttpMethod.Get, _options.Endpoints.Accounts, ct: ct);
    public Task<JsonNode> GetPromptLibraryAsync(string account, int offset = 0, int limit = 4, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Get, _options.Endpoints.PromptLibrary + $"?offset={offset}&limit={limit}", ct: ct);
    public Task<JsonNode> GenerateTitleAsync(string account, string conversationId, string messageId, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Post, _options.Endpoints.GenerateTitle.Replace("{conversation_id}", Segment(conversationId), StringComparison.Ordinal), new JsonObject { ["message_id"] = messageId }, ct);
    public Task<JsonNode> ListSharesAsync(string account, string order = "created", CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Get, _options.Endpoints.Shares + "?order=" + Uri.EscapeDataString(order), ct: ct);
    public Task<JsonNode> CreateShareAsync(string account, string conversationId, string currentNodeId, bool anonymous = true, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Post, _options.Endpoints.ShareCreate,
            new JsonObject { ["conversation_id"] = conversationId, ["current_node_id"] = currentNodeId, ["is_anonymous"] = anonymous }, ct);
    public Task<JsonNode> GetShareAsync(string account, string shareId, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Get, _options.Endpoints.ShareById.Replace("{share_id}", Segment(shareId), StringComparison.Ordinal), ct: ct);
    public Task<JsonNode> UpdateShareAsync(string account, string shareId, JsonObject settings, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Patch, _options.Endpoints.ShareById.Replace("{share_id}", Segment(shareId), StringComparison.Ordinal), settings, ct);
    public Task<JsonNode> RevokeShareAsync(string account, string shareId, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Delete, _options.Endpoints.ShareById.Replace("{share_id}", Segment(shareId), StringComparison.Ordinal), ct: ct);
    public Task<JsonNode> GetConversationAsync(string account, string id, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Get, ConversationPath(id), ct: ct);
    public Task<JsonNode> ListConversationsAsync(string account, int offset = 0, int limit = 20, CancellationToken ct = default)
    {
        if (offset < 0 || limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        return SendJsonAsync(account, HttpMethod.Get, _options.Endpoints.Conversations + $"?offset={offset}&limit={limit}", ct: ct);
    }
    public Task<JsonNode> RenameConversationAsync(string account, string id, string title, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Patch, ConversationPath(id), new JsonObject { ["title"] = title }, ct);
    public Task<JsonNode> ArchiveConversationAsync(string account, string id, bool archived = true, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Patch, ConversationPath(id), new JsonObject { ["is_archived"] = archived }, ct);
    public Task<JsonNode> DeleteConversationAsync(string account, string id, CancellationToken ct = default) =>
        SendJsonAsync(account, HttpMethod.Delete, _options.Endpoints.DeleteConversation.Replace("{conversation_id}", Segment(id), StringComparison.Ordinal), ct: ct);
    internal string ConversationPath(string id)
    {
        if (id.StartsWith("browser-temp-", StringComparison.Ordinal))
            throw new UnsupportedWebFeatureException("remote history for a tab-local temporary chat");
        return _options.Endpoints.ConversationById.Replace("{conversation_id}", Segment(id), StringComparison.Ordinal);
    }
    private static string Segment(string id) => !string.IsNullOrWhiteSpace(id) && id is not ("." or "..") ? Uri.EscapeDataString(id) : throw new ArgumentException("Invalid endpoint identifier.");

    public JsonObject CreateTurnBody(string model, string parentMessageId, string? conversationId, IReadOnlyList<WebInputMessage> messages)
    {
        model = ModelPolicy.Resolve(model);
        if (messages.Count == 0 || messages.Any(m => m.Role != "user")) throw new UnsupportedWebFeatureException("non-user or empty web input");
        var body = (JsonObject)_options.Endpoints.ConversationDefaults.DeepClone();
        body["action"] = "next";
        body["model"] = model;
        body["parent_message_id"] = conversationId is null && _options.Endpoints.ConversationPrepare is not null ? "client-created-root" : parentMessageId;
        if (conversationId is null) body.Remove("conversation_id"); else body["conversation_id"] = conversationId;
        body["messages"] = new JsonArray(messages.Select(m => (JsonNode)new JsonObject
        {
            ["id"] = m.Id,
            ["author"] = new JsonObject { ["role"] = m.Role },
            ["content"] = m.Content?.DeepClone() ?? new JsonObject { ["content_type"] = "text", ["parts"] = new JsonArray(JsonValue.Create(m.Text)) },
            ["metadata"] = m.Metadata?.DeepClone() ?? new JsonObject()
        }).ToArray());
        if (!body.ContainsKey("conversation_mode")) body["conversation_mode"] = new JsonObject { ["kind"] = "primary_assistant" };
        return body;
    }

    public Task<WebTurnStream> OpenTurnAsync(string account, JsonObject body, CancellationToken ct = default) =>
        OpenTurnAsync(account, body, null, false, false, ct);

    internal async Task<WebTurnStream> OpenTurnAsync(string account, JsonObject body, string? localFile, bool browserThread, bool mcp, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        body["model"] = ModelPolicy.Resolve(body["model"]?.GetValue<string>() ?? "");
        if (Mode == WebExecutionMode.BrowserOnly || browserThread || localFile != null)
            return OpenBrowserTurn(account, body, localFile, mcp);
        try { return await OpenNativeTurnAsync(account, body, ct).ConfigureAwait(false); }
        catch (WebChallengeException e) when (Mode == WebExecutionMode.Hybrid && e.Stage == WebChallengeStage.Requirements)
        {
            // No conversation request was dispatched. The website owns the entire turn from here.
            return OpenBrowserTurn(account, body, null, mcp);
        }
    }

    private WebTurnStream OpenBrowserTurn(string account, JsonObject body, string? file, bool mcp)
    {
        if (_browser == null) throw new UnsupportedWebFeatureException("browser-bound chat or local attachment in native mode");
        if (mcp && !_options.Browser.AllowVisibleMcp)
            throw new SdkException("The browser would display MCP instructions and results in chat history. Set BrowserOptions.AllowVisibleMcp only if this is acceptable.", "browser_mcp_consent_required");
        if (mcp && body["messages"] is JsonArray { Count: 1 } items &&
            items[0]?["metadata"] is JsonObject metadata &&
            metadata.Text("sdk_mcp_kind") is "protocol_repair" or "tool_results")
        {
            // These controls apply only to native requests. UI visibility was explicitly authorized.
            metadata.Remove("is_visually_hidden_from_conversation");
            metadata.Remove("sdk_mcp_kind");
        }
        return new(new BrowserTurn(_browser, account, body, file, _options.MaxEventCharacters));
    }

    private async Task<WebTurnStream> OpenNativeTurnAsync(string account, JsonObject body, CancellationToken ct)
    {
        var source = await credentials.GetAsync(account, ct).ConfigureAwait(false);
        var value = await GetCredentialsAsync(account, ct, source).ConfigureAwait(false);
        JsonNode? requirements = null;
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_options.FetchRequirements && _options.SentinelSessionProvider is not null)
        {
            var authorized = await _options.SentinelSessionProvider.GetSessionAsync(account, value, (JsonObject)body.DeepClone(), ct).ConfigureAwait(false);
            if (!authorized.Sentinel.IsCurrent) throw new SdkException("The provider returned expired Sentinel credentials.", "expired_sentinel_session");
            value = new WebCredentials { AccessToken = authorized.Credentials.AccessToken, CookieHeader = authorized.Credentials.CookieHeader, UserAgent = authorized.Credentials.UserAgent,
                Cookies = authorized.Credentials.Cookies, ExpiresAt = authorized.Credentials.ExpiresAt, Headers = authorized.Credentials.Headers, SentinelSession = authorized.Sentinel };
            _authorizedCredentials[account] = (CredentialFingerprint(source), new WebCredentials { AccessToken = value.AccessToken, CookieHeader = value.CookieHeader,
                Cookies = value.Cookies, UserAgent = value.UserAgent, ExpiresAt = value.ExpiresAt, Headers = value.Headers });
        }
        if (_options.FetchRequirements && value.SentinelSession is { IsCurrent: true } session)
            foreach (var pair in session.Headers()) extra[pair.Key] = pair.Value;
        else if (_options.FetchRequirements)
        {
            var requirementsBody = _options.RequirementsBodyProvider is null ? _options.Endpoints.RequirementsBody :
                await _options.RequirementsBodyProvider.GetBodyAsync(account, (JsonObject)body.DeepClone(), ct).ConfigureAwait(false);
            using var requirementsRequest = Build(value, HttpMethod.Post, _options.Endpoints.RequirementsPrepare ?? _options.Endpoints.Requirements, requirementsBody);
            using var requirementsResponse = await http.SendAsync(requirementsRequest, ct).ConfigureAwait(false);
            requirements = await HttpProtocol.ReadJsonAsync(requirementsResponse, ct).ConfigureAwait(false);
        }
        if (_options.RequestHeaderProvider is not null)
            foreach (var pair in await _options.RequestHeaderProvider.GetHeadersAsync(new(account, (JsonObject)body.DeepClone(), requirements?.DeepClone()), ct).ConfigureAwait(false)) extra[pair.Key] = pair.Value;
        WebSentinelChallengeAnswers? answers = null;
        if (requirements is not null && _options.SentinelChallengeProvider is not null)
        {
            answers = await _options.SentinelChallengeProvider.GetAnswersAsync(new(account, (JsonObject)body.DeepClone(), requirements.DeepClone()), ct).ConfigureAwait(false);
            foreach (var pair in answers.Headers()) extra[pair.Key] = pair.Value;
        }
        if (requirements != null)
        {
            if (requirements is not JsonObject) throw JsonFields.Invalid();
            List<string> missing = [];
            foreach (var (challenge, header) in new[] { ("turnstile", "Turnstile"), ("proofofwork", "Proof"), ("arkose", "Arkose"), ("so", "SO") })
            {
                if (requirements[challenge] is not { } requirement) continue;
                if (requirement is not JsonObject || requirement["required"] is not null && requirement.Number<bool>("required") is null)
                    throw new SdkException("Unexpected verification requirements format. Check endpoint compatibility.", "unsupported_requirements_format");
                if (requirement.Number<bool>("required") == true &&
                    (!extra.TryGetValue($"OpenAI-Sentinel-{header}-Token", out var answer) || string.IsNullOrWhiteSpace(answer)))
                    missing.Add(challenge);
            }
            if (missing.Count > 0) throw new WebChallengeException(WebChallengeStage.Requirements, missing);
        }
        if (requirements is not null && _options.Endpoints.RequirementsFinalize is not null)
        {
            var finalize = new JsonObject { ["prepare_token"] = requirements["prepare_token"]?.DeepClone() ?? throw new SdkException("Sentinel prepare response has no token.", "unsupported_requirements_format") };
            if (extra.TryGetValue("OpenAI-Sentinel-Proof-Token", out var proof)) finalize["proofofwork"] = proof;
            if (extra.TryGetValue("OpenAI-Sentinel-Turnstile-Token", out var turnstile)) finalize["turnstile"] = turnstile;
            using var finalizeRequest = Build(value, HttpMethod.Post, _options.Endpoints.RequirementsFinalize, finalize);
            using var finalizeResponse = await http.SendAsync(finalizeRequest, ct).ConfigureAwait(false);
            requirements = await HttpProtocol.ReadJsonAsync(finalizeResponse, ct).ConfigureAwait(false);
        }
        if (requirements?["token"]?.GetValue<string>() is { Length: > 0 } requirementsToken) extra["OpenAI-Sentinel-Chat-Requirements-Token"] = requirementsToken;
        if (_options.Endpoints.ConversationPrepare is not null)
        {
            extra["x-oai-turn-trace-id"] = Guid.NewGuid().ToString();
            // Do not duplicate the whole transcript or send draft content when only context is needed.
            var preparation = new JsonObject();
            foreach (var field in body)
                if (field.Key is not ("messages" or "model_selection" or "genui_state_snapshots" or "turn_attribution"))
                    preparation[field.Key] = field.Value?.DeepClone();
            var merged = body["is_merged_picker"]?.GetValue<bool>() == true;
            if (merged)
            {
                preparation["client_prepare_source"] = "context_change";
                preparation["client_prepare_draft_length"] = 0;
            }
            else if (body["messages"] is JsonArray { Count: > 0 } messages)
            {
                var message = messages[^1]!;
                preparation["partial_query"] = new JsonObject { ["id"] = message["id"]?.DeepClone(), ["author"] = message["author"]?.DeepClone(), ["content"] = message["content"]?.DeepClone(), ["metadata"] = message["metadata"]?.DeepClone() };
            }
            preparation["client_prepare_state"] = merged ? "sent" : "none";
            preparation["client_prepare_dispatch"] = "immediate";
            using var prepareRequest = Build(value, HttpMethod.Post, _options.Endpoints.ConversationPrepare, preparation);
            prepareRequest.Headers.Add("x-oai-turn-trace-id", extra["x-oai-turn-trace-id"]);
            using var prepareResponse = await http.SendAsync(prepareRequest, ct).ConfigureAwait(false);
            var prepared = await HttpProtocol.ReadJsonAsync(prepareResponse, ct).ConfigureAwait(false);
            if (prepared["conduit_token"]?.GetValue<string>() is { Length: > 0 } conduit) extra["x-conduit-token"] = conduit;
            body["client_prepare_state"] = "success";
            body["supported_encodings"] = new JsonArray("v1");
            extra["x-openai-web-sse-compression"] = "true";
        }
        var request = Build(value, HttpMethod.Post, _options.Endpoints.Conversation, body);
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (requirements?["token"]?.GetValue<string>() is { Length: > 0 } token) request.Headers.Add("OpenAI-Sentinel-Chat-Requirements-Token", token);
        foreach (var header in extra) AddContextHeader(request, header.Key, header.Value);
        // Invoke SendAsync separately so the caller can record an uncertain send before any network write.
        return new WebTurnStream(http, request, _options.MaxEventCharacters);
    }
}

public sealed class WebTurnStream : IDisposable
{
    private readonly HttpClient? _http;
    private readonly HttpRequestMessage? _request;
    private readonly int _maxEventCharacters;
    internal BrowserTurn? Browser { get; }
    public bool UsesBrowser => Browser != null;
    internal WebTurnStream(BrowserTurn turn) => Browser = turn;
    public WebTurnStream(HttpClient http, HttpRequestMessage request, int maxEventCharacters) =>
        (_http, _request, _maxEventCharacters) = (http, request, maxEventCharacters);

    public async IAsyncEnumerable<ServerSentEvent> ReadAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        if (Browser != null)
        {
            await foreach (var item in Browser.ReadAsync(ct).ConfigureAwait(false)) yield return item;
            yield break;
        }
        using var response = await _http!.SendAsync(_request!, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await HttpProtocol.EnsureSuccessAsync(response, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
            throw new SdkException("Conversation endpoint did not return SSE. Capture the current web transport.", "unexpected_content_type");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await foreach (var item in ServerSentEvents.ReadAsync(stream, _maxEventCharacters, ct).ConfigureAwait(false)) yield return item;
    }
    public void Dispose() => _request?.Dispose();
}

public sealed record WebInputMessage(string Id, string Role, string Text)
{
    public override string ToString() => "WebInputMessage";
    public JsonObject? Content { get; init; }
    public JsonObject? Metadata { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? BrowserFile { get; init; }
    /// <summary>Choose a local file for the visible browser's file picker. Never serialized or accepted from proxy input.</summary>
    public static WebInputMessage WithBrowserFile(string text, string path)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full) || full.Any(char.IsControl)) throw new ArgumentException("Choose an existing local file.", nameof(path));
        return User(text) with { BrowserFile = full };
    }
    public static WebInputMessage User(string text) => new(Guid.NewGuid().ToString(), "user", text);
}
