using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public class ForecastCalibrationTests
{
    [Fact]
    public void InsufficientOrBalancedEvidenceKeepsProbabilityUnchanged()
    {
        Assert.Equal(.4,new ForecastRankCalibration([.9,.95]).Risk(.4));
        Assert.Equal(.4,new ForecastRankCalibration([.05,.15,.25,.35,.45,.55,.65,.75,.85,.95]).Risk(.4));
    }
    [Fact]
    public void CalibrationCanIncreaseOrDecreaseRiskRatherThanAlwaysInflatingIt()
    {
        var high=new ForecastRankCalibration(Enumerable.Repeat(.9,10).ToArray());
        var low=new ForecastRankCalibration(Enumerable.Repeat(.1,10).ToArray());
        Assert.True(high.Risk(.4)>.4);
        Assert.True(low.Risk(.4)<.4);
        Assert.Equal(0,high.Risk(0));Assert.Equal(1,high.Risk(1));
        Assert.True(high.RemainingQuantile(.1)<=high.RemainingQuantile(.5));
        Assert.True(high.RemainingQuantile(.5)<=high.RemainingQuantile(.9));
    }
    [Fact]
    public void FutureTaskStartsCannotRevealWhetherTodayWillBeActive()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,BeijingUsage.Offset);
        var rows=Enumerable.Range(1,20).Where(i=>i%3==0).Select(i=>new TokenUsageRow(now.AddDays(-i).AddHours(10),"a","A","gpt-6-astra","medium",i.ToString(System.Globalization.CultureInfo.InvariantCulture),new(1000,0,0,0,0,1000))).ToArray();
        var a=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(1),.5,1000,now.AddDays(-30))!;
        var b=UsageRhythmForecast.Calculate(new(rows),[new("future",now.AddHours(12),null)],now,now.AddDays(1),.5,1000,now.AddDays(-30))!;
        Assert.Equal(a.Points,b.Points);
        Assert.Equal(a.ExhaustionPercent,b.ExhaustionPercent);
    }
    [Fact]
    public void PlanAfterResetDoesNotDisableCalibrationOrChangeForecast()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,BeijingUsage.Offset);
        var rows=Enumerable.Range(1,28).Select(i=>new TokenUsageRow(now.AddDays(-i).AddHours(10),"a","A","gpt-6-astra","medium",i.ToString(System.Globalization.CultureInfo.InvariantCulture),new(i*1000,0,0,0,0,i*1000))).ToArray();
        var a=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(2),50,1000,now.AddDays(-30))!;
        var b=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(2),50,1000,now.AddDays(-30),[new(BeijingUsage.Date(now.AddDays(4)),0,0)])!;
        Assert.Equal(a.Points,b.Points);Assert.Equal(a.ExhaustionPercent,b.ExhaustionPercent);Assert.False(b.UsesPlans);
    }

    [Fact]
    public void MovingTaskBetweenDirectoriesDoesNotDuplicateSessionIdentity()
    {
        var now=DateTimeOffset.UtcNow;
        var report=new TokenUsageReport([new(now.AddMinutes(-1),"same-id","old directory","model","medium","1",new(100,0,0,0,0,100)),new(now,"same-id","new directory","model","medium","2",new(200,0,0,0,0,200))]);
        var session=Assert.Single(report.Sessions);
        Assert.Equal("new directory",session.TaskLabel);
        Assert.Equal(300,session.Total.TotalTokens);
        Assert.Equal(2,session.Responses.Count);
        Assert.Single(report.Sessions.ToDictionary(item=>item.SessionId));
    }

}
