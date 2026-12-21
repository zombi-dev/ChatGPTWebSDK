using System.Globalization;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Accounts;

public sealed record LimitBreakdown(string Dimension, string Key, double BasisPoints);
public sealed record LimitPeriod(string PlanType, DateTimeOffset Start, DateTimeOffset End, int? WindowMinutes,
    bool? AccountingComplete, double UsedBasisPoints, IReadOnlyList<LimitBreakdown> Breakdown)
{
    public double UsedPercent => UsedBasisPoints / 100;
}

/// <summary>Service-reported windows only. An approximate report requires explicit opt-in.</summary>
public sealed record PlanLimitHistory(UsageSource Source, bool? CoverageComplete, DateTimeOffset? CoverageStart,
    DateTimeOffset? AsOf, IReadOnlyList<LimitPeriod> Periods)
{
    public static PlanLimitHistory FromWeb(JsonNode response, bool includeEstimates = false)
    {
        var approximate = response.Number<bool>("approximate");
        var source = approximate switch { true => UsageSource.Estimated, false => UsageSource.Reported, null => UsageSource.Unavailable };
        var periods = new List<LimitPeriod>();
        if (source == UsageSource.Reported || source == UsageSource.Estimated && includeEstimates)
        {
            foreach (var row in response.Rows("periods"))
            {
                var start = Date(row, "starts_at") ?? throw JsonFields.Invalid();
                var end = Date(row, "ends_at") ?? throw JsonFields.Invalid();
                if (end <= start) throw JsonFields.Invalid();
                var groups = (row as JsonObject)?["breakdowns"] as JsonArray ?? [];
                var breakdown = groups.SelectMany(g => g.Rows("rows").Select(r =>
                    new LimitBreakdown(g.Required("dimension"), r.Required("key"), Value(r, "basis_points")))).ToArray();
                periods.Add(new(row.Required("plan_type"), start, end, row.Number<int>("window_minutes"),
                    row.Number<bool>("accounting_complete"), Value(row, "used_basis_points"), breakdown));
            }
        }
        return new(source, response.Number<bool>("coverage_complete"), Date(response, "coverage_start"), Date(response, "data_as_of"), periods);
    }

    private static DateTimeOffset? Date(JsonNode? row, string key) =>
        DateTimeOffset.TryParse(row.Text(key), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    internal static double Value(JsonNode? row, string key) => row.Number<double>(key) is double number && double.IsFinite(number)
        ? number : throw JsonFields.Invalid();
}

public sealed record ModelUsage(string Model, string? Speed, double Credits);
public sealed record UsageAttribution(string Model, string? Surface, string? ThreadSource, string? Trigger, double Value);
public sealed record DailyUsage(DateOnly Date, IReadOnlyList<ModelUsage> Models, IReadOnlyList<UsageAttribution> Attribution,
    IReadOnlyDictionary<string, double> Surfaces);

/// <summary>Units are supplied by the service and can be percentages even on the token breakdown endpoint.</summary>
public sealed record DailyUsageReport(string Units, IReadOnlyList<DailyUsage> Days)
{
    public static DailyUsageReport FromWeb(JsonNode data)
    {
        if (data.Required("group_by") != "day") throw JsonFields.Invalid();
        var days = new List<DailyUsage>();
        foreach (var day in data.Rows("data"))
        {
            if (!DateOnly.TryParseExact(day.Required("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw JsonFields.Invalid();
            var models = day.Rows("models").Select(m => new ModelUsage(m.Required("model"), m.Text("speed"),
                PlanLimitHistory.Value(m, "credits"))).ToArray();
            var attribution = ((day as JsonObject)?["attribution"] as JsonArray ?? []).Select(a =>
                new UsageAttribution(a.Required("model"), a.Text("surface"), a.Text("thread_source"),
                    a.Text("turn_trigger"), PlanLimitHistory.Value(a, "value"))).ToArray();
            var surfaces = (day as JsonObject)?["product_surface_usage_values"] as JsonObject ?? new();
            days.Add(new(date, models, attribution, surfaces.ToDictionary(p => p.Key, p => PlanLimitHistory.Value(surfaces, p.Key))));
        }
        return new(data.Required("units"), days);
    }
}

public sealed record LibraryUsageRow(string Category, long UsedBytes, long? Count);
public sealed record LibraryUsage(long? AllowedBytes, long? UsedBytes, long? RemainingBytes, bool? OverLimit,
    string? LimitTier, string? PlanType, IReadOnlyList<LibraryUsageRow> FileTypes, IReadOnlyList<LibraryUsageRow> Sources)
{
    public static LibraryUsage FromWeb(JsonNode data)
    {
        if (data is not JsonObject row) throw JsonFields.Invalid();
        LibraryUsageRow[] Rows(string key, string category) => (row[key] as JsonArray ?? []).Select(r =>
            new LibraryUsageRow(r.Required(category), r.Number<long>("used_bytes") ?? throw JsonFields.Invalid(), r.Number<long>("count"))).ToArray();
        return new(row.Number<long>("allowed_bytes"), row.Number<long>("used_bytes"), row.Number<long>("remaining_bytes"),
            row.Number<bool>("is_over_limit"), row.Text("limit_tier"), row.Text("plan_type"),
            Rows("breakdown_by_file_type", "file_type"), Rows("breakdown_by_source", "source"));
    }
}
