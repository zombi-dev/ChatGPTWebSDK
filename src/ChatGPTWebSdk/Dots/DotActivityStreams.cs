using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Dots;

public sealed record DotRoomSettings(bool? Pinned, bool? AutoRespond, string? UserMessagingState,
    string? RoomMessagingState, string? NotificationSetting, DateTimeOffset? LastReadAt)
{
    public override string ToString() => "DotRoomSettings";
}
public enum DotNotificationKind { Ready, Unknown }
public sealed record DotNotification(DotNotificationKind Kind, string Type, int? Version)
{
    public override string ToString() => $"DotNotification ({Kind})";
}
public sealed record DotBrowserActivity(string? Title, string? Status, bool? PreviewOnly, bool? TurnEnded)
{
    public override string ToString() => "DotBrowserActivity";
}
public sealed record DotCursor(long Sequence, double X, double Y, string? TurnId, string? TabId)
{
    public override string ToString() => "DotCursor";
}
public sealed record DotSlackStatus(bool ConnectionPresent, int? WorkspaceCount);
public sealed record DotEmailStatus(string? Status, bool? CanDisableDisclaimer);

/// <summary>The header can be absent even while activity topics are available.</summary>
public sealed record DotActivityOverview(DotHeader? Header, DotPage<DotActivity> Topics)
{
    public override string ToString() => "DotActivityOverview";
}

public sealed partial class DotConversation
{
    private void CheckRoom(JsonNode data)
    {
        if (data.Text("room_id") is string id && id != Profile.RoomId)
            throw new SdkException("Unexpected room in Dot response.", "dot_room_mismatch");
    }

    /// <summary>Absence of a current header is distinct from an inactive header. Other failures propagate.</summary>
    public async Task<DotHeader?> TryGetActivityAsync(CancellationToken ct = default)
    {
        try { return await GetActivityAsync(ct).ConfigureAwait(false); }
        catch (SdkException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    /// <summary>Read activity topics even when this room has no current header. Only a header 404 is optional.</summary>
    public async Task<DotActivityOverview> GetActivityOverviewAsync(string? cursor = null, CancellationToken ct = default)
    {
        var header = await TryGetActivityAsync(ct).ConfigureAwait(false);
        return new(header, await GetTopicsAsync(cursor, ct).ConfigureAwait(false));
    }

    /// <summary>Subscribe once. Use WatchAsync for message synchronization, including after disconnects.</summary>
    public async IAsyncEnumerable<DotNotification> SubscribeAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var stream = _session.Client.Transport.ReadDotStreamAsync(Scope.AccountId, _room + "/live", false, ct);
        await foreach (var frame in stream.ConfigureAwait(false))
        {
            CheckRoom(frame);
            var type = frame.Required("type");
            var kind = type == "calpico-room-live-ready" ? DotNotificationKind.Ready : DotNotificationKind.Unknown;
            if (kind == DotNotificationKind.Ready && frame.Text("room_id") is null) throw JsonFields.Invalid();
            yield return new(kind, type, frame.Number<int>("version"));
        }
    }

    public async Task<DotBrowserActivity> GetBrowserActivityAsync(string messageId, DateTimeOffset minUpdatedAt, CancellationToken ct = default)
    {
        var data = await Get(_room + "/browser-activity?message_id=" + JsonFields.Identifier(messageId) +
            "&min_updated_at=" + Uri.EscapeDataString(minUpdatedAt.UtcDateTime.ToString("O")), ct).ConfigureAwait(false);
        CheckRoom(data);
        return new(data.Text("activity_title"), data.Text("status"), data.Number<bool>("preview_only"), data.Number<bool>("turn_ended"));
    }

    /// <summary>Observe the remote activity cursor. No page URLs, preview links, or browser control are exposed.</summary>
    public async IAsyncEnumerable<DotCursor> WatchCursorAsync(string messageId, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var stream = _session.Client.Transport.ReadDotStreamAsync(Scope.AccountId,
            _room + "/browser-activity/cursor?message_id=" + JsonFields.Identifier(messageId), true, ct);
        await foreach (var frame in stream.ConfigureAwait(false))
        {
            CheckRoom(frame);
            if (frame.Text("type") != "browser-cursor-target") continue;
            var value = frame["payload"];
            if (value.Number<long>("sequence") is not long seq || value.Number<double>("x") is not double x ||
                value.Number<double>("y") is not double y || !double.IsFinite(x) || !double.IsFinite(y)) throw JsonFields.Invalid();
            yield return new(seq, x, y, value.Text("turn_id"), value.Text("tab_id"));
        }
    }

    public async Task<DotSlackStatus> GetSlackStatusAsync(CancellationToken ct = default)
    {
        var data = await Get(_profile + "/channels/slack", ct).ConfigureAwait(false);
        if (data is not JsonObject obj || !obj.ContainsKey("connection")) throw JsonFields.Invalid();
        return new(data["connection"] != null, (data["workspaces"] as JsonArray)?.Count);
    }

    public async Task<DotEmailStatus> GetEmailStatusAsync(CancellationToken ct = default)
    {
        var data = await Get(_profile + "/channels/email", ct).ConfigureAwait(false);
        if (data.Text("aeon_id") is string id && id != Profile.Id) throw JsonFields.Invalid();
        return new(data.Text("status"), data.Number<bool>("can_disable_ai_disclaimer"));
    }
}
