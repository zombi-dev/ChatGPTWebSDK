using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;

namespace ChatGPTWebSdk.Web;

public sealed partial class ChatGptWebClient
{
    /// <summary>Verify one turn the user submitted in their own browser. Performs a single logical history read and no remote writes.</summary>
    public async Task<WebChatResult> ConfirmBrowserTurnAsync(ConversationScope scope, string code, string expectedText,
        string? expectedModel = null, string? expectedEffort = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedText);
        if (Transport.Mode != WebExecutionMode.Hybrid)
            throw new UnsupportedWebFeatureException("confirmation of a user-submitted chat outside Hybrid");
        var chat = ChatCode.Parse(code);
        if (chat.Kind != ChatKind.Conversation) throw new ArgumentException("Use a private conversation URL or chat ID.", nameof(code));
        await using var operation = await Store.AcquireAsync(new(scope.AccountId, scope.UserId, "__sdk_operation_" + scope.StorageKey), ct).ConfigureAwait(false);
        await using var lease = await LeaseAsync(scope, false, ct).ConfigureAwait(false);
        var state = lease.State;
        if (state.RequiresReconciliation) throw new ConversationReconciliationException();
        if (state.VisibleHistory != null || state.McpExecutions.Count != 0)
            throw new UnsupportedWebFeatureException("manual browser confirmation during a mediated tool conversation");
        if (state.ConversationId != null && state.ConversationId != chat.Id) throw Mismatch();

        var remote = await Transport.GetConversationAsync(scope.AccountId, chat.Id, ct).ConfigureAwait(false);
        if ((remote.Text("conversation_id") ?? remote.Text("id")) != chat.Id || remote.Number<bool>("is_temporary_chat") == true)
            throw Mismatch();
        var branch = Branch(remote);
        var imported = new ConversationState { Scope = scope };
        ImportBranch(imported, remote, chat.Id);
        if (imported.GizmoId != null || state.GizmoId != null || imported.History.Count != state.History.Count + 2 ||
            !imported.History.Take(state.History.Count).Select(m => (m.Id, m.Role, m.Text))
                .SequenceEqual(state.History.Select(m => (m.Id, m.Role, m.Text))))
            throw Mismatch();
        var user = imported.History[^2];
        var answer = imported.History[^1];
        if (user.Role != "user" || user.Text != expectedText || user.Content != null || answer.Role != "assistant" ||
            string.IsNullOrWhiteSpace(answer.Text) || answer.Content != null) throw Mismatch();
        var inputIndex = branch.FindIndex(n => n["message"].Text("id") == user.Id);
        if (inputIndex < 0 || branch[inputIndex]["message"]?["metadata"]?["attachments"] is System.Text.Json.Nodes.JsonArray { Count: > 0 } ||
            state.ConversationId != null &&
            !branch.Take(inputIndex).Any(n => ReferenceEquals(n, remote["mapping"]?[state.ParentMessageId]))) throw Mismatch();
        var reply = branch.LastOrDefault(n => n["message"].Text("id") == answer.Id)?["message"];
        if (reply == null || reply.Text("status") != "finished_successfully" || reply.Number<bool>("end_turn") != true ||
            reply.Text("recipient") is not (null or "all") || reply.Text("channel") is not (null or "final"))
            throw new SdkException("No completed final reply was confirmed. Check the conversation before reading again.", "remote_generation_incomplete");

        var metadata = reply["metadata"];
        string? model = metadata.Text("model_slug");
        if (expectedModel != null && expectedModel != model || expectedEffort != null && expectedEffort != metadata.Text("thinking_effort"))
            throw new SdkException("The response metadata does not confirm the requested model or effort.", "browser_selection_unconfirmed");

        var response = new WebResponseRecord("resp_web_" + Guid.NewGuid().ToString("N"), chat.Id, answer.Id, model ?? "unknown",
            answer.Text, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), state.LastResponseId, [user]);
        await Store.ClaimRemoteConversationAsync(scope, chat.Id, ct).ConfigureAwait(false);
        state.ConversationId = chat.Id;
        state.ConversationOrigin = imported.ConversationOrigin;
        state.ParentMessageId = imported.ParentMessageId;
        state.TemporaryChat = false;
        state.History.AddRange([user, answer]);
        state.LastResponseId = response.Id;
        state.Responses.Add(response);
        await lease.SaveAsync(CancellationToken.None).ConfigureAwait(false);
        if (Store is IResponseScopeIndex index)
            await index.RecordResponseScopeAsync(scope, response.Id, CancellationToken.None).ConfigureAwait(false);
        return new(response);

        static SdkException Mismatch() => new("The chat does not contain exactly one matching turn after the linked history. No messages were sent or imported.", "browser_turn_mismatch");
    }
}
