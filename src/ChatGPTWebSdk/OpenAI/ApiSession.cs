using System.Net.WebSockets;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.OpenAI;

/// <summary>Remote tool server made available to the platform. Approval is required by default.</summary>
public sealed record RemoteMcp(string Label, Uri Endpoint, IReadOnlyList<string>? AllowedTools = null, bool RequireApproval = true)
{
    public override string ToString() => "RemoteMcp";
    internal JsonObject ToJson()
    {
        if (!McpServerConfiguration.IsValidLabel(Label) || !Endpoint.IsAbsoluteUri || Endpoint.Scheme != "https" ||
            Endpoint.UserInfo.Length > 0 || Endpoint.Fragment.Length > 0 || Endpoint.Query.Length > 0 ||
            AllowedTools?.Any(string.IsNullOrWhiteSpace) == true || AllowedTools is { Count: 0 })
            throw new ArgumentException("MCP requires a label, an HTTPS endpoint without embedded credentials or query and valid tool names.");
        var tool = new JsonObject { ["type"] = "mcp", ["server_label"] = Label, ["server_url"] = Endpoint.AbsoluteUri,
            ["require_approval"] = RequireApproval ? "always" : "never" };
        if (AllowedTools != null) tool["allowed_tools"] = new JsonArray(AllowedTools.Select(name => (JsonNode)JsonValue.Create(name)!).ToArray());
        return tool;
    }
}

public sealed record ApiTurn(string Model, string Text)
{
    public ReasoningEffort? Effort { get; init; }
    public IReadOnlyList<string> FileIds { get; init; } = [];
    public IReadOnlyList<string> ImageIds { get; init; } = [];
    public IReadOnlyList<RemoteMcp>? Tools { get; init; }
    public bool Background { get; init; }
    public override string ToString() => "ApiTurn";

    internal JsonArray Input()
    {
        if (string.IsNullOrWhiteSpace(Text) && FileIds.Count + ImageIds.Count == 0) throw new ArgumentException("Provide text or a file.");
        var parts = new JsonArray();
        if (!string.IsNullOrEmpty(Text)) parts.Add(new JsonObject { ["type"] = "input_text", ["text"] = Text });
        foreach (var id in FileIds) parts.Add(new JsonObject { ["type"] = "input_file", ["file_id"] = JsonFields.Identifier(id) });
        foreach (var id in ImageIds) parts.Add(new JsonObject { ["type"] = "input_image", ["file_id"] = JsonFields.Identifier(id) });
        return new JsonArray(new JsonObject { ["role"] = "user", ["content"] = parts });
    }
}

/// <summary>Browser-free platform client with optional server-side conversations and native remote MCP.</summary>
public sealed class ApiSession : IDisposable
{
    private readonly HttpClient? _owned;
    private readonly Func<CancellationToken, ValueTask<string>> _credential;
    private readonly Uri _baseUri;
    private readonly IReadOnlyList<RemoteMcp> _tools;
    private int _closed;
    public OpenAiClient Client { get; }

    public ApiSession(string apiKey, HttpClient? http = null, IReadOnlyList<RemoteMcp>? tools = null, Uri? baseUri = null)
        : this(_ => ValueTask.FromResult(apiKey), http, tools, baseUri) { }

    public ApiSession(Func<CancellationToken, ValueTask<string>> credential, HttpClient? http = null,
        IReadOnlyList<RemoteMcp>? tools = null, Uri? baseUri = null)
    {
        _credential = credential ?? throw new ArgumentNullException(nameof(credential));
        _baseUri = baseUri ?? new("https://api.openai.com/v1/");
        _ = HttpProtocol.RelativeUri(_baseUri, "responses");
        _tools = Snapshot(tools ?? []);
        if (http is null) _owned = http = WebHttpClient.Create();
        Client = new(http, credential, _baseUri);
    }

    internal static IReadOnlyList<RemoteMcp> Snapshot(IReadOnlyList<RemoteMcp> tools)
    {
        if (tools.Select(t => t.Label).Distinct(StringComparer.Ordinal).Count() != tools.Count)
            throw new ArgumentException("MCP labels must be unique.");
        var copy = tools.Select(t => t with { AllowedTools = t.AllowedTools?.ToArray() }).ToArray();
        foreach (var t in copy) _ = t.ToJson();
        return copy;
    }
    internal void Check() => ObjectDisposedException.ThrowIf(_closed != 0, this);
    public void Dispose() { if (Interlocked.Exchange(ref _closed, 1) == 0) _owned?.Dispose(); }

    public async Task<IReadOnlyList<ModelInfo>> GetModelsAsync(CancellationToken ct = default)
    {
        Check();
        using var result = await Client.Operations.ListModelsAsync(cancellationToken: ct).ConfigureAwait(false);
        return (await result.ReadJsonAsync(ct).ConfigureAwait(false)).Rows("data").Select(row => ModelInfo.Parse(row)).ToArray();
    }

    public async Task<ApiConversation> CreateChatAsync(IReadOnlyList<RemoteMcp>? tools = null, CancellationToken ct = default)
    {
        Check();
        var selected = tools == null ? _tools : Snapshot(tools);
        using var result = await Client.Operations.CreateConversationAsync(new() { Body = new JsonObject() }, ct).ConfigureAwait(false);
        return new(this, JsonFields.Identifier((await result.ReadJsonAsync(ct).ConfigureAwait(false)).Required("id")), selected);
    }

    public ApiConversation Chat(string conversationId, IReadOnlyList<RemoteMcp>? tools = null)
    {
        Check();
        return new(this, JsonFields.Identifier(conversationId), tools == null ? _tools : Snapshot(tools));
    }

    public IAsyncEnumerable<ResponseEvent> StreamAsync(ApiTurn turn, string? previousResponseId = null, CancellationToken ct = default)
    {
        Check();
        return ResponseEvent.Decode(Client.Responses.StreamAsync(new()
        {
            Model = turn.Model, Input = turn.Input(), Effort = turn.Effort, PreviousResponseId = previousResponseId,
            Tools = turn.Tools ?? _tools, Background = turn.Background
        }, ct), ct: ct);
    }

    public IAsyncEnumerable<ResponseEvent> ResumeAsync(string responseId, long startingAfter, CancellationToken ct = default)
    {
        Check();
        ArgumentOutOfRangeException.ThrowIfNegative(startingAfter);
        var read = new ApiRequest
        {
            Path = new() { ["response_id"] = JsonFields.Identifier(responseId) },
            Query = new() { ["stream"] = "true", ["starting_after"] = startingAfter.ToString(System.Globalization.CultureInfo.InvariantCulture) }
        };
        return ResponseEvent.Decode(Client.StreamAsync("getResponse", read, ct), responseId, startingAfter, ct);
    }

    public async Task<ResponseSocket> ConnectSocketAsync(CancellationToken ct = default)
    {
        Check();
        var endpoint = new UriBuilder(HttpProtocol.RelativeUri(_baseUri, "responses")) { Scheme = _baseUri.Scheme == "https" ? "wss" : "ws" };
        var socket = new ClientWebSocket();
        try
        {
            var key = await _credential(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl)) throw new SdkException("A valid API key is required.", "authentication_required");
            socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
            using var invoker = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
            await socket.ConnectAsync(endpoint.Uri, invoker, ct).ConfigureAwait(false);
            return new(socket, _tools);
        }
        catch { socket.Dispose(); throw; }
    }
}

public sealed class ApiConversation
{
    private readonly ApiSession _session;
    private readonly IReadOnlyList<RemoteMcp> _tools;
    public string Id { get; }
    internal ApiConversation(ApiSession session, string id, IReadOnlyList<RemoteMcp> tools) =>
        (_session, Id, _tools) = (session, id, tools);

    public Task<JsonNode> SendAsync(ApiTurn turn, CancellationToken ct = default) =>
        _session.Client.Responses.CreateAsync(Request(turn), ct);
    public IAsyncEnumerable<ResponseEvent> StreamAsync(ApiTurn turn, CancellationToken ct = default) =>
        ResponseEvent.Decode(_session.Client.Responses.StreamAsync(Request(turn), ct), ct: ct);
    private ResponseRequest Request(ApiTurn turn)
    {
        _session.Check();
        return new() { Model = turn.Model, Conversation = Id, Input = turn.Input(), Effort = turn.Effort,
            Tools = turn.Tools ?? _tools, Background = turn.Background };
    }

    /// <summary>Respond to one reviewed approval item. Provide the original turn's tool selection if it differed.</summary>
    public Task<JsonNode> RespondToApprovalAsync(string model, string approvalId, bool approve,
        IReadOnlyList<RemoteMcp>? tools = null, CancellationToken ct = default)
    {
        _session.Check();
        return _session.Client.Responses.CreateAsync(new()
        {
            Model = model, Conversation = Id, Tools = tools ?? _tools,
            Input = new JsonArray(new JsonObject { ["type"] = "mcp_approval_response", ["approval_request_id"] = JsonFields.Identifier(approvalId),
                ["approve"] = approve })
        }, ct);
    }

    public async Task<JsonNode> GetItemsAsync(string? after = null, CancellationToken ct = default)
    {
        _session.Check();
        using var result = await _session.Client.SendAsync("listConversationItems", new()
        { Path = new() { ["conversation_id"] = Id }, Query = new() { ["after"] = after, ["order"] = "asc" } }, ct).ConfigureAwait(false);
        return await result.ReadJsonAsync(ct).ConfigureAwait(false) ?? throw JsonFields.Invalid();
    }

    public async Task DeleteAsync(CancellationToken ct = default)
    {
        _session.Check();
        using var result = await _session.Client.Operations.DeleteConversationAsync(new()
        { Path = new() { ["conversation_id"] = Id } }, ct).ConfigureAwait(false);
    }
}
