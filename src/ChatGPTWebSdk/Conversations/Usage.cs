using ChatGPTWebSdk.Accounts;

namespace ChatGPTWebSdk.Conversations;

public sealed partial class WebSession
{
    public async Task<PlanLimitHistory> GetPlanLimitHistoryAsync(int days = 7, bool includeEstimates = false, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        var path = FormattableString.Invariant($"backend-api/wham/usage/plan_limit_history?days={days}");
        return PlanLimitHistory.FromWeb(await Client.Transport.SendJsonAsync(_owner.AccountId, HttpMethod.Get, path, ct: ct)
            .ConfigureAwait(false), includeEstimates);
    }

    public async Task<DailyUsageReport> GetDailyUsageAsync(DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        if (end < start) throw new ArgumentOutOfRangeException(nameof(end));
        var path = FormattableString.Invariant($"backend-api/wham/usage/daily-token-usage-breakdown?start_date={start:yyyy-MM-dd}&end_date={end:yyyy-MM-dd}&group_by=day");
        return DailyUsageReport.FromWeb(await Client.Transport.SendJsonAsync(_owner.AccountId, HttpMethod.Get, path, ct: ct).ConfigureAwait(false));
    }

    public async Task<LibraryUsage> GetLibraryUsageAsync(CancellationToken ct = default) =>
        LibraryUsage.FromWeb(await Client.Transport.SendJsonAsync(_owner.AccountId, HttpMethod.Get,
            "backend-api/files/library/storage/usage", ct: ct).ConfigureAwait(false));
}
