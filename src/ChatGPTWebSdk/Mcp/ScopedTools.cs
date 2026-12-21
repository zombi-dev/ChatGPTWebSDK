using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Mcp;

public sealed record ScopedTool(string Server, McpWebTool Tool);

/// <summary>Native application-side MCP calls. No prompt protocol, tool parsing or model invocation.</summary>
public sealed class ScopedTools
{
    private readonly ChatGptWebClient _client;
    private readonly ConversationScope _scope;
    private readonly McpConversationOptions _options;

    internal ScopedTools(ChatGptWebClient client, ConversationScope scope)
    {
        _client = client;
        _scope = scope;
        _options = client.Mcp ?? new();
    }

    public void Configure(McpScopeOptions? scope) => _client.SetChatMcp(_scope, scope);
    private IEnumerable<McpServerConfiguration> Selected(McpScopeOptions? message) =>
        _client.GetMcpServers(_scope, message).Where(s => _options.IsServerAllowed?.Invoke(_scope, s.Label) != false);

    private async Task<McpConnectionPool.Connection> ConnectAsync(McpServerConfiguration server, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_options.ConnectionTimeout);
        try { return await _client.McpConnections.AcquireAsync(_scope, server, deadline.Token).ConfigureAwait(false); }
        catch (Exception) when (!ct.IsCancellationRequested)
        { throw new SdkException("Could not discover tools on the selected MCP server.", "mcp_discovery_failed"); }
    }

    public async Task<IReadOnlyList<ScopedTool>> ListAsync(McpScopeOptions? message = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var result = new List<ScopedTool>();
        foreach (var server in Selected(message))
        {
            await using var connection = await ConnectAsync(server, ct).ConfigureAwait(false);
            result.AddRange(connection.Tools.Where(t => server.AllowedTools?.Contains(t.Name, StringComparer.Ordinal) != false)
                .Select(t => new ScopedTool(server.Label, t with { InputSchema = (JsonObject)t.InputSchema.DeepClone() })));
        }
        return result;
    }

    public async Task<JsonObject> CallAsync(string server, string tool, JsonObject arguments, string? callId = null,
        McpScopeOptions? message = null, CancellationToken ct = default)
    {
        var config = Selected(message).SingleOrDefault(s => s.Label == server);
        if (config is null || config.AllowedTools?.Contains(tool, StringComparer.Ordinal) == false)
            throw new SdkException("This MCP tool is unavailable in the selected scope.", "mcp_tool_denied");
        var input = (JsonObject)arguments.DeepClone();
        if (input.ToJsonString().Length > _options.MaxToolArgumentsCharacters)
            throw new SdkException("MCP arguments exceed their configured limit.", "mcp_arguments_too_large");
        var id = callId is null ? Guid.NewGuid().ToString("N") : JsonFields.Identifier(callId);
        await using var operation = await _client.Store.AcquireAsync(new(_scope.AccountId, _scope.UserId,
            "__sdk_operation_" + _scope.StorageKey), ct).ConfigureAwait(false);
        var state = await _client.GetStateAsync(_scope, ct).ConfigureAwait(false);
        if (state.McpExecutions.Any(e => e.Status is "executing" or "uncertain"))
            throw new SdkException("Confirm the previous MCP outcome before calling another tool.", "mcp_tool_outcome_unknown");
        if (state.McpExecutions.Any(e => e.Id == id)) throw new SdkException("The call ID was already used.", "mcp_duplicate_call");
        await using var connection = await ConnectAsync(config, ct).ConfigureAwait(false);
        var selected = connection.Tools.Where(t => t.Name == tool).ToArray();
        if (selected.Length != 1) throw new SdkException("MCP tool is missing or ambiguous.", "mcp_tool_unavailable");
        McpConversationBridge.ValidateArguments(input, selected[0].InputSchema);
        var call = new McpConversationBridge.RequestedCall(id, new(new(config), connection, selected[0]), input);
        var result = await new McpConversationBridge(_client, _options).ExecuteAsync(_scope, call, ct, direct: true).ConfigureAwait(false);
        return result.Result!;
    }

    public Task<IReadOnlyList<McpToolExecution>> PendingAsync(CancellationToken ct = default) =>
        _client.GetPendingMcpToolCallsAsync(_scope, ct);
    public Task ResolveAsync(string id, JsonObject outcome, CancellationToken ct = default) =>
        _client.ResolveMcpToolCallAsync(_scope, id, outcome, ct);
}
