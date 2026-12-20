using CodexGuardian.Core;
namespace CodexGuardian.Tests;

public sealed class QuotaCandlestickTests
{
    private static readonly DateTimeOffset Noon = new(2026,11,11,12,0,0,TimeSpan.FromHours(8));
    private static QuotaHistoryEntry Point(DateTimeOffset at,int remaining,DateTimeOffset? reset=null,string account="a") =>
        new(at,null,remaining,null,reset??Noon.AddDays(4),"test",AccountScope:account);

    [Fact]
    public void DailyCandlePreservesBothWicksWithoutCountingResetAsConsumption()
    {
        var rows=new[]{Point(Noon.AddHours(-3),64),Point(Noon.AddHours(-2),60),
            Point(Noon.AddHours(-1),100,Noon.AddDays(7)),Point(Noon,98,Noon.AddDays(7))};
        var candles=QuotaCandlesticks.Calculate(rows,"a",Noon);
        var candle=Assert.Single(candles);
        Assert.Equal((64,100,60,98),(candle.Open,candle.High,candle.Low,candle.Close));
        Assert.True(candle.ResetStarted);
        Assert.Equal(6,candle.Consumed);
    }

    [Fact]
    public void SmallSustainedIncreaseIsVisibleWithoutMarkingAReset()
    {
        var candles=QuotaCandlesticks.Calculate([Point(Noon.AddHours(-3),64),Point(Noon.AddHours(-2),59),
            Point(Noon.AddHours(-1),61),Point(Noon,60)],"a",Noon);
        var candle=Assert.Single(candles);
        Assert.Equal((64,64,59,60),(candle.Open,candle.High,candle.Low,candle.Close));
        Assert.False(candle.ResetStarted);
        Assert.True(candle.BalanceAdjusted);
        Assert.Equal(6,candle.Consumed);
    }

    [Fact]
    public void OtherAccountsAndFutureObservationsAreExcluded()
    {
        var candles=QuotaCandlesticks.Calculate([Point(Noon.AddHours(-1),64),Point(Noon,61),
            Point(Noon.AddMinutes(1),10),Point(Noon,20,account:"b")],"a",Noon);
        Assert.Single(candles);
        Assert.Equal(61,candles[0].Close);
        Assert.Equal(2,candles[0].Observations);
    }

    [Fact]
    public void MidnightStartsANewCandleWithoutInventingAnOpeningBalance()
    {
        var midnight=new DateTimeOffset(2026,11,11,0,0,0,TimeSpan.FromHours(8));
        var candles=QuotaCandlesticks.Calculate([Point(midnight.AddMinutes(-5),80),
            Point(midnight.AddMinutes(5),76),Point(midnight.AddMinutes(20),74)],"a",Noon);
        Assert.Equal(2,candles.Count);
        Assert.Equal(76,candles[1].Open);
        Assert.Equal(2,candles[1].Consumed);
        Assert.False(candles[1].ResetStarted);
    }

    [Fact]
    public void TokenComparisonUsesYesterdayAtTheSameLocalTime()
    {
        TokenUsageRow Row(DateTimeOffset at,long amount,string id,string model="gpt-6-luna") =>
            new(at,"s","task",model,"medium",id,new(amount,0,0,0,0,amount));
        var today=Row(Noon.AddHours(-1),60,"today");
        var result=DailyTokenComparison.Calculate([today,today,Row(Noon.AddDays(-1).AddHours(-1),40,"yesterday"),
            Row(Noon.AddDays(-1).AddHours(1),500,"yesterday-later"),Row(Noon,100,"review","codex-auto-review")],Noon);
        Assert.Equal(60,result.Today);
        Assert.Equal(40,result.YesterdayToSameTime);
        Assert.Equal(50d,result.Percent!.Value);
        Assert.Null(DailyTokenComparison.Calculate([today],Noon).Percent);
    }
}
