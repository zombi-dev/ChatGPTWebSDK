using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.OpenAI;

/// <summary>Bearer-authenticated API roots. Supply a separate key issued by the selected provider.</summary>
public static class ApiEndpoints
{
    public static Uri OpenAI { get; } = new("https://api.openai.com/v1/");
    public static Uri Gemini { get; } = new("https://generativelanguage.googleapis.com/v1beta/openai/");
    public static Uri OpenRouter { get; } = new("https://openrouter.ai/api/v1/");
    /// <summary>Anthropic's OpenAI compatibility layer for evaluation, not its native Messages API.</summary>
    public static Uri ClaudeCompatibility { get; } = new("https://api.anthropic.com/v1/");

    /// <summary>Validate a provider API root and keep its entire path when appending operation names.</summary>
    public static Uri Normalize(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri) throw new ArgumentException("Specify an absolute provider API root.", nameof(endpoint));
        var root = endpoint.AbsoluteUri.EndsWith('/') ? endpoint : new Uri(endpoint.AbsoluteUri + "/");
        _ = HttpProtocol.RelativeUri(root, "chat/completions");
        return root;
    }
}

public enum ApiChatProtocol
{
    Responses,
    ChatCompletions
}
