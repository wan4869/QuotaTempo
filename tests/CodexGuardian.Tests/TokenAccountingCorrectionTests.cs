using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class TokenAccountingCorrectionTests
{
    private static readonly DateTimeOffset At=new(2026,10,23,12,0,0,BeijingUsage.Offset);
    private static TokenUsageRow Row(string id,int minutes,string model="gpt-6.1-sol",string? tier=null)=>
        new(At.AddMinutes(minutes),"session","任务",model,"medium",id,new(1000,0,0,100,0,1100),"turn"){ServiceTier=tier};
    private static QuotaHistoryEntry Point(int minutes,int remaining,DateTimeOffset? reset=null)=>new(At.AddMinutes(minutes),null,remaining,null,reset??At.AddDays(2),"fixture",AccountScope:"account");
    private static string Line(string type,object payload,int seconds)=>JsonSerializer.Serialize(new{timestamp=At.AddSeconds(seconds),type,payload});
    private static async Task<TokenUsageReport> Read(params string[] lines)
    {
        var home=Path.Combine(TestPaths.Root,"accounting-corrections",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home,"sessions"));
        await File.WriteAllLinesAsync(Path.Combine(home,"sessions","records.jsonl"),lines);
        return await new CodexTokenUsageReader(home).ReadAsync(At.AddDays(-1));
    }

    [Fact] public async Task InheritedChildSnapshotDoesNotChargeTheParentsLastResponseAgain()
    {
        var report=await Read(
            Line("session_meta",new{id="child",parent_thread_id="parent"},0),
            Line("turn_context",new{turn_id="parent-turn",model="gpt-6.1-sol"},0),
            Line("event_msg",new{type="token_count",info=new{total_token_usage=new{input_tokens=1400,output_tokens=100,total_tokens=1500},last_token_usage=new{input_tokens=900,output_tokens=100,total_tokens=1000}}},0),
            Line("event_msg",new{type="task_started",turn_id="child-turn"},1),
            Line("turn_context",new{turn_id="child-turn",model="gpt-6.1-sol"},1),
            Line("token_usage_record",new{response_id="child-response",turn_id="child-turn",usage=new{input_tokens=180,output_tokens=20,total_tokens=200}},2),
            Line("event_msg",new{type="token_count",info=new{total_token_usage=new{input_tokens=1580,output_tokens=120,total_tokens=1700},last_token_usage=new{input_tokens=180,output_tokens=20,total_tokens=200}}},2));
        Assert.Equal(200,Assert.Single(report.RecordedRows).Usage.TotalTokens);
    }
    [Fact] public async Task LegacyChildKeepsOwnIncrementAfterInheritedBaseline()
    {
        var report=await Read(
            Line("session_meta",new{id="child",parent_thread_id="parent"},0),
            Line("turn_context",new{turn_id="child-turn",model="gpt-6.1-sol"},0),
            Line("event_msg",new{type="token_count",info=new{total_token_usage=new{input_tokens=1400,output_tokens=100,total_tokens=1500},last_token_usage=new{input_tokens=900,output_tokens=100,total_tokens=1000}}},0),
            Line("event_msg",new{type="token_count",info=new{total_token_usage=new{input_tokens=1580,output_tokens=120,total_tokens=1700},last_token_usage=new{input_tokens=180,output_tokens=20,total_tokens=200}}},2));
        Assert.Equal(200,Assert.Single(report.RecordedRows).Usage.TotalTokens);
    }
    [Fact] public async Task RevisedResponseReplacesEarlierCountAndStillMatchesLegacyMirror()
    {
        var report=await Read(
            Line("session_meta",new{id="session"},0),
            Line("turn_context",new{turn_id="turn",model="gpt-6.1-sol",effort="medium"},0),
            Line("token_usage_record",new{response_id="response",turn_id="turn",usage=new{input_tokens=900,output_tokens=100,total_tokens=1000}},1),
            Line("token_usage_record",new{response_id="response",turn_id="turn",usage=new{input_tokens=1400,output_tokens=100,total_tokens=1500}},2),
            Line("event_msg",new{type="token_count",info=new{total_token_usage=new{input_tokens=1400,output_tokens=100,total_tokens=1500},last_token_usage=new{input_tokens=1400,output_tokens=100,total_tokens=1500}}},3));
        Assert.Equal(1500,Assert.Single(report.Rows).Usage.TotalTokens);
    }
    [Fact] public async Task ResponsesWithoutTurnIdsKeepTheirOriginalModelAndEffort()
    {
        var report=await Read(
            Line("session_meta",new{id="session"},0),
            Line("turn_context",new{model="gpt-6-astra",effort="high",service_tier="fast"},0),
            Line("token_usage_record",new{response_id="first",usage=new{input_tokens=1000,output_tokens=100,total_tokens=1100}},1),
            Line("turn_context",new{model="gpt-5.6-sol",effort="medium"},2),
            Line("token_usage_record",new{response_id="second",usage=new{input_tokens=1000,output_tokens=100,total_tokens=1100}},3));
        var first=report.Rows.Single(row=>row.ResponseId=="first");
        Assert.Equal("gpt-6-astra",first.Model);Assert.Equal("high",first.Effort);Assert.Equal("fast",first.ServiceTier);
        Assert.Equal("gpt-5.6-sol",report.Rows.Single(row=>row.ResponseId=="second").Model);
    }
    [Fact] public void BalanceBounceDoesNotIncreaseTaskOrDailyConsumption()
    {
        var rows=new[]{Row("first",-180),Row("second",-30)};
        var history=new[]{Point(-240,100),Point(-120,90),Point(-90,95),Point(0,80)};
        Assert.Equal(20,TaskQuotaUsage.Calculate(rows,history).ForRows(rows).Points!.Value,8);
        Assert.Equal(20,QuotaObservations.Daily(history)[BeijingUsage.Date(At)].Consumed);
        Assert.Equal(95,history[2].WeeklyRemainingPercent);
    }
    [Fact] public void FullRefillAndChangedResetStartANewConsumptionCycle()
    {
        var rows=new[]{Row("before",-90),Row("after",-10)};
        var history=new[]{Point(-120,10),Point(-60,0),Point(-30,100,At.AddDays(7)),Point(0,95,At.AddDays(7))};
        Assert.Equal(15,TaskQuotaUsage.Calculate(rows,history).ForRows(rows).Points!.Value,8);
    }
    [Fact] public void SubscriptionProjectionUsesIncludedFastWeightAndLeavesPaidCreditsUnchanged()
    {
        var rows=new[]{Row("standard",-30),Row("fast",-20,"gpt-6-sol","fast")};
        var history=new[]{Point(-60,100),Point(0,93)};
        var result=CreditTokenProjection.Estimate(rows,history,new(7,10080,At.AddDays(2)),At);
        Assert.Equal(51150,result["gpt-6.1-sol"].Tokens);Assert.Equal(20460,result["gpt-6-sol"].Tokens);
        Assert.Equal(.15,CreditTokenProjection.Credits(rows[1])!.Value,8);
    }
    [Theory]
    [InlineData("gpt-6.2-astra", 11.28, 483)]
    [InlineData("gpt-6.2-sol", 2.82, 120.75)]
    public void Gpt62PricesRespectLongContextAndUltrafastPromotion(string model,double api,double credits)
    {
        var cutoff=new DateTimeOffset(2027,3,1,8,0,0,TimeSpan.Zero);
        var standard=Row("new",0,model) with {Timestamp=cutoff.AddTicks(-1),Usage=new(400000,100000,100000,100000,0,500000)};
        var fast=standard with {ServiceTier="priority"};
        var promo=standard with {ServiceTier="Ultra-Fast"};
        var regular=promo with {Timestamp=cutoff};
        Assert.Equal(api,(double)ApiEquivalentCost.Calculate([standard]).Usd,8);
        Assert.Equal(api*2,(double)ApiEquivalentCost.Calculate([fast]).Usd,8);
        Assert.Equal(api*3,(double)ApiEquivalentCost.Calculate([promo]).Usd,8);
        Assert.Equal(api*6,(double)ApiEquivalentCost.Calculate([regular]).Usd,8);
        Assert.Equal(credits, CreditTokenProjection.Credits(promo)!.Value,8);
        Assert.Equal(credits*2,CreditTokenProjection.Credits(regular)!.Value,8);
        Assert.Equal(credits*2,CreditTokenProjection.IncludedWeight(promo)!.Value,8);
    }

    [Fact] public void DailyComparisonKeepsHiddenUsageSeparateWithoutFillingTheOfficialGap()
    {
        var report=new TokenUsageReport([Row("visible",-1),Row("hidden",-1,"codex-auto-review")]);
        var result=TokenUsageReconciliation.Compare(report.RecordedRows,3000);
        Assert.Equal(1100,report.Total.TotalTokens);Assert.Equal(1100,result.VisibleTokens);
        Assert.Equal(1100,result.HiddenTokens);Assert.Equal(2200,result.RecordedTokens);Assert.Equal(800,result.Difference);
    }
    [Fact] public void OutputSpeedSubtractsOverlappingToolWaitsOnlyOnce()
    {
        var row=Row("response",0) with {Timestamp=At.AddSeconds(20),Usage=new(1000,0,0,200,50,1200)};
        var session=new CodexWorkSession("session",At,At.AddSeconds(20),"turn")
        {DurationMilliseconds=20000,TimeToFirstTokenMilliseconds=5000,ToolWaits=[new(At.AddSeconds(6),At.AddSeconds(10)),new(At.AddSeconds(8),At.AddSeconds(12))]};
        Assert.Equal(200d/9,RecordedOutputSpeed.Rate(session,[row],At.AddSeconds(30))!.Value,8);
    }
    [Fact] public void IncompleteOutputBreakdownIsNotReportedAsASlowerValidSpeed()
    {
        var rows=new[]{Row("complete",0) with {Timestamp=At.AddSeconds(5)},Row("missing",0) with {Timestamp=At.AddSeconds(8),Usage=new(0,0,0,0,0,1100)}};
        Assert.Null(RecordedOutputSpeed.Rate(new("session",At,At.AddSeconds(10),"turn"),rows,At.AddSeconds(20)));
    }
    [Fact] public void BeijingMidnightUsesAHalfOpenCalendarDay()
    {
        var boundary=new DateTimeOffset(2026,10,23,0,0,0,BeijingUsage.Offset);
        var report=new TokenUsageReport([Row("before",0) with {Timestamp=boundary.AddTicks(-1)},Row("after",0) with {Timestamp=boundary}]);
        Assert.Equal(1100,BeijingUsage.OnDate(report,new(2026,10,22),At).TotalTokens);
        Assert.Equal(1100,BeijingUsage.OnDate(report,new(2026,10,23),At).TotalTokens);
    }
}
