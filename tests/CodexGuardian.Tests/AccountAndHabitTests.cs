using CodexGuardian.Core;
using CodexGuardian.Providers;
namespace CodexGuardian.Tests;
public class AccountAndHabitTests
{
    [Fact]
    public void AccountBucketKeepsExactCodexTotalAndDate()
    {
        var data=CodexAccountUsageProvider.Parse("""{"result":{"dailyUsageBuckets":[{"startDate":"2026-09-12","tokens":99989932}],"summary":{}}}""")!;
        Assert.Equal(new DateOnly(2026,9,12),Assert.Single(data.Days).Date);
        Assert.Equal(99989932,data.Days[0].TotalTokens);
        Assert.Null(CodexAccountUsageProvider.Parse("""{"result":{"dailyUsageBuckets":null,"summary":{}}}"""));
    }
    [Fact]
    public void NightWithoutHistoricalActivityDoesNotConsumeForecastQuota()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,TimeSpan.FromHours(8));
        var rows=Enumerable.Range(1,14).Select(n=>Row(now.AddDays(-n).AddHours(10),1000)).ToArray();
        var insight=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(3),10,100,now.AddDays(-30),calibrate:false)!;
        Assert.NotNull(insight.MedianExhaustion);
        Assert.Equal(10,insight.MedianExhaustion!.Value.ToOffset(now.Offset).Hour);
        Assert.All(insight.Points.Where(p=>p.At<now.AddHours(10)),p=>Assert.Equal(10,p.Median));
    }
    [Fact]
    public void ForecastIncludesEveryMidnightAndStopsAtReset()
    {
        var now=new DateTimeOffset(2026,9,13,13,15,0,TimeSpan.FromHours(8));
        var rows=Enumerable.Range(1,20).Select(n=>Row(now.AddDays(-n),1000)).ToArray();
        var insight=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(3),80,100,now.AddDays(-30),calibrate:false)!;
        for(var day=1;day<=3;day++) Assert.Contains(insight.Points,p=>p.At==new DateTimeOffset(now.Date,now.Offset).AddDays(day));
        Assert.Equal(now.AddDays(3),insight.Points[^1].At);
        Assert.True(insight.HistoryDays>7);
    }
    [Fact]
    public void HistoricallyIdleWeekendsKeepForecastFlat()
    {
        var now=new DateTimeOffset(2026,9,12,0,0,0,TimeSpan.FromHours(8));
        var rows=Enumerable.Range(1,28).Select(n=>now.AddDays(-n).AddHours(10))
            .Where(at=>at.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday).Select(at=>Row(at,1000)).ToArray();
        var insight=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(3),50,100,now.AddDays(-30),calibrate:false)!;
        Assert.All(insight.Points.Where(point=>point.At<now.AddDays(2)),point=>Assert.Equal(50,point.Median));
    }
    private static TokenUsageRow Row(DateTimeOffset at,long tokens)=>new(at,"a","A","gpt-6-astra","medium",at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),new(tokens,0,0,0,0,tokens));
}
