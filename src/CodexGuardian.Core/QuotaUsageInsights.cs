namespace CodexGuardian.Core;

public sealed record DailyTokenUsage(DateOnly Date, long TotalTokens);

public sealed record QuotaUsageInsight(
    DateTimeOffset WindowStartedAt,
    DateTimeOffset ResetsAt,
    int UsedPercent,
    long TokensUsedSinceReset,
    long TodayTokens,
    long? EstimatedRemainingTokens,
    long? RecommendedTodayMaximumTokens,
    double AverageDailyTokens,
    DateTimeOffset? EstimatedExhaustionAt,
    bool HasCompleteTokenHistory,
    long? RecommendedRemainingToday = null,
    double RecommendedTodayPercent = 0,
    double ReservePercent = 0,
    int HabitDays = 0,
    bool IsCalibrated = false,
    long? RemainingAtReset = null,
    DateTimeOffset? BudgetDeadline = null,
    bool UsesPromise = false,
    bool HasObservedRestore = false,
    bool UsesHistoricalCalibration = false,
    long? EstimatedRemainingLower = null,
    long? EstimatedRemainingUpper = null,
    int CalibrationSamples = 0,
    IReadOnlyList<QuotaForecastPoint>? Forecast = null)
{
    public ApiValue? TodayApiValue {get;init;}
    public string CurrentModel {get;init;}="";
    public double? TokensPerQuotaPoint {get;init;}
    public double TodayQuotaUsed {get;init;}
    public double RemainingTodayQuota {get;init;}
    public double RemainingQuota {get;init;}
    public bool HasUnmappedConsumption {get;init;}
    public ModelQuotaScenario? Scenario {get;init;}
    public long? ExceededTodayTokens {get;init;}
}

public sealed record QuotaForecastPoint(DateTimeOffset At, double RemainingPercent);

public static class QuotaUsageInsightCalculator
{
    public static IReadOnlyList<DailyTokenUsage> DailyTotals(
        TokenUsageReport report,
        DateTimeOffset now,
        int days = 7)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        var today = DateOnly.FromDateTime(now.DateTime);
        var totals = report.Rows
            .Where(row => row.Timestamp <= now)
            .GroupBy(row => DateOnly.FromDateTime(row.Timestamp.ToOffset(now.Offset).DateTime))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Usage.TotalTokens));

        return Enumerable.Range(0, days)
            .Select(offset => today.AddDays(offset - days + 1))
            .Select(date => new DailyTokenUsage(date, totals.GetValueOrDefault(date)))
            .ToArray();
    }

    // Count recorded tokens after the quota budget is spent, using each call's actual model cost.
    // Changing the model for future work must never reprice past tokens.
    public static long? TokensBeyondQuotaBudget(IEnumerable<TokenUsageRow> rows,double budget,Func<TokenUsageRow,double?> cost)
    {
        var spent=0d;var tokens=0d;
        foreach(var row in rows.OrderBy(row=>row.Timestamp).ThenBy(row=>row.RecordOrdinal))
        {
            if(row.Usage.TotalTokens==0)continue;
            var points=cost(row);if(points is null)return null;
            if(points<=0)continue;
            var fraction=Math.Clamp((spent+points.Value-budget)/points.Value,0,1);
            tokens+=row.Usage.TotalTokens*fraction;spent+=points.Value;
        }
        return (long)Math.Round(tokens);
    }
    public static QuotaUsageInsight? CalculateWeekly(
        QuotaWindow? weeklyWindow,TokenUsageReport report,DateTimeOffset tokenHistoryCutoff,DateTimeOffset now,
        IReadOnlyList<QuotaHistoryEntry>? history=null,DateTimeOffset? observedAt=null,
        DateTimeOffset? promisedResetAt=null,string? currentModel=null,bool includeForecast=true)
    {
        now=now.ToOffset(BeijingUsage.Offset);
        if(weeklyWindow is null || weeklyWindow.WindowMinutes!=10080 || weeklyWindow.ResetsAt<=now)return null;
        var observed=observedAt??now;
        var fresh=QuotaSnapshot.GetFreshness(observed,now) is DataFreshness.Fresh or DataFreshness.Stale;
        var reset=weeklyWindow.ResetsAt;var start=reset.AddDays(-7);
        var deadline=promisedResetAt>now && promisedResetAt<reset ? promisedResetAt.Value : reset;
        var midnight=new DateTimeOffset(now.Date,BeijingUsage.Offset);
        var rows=report.Rows.Where(row=>row.Timestamp<=now && !row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase)).ToArray();
        var entries=(history??[]).Where(entry=>entry.WeeklyObservedAt<=observed).ToArray();
        var cycle=entries.Where(entry=>entry.WeeklyResetsAt==reset && entry.WeeklyRemainingPercent is not null)
            .Append(new(observed,null,weeklyWindow.RemainingPercent,null,reset,"current"))
            .OrderBy(entry=>entry.WeeklyObservedAt).ToArray();
        var restore=cycle.Zip(cycle.Skip(1)).Where(pair=>pair.Second.WeeklyRemainingPercent==100 && pair.First.WeeklyRemainingPercent<=98)
            .Select(pair=>pair.Second.WeeklyObservedAt).LastOrDefault();
        if(restore is { } restored){start=restored;cycle=cycle.Where(entry=>entry.WeeklyObservedAt>=start).ToArray();}
        var today=QuotaObservations.Daily(cycle).GetValueOrDefault(BeijingUsage.Date(now));
        var model=ModelIdentity.Normalize(currentModel??rows.FirstOrDefault()?.Model??"unknown");
        var since=midnight.AddDays(-29);if(tokenHistoryCutoff>since)since=tokenHistoryCutoff;
        var scenario=new ModelQuotaScenario(model,rows,entries,weeklyWindow,observed,since);
        var sample=fresh ? QuotaTokenCalibration.Estimate(entries,rows,reset,observed,weeklyWindow.RemainingPercent,since,model) : null;
        var after=rows.Where(row=>row.Timestamp>observed).Select(row=>(Row:row,Points:scenario.ActualPoints(row))).ToArray();
        var unmapped=after.Any(item=>item.Points is null);
        var afterPoints=after.Where(item=>item.Points is not null).Sum(item=>item.Points!.Value);
        var remainingPoints=fresh ? Math.Max(0,weeklyWindow.RemainingPercent-afterPoints) : 0;
        var todayPoints=(today?.Consumed??0)+after.Where(item=>item.Row.Timestamp>=midnight).Sum(item=>item.Points??0);
        // The opening allowance is measured in quota points, independent of the selected model.
        var opening=Math.Min(100,remainingPoints+todayPoints);
        var reserve=deadline<=midnight.AddDays(1) ? 0 : 2;
        var dailyPoints=DailyQuotaAllowance.Recommend(entries,opening,now,deadline,start);
        var extraPoints=Math.Min(remainingPoints,Math.Max(0,dailyPoints-todayPoints));
        var rate=fresh && !unmapped ? scenario.TokensPerPoint : null;
        long? remaining=rate is >0 ? (long)Math.Round(rate.Value*remainingPoints) : null;
        long? limit=rate is >0 ? (long)Math.Round(rate.Value*dailyPoints) : null;
        long? extra=rate is >0 ? (long)Math.Round(rate.Value*extraPoints) : null;
        if(fresh && weeklyWindow.RemainingPercent==0)remaining=limit=extra=0;
        var todayTokens=rows.Where(row=>row.Timestamp>=midnight).Sum(row=>row.Usage.TotalTokens);
        var usedTokens=rows.Where(row=>row.Timestamp>=start).Sum(row=>row.Usage.TotalTokens);
        var daily=DailyTotals(report,now,8).Take(7).Average(day=>(double)day.TotalTokens);
        var rhythm=includeForecast && rate is >0 ? UsageRhythmForecast.Calculate(report,[],now,deadline,remainingPoints,rate.Value,
            tokenHistoryCutoff,calibrate:false,quotaCost:scenario.FuturePoints) : null;
        return new(start,reset,weeklyWindow.UsedPercent,usedTokens,todayTokens,remaining,limit,daily,
            remainingPoints==0 && fresh ? now : rhythm?.MedianExhaustion,tokenHistoryCutoff<=start,extra,dailyPoints,reserve,
            rhythm?.HistoryDays??0,rate is >0,RemainingAtReset:rhythm?.MedianRemainingTokens,BudgetDeadline:deadline,
            UsesPromise:deadline!=reset,HasObservedRestore:restore is not null,UsesHistoricalCalibration:sample?.Historical==true,
            CalibrationSamples:sample?.Samples??0,Forecast:rhythm?.Points.Select(point=>new QuotaForecastPoint(point.At,point.Median)).ToArray())
        {CurrentModel=model,TokensPerQuotaPoint=rate,TodayQuotaUsed=todayPoints,RemainingTodayQuota=extraPoints,
            RemainingQuota=remainingPoints,HasUnmappedConsumption=unmapped,Scenario=scenario,
            ExceededTodayTokens=TokensBeyondQuotaBudget(rows.Where(row=>row.Timestamp>=midnight && row.Timestamp>=start),dailyPoints,scenario.ActualPoints)};
    }
}
