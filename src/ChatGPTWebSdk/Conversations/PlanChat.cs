using ChatGPTWebSdk.Plan;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Conversations;

public sealed partial class WebSession
{
    /// <summary>Explicitly choose a separate local thread using the approved ChatGPT plan.
    /// The caller owns the plan. Never imports history or credentials from the website session.</summary>
    public PlanConversation PlanChat(ChatGptPlan plan, string? thread = null, bool temporary = false)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var client = Client;
        if (client.Transport.Mode == WebExecutionMode.ExternalApi)
            throw new UnsupportedWebFeatureException("ChatGPT plan usage in ExternalApi");
        // Two tenants can use the same end-user name, thread and plan in a shared store.
        var owner = new ConversationScope(_owner.AccountId, _owner.UserId, "__sdk_plan").StorageKey;
        return plan.Chat(thread ?? _owner.ThreadId, temporary, client.Store, owner);
    }
}
