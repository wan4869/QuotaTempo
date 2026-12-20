using CodexGuardian.Core;
using CodexGuardian.Providers;
using CodexGuardian.Storage;

namespace CodexGuardian.Tests;

public sealed class MeterDataTests
{
    [Fact]
    public async Task RefreshesOfficialQuotaAfterSixtySeconds()
    {
        var now=DateTimeOffset.UtcNow;var clock=new Clock(now);
        var probe=new Probe {Snapshot=Snapshot(now),AccountScope="test-account"};
        var provider=new CodexHybridQuotaProvider(new(Path.Combine(TestPaths.Root,"meter-empty"),clock),probe,clock);
        await provider.ReadAsync();clock.Now=now.AddSeconds(30);await provider.ReadAsync();Assert.Equal(1,probe.Calls);
        clock.Now=now.AddSeconds(61);await provider.ReadAsync();Assert.Equal(2,probe.Calls);
    }

    [Fact]
    public async Task AccountChangeDoesNotReusePreviousQuotaWhenReadFails()
    {
        var now=DateTimeOffset.UtcNow;var clock=new Clock(now);
        var probe=new Probe {Snapshot=Snapshot(now),AccountScope="account-a"};
        var provider=new CodexHybridQuotaProvider(new(Path.Combine(TestPaths.Root,"meter-empty"),clock),probe,clock);
        Assert.Equal("account-a",(await provider.ReadAsync()).Snapshot!.AccountScope);
        probe.AccountScope="account-b";probe.Snapshot=null;provider.RequestActiveRefresh();
        Assert.Null((await provider.ReadAsync()).Snapshot);
        probe.Snapshot=Snapshot(now.AddSeconds(1));provider.RequestActiveRefresh();
        Assert.Equal("account-b",(await provider.ReadAsync()).Snapshot!.AccountScope);
    }

    [Fact]
    public async Task SameAccountFailureKeepsLastSuccessfulTimeAndMarksStale()
    {
        var now=DateTimeOffset.UtcNow;var clock=new Clock(now);
        var probe=new Probe {Snapshot=Snapshot(now),AccountScope="account-a"};
        var provider=new CodexHybridQuotaProvider(new(Path.Combine(TestPaths.Root,"meter-empty"),clock),probe,clock);
        await provider.ReadAsync();probe.Snapshot=null;provider.RequestActiveRefresh();
        var result=(await provider.ReadAsync()).Snapshot!;
        Assert.True(result.RefreshFailed);Assert.Equal(now,result.CapturedAt);
    }

    [Fact]
    public async Task HistoryWritesChangesAndAnchorsButNotFailedRefreshes()
    {
        var path=Path.Combine(TestPaths.Root,"meter-history",Guid.NewGuid().ToString("N")+".jsonl");
        using var store=new JsonlQuotaHistoryStore(path);var now=DateTimeOffset.UtcNow;var first=Snapshot(now);
        await store.AppendAsync(first);await store.AppendAsync(first with {CapturedAt=now.AddMinutes(1)});
        Assert.Single(await store.ReadSinceAsync(now));
        await store.AppendAsync(first with {CapturedAt=now.AddMinutes(16)});
        Assert.Equal(2,(await store.ReadSinceAsync(now)).Count);
        await store.AppendAsync(first with {CapturedAt=now.AddMinutes(17),RefreshFailed=true});
        Assert.Equal(2,(await store.ReadSinceAsync(now)).Count);
        await store.AppendAsync(first with {CapturedAt=now.AddMinutes(18),Weekly=first.Weekly! with {UsedPercent=61}});
        Assert.Equal(3,(await store.ReadSinceAsync(now)).Count);
    }

    private static QuotaSnapshot Snapshot(DateTimeOffset now)=>new(now,"meter-test",null,new(60,10080,now.AddDays(3)),DataFreshness.Fresh);
    private sealed class Probe:ICodexQuotaProbe
    {
        public QuotaSnapshot? Snapshot {get;set;}
        public string? AccountScope {get;set;}
        public int Calls {get;private set;}
        public Task<QuotaSnapshot?> ReadAsync(CancellationToken cancellationToken=default){Calls++;return Task.FromResult(Snapshot);}
    }
    private sealed class Clock(DateTimeOffset now):TimeProvider
    {
        public DateTimeOffset Now {get;set;}=now;
        public override DateTimeOffset GetUtcNow()=>Now;
    }
}
