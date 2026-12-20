using CodexGuardian.Core;

namespace CodexGuardian.Tests;

public class QuotaUsageInsightTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BuildsSevenCalendarDayTotalsIncludingEmptyDays()
    {
        var report = Report(
            (Now.AddDays(-2), 300),
            (Now, 700));

        var days = QuotaUsageInsightCalculator.DailyTotals(report, Now);

        Assert.Equal(7, days.Count);
        Assert.Equal(300, days[^3].TotalTokens);
        Assert.Equal(0, days[^2].TotalTokens);
        Assert.Equal(700, days[^1].TotalTokens);
    }

    [Fact]
    public void SingleQuotaSnapshotDoesNotInventPerModelTokenCapacity()
    {
        var resetAt = Now.AddDays(4.5);
        var report = Report(
            (Now.AddDays(-2), 600_000),
            (Now, 400_000));

        var insight = QuotaUsageInsightCalculator.CalculateWeekly(
            new QuotaWindow(20, 10080, resetAt),
            report,
            DateTimeOffset.MinValue,
            Now);

        Assert.NotNull(insight);
        Assert.Null(insight.EstimatedRemainingTokens);
        Assert.Null(insight.RecommendedTodayMaximumTokens);
        Assert.InRange(insight.RecommendedTodayPercent, 10, 20);
        Assert.Equal(80,insight.RemainingQuota);
    }

    [Fact]
    public void AvoidsCapacityEstimateWhenVisibleHistoryStartsAfterReset()
    {
        var resetAt = Now.AddDays(4);
        var insight = QuotaUsageInsightCalculator.CalculateWeekly(
            new QuotaWindow(30, 10080, resetAt),
            Report((Now, 500_000)),
            Now.AddDays(-1),
            Now);

        Assert.NotNull(insight);
        Assert.False(insight.HasCompleteTokenHistory);
        Assert.Null(insight.EstimatedRemainingTokens);
        Assert.Null(insight.RecommendedTodayMaximumTokens);
    }


    [Fact]
    public void ThirtyCalendarDaysUseRequestedOffsetAndExcludeFutureRecords()
    {
        var now = new DateTimeOffset(2026, 9, 12, 0, 15, 0, TimeSpan.FromHours(8));
        var report = Report((now.AddMinutes(-30), 100), (now, 200), (now.AddMinutes(30), 900));
        var daily = QuotaUsageInsightCalculator.DailyTotals(report, now, 30);
        Assert.Equal(30, daily.Count);
        Assert.Equal(100, daily[^2].TotalTokens);
        Assert.Equal(200, daily[^1].TotalTokens);
    }

    [Fact]
    public void CalibratedBudgetDeductsExtraUseInsteadOfIncreasingDailyLimit()
    {
        var observed = Now.AddMinutes(-1);
        var reset = Now.AddDays(4);
        QuotaHistoryEntry[] history = [new(Now.AddDays(-1), null, 60, null, reset, "test")];
        var initial = Report((Now.AddHours(-12), 100_000), (observed, 100_000));
        var later = Report((Now.AddHours(-12), 100_000), (observed, 100_000), (Now, 10_000));
        var window = new QuotaWindow(50, 10080, reset);
        var before = QuotaUsageInsightCalculator.CalculateWeekly(window, initial, DateTimeOffset.MinValue, Now, history, observed)!;
        var after = QuotaUsageInsightCalculator.CalculateWeekly(window, later, DateTimeOffset.MinValue, Now, history, observed)!;
        Assert.True(before.IsCalibrated);
        Assert.Equal(before.RecommendedTodayMaximumTokens, after.RecommendedTodayMaximumTokens);
        Assert.True(after.RecommendedRemainingToday <= before.RecommendedRemainingToday);
        Assert.Equal(10_000, before.EstimatedRemainingTokens - after.EstimatedRemainingTokens);
    }

    [Fact]
    public void ShorterResetScheduleReleasesPointBudgetWithoutInventingExhaustion()
    {
        var report = Report((Now.AddDays(-5), 100_000), (Now.AddDays(-2), 100_000), (Now.AddHours(-1), 100_000));
        var far = QuotaUsageInsightCalculator.CalculateWeekly(new(90, 10080, Now.AddDays(4)), report, DateTimeOffset.MinValue, Now)!;
        var soon = QuotaUsageInsightCalculator.CalculateWeekly(new(90, 10080, Now.AddMinutes(10)), report, DateTimeOffset.MinValue, Now)!;
        Assert.Null(far.EstimatedExhaustionAt);
        Assert.Null(soon.EstimatedExhaustionAt);
        Assert.Null(soon.RemainingAtReset);
        Assert.True(soon.RecommendedTodayPercent>far.RecommendedTodayPercent);
    }

    [Fact]
    public void ExhaustedQuotaDoesNotRequireTokenCalibration()
    {
        var insight = QuotaUsageInsightCalculator.CalculateWeekly(new(100, 10080, Now.AddDays(1)), new([]), DateTimeOffset.MinValue, Now)!;
        Assert.Equal(0, insight.EstimatedRemainingTokens);
        Assert.Equal(0, insight.RecommendedRemainingToday);
        Assert.Equal(Now, insight.EstimatedExhaustionAt);
    }

    [Fact]
    public void StaleQuotaDoesNotProduceFreshBudget()
    {
        var insight = QuotaUsageInsightCalculator.CalculateWeekly(new(30, 10080, Now.AddDays(1)), Report((Now.AddHours(-3), 100)), DateTimeOffset.MinValue, Now, observedAt: Now.AddHours(-2))!;
        Assert.Null(insight.EstimatedRemainingTokens);
    }

    [Fact]
    public void IndependentSparkQuotaIsExcludedFromPrimaryEstimates()
    {
        var rows = Report((Now.AddHours(-1), 1000)).Rows;
        var withSpark = new TokenUsageReport(rows.Concat(rows.Select(r => r with { Model = "gpt-5.3-codex-spark", Usage = new(0,0,0,0,0,9000) })).ToArray());
        var insight = QuotaUsageInsightCalculator.CalculateWeekly(new(20,10080,Now.AddDays(2)), withSpark, DateTimeOffset.MinValue, Now)!;
        Assert.Equal(1000, insight.TokensUsedSinceReset);
        Assert.Null(insight.EstimatedRemainingTokens);
        Assert.Equal(80, insight.RemainingQuota);
    }

    [Fact]
    public void CountdownIncludesEveryUnitAndReachesResetWithoutNegatives()
    {
        var reset = Now.AddDays(4).AddMinutes(3).AddSeconds(2);
        Assert.Equal("4天00时03分02秒", ResetCountdown.Format(reset, Now, true));
        Assert.Equal("4天00时03分01秒", ResetCountdown.Format(reset, Now.AddSeconds(1), true));
        Assert.Equal("等待重置", ResetCountdown.Format(Now, Now.AddSeconds(1), true));
    }

    [Fact]
    public void FullQuotaRestoredLateInDayGetsOneDailyShareNotHourlyScraps()
    {
        var now = new DateTimeOffset(2026,9,12,18,0,0,TimeSpan.FromHours(8));
        var insight = QuotaUsageInsightCalculator.CalculateWeekly(new(0,10080,now.AddDays(7)),new([]),DateTimeOffset.MinValue,now)!;
        Assert.InRange(insight.RecommendedTodayPercent, 12, 15);
        Assert.Null(insight.EstimatedRemainingTokens); // 100% alone cannot be converted into Token capacity.
        Assert.Null(insight.EstimatedExhaustionAt);
    }

    [Fact]
    public void FullRestoreWithoutScheduleChangeStartsNewObservedCycle()
    {
        var reset=Now.AddDays(3);
        QuotaHistoryEntry[] history=[new(Now.AddHours(-2),null,10,null,reset,"test"),new(Now.AddHours(-1),null,100,null,reset,"test")];
        var report=Report((Now.AddHours(-3),900000),(Now.AddMinutes(-30),1000));
        var insight=QuotaUsageInsightCalculator.CalculateWeekly(new(0,10080,reset),report,DateTimeOffset.MinValue,Now,history)!;
        Assert.Equal(Now.AddHours(-1),insight.WindowStartedAt);
        Assert.Equal(1000,insight.TokensUsedSinceReset);
        Assert.Equal(901000,insight.TodayTokens); // Calendar-day use includes calls before a mid-day restore.
    }

    [Fact]
    public void ExhaustedQuotaKeepsRealTodayUseSeparateFromZeroRemainingBudget()
    {
        var insight=QuotaUsageInsightCalculator.CalculateWeekly(new(100,10080,Now.AddDays(2)),Report((Now,5000)),DateTimeOffset.MinValue,Now)!;
        Assert.Equal(5000,insight.TodayTokens);
        Assert.Equal(0,insight.RecommendedTodayMaximumTokens);
        Assert.Equal(0,insight.RecommendedRemainingToday);
        Assert.Equal(Now,insight.EstimatedExhaustionAt);
    }

    [Fact]
    public void UncalibratedLocalUseDoesNotInventAnExhaustionVerdict()
    {
        var observed=Now.AddMinutes(-2);
        var insight=QuotaUsageInsightCalculator.CalculateWeekly(new(50,10080,Now.AddDays(6)),
            Report((observed,1000),(Now,2000)),DateTimeOffset.MinValue,Now,observedAt:observed)!;
        Assert.Null(insight.EstimatedRemainingTokens);
        Assert.True(insight.HasUnmappedConsumption);
        Assert.Null(insight.EstimatedExhaustionAt);
    }

    [Fact]
    public void PartialAllowanceIncreaseDoesNotReuseWholeCycleRatioOrDeclareReset()
    {
        var reset=Now.AddDays(3);
        QuotaHistoryEntry[] history=[new(Now.AddHours(-2),null,10,null,reset,"test"),new(Now.AddHours(-1),null,80,null,reset,"test")];
        var insight=QuotaUsageInsightCalculator.CalculateWeekly(new(20,10080,reset),Report((Now.AddHours(-3),900000)),DateTimeOffset.MinValue,Now,history)!;
        Assert.False(insight.HasObservedRestore);
        Assert.Equal(reset.AddDays(-7),insight.WindowStartedAt);
        Assert.Null(insight.EstimatedRemainingTokens);
    }

    [Fact]
    public void PromiseTodayAllocatesRemainingBalanceButExpiredPromiseIsIgnored()
    {
        var window=new QuotaWindow(20,10080,Now.AddDays(5));
        var report=Report((Now.AddHours(-1),10000));
        var today=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,Now,promisedResetAt:Now.AddMinutes(15))!;
        Assert.Equal(today.EstimatedRemainingTokens,today.RecommendedRemainingToday);
        var expired=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,Now,promisedResetAt:Now.AddMinutes(-1))!;
        Assert.False(expired.UsesPromise);
        Assert.Equal(window.ResetsAt,expired.BudgetDeadline);
    }

    [Fact]
    public void FreshFullQuotaUsesPreviousCycleSampleWithoutCountingOldUse()
    {
        var oldReset=Now.AddDays(-1);
        QuotaHistoryEntry[] history=[new(Now.AddDays(-2),null,80,null,oldReset,"test"),
            new(Now.AddDays(-2).AddHours(1),null,70,null,oldReset,"test")];
        var insight=QuotaUsageInsightCalculator.CalculateWeekly(new(0,10080,Now.AddDays(7)),
            Report((Now.AddDays(-2).AddMinutes(30),2000)),DateTimeOffset.MinValue,Now,history)!;
        Assert.True(insight.UsesHistoricalCalibration);
        Assert.Equal(20000,insight.EstimatedRemainingTokens);
        Assert.Equal(0,insight.TokensUsedSinceReset);
        Assert.True(insight.RecommendedTodayMaximumTokens>0);
        Assert.Null(insight.RemainingAtReset); // A single old interval does not provide an activity history.
    }

    [Fact]
    public void HistoricalSampleNeverSpansDifferentResetSchedules()
    {
        QuotaHistoryEntry[] history=[new(Now.AddDays(-2),null,80,null,Now.AddDays(-1),"test"),
            new(Now.AddDays(-1),null,70,null,Now.AddDays(6),"test")];
        var insight=QuotaUsageInsightCalculator.CalculateWeekly(new(0,10080,Now.AddDays(7)),
            Report((Now.AddDays(-2).AddMinutes(30),2000)),DateTimeOffset.MinValue,Now,history)!;
        Assert.False(insight.UsesHistoricalCalibration);
        Assert.Null(insight.EstimatedRemainingTokens);
    }

    private static TokenUsageReport Report(params (DateTimeOffset Time, long Tokens)[] values) => new(
        values.Select((value, index) => new TokenUsageRow(
            value.Time,
            $"session-{index}",
            $"task-{index}",
            "gpt-test",
            "medium",
            $"response-{index}",
            new TokenUsageCounters(0, 0, 0, 0, 0, value.Tokens)))
        .ToArray());
}
