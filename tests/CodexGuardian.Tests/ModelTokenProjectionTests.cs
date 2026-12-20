using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public class ModelTokenProjectionTests
{
    private static readonly DateTimeOffset Now=new(2026,9,12,12,0,0,TimeSpan.Zero);
    [Fact]
    public void ModelsUseTheirOwnIntervalsInsteadOfSharedTokenRatio()
    {
        var reset=Now.AddDays(3);
        QuotaHistoryEntry[] history=[Point(-4,100,reset),Point(-3,95,reset),Point(-2,90,reset),Point(-1,85,reset)];
        var report=new TokenUsageReport([Row(-3.5,"a",1000),Row(-2.5,"b",2000),Row(-1.5,"a",1000)]);
        var results=QuotaTokenCalibration.ProjectModels(report,history,new(15,10080,reset),Now,Now,Now.AddDays(-7));
        Assert.Equal(17000,results.Single(row=>row.Model=="a").Tokens);
        Assert.Equal(34000,results.Single(row=>row.Model=="b").Tokens);
        Assert.All(results,row=>Assert.True(row.Lower<=row.Tokens && row.Upper>=row.Tokens));
    }
    [Fact]
    public void MixedIntervalsDoNotInventIndependentModelCapacity()
    {
        var reset=Now.AddDays(3);
        var report=new TokenUsageReport([Row(-1.5,"a",600),Row(-1.5,"b",400)]);
        var results=QuotaTokenCalibration.ProjectModels(report,[Point(-2,100,reset),Point(-1,90,reset)],new(10,10080,reset),Now,Now,Now.AddDays(-7));
        Assert.All(results,row=>Assert.Null(row.Tokens));
    }
    [Fact]
    public void SnapshotBoundariesExcludeLaterUseAndExpiredQuotaCannotEstimate()
    {
        var reset=Now.AddDays(3);
        var report=new TokenUsageReport([Row(-1.5,"a",1000),Row(1,"future",10000)]);
        var results=QuotaTokenCalibration.ProjectModels(report,[Point(-2,100,reset),Point(-1,90,reset)],new(10,10080,reset),Now,Now,Now.AddDays(-7));
        Assert.Single(results);
        Assert.All(QuotaTokenCalibration.ProjectModels(report,[],new(10,10080,reset),Now.AddHours(-2),Now,Now.AddDays(-7)),row=>Assert.Null(row.Tokens));
    }
    [Fact]
    public void ExhaustedMainQuotaDoesNotExhaustIndependentSpark()
    {
        var report=new TokenUsageReport([Row(-1,"a",1000),Row(-1,"gpt-5.3-codex-spark",1000)]);
        var results=QuotaTokenCalibration.ProjectModels(report,[],new(100,10080,Now.AddDays(3)),Now,Now,Now.AddDays(-7));
        Assert.Equal(0,results.Single(row=>row.Model=="a").Tokens);
        Assert.Null(results.Single(row=>row.Independent).Tokens);
    }
    private static QuotaHistoryEntry Point(double hours,int remaining,DateTimeOffset reset)=>new(Now.AddHours(hours),null,remaining,null,reset,"test");
    private static TokenUsageRow Row(double hours,string model,long tokens)=>new(Now.AddHours(hours),"a","a",model,"high",model+hours,new(tokens,tokens*9/10,0,0,0,tokens));
}
