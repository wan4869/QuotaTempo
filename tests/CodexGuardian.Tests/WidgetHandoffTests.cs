using CodexGuardian.Core;

namespace CodexGuardian.Tests;

public sealed class WidgetHandoffTests
{
    private static readonly DateTimeOffset Now = new(2026,12,20,0,0,0,TimeSpan.Zero);
    private static readonly AutoPauseRules Rules = new(true,RemainingPercent:10,OnRefill:true);
    private static QuotaSnapshot Observed(int remaining, string account="sample", int seconds=0) =>
        new(Now.AddSeconds(seconds),"sample",null,new QuotaWindow(100-remaining,10080,Now.AddDays(5)),DataFreshness.Fresh)
            { AccountScope=account };

    [Fact]
    public void ReturningToTheSameThresholdDoesNotRepeatPause()
    {
        var decision=new AutoPauseDecision();
        decision.RestoreObservation(Observed(9),Rules,true);
        Assert.Equal(AutoPauseReason.None,decision.Evaluate(Rules,null,Observed(8),Now));
        Assert.Equal(AutoPauseReason.None,decision.Evaluate(Rules,null,Observed(20),Now));
        Assert.Equal(AutoPauseReason.LowQuota,decision.Evaluate(Rules,null,Observed(10),Now));
    }

    [Fact]
    public void RefillRequiresNewObservationInSameAccount()
    {
        var decision=new AutoPauseDecision();
        decision.RestoreObservation(Observed(90,seconds:-10),Rules,false);
        Assert.Equal(AutoPauseReason.None,decision.Evaluate(Rules,null,Observed(100,"other"),Now));
        decision.RestoreObservation(Observed(90,seconds:-10),Rules,false);
        Assert.Equal(AutoPauseReason.None,decision.Evaluate(Rules,null,Observed(100) with {RefreshFailed=true},Now));
        Assert.Equal(AutoPauseReason.Refilled,decision.Evaluate(Rules,null,Observed(100),Now));
        Assert.Equal(AutoPauseReason.None,decision.Evaluate(Rules,null,Observed(100),Now));
    }

    [Fact]
    public void ManualResetRemainsProtectedThroughTransition()
    {
        var decision=new AutoPauseDecision();
        var at=DateTimeOffset.UtcNow;
        decision.RestoreObservation(Observed(55) with {CapturedAt=at.AddSeconds(-5)},Rules,false);
        decision.BeginOwnReset("sample");
        Assert.True(decision.OwnResetProtected);
        decision.EndOwnReset(true,at);
        Assert.True(decision.OwnResetProtected);
        Assert.Equal(AutoPauseReason.None,decision.Evaluate(Rules,null,Observed(100) with {CapturedAt=at},at));
        Assert.False(decision.OwnResetProtected);
    }
}

