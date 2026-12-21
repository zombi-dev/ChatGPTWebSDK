using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Browser;

internal sealed class BrowserTurn
{
    private readonly BrowserWorkspace _workspace;
    internal string Account { get; }
    internal string? File { get; }
    internal string? Conversation { get; }
    internal string? Gizmo { get; }
    internal string? Parent { get; }
    internal bool Temporary { get; }
    internal string Model { get; }
    internal string? Effort { get; }
    internal string Text { get; }
    internal int Limit { get; }
    internal string? UserMessageId { get; set; }
    internal bool MayHaveSubmitted { get; set; }
    private int _started;

    internal BrowserTurn(BrowserWorkspace workspace, string account, JsonObject body, string? file, int limit)
    {
        (_workspace, Account, File, Limit) = (workspace, account, file, limit);
        if (body.Text("action") != "next" || body["messages"] is not JsonArray { Count: 1 } items ||
            items[0] is not JsonObject message || message["author"].Text("role") != "user" ||
            message["content"]?["parts"] is not JsonArray { Count: 1 } parts ||
            parts[0] is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
            throw new UnsupportedWebFeatureException("browser turn without one text input");
        if (message["metadata"] is JsonObject fields && fields.Any(field =>
            field.Key != "attachments" || field.Value is not JsonArray { Count: 0 }) || message["content"].Text("content_type") is not (null or "text"))
            throw new UnsupportedWebFeatureException("web attachment IDs or message metadata in the browser. Use WebInputMessage.WithBrowserFile");
        if (body["service_tier"] != null || body["model_selection"] != null)
            throw new UnsupportedWebFeatureException("merged picker service tier in the browser");
        Text = text.ReplaceLineEndings("\n");
        Model = body.Required("model");
        Effort = body.Text("thinking_effort");
        Conversation = body.Text("conversation_id") is { } id ? JsonFields.Identifier(id) : null;
        Parent = Conversation is null ? null : JsonFields.Identifier(body.Required("parent_message_id"));
        Gizmo = body.Text("gizmo_id") is { } gizmo ? JsonFields.Identifier(gizmo) : null;
        Temporary = body.Number<bool>("history_and_training_disabled") == true;
        new Web.WebChatContext { GizmoId = Gizmo, TemporaryChat = Temporary }.ResolveGizmoId();
    }

    internal IAsyncEnumerable<ServerSentEvent> ReadAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) throw new InvalidOperationException("A browser send cannot be replayed.");
        return _workspace.RunAsync(this, ct);
    }

    // Translate DOM snapshots to the existing decoder's full-message format. These are not captured SSE frames.
    internal static ServerSentEvent Snapshot(string conversation, string? id, string? text)
    {
        var row = new JsonObject { ["conversation_id"] = conversation };
        if (id != null)
            row["message"] = new JsonObject
            {
                ["id"] = id, ["author"] = new JsonObject { ["role"] = "assistant" },
                ["content"] = new JsonObject { ["content_type"] = "text", ["parts"] = new JsonArray(JsonValue.Create(text)) }
            };
        return new(row.ToJsonString(), "browser");
    }
}
