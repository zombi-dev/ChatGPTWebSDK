using System.Net;

namespace ChatGPTWebSdk.Protocol;

public class SdkException(string message, string code = "sdk_error", HttpStatusCode? statusCode = null) : Exception(message)
{
    public TimeSpan? RetryAfter { get; init; }
    public string Code { get; } = code;
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

public sealed class UnsupportedWebFeatureException(string feature) : SdkException(
    $"'{feature}' has no verified ChatGPT web mapping. Use the official API client or provide a capture of this web operation.",
    "unsupported_web_feature", HttpStatusCode.NotImplemented);

public enum WebChallengeStage { Unknown, Requirements, HttpAccess, DotMessage }

/// <summary>Only contains public challenge categories. No challenge payloads or headers are retained.</summary>
public sealed class WebChallengeException : SdkException
{
    public WebChallengeStage Stage { get; }
    public IReadOnlyList<string> RequiredChallenges { get; }

    public WebChallengeException(string challenge) : this(challenge switch
    {
        "cloudflare" => WebChallengeStage.HttpAccess,
        "Dot message authorization" => WebChallengeStage.DotMessage,
        _ => WebChallengeStage.Unknown
    }, [challenge]) { }

    internal WebChallengeException(WebChallengeStage stage, IReadOnlyList<string> challenges)
        : base(Describe(stage, challenges), "web_challenge_required", HttpStatusCode.Forbidden)
    {
        Stage = stage;
        RequiredChallenges = Array.AsReadOnly(challenges.ToArray());
    }

    private static string Describe(WebChallengeStage stage, IReadOnlyList<string> challenges) => stage switch
    {
        WebChallengeStage.Requirements => $"ChatGPT requires verification ({string.Join(", ", challenges)}) before generation. No turn was sent. Use Hybrid or BrowserOnly to sign in and complete verification in the visible browser, or use an authorized API backend.",
        WebChallengeStage.DotMessage => "The Dot requires message authorization. Use its normal interface or configure the authorized Dot message provider.",
        WebChallengeStage.HttpAccess => "The service requested interactive verification (cloudflare). Complete verification on ChatGPT. Check the conversation before retrying any write.",
        _ => "ChatGPT requires verification. Complete the service's interactive checks or use an authorized API backend."
    };
}

public sealed class ConversationReconciliationException() : SdkException(
    "The previous send ended without a confirmed completion. Reconcile the linked conversation before appending another message; the SDK will not retry a possibly accepted turn.",
    "conversation_reconciliation_required", HttpStatusCode.Conflict);
