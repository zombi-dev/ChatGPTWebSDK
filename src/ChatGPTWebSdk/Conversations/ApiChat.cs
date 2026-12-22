using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Storage;

namespace ChatGPTWebSdk.Conversations;

public sealed partial class WebSession
{
    /// <summary>Explicitly select a caller-owned API session. Only the local account, user and thread scope
    /// is shared. Website credentials and messages are never copied to this provider.</summary>
    public ApiChat ApiChat(ApiSession api, string model, string? thread = null, bool temporary = false,
        ApiChatProtocol? protocol = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _ = Client;
        var owner = new ConversationScope(_owner.AccountId, _owner.UserId, thread ?? _owner.ThreadId);
        return api.OpenChat(model, new ConversationScope("web", owner.StorageKey), temporary, protocol);
    }
}
