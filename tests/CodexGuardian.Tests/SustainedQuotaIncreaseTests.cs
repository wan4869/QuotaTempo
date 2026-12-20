using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public sealed class SustainedQuotaIncreaseTests
{
    private static readonly DateTimeOffset At=new(2026,10,30,0,0,0,BeijingUsage.Offset);
    private static QuotaHistoryEntry P(int minute,int balance)=>new(At.AddMinutes(minute),null,balance,null,At.AddDays(5),"fixture",AccountScope:"account");
    [Fact] public void SustainedPartialRefillKeepsLaterDailyAndTaskConsumption()
    {
        QuotaHistoryEntry[] history=[P(0,54),P(10,51),P(20,76),P(30,75),P(40,56)];
        TokenUsageRow[] rows=[new(At.AddMinutes(5),"task","task","gpt-6.1-sol","high","a",new(1000,0,0,100,0,1100)),new(At.AddMinutes(25),"task","task","gpt-6.1-sol","high","b",new(1000,0,0,100,0,1100)),new(At.AddMinutes(35),"task","task","gpt-6-astra","high","c",new(1000,0,0,100,0,1100))];
        Assert.Equal(23,QuotaObservations.Daily(history)[BeijingUsage.Date(At)].Consumed);
        Assert.Equal(23,TaskQuotaUsage.Calculate(rows,history).ForRows(rows).Points!.Value,8);
        var target=new QuotaTarget("codex","Codex",new(44,10080,At.AddDays(5)),At.AddMinutes(40));
        Assert.Equal(23,QuotaObservations.Calculate(history,target,At,At.AddMinutes(40)).Consumed);
        Assert.Equal(76,QuotaObservations.StableWeeklyBalances(history).ElementAt(2).WeeklyRemainingPercent);
    }
    [Fact] public void MidnightIncreaseDoesNotEraseNextDaysUsage()
    {
        QuotaHistoryEntry[] history=[P(-20,51),P(-10,76),P(0,75),P(10,70)];
        var days=QuotaObservations.Daily(history);
        Assert.Equal(5,days[BeijingUsage.Date(At)].Consumed);
        Assert.Equal(1,days[BeijingUsage.Date(At)].CrossDayConsumed);
    }
    [Fact] public void IncreaseWithoutNextSampleIsPreservedAsObservation()
    {
        Assert.Equal(76,QuotaObservations.StableWeeklyBalances([P(0,51),P(10,76)]).Last().WeeklyRemainingPercent);
        Assert.Equal(0,QuotaObservations.Daily([P(0,51),P(10,76)])[BeijingUsage.Date(At)].Consumed);
    }
}
