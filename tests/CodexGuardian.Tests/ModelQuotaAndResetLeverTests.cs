using CodexGuardian.Core;
using CodexGuardian.Providers;
namespace CodexGuardian.Tests;

public sealed class ModelQuotaAndResetLeverTests
{
    private static readonly string[] ExpectedPinOrder=["b","a","c"];
    private static readonly DateTimeOffset Now=new(2026,10,17,12,0,0,BeijingUsage.Offset);
    private static TokenUsageRow Row(DateTimeOffset at,string id,string model)=>new(at,"task","Sample",model,"high",id,new(1000,0,0,100,0,1100));
    [Fact] public void QuotaBreakdownConservesMatchedPointsAndShowsUnknownRemainder()
    {
        var reset=Now.AddDays(3);var a=Row(Now.AddHours(-1),"a","gpt-6-sol");var b=Row(Now.AddHours(-.5),"b","gpt-5.6-sol");
        var rows=new[]{a,b};var history=new[]{new QuotaHistoryEntry(Now.AddHours(-2),null,100,null,reset,"fixture",AccountScope:"account"),new(Now,null,90,null,reset,"fixture",AccountScope:"account")};
        var data=ModelQuotaUsage.Calculate(new(rows),TaskQuotaUsage.Calculate(rows,history),new(12,10080,reset),Now);
        Assert.Equal(2,data.Models.Count);Assert.Equal(10,data.AttributedPoints,8);Assert.Equal(2,data.UnattributedPoints!.Value,8);Assert.Equal(2200,data.Models.Sum(model=>model.Tokens));
    }
    [Fact] public void TodayUsesBeijingDayAndCycleWindowAndExcludesAutoReview()
    {
        var reset=Now.AddDays(3);var midnight=new DateTimeOffset(Now.Date,BeijingUsage.Offset);
        var rows=new[]{Row(midnight.AddSeconds(-1),"old","gpt-6-sol"),Row(midnight,"today","gpt-5.6-sol"),Row(Now.AddSeconds(1),"future","gpt-6-sol"),Row(midnight,"auto","codex-auto-review")};
        var data=ModelQuotaUsage.Calculate(new(rows),new(),new(50,10080,reset),Now,true);
        Assert.Single(data.Models);Assert.Equal("gpt-5.6-sol",data.Models[0].Model);Assert.Equal(1100,data.Models[0].Tokens);Assert.Null(data.Models[0].WeeklyPoints);Assert.Null(data.UnattributedPoints);
    }
    [Fact] public void CurrentCycleExcludesOldResetAndDoesNotCountSnapshotBouncesTwice()
    {
        var reset=Now.AddDays(3);var rows=new[]{Row(Now.AddHours(-5),"old","gpt-6-sol"),Row(Now.AddHours(-3),"a","gpt-6-sol"),Row(Now.AddHours(-1),"b","gpt-5.6-sol")};
        QuotaHistoryEntry[] history=[new(Now.AddHours(-6),null,100,null,reset.AddDays(-1),"fixture",AccountScope:"account"),
            new(Now.AddHours(-4),null,0,null,reset.AddDays(-1),"fixture",AccountScope:"account"),
            new(Now.AddHours(-4),null,100,null,reset,"fixture",AccountScope:"account"),
            new(Now.AddHours(-2),null,25,null,reset,"fixture",AccountScope:"account"),
            new(Now.AddHours(-1.5),null,40,null,reset,"fixture",AccountScope:"account"),new(Now,null,0,null,reset,"fixture",AccountScope:"account")];
        var attribution=ModelQuotaUsage.AttributeCurrentCycle(rows,history,new(100,10080,reset),Now);
        Assert.Null(attribution.ForRows([rows[0]]).Points);
        Assert.Equal(100,attribution.ForRows(rows).Points!.Value,8);
    }
    [Fact] public void MissingOrExpiredWindowDoesNotInventACycle()
    {
        Assert.Empty(ModelQuotaUsage.Calculate(new([Row(Now,"a","gpt-6-sol")]),new(),null,Now).Models);
        Assert.Null(ModelQuotaUsage.Calculate(new([]),new(),new(10,10080,Now),Now).AccountUsedPoints);
    }
    [Fact] public void ResetRequiresFullCountdownAndCanOnlySubmitOnce()
    {
        var lever=new ResetLeverCountdown();Assert.False(lever.TryBeginSubmission(Now.AddHours(1)));
        lever.PullDown(Now);Assert.Equal(10,lever.SecondsRemaining(Now));Assert.False(lever.TryBeginSubmission(Now.AddSeconds(9.99)));
        Assert.True(lever.TryBeginSubmission(Now.AddSeconds(10)));Assert.False(lever.TryBeginSubmission(Now.AddSeconds(11)));
        lever.PullUp();Assert.Equal(ResetLeverState.Submitting,lever.State);
        lever.Finish(true);lever.PullDown(Now);Assert.Equal(ResetLeverState.Completed,lever.State);
    }
    [Fact] public void PullingUpCancelsAndASecondPullStartsANewTenSeconds()
    {
        var lever=new ResetLeverCountdown();lever.PullDown(Now);lever.PullUp();Assert.False(lever.TryBeginSubmission(Now.AddSeconds(11)));
        lever.PullDown(Now.AddSeconds(12));Assert.Equal(10,lever.SecondsRemaining(Now.AddSeconds(12)));Assert.False(lever.TryBeginSubmission(Now.AddSeconds(20)));Assert.True(lever.TryBeginSubmission(Now.AddSeconds(22)));
    }
    [Fact] public void SidebarPinsOverrideStaleDatabaseAndAreOrderedOnce()
    {
        var catalog=CodexSidebarCatalog.Parse("""{"pinned-thread-ids":["b","a"]}""");
        var threads=catalog.ApplyPinnedState([new("a","A"),new("b","B"),new("c","C",IsPinned:true)]);
        var index=CodexUsageIndex.Build(new([]),threads,catalog);
        Assert.Equal(ExpectedPinOrder,index.Tasks.Select(task=>task.Thread.Id));Assert.False(index.Tasks[2].Thread.IsPinned);
        Assert.True(CodexSidebarCatalog.Parse("{}").ApplyPinnedState([new("a","A",IsPinned:true)])[0].IsPinned);
    }
    [Fact] public void ChatGptPinsAreAccountScopedAndDoNotAddFakeTokenRows()
    {
        const string json="""{"electron-persisted-atom-state":{"chatgpt-sidebar-state-v2":{"one":{"pinnedConversations":[{"conversation":{"id":"chat1","title":"Pinned","updatedAt":"2026-10-17T01:00:00Z"}}]},"two":{"pinnedConversations":[{"conversation":{"id":"chat2","title":"Other"}}]}}}}""";
        var catalog=CodexSidebarCatalog.Parse(json,chatGptAccountId:"one");Assert.Equal("chat1",Assert.Single(catalog.ChatGptPinned).Id);
        Assert.Empty(CodexSidebarCatalog.Parse(json).ChatGptPinned);Assert.Empty(CodexSidebarCatalog.Parse(json,chatGptAccountId:"absent").ChatGptPinned);
        Assert.Empty(CodexUsageIndex.Build(new([]),[],catalog).Tasks);
    }
}
