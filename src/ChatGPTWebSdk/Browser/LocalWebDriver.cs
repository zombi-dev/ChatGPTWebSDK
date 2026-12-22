using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Browser;

/// <summary>Minimal W3C WebDriver client. No remote endpoint, attached tabs, network log or cookie APIs.</summary>
internal sealed class LocalWebDriver : IAsyncDisposable
{
    internal const string ElementKey = "element-6066-11e4-a52e-4f735466cecf";
    private readonly Process _process;
    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ActivityHeadersPropagator = null
    }) { Timeout = TimeSpan.FromSeconds(45), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
    private string? _session;

    private LocalWebDriver(Process process) => _process = process;

    internal static async Task<LocalWebDriver> LaunchAsync(BrowserOptions options, CancellationToken ct)
    {
        var start = new ProcessStartInfo(options.DriverPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, ArgumentList = { "--port=0" }
        };
        // Browser children never need the application’s API keys or proxy configuration.
        foreach (var key in start.Environment.Keys.Where(k =>
                     k.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase) ||
                     k.StartsWith("CHATGPT_", StringComparison.OrdinalIgnoreCase) ||
                     k.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        var process = new Process { StartInfo = start };
        var port = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) =>
        {
            const string prefix = "ChromeDriver was started successfully on port ";
            if (e.Data is null) port.TrySetResult(0);
            else if (e.Data.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(e.Data.AsSpan(prefix.Length).TrimEnd('.'), CultureInfo.InvariantCulture, out var number))
                port.TrySetResult(number);
        };
        try
        {
            if (!process.Start()) throw Startup();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or SdkException)
        { process.Dispose(); throw Startup(); }
        var driver = new LocalWebDriver(process);
        try
        {
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            int local = await port.Task.WaitAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
            if (local is < 1 or > 65535 || process.HasExited) throw Startup();
            driver._http.BaseAddress = new($"http://127.0.0.1:{local}/");
            var args = new List<string> { "--remote-debugging-pipe", "--no-first-run", "--no-default-browser-check" };
            if (options.Acceleration == BrowserAcceleration.Software) args.Add("--disable-gpu");
            if (options.HeadlessTest) args.Add("--headless");
            var chrome = new Dictionary<string, object> { ["args"] = args };
            if (options.ExecutablePath != null) chrome["binary"] = options.ExecutablePath;
            var capabilities = new Dictionary<string, object>
            {
                ["browserName"] = "chrome", ["goog:chromeOptions"] = chrome, ["pageLoadStrategy"] = "eager",
                ["unhandledPromptBehavior"] = "ignore",
                ["timeouts"] = new { pageLoad = 40000, script = 30000 }
            };
            var result = await driver.CallAsync(HttpMethod.Post, "session", new { capabilities = new { alwaysMatch = capabilities } }, ct).ConfigureAwait(false);
            driver._session = JsonFields.Identifier(result.Required("sessionId"));
            return driver;
        }
        catch (Exception e)
        {
            await driver.DisposeAsync().ConfigureAwait(false);
            if (e is OperationCanceledException && ct.IsCancellationRequested) throw;
            throw Startup();
        }
    }

    private static BrowserInteractionException Startup() => new(BrowserStage.Starting,
        "Could not start a visible Chromium session. Install a matching recent ChromeDriver and Chrome or Chromium, check the display and set DriverPath or ExecutablePath if needed.", "browser_start_failed");

    internal Task<JsonNode?> PostAsync(string path, object data, CancellationToken ct) =>
        CallAsync(HttpMethod.Post, $"session/{_session}/{path}", data, ct);

    internal async Task<JsonNode> ScriptAsync(string script, object?[] args, CancellationToken ct, bool asyncScript = false)
    {
        var value = await PostAsync(asyncScript ? "execute/async" : "execute/sync", new { script, args }, ct).ConfigureAwait(false);
        return value ?? throw new SdkException("The browser page changed during a command. Check the visible window.", "browser_navigation_interrupted");
    }

    private async Task<JsonNode?> CallAsync(HttpMethod method, string path, object? data, CancellationToken ct)
    {
        try
        {
            if (_process.HasExited) throw Closed();
            using var request = new HttpRequestMessage(method, path);
            if (data != null)
            {
                // Some driver builds do not read chunked request bodies.
                request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(data));
                request.Content.Headers.ContentType = new("application/json");
            }
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            var frame = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var value = frame?["value"];
            if (frame == null || !frame.ContainsKey("value")) throw JsonFields.Invalid();
            if (response.IsSuccessStatusCode) return value;
            // Driver messages can contain a dialog's contents and URLs. Only use known error classes.
            throw value.Text("error") switch
            {
                "invalid session id" or "no such window" => Closed(),
                "unexpected alert open" => new SdkException("A browser dialog is blocking interaction. Review it in the visible window.", "browser_dialog_open"),
                "javascript error" => new SdkException("The page could not be inspected. Check the configured selectors and visible page.", "browser_script_failed"),
                "script timeout" or "timeout" => new SdkException("The browser command timed out. Check the page before continuing.", "browser_command_timeout"),
                _ => new SdkException("The browser command failed. Check the visible page for an unexpected dialog, navigation or a changed control.", "browser_command_failed")
            };
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException || e is OperationCanceledException && !ct.IsCancellationRequested)
        { throw Closed(); }
    }

    private static SdkException Closed() => new("The local browser is unavailable. Start a new session and check any pending turn before sending again.", "browser_disconnected");

    public async ValueTask DisposeAsync()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (_session != null && !_process.HasExited)
                await CallAsync(HttpMethod.Delete, $"session/{_session}", null, stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SdkException or OperationCanceledException) { /* Close only the process tree we launched. */ }
        finally
        {
            _http.Dispose();
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync().ConfigureAwait(false);
            }
            finally { _process.Dispose(); }
        }
    }
}
