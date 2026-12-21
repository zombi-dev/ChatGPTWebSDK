using System.Diagnostics.CodeAnalysis;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Conversations;

public enum ChatKind { Conversation, Share, Dot }

/// <summary>A validated resource reference. A share is a read-only snapshot, never a conversation binding.</summary>
public sealed record ChatCode
{
    public ChatKind Kind { get; }
    public string Id { get; }
    private ChatCode(ChatKind kind, string id) => (Kind, Id) = (kind, id);
    public override string ToString() => $"ChatCode ({Kind})";
    public Uri Url => new("https://chatgpt.com/" + (Kind switch
        { ChatKind.Share => "share/", ChatKind.Dot => "dots/", _ => "c/" }) + Uri.EscapeDataString(Id));

    public static ChatCode Parse(string value) => TryParse(value, out var code) ? code :
        throw new FormatException("Expected a ChatGPT conversation ID or HTTPS conversation, share or Dot link.");

    public static bool TryParse(string? value, [NotNullWhen(true)] out ChatCode? code)
    {
        code = null;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(char.IsControl) || value.Contains('\\')) return false;
        value = value.Trim();
        static bool Valid(string s) => s.Length is > 0 and <= 256 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
        if (Valid(value)) { code = new(ChatKind.Conversation, value); return true; }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.IdnHost is not ("chatgpt.com" or "chat.openai.com") || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        var raw = value.Split('?', '#')[0];
        if (raw.Contains('%') || raw.Contains('@') || raw.Contains("/.", StringComparison.Ordinal)) return false;
        string[] segments = uri.AbsolutePath[1..].TrimEnd('/').Split('/');
        code = segments switch
        {
            ["share", var id] when Valid(id) => new(ChatKind.Share, id),
            ["c", var id] when Valid(id) => new(ChatKind.Conversation, id),
            ["g", var g, "c", var id] when Valid(g) && Valid(id) => new(ChatKind.Conversation, id),
            ["dots", var id] when id.Length <= 256 && id.Split('~') is { Length: <= 2 } parts && parts.All(Valid) => new(ChatKind.Dot, id),
            _ => null
        };
        return code is not null;
    }
}
