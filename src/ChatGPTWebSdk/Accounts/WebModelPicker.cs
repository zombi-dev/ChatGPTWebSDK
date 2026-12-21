using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Accounts;

/// <summary>An enabled choice from the account's merged picker, including the service tiers offered for this effort.</summary>
public sealed record WebModelPreset(string GroupId, string Model, string? Effort, string? DefaultTier,
    IReadOnlyList<string> ServiceTiers, string? Lane, string? Title)
{
    internal JsonObject Selection(string? tier)
    {
        if (tier != null && tier != DefaultTier && !ServiceTiers.Contains(tier, StringComparer.Ordinal))
            throw new SdkException("The selected preset does not offer that service tier.", "tier_unavailable");
        return new() { ["picker"] = "merged", ["group_id"] = GroupId, ["model"] = Model,
            ["thinking_effort"] = Effort, ["service_tier"] = tier ?? DefaultTier };
    }
}

public sealed record WebModelPicker(IReadOnlyList<ModelInfo> Models, IReadOnlyList<WebModelPreset> Presets,
    string? DefaultModel, IReadOnlySet<string> CodexEligibleModels)
{
    public static WebModelPicker FromWeb(JsonNode catalog)
    {
        var models = ModelInfo.FromWeb(catalog);
        var ids = models.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var presets = new List<WebModelPreset>();
        foreach (var version in (catalog["versions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (version.Number<bool>("enabled") == false || version.Text("id") is not { Length: > 0 } group) continue;
            foreach (var preset in (version["intelligence_presets"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (preset.Text("preset_type") != "available" || preset.Text("model_slug") is not string model || !ids.Contains(model)) continue;
                var tiers = (preset["service_tier_options"] as JsonArray ?? []).Select(o => o.Text("service_tier"))
                    .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                presets.Add(new(group, model, preset.Text("thinking_effort"), preset.Text("default_service_tier"),
                    tiers, preset.Text("lane"), preset.Text("title")));
            }
        }
        var eligible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in catalog["eligible_codex_model_slugs"] as JsonArray ?? [])
            if (node is JsonValue value && value.TryGetValue<string>(out var id)) eligible.Add(id);
        return new(models, presets, catalog.Text("default_model_slug"), eligible);
    }

    /// <summary>Resolve a listed model without inventing a tier or silently downgrading an effort.</summary>
    public WebModelPreset Select(string model, ReasoningEffort? effort = null, string? group = null)
    {
        var info = Models.FirstOrDefault(m => m.Id == model)
            ?? throw new SdkException("Choose a model in this account's catalog.", "model_unavailable");
        var choices = Presets.Where(p => p.Model == model && (group == null || p.GroupId == group)).Distinct().ToArray();
        var requested = effort == null ? info.DefaultEffort : info.Resolve(effort);
        var matches = choices.Where(p => p.Effort == requested).ToArray();
        if (matches.Length == 1) return matches[0];
        if (effort == null && choices.Length == 1) return choices[0];
        throw new SdkException("Select an enabled model, effort and group from this picker.", "preset_unavailable");
    }
}
