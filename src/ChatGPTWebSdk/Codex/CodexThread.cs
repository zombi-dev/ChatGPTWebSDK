using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Codex;

public enum GoalStatus { Unknown, Active, Paused, Blocked, UsageLimited, BudgetLimited, Complete }

public sealed record CodexGoal(string ThreadId, string Objective, GoalStatus Status, long? TokenBudget, long TokensUsed, long TimeUsedSeconds)
{
    internal static CodexGoal Parse(JsonNode? node) => new(node.Required("threadId"), node.Required("objective"),
        Enum.TryParse<GoalStatus>(node.Text("status"), true, out var status) && Enum.IsDefined(status) ? status : GoalStatus.Unknown,
        node.Number<long>("tokenBudget"), node.Number<long>("tokensUsed") ?? throw JsonFields.Invalid(),
        node.Number<long>("timeUsedSeconds") ?? throw JsonFields.Invalid());
    public override string ToString() => $"CodexGoal ({Status})";
}

public sealed record CodexTurn(string Id, string Status, IReadOnlyList<CodexItem> Items)
{
    internal static CodexTurn Parse(JsonObject node) => new(node.Required("id"), node.Required("status"),
        node.Rows("items").Select(i => new CodexItem(i.Required("id"), i.Required("type"),
            i.Text("text") ?? (i?["content"] is JsonArray parts ? string.Concat(parts.Where(p => p.Text("type") == "text").Select(p => p.Text("text"))) : null),
            i.Text("tool"), i.Text("status"))).ToArray());
}
public sealed record CodexItem(string Id, string Type, string? Text, string? Tool, string? Status)
{
    public override string ToString() => $"CodexItem ({Type})";
}

public sealed class CodexThread
{
    private readonly CodexConnection _rpc;
    public CodexThreadInfo Info { get; }
    public string Id => Info.Id;
    internal CodexThread(CodexConnection rpc, CodexThreadInfo info) => (_rpc, Info) = (rpc, info);

    public async Task RenameAsync(string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await _rpc.RequestAsync("thread/name/set", new { threadId = Id, name }, ct).ConfigureAwait(false);
    }

    public async Task<CodexGoal?> GetGoalAsync(CancellationToken ct = default)
    {
        var data = await _rpc.RequestAsync("thread/goal/get", new { threadId = Id }, ct).ConfigureAwait(false);
        if (!data.ContainsKey("goal")) throw JsonFields.Invalid();
        return data["goal"] is null ? null : ReadGoal(data);
    }

    private CodexGoal ReadGoal(JsonObject data)
    {
        var goal = CodexGoal.Parse(data["goal"]);
        return goal.ThreadId == Id ? goal : throw JsonFields.Invalid();
    }

    /// <summary>Use only in response to an explicit user goal request. Active goals can continue using allowance.</summary>
    public async Task<CodexGoal> SetGoalAsync(string objective, long? tokenBudget = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objective);
        if (tokenBudget is <= 0) throw new ArgumentOutOfRangeException(nameof(tokenBudget));
        return ReadGoal(await _rpc.RequestAsync("thread/goal/set", new { threadId = Id, objective, tokenBudget, origin = "user" }, ct).ConfigureAwait(false));
    }
    public async Task<CodexGoal> PauseGoalAsync(bool paused = true, CancellationToken ct = default) =>
        ReadGoal(await _rpc.RequestAsync("thread/goal/set",
            new { threadId = Id, status = paused ? "paused" : "active", origin = "user" }, ct).ConfigureAwait(false));

    public async Task<bool> ClearGoalAsync(CancellationToken ct = default) =>
        (await _rpc.RequestAsync("thread/goal/clear", new { threadId = Id, origin = "user" }, ct).ConfigureAwait(false))
            .Number<bool>("cleared") ?? throw JsonFields.Invalid();

    public Task<JsonObject> CallMcpToolAsync(string server, string tool, JsonObject arguments, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        ArgumentException.ThrowIfNullOrWhiteSpace(tool);
        return _rpc.RequestAsync("mcpServer/tool/call", new { threadId = Id, server, tool, arguments }, ct);
    }

    public async Task InterruptAsync(string turnId, CancellationToken ct = default) =>
        _ = await _rpc.RequestAsync("turn/interrupt", new { threadId = Id, turnId = JsonFields.Identifier(turnId) }, ct).ConfigureAwait(false);

    public async IAsyncEnumerable<CodexEvent> StreamAsync(string text, string? model = null, ReasoningEffort? effort = null,
        IReadOnlyList<string>? localImages = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var input = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (var path in localImages ?? [])
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full)) throw new ArgumentException("A requested local image does not exist.", nameof(localImages));
            input.Add(new JsonObject { ["type"] = "localImage", ["path"] = full });
        }
        var data = new JsonObject { ["threadId"] = Id, ["input"] = input };
        if (model != null) data["model"] = model;
        if (effort != null) data["effort"] = effort.Value;
        // Subscribe before sending. Servers may send item updates before acknowledging turn/start.
        var stream = _rpc.Subscribe(Id);
        string? turnId = null;
        bool complete = false;
        try
        {
            var result = await _rpc.RequestAsync("turn/start", data, ct).ConfigureAwait(false);
            turnId = result["turn"].Required("id");
            await foreach (var frame in stream.ReadAllAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var item = CodexEvent.Parse(frame.Required("method"), frame["params"]!.AsObject());
                if (item.TurnId != turnId && !(item.TurnId is null && item.Kind is CodexEventKind.GoalUpdated or CodexEventKind.GoalCleared)) continue;
                complete = item.Kind is CodexEventKind.Completed or CodexEventKind.Failed or CodexEventKind.Interrupted;
                yield return item;
                if (complete) yield break;
            }
            throw new SdkException("Codex turn ended without a terminal event.", "codex_stream_incomplete");
        }
        finally
        {
            _rpc.Unsubscribe(Id);
            if (!complete && turnId != null)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await InterruptAsync(turnId, stop.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is SdkException or OperationCanceledException or IOException or ObjectDisposedException)
                { /* The server may have disconnected. Never resubmit the turn. */ }
            }
        }
    }

    public async Task<string> SendAsync(string text, string? model = null, ReasoningEffort? effort = null, CancellationToken ct = default)
    {
        string? answer = null;
        await foreach (var item in StreamAsync(text, model, effort, ct: ct).ConfigureAwait(false))
        {
            if (item.Kind == CodexEventKind.Message) answer = item.Text;
            if (item.Kind is CodexEventKind.Failed or CodexEventKind.Interrupted)
                throw new SdkException("Codex did not finish this turn.", "codex_turn_failed");
        }
        return answer ?? throw new SdkException("Codex produced no assistant message.", "codex_no_message");
    }
}
