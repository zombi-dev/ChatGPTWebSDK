using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Accounts;

/// <summary>An open set. A model can advertise new efforts without a client release.</summary>
public sealed record ReasoningEffort
{
    public string Value { get; }
    public ReasoningEffort(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ArgumentException("Use a nonempty reasoning effort from the model catalog.");
        Value = value;
    }
    public static ReasoningEffort None { get; } = new("none");
    public static ReasoningEffort Minimal { get; } = new("minimal");
    public static ReasoningEffort Low { get; } = new("low");
    public static ReasoningEffort Medium { get; } = new("medium");
    public static ReasoningEffort High { get; } = new("high");
    public static ReasoningEffort ExtraHigh { get; } = new("xhigh");
    public static ReasoningEffort Min { get; } = new("min");
    public static ReasoningEffort Standard { get; } = new("standard");
    public static ReasoningEffort Extended { get; } = new("extended");
    public static ReasoningEffort Max { get; } = new("max");
    public static ReasoningEffort Ultra { get; } = new("ultra");
    public override string ToString() => Value;
}

public sealed record ModelInfo(string Id, string Name, bool IsDefault, IReadOnlyList<ReasoningEffort> Efforts,
    string? DefaultEffort, IReadOnlyList<string> Tools, long? MaxTokens)
{
    internal static ModelInfo Parse(JsonNode? item, string? defaultId = null)
    {
        if (item is not JsonObject row) throw JsonFields.Invalid();
        string id = row.Text("slug") ?? row.Text("model") ?? row.Required("id");
        static string? Scalar(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var efforts = (row["thinking_efforts"] ?? row["supportedReasoningEfforts"] ?? row["supported_reasoning_levels"]) as JsonArray;
        return new(id, row.Text("displayName") ?? row.Text("title") ?? row.Text("display_name") ?? id,
            id == defaultId || row.Number<bool>("isDefault") == true,
            (efforts ?? []).Select(e => Scalar(e) ?? e.Text("thinking_effort") ?? e.Text("reasoningEffort") ?? e.Text("effort"))
                .OfType<string>().Distinct(StringComparer.Ordinal).Select(s => new ReasoningEffort(s)).ToArray(),
            row.Text("defaultReasoningEffort") ?? row.Text("default_reasoning_level") ?? row.Text("default_thinking_effort"),
            (row["enabled_tools"] as JsonArray ?? []).Select(Scalar).OfType<string>().ToArray(), row.Number<long>("max_tokens"));
    }

    public static IReadOnlyList<ModelInfo> FromWeb(JsonNode catalog) =>
        catalog.Rows("models").Where(m => m.Number<bool>("is_disabled") != true && m.Number<bool>("is_active") != false)
            .Select(m => Parse(m, catalog.Text("default_model_slug"))).DistinctBy(m => m.Id, StringComparer.Ordinal).ToArray();

    public string? Resolve(ReasoningEffort? effort)
    {
        if (effort is null) return null;
        if (Efforts.Contains(effort)) return effort.Value;
        if (effort == ReasoningEffort.High && Efforts.Any(e => e.Value == "extended")) return "extended";
        throw new SdkException("This model did not advertise the requested reasoning effort. Refresh the catalog or omit the effort.", "effort_unavailable");
    }
}
