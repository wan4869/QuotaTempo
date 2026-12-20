using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public sealed class ValueAndCalibrationTests
{
    private static readonly DateTimeOffset Now=new(2026,9,14,8,0,0,TimeSpan.Zero);
    [Fact] public void PricesSeparateOrdinaryCacheWriteAndOutputWithoutDoubleReasoning()
    {
        var row=Row("gpt-6-astra",200000,100000,20000,10000,7000);
        Assert.Equal(1.65m,ApiEquivalentCost.Calculate([row]).Usd);
        Assert.Equal(1.15m,ApiEquivalentCost.Calculate([row],TokenCostPart.Input).Usd);
        Assert.Equal(1.05m,ApiEquivalentCost.Calculate([row],TokenCostPart.UncachedInput).Usd);
        Assert.Equal(.5m,ApiEquivalentCost.Calculate([row],TokenCostPart.Output).Usd);
        Assert.Equal(.35m,ApiEquivalentCost.Calculate([row],TokenCostPart.ReasoningOutput).Usd);
    }
    [Fact] public void LongContextRatesApplyToTheWholeRequest()
    {
        Assert.Equal(5.05m,ApiEquivalentCost.Calculate([Row("gpt-6-astra",300000,100000,20000,10000,0)]).Usd);
        Assert.Equal(.875m,ApiEquivalentCost.Calculate([Row("GPT-5.6-SOL-2026-08-21",200000,100000,20000,10000,0)]).Usd);
    }
    [Theory]
    [InlineData("standard", 200000, "0.16")]
    [InlineData("fast", 200000, "0.32")]
    [InlineData("standard", 300000, "0.495")]
    [InlineData("priority", 300000, "0.99")]
    public void TerraPricesItsOwnUsage(string tier,long input,string usd)
    {
        var value=ApiEquivalentCost.Calculate([Row("gpt-6.1-terra",input,100000,20000,10000,0) with {ServiceTier=tier}]);
        Assert.True(value.Complete);
        Assert.Equal(input+10000,value.PricedTokens);
        Assert.Equal(decimal.Parse(usd,System.Globalization.CultureInfo.InvariantCulture),value.Usd);
    }
    [Fact] public void MissingPricesAndTotalsOnlyAreNotPricedAsZeroUsage()
    {
        var value=ApiEquivalentCost.Calculate([Row("not-a-priced-model",1000,0,0,0,0),new(Now,"s","t","gpt-6-astra","high","r",new(0,0,0,0,0,2000))]);
        Assert.Equal(3000,value.UnpricedTokens);Assert.Equal(0,value.PricedTokens);Assert.False(value.Complete);
    }
    [Fact] public void ModelAliasesShareAValidCalibrationWithoutOtherModels()
    {
        var reset=Now.AddDays(4);var report=new TokenUsageReport([new(Now.AddMinutes(-20),"s","t","GPT-5.6-SOL-2026-08-21","high","r",new(1000,800,0,0,0,1000))]);
        var history=new[]{new QuotaHistoryEntry(Now.AddMinutes(-30),null,100,null,reset,"sample"),new QuotaHistoryEntry(Now,null,98,null,reset,"sample")};
        var projected=QuotaTokenCalibration.ProjectModels(report,history,new(2,10080,reset),Now,Now,Now.AddDays(-7));
        Assert.Single(projected);Assert.Equal("gpt-5.6-sol",projected[0].Model);Assert.Equal(49000,projected[0].Tokens);Assert.True(projected[0].Upper>projected[0].Tokens);
    }
    [Fact] public void SparkUsesItsOwnReturnedWindow()
    {
        var reset=Now.AddHours(2);var bucket=new QuotaBucket("codex_bengalfox","GPT-5.3-Codex-Spark",[new(2,300,reset)],ObservedAt:Now);
        var snapshot=new QuotaSnapshot(Now,"test",null,new(99,10080,Now.AddDays(4)),DataFreshness.Fresh){Buckets=[bucket]};
        var history=new[]{new QuotaHistoryEntry(Now.AddMinutes(-30),null,10,null,Now.AddDays(4),"test",Buckets:[bucket with{Windows=[new(0,300,reset)],ObservedAt=Now.AddMinutes(-30)}])};
        var report=new TokenUsageReport([new(Now.AddMinutes(-20),"s","t","gpt-5.3-codex-spark","medium","r",new(1000,0,0,0,0,1000))]);
        var result=QuotaTokenCalibration.ProjectModels(report,history,snapshot.Weekly!,Now,Now,Now.AddDays(-7),snapshot).Single();
        Assert.True(result.Independent);Assert.Equal(49000,result.Tokens);
    }
    private static TokenUsageRow Row(string model,long input,long cache,long write,long output,long reasoning)=>new(Now,"s","t",model,"high","r",new(input,cache,write,output,reasoning,input+output));
}
