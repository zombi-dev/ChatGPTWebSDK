using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;

namespace ChatGPTWebSdk.Web;

public sealed partial class ChatGptWebClient
{
    private async Task<WebStreamUpdate> FollowHandoffAsync(ConversationState state, WebStreamDecoder decoder, CancellationToken ct)
    {
        var (reads, interval) = Transport.HandoffPolicy;
        var id = state.ConversationId ?? throw JsonFields.Invalid();
        for (int attempt = 0; attempt < reads; attempt++)
        {
            if (attempt > 0) await Task.Delay(interval, ct).ConfigureAwait(false);
            var remote = await Transport.GetConversationAsync(state.Scope.AccountId, id, ct).ConfigureAwait(false);
            if (remote.Text("conversation_id") != id || remote.Text("id") is { } other && other != id ||
                remote.Number<bool>("is_temporary_chat") == true && state.TemporaryChat != true)
                throw new SdkException("Unexpected conversation during handoff.", "conversation_mismatch");

            var latest = Branch(remote)[^1]["message"];
            if (latest == null) continue;
            if (latest["metadata"].Text("turn_exchange_id") != state.PendingTurnExchangeId) continue;
            if (latest.Text("status") is "failed" or "cancelled" or "interrupted")
                throw new SdkException("The handed-off response did not complete.", "web_generation_error");
            if (latest.Number<bool>("end_turn") != true || latest.Text("status") != "finished_successfully") continue;
            VerifyPendingBranch(state, remote);
            return decoder.FinishHandoff(latest);
        }
        throw new ConversationReconciliationException();
    }
}
