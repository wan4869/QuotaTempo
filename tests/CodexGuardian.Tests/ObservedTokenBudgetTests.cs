using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public sealed class ObservedTokenBudgetTests
{
    private static readonly DateTimeOffset Now=new(2026,10,22,12,0,0,TimeSpan.Zero);
    private static TokenUsageRow Row(string id,int minutes)=>new(Now.AddMinutes(minutes),"t","Task","gpt-6-sol","high",id,new(1000,0,0,100,0,1100));
    private static readonly QuotaHistoryEntry[] History=[new(Now.AddHours(-1),null,100,null,Now.AddDays(2),"test",AccountScope:"a"),new(Now.AddMinutes(-10),null,93,null,Now.AddDays(2),"test",AccountScope:"a")];
    [Fact]public void NewlySelectedPricedModelUsesRecordedWorkloadWithoutInventingCalls()
    {
        var rows=new[]{Row("a",-30),Row("b",-20)};
        var standard=ObservedTokenBudget.Estimate(rows,History,"gpt-5.4-mini",null,Now)!;
        var fast=ObservedTokenBudget.Estimate(rows,History,"gpt-5.4-mini","fast",Now)!;
        Assert.NotNull(standard);Assert.True(standard.UsesSharedWorkload);Assert.Equal("gpt-5.4-mini",standard.Model);
        Assert.Equal("standard",standard.Service);Assert.Equal(2,standard.RecordedCalls);
        Assert.Equal(standard.TokensPerPoint/2.5,fast.TokensPerPoint,8);
        Assert.DoesNotContain(rows,row=>row.Model=="gpt-5.4-mini");
    }
    [Fact]public void AliasAndIncompleteRowsDoNotEraseAvailableModelEvidence()
    {
        var rows=new[]{Row("a",-30) with{Model="openai/gpt-6-sol-2026-10-01"},Row("b",-20),Row("partial",-1) with{Usage=new(0,0,0,0,0,5000)}};
        var rate=ObservedTokenBudget.Estimate(rows,History,"gpt6sol",null,Now)!;
        Assert.NotNull(rate);Assert.False(rate.UsesSharedWorkload);Assert.Equal(2200d/7,rate.TokensPerPoint,8);
    }
    [Fact]public void SharedWorkloadDoesNotInheritAnotherModelsFastSetting()
    {
        var rows=new[]{Row("a",-30) with{ServiceTier="fast"},Row("b",-20)};
        var rate=ObservedTokenBudget.Estimate(rows,History,"gpt-5.4-mini",null,Now)!;
        Assert.NotNull(rate);Assert.Equal("standard",rate.Service);
    }
    [Fact]public void UnknownPricesAndMissingCalibrationRemainUnavailable()
    {
        var rows=new[]{Row("a",-30),Row("b",-20)};
        Assert.Null(ObservedTokenBudget.Estimate(rows,History,"unpriced-model",null,Now));
        Assert.Null(ObservedTokenBudget.Estimate(rows,[],"gpt-5.4-mini",null,Now));
        Assert.Null(ObservedTokenBudget.Estimate(rows,History,"gpt-5.4-mini","unpriced-tier",Now));
    }
}
