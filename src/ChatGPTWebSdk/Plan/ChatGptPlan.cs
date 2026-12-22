using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Plan;

/// <summary>One explicitly authorized ChatGPT plan. Only the public model and Responses endpoints receive access tokens.</summary>
public sealed partial class ChatGptPlan : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _client;
    private readonly SemaphoreSlim _renewal = new(1, 1);
    private TokenSet _tokens;
    private volatile int _disposed;
    internal string Binding { get; }

    internal sealed class TokenSet(string access, string? refresh, DateTimeOffset expires)
    {
        internal string Access { get; } = access;
        internal string? Refresh { get; } = refresh;
        internal DateTimeOffset Expires { get; } = expires;
    }

    internal ChatGptPlan(HttpClient http, string client, string binding, TokenSet tokens)
        => (_http, _client, Binding, _tokens) = (http, client, binding, tokens);

    /// <summary>Use a private registration file per application and account. This stores no session tokens.
    /// The default opens the system browser. Do not log the authorization URL.</summary>
    public static Task<ChatGptPlan> SignInAsync(string applicationName, string registrationFile,
        Action<Uri>? openBrowser = null, CancellationToken ct = default) =>
        StartAsync(applicationName, registrationFile, openBrowser ?? PlanAuthorization.OpenBrowser, null, ct);

    /// <summary>Show a single-use pairing code locally. The extension opens consent in its own browser profile.
    /// Never log or remotely transmit the code. The extension receives no credentials or conversation text.</summary>
    public static Task<ChatGptPlan> SignInWithExtensionAsync(string applicationName, string registrationFile,
        Action<string> showPairingCode, CancellationToken ct = default) =>
        StartAsync(applicationName, registrationFile, null, showPairingCode ?? throw new ArgumentNullException(nameof(showPairingCode)), ct);

    private static async Task<ChatGptPlan> StartAsync(string applicationName, string registrationFile,
        Action<Uri>? openBrowser, Action<string>? showCode, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        if (applicationName.Length > 100 || applicationName.Any(char.IsControl))
            throw new ArgumentException("Use a short application name.", nameof(applicationName));
        ArgumentException.ThrowIfNullOrWhiteSpace(registrationFile);
        var path = Path.GetFullPath(registrationFile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(6));
        var http = Web.WebHttpClient.Create();
        try
        {
            return await LoginAsync(http, applicationName, path, openBrowser, timeout.Token, showCode)
                .ConfigureAwait(false);
        }
        catch { http.Dispose(); throw; }
    }

    internal static async Task<ChatGptPlan> LoginAsync(HttpClient http, string name, string path, Action<Uri>? open, CancellationToken ct, Action<string>? showCode = null)
    {
        ct.ThrowIfCancellationRequested();
        await using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var registration = await PlanRegistration.LoadAsync(path, ct).ConfigureAwait(false);
        using var listener = PlanAuthorization.Listen(out int port);
        var login = new PlanAuthorization(registration, port);
        if (showCode != null) await login.PairAsync(listener, name, showCode, ct).ConfigureAwait(false);
        else open!(login.Authorize(name));
        var (client, code) = await login.ReceiveAsync(listener, ct).ConfigureAwait(false);
        listener.Stop();
        if (registration.Client == null)
        {
            registration = registration with { Client = client };
            await registration.SaveAsync(path, ct).ConfigureAwait(false);
        }
        var result = await ExchangeAsync(http, new()
        {
            ["client_id"] = client, ["resource"] = PlanAuthorization.Resource,
            ["grant_type"] = "authorization_code", ["redirect_uri"] = login.Callback.AbsoluteUri,
            ["code"] = code, ["code_verifier"] = login.Verifier
        }, ct).ConfigureAwait(false);
        var keys = await http.GetStringAsync(PlanAuthorization.Issuer + "/.well-known/jwks.json", ct).ConfigureAwait(false);
        var binding = await PlanAuthorization.VerifyIdentityAsync(result.Required("id_token"), keys, client, login.Nonce).ConfigureAwait(false);
        if (registration.Account != null && registration.Account != binding)
            throw new SdkException("Choose the account previously linked to this registration.", "plan_account_changed");
        if (registration.Account == null)
            await (registration with { Account = binding }).SaveAsync(path, ct).ConfigureAwait(false);
        return new(http, client, binding, ReadTokens(result, false));
    }

    private static async Task<JsonNode> ExchangeAsync(HttpClient http, Dictionary<string, string> fields, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(fields);
        using var response = await http.PostAsync(PlanAuthorization.Issuer + "/api/accounts/oauth/token", content, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new SdkException("ChatGPT plan authorization was not renewed. Sign in again.", "plan_exchange_failed", response.StatusCode);
        try { return await HttpProtocol.ReadJsonAsync(response, ct).ConfigureAwait(false); }
        catch (JsonException) { throw JsonFields.Invalid(); }
    }

    internal static TokenSet ReadTokens(JsonNode data, bool renewing)
    {
        var scope = data.Text("scope");
        if ((!renewing || data is JsonObject grant && grant.ContainsKey("scope")) &&
            scope?.Split(' ').Contains(PlanAuthorization.Permission, StringComparer.Ordinal) != true)
            throw new SdkException("ChatGPT sign-in did not grant plan usage. Review your workspace and account permissions.", "plan_scope_missing");
        var lifetime = data.Number<long>("expires_in");
        if (lifetime is not (> 0 and <= 86400) || !string.Equals(data.Text("token_type"), "bearer", StringComparison.OrdinalIgnoreCase) ||
            data.Required("access_token").Any(char.IsWhiteSpace)) throw JsonFields.Invalid();
        return new(data.Required("access_token"), data.Text("refresh_token"), DateTimeOffset.UtcNow.AddSeconds(lifetime.Value));
    }

    private async Task<string> AccessAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        await _renewal.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_tokens.Expires <= DateTimeOffset.UtcNow.AddMinutes(1))
            {
                var refresh = _tokens.Refresh;
                if (string.IsNullOrWhiteSpace(refresh))
                    throw new SdkException("Sign in to your ChatGPT plan again.", "plan_login_required");
                // A lost response can mean the previous refresh token was rotated. Never replay it.
                _tokens = new("", null, DateTimeOffset.MinValue);
                var data = await ExchangeAsync(_http, new()
                {
                    ["grant_type"] = "refresh_token", ["client_id"] = _client,
                    ["refresh_token"] = refresh, ["resource"] = PlanAuthorization.Resource
                }, ct).ConfigureAwait(false);
                _tokens = ReadTokens(data, true);
                if (_disposed != 0)
                {
                    _tokens = new("", null, DateTimeOffset.MinValue);
                    throw new ObjectDisposedException(nameof(ChatGptPlan));
                }
            }
            return _tokens.Access;
        }
        finally { _renewal.Release(); }
    }

    internal async Task<HttpResponseMessage> RequestAsync(JsonObject? input, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(input == null ? HttpMethod.Get : HttpMethod.Post,
            PlanAuthorization.Resource + (input == null ? "/models" : "/responses"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessAsync(ct).ConfigureAwait(false));
        request.Headers.Accept.Add(new(input == null ? "application/json" : "text/event-stream"));
        if (input != null) request.Content = new StringContent(input.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            string? code = null;
            if (response.Content.Headers.ContentLength is null or < 65536 &&
                response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                try
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    var buffer = new byte[65536];
                    int bytes = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
                    if (bytes < buffer.Length)
                        code = JsonNode.Parse(buffer.AsSpan(0, bytes))?["error"].Text("code");
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or HttpRequestException or IOException) { }
            }
            throw Rejection(code, response);
        }
    }

    internal static SdkException Rejection(string? code, HttpResponseMessage? response = null)
    {
        var safe = code switch
        {
            "subscription_sharing_user_not_eligible" or "subscription_sharing_usage_limit_exceeded" or
            "subscription_sharing_usage_unavailable" or "subscription_sharing_unsupported_capability" or
            "subscription_sharing_route_not_supported" or "subscription_sharing_invalid_user" or
            "subscription_sharing_app_usage_limit_exceeded" or "chatpass_v2_scope_not_authorized" or
            "chatpass_v2_invalid_authorization_context" => code,
            _ => "plan_request_failed"
        };
        return new("The ChatGPT plan request failed. Check the selected account, permissions and plan limits. No other billing route was tried.",
            safe, response?.StatusCode) { RetryAfter = response == null ? null : NativeHttp.RetryAfter(response) };
    }

    public async Task<IReadOnlyList<ModelInfo>> GetModelsAsync(CancellationToken ct = default)
    {
        using var response = await RequestAsync(null, ct).ConfigureAwait(false);
        var data = await HttpProtocol.ReadJsonAsync(response, ct).ConfigureAwait(false);
        var models = data.Rows("models").Where(m => m.Text("visibility") == "list" &&
            m.Number<bool>("is_disabled") != true && m.Number<bool>("is_active") != false)
            .Select(m => ModelInfo.Parse(m, data.Text("default_model_slug"))).DistinctBy(m => m.Id).ToArray();
        if (models.Length == 0) throw new SdkException("No models are available to the selected plan.", "plan_no_models");
        return models;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _http.Dispose();
        _tokens = new("", null, DateTimeOffset.MinValue);
    }
}
