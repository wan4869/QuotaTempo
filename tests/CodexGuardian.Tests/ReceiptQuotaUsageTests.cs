using CodexGuardian.Core;
namespace CodexGuardian.Tests;

public sealed class ReceiptQuotaUsageTests
{
    private static readonly DateTimeOffset At=new(2026,10,22,12,0,0,TimeSpan.Zero);
    private static TokenUsageRow Row(string id,int minutes,string? tier=null,long cached=0)=>
        new(At.AddMinutes(minutes),"thread","任务","gpt-6-sol","ultra",id,new(1000,cached,0,100,0,1100)){ServiceTier=tier};
    private static QuotaHistoryEntry[] History(int consumed=7)=>[
        new(At.AddHours(-1),null,100,null,At.AddDays(2),"test",AccountScope:"account"),
        new(At,null,100-consumed,null,At.AddDays(2),"test",AccountScope:"account")];

    [Fact] public void ReceiptUsesObservedAllocationWithoutForecastCharges()
    {
        var standard=Row("a",-30);var fast=Row("b",-20,"fast");
        var estimate=ReceiptQuotaUsage.Calculate([standard,fast],History());
        Assert.Equal(2,estimate.PointsFor([standard])!.Value,8);
        Assert.Equal(5,estimate.PointsFor([fast])!.Value,8);
        Assert.Equal(7,estimate.PointsFor([standard,standard,fast])!.Value,8);
    }
    [Fact] public void LatestCallUsesCalibratedModelCacheAndIncludedFastCost()
    {
        var estimate=ReceiptQuotaUsage.Calculate([Row("a",-30),Row("b",-20,"fast")],History());
        Assert.Equal(2,estimate.PointsFor([Row("new",1)])!.Value,8);
        Assert.Equal(5,estimate.PointsFor([Row("fast",1,"fast")])!.Value,8);
        Assert.Equal(1.04,estimate.PointsFor([Row("cached",1,cached:800)])!.Value,8);
        Assert.Equal(2,estimate.PointsFor([Row("effort",1) with{Effort="low"}])!.Value,8);
    }
    [Fact] public void MissingEvidenceAndUnknownModelAreNotReportedAsZero()
    {
        var row=Row("a",-30);
        var exact=ReceiptQuotaUsage.Calculate([row],History(1));
        Assert.Equal(1,exact.PointsFor([row])!.Value,8);
        Assert.Null(exact.PointsFor([Row("new",1)]));
        Assert.Null(exact.PointsFor([]));
        Assert.Null(ReceiptQuotaUsage.Calculate([],[]).PointsFor([row]));
        var calibrated=ReceiptQuotaUsage.Calculate([row],History());
        Assert.Null(calibrated.PointsFor([Row("unknown",1) with{Model="unknown-model"}]));
    }
    [Fact] public void ResetJumpDoesNotBecomeConsumption()
    {
        var row=Row("a",-30);
        QuotaHistoryEntry[] history=[new(At.AddHours(-1),null,20,null,At.AddDays(1),"test",AccountScope:"a"),
            new(At,null,100,null,At.AddDays(7),"test",AccountScope:"a")];
        Assert.Null(ReceiptQuotaUsage.Calculate([row],history).PointsFor([row]));
    }
}
