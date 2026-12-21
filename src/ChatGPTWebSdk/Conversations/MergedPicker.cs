using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Conversations;

public sealed partial class WebSession
{
    /// <summary>Fetch the merged picker for the current account. This catalog is separate from GetModelsAsync.</summary>
    public async Task<WebModelPicker> GetModelPickerAsync(CancellationToken ct = default) =>
        WebModelPicker.FromWeb(await Client.Transport.GetMergedModelsAsync(_owner.AccountId, ct).ConfigureAwait(false));

    /// <summary>Fetch the narrower catalog for the dedicated TPP interface without switching automatically.</summary>
    public async Task<WebModelPicker> GetTppModelPickerAsync(CancellationToken ct = default) =>
        WebModelPicker.FromWeb(await Client.Transport.GetAlternateModelsAsync(_owner.AccountId,
            includeIcons: false, includeInactiveModels: false, ct: ct).ConfigureAwait(false) ?? throw JsonFields.Invalid());
}

public sealed partial class WebConversation
{
    public Task<WebChatResult> SendAsync(string text, WebModelPreset preset, string? serviceTier = null,
        McpScopeOptions? tools = null, CancellationToken ct = default) =>
        SendAsync(WebInputMessage.User(text), preset, serviceTier, tools, ct);

    public Task<WebChatResult> SendAsync(WebInputMessage message, WebModelPreset preset, string? serviceTier = null,
        McpScopeOptions? tools = null, CancellationToken ct = default) =>
        _session.Client.SendAsync(Scope, Request(message, preset, serviceTier, tools), ct);

    public IAsyncEnumerable<WebChatEvent> StreamAsync(WebInputMessage message, WebModelPreset preset, string? serviceTier = null,
        McpScopeOptions? tools = null, CancellationToken ct = default) =>
        _session.Client.StreamAsync(Scope, Request(message, preset, serviceTier, tools), ct);

    public Task<WebChatResult> EditAsync(string message, string text, WebModelPreset preset, string? serviceTier = null,
        CancellationToken ct = default) =>
        _session.Client.SendAsync(Scope, Request(WebInputMessage.User(text), preset, serviceTier, null, WebTurnAction.Edit, message), ct);

    public Task<WebChatResult> RegenerateAsync(WebModelPreset preset, string? serviceTier = null, CancellationToken ct = default) =>
        _session.Client.SendAsync(Scope, Request(null, preset, serviceTier, null, WebTurnAction.Regenerate), ct);

    private WebTurnRequest Request(WebInputMessage? message, WebModelPreset preset, string? tier, McpScopeOptions? tools,
        WebTurnAction action = WebTurnAction.Append, string? editId = null) =>
        new() { Messages = message == null ? [] : [message], Model = preset.Model, ThinkingEffort = preset.Effort,
            Preset = preset, ServiceTier = tier, Mcp = tools, Action = action, EditMessageId = editId,
            ProjectId = _context.ProjectId, GizmoId = _context.GizmoId, TemporaryChat = _context.TemporaryChat };
}
