using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class TiboResetAnnouncementTests
{
    private static readonly DateTimeOffset Posted = new(2026,9,12,3,20,36,TimeSpan.Zero);
    private const string ActualResetSentence = "And of course, a reset is also landing by midnight today.";

    [Fact]
    public void ActualMidnightStatementUsesBayDateNotUtcDate()
    {
        var result = TiboResetInterpreter.Interpret("Hi Astra users. " + ActualResetSentence, Posted);
        Assert.Equal(ResetAnnouncementKind.Automatic,result.Kind);
        Assert.Equal(new DateTimeOffset(2026,9,12,15,0,0,TimeSpan.FromHours(8)),result.Deadline);
        Assert.Equal(new DateOnly(2026,9,11),DateOnly.FromDateTime(result.PostedInBayArea.Date));
        Assert.Equal(TimeSpan.FromHours(-7),result.PostedInBayArea.Offset);
        Assert.Equal("astra",result.Scope);
        Assert.Null(result.BudgetDeadline(Posted.AddHours(1),"pro",false));
        Assert.NotNull(result.BudgetDeadline(Posted.AddHours(1),"pro",true));
    }

    [Fact]
    public void WinterMidnightUsesStandardTime()
    {
        var posted = new DateTimeOffset(2026,1,12,4,0,0,TimeSpan.Zero);
        var result=TiboResetInterpreter.Interpret(ActualResetSentence,posted);
        Assert.Equal(new DateTimeOffset(2026,1,12,16,0,0,TimeSpan.FromHours(8)),result.Deadline);
        Assert.Equal(TimeSpan.FromHours(-8),result.PostedInBayArea.Offset);
    }

    [Theory]
    [InlineData("We'll reset usage tomorrow at 6 pm.",2026,9,13,9)]
    [InlineData("A reset is landing by midnight tomorrow.",2026,9,13,15)]
    [InlineData("We will reset usage on September 13 at 6 pm.",2026,9,14,9)]
    [InlineData("We will reset usage today at 23:00 UTC.",2026,9,13,7)]
    public void ExplicitDatesAndZonesOverrideDefaults(string message,int year,int month,int day,int hour)
    {
        var result=TiboResetInterpreter.Interpret(message,Posted);
        Assert.Equal(new DateTimeOffset(year,month,day,hour,0,0,TimeSpan.FromHours(8)),result.Deadline);
    }

    [Theory]
    [InlineData("Reset cards are landing by midnight today.",ResetAnnouncementKind.ResetCard)]
    [InlineData("We will give everyone a reset credit tomorrow at 6 pm.",ResetAnnouncementKind.ResetCard)]
    [InlineData("Maybe a reset is landing by midnight today.",ResetAnnouncementKind.Unclear)]
    [InlineData("We won't reset usage tomorrow.",ResetAnnouncementKind.Cancelled)]
    [InlineData("The reset has landed.",ResetAnnouncementKind.Completed)]
    [InlineData("Will you reset usage today?",ResetAnnouncementKind.Unclear)]
    [InlineData("A reset is coming soon.",ResetAnnouncementKind.Unclear)]
    public void NonCommitmentsDoNotCreateAutomaticDeadline(string text,ResetAnnouncementKind kind)
    {
        var result=TiboResetInterpreter.Interpret(text,Posted);
        Assert.Equal(kind,result.Kind);
        Assert.Null(result.BudgetDeadline(Posted,"pro",true));
    }

    [Fact]
    public void DateWithoutTimeProducesWindowRatherThanMadeUpExactHour()
    {
        var result=TiboResetInterpreter.Interpret("We will reset usage tomorrow.",Posted);
        Assert.True(result.IsDateOnly);
        Assert.Equal(TimeSpan.FromDays(1),result.Deadline-result.WindowStart);
        Assert.Null(result.BudgetDeadline(result.Deadline!.Value,"pro",true));
    }

    [Fact]
    public void AmbiguousOrMissingDstHoursAreNotGuessed()
    {
        var autumn=TiboResetInterpreter.Interpret("We will reset usage on 2026-11-01 at 1:30 am.",new(2026,10,31,8,0,0,TimeSpan.Zero));
        var spring=TiboResetInterpreter.Interpret("We will reset usage on 2026-03-08 at 2:30 am.",new(2026,3,7,8,0,0,TimeSpan.Zero));
        Assert.Null(autumn.Deadline);
        Assert.Null(spring.Deadline);
    }

    [Fact]
    public void FullTextIsUsedInsteadOfTruncatedCommunitySummary()
    {
        var json=JsonSerializer.Serialize(new { tweet=new { id="123",text="Hi Astra users. Changes are ready. " + ActualResetSentence,created_timestamp=Posted.ToUnixTimeSeconds(),author=new { screen_name="thsottiaux" } } });
        var result=CommunityResetSignalProvider.ParsePost(json,"123");
        Assert.Equal(ResetAnnouncementKind.Automatic,result.Kind);
        Assert.Contains("midnight today",result.Evidence);
        Assert.Throws<JsonException>(()=>CommunityResetSignalProvider.ParsePost(json,"456"));
        Assert.Throws<JsonException>(()=>CommunityResetSignalProvider.ParsePost(json.Replace("thsottiaux","someone",StringComparison.Ordinal),"123"));
    }

    [Fact]
    public void PromiseOnlyChangesBudgetHorizonNotAccountCycleOrCalibration()
    {
        var now=Posted.AddHours(2);
        var normalReset=now.AddDays(3);
        var report=new TokenUsageReport([new(now.AddDays(-1),"t","task","gpt-6-astra","high","r",new(0,0,0,0,0,1000))]);
        var window=new QuotaWindow(50,10080,normalReset);
        var promise=TiboResetInterpreter.Interpret(ActualResetSentence,Posted);
        var baseline=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,now)!;
        var adjusted=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,now,promisedResetAt:promise.Deadline)!;
        Assert.Equal(baseline.WindowStartedAt,adjusted.WindowStartedAt);
        Assert.Equal(normalReset,adjusted.ResetsAt);
        Assert.Equal(baseline.EstimatedRemainingTokens,adjusted.EstimatedRemainingTokens);
        Assert.True(adjusted.UsesPromise);
        Assert.Equal(promise.Deadline,adjusted.BudgetDeadline);
        Assert.Equal(adjusted.EstimatedRemainingTokens,adjusted.RecommendedRemainingToday);
        var overdue=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,now,promisedResetAt:now.AddMinutes(-1))!;
        Assert.False(overdue.UsesPromise);
    }
}
