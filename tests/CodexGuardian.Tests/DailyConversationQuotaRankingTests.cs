using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class DailyConversationQuotaRankingTests
{
    private static readonly DateTimeOffset Noon=new(2026,10,28,12,0,0,BeijingUsage.Offset);
    private static readonly DateOnly Day=BeijingUsage.Date(Noon);
    private static TokenUsageRow Row(string thread,string response,long tokens,DateTimeOffset? at=null)=>new(at??Noon.AddMinutes(-10),thread,thread,"gpt-6-sol","medium",response,new(tokens,0,0,0,0,tokens));
    private static QuotaHistoryEntry Point(DateTimeOffset at,int remaining,DateTimeOffset? reset=null)=>new(at,null,remaining,null,reset??Noon.AddDays(3),"fixture",AccountScope:"account");
    private static CodexUsageIndex Index(TokenUsageRow[] rows,CodexThreadInfo[] threads)=>CodexUsageIndex.Build(new(rows),threads,new());

    [Fact] public void RanksDailyConversationTotalsAndMergesChildCalls()
    {
        TokenUsageRow[] rows=[Row("a","a1",1000),Row("a","a2",2000),Row("child","c",4000),Row("b","b",5000)];
        var index=Index(rows,[new("a","主对话"),new("child","子任务",ParentThreadId:"a",IsSubagent:true),new("b","另一个对话")]);
        var quota=TaskQuotaUsage.Calculate(rows,[Point(Noon.AddHours(-1),100),Point(Noon,88)]);
        var result=DailyConversationQuotaRanking.Calculate(index,quota,Day,Noon);
        Assert.Equal(2,result.Entries.Count);Assert.Equal("主对话",result.Entries[0].Name);
        Assert.Equal(7000,result.Entries[0].Tokens);Assert.Equal(7,result.Entries[0].WeeklyPoints,8);
        Assert.Equal(12,result.TopPoints,8);Assert.Equal(0,result.PartiallyMatchedConversations);
    }

    [Fact] public void DateSelectionUsesLocalMidnightAndExcludesFutureCalls()
    {
        var midnight=new DateTimeOffset(2026,10,28,0,0,0,BeijingUsage.Offset);
        TokenUsageRow[] rows=[Row("yesterday","y",1000,midnight.AddMinutes(-20)),Row("today","t",2000,midnight.AddMinutes(20)),Row("future","f",9000,Noon.AddSeconds(1))];
        var quota=TaskQuotaUsage.Calculate(rows,[Point(midnight.AddHours(-1),100),Point(midnight.AddMinutes(-1),99),Point(midnight,100,Noon.AddDays(7)),Point(midnight.AddHours(1),98,Noon.AddDays(7))]);
        var index=Index(rows,[new("yesterday","昨天"),new("today","今天"),new("future","未来")]);
        Assert.Equal("昨天",Assert.Single(DailyConversationQuotaRanking.Calculate(index,quota,Day.AddDays(-1),Noon).Entries).Name);
        Assert.Equal("今天",Assert.Single(DailyConversationQuotaRanking.Calculate(index,quota,Day,Noon).Entries).Name);
        Assert.Equal(1,DailyConversationQuotaRanking.Calculate(index,quota,Day,Noon).ConversationsWithUsage);
    }

    [Fact] public void UnknownAndCrossMidnightConsumptionIsNotRankedAsZero()
    {
        var midnight=new DateTimeOffset(2026,10,28,0,0,0,BeijingUsage.Offset);
        TokenUsageRow[] rows=[Row("cross","cross",1000,midnight.AddMinutes(2)),Row("unknown","unknown",1000)];
        var quota=TaskQuotaUsage.Calculate(rows,[Point(midnight.AddMinutes(-5),100),Point(midnight.AddMinutes(5),98)]);
        var result=DailyConversationQuotaRanking.Calculate(Index(rows,[new("cross","跨午夜"),new("unknown","未匹配")]),quota,Day,Noon);
        Assert.Empty(result.Entries);Assert.Equal(2,result.ConversationsWithUsage);Assert.Equal(2,result.PartiallyMatchedConversations);
    }

    [Fact] public void OnlyTenActualConsumersAreShownAndInheritedHistoryIsNotChargedAgain()
    {
        var rows=Enumerable.Range(1,12).Select(n=>Row($"t{n}",$"r{n}",n*1000)).ToArray();
        var index=Index(rows,Enumerable.Range(1,12).Select(n=>new CodexThreadInfo($"t{n}",$"对话{n}")).ToArray());
        index=new(index.Tasks.Select(task=>task.Thread.Id=="t1"?task with{InheritedRows=[rows[^1]]}:task).ToArray(),index.Projects);
        var quota=TaskQuotaUsage.Calculate(rows,[Point(Noon.AddHours(-1),100),Point(Noon,22)]);
        var result=DailyConversationQuotaRanking.Calculate(index,quota,Day,Noon);
        Assert.Equal(10,result.Entries.Count);Assert.Equal("t12",result.Entries[0].ThreadId);Assert.DoesNotContain(result.Entries,entry=>entry.ThreadId=="t1");
        Assert.Equal(75,result.TopPoints,8);Assert.Equal(12,result.ConversationsWithUsage);
    }

    [Fact] public void RankingFollowsQuotaWeightsInsteadOfRawTokenTotals()
    {
        TokenUsageRow expensive=new(Noon.AddMinutes(-10),"expensive","Expensive","gpt-6-sol","medium","out",new(0,0,0,1000,0,1000));
        TokenUsageRow cached=new(Noon.AddMinutes(-10),"cached","Cached","gpt-6-sol","medium","cache",new(2000,2000,0,0,0,2000));
        TokenUsageRow[] rows=[expensive,cached];
        Assert.True(CreditTokenProjection.IncludedWeight(expensive)>CreditTokenProjection.IncludedWeight(cached));
        var quota=TaskQuotaUsage.Calculate(rows,[Point(Noon.AddHours(-1),100),Point(Noon,90)]);
        var result=DailyConversationQuotaRanking.Calculate(Index(rows,[new("expensive","输出较多"),new("cached","缓存较多")]),quota,Day,Noon);
        Assert.Equal("expensive",result.Entries[0].ThreadId);Assert.Equal(10,result.TopPoints,8);
    }

    [Fact] public void ResetAndArchivedOrHiddenCallsDoNotInflateRanking()
    {
        TokenUsageRow[] rows=[Row("a","a",1000,Noon.AddHours(-2)),Row("a","b",2000),Row("archived","c",3000),Row("a","review",9000) with{Model="codex-auto-review"}];
        var quota=TaskQuotaUsage.Calculate(new TokenUsageReport(rows).Rows,[Point(Noon.AddHours(-3),10),Point(Noon.AddHours(-1),9),Point(Noon.AddMinutes(-30),100,Noon.AddDays(7)),Point(Noon,98,Noon.AddDays(7))]);
        var result=DailyConversationQuotaRanking.Calculate(Index(rows,[new("a","对话"),new("archived","归档",IsArchived:true)]),quota,Day,Noon);
        var entry=Assert.Single(result.Entries);Assert.Equal(3000,entry.Tokens);Assert.Equal(1.8,entry.WeeklyPoints,8);
        Assert.Empty(DailyConversationQuotaRanking.Calculate(Index(rows,[new("a","对话")]),quota,Day.AddDays(-1),Noon).Entries);
    }
}
