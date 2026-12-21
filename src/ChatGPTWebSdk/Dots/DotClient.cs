using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Dots;

public sealed record DotOptions
{
    public int PageSize { get; init; } = 32;
    public int MaxHistoryPages { get; init; } = 1000;
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Application-supplied authorization for one room message. Never read from recorded traffic.</summary>
    public Func<ConversationScope, Guid, CancellationToken, ValueTask<string>>? AuthorizeMessage { get; init; }
}

public sealed record DotProfile(string Id, string? DisplayName, string? RoomId, string? RootThreadId, bool Paused,
    bool AdminPaused, bool ModelPickerEnabled, string? ModelPreference, IReadOnlyList<ModelInfo> Models)
{
    public bool? IsPrimary { get; init; }
    public bool? HasUserMessage { get; init; }
    public bool? ActivityReportsEnabled { get; init; }
    public bool? CloudBrowserEnabled { get; init; }
    public string? Status { get; init; }
    public string? VoicePreference { get; init; }
    public override string ToString() => "DotProfile";
}

public sealed class DotClient
{
    private readonly WebSession _session;
    private readonly ConversationScope _owner;
    private readonly DotOptions _options;
    internal DotClient(WebSession session, ConversationScope owner, DotOptions options)
    {
        if (options.PageSize is < 1 or > 32 || options.MaxHistoryPages is < 1 or > 10000 ||
            options.PollInterval < TimeSpan.FromSeconds(1) || options.PollInterval > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(options));
        (_session, _owner, _options) = (session, owner, options);
    }

    public Task<DotProfile> GetAsync(string id, CancellationToken ct = default)
    {
        if (!id.Contains('/')) return LookupAsync(JsonFields.Identifier(id), id, ct);
        var code = ChatCode.Parse(id);
        if (code.Kind == ChatKind.Share || code.Kind == ChatKind.Conversation && code.Id != id)
            throw new ArgumentException("Use a Dot ID or a ChatGPT Dot URL.", nameof(id));
        return LookupAsync(JsonFields.Identifier(code.Id), code.Id, ct);
    }

    public Task<DotProfile> FindByThreadAsync(string threadId, CancellationToken ct = default) =>
        LookupAsync("by-thread/" + JsonFields.Identifier(threadId), null, ct);

    /// <summary>List the account's Dots without fetching room previews or marking messages read.</summary>
    public async Task<DotPage<DotProfile>> ListAsync(string? cursor = null, int limit = 10, CancellationToken ct = default)
    {
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        var path = $"backend-api/tbo?limit={limit}&include_room_preview=false";
        if (cursor != null) path += "&cursor=" + Uri.EscapeDataString(cursor);
        var page = await _session.Client.Transport.SendJsonAsync(_owner.AccountId, HttpMethod.Get, path, ct: ct).ConfigureAwait(false);
        var next = page.Text("cursor");
        if (next != null && next == cursor) throw new SdkException("Dot listing repeated a cursor.", "cursor_repeated");
        return new(page.Rows("items").Select(row => ParseProfile(row ?? throw JsonFields.Invalid(), null)).ToArray(), next);
    }

    private async Task<DotProfile> LookupAsync(string path, string? expectedId, CancellationToken ct)
    {
        var raw = await _session.Client.Transport.SendJsonAsync(_owner.AccountId, HttpMethod.Get,
            "backend-api/tbo/" + path, ct: ct).ConfigureAwait(false);
        return ParseProfile(raw, expectedId);
    }

    private static DotProfile ParseProfile(JsonNode raw, string? expectedId)
    {
        string id = JsonFields.Identifier(raw.Required("id"));
        if (expectedId != null && id != expectedId) throw JsonFields.Invalid();
        var models = (raw["model_options"] as JsonArray ?? []).Select(item => item is JsonValue value && value.TryGetValue<string>(out var slug)
            ? new ModelInfo(slug, slug, false, [], null, [], null) : ModelInfo.Parse(item)).ToArray();
        return new(id, raw.Text("display_name"), raw.Text("messaging_room_id"), raw.Text("active_root_thread_id"),
            raw.Number<bool>("is_paused") == true, raw.Number<bool>("is_admin_paused") == true,
            raw.Number<bool>("model_picker_enabled") == true, raw.Text("model_preference"), models)
        {
            IsPrimary = raw.Number<bool>("is_primary"), HasUserMessage = raw.Number<bool>("has_user_message"),
            ActivityReportsEnabled = raw.Number<bool>("activity_reports_enabled"),
            CloudBrowserEnabled = raw.Number<bool>("cloud_browser_enabled"),
            Status = raw.Text("status"), VoicePreference = raw.Text("voice_preference")
        };
    }

    public async Task<DotConversation> OpenAsync(string id, CancellationToken ct = default) =>
        await BindAsync(await GetAsync(id, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    public async Task<DotConversation> OpenByThreadAsync(string threadId, CancellationToken ct = default) =>
        await BindAsync(await FindByThreadAsync(threadId, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

    private async Task<DotConversation> BindAsync(DotProfile profile, CancellationToken ct)
    {
        if (profile.RoomId is null) throw new SdkException("This Dot has no messaging room.", "dot_room_unavailable");
        string room = JsonFields.Identifier(profile.RoomId);
        var scope = new ConversationScope(_owner.AccountId, _owner.UserId, "__sdk_dot_" + room);
        var raw = await _session.Client.Transport.SendJsonAsync(scope.AccountId, HttpMethod.Get,
            "backend-api/messaging/rooms/" + room, ct: ct).ConfigureAwait(false);
        if (raw.Required("id") != room || raw.Text("aeon_id") is string other && other != profile.Id ||
            raw.Text("membership_status") is string membership && membership != "active")
            throw new SdkException("The selected Dot room is unavailable.", "dot_room_mismatch");
        var members = raw.Rows("members").OfType<JsonObject>().Where(m => m.Text("aeon_id") != null).ToArray();
        if (!members.Any(m => m.Text("aeon_id") == profile.Id && !string.IsNullOrWhiteSpace(m.Text("account_user_id"))))
            throw new SdkException("Could not confirm the Dot in this room.", "dot_membership_missing");
        await _session.Client.Store.ClaimRemoteConversationAsync(scope, "dot:" + room, ct).ConfigureAwait(false);
        var settings = new DotRoomSettings(raw.Number<bool>("pinned"), raw.Number<bool>("should_auto_respond"),
            raw.Text("user_messaging_state"), raw.Text("room_messaging_state"), raw["user_room_settings"].Text("notification_setting"),
            DateTimeOffset.TryParse(raw.Text("last_read_at"), out var lastRead) ? lastRead : null);
        return new(_session, profile, scope, _options, members.Select(m => m.Required("account_user_id")).ToHashSet(StringComparer.Ordinal), settings);
    }
}
