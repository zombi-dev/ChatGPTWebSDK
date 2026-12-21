using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Accounts;

public enum AccountPlan { Unknown, Free, Go, Plus, Pro, ProLite, ProMax, Team, Business, Enterprise, Education }
public enum UsageSource { Unavailable, Reported, Estimated }

public sealed record AccountProfile(string? AccountId, AccountPlan Plan, string? RawPlan, string? Subscription,
    IReadOnlySet<string> Features, bool? IsDeactivated)
{
    public override string ToString() => $"AccountProfile ({Plan})";

    public static AccountPlan Classify(string? value) => value?.Trim().Replace("_", "").Replace("-", "").ToLowerInvariant() switch
    {
        "free" => AccountPlan.Free, "go" => AccountPlan.Go, "plus" => AccountPlan.Plus,
        "pro" => AccountPlan.Pro, "prolite" => AccountPlan.ProLite, "promax" => AccountPlan.ProMax,
        "team" => AccountPlan.Team, "business" => AccountPlan.Business, "enterprise" => AccountPlan.Enterprise,
        "edu" or "eduplus" or "edupro" => AccountPlan.Education,
        "selfservebusinessprolite" or "selfservebusinessusagebased" => AccountPlan.Business, _ => AccountPlan.Unknown
    };

    public static AccountProfile FromWeb(JsonNode response, string? workspaceId = null)
    {
        var rows = (response as JsonObject)?["accounts"] switch
        {
            JsonObject map => map.Select(pair => (key: (string?)pair.Key, value: pair.Value)).ToArray(),
            JsonArray array => array.Select(item => (key: (string?)null, value: item)).ToArray(),
            _ => throw JsonFields.Invalid()
        };
        // The web service also puts a "default" alias beside the entry keyed by its workspace ID.
        var target = workspaceId ?? response.Text("default_account_id") ??
            (rows.Any(row => row.key == "default") ? "default" : null);
        if (target is null && rows.Length != 1)
            throw new SdkException("Select a workspace when account discovery has no unique default.", "workspace_required");
        var matches = rows.Where(row => target is null || row.key == target).ToArray();
        if (matches.Length == 0)
            matches = rows.Where(row => row.value.Text("id") == target || row.value.Text("account_id") == target ||
                (row.value as JsonObject)?["account"].Text("account_id") == target).ToArray();
        if (matches.Length != 1 || matches[0].value is not JsonObject selected)
            throw new SdkException("The selected workspace is unavailable or ambiguous.", "workspace_unavailable");
        var account = selected["account"] as JsonObject ?? selected;
        var raw = account.Text("plan_type");
        var subscription = selected["entitlement"].Text("subscription_plan");
        var plan = Classify(raw);
        if (plan == AccountPlan.Pro && Classify(subscription) is AccountPlan.ProLite or AccountPlan.ProMax)
            plan = Classify(subscription);
        var flags = (selected["features"] as JsonArray ?? []).OfType<JsonValue>()
            .Select(v => v.TryGetValue<string>(out var flag) ? flag : null).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return new(account.Text("account_id") ?? account.Text("id") ?? matches[0].key, plan, raw, subscription,
            flags, account.Number<bool>("is_deactivated"));
    }
}

public sealed record UsageWindow(string Name, double UsedPercent, TimeSpan? Duration, DateTimeOffset? ResetsAt);
public sealed record FeatureAllowance(string Feature, long Remaining, DateTimeOffset? ResetsAt);
public sealed record UsageReport(UsageSource Source, IReadOnlyList<UsageWindow> Windows, bool? Allowed,
    bool? LimitReached, decimal? CreditBalance, bool? UnlimitedCredits)
{
    /// <summary>Windows reported by Codex. No extrapolation to chat messages or subscription allowances.</summary>
    public static UsageReport FromCodex(JsonNode? response, string? limitId = null)
    {
        var root = response as JsonObject;
        var limits = limitId is null ? root?["rateLimits"] as JsonObject ?? root?["rate_limit"] as JsonObject :
            (root?["rateLimitsByLimitId"] as JsonObject)?[limitId] as JsonObject;
        var windows = new List<UsageWindow>();
        void Add(string name, JsonNode? window)
        {
            if ((window.Number<double>("usedPercent") ?? window.Number<double>("used_percent")) is not double percent ||
                !double.IsFinite(percent) || percent < 0) return;
            var seconds = window.Number<long>("limit_window_seconds") ?? window.Number<long>("windowDurationMins") * 60d;
            var reset = window.Number<long>("resetsAt") ?? window.Number<long>("reset_at");
            windows.Add(new(name, percent, seconds is > 0 and < 922337203685 ? TimeSpan.FromSeconds(seconds.Value) : null,
                reset is >= 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(reset.Value) : null));
        }
        Add("primary", limits?["primary"] ?? limits?["primary_window"]);
        Add("secondary", limits?["secondary"] ?? limits?["secondary_window"]);
        var credits = limits?["credits"] ?? (limitId is null ? root?["credits"] : null);
        var allowed = limits.Number<bool>("allowed") ?? (limitId is null ? root.Number<bool>("ordinaryUsageAllowed") : null);
        var reached = limits.Number<bool>("limit_reached");
        var unlimited = credits.Number<bool>("unlimited");
        decimal? balance = decimal.TryParse(credits.Text("balance"), System.Globalization.NumberStyles.AllowDecimalPoint |
            System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var credit) ?
            credit : credits.Number<decimal>("balance");
        return new(windows.Count > 0 || balance != null || unlimited != null || reached != null || allowed != null ?
            UsageSource.Reported : UsageSource.Unavailable, windows, allowed, reached, balance, unlimited);
    }

    public static IReadOnlyList<FeatureAllowance> WebAllowances(JsonNode? initialization)
    {
        var result = new List<FeatureAllowance>();
        foreach (var row in (initialization as JsonObject)?["limits_progress"] as JsonArray ?? [])
            if (row.Text("feature_name") is { Length: > 0 } feature && row.Number<long>("remaining") is >= 0 and var remaining)
                result.Add(new(feature, remaining, DateTimeOffset.TryParse(row.Text("reset_after"), out var reset) ? reset : null));
        return result;
    }
}

public sealed record TokenUsage(long? LifetimeTokens, long? NativeMicroDollars, long? EstimatedMicroDollars, long? EstimatedMicroCredits)
{
    public UsageSource CostSource => NativeMicroDollars.HasValue ? UsageSource.Reported :
        EstimatedMicroDollars.HasValue || EstimatedMicroCredits.HasValue ? UsageSource.Estimated : UsageSource.Unavailable;
}
