using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Compatibility;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;
using ChatGPTWebSdk.Dots;

namespace ChatGPTWebSdk.Conversations;

/// <summary>One authenticated account and application user. Explicit instances never change global OpenAI constructors.</summary>
public sealed partial class WebSession : IAsyncDisposable
{
    private readonly ChatGptWebClient _client;
    private readonly HttpClient? _owned;
    private readonly ConversationScope _owner;
    private readonly bool _ownsClient;
    private int _closed;
    public ChatGptWebClient Client { get { ObjectDisposedException.ThrowIf(_closed != 0, this); return _client; } }
    public DotClient Dots { get; }
    public WebExecutionMode Mode => Client.Transport.Mode;
    public Task SignInAsync(CancellationToken ct = default) => Client.Transport.SignInAsync(_owner.AccountId, ct);

    public static WebSession Interactive(Browser.BrowserOptions? browser = null, string userId = "default",
        IConversationStore? store = null, McpConversationOptions? mcp = null) =>
        new(new StaticWebCredentialProvider("default", new()), new("default", userId),
            new() { Mode = WebExecutionMode.BrowserOnly, Browser = browser ?? new(), Endpoints = WebEndpointProfile.Modern }, store, mcp);

    public static WebSession Connect(string authentication, WebExecutionMode mode, Browser.BrowserOptions? browser = null,
        string userId = "default", IConversationStore? store = null) =>
        new(new StaticWebCredentialProvider("default", WebAuthentication.Import(authentication)), new("default", userId),
            new() { Mode = mode, Browser = browser ?? new(), Endpoints = WebEndpointProfile.Modern }, store);

    public WebSession(ChatGptWebClient client, ConversationScope owner, DotOptions? dots = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Dots = new(this, owner, dots ?? new());
    }

    public WebSession(IWebCredentialProvider credentials, ConversationScope owner, WebClientOptions? options = null,
        IConversationStore? store = null, McpConversationOptions? mcp = null, DotOptions? dots = null, HttpClient? http = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        ArgumentNullException.ThrowIfNull(credentials);
        if (http is null) _owned = http = WebHttpClient.Create();
        try
        {
            var transport = new ChatGptWebTransport(http, credentials, options ?? new()
                { Endpoints = WebEndpointProfile.Modern, IgnoreModelRestrictions = true });
            store ??= new InMemoryConversationStore();
            _client = mcp is null ? new(transport, store) : new(transport, store, mcp);
            _ownsClient = true;
            Dots = new(this, owner, dots ?? new());
        }
        catch { _owned?.Dispose(); throw; }
    }

    public static WebSession Connect(string authentication, string userId = "default", IConversationStore? store = null) =>
        new(new StaticWebCredentialProvider("default", WebAuthentication.Import(authentication)), new("default", userId), store: store);

    public async Task<AccountProfile> GetAccountAsync(string? workspaceId = null, CancellationToken ct = default) =>
        AccountProfile.FromWeb(await Client.Transport.GetAccountsAsync(_owner.AccountId, ct).ConfigureAwait(false), workspaceId);

    public async Task<IReadOnlyList<ModelInfo>> GetModelsAsync(CancellationToken ct = default) =>
        ModelInfo.FromWeb(await Client.Transport.GetModelsAsync(_owner.AccountId, ct).ConfigureAwait(false));

    public async Task<UsageReport> GetCodexUsageAsync(CancellationToken ct = default) =>
        UsageReport.FromCodex(await Client.Transport.GetCodexUsageAsync(_owner.AccountId, ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<FeatureAllowance>> GetAllowancesAsync(CancellationToken ct = default) =>
        UsageReport.WebAllowances(await Client.Transport.InitializeConversationAsync(_owner.AccountId, new(), ct).ConfigureAwait(false));

    public WebConversation Chat(string? thread = null, WebChatContext? context = null) =>
        (thread ?? _owner.ThreadId).StartsWith("__sdk_", StringComparison.Ordinal)
            ? throw new ArgumentException("Reserved SDK thread name.", nameof(thread))
            : new(this, new(_owner.AccountId, _owner.UserId, thread ?? _owner.ThreadId), context ?? new());

    public async Task<WebConversation> OpenAsync(string code, string? thread = null, CancellationToken ct = default)
    {
        var parsed = ChatCode.Parse(code);
        if (parsed.Kind != ChatKind.Conversation)
            throw new ArgumentException("Open shares with ReadShareAsync and Dots with Dots.OpenAsync.", nameof(code));
        var chat = Chat(thread ?? "web-" + parsed.Id);
        var state = await chat.GetStateAsync(ct).ConfigureAwait(false);
        if (state.ConversationId != parsed.Id) await Client.LinkAsync(chat.Scope, parsed.Id, ct).ConfigureAwait(false);
        return chat;
    }

    public Task<JsonNode> ReadShareAsync(string link, CancellationToken ct = default)
    {
        var parsed = ChatCode.Parse(link);
        if (parsed.Kind != ChatKind.Share) throw new ArgumentException("A ChatGPT share URL is required.", nameof(link));
        return Client.Transport.GetShareAsync(_owner.AccountId, parsed.Id, ct);
    }

    /// <summary>Account-wide operation for trusted account owners, independent of local application-user bindings.</summary>
    public IAsyncEnumerable<ConversationSummary> ListAccountChatsAsync(int pageSize = 50, CancellationToken ct = default) =>
        ListAccountChatsAsync(new WebConversationQuery { Limit = pageSize }, ct);

    /// <summary>Use account-wide filters only with a trusted account owner.</summary>
    public async IAsyncEnumerable<ConversationSummary> ListAccountChatsAsync(WebConversationQuery query,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ConversationOrigin != null && query.ExcludeConversationOrigin != null)
            throw new ArgumentException("Select either an origin to include or an origin to exclude.", nameof(query));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int offset = query.Offset; ; )
        {
            var page = await Client.Transport.ListConversationsAsync(_owner.AccountId, query with { Offset = offset }, ct)
                .ConfigureAwait(false) ?? throw JsonFields.Invalid();
            var rows = page.Rows("items");
            if (rows.Count == 0) yield break;
            int previous = seen.Count;
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                var summary = ConversationSummary.Parse(row);
                if (seen.Add(summary.Id)) yield return summary;
            }
            if (previous == seen.Count) throw new SdkException("Conversation pagination stopped advancing.", "cursor_repeated");
            offset = checked(offset + rows.Count);
            if (page.Number<int>("total") is int total ? offset >= total : rows.Count < query.Limit) yield break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        try { if (_ownsClient) await _client.DisposeAsync().ConfigureAwait(false); }
        finally { _owned?.Dispose(); }
    }
}

public sealed record ConversationSummary(string Id, string? Title, bool? Archived, string? GizmoId)
{
    public string? Origin { get; init; }
    public string? CurrentNode { get; init; }
    public bool? Starred { get; init; }
    public bool? Temporary { get; init; }
    internal static ConversationSummary Parse(JsonNode? row) =>
        new(row.Required("id"), row.Text("title"), row.Number<bool>("is_archived"), row.Text("gizmo_id"))
        {
            Origin = row.Text("conversation_origin"), Starred = row.Number<bool>("is_starred"),
            CurrentNode = row.Text("current_node"), Temporary = row.Number<bool>("is_temporary_chat")
        };
    public override string ToString() => "ConversationSummary";
}

public sealed partial class WebConversation
{
    private readonly WebSession _session;
    private readonly WebChatContext _context;
    public ConversationScope Scope { get; }
    internal WebConversation(WebSession session, ConversationScope scope, WebChatContext context)
    {
        context.ResolveGizmoId();
        (_session, Scope, _context) = (session, scope, context);
    }
    public Task<ConversationState> GetStateAsync(CancellationToken ct = default) => _session.Client.GetStateAsync(Scope, ct);
    /// <summary>Read back a single user-submitted turn in Hybrid. Does not open, control or submit to the browser.</summary>
    public Task<WebChatResult> ConfirmBrowserTurnAsync(string code, string expectedText, string? expectedModel = null,
        ReasoningEffort? expectedEffort = null, CancellationToken ct = default) =>
        _context.TemporaryChat || _context.ResolveGizmoId() != null
            ? throw new UnsupportedWebFeatureException("manual confirmation for temporary or project chats")
            : _session.Client.ConfirmBrowserTurnAsync(Scope, code, expectedText, expectedModel, expectedEffort?.Value, ct);

    public Task RefreshAsync(CancellationToken ct = default) => _session.Client.RefreshAsync(Scope, ct);
    public Task ReconcileAsync(CancellationToken ct = default) => _session.Client.ReconcileAsync(Scope, ct);
    public Task RenameAsync(string title, CancellationToken ct = default) => !string.IsNullOrWhiteSpace(title) ?
        _session.Client.UpdateConversationAsync(Scope, title, ct: ct) : throw new ArgumentException("A title is required.");
    public Task ArchiveAsync(bool archived = true, CancellationToken ct = default) => _session.Client.UpdateConversationAsync(Scope, archived: archived, ct: ct);
    public Task DeleteAsync(CancellationToken ct = default) => _session.Client.UpdateConversationAsync(Scope, delete: true, ct: ct);
    public Task<WebChatResult> EditAsync(string message, string text, string model, CancellationToken ct = default) =>
        _session.Client.EditAsync(Scope, message, text, model, ct);
    public Task<WebChatResult> RegenerateAsync(string model, CancellationToken ct = default) =>
        _session.Client.RegenerateAsync(Scope, model, ct);
    public ScopedTools Tools => new(_session.Client, Scope);
    public void SetMcp(McpScopeOptions? servers) => _session.Client.SetChatMcp(Scope, servers);

    public Task<WebUploadedFile> UploadAsync(Stream data, WebFileUploadOptions options, CancellationToken ct = default) =>
        new OpenAiWebAdapter(_session.Client).UploadOwnedFileAsync(Scope, data, options, ct);

    public async Task DownloadAsync(string fileId, Stream destination, CancellationToken ct = default)
    {
        var client = _session.Client;
        var state = await GetStateAsync(ct).ConfigureAwait(false);
        if (!state.Responses.SelectMany(r => r.Assets).Any(a => a.FileId == fileId))
            _ = await new OpenAiWebAdapter(client).GetOwnedFileAsync(Scope, fileId, ct).ConfigureAwait(false);
        await client.Transport.DownloadFileAsync(Scope.AccountId, fileId, destination, ct).ConfigureAwait(false);
    }

    /// <summary>Use the model currently selected in the visible browser, or the service default in native mode.</summary>
    public static ModelInfo Automatic { get; } = new("auto", "Automatic", true, [], null, [], null);
    public Task<WebChatResult> SendAsync(string text, CancellationToken ct = default) => SendAsync(text, Automatic, ct: ct);
    public IAsyncEnumerable<WebChatEvent> StreamAsync(string text, CancellationToken ct = default) =>
        StreamAsync(WebInputMessage.User(text), Automatic, ct: ct);

    public Task<WebChatResult> SendAsync(WebInputMessage message, ModelInfo model, ReasoningEffort? effort = null,
        McpScopeOptions? tools = null, CancellationToken ct = default) =>
        _session.Client.SendAsync(Scope, Request(message, model, effort, tools), ct);

    public Task<WebChatResult> SendAsync(string text, ModelInfo model, ReasoningEffort? effort = null,
        McpScopeOptions? tools = null, CancellationToken ct = default) =>
        _session.Client.SendAsync(Scope, Request(WebInputMessage.User(text), model, effort, tools), ct);

    public IAsyncEnumerable<WebChatEvent> StreamAsync(WebInputMessage message, ModelInfo model, ReasoningEffort? effort = null,
        McpScopeOptions? tools = null, CancellationToken ct = default) =>
        _session.Client.StreamAsync(Scope, Request(message, model, effort, tools), ct);

    private WebTurnRequest Request(WebInputMessage message, ModelInfo model, ReasoningEffort? effort, McpScopeOptions? tools) =>
        new() { Messages = [message], Model = model.Id, ThinkingEffort = model.Resolve(effort), Mcp = tools,
            ProjectId = _context.ProjectId, GizmoId = _context.GizmoId, TemporaryChat = _context.TemporaryChat };
}
