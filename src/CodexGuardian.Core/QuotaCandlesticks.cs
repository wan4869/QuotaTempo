namespace CodexGuardian.Core;

public sealed record DailyQuotaCandle(DateOnly Date, DateTimeOffset From, DateTimeOffset To,
    int Open, int High, int Low, int Close, int Observations, int Consumed, bool ResetStarted)
{
    public bool BalanceAdjusted { get; init; }
}

public static class QuotaCandlesticks
{
    public static IReadOnlyList<DailyQuotaCandle> Calculate(
        IEnumerable<QuotaHistoryEntry> history, string account, DateTimeOffset now)
    {
        var scoped = history.Where(entry => entry.AccountScope == account && entry.CapturedAt <= now)
            .Select(Weekly).OfType<QuotaHistoryEntry>()
            .Where(entry => entry.WeeklyObservedAt <= now && entry.WeeklyResetsAt > entry.WeeklyObservedAt);
        var points = QuotaObservations.StableWeeklyBalances(scoped);
        var result = new List<DailyQuotaCandle>();
        ObservedQuotaPoint? previous = null;
        foreach (var entry in points)
        {
            var point = new ObservedQuotaPoint(entry.WeeklyObservedAt!.Value,
                entry.WeeklyRemainingPercent!.Value, entry.WeeklyResetsAt!.Value);
            var date = BeijingUsage.Date(point.At);
            var reset = previous is not null &&
                (Math.Abs((point.Reset - previous.Reset).TotalMinutes) > 30 ||
                    point.Remaining == 100 && previous.Remaining < 100);
            var adjusted = previous is not null && !reset && point.Remaining > previous.Remaining;
            if (result.Count == 0 || result[^1].Date != date)
                result.Add(new(date, point.At, point.At, point.Remaining, point.Remaining,
                    point.Remaining, point.Remaining, 1, 0, reset) { BalanceAdjusted = adjusted });
            else
            {
                var current = result[^1];
                result[^1] = current with
                {
                    To = point.At, High = Math.Max(current.High, point.Remaining),
                    Low = Math.Min(current.Low, point.Remaining), Close = point.Remaining,
                    Observations = current.Observations + 1,
                    Consumed = current.Consumed + (reset || adjusted ? 0 : Math.Max(0, previous!.Remaining - point.Remaining)),
                    ResetStarted = current.ResetStarted || reset,
                    BalanceAdjusted = current.BalanceAdjusted || adjusted
                };
            }
            previous = point;
        }
        return result;
    }

    private static QuotaHistoryEntry? Weekly(QuotaHistoryEntry entry)
    {
        if (entry.Buckets is not { Count: > 0 })
            return entry.WeeklyRemainingPercent is not null && entry.WeeklyResetsAt is not null ? entry : null;
        var bucket = entry.Buckets.FirstOrDefault(item => item.Id == "codex");
        var window = bucket?.Windows.FirstOrDefault(item => item.WindowMinutes == 10080);
        return window is not null && bucket?.ObservedAt is {} observed
            ? entry with { WeeklyCapturedAt = observed, WeeklyResetsAt = window.ResetsAt,
                WeeklyRemainingPercent = window.RemainingPercent }
            : null;
    }
}

public sealed record DailyTokenChange(long Today, long YesterdayToSameTime)
{
    public double? Percent => YesterdayToSameTime > 0 ? (Today / (double)YesterdayToSameTime - 1) * 100 : null;
}

public static class DailyTokenComparison
{
    public static DailyTokenChange Calculate(IEnumerable<TokenUsageRow> rows, DateTimeOffset now)
    {
        var local = now.ToOffset(BeijingUsage.Offset);
        var start = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 0, 0, local.Offset);
        var yesterdayStart = start.AddDays(-1);
        var yesterdayEnd = now.AddDays(-1);
        long today = 0, yesterday = 0;
        foreach (var row in rows.Where(row => ModelIdentity.IsUserFacing(row.Model)).DistinctBy(row => row.ResponseId))
        {
            if (row.Timestamp >= start && row.Timestamp <= now) today += row.Usage.TotalTokens;
            else if (row.Timestamp >= yesterdayStart && row.Timestamp <= yesterdayEnd) yesterday += row.Usage.TotalTokens;
        }
        return new(today, yesterday);
    }
}
