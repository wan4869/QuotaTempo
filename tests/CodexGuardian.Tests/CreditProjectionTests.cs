using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public sealed class CreditProjectionTests
{
    private static readonly DateTimeOffset Now=new(2026,9,14,8,0,0,TimeSpan.Zero);
    private static TokenUsageRow Row(string model,string id)=>new(Now.AddMinutes(-15),id,id,model,"high",id,new(100000,50000,0,10000,5000,110000));
    [Fact] public void MixedModelsCanCalibrateAllThreeWithoutIndependentIntervals()
    {
        var rows=new[]{Row("gpt-5.6-luna","1"),Row("gpt-5.6-terra","2"),Row("gpt-5.4-mini","3")};
        var reset=Now.AddDays(4);var history=new[]{new QuotaHistoryEntry(Now.AddMinutes(-30),null,100,null,reset,"test")};
        var result=QuotaTokenCalibration.ProjectModels(new(rows),history,new(10,10080,reset),Now,Now,Now.AddDays(-7));
        Assert.Equal(3,result.Count);Assert.All(result,p=>{Assert.True(p.Tokens>0);Assert.True(p.Lower<p.Tokens);Assert.True(p.Upper>p.Tokens);Assert.Contains("按已记录调用组成估算",p.Reason);});
        Assert.InRange(result.Single(p=>p.Model=="gpt-5.6-luna").Tokens!.Value/(double)result.Single(p=>p.Model=="gpt-5.6-terra").Tokens!.Value,9.999,10.001);
    }
    [Fact] public void UnknownModelAndEarlierResetCannotBecomeCalibrationCredit()
    {
        var rows=new[]{Row("unknown","1"),Row("gpt-5.6-luna","2")};var reset=Now.AddDays(4);
        var history=new[]{new QuotaHistoryEntry(Now.AddMinutes(-30),null,100,null,reset,"test")};
        Assert.Empty(CreditTokenProjection.Estimate(rows,history,new(10,10080,reset),Now));
        Assert.Empty(CreditTokenProjection.Estimate([rows[1]],history,new(10,10080,reset.AddDays(1)),Now));
    }
    [Fact] public void CreditRatesCountCacheAndOutputOnlyOnce()
    {
        Assert.Equal(.575,CreditTokenProjection.Credits(Row("gpt-5.6-luna","1"))!.Value,6);
        Assert.Equal(5.75,CreditTokenProjection.Credits(Row("gpt-5.6-terra","2"))!.Value,6);
        Assert.Equal(2.16125,CreditTokenProjection.Credits(Row("gpt-5.4-mini","3"))!.Value,6);
    }
    [Fact] public void TerraCreditRatesKeepFastSubscriptionAndPurchasedUsageSeparate()
    {
        var row=Row("gpt-6.1-terra","1") with {ServiceTier="fast"};
        Assert.Equal(5.125,CreditTokenProjection.Credits(row)!.Value,6);
        Assert.Equal(6.40625,CreditTokenProjection.IncludedWeight(row)!.Value,6);
    }
    [Fact] public void TokenMajorityCannotOwnAnExpensiveMixedModelQuotaDrop()
    {
        var reset=Now.AddDays(4);
        var rows=new[]{
            Row("gpt-6-luna","cheap") with {Usage=new(900000,0,0,0,0,900000)},
            Row("gpt-6-astra","heavy") with {Usage=new(100000,0,0,0,0,100000)}};
        var history=new[]{new QuotaHistoryEntry(Now.AddMinutes(-30),null,100,null,reset,"test")};
        Assert.Null(QuotaTokenCalibration.Estimate(history,rows,reset,Now,90,Now.AddDays(-7),"gpt-6-luna"));
        var result=QuotaTokenCalibration.ProjectModels(new(rows),history,new(10,10080,reset),Now,Now,Now.AddDays(-7));
        var cheap=result.Single(p=>p.Model=="gpt-6-luna").Tokens!.Value;
        var heavy=result.Single(p=>p.Model=="gpt-6-astra").Tokens!.Value;
        Assert.InRange(cheap/(double)heavy,99.99,100.01);
    }

    [Fact] public void OneSecondResetJitterKeepsTheSameCalibrationCycle()
    {
        var reset=Now.AddDays(4);var history=new[]{new QuotaHistoryEntry(Now.AddMinutes(-30),null,100,null,reset,"test")};
        var rows=new[]{Row("gpt-5.6-luna","1"),Row("gpt-5.6-terra","2")};
        var exact=CreditTokenProjection.Estimate(rows,history,new(10,10080,reset),Now);
        var jitter=CreditTokenProjection.Estimate(rows,history,new(10,10080,reset.AddSeconds(1)),Now);
        Assert.Equal(exact["gpt-5.6-luna"].Tokens,jitter["gpt-5.6-luna"].Tokens);
    }
}
