using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using ChatGPTWebSdk.Plan;
using ChatGPTWebSdk.Protocol;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ChatGPTWebSdk.Tests;

// All provider responses and identities are synthetic. Only the SDK's loopback listener uses sockets.
public sealed class PlanLoginTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory();
    private string Registration => Path.Combine(_folder.FullName, "sdk-plan-registration.json");
    public void Dispose() => _folder.Delete(true);

    private static string Keys(RSA key)
    {
        var pub = key.ExportParameters(false);
        return JsonSerializer.Serialize(new { keys = new[] { new
        {
            kty = "RSA", kid = "fixture", alg = "RS256", use = "sig",
            n = Base64UrlEncoder.Encode(pub.Modulus!), e = Base64UrlEncoder.Encode(pub.Exponent!)
        } } });
    }

    private static string Identity(RSA key, string nonce, string subject = "sample", string issue = "")
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issue == "issuer" ? "https://invalid.example" : PlanAuthorization.Issuer,
            Audience = issue == "audience" ? "wrong" : "issued",
            Expires = issue == "expired" ? now.AddMinutes(-2) : now.AddMinutes(10),
            IssuedAt = now.AddMinutes(-5), NotBefore = now.AddMinutes(-5),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = issue == "subject" ? "" : subject,
                ["nonce"] = issue == "nonce" ? "wrong" : nonce,
                ["azp"] = issue == "azp" ? "wrong" : "issued"
            },
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(key) { KeyId = "fixture" }, SecurityAlgorithms.RsaSha256)
        });
    }

    [Theory, InlineData("issuer"), InlineData("audience"), InlineData("nonce"), InlineData("signature"),
        InlineData("expired"), InlineData("subject"), InlineData("azp"), InlineData("malformed")]
    public async Task InvalidIdentityNeverReturnsUnverifiedClaims(string issue)
    {
        using var key = RSA.Create(2048);
        using var other = issue == "signature" ? RSA.Create(2048) : null;
        var token = Identity(key, "synthetic", "private-fixture", issue);
        var keys = issue == "malformed" ? "not a key set" : Keys(other ?? key);
        var error = await Assert.ThrowsAsync<SdkException>(() =>
            PlanAuthorization.VerifyIdentityAsync(token, keys, "issued", "synthetic"));
        Assert.Equal("plan_identity_invalid", error.Code);
        Assert.DoesNotContain(token, error.ToString());
        Assert.DoesNotContain("private-fixture", error.ToString());
    }

    [Theory, InlineData("code=x"), InlineData("code=x&client_id=dynamic_agent_client"),
        InlineData("code=x&client_id=a&state=duplicate"), InlineData("client_id=a&code=x&%63ode=y"),
        InlineData("code=x&client_id=a&iss=https%3A%2F%2Fwrong.example"), InlineData("client_id=issued")]
    public void CallbackMustIdentifyASingleIssuedClientAndCode(string fields)
    {
        var auth = new PlanAuthorization(new(Guid.NewGuid()), 8080);
        var error = Assert.Throws<SdkException>(() => auth.Validate($"/auth/callback?state={auth.State}&{fields}"));
        Assert.Equal("plan_registration_invalid", error.Code);
    }

    [Fact]
    public void ValidateStateBeforeDenialAndDoNotReplaceAnExistingClient()
    {
        var auth = new PlanAuthorization(new(Guid.NewGuid(), "issued"), 8080);
        var prefix = $"/auth/callback?state={auth.State}&";
        Assert.Equal("plan_state_mismatch", Assert.Throws<SdkException>(() =>
            auth.Validate("/auth/callback?state=x&error=access_denied")).Code);
        Assert.Equal("plan_denied", Assert.Throws<SdkException>(() => auth.Validate(prefix + "error=access_denied")).Code);
        Assert.Throws<SdkException>(() => auth.Validate(prefix + "code=x&client_id=other"));
        Assert.Equal(("issued", "x"), auth.Validate(prefix + "code=x"));
    }

    [Theory, InlineData("null"), InlineData("{}"), InlineData("bad data"),
        InlineData("""{"Host":"119ca012-5c4f-4772-96f2-c35f1c1c72e2","Client":"dynamic_agent_client"}"""),
        InlineData("""{"Host":"119ca012-5c4f-4772-96f2-c35f1c1c72e2","Account":"broken","Client":"issued"}""")]
    public async Task InvalidRegistrationFailsBeforeOpeningBrowser(string json)
    {
        await File.WriteAllTextAsync(Registration, json);
        var failure = await Assert.ThrowsAsync<SdkException>(() =>
            ChatGptPlan.SignInAsync("Example", Registration, _ => Assert.Fail("Unexpected browser")));
        Assert.Equal("plan_registration_invalid", failure.Code);
        Assert.Equal(json, await File.ReadAllTextAsync(Registration));
    }

    [Theory, InlineData(false, null), InlineData(false, "openid"), InlineData(true, "expired"),
        InlineData(false, "chatgpt.tokens.use.direct.extra"), InlineData(true, null)]
    public void MissingOrWithdrawnPermissionRejectsUse(bool refresh, string? scope)
    {
        var grant = new JsonObject { ["scope"] = scope, ["access_token"] = "sample",
            ["token_type"] = "bearer", ["expires_in"] = 1200 };
        Assert.Equal("plan_scope_missing", Assert.Throws<SdkException>(() => ChatGptPlan.ReadTokens(grant, refresh)).Code);
    }

    private static HttpClient Loopback() => new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });

    [Fact]
    public async Task CancelPairingReleasesRegistration()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var login = ChatGptPlan.SignInWithExtensionAsync("Example", Registration, _ => ready.SetResult(), stop.Token);
        await ready.Task.WaitAsync(timeout.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => login);
        using var unlocked = File.Open(Registration + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Null((await PlanRegistration.LoadAsync(Registration, timeout.Token)).Client);
    }

    [Theory, InlineData("method"), InlineData("path"), InlineData("media"), InlineData("length"), InlineData("code"), InlineData("field")]
    public async Task InvalidPairingCannotRedirectOrConsumeTheRealCode(string invalid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var listener = PlanAuthorization.Listen(out var port);
        var auth = new PlanAuthorization(new(Guid.NewGuid()), port);
        using var browser = Loopback();
        var issued = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pairing = auth.PairAsync(listener, "Fixture", issued.SetResult, ct);
        var code = (await issued.Task.WaitAsync(ct)).Split('-', 2)[1];
        var endpoint = new Uri(auth.Callback, "/auth/extension");
        var value = invalid switch
        {
            "length" => code + "a",
            "code" => (code[0] == 'a' ? "b" : "a") + code[1..],
            _ => code
        };
        using var request = new HttpRequestMessage(invalid == "method" ? HttpMethod.Put : HttpMethod.Post,
            invalid == "path" ? new Uri(endpoint, "?extra=1") : endpoint);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            [invalid == "field" ? "next" : "pair"] = value
        });
        if (invalid == "media") request.Content.Headers.ContentType = new("text/plain");
        using var rejected = await browser.SendAsync(request, ct);
        Assert.Equal(invalid is "code" or "field" ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Null(rejected.Headers.Location);
        Assert.False(pairing.IsCompleted);
        using var valid = new FormUrlEncodedContent(new Dictionary<string, string> { ["pair"] = code });
        using var accepted = await browser.PostAsync(endpoint, valid, ct);
        await pairing.WaitAsync(ct);
        Assert.Equal(HttpStatusCode.SeeOther, accepted.StatusCode);
        Assert.True(accepted.Headers.Location == auth.Authorize("Fixture"));
    }

    [Fact]
    public async Task ConcurrentPairingDeliversOneFixedRedirectAndStillRequiresTheCallback()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var listener = PlanAuthorization.Listen(out var port);
        var auth = new PlanAuthorization(new(Guid.NewGuid()), port);
        var destination = auth.Authorize("Fixture");
        using var browser = Loopback();
        var issued = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pairing = auth.PairAsync(listener, "Fixture", issued.SetResult, ct);
        var code = (await issued.Task.WaitAsync(ct)).Split('-', 2)[1];

        async Task<HttpResponseMessage> SubmitAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(auth.Callback, "/auth/extension"));
            request.Headers.Add("X-Forwarded-Host", "untrusted.invalid");
            request.Headers.Add("X-Forwarded-Proto", "https");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["pair"] = code });
            return await browser.SendAsync(request, ct);
        }

        var first = SubmitAsync();
        var second = SubmitAsync();
        await pairing.WaitAsync(ct);
        var callback = auth.ReceiveAsync(listener, ct);
        using var a = await first;
        using var b = await second;
        var (accepted, replay) = a.StatusCode == HttpStatusCode.SeeOther ? (a, b) : (b, a);
        Assert.Equal(HttpStatusCode.SeeOther, accepted.StatusCode);
        Assert.True(accepted.Headers.Location == destination);
        Assert.True(accepted.Headers.ConnectionClose);
        Assert.Equal(0L, accepted.Content.Headers.ContentLength);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.True(replay.Headers.ConnectionClose);
        Assert.Null(replay.Headers.Location);
        Assert.False(callback.IsCompleted);

        using var valid = await browser.GetAsync(auth.Callback + $"?state={auth.State}&code=fixture&client_id=issued", ct);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        Assert.True(valid.Headers.ConnectionClose);
        Assert.Contains("Sign-in response received.", await valid.Content.ReadAsStringAsync(ct));
        Assert.Equal(("issued", "fixture"), await callback.WaitAsync(ct));
    }

    [Fact]
    public async Task PairingIsSingleUseAndReauthorizationKeepsTheAccount()
    {
        using var key = RSA.Create(2048);
        using var browser = Loopback();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        string? host = null, state = null, nonce = null, previous = null;
        foreach (var attempt in new[] { "pair", "return", "switched" })
        {
            var opened = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pairing = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            string? challenge = null, redirect = null;
            int exchanges = 0;
            using var provider = new HttpClient(new OAuthAuthenticationTests.Handler(async (req, cancellation) =>
            {
                Assert.Null(req.Headers.Authorization);
                if (req.Method == HttpMethod.Get)
                {
                    Assert.Equal(PlanAuthorization.Issuer + "/.well-known/jwks.json", req.RequestUri!.AbsoluteUri);
                    return new(HttpStatusCode.OK) { Content = new StringContent(Keys(key), Encoding.UTF8, "application/json") };
                }
                Assert.Equal(PlanAuthorization.Issuer + "/api/accounts/oauth/token", req.RequestUri!.AbsoluteUri);
                Assert.Equal(HttpMethod.Post, req.Method);
                var form = HttpUtility.ParseQueryString(await req.Content!.ReadAsStringAsync(cancellation));
                Assert.Equal("authorization_code", form["grant_type"]);
                Assert.Equal("issued", form["client_id"]);
                Assert.Equal("fixture-code", form["code"]);
                Assert.Equal(redirect, form["redirect_uri"]);
                Assert.Equal(PlanAuthorization.Resource, form["resource"]);
                Assert.Equal(challenge, Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!))));
                exchanges++;
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    scope = PlanAuthorization.Scope, access_token = "fixture-access", refresh_token = "fixture-refresh",
                    expires_in = 3600, token_type = "Bearer",
                    id_token = Identity(key, nonce!, attempt == "switched" ? "wrong" : "private-subject")
                }) };
            }));
            var login = ChatGptPlan.LoginAsync(provider, "Example client", Registration, opened.SetResult,
                ct, attempt == "pair" ? pairing.SetResult : null);
            if (attempt == "pair")
            {
                var parts = (await pairing.Task.WaitAsync(ct)).Split('-', 2);
                var endpoint = new Uri($"http://127.0.0.1:{int.Parse(parts[0])}/auth/extension");
                async Task<HttpResponseMessage> Post(string value)
                {
                    using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["pair"] = value });
                    return await browser.PostAsync(endpoint, content, ct);
                }
                using var wrong = await Post(new string('x', 22));
                Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
                using var accepted = await Post(parts[1]);
                Assert.Equal(HttpStatusCode.SeeOther, accepted.StatusCode);
                Assert.True(accepted.Headers.CacheControl?.NoStore);
                Assert.False(opened.Task.IsCompleted);
                opened.SetResult(accepted.Headers.Location!);
                using var replay = await Post(parts[1]);
                Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
            }
            var url = await opened.Task.WaitAsync(ct);
            Assert.Equal(PlanAuthorization.Issuer + "/api/accounts/authorize", url.GetLeftPart(UriPartial.Path));
            var fields = HttpUtility.ParseQueryString(url.Query);
            Assert.Equal(attempt == "pair" ? "dynamic_agent_client" : "issued", fields["client_id"]);
            Assert.Equal(attempt == "pair" ? "Example client" : null, fields["agent_name_hint"]);
            Assert.Equal("S256", fields["code_challenge_method"]);
            Assert.Equal(PlanAuthorization.Resource, fields["resource"]);
            Assert.Equal(PlanAuthorization.Scope, fields["scope"]);
            host ??= fields["ext_agent_host_id"];
            Assert.StartsWith("urn:uuid:", host);
            Assert.Equal(host, fields["ext_agent_host_id"]);
            Assert.NotEqual(state, fields["state"]);
            Assert.NotEqual(nonce, fields["nonce"]);
            state = fields["state"];
            nonce = fields["nonce"];
            redirect = fields["redirect_uri"];
            challenge = fields["code_challenge"];
            Assert.Equal("127.0.0.1", new Uri(redirect!).Host);
            using var invalid = await browser.GetAsync(redirect + "?state=bad&code=wrong", ct);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var response = await browser.GetAsync(redirect + $"?state={state}&code=fixture-code" +
                (attempt == "pair" ? "&client_id=issued" : ""), ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("fixture-code", await response.Content.ReadAsStringAsync(ct));
            if (attempt == "switched")
                Assert.Equal("plan_account_changed", (await Assert.ThrowsAsync<SdkException>(() => login)).Code);
            else
            {
                using var plan = await login;
                Assert.Equal((await PlanRegistration.LoadAsync(Registration, ct)).Account, plan.Binding);
            }
            Assert.Equal(1, exchanges);
            var saved = await File.ReadAllTextAsync(Registration, ct);
            Assert.DoesNotContain("fixture-", saved);
            Assert.DoesNotContain("private-subject", saved);
            Assert.DoesNotContain("token", saved, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(previous ??= saved, saved);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Registration));
        }
    }
}
