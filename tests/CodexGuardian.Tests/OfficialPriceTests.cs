using CodexGuardian.Core;

namespace CodexGuardian.Tests;

[CollectionDefinition("Isolated prices",DisableParallelization=true)]
public sealed class PriceTestGroup;

[Collection("Isolated prices")]
public sealed class OfficialPriceTests
{
    private const string Page="""
        Prices per 1M tokens.
        Short context up to 272,000 input tokens
        ### Standard pricing data
        | Model | Short context input | Short context output | Short context cached input | Short context 30m write | Short context 12h write | Long context input | Long context output | Long context cached input | Long context 30m write | Long context 12h write |
        | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
        | gpt-example-next | $2 | $10 | $0.2 | $2.5 | $5 | $4 | $15 | $0.4 | $5 | $10 |
        | Model | Input | Output | Cached input |
        | --- | --- | --- | --- |
        | gpt-example-small | $1 | $4 | - |
        ### Fast pricing data
        | Model | Input | Output | Cached input |
        | --- | --- | --- | --- |
        | gpt-example-next | $4 | $20 | $0.4 |
        ### Batch pricing data
        | Model | Input | Output | Cached input |
        | gpt-example-next | $1 | $5 | $0.1 |
        """;
    private static TokenUsageRow Row(long input)=>new(DateTimeOffset.UtcNow,"s","示例","gpt-example-next","high","r",
        new(input,100000,20000,10000,2000,input+10000));

    [Fact]
    public void NewModelPricesHistoricalRowsAndRespectsTierAndThreshold()
    {
        var row=Row(272000);
        Assert.True(ApiEquivalentCost.TryApplyOfficialPrices(Page,DateTimeOffset.UtcNow));
        Assert.True(ApiEquivalentCost.HasModel("openai/GPT-EXAMPLE-NEXT-2026-01-01"));
        Assert.Equal(.474m,ApiEquivalentCost.Calculate([row]).Usd);
        Assert.Equal(.898004m,ApiEquivalentCost.Calculate([Row(272001)]).Usd);
        Assert.False(ApiEquivalentCost.Calculate([row with {ServiceTier="ultrafast"}]).Complete);
        Assert.Equal(.928m,ApiEquivalentCost.Calculate([row with {ServiceTier="priority"}]).Usd);
        var partial=ApiEquivalentCost.Calculate([row,row with {Model="gpt-example-small"}]);
        Assert.Equal(.474m,partial.Usd);
        Assert.Equal(282000,partial.UnpricedTokens);
        Assert.False(partial.Complete);
        Assert.True(ApiEquivalentCost.HasModel("gpt-6.3-astra"));
    }

    [Fact]
    public void InvalidUpdateDoesNotReplaceGoodRates()
    {
        Assert.True(ApiEquivalentCost.TryApplyOfficialPrices(Page,DateTimeOffset.UtcNow));
        var version=ApiEquivalentCost.Revision;
        foreach(var invalid in new[]{"<html>blocked</html>",Page.Replace("$2 | $10","$2 | -"),Page.Replace("272,000","400,000"),Page.Replace("per 1M","per 1K")})
            Assert.False(ApiEquivalentCost.TryApplyOfficialPrices(invalid,DateTimeOffset.UtcNow));
        Assert.Equal(version,ApiEquivalentCost.Revision);
        Assert.Equal(.474m,ApiEquivalentCost.Calculate([Row(272000)]).Usd);
    }

    [Fact]
    public void ExactSnapshotRatesHavePriorityOverGenericNames()
    {
        var row=Row(100000) with { Model="gpt-4o-2024-05-13", Usage=new(100000,0,0,0,0,100000) };
        Assert.Equal(.5m,ApiEquivalentCost.Calculate([row]).Usd);
    }

    [Fact]
    public void CorruptUsageDoesNotReduceEstimatedCost()
    {
        var row=Row(200000) with {Usage=new(100,-10,0,10,0,110)};
        var value=ApiEquivalentCost.Calculate([row]);
        Assert.False(value.Complete);
        Assert.Equal(0,value.PricedTokens);
    }
}
