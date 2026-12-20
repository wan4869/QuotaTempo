using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public class BeijingRhythmTests
{
    [Fact]
    public void BeijingDayIncludesMidnightAndLastTickButNotAdjacentDays()
    {
        var start=new DateTimeOffset(2026,9,12,0,0,0,BeijingUsage.Offset);
        var report=new TokenUsageReport([Row(start.AddTicks(-1),1),Row(start,10),Row(start.AddDays(1).AddTicks(-1),20),Row(start.AddDays(1),100)]);
        Assert.Equal(30,BeijingUsage.OnDate(report,new(2026,9,12),start.AddDays(2)).TotalTokens);
        Assert.Equal(10,BeijingUsage.OnDate(report,new(2026,9,12),start.AddHours(1)).TotalTokens);
    }
    [Fact]
    public void ZeroUseDaysRemainPossibleAndNightsAreNotFilled()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,BeijingUsage.Offset);
        var rows=Enumerable.Range(1,28).Where(day=>day%3==1).Select(day=>Row(now.AddDays(-day).AddHours(10),1000)).ToArray();
        var result=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(1),.5,1000,now.AddDays(-30))!;
        Assert.InRange(result.ExhaustionPercent,5,85);
        Assert.Null(result.Latest);
        Assert.All(result.Points.Where(point=>point.At<now.AddHours(10)),point=>Assert.Equal(.5,point.Median));
        Assert.All(result.Points,point=>Assert.True(point.Lower<=point.Median && point.Median<=point.Upper));
    }
    [Fact]
    public void ExplicitRestSuppressesConsumptionAndWorkPlanStaysInItsWindow()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,BeijingUsage.Offset);
        var report=new TokenUsageReport(Enumerable.Range(1,20).Select(day=>Row(now.AddDays(-day).AddHours(10),1000)).ToArray());
        var date=BeijingUsage.Date(now);
        var rest=UsageRhythmForecast.Calculate(report,[],now,now.AddDays(1),.5,1000,now.AddDays(-30),[new(date,0,0)])!;
        Assert.Equal(0,rest.ExhaustionPercent);
        var work=UsageRhythmForecast.Calculate(report,[],now,now.AddDays(1),.5,1000,now.AddDays(-30),[new(date,1200,120)])!;
        Assert.Equal(100,work.ExhaustionPercent);
        Assert.True(work.Earliest>=now.AddHours(20));
        Assert.True(work.Latest<=now.AddHours(22));
    }
    [Fact]
    public void ForecastDoesNotUseFutureRowsAndRepeatedRefreshIsDeterministic()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,BeijingUsage.Offset);
        var rows=Enumerable.Range(1,20).Select(day=>Row(now.AddDays(-day).AddHours(10),1000)).ToArray();
        var a=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(3),50,1000,now.AddDays(-30))!;
        var b=UsageRhythmForecast.Calculate(new([..rows,Row(now.AddHours(1),99999999)]),[],now,now.AddDays(3),50,1000,now.AddDays(-30))!;
        Assert.Equal(a.Points,b.Points);
        Assert.Equal(now.AddDays(3),a.Points[^1].At);
        Assert.Null(UsageRhythmForecast.Calculate(new([rows[0]]),[],now,now.AddDays(3),50,1000,now.AddDays(-30)));
    }
    [Fact]
    public void AdjacentTaskTurnsBecomeOneActivityPeriod()
    {
        var now=new DateTimeOffset(2026,9,13,0,0,0,BeijingUsage.Offset);
        var report=new TokenUsageReport(Enumerable.Range(1,14).Select(n=>Row(now.AddDays(-n).AddHours(10),1000)).ToArray());
        CodexWorkSession[] sessions=[new("a",now.AddDays(-1).AddHours(10),now.AddDays(-1).AddHours(10).AddMinutes(5)),
            new("b",now.AddDays(-1).AddHours(10).AddMinutes(10),now.AddDays(-1).AddHours(10).AddMinutes(40))];
        var result=UsageRhythmForecast.Calculate(report,sessions,now,now.AddDays(1),50,1000,now.AddDays(-30))!;
        Assert.Equal(1,result.Sessions);
        Assert.Equal(40,result.MedianSessionMinutes);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BeijingDayGroupingPreservesForecastAcrossTimestampOffsets(bool calibrate)
    {
        var now=new DateTimeOffset(2026,9,30,12,0,0,BeijingUsage.Offset);
        var midnight=new DateTimeOffset(now.Date,BeijingUsage.Offset);
        int[] minutes=[5,10,1425,1435];
        var rows=Enumerable.Range(1,28).Where(day=>day%4!=1)
            .SelectMany(day=>minutes.Select(minute=>Row(midnight.AddDays(-day).AddMinutes(minute),day*100+minute))).ToArray();
        var shifted=rows.Select((row,index)=>row with {Timestamp=row.Timestamp.ToOffset(TimeSpan.FromHours(index%2==0 ? -7 : 12))}).Reverse().ToArray();
        var expected=UsageRhythmForecast.Calculate(new(rows),[],now,now.AddDays(2),50,1000,now.AddDays(-30),calibrate:calibrate)!;
        var actual=UsageRhythmForecast.Calculate(new(shifted),[],now,now.AddDays(2),50,1000,now.AddDays(-30),calibrate:calibrate)!;
        Assert.Equal(28,actual.HistoryDays);
        Assert.Equal(21,actual.ActiveDays);
        Assert.Equal(calibrate ? 10 : 0,actual.CalibrationSamples);
        Assert.Equal(expected.Points,actual.Points);
        Assert.Equal(expected.CommonStartHours,actual.CommonStartHours);
        Assert.Equal(expected with {Points=actual.Points,CommonStartHours=actual.CommonStartHours},actual);
    }
    private static TokenUsageRow Row(DateTimeOffset time,long total)=>new(time,"a","A","gpt-6-astra","medium",time.ToString("O"),new(total,0,0,0,0,total));
}
