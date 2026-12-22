using System.Diagnostics;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Browser;

/// <summary>One transport owns a single browser identity. Serialize page operations, including streamed turns.</summary>
internal sealed partial class BrowserWorkspace(Uri origin, BrowserOptions options, bool confirmAccount) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private readonly string _origin = origin.GetLeftPart(UriPartial.Authority);
    private LocalWebDriver? _driver;
    private LocalWebDriver Driver => _driver ?? throw new InvalidOperationException();
    private string? _owner;
    private bool _confirmed;
    private bool _sawVerification;
    private int _disposed;
    private BrowserStage? _stage;

    private void Report(BrowserStage stage)
    {
        if (_stage == stage) return;
        _stage = stage;
        options.Report(stage);
    }

    private async Task EnterAsync(string account, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if ((_owner ??= account) != account)
                throw new SdkException("Use a separate browser client for each account.", "browser_account_mismatch");
            if (_driver != null) return;
            Report(BrowserStage.Starting);
            _driver = await LocalWebDriver.LaunchAsync(options, ct).ConfigureAwait(false);
            try { await NavigateAsync(origin, ct).ConfigureAwait(false); }
            catch
            {
                var failed = _driver;
                _driver = null;
                await failed.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        catch { _gate.Release(); throw; }
    }

    private async Task NavigateAsync(Uri url, CancellationToken ct)
    {
        if (url.GetLeftPart(UriPartial.Authority) != _origin) throw new ArgumentException("Unexpected browser origin.");
        Report(BrowserStage.Opening);
        await Driver.PostAsync("url", new { url = url.AbsoluteUri }, ct).ConfigureAwait(false);
    }

    internal async Task SignInAsync(string account, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _closing.Token);
        await EnterAsync(account, lifetime.Token).ConfigureAwait(false);
        try { await WaitForSignInAsync(lifetime.Token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private const string InspectLogin = """
        const [origin, composer] = arguments;
        if (location.origin !== origin) return 'SignInRequired';
        const visible = s => [...document.querySelectorAll(s)].some(x => x.getClientRects().length);
        if (visible('#challenge-running,#challenge-stage,iframe[src*="challenges.cloudflare.com"]') ||
            /just a moment|verify you are human|security verification/i.test(document.title)) return 'VerificationRequired';
        if (visible('[data-testid=login-button], [data-testid=signup-button], a[href^="/auth/login"]')) return 'SignInRequired';
        const profile = visible('[data-testid=profile-button],[data-testid=accounts-profile-button],[data-testid=user-menu-button],button[aria-label*="profile" i],[data-testid=profile-menu-button]');
        return profile && visible(composer) ? 'Ready' : 'Opening';
        """;

    private async Task WaitForSignInAsync(CancellationToken ct)
    {
        var timer = Stopwatch.StartNew();
        _sawVerification = false;
        while (timer.Elapsed < options.Timeout)
        {
            JsonNode raw;
            try { raw = await Driver.ScriptAsync(InspectLogin, [_origin, options.ComposerSelector], ct).ConfigureAwait(false); }
            catch (SdkException e) when (e.Code == "browser_navigation_interrupted")
            {
                // The login page is navigating. Only repeat the passive status check.
                await Task.Delay(650, ct).ConfigureAwait(false);
                continue;
            }
            catch (SdkException e) when (e.Code.StartsWith("browser_", StringComparison.Ordinal))
            {
                // A failing status read does not establish a challenge or a successful sign-in.
                throw new BrowserInteractionException(_stage ?? BrowserStage.Opening,
                    "Could not confirm sign-in before submission. " + e.Message, e.Code);
            }
            var stage = Enum.Parse<BrowserStage>(raw.GetValue<string>());
            if (stage == BrowserStage.VerificationRequired) _sawVerification = true;
            if (stage == BrowserStage.SignInRequired) _confirmed = false;
            if (stage == BrowserStage.Ready)
            {
                if (confirmAccount && !_confirmed)
                {
                    Report(BrowserStage.ConfirmAccount);
                    await ConfirmAsync(ct).ConfigureAwait(false);
                    _confirmed = true;
                    continue;
                }
                Report(stage);
                return;
            }
            Report(stage);
            await Task.Delay(TimeSpan.FromMilliseconds(650), ct).ConfigureAwait(false);
        }
        if (_sawVerification && _stage == BrowserStage.Opening) Report(BrowserStage.VerificationRequired);
        throw TimeoutFailure();
    }

    private BrowserInteractionException TimeoutFailure() => new(_stage ?? BrowserStage.Opening, _stage switch
    {
        BrowserStage.SignInRequired => "Sign in to ChatGPT in the visible browser. No prompt has been submitted.",
        BrowserStage.VerificationRequired => "Complete verification in the browser. If the service blocks this browser, use a supported API client.",
        BrowserStage.ConfirmAccount => "Confirm the browser is signed in to the same account as the native client.",
        _ => "ChatGPT did not present the required controls. Check login, page loading, language and browser selectors."
    }, "browser_interaction_timeout");

    // The user must explicitly pair a native account with a browser login. Never inspect authentication storage.
    private async Task ConfirmAsync(CancellationToken ct)
    {
        const string confirm = """
            if (location.origin !== arguments[0]) return 'invalid';
            if (!document.querySelector('#cgweb-pair')) {
              const dialog = document.createElement('dialog');
              dialog.id = 'cgweb-pair';
              dialog.style.cssText = 'margin:auto;padding:24px;border:1px solid #888;border-radius:14px;max-width:440px;background:white;color:black';
              dialog.textContent = 'ChatGPT Web SDK · Hybrid — Check your profile. Are you signed in to the same account and workspace as the native client?';
              for (const [label,value] of [['Use this account','ok'],['Cancel','cancel']]) {
                const b = document.createElement('button');
                b.style.cssText = 'display:inline-block;margin:18px 12px 0 0;border:1px solid #555;border-radius:8px;padding:8px';
                b.textContent = label;
                b.addEventListener('click', e => { if (e.isTrusted) dialog.dataset.choice = value; });
                dialog.append(b);
              }
              document.body.append(dialog);
              dialog.show();
            }
            const dialog = document.querySelector('#cgweb-pair');
            const choice = dialog.dataset.choice;
            if (choice) dialog.remove();
            return choice || 'wait';
            """;
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < options.Timeout)
        {
            var status = await Driver.ScriptAsync(confirm, [_origin], ct).ConfigureAwait(false);
            if (status.GetValue<string>() == "ok") return;
            if (status.GetValue<string>() != "wait") throw new SdkException("Browser account pairing was declined.", "browser_account_declined");
            await Task.Delay(500, ct).ConfigureAwait(false);
        }
        throw TimeoutFailure();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _closing.CancelAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { if (_driver != null) await _driver.DisposeAsync().ConfigureAwait(false); }
        finally { _gate.Release(); _closing.Dispose(); }
    }
}
