using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Conversations;

public sealed record ChatAttachment(string? Id, string? Name, string? MimeType, long? Size)
{
    public override string ToString() => nameof(ChatAttachment);
}

public sealed record ChatHistoryMessage(string Id, string Role, string Text, string? Model, string? Effort,
    string? Status, bool? HasVersions, IReadOnlyList<ChatAttachment> Attachments)
{
    public override string ToString() => nameof(ChatHistoryMessage);
}

public sealed record ChatWindow(string ConversationId, string? CurrentNode, string? Origin,
    bool? Starred, bool? ReadOnly, IReadOnlyList<ChatHistoryMessage> Messages, string? StartCursor, string? EndCursor,
    bool? HasPreviousPage, bool? HasNextPage)
{
    public override string ToString() => $"{nameof(ChatWindow)} ({Messages.Count} messages)";

    /// <summary>Read a window of visible chat text. A partial window never replaces the local conversation graph.</summary>
    public static ChatWindow FromWeb(JsonNode data, string expectedId)
    {
        if (data.Required("conversation_id") != expectedId)
            throw new SdkException("Conversation window belongs to another chat.", "conversation_mismatch");
        var page = data["page_info"];
        var messages = new List<ChatHistoryMessage>();
        foreach (var message in data.Rows("messages").OfType<JsonObject>())
        {
            var metadata = message["metadata"] as JsonObject;
            var role = message["author"].Text("role");
            if (role is not ("user" or "assistant") || message.Text("channel") is not (null or "final") ||
                message.Text("recipient") is not (null or "all") || metadata.Number<bool>("is_visually_hidden_from_conversation") == true ||
                message["content"] is not JsonObject content || content.Text("content_type") is not ("text" or "multimodal_text"))
                continue;
            var text = string.Concat(content.Rows("parts").OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null));
            var attachments = (metadata?["attachments"] as JsonArray ?? []).OfType<JsonObject>().Select(a =>
                new ChatAttachment(a.Text("id") ?? a.Text("file_id"), a.Text("name"), a.Text("mime_type"), a.Number<long>("size"))).ToArray();
            messages.Add(new(message.Required("id"), role, text, metadata.Text("model_slug"), metadata.Text("thinking_effort"),
                message.Text("status"), message.Number<bool>("has_versions") ?? metadata.Number<bool>("has_versions"), attachments));
        }
        return new(expectedId, data.Text("current_node"), data.Text("conversation_origin"), data.Number<bool>("is_starred"),
            data.Number<bool>("is_read_only"), messages, page.Text("start_cursor"), page.Text("end_cursor"),
            page.Number<bool>("has_previous_page"), page.Number<bool>("has_next_page"));
    }
}

public sealed record ChatEditRevision(string HistoryRevision, string ParentMessageId)
{
    public override string ToString() => nameof(ChatEditRevision);
}

public sealed partial class WebConversation
{
    private async Task<ConversationState> LinkedAsync(CancellationToken ct)
    {
        var state = await GetStateAsync(ct).ConfigureAwait(false);
        if (state.ConversationId == null) throw new SdkException("Link or start a chat first.", "conversation_required");
        if (state.TemporaryChat == true) throw new UnsupportedWebFeatureException("persistent history for temporary chats");
        return state;
    }

    public async Task<ChatWindow> GetWindowAsync(int numTurns = 10, CancellationToken ct = default)
    {
        var state = await LinkedAsync(ct).ConfigureAwait(false);
        var data = await _session.Client.Transport.GetConversationTurnsAsync(Scope.AccountId, state.ConversationId!, numTurns,
            includeHasVersions: true, ct: ct).ConfigureAwait(false);
        return ChatWindow.FromWeb(data ?? throw JsonFields.Invalid(), state.ConversationId!);
    }

    public async Task<string> GetStreamStatusAsync(CancellationToken ct = default)
    {
        var state = await LinkedAsync(ct).ConfigureAwait(false);
        var transport = _session.Client.Transport;
        var data = await transport.SendJsonAsync(Scope.AccountId, HttpMethod.Get,
            transport.ConversationPath(state.ConversationId!) + "/stream_status", ct: ct).ConfigureAwait(false);
        return data.Required("status");
    }

    /// <summary>Read the service's revision snapshot. Does not replace or edit a message.</summary>
    public async Task<ChatEditRevision> GetEditRevisionAsync(string userMessageId, CancellationToken ct = default)
    {
        var state = await LinkedAsync(ct).ConfigureAwait(false);
        if (state.RequiresReconciliation) throw new ConversationReconciliationException();
        if (!state.History.Any(m => m.Role == "user" && m.Id == userMessageId))
            throw new ArgumentException("Choose a user message on this branch.", nameof(userMessageId));
        var transport = _session.Client.Transport;
        var path = transport.ConversationPath(state.ConversationId!) + $"/messages/{JsonFields.Identifier(userMessageId)}/edit-revision" +
            $"?expected_current_node={Uri.EscapeDataString(state.ParentMessageId)}&mode=replace_latest";
        var data = await transport.SendJsonAsync(Scope.AccountId, HttpMethod.Get, path, ct: ct).ConfigureAwait(false);
        return new(data.Required("history_revision"), data.Required("parent_message_id"));
    }

    public Task StarAsync(bool starred = true, CancellationToken ct = default) =>
        _session.Client.StarConversationAsync(Scope, starred, ct);
}
