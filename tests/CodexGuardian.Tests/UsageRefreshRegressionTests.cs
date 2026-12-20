using CodexGuardian.Core;
using CodexGuardian.Storage;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class UsageRefreshRegressionTests
{
    [Fact]
    public void DailyQuotaPreservesSingleSamplesAndCrossMidnightIntervals()
    {
        var midnight=new DateTimeOffset(2026,9,30,0,0,0,BeijingUsage.Offset);var reset=midnight.AddDays(6);
        QuotaHistoryEntry Point(DateTimeOffset at,int left)=>new(at,null,left,null,reset,"fixture");
        var days=QuotaObservations.Daily([Point(midnight.AddMinutes(-10),70),Point(midnight.AddMinutes(5),69),Point(midnight.AddMinutes(35),67)]);
        var today=days[BeijingUsage.Date(midnight)];var yesterday=days[BeijingUsage.Date(midnight.AddDays(-1))];
        Assert.False(yesterday.Known);Assert.Equal(70,yesterday.Remaining);
        Assert.Equal(2,today.Consumed);Assert.Equal(1,today.CrossDayConsumed);Assert.Equal(67,today.Remaining);
    }

    [Fact]
    public void DailyQuotaHandlesRealResetWithoutCountingRefillAsConsumption()
    {
        var at=DateTimeOffset.UtcNow;var oldReset=at.AddMinutes(10);var newReset=at.AddDays(7);
        var days=QuotaObservations.Daily([new(at,null,2,null,oldReset,"fixture"),new(at.AddMinutes(11),null,100,null,newReset,"fixture"),new(at.AddMinutes(20),null,98,null,newReset,"fixture")]);
        Assert.Equal(2,days[BeijingUsage.Date(at)].Consumed);
    }

    [Fact]
    public void NewModelUsesVerifiedRatesAndKeepsItsRecordedTotal()
    {
        var row=new TokenUsageRow(DateTimeOffset.UtcNow,"fixture","fixture","OpenAI/GPT 6.1 Sol-2026-09-30","medium","r",new(10000,9000,0,1000,0,11000));
        var report=new TokenUsageReport([row]);
        Assert.Equal("gpt-6.1-sol",report.Rows[0].Model);Assert.Equal(11000,report.Total.TotalTokens);
        Assert.Equal(.0129m,ApiEquivalentCost.Calculate(report.Rows).Usd);
        Assert.Equal(.3225,CreditTokenProjection.Credits(report.Rows[0])!.Value,6);
        Assert.False(ModelIdentity.IsUserFacing("openai/codex-auto-review"));
        Assert.Equal("gpt-5.6-luna",ModelIdentity.Normalize("GPT5.6LunA"));
    }

    [Fact]
    public void FutureModelAutomaticallyCalibratesWithoutAnAddedPriceEntry()
    {
        var end=DateTimeOffset.UtcNow;var start=end.AddMinutes(-30);var reset=end.AddDays(5);
        var history=new QuotaHistoryEntry[]{new(start,null,54,null,reset,"fixture"),new(end,null,50,null,reset,"fixture")};
        var report=new TokenUsageReport([new(end.AddMinutes(-2),"fixture","fixture","gpt-7-new-model","medium","r",new(360000,300000,0,40000,0,400000))]);
        var result=QuotaTokenCalibration.ProjectModels(report,history,new(50,10080,reset),end,end,start.AddDays(-1)).Single();
        Assert.Equal("gpt-7-new-model",result.Model);Assert.Equal(5000000,result.Tokens);Assert.Equal(1,result.Samples);
    }

    [Theory]
    [InlineData("account-a",true)]
    [InlineData("account-b",false)]
    [InlineData("signed-out",false)]
    public async Task SavedQuotaIsRestoredOnlyForItsKnownAccount(string scope,bool expected)
    {
        var folder=Path.Combine(TestPaths.Root,"saved-quota-"+Guid.NewGuid().ToString("N"));var path=Path.Combine(folder,"history.jsonl");var now=DateTimeOffset.UtcNow;
        using(var history=new JsonlQuotaHistoryStore(path))await history.AppendAsync(new(now.AddMinutes(-5),"fixture",null,new(31,10080,now.AddDays(6)),DataFreshness.Fresh){AccountScope="account-a"});
        var provider=new CodexHybridQuotaProvider(new CodexSessionQuotaProvider(Path.Combine(folder,"sessions")),new UnavailableProbe(scope),TimeProvider.System,path);
        var result=await provider.ReadAsync();Assert.Equal(expected,result.Snapshot is not null);
        if(expected){Assert.True(result.Snapshot!.RefreshFailed);Assert.Equal(69,result.Snapshot.Weekly!.RemainingPercent);Assert.Equal("account-a",result.Snapshot.AccountScope);Assert.Equal(now.AddMinutes(-5),result.Snapshot.CapturedAt);}
    }

    [Fact]
    public async Task TwoWindowsKeepEveryQuotaObservation()
    {
        var path=Path.Combine(TestPaths.Root,"quota-writers-"+Guid.NewGuid().ToString("N")+".jsonl");
        using var first=new JsonlQuotaHistoryStore(path);
        using var second=new JsonlQuotaHistoryStore(path);
        var now=DateTimeOffset.UtcNow;
        await Task.WhenAll(Enumerable.Range(0,24).Select(i=>(i%2==0 ? first : second).AppendAsync(
            new(now.AddSeconds(i),"fixture",null,new(i,10080,now.AddDays(7)),DataFreshness.Fresh))));
        Assert.Equal(24,(await first.ReadSinceAsync(now.AddMinutes(-1))).Count);
    }
    private sealed class UnavailableProbe(string scope):ICodexQuotaProbe
    {public string? AccountScope=>scope;public Task<QuotaSnapshot?> ReadAsync(CancellationToken cancellationToken=default)=>Task.FromResult<QuotaSnapshot?>(null);}
}
