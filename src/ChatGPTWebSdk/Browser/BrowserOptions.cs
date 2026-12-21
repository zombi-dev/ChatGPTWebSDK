using System.Text.Json.Serialization;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Browser;

public enum BrowserAcceleration { Automatic, Hardware, Software }

public enum BrowserStage
{
    Starting, Opening, SignInRequired, VerificationRequired, ConfirmAccount, Ready,
    SelectModel, SelectReasoning, Uploading, Submitting, Streaming, Completed, Stopping, StopUnconfirmed
}

/// <summary>Settings for a visible, isolated browser owned by this client. No login data is imported or exported.</summary>
public class BrowserOptions
{
    /// <summary>Allow the textual MCP manifest, calls and results to appear in the site's chat history.</summary>
    public bool AllowVisibleMcp { get; init; }
    public string DriverPath { get; init; } = "chromedriver";
    public string? ExecutablePath { get; init; }
    public BrowserAcceleration Acceleration { get; init; } = BrowserAcceleration.Automatic;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);
    public string ComposerSelector { get; init; } = "#prompt-textarea, [contenteditable=true][role=textbox]";
    public string SendButtonSelector { get; init; } = "[data-testid=send-button], button[aria-label='Send prompt']";
    [JsonIgnore] public Action<BrowserStage>? StageChanged { get; init; }
    [JsonIgnore] public Action<string>? Progress { get; init; }

    // Only loopback integration tests run without a display. Live verification must be interactive.
    internal bool HeadlessTest { get; init; }

    internal void Validate(Uri origin)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 ||
            origin.PathAndQuery != "/" || origin.Fragment.Length != 0 ||
            !origin.IsLoopback && (origin.Scheme != "https" || origin.IdnHost != "chatgpt.com" || !origin.IsDefaultPort))
            throw new ArgumentException("Browser modes require https://chatgpt.com/ or a loopback test origin.");
        if (HeadlessTest && !origin.IsLoopback) throw new ArgumentException("Headless fixtures require loopback.");
        if (string.IsNullOrWhiteSpace(DriverPath) || ExecutablePath != null && !Path.IsPathFullyQualified(ExecutablePath) ||
            !Enum.IsDefined(Acceleration) || Timeout <= TimeSpan.Zero || Timeout > TimeSpan.FromHours(2) ||
            ResponseTimeout <= TimeSpan.Zero || ResponseTimeout > TimeSpan.FromHours(2) ||
            PollInterval < TimeSpan.FromMilliseconds(50) || PollInterval > TimeSpan.FromSeconds(5) ||
            string.IsNullOrWhiteSpace(ComposerSelector) || string.IsNullOrWhiteSpace(SendButtonSelector))
            throw new ArgumentException("Invalid browser executable, rendering, timeout, polling or selector settings.");
    }

    internal void Report(BrowserStage stage)
    {
        StageChanged?.Invoke(stage);
        Progress?.Invoke(stage.ToString());
    }
}

/// <summary>Compatibility name for migrated browser configuration. No challenge tokens are captured.</summary>
public sealed class BrowserSentinelOptions : BrowserOptions { }

public sealed class BrowserInteractionException(BrowserStage stage, string message, string code)
    : SdkException(message, code)
{
    public BrowserStage Stage { get; } = stage;
}
