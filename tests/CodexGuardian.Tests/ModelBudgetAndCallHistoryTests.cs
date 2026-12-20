using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class ModelBudgetAndCallHistoryTests
{
    private static readonly DateTimeOffset Now=new(2026,9,30,12,0,0,BeijingUsage.Offset);
    private static TokenUsageRow Row(DateTimeOffset at,string model,string id,long tokens=1_000_000) =>
        new(at,"root","任务",model,"high",id,new(tokens,0,0,0,0,tokens),id){RootTurnId=id};
    private static (TokenUsageReport Report,QuotaHistoryEntry[] History,QuotaWindow Window) Sample()
    {
        var reset=Now.AddDays(3);
        var rows=Enumerable.Range(1,20).Select(day=>Row(new DateTimeOffset(Now.Date.AddDays(-day).AddHours(10),BeijingUsage.Offset),"gpt-6-astra","h"+day,20_000_000)).ToList();
        rows.Add(Row(Now.AddHours(-1),"gpt-6-astra","a"));
        return (new(rows),[new(Now.AddHours(-2),null,80,null,reset,"fixture"),new(Now,null,70,null,reset,"fixture")],new(30,10080,reset));
    }
    [Fact]
    public void SwitchingToCheapModelKeepsPointBudgetAndChangesTokenAllowanceAndRisk()
    {
        var (report,history,window)=Sample();
        var expensive=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,Now,history,currentModel:"gpt-6-astra")!;
        var cheap=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,Now,history,currentModel:"gpt-6-luna")!;
        Assert.Equal(expensive.RecommendedTodayPercent,cheap.RecommendedTodayPercent);
        Assert.Equal(expensive.TodayQuotaUsed,cheap.TodayQuotaUsed);
        Assert.Equal(expensive.RemainingTodayQuota,cheap.RemainingTodayQuota);
        Assert.True(cheap.RecommendedRemainingToday>expensive.RecommendedRemainingToday*50);
        Assert.Equal(70,cheap.RemainingQuota);
        UsageRhythmResult Predict(QuotaUsageInsight insight)=>UsageRhythmForecast.Calculate(report,[],Now,window.ResetsAt,insight.RemainingQuota,
            insight.TokensPerQuotaPoint!.Value,Now.AddDays(-30),calibrate:false,quotaCost:insight.Scenario!.FuturePoints)!;
        Assert.True(Predict(cheap).RawExhaustionPercent<Predict(expensive).RawExhaustionPercent);
        Assert.Equal(0,Predict(cheap).RawExhaustionPercent);
    }
    [Fact]
    public void UnobservedCheapUseDeductsItsOwnCostAndDoesNotGrantNewPointBudget()
    {
        var (report,history,window)=Sample();
        var before=QuotaUsageInsightCalculator.CalculateWeekly(window,report,DateTimeOffset.MinValue,Now,history,Now,currentModel:"gpt-6-luna")!;
        var later=new TokenUsageReport([..report.Rows,Row(Now.AddSeconds(1),"gpt-6-luna","cheap")]);
        var after=QuotaUsageInsightCalculator.CalculateWeekly(window,later,DateTimeOffset.MinValue,Now.AddSeconds(2),history,Now,currentModel:"gpt-6-luna")!;
        Assert.Equal(before.RecommendedTodayPercent,after.RecommendedTodayPercent,6);
        Assert.Equal(.1,after.TodayQuotaUsed-before.TodayQuotaUsed,6);
        Assert.Equal(.1,before.RemainingQuota-after.RemainingQuota,6);
        Assert.True(after.RecommendedRemainingToday<before.RecommendedRemainingToday);
    }
    [Fact]
    public void UnknownPostObservationModelIsNotSilentlyZeroCost()
    {
        var (report,history,window)=Sample();
        var later=new TokenUsageReport([..report.Rows,Row(Now.AddSeconds(1),"new-unknown-model","u")]);
        var result=QuotaUsageInsightCalculator.CalculateWeekly(window,later,DateTimeOffset.MinValue,Now.AddSeconds(2),history,Now,currentModel:"gpt-6-luna")!;
        Assert.True(result.HasUnmappedConsumption);Assert.Null(result.EstimatedRemainingTokens);
    }
    [Fact]
    public void TurnHistoryGroupsChildResponsesWithoutMergingSeparateTurns()
    {
        var rows=new[]{Row(Now,"gpt-6-astra","t1",100),Row(Now.AddSeconds(1),"gpt-6-luna","child",30) with {SessionId="child",RootTurnId="t1"},
            Row(Now.AddDays(-1),"gpt-6-astra","t2",200),Row(Now,"codex-auto-review","auto",999)};
        var turns=TaskCallHistory.Turns(rows);Assert.Equal(2,turns.Count);Assert.Equal(130,turns[0].Total.TotalTokens);
        Assert.Equal(330,turns.Sum(turn=>turn.Total.TotalTokens));Assert.Equal(2,turns[0].Rows.Count);
    }
    [Fact]
    public async Task EffortComesFromMatchingTurnIncludingLateNestedMetadataAndModelSwitchBeforeTokens()
    {
        var home=Path.Combine(TestPaths.Root,"effort-v120-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(home,"sessions"));
        object Entry(string type,object payload,int second)=>new {timestamp=Now.AddSeconds(second),type,payload};
        var lines=new[]{Entry("session_meta",new {id="root"},0),
            Entry("turn_context",new {turn_id="old",model="gpt-6-astra",effort="ultra"},1),
            Entry("token_usage_record",new {turn_id="new",response_id="r",reasoning_effort="",model="gpt-6.1-sol",usage=new {input_tokens=100,output_tokens=10,total_tokens=110}},2),
            Entry("turn_context",new {turn_id="new",root_turn_id="parent",model="gpt-6.1-sol",collaboration_mode=new {settings=new {reasoning_effort="max"}}},3),
            Entry("turn_context",new {turn_id="next",model="gpt-6-luna",reasoning=new {effort="low"}},4)};
        await File.WriteAllLinesAsync(Path.Combine(home,"sessions","fixture.jsonl"),lines.Select(line=>JsonSerializer.Serialize(line)));
        var reader=new CodexTokenUsageReader(home);var report=await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal("max",Assert.Single(report.Rows).Effort);Assert.Equal("parent",report.Rows[0].RootTurnId);
        Assert.Equal("gpt-6-luna",reader.LatestModelSelection!.Model);Assert.Equal("low",reader.LatestModelSelection.Effort);
    }
}
