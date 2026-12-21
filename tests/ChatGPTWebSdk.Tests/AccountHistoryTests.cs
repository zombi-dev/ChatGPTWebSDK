using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Web;

namespace ChatGPTWebSdk.Tests;

public sealed class AccountHistoryTests
{
    private static JsonObject History() => JsonFields.Parse("""
        {"approximate":true,"coverage_complete":false,"coverage_start":"2026-01-01T00:00:00Z","data_as_of":"2026-01-02T00:00:00Z",
         "periods":[{"plan_type":"future","starts_at":"2026-01-01T00:00:00Z","ends_at":"2026-01-02T00:00:00Z",
            "accounting_complete":false,"window_minutes":1440,"used_basis_points":1234.5,
            "breakdowns":[{"dimension":"model","rows":[{"key":"model-one","basis_points":1200.0}]}]}]}
        """);

    [Theory]
    [InlineData(true, false, UsageSource.Estimated, 0)]
    [InlineData(true, true, UsageSource.Estimated, 1)]
    [InlineData(null, true, UsageSource.Unavailable, 0)]
    [InlineData(null, false, UsageSource.Unavailable, 0)]
    [InlineData(false, false, UsageSource.Reported, 1)]
    [InlineData(false, true, UsageSource.Reported, 1)]
    public void EstimatesMustBeRequested(bool? approximate, bool include, UsageSource source, int count)
    {
        var node = History();
        node["approximate"] = approximate;
        var history = PlanLimitHistory.FromWeb(node, include);
        Assert.Equal(source, history.Source);
        Assert.Equal(count, history.Periods.Count);
        Assert.False(history.CoverageComplete);
        Assert.Equal(1, history.CoverageStart!.Value.Day);
        Assert.Equal(2, history.AsOf!.Value.Day);
        if (count == 0) return;
        var period = Assert.Single(history.Periods);
        Assert.Equal(12.345, period.UsedPercent, 5);
        Assert.False(period.AccountingComplete);
        Assert.Equal(1200d, Assert.Single(period.Breakdown).BasisPoints);
        Assert.Equal("future", period.PlanType);
    }

    [Theory]
    [InlineData("used_basis_points")]
    [InlineData("ends_at")]
    [InlineData("starts_at")]
    [InlineData("plan_type")]
    public void IncompletePeriodIsNotPresentedAsZero(string field)
    {
        var node = History();
        node["periods"]![0]!.AsObject().Remove(field);
        Assert.Throws<SdkException>(() => PlanLimitHistory.FromWeb(node, true));
    }

    [Fact]
    public void InvalidPeriodCannotBeReported()
    {
        var node = History();
        node["periods"]![0]!["ends_at"] = "2025-12-01";
        Assert.Throws<SdkException>(() => PlanLimitHistory.FromWeb(node, true));
    }

    [Fact]
    public async Task UseReportedUnitsAndDoNotExtrapolateStorage()
    {
        using var http = new HttpClient(new RecordingHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            var path = request.RequestUri!.PathAndQuery;
            if (path == "/backend-api/files/library/storage/usage")
                return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse("""
                    {"allowed_bytes":12345678910,"used_bytes":1234,"breakdown_by_file_type":[{"file_type":"pdf","count":2,"used_bytes":1200}],
                    "breakdown_by_source":[{"source":"uploads","used_bytes":1234}]}
                    """)));
            if (path == "/backend-api/wham/usage/plan_limit_history?days=7") return Task.FromResult(FakeWebHandler.Json(History()));
            Assert.Equal("/backend-api/wham/usage/daily-token-usage-breakdown?start_date=2026-01-01&end_date=2026-01-02&group_by=day", path);
            return Task.FromResult(FakeWebHandler.Json(JsonFields.Parse("""
                {"units":"percent","group_by":"day","data":[{"date":"2026-01-01","models":[{"model":"one","speed":"fast","credits":1.5}],
                 "attribution":[{"model":"one","surface":"cli","turn_trigger":"manual","value":0.7}],
                 "product_surface_usage_values":{"cli":0.7,"unknown_new_surface":0.8}}]}
                """)));
        }));
        await using var web = new WebSession(new StaticWebCredentialProvider("test", new() { AccessToken = "test" }),
            new("test", "user"), http: http);
        Assert.Empty((await web.GetPlanLimitHistoryAsync()).Periods);
        var usage = await web.GetDailyUsageAsync(new(2026, 1, 1), new(2026, 1, 2));
        Assert.Equal("percent", usage.Units);
        var day = Assert.Single(usage.Days);
        Assert.Equal(1.5, Assert.Single(day.Models).Credits);
        Assert.Equal(0.7, Assert.Single(day.Attribution).Value);
        Assert.Equal(0.8, day.Surfaces["unknown_new_surface"]);
        var storage = await web.GetLibraryUsageAsync();
        Assert.Equal(12345678910, storage.AllowedBytes);
        Assert.Null(storage.RemainingBytes);
        Assert.Equal(2, Assert.Single(storage.FileTypes).Count);
        Assert.Equal("uploads", Assert.Single(storage.Sources).Category);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => web.GetPlanLimitHistoryAsync(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => web.GetDailyUsageAsync(new(2026, 1, 2), new(2026, 1, 1)));
    }

    [Theory]
    [InlineData("""{"group_by":"month","data":[],"units":"percent"}""")]
    [InlineData("""{"group_by":"day","data":[{"date":"today"}],"units":"credits"}""")]
    [InlineData("""{"group_by":"day","data":[]}""")]
    public void RejectUnusableDailyBreakdowns(string json) =>
        Assert.Throws<SdkException>(() => DailyUsageReport.FromWeb(JsonFields.Parse(json)));
}
