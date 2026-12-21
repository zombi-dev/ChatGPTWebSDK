using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Codex;

public sealed record CodexThreadInfo(string Id, string? Name, string? Model, bool Ephemeral, string? ParentId)
{
    internal static CodexThreadInfo Parse(JsonNode? node) => new(node.Required("id"), node.Text("name"), node.Text("model"),
        node.Number<bool>("ephemeral") == true, node.Text("forkedFromId") ?? node.Text("parentThreadId"));
    public override string ToString() => "CodexThreadInfo";
}

public sealed record CodexToolServer(string Name, string? AuthStatus, IReadOnlyList<string> Tools);

/// <summary>Typed v2 app-server client. CLI login stays with Codex. No access token import, shell or browser is needed.</summary>
public sealed class CodexClient : IAsyncDisposable
{
    private readonly CodexConnection _rpc;
    private CodexClient(CodexConnection rpc) => _rpc = rpc;

    public static Task<CodexClient> StartAsync(CodexOptions? options = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return ConnectAsync(CodexConnection.Launch(options ?? new()), ct);
    }

    internal static async Task<CodexClient> ConnectAsync(CodexConnection rpc, CancellationToken ct)
    {
        try { await rpc.InitializeAsync(ct).ConfigureAwait(false); return new(rpc); }
        catch { await rpc.DisposeAsync().ConfigureAwait(false); throw; }
    }

    public ValueTask DisposeAsync() => _rpc.DisposeAsync();

    public async Task<AccountPlan> GetPlanAsync(CancellationToken ct = default)
    {
        var data = await _rpc.RequestAsync("account/read", new { refreshToken = false }, ct).ConfigureAwait(false);
        return AccountProfile.Classify(data["account"].Text("planType"));
    }

    public async Task<UsageReport> GetLimitsAsync(string? limitId = null, CancellationToken ct = default) =>
        UsageReport.FromCodex(await _rpc.RequestAsync("account/rateLimits/read", new { excludeResetCreditDetails = true }, ct)
            .ConfigureAwait(false), limitId);

    public async Task<TokenUsage> GetUsageAsync(string? threadId = null, bool includeEstimates = false, CancellationToken ct = default)
    {
        var data = await _rpc.RequestAsync("account/usage/read", new { threadId }, ct).ConfigureAwait(false);
        var usage = data["threadUsage"];
        if (usage != null && usage.Text("threadId") != threadId) throw JsonFields.Invalid();
        return new(data["summary"].Number<long>("lifetimeTokens"), usage.Number<long>("nativeUsageUsdMicros"),
            includeEstimates ? usage.Number<long>("estimatedUsageUsdMicros") : null,
            includeEstimates ? usage.Number<long>("estimatedUsageCreditsMicros") : null);
    }

    public IAsyncEnumerable<ModelInfo> ListModelsAsync(bool includeHidden = false, CancellationToken ct = default) =>
        Pages("model/list", new() { ["includeHidden"] = includeHidden }, row => ModelInfo.Parse(row), ct);

    public IAsyncEnumerable<CodexThreadInfo> ListThreadsAsync(string? search = null, bool archived = false, CancellationToken ct = default) =>
        Pages("thread/list", new() { ["searchTerm"] = search, ["archived"] = archived, ["currentAccountOnly"] = true }, CodexThreadInfo.Parse, ct);

    public IAsyncEnumerable<CodexToolServer> ListMcpServersAsync(string? threadId = null, CancellationToken ct = default) =>
        Pages("mcpServerStatus/list", new() { ["threadId"] = threadId }, row => new CodexToolServer(row.Required("name"),
            row.Text("authStatus"), (row["tools"] as JsonObject ?? new()).Select(k => k.Key).ToArray()), ct);

    private async IAsyncEnumerable<T> Pages<T>(string method, JsonObject parameters, Func<JsonObject, T> parse,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            var result = await _rpc.RequestAsync(method, parameters, ct).ConfigureAwait(false);
            foreach (var row in result.Rows("data"))
            {
                ct.ThrowIfCancellationRequested();
                yield return parse(row as JsonObject ?? throw JsonFields.Invalid());
            }
            if (result.Text("nextCursor") is not { Length: > 0 } cursor) yield break;
            if (!seen.Add(cursor)) throw new SdkException("Codex returned a repeated cursor.", "cursor_repeated");
            parameters["cursor"] = cursor;
        } while (true);
    }

    public Task<CodexThread> StartThreadAsync(string? model = null, bool ephemeral = false, CancellationToken ct = default) =>
        OpenAsync("thread/start", new() { ["model"] = model, ["ephemeral"] = ephemeral }, ct);
    public Task<CodexThread> ResumeAsync(string threadId, CancellationToken ct = default) =>
        OpenAsync("thread/resume", new() { ["threadId"] = JsonFields.Identifier(threadId) }, ct);
    public Task<CodexThread> ForkAsync(string threadId, string? lastTurnId = null, CancellationToken ct = default) =>
        OpenAsync("thread/fork", new() { ["threadId"] = JsonFields.Identifier(threadId), ["lastTurnId"] = lastTurnId,
            ["deferGoalContinuation"] = true }, ct);

    private async Task<CodexThread> OpenAsync(string method, JsonObject data, CancellationToken ct)
    {
        data["sandbox"] = "read-only";
        data["approvalPolicy"] = "on-request";
        data["approvalsReviewer"] = "user";
        var result = await _rpc.RequestAsync(method, data, ct).ConfigureAwait(false);
        var info = CodexThreadInfo.Parse(result["thread"]);
        if (method == "thread/resume" && info.Id != data.Text("threadId")) throw JsonFields.Invalid();
        return new(_rpc, info);
    }

    public async Task<CodexThreadInfo> ReadThreadAsync(string threadId, CancellationToken ct = default)
    {
        var result = await _rpc.RequestAsync("thread/read", new { threadId = JsonFields.Identifier(threadId), includeTurns = false }, ct).ConfigureAwait(false);
        var info = CodexThreadInfo.Parse(result["thread"]);
        return info.Id == threadId ? info : throw JsonFields.Invalid();
    }

    public IAsyncEnumerable<CodexTurn> ReadTurnsAsync(string threadId, CancellationToken ct = default) =>
        Pages("thread/turns/list", new() { ["threadId"] = JsonFields.Identifier(threadId), ["itemsView"] = "full", ["sortDirection"] = "asc" },
            CodexTurn.Parse, ct);

    public async Task ArchiveAsync(string threadId, bool archived = true, CancellationToken ct = default) =>
        _ = await _rpc.RequestAsync(archived ? "thread/archive" : "thread/unarchive",
            new { threadId = JsonFields.Identifier(threadId) }, ct).ConfigureAwait(false);
}
