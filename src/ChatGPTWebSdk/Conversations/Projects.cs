using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Conversations;

public sealed record ProjectPage<T>(IReadOnlyList<T> Items, string? Cursor)
{
    public override string ToString() => $"ProjectPage ({Items.Count} items)";
}

public sealed record ProjectSummary(string Id, string? Name, bool? Archived, bool? HasMergedChats,
    ProjectPage<ConversationSummary> RecentChats)
{
    public override string ToString() => nameof(ProjectSummary);
}

public sealed partial class WebSession
{
    /// <summary>Read the account sidebar and any requested project chat previews.</summary>
    public async Task<ProjectPage<ProjectSummary>> ListProjectsAsync(string? cursor = null, int limit = 20,
        int conversationsPerProject = 5, bool ownedOnly = false, CancellationToken ct = default)
    {
        var page = await Client.Transport.ProjectPageAsync(_owner.AccountId, null, limit, conversationsPerProject,
            ownedOnly, cursor, ct).ConfigureAwait(false);
        var items = new List<ProjectSummary>();
        foreach (var row in page.Rows("items"))
        {
            if (row is not JsonObject obj || obj["gizmo"] is not JsonObject entry || entry["gizmo"] is not JsonObject project)
                throw JsonFields.Invalid();
            var id = project.Required("id");
            WebChatContext.ValidateProjectId(id);
            var preview = obj["conversations"] is JsonObject chats ? ProjectChats(chats, id, null) :
                new ProjectPage<ConversationSummary>([], null);
            items.Add(new(id, project["display"].Text("name"), project.Number<bool>("is_archived"),
                entry.Number<bool>("has_tpp_conversation"), preview));
        }
        return new(items, Next(page, cursor));
    }

    public async Task<ProjectPage<ConversationSummary>> ListProjectChatsAsync(string projectId, string? cursor = null,
        int limit = 20, bool ownedOnly = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(projectId);
        var page = await Client.Transport.ProjectPageAsync(_owner.AccountId, projectId, limit, 0, ownedOnly, cursor, ct)
            .ConfigureAwait(false);
        return ProjectChats(page, projectId, cursor);
    }

    private static ProjectPage<ConversationSummary> ProjectChats(JsonNode page, string expected, string? cursor)
    {
        var rows = page.Rows("items").Select(ConversationSummary.Parse).ToArray();
        if (rows.Any(row => row.GizmoId != expected))
            throw new SdkException("Returned chat is outside the selected project.", "project_binding_conflict");
        return new(rows, Next(page, cursor));
    }

    private static string? Next(JsonNode page, string? cursor)
    {
        var next = page.Text("cursor");
        if (next != null && next == cursor) throw new SdkException("Project listing repeated a cursor.", "cursor_repeated");
        return next;
    }
}
