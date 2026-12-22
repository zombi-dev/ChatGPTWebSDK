using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatGPTWebSdk.Protocol;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ChatGPTWebSdk.Plan;

/// <summary>A reusable local OAuth registration. Access, ID and refresh tokens stay in process memory.</summary>
internal sealed record PlanRegistration(Guid Host, string? Client = null, string? Account = null)
{
    public override string ToString() => "PlanRegistration";

    internal static async Task<PlanRegistration> LoadAsync(string file, CancellationToken ct)
    {
        if (!File.Exists(file))
        {
            var registration = new PlanRegistration(Guid.NewGuid());
            await registration.SaveAsync(file, ct, false).ConfigureAwait(false);
            return registration;
        }
        using var source = File.OpenRead(file);
        if (source.Length > 4096) throw Invalid();
        PlanRegistration? value;
        try { value = await JsonSerializer.DeserializeAsync<PlanRegistration>(source, cancellationToken: ct).ConfigureAwait(false); }
        catch (JsonException) { throw Invalid(); }
        if (value == null || value.Host == Guid.Empty || value.Client != null && !IsClient(value.Client) ||
            value.Account != null && (value.Client == null || value.Account.Length != 64 || !value.Account.All(char.IsAsciiHexDigit)))
            throw Invalid();
        return value;
    }

    internal static bool IsClient(string? id) =>
        id is { Length: > 0 and <= 256 } and not "dynamic_agent_client" &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal async Task SaveAsync(string file, CancellationToken ct, bool overwrite = true)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            await using (var output = new FileStream(temp, options))
                await JsonSerializer.SerializeAsync(output, this, cancellationToken: ct).ConfigureAwait(false);
            File.Move(temp, file, overwrite);
        }
        finally { File.Delete(temp); }
    }

    internal static SdkException Invalid() => new("Invalid ChatGPT plan registration or callback.", "plan_registration_invalid");
}

internal sealed class PlanAuthorization
{
    internal const string Issuer = "https://auth.openai.com";
    internal const string Resource = "https://api.openai.com/v1";
    internal const string Permission = "chatgpt.tokens.use.direct";
    internal const string Scope = "openid profile email offline_access resource.invoke " + Permission;
    private static string Random() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
    internal string State { get; } = Random();
    internal string Nonce { get; } = Random();
    internal string Verifier { get; } = Random();
    internal Uri Callback { get; }
    private readonly PlanRegistration _registration;

    internal PlanAuthorization(PlanRegistration registration, int port)
    {
        _registration = registration;
        Callback = new($"http://127.0.0.1:{port}/auth/callback");
    }

    internal Uri Authorize(string name)
    {
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = _registration.Client ?? "dynamic_agent_client",
            ["ext_agent_host_id"] = "urn:uuid:" + _registration.Host.ToString("D"),
            ["response_type"] = "code", ["redirect_uri"] = Callback.AbsoluteUri,
            ["scope"] = Scope, ["resource"] = Resource, ["state"] = State, ["nonce"] = Nonce,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)))
        };
        if (_registration.Client == null) fields.Add("agent_name_hint", name);
        return new(Issuer + "/api/accounts/authorize?" + string.Join("&",
            fields.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value))));
    }

    internal (string Client, string Code) Validate(string raw)
    {
        if (!raw.StartsWith("/auth/callback?", StringComparison.Ordinal)) throw PlanRegistration.Invalid();
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in raw["/auth/callback?".Length..].Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !fields.TryAdd(WebUtility.UrlDecode(pair[0]), WebUtility.UrlDecode(pair[1])))
                throw PlanRegistration.Invalid();
        }
        if (!fields.TryGetValue("state", out var state) ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(State)))
            throw new SdkException("Sign-in state did not match.", "plan_state_mismatch");
        if (fields.TryGetValue("iss", out var issuer) && issuer != Issuer) throw PlanRegistration.Invalid();
        if (fields.ContainsKey("error")) throw new SdkException("ChatGPT sign-in was declined or unavailable.", "plan_denied");
        var id = fields.TryGetValue("client_id", out var issued) ? issued : _registration.Client;
        if (!PlanRegistration.IsClient(id) || _registration.Client != null && id != _registration.Client ||
            !fields.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code)) throw PlanRegistration.Invalid();
        return (id!, code);
    }

    internal static async Task<string> VerifyIdentityAsync(string token, string jwks, string client, string nonce)
    {
        try
        {
            var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
            {
                ValidIssuer = Issuer, ValidateIssuer = true, ValidAudience = client, ValidateAudience = true,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidateLifetime = true, RequireExpirationTime = true, ClockSkew = TimeSpan.FromSeconds(30),
                RequireSignedTokens = true, ValidateIssuerSigningKey = true, ValidAlgorithms = ["RS256"],
                IssuerSigningKeys = new JsonWebKeySet(jwks).GetSigningKeys(), TryAllIssuerSigningKeys = false
            }).ConfigureAwait(false);
            if (result.IsValid && result.SecurityToken is JsonWebToken jwt &&
                jwt.TryGetPayloadValue<string>("nonce", out var actual) && actual == nonce &&
                !string.IsNullOrWhiteSpace(jwt.Subject) &&
                (jwt.TryGetPayloadValue<string>("azp", out var party) ? party == client : jwt.Audiences.Count() == 1))
                return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(client + "\n" + jwt.Subject)));
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException or JsonException or FormatException)
        { /* Never return the untrusted token or validation details to the caller. */ }
        throw new SdkException("Could not verify the identity returned by ChatGPT.", "plan_identity_invalid");
    }

    internal static void OpenBrowser(Uri uri)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        { throw new SdkException("Open your default browser and restart ChatGPT sign-in.", "plan_browser_failed"); }
    }

    private static HttpListenerResponse PrepareResponse(HttpListenerContext context)
    {
        var response = context.Response;
        // Each step closes its response. Do not advertise a reusable connection to a queued POST.
        response.KeepAlive = false;
        response.ContentLength64 = 0;
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
        return response;
    }

    // A normal form POST opens a new tab. The extension never sees the authorization URL,
    // callback, tokens, or prompts. Only this process can choose the redirect destination.
    internal async Task PairAsync(HttpListener listener, string name, Action<string> showCode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Freeze the OAuth request from trusted local state before accepting a pairing request.
        // Request metadata can only reject input. The single-use code gates delivery of this URL.
        var destination = Authorize(name).AbsoluteUri;
        var key = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16));
        showCode(FormattableString.Invariant($"{Callback.Port}-{key}"));
        var expected = Encoding.ASCII.GetBytes("pair=" + key);
        while (true)
        {
            var context = await listener.GetContextAsync().WaitAsync(ct).ConfigureAwait(false);
            using var response = PrepareResponse(context);
            var request = context.Request;
            if (request.HttpMethod != "POST" || request.RawUrl != "/auth/extension" ||
                request.UserHostName != Callback.Authority || !IPAddress.IsLoopback(request.RemoteEndPoint.Address) ||
                request.ContentType != "application/x-www-form-urlencoded" || request.ContentLength64 != expected.Length)
            { response.StatusCode = 400; continue; }
            var bytes = new byte[expected.Length];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            try { await request.InputStream.ReadExactlyAsync(bytes, deadline.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or HttpListenerException || e is OperationCanceledException && !ct.IsCancellationRequested)
            { response.StatusCode = 400; continue; }
            if (!CryptographicOperations.FixedTimeEquals(bytes, expected))
            { response.StatusCode = 403; continue; }
            ct.ThrowIfCancellationRequested();
            response.StatusCode = 303;
            response.RedirectLocation = destination;
            return;
        }
    }

    // Bind before opening the browser. No external interfaces, forwarded hosts or URL logging.
    internal async Task<(string Client, string Code)> ReceiveAsync(HttpListener listener, CancellationToken ct)
    {
        while (true)
        {
            var context = await listener.GetContextAsync().WaitAsync(ct).ConfigureAwait(false);
            using var response = PrepareResponse(context);
            if (context.Request.HttpMethod != "GET" || context.Request.UserHostName != Callback.Authority ||
                !IPAddress.IsLoopback(context.Request.RemoteEndPoint.Address) ||
                context.Request.RawUrl is not { Length: < 16384 } url || !url.StartsWith("/auth/callback?", StringComparison.Ordinal))
            { response.StatusCode = 400; continue; }
            (string Client, string Code) result;
            try { result = Validate(url); }
            catch (SdkException ex) when (ex.Code is "plan_state_mismatch" or "plan_registration_invalid")
            { response.StatusCode = 400; continue; }
            catch { response.StatusCode = 403; throw; }
            var page = Encoding.UTF8.GetBytes("Sign-in response received. Return to your application to check authorization. You can close this tab.");
            response.ContentType = "text/plain; charset=utf-8";
            response.ContentLength64 = page.Length;
            await response.OutputStream.WriteAsync(page, ct).ConfigureAwait(false);
            return result;
        }
    }

    internal static HttpListener Listen(out int port)
    {
        for (int i = 0; i < 5; i++)
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/auth/");
            try { listener.Start(); return listener; }
            catch (HttpListenerException) { listener.Close(); }
        }
        throw new SdkException("Could not open a local OAuth callback on 127.0.0.1.", "plan_listener_failed");
    }
}
