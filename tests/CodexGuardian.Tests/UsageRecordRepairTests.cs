using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class UsageRecordRepairTests
{
    [Fact]
    public async Task LegacyRecordsUseEventDateAndCountOnlyNewUsage()
    {
        var root = Path.Combine(TestPaths.Root, "legacy15", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "sessions", "wrong-date"));
        await File.WriteAllLinesAsync(Path.Combine(root,"sessions","wrong-date","rollout.jsonl"),
        [
            "{\"type\":\"session_meta\",\"payload\":{\"id\":\"thread\"}}",
            "{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-5\"}}",
            Legacy("2026-08-18T15:59:00Z", 100, 100),
            Legacy("2026-08-18T16:01:00Z", 240, 140),
            Legacy("2026-08-18T16:02:00Z", 240, 140)
        ]);
        var since = new DateTimeOffset(2026,8,19,0,0,0,TimeSpan.FromHours(8));
        var report = await new CodexTokenUsageReader(root).ReadAsync(since);
        var row = Assert.Single(report.Rows);
        Assert.Equal(140,row.Usage.TotalTokens);
        Assert.Equal(new DateOnly(2026,8,19),DateOnly.FromDateTime(row.Timestamp.ToOffset(TimeSpan.FromHours(8)).DateTime));
    }

    [Fact]
    public async Task ModernTurnDoesNotDuplicateLegacyMirrorAndEarlierTurnsRemain()
    {
        var root = Path.Combine(TestPaths.Root, "mixed15", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"sessions"));
        await File.WriteAllLinesAsync(Path.Combine(root,"sessions","rollout.jsonl"),
        [
            "{\"type\":\"session_meta\",\"payload\":{\"id\":\"thread\"}}",
            "{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-5\",\"turn_id\":\"old\"}}",
            Legacy("2026-08-18T10:00:00Z",100,100),
            "{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6-astra\",\"turn_id\":\"new\"}}",
            Legacy("2026-08-18T11:00:00Z",250,150),
            "{\"timestamp\":\"2026-08-18T11:00:01Z\",\"type\":\"token_usage_record\",\"payload\":{\"response_id\":\"r\",\"turn_id\":\"new\",\"usage\":{\"total_tokens\":150}}}",
            Legacy("2026-08-18T11:00:02Z",250,150)
        ]);
        var report = await new CodexTokenUsageReader(root).ReadAsync(new DateTimeOffset(2026,8,1,0,0,0,TimeSpan.Zero));
        Assert.Equal(2,report.Rows.Count);
        Assert.Equal(250,report.Total.TotalTokens);
    }

    [Fact]
    public void NoUsageStillGetsFixedResetAndPercentBudget()
    {
        var now = new DateTimeOffset(2026,9,12,10,0,0,TimeSpan.FromHours(8));
        var window = new QuotaWindow(0,10080,now.AddHours(5));
        var first = QuotaUsageInsightCalculator.CalculateWeekly(window,new([]),DateTimeOffset.MinValue,now)!;
        var later = QuotaUsageInsightCalculator.CalculateWeekly(window,new([]),DateTimeOffset.MinValue,now.AddHours(1))!;
        Assert.Equal(window.ResetsAt,first.ResetsAt);
        Assert.Equal(first.ResetsAt,later.ResetsAt);
        Assert.Equal(100,first.RecommendedTodayPercent);
        Assert.Null(first.RecommendedTodayMaximumTokens);
    }

    [Fact]
    public void ResetTodayReleasesAllRemainingTokens()
    {
        var now = new DateTimeOffset(2026,9,12,10,0,0,TimeSpan.FromHours(8));
        var report = new TokenUsageReport([new(now.AddDays(-1),"t","task","gpt-test","high","r",new(0,0,0,0,0,1000))]);
        var insight = QuotaUsageInsightCalculator.CalculateWeekly(new(50,10080,now.AddHours(5)),report,DateTimeOffset.MinValue,now)!;
        Assert.Equal(0,insight.ReservePercent);
        Assert.Equal(insight.EstimatedRemainingTokens,insight.RecommendedRemainingToday);
    }

    [Fact]
    public void PublicSignalUsesRawModelProbabilitiesAndMarksOldData()
    {
        var json="""{"updated_at":"2026-09-12T04:00:00Z","probabilities":{"raw_24h":0.2,"raw_48h":0.4,"rounded_24h":80},"confidence":"low","official_signal":{"at":"2026-09-12T03:00:00Z","signal_type":"promise","url":"https://x.com/thsottiaux/status/123"}}""";
        var signal = CommunityResetSignalProvider.Parse(json);
        Assert.Equal(0.2,signal.Probability24Hours);
        Assert.True(signal.IsCurrent(signal.UpdatedAt.AddHours(1)));
        Assert.False(signal.IsCurrent(signal.UpdatedAt.AddHours(7)));
        Assert.Equal("x.com",signal.MessageUrl!.Host);
        Assert.Throws<JsonException>(()=>CommunityResetSignalProvider.Parse(json.Replace("0.2","1.2",StringComparison.Ordinal)));
    }

    private static string Legacy(string timestamp,long total,long last) => JsonSerializer.Serialize(new
    {
        timestamp,type="event_msg",payload=new { type="token_count", info=new
        { total_token_usage=new { total_tokens=total },last_token_usage=new { total_tokens=last } } }
    });
}
