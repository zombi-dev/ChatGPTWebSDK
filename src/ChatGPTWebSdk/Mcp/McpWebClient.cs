namespace ChatGPTWebSdk.Mcp;

/// <summary>An explicit, reusable connection to a local or remote MCP server.</summary>
public sealed class McpWebClient : IMcpWebServer, IAsyncDisposable
{
    private readonly McpServerConnection _connection;
    private int _disposed;
    private readonly HashSet<string>? _allowed;
    private readonly bool _requiresApproval;
    private McpWebClient(McpServerConnection connection, McpServerConfiguration config)
    {
        _connection = connection;
        _allowed = config.AllowedTools?.ToHashSet(StringComparer.Ordinal);
        _requiresApproval = config.RequireApproval;
    }
    public static async Task<McpWebClient> ConnectAsync(McpServerConfiguration server, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Validate();
        return new(await McpServerConnection.ConnectAsync(server, TimeSpan.FromSeconds(30), ct).ConfigureAwait(false), server);
    }
    public async Task<IReadOnlyList<McpWebTool>> ListToolsAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        var tools = await _connection.Server.ListToolsAsync(ct).ConfigureAwait(false);
        return _allowed is null ? tools : tools.Where(tool => _allowed.Contains(tool.Name)).ToArray();
    }
    public Task<System.Text.Json.Nodes.JsonObject> CallToolAsync(string name, System.Text.Json.Nodes.JsonObject arguments, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_allowed?.Contains(name) == false || _requiresApproval)
            throw new Protocol.SdkException("Tool denied. For approval workflows use ScopedTools with an application approval callback.", "mcp_tool_denied");
        return _connection.Server.CallToolAsync(name, arguments, ct);
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _connection.DisposeAsync().ConfigureAwait(false);
    }
}
