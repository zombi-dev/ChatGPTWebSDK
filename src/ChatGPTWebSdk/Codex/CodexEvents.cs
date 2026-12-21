using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Codex;

public enum CodexEventKind
{
    Unknown, ThreadStarted, TurnStarted, TextDelta, ReasoningDelta, Message, ToolStarted,
    ToolCompleted, GoalUpdated, GoalCleared, Usage, Completed, Failed, Interrupted, Error
}

public sealed record CodexEvent(CodexEventKind Kind, string? ThreadId = null, string? TurnId = null,
    string? ItemId = null, string? Text = null, string? Tool = null, string? Status = null, CodexGoal? Goal = null,
    long? InputTokens = null, long? OutputTokens = null)
{
    public override string ToString() => $"CodexEvent ({Kind})";
    public static CodexEvent Parse(string line)
    {
        var frame = JsonFields.Parse(line);
        return Parse(frame.Text("method") ?? frame.Required("type"), frame["params"] as JsonObject ?? frame);
    }
    internal static CodexEvent Parse(string method, JsonObject data)
    {
        string? threadId = data.Text("threadId") ?? data.Text("thread_id") ?? data["thread"].Text("id");
        string? turnId = data.Text("turnId") ?? data.Text("turn_id") ?? data["turn"].Text("id");
        var item = data["item"] as JsonObject;
        var itemType = item.Text("type");
        var status = data["turn"].Text("status") ?? item.Text("status");
        var kind = method switch
        {
            "thread.started" or "thread/started" => CodexEventKind.ThreadStarted,
            "turn.started" or "turn/started" => CodexEventKind.TurnStarted,
            "item/agentMessage/delta" or "item.agent_message.delta" => CodexEventKind.TextDelta,
            "item/reasoning/summaryTextDelta" or "item/reasoning/textDelta" => CodexEventKind.ReasoningDelta,
            "item.completed" or "item/completed" when itemType is "agent_message" or "agentMessage" => CodexEventKind.Message,
            "item.completed" or "item/completed" when IsTool(itemType) => CodexEventKind.ToolCompleted,
            "item.started" or "item/started" when IsTool(itemType) => CodexEventKind.ToolStarted,
            "thread/goal/updated" => CodexEventKind.GoalUpdated,
            "thread/goal/cleared" => CodexEventKind.GoalCleared,
            "thread/tokenUsage/updated" => CodexEventKind.Usage,
            "turn.failed" => CodexEventKind.Failed,
            "turn.completed" => CodexEventKind.Completed,
            "turn/completed" => status switch
            {
                "completed" => CodexEventKind.Completed, "interrupted" => CodexEventKind.Interrupted, _ => CodexEventKind.Failed
            },
            "error" => CodexEventKind.Error,
            _ => CodexEventKind.Unknown
        };
        var usage = data["usage"] ?? (data["tokenUsage"] as JsonObject)?["last"];
        var text = kind switch
        {
            CodexEventKind.TextDelta or CodexEventKind.ReasoningDelta => data.Text("delta"),
            CodexEventKind.Message => item.Text("text"),
            _ => null
        };
        return new(kind, threadId, turnId, data.Text("itemId") ?? item.Text("id"), text, item.Text("tool") ??
            (IsTool(itemType) ? itemType : null), status, kind == CodexEventKind.GoalUpdated ? CodexGoal.Parse(data["goal"]) : null,
            usage.Number<long>("input_tokens") ?? usage.Number<long>("inputTokens"),
            usage.Number<long>("output_tokens") ?? usage.Number<long>("outputTokens"));
    }

    private static bool IsTool(string? type) => type is "mcpToolCall" or "mcp_tool_call" or "commandExecution" or
        "command_execution" or "fileChange" or "file_change" or "dynamicToolCall" or "webSearch" or "web_search";

    /// <summary>Decode codex exec --json output from a stream owned by the caller.</summary>
    public static async IAsyncEnumerable<CodexEvent> ReadJsonLinesAsync(Stream stream, int maxCharacters = 8 * 1024 * 1024,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var input = new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true);
        string? thread = null;
        await foreach (var line in BoundedLines.ReadAsync(input, maxCharacters, ct).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var next = Parse(line);
            if (next.Kind == CodexEventKind.ThreadStarted) thread = next.ThreadId;
            yield return next with { ThreadId = next.ThreadId ?? thread };
        }
    }
}
