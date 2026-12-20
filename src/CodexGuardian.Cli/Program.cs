using System.Text.Json;
using CodexGuardian.Providers;

if (args.Contains("--thread-count", StringComparer.OrdinalIgnoreCase))
{
    var names = await new CodexThreadTitleProvider().ReadAsync();
    var usage = await new CodexTokenUsageReader().ReadAsync(DateTimeOffset.UtcNow.AddDays(-7));
    var matchedSessions = usage.Sessions.Count(session => names.ContainsKey(session.SessionId));
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        named_threads = names.Count,
        usage_sessions = usage.Sessions.Count,
        matched_sessions = matchedSessions,
    }, JsonDefaults.Indented));
    return names.Count > 0 && matchedSessions > 0 ? 0 : 1;
}

if (args.Contains("--usage", StringComparer.OrdinalIgnoreCase))
{
    var usage = await new CodexTokenUsageReader().ReadAsync(DateTimeOffset.UtcNow.AddDays(-7));
    var usageOutput = new
    {
        period_days = 7,
        rows = usage.Rows.Count,
        cache_hit_percent = Math.Round(usage.CacheHitPercent, 1),
        totals = usage.Total,
        by_model = usage.Rows.GroupBy(row => new { row.Model, row.Effort })
            .Select(group => new
            {
                group.Key.Model,
                group.Key.Effort,
                usage = group.Aggregate(CodexGuardian.Core.TokenUsageCounters.Empty, (sum, row) => sum + row.Usage),
            })
            .OrderByDescending(row => row.usage.TotalTokens),
    };
    Console.WriteLine(JsonSerializer.Serialize(usageOutput, JsonDefaults.Indented));
    return 0;
}

var provider = new CodexHybridQuotaProvider();
var result = await provider.ReadAsync();

if (result.Snapshot is not { } snapshot)
{
    Console.Error.WriteLine($"{result.ErrorCode}: {result.Message}");
    return 1;
}

var output = new
{
    source = snapshot.Source,
    captured_at = snapshot.CapturedAt,
    freshness = snapshot.Freshness.ToString().ToLowerInvariant(),
    plan = snapshot.PlanType,
    reset_credits_available = snapshot.ResetCreditsAvailable,
    buckets = snapshot.Buckets.Select(bucket => new
    {
        id = bucket.Id,
        name = bucket.Name,
        plan = bucket.PlanType,
        windows = bucket.Windows.Select(window => new
        {
            window_minutes = window.WindowMinutes,
            used_percent = window.UsedPercent,
            remaining_percent = window.RemainingPercent,
            resets_at = window.ResetsAt,
        }),
    }),
    five_hour = snapshot.FiveHour is { } fiveHour ? new
    {
        remaining_percent = fiveHour.RemainingPercent,
        resets_at = fiveHour.ResetsAt,
        observed_at = snapshot.FiveHourObservedAt,
        freshness = snapshot.GetFiveHourFreshness(DateTimeOffset.UtcNow).ToString().ToLowerInvariant(),
    } : null,
    weekly = snapshot.Weekly is { } weekly ? new
    {
        remaining_percent = weekly.RemainingPercent,
        resets_at = weekly.ResetsAt,
        observed_at = snapshot.WeeklyObservedAt,
        freshness = snapshot.GetWeeklyFreshness(DateTimeOffset.UtcNow).ToString().ToLowerInvariant(),
    } : null,
};

Console.WriteLine(JsonSerializer.Serialize(output, JsonDefaults.Indented));
return 0;

internal static class JsonDefaults
{
    public static JsonSerializerOptions Indented { get; } = new() { WriteIndented = true };
}
