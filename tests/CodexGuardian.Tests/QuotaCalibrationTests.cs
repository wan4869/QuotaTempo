using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class QuotaCalibrationTests
{
    private static readonly DateTimeOffset Now = new(2026,9,12,12,0,0,TimeSpan.Zero);
    [Fact]
    public void MultipleIntervalsResistLatestOutlier()
    {
        var reset=Now.AddDays(3);
        QuotaHistoryEntry[] history=[Point(-4,100,reset),Point(-3,90,reset),Point(-2,80,reset),Point(-1,70,reset)];
        TokenUsageRow[] rows=[Row(-3.5,"a",1000),Row(-2.5,"a",1000),Row(-1.5,"a",10000)];
        var result=QuotaTokenCalibration.Estimate(history,rows,reset,Now,70,Now.AddDays(-7))!;
        Assert.Equal(100,result.TokensPerPoint);
        Assert.Equal(3,result.Samples);
        Assert.True(result.Lower<=result.TokensPerPoint && result.Upper>=result.TokensPerPoint);
    }
    [Fact]
    public void RecentModelMixOutweighsDifferentModelHistory()
    {
        var oldReset=Now.AddDays(-1);var reset=Now.AddDays(5);
        QuotaHistoryEntry[] history=[Point(-48,100,oldReset),Point(-47,90,oldReset),Point(-46,80,oldReset),
            Point(-4,100,reset),Point(-3,90,reset)];
        TokenUsageRow[] rows=[Row(-47.5,"sol",10000),Row(-46.5,"sol",10000),Row(-3.5,"astra",3000)];
        var result=QuotaTokenCalibration.Estimate(history,rows,reset,Now,90,Now.AddDays(-7))!;
        Assert.Equal(300,result.TokensPerPoint);
    }
    [Fact]
    public void TwoPointNoiseDoesNotSetCapacity()
    {
        var reset=Now.AddDays(5);
        var result=QuotaTokenCalibration.Estimate([Point(-2,100,reset),Point(-1,98,reset)],[Row(-1.5,"a",10000)],reset,Now,98,Now.AddDays(-7));
        Assert.Null(result);
    }
    [Fact]
    public void ForecastStartsAtObservedAllowanceAndNeverRisesBeforeReset()
    {
        var report=new TokenUsageReport(Enumerable.Range(1,14).Select(day=>Row(-day*24,"a",10000)).ToArray());
        var result=UsageRhythmForecast.Calculate(report,[],Now,Now.AddDays(3),50,1000,Now.AddDays(-30),calibrate:false)!;
        var points=result.Points;
        Assert.Equal(50,points[0].Median);
        Assert.Equal(Now.AddDays(3),points[^1].At);
        Assert.All(points.Zip(points.Skip(1)),pair=>Assert.True(pair.First.Median>=pair.Second.Median));
    }
    [Theory]
    [InlineData("task_complete")]
    [InlineData("turn_aborted")]
    public async Task ActivityFollowsLifecycleInsteadOfRecentTokenUse(string ending)
    {
        var root=Path.Combine(TestPaths.Root,"activity",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"sessions"));
        var file=Path.Combine(root,"sessions","live.jsonl");
        await File.WriteAllTextAsync(file,"{\"type\":\"session_meta\",\"payload\":{\"id\":\"a\"}}\n"+Event("task_started"));
        var reader=new CodexTokenUsageReader(root);
        await reader.ReadAsync(Now.AddDays(-1));
        Assert.True(reader.RunningSessions.ContainsKey("a"));
        await File.AppendAllTextAsync(file,Event(ending));
        await reader.ReadAsync(Now.AddDays(-1));
        Assert.Empty(reader.RunningSessions);
        Assert.Equal(Now,Assert.Single(reader.WorkSessions).StartedAt);
        Assert.Equal(Now,reader.WorkSessions[0].EndedAt);
    }
    private static string Event(string type)=>System.Text.Json.JsonSerializer.Serialize(new{timestamp=Now,type="event_msg",payload=new{type}})+"\n";
    private static QuotaHistoryEntry Point(double hours,int remaining,DateTimeOffset reset)=>new(Now.AddHours(hours),null,remaining,null,reset,"test");
    private static TokenUsageRow Row(double hours,string model,long tokens)=>new(Now.AddHours(hours),"a","a",model,"high",hours.ToString(System.Globalization.CultureInfo.InvariantCulture),new(tokens,tokens*9/10,0,0,0,tokens));
}
