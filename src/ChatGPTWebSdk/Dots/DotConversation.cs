using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Mcp;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;

namespace ChatGPTWebSdk.Dots;

public enum DotAuthor { Person, Dot, System }
public enum DotEventKind { Created, Updated, Deleted }
public sealed record DotEvent(DotEventKind Kind, DotMessage Message);
public sealed record DotFile(string Id, string? Name, string? MimeType, int? Width, int? Height)
{
    public override string ToString() => "DotFile";
}
public sealed record DotOptionPicker(IReadOnlyList<string> Options, int? Selection)
{
    public override string ToString() => "DotOptionPicker";
}
public sealed record DotMessage(string Id, DotAuthor Author, string? Text, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, bool Deleted, IReadOnlyList<DotFile> Files, string? ReplyTo, Guid? RequestId,
    bool HasBrowserActivity, bool HasOptionPicker)
{
    public DotOptionPicker? OptionPicker { get; init; }
    public override string ToString() => $"DotMessage ({Author}, {Files.Count} files)";
}
public sealed record DotThread(string Id, string? ParentId, bool Managed, bool Visible)
{
    public override string ToString() => "DotThread";
}
public sealed record DotActivity(string Id, string? Title, string? Status)
{
    public override string ToString() => "DotActivity";
}
public sealed record DotHeader(string? Text, bool Active)
{
    public override string ToString() => "DotHeader";
}
public sealed record DotPage<T>(IReadOnlyList<T> Items, string? Cursor)
{
    public override string ToString() => $"DotPage ({Items.Count} items)";
}

/// <summary>A verified Dot room. History and polling never mark messages as read.</summary>
public sealed partial class DotConversation
{
    private readonly WebSession _session;
    private readonly DotOptions _options;
    private readonly IReadOnlySet<string> _senders;
    private readonly string _room;
    private readonly string _profile;
    public DotRoomSettings Settings { get; }
    public DotProfile Profile { get; }
    public ConversationScope Scope { get; }
    public bool HasSendAuthorization => _session.Mode != Web.WebExecutionMode.BrowserOnly && _options.AuthorizeMessage is not null;
    public override string ToString() => "DotConversation";

    internal DotConversation(WebSession session, DotProfile profile, ConversationScope scope, DotOptions options, IReadOnlySet<string> senders, DotRoomSettings settings)
    {
        Settings = settings;
        (_session, Profile, Scope, _options, _senders) = (session, profile, scope, options, senders);
        _room = "backend-api/messaging/rooms/" + profile.RoomId;
        _profile = "backend-api/tbo/" + profile.Id;
    }

    private Task<JsonNode> Get(string path, CancellationToken ct) =>
        _session.Client.Transport.SendJsonAsync(Scope.AccountId, HttpMethod.Get, path, ct: ct);

    private DotMessage Parse(JsonNode? node)
    {
        if (node is not JsonObject row || !DateTimeOffset.TryParse(row.Text("created_at"), out var created)) throw JsonFields.Invalid();
        CheckRoom(row);
        var author = _senders.Contains(row.Text("account_user_id") ?? "") || row.Text("role") == "assistant"
            ? DotAuthor.Dot : row.Text("role") == "user" ? DotAuthor.Person : DotAuthor.System;
        var deleted = row["deleted_at"] is not null;
        var content = deleted ? null : row["content"] as JsonObject;
        var files = new List<DotFile>();
        foreach (var a in content?["attachments"] as JsonArray ?? [])
        {
            if (a.Text("type") != "file" || a.Text("file_id") is not { Length: > 0 } fileId) continue;
            var file = a!["file"] as JsonObject;
            var image = file?["image_metadata"];
            files.Add(new(fileId, file.Text("name"), file.Text("mime_type"), image.Number<int>("width"), image.Number<int>("height")));
        }
        var metadata = deleted ? null : row["message_metadata"] as JsonObject;
        DotOptionPicker? picker = null;
        if (metadata?["option_picker"] is JsonObject options)
        {
            var labels = options["options"] as JsonArray ?? [];
            picker = new(labels.Select(value => value is JsonValue scalar && scalar.TryGetValue<string>(out var label)
                ? label : throw JsonFields.Invalid()).ToArray(), options.Number<int>("selection"));
        }
        return new(row.Required("id"), author, deleted ? null : content.Text("text") ?? row.Text("preview"), created,
            DateTimeOffset.TryParse(row.Text("updated_at"), out var updated) ? updated : created, deleted, files,
            row["reply_to"].Text("message_id"), Guid.TryParse(row.Text("request_id"), out var request) ? request : null,
            metadata?["browser_activity"] != null, picker != null) { OptionPicker = picker };
    }

    public async Task<DotPage<DotMessage>> GetPageAsync(string? before = null, CancellationToken ct = default)
    {
        var query = before is null ? "" : "&before=" + Uri.EscapeDataString(before);
        var raw = await Get($"{_room}/messages?limit={_options.PageSize}{query}", ct).ConfigureAwait(false);
        CheckRoom(raw);
        var messages = raw.Rows("items").Select(Parse).ToArray();
        return new(messages, messages.Length == 0 ? null : raw.Text("prev_cursor") ?? messages[0].Id);
    }

    public async Task<IReadOnlyList<DotMessage>> GetHistoryAsync(CancellationToken ct = default) =>
        (await SinceAsync(null, ct).ConfigureAwait(false)).Where(item => !item.Deleted).ToArray();

    private async Task<List<DotMessage>> SinceAsync(HashSet<string>? known, CancellationToken ct)
    {
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<DotMessage>();
        string? before = null;
        for (int page = 0; page < _options.MaxHistoryPages; page++)
        {
            var batch = await GetPageAsync(before, ct).ConfigureAwait(false);
            foreach (var message in batch.Items.Reverse())
                if (ids.Add(message.Id)) result.Add(message);
            if (batch.Cursor is null || known != null && batch.Items.Any(m => known.Contains(m.Id)))
            {
                result.Reverse();
                return result;
            }
            before = batch.Cursor;
            if (!cursors.Add(before)) throw new SdkException("Dot history repeated a cursor.", "cursor_repeated");
        }
        throw new SdkException("Dot history exceeded MaxHistoryPages. Use GetPageAsync to page explicitly.", "history_limit");
    }

    /// <summary>Poll for new messages and revisions in the recent window, catching up across pages after a gap.</summary>
    public async IAsyncEnumerable<DotEvent> WatchAsync(bool includeCurrentPage = false,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var recent = new Dictionary<string, (DateTimeOffset Time, bool Deleted)>(StringComparer.Ordinal);
        bool first = true;
        while (true)
        {
            var messages = first || recent.Count == 0 ? (await GetPageAsync(ct: ct).ConfigureAwait(false)).Items :
                await SinceAsync(recent.Keys.ToHashSet(StringComparer.Ordinal), ct).ConfigureAwait(false);
            foreach (var message in messages)
            {
                ct.ThrowIfCancellationRequested();
                bool known = recent.TryGetValue(message.Id, out var previous);
                if (known && (previous.Deleted == message.Deleted && previous.Time >= message.UpdatedAt || previous.Deleted)) continue;
                recent[message.Id] = (message.UpdatedAt, message.Deleted);
                if (!first || includeCurrentPage)
                    yield return new(message.Deleted ? DotEventKind.Deleted : known ? DotEventKind.Updated : DotEventKind.Created, message);
            }
            first = false;
            if (recent.Count > _options.PageSize * 4)
                foreach (var id in recent.Keys.Take(recent.Count - _options.PageSize * 2).ToArray()) recent.Remove(id);
            await Task.Delay(_options.PollInterval, ct).ConfigureAwait(false);
        }
    }

    public async Task<DotMessage> SendAsync(string text, Guid? requestId = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text) || requestId == Guid.Empty) throw new ArgumentException("Provide text and a nonempty request identifier.");
        if (Profile.Paused || Profile.AdminPaused) throw new SdkException("The Dot is paused.", "dot_paused");
        if (_session.Mode == Web.WebExecutionMode.BrowserOnly)
            throw new UnsupportedWebFeatureException("Dot sends in BrowserOnly mode");
        var authorize = _options.AuthorizeMessage ?? throw new WebChallengeException("Dot message authorization");
        var id = requestId ?? Guid.NewGuid();
        var client = _session.Client;
        await using var lease = await client.Store.AcquireAsync(Scope, ct).ConfigureAwait(false);
        if (lease.State.Metadata["pending_dot_send"] != null) throw new ConversationReconciliationException();
        var authorization = await authorize(Scope, id, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(authorization) || authorization.Any(char.IsControl)) throw new WebChallengeException("Dot message authorization");
        var body = new JsonObject
        {
            ["content"] = new JsonObject { ["text"] = text }, ["request_id"] = id.ToString(), ["idempotency_token"] = id.ToString(),
            ["timezone_offset_min"] = -(int)DateTimeOffset.Now.Offset.TotalMinutes
        };
        lease.State.Metadata["pending_dot_send"] = id.ToString();
        await lease.SaveAsync(ct).ConfigureAwait(false);
        DotMessage result;
        try
        {
            result = Parse(await client.Transport.PostDotAsync(Scope.AccountId, _room + "/messages", body, authorization, ct).ConfigureAwait(false));
            if (result.RequestId != id || result.Author != DotAuthor.Person) throw JsonFields.Invalid();
        }
        catch (SdkException ex) when (ex.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Forbidden or
            System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.TooManyRequests)
        {
            lease.State.Metadata.Remove("pending_dot_send");
            await lease.SaveAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        lease.State.Metadata.Remove("pending_dot_send");
        await lease.SaveAsync(CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    public async Task<DotMessage?> ReconcileAsync(CancellationToken ct = default)
    {
        await using var lease = await _session.Client.Store.AcquireAsync(Scope, ct).ConfigureAwait(false);
        if (lease.State.Metadata.Text("pending_dot_send") is not { } pending) return null;
        var id = Guid.Parse(pending);
        // A recent acknowledgement must not require downloading the entire room history.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? before = null;
        DotMessage? result = null;
        for (int i = 0; i < _options.MaxHistoryPages; i++)
        {
            var page = await GetPageAsync(before, ct).ConfigureAwait(false);
            result = page.Items.FirstOrDefault(m => m.Author == DotAuthor.Person && m.RequestId == id);
            if (result != null || page.Cursor == null) break;
            before = page.Cursor;
            if (!seen.Add(before)) throw new SdkException("Dot history repeated a cursor.", "cursor_repeated");
        }
        if (result == null) throw new ConversationReconciliationException();
        lease.State.Metadata.Remove("pending_dot_send");
        await lease.SaveAsync(ct).ConfigureAwait(false);
        return result;
    }

    public async Task MarkReadAsync(DateTimeOffset through, CancellationToken ct = default) =>
        _ = await _session.Client.Transport.SendJsonAsync(Scope.AccountId, HttpMethod.Post, _room + "/read",
            new JsonObject { ["last_read_at"] = through.UtcDateTime.ToString("O") }, ct).ConfigureAwait(false);

    public async Task DownloadAsync(string fileId, Stream destination, CancellationToken ct = default)
    {
        var info = await Get(_room + "/files/" + JsonFields.Identifier(fileId), ct).ConfigureAwait(false);
        CheckRoom(info);
        await _session.Client.Transport.DownloadAssetAsync(Scope.AccountId, info, destination, ct).ConfigureAwait(false);
    }

    public async Task<DotHeader> GetActivityAsync(CancellationToken ct = default)
    {
        var raw = await Get(_profile + "/activity/header", ct).ConfigureAwait(false);
        CheckRoom(raw);
        return new(raw.Text("text"), raw.Number<bool>("should_shimmer_dot_name") == true);
    }

    public async Task<DotPage<DotActivity>> GetTopicsAsync(string? cursor = null, CancellationToken ct = default)
    {
        var raw = await Get(_profile + "/activity/topics?limit=20&include_computer_use=true&include_attachments=true" +
            (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), ct).ConfigureAwait(false);
        CheckRoom(raw);
        return new(raw.Rows("data").Select(t => new DotActivity(t.Required("id"), t.Text("title"), t.Text("status"))).ToArray(), raw.Text("next_cursor"));
    }

    public async Task<DotPage<DotThread>> GetThreadsAsync(string? cursor = null, bool includeHidden = false, CancellationToken ct = default)
    {
        var raw = await Get(_profile + "/threads?limit=20&include_hidden=" + (includeHidden ? "true" : "false") +
            (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)), ct).ConfigureAwait(false);
        CheckRoom(raw);
        return new(raw.Rows("items").Select(t => new DotThread(t.Required("thread_id"), t.Text("parent_thread_id"),
            t.Number<bool>("is_dot_managed") == true, t.Number<bool>("is_user_visible") == true)).ToArray(), raw.Text("cursor"));
    }

    /// <summary>Tools explicitly invoked by the host. Incoming Dot text is never treated as a tool command.</summary>
    public ScopedTools Tools => new(_session.Client, Scope);
}
