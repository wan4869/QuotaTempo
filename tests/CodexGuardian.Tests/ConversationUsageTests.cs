using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class ConversationUsageTests
{
    [Fact]
    public void SeparatesTurnsIncludesSubtasksAndKeepsLateRecords()
    {
        var at=new DateTimeOffset(2026,9,22,8,0,0,TimeSpan.Zero);
        CodexThreadInfo[] threads=[new("a","任务甲"),new("child","子任务",ParentThreadId:"a",IsSubagent:true),new("b","任务乙"),new("archive","归档",IsArchived:true)];
        CodexWorkSession[] sessions=[new("a",at,at.AddMinutes(1),"turn-a","task_complete"),new("a",at.AddMinutes(2),null,"turn-next"),new("b",at,null,"turn-b"),new("child",at,null),new("archive",at,null)];
        TokenUsageRow Row(string session,string turn,long tokens,int seconds,long cached=0)=>new(at.AddSeconds(seconds),session,"","test","",session+turn+seconds,new(tokens,cached,0,0,0,tokens),turn);
        var report=new TokenUsageReport([Row("a","turn-a",100,20,20),Row("a","turn-a",50,70),Row("child","own-turn",30,40,10),Row("a","turn-next",500,130),Row("b","turn-b",900,40),Row("archive","",9999,50)]);
        var result=ConversationUsage.Calculate(report,sessions,threads,at);
        Assert.Equal(3,result.Count);
        Assert.Equal(180,result.Single(r=>r.Session.TurnId=="turn-a").Tokens);
        Assert.Equal(180,result.Single(r=>r.Session.TurnId=="turn-a").InputTokens);
        Assert.Equal(30,result.Single(r=>r.Session.TurnId=="turn-a").CachedInputTokens);
        Assert.Equal(100d/6,result.Single(r=>r.Session.TurnId=="turn-a").CacheHitPercent!.Value,6);
        Assert.Equal(500,result.Single(r=>r.Session.TurnId=="turn-next").Tokens);
        Assert.Equal(900,result.Single(r=>r.Session.TurnId=="turn-b").Tokens);
        Assert.DoesNotContain(ConversationUsage.Calculate(report,sessions,threads,at.AddMinutes(2)),r=>r.Session.EndedAt is not null);
    }

    [Fact]
    public void MainSpeedAndSpeedModeIgnoreChildrenAndUnrelatedTurns()
    {
        var at=new DateTimeOffset(2026,11,17,0,0,0,TimeSpan.Zero);
        var session=new CodexWorkSession("main",at,null,"turn");
        TokenUsageRow Row(string id,string turn,int seconds,long output,string model,string? tier)=>
            new(at.AddSeconds(seconds),id,"",model,"ultra",id+turn,new(0,0,0,output,0,output),turn){ServiceTier=tier};
        var primary=Row("main","turn",10,200,"gpt-6.2-sol",null);
        var child=Row("child","own-turn",20,1000,"gpt-6.2-astra","ultrafast") with {RootTurnId="turn"};
        var other=Row("main","other-turn",25,3000,"gpt-6.2-astra","fast");
        var usage=Assert.Single(ConversationUsage.Calculate(new([primary,child,other]),[session],
            [new("main","主会话"),new("child","子任务",ParentThreadId:"main",IsSubagent:true)],at));
        Assert.Equal(1200,usage.Tokens);
        Assert.Equal("gpt-6.2-sol",usage.Model);
        Assert.Null(usage.SpeedMode);
        Assert.Equal(20,RecordedOutputSpeed.Rate(session,[primary,child,other],at.AddSeconds(30)));
        Assert.Null(RecordedOutputSpeed.Rate(session,[child,other],at.AddSeconds(30)));
        Assert.Equal("ultrafast",(usage with {Rows=[primary with {ServiceTier="Ultra Fast"},child]}).SpeedMode);
    }

    [Fact]
    public async Task ReaderResolvesExplicitServiceTierWithoutTreatingUltraEffortAsSpeed()
    {
        var home=Path.Combine(TestPaths.Root,"conversation-usage",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home,"sessions"));
        var at=new DateTimeOffset(2026,11,17,0,0,0,TimeSpan.Zero);
        string Line(string type,object payload,int seconds)=>JsonSerializer.Serialize(new{type,timestamp=at.AddSeconds(seconds),payload})+Environment.NewLine;
        var usage=new{input_tokens=80,output_tokens=20,total_tokens=100};
        await File.WriteAllTextAsync(Path.Combine(home,"sessions","speed.jsonl"),
            Line("session_meta",new{id="task"},0)+
            Line("turn_context",new{turn_id="normal",model="gpt-6.2-sol",effort="ultra"},1)+
            Line("turn_context",new{turn_id="fast",model="gpt-6.2-sol",service_tier="priority"},2)+
            Line("token_usage_record",new{turn_id="normal",response_id="normal",usage},3)+
            Line("token_usage_record",new{turn_id="fast",response_id="fast",usage},4)+
            Line("token_usage_record",new{turn_id="fast",response_id="returned",usage},5)+
            Line("response.completed",new{response=new{id="returned",model="gpt-6.2-sol",service_tier="ultra_fast"}},6));
        var report=await new CodexTokenUsageReader(home).ReadAsync(at);
        var byId=report.Rows.ToDictionary(row=>row.ResponseId);
        Assert.Equal("ultra",byId["normal"].Effort);
        Assert.Null(byId["normal"].ServiceTier);
        Assert.Equal("normal",byId["normal"].RootTurnId);
        Assert.Equal("fast",byId["fast"].ServiceTier);
        Assert.Equal("ultrafast",byId["returned"].ServiceTier);
    }

    [Fact]
    public async Task ReaderPreservesTurnIdentityAndStoppedOutcomeAcrossRefreshes()
    {
        var home=Path.Combine(TestPaths.Root,"conversation-usage",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home,"sessions"));var file=Path.Combine(home,"sessions","turn.jsonl");
        var at=DateTimeOffset.UtcNow;
        string Line(string type,object payload,int seconds)=>JsonSerializer.Serialize(new{type,timestamp=at.AddSeconds(seconds),payload})+Environment.NewLine;
        await File.WriteAllTextAsync(file,Line("session_meta",new{id="task"},0)+Line("event_msg",new{type="task_started",turn_id="turn"},0)+
            Line("token_usage_record",new{turn_id="turn",response_id="response",usage=new{input_tokens=80,output_tokens=20,total_tokens=100}},1));
        var reader=new CodexTokenUsageReader(home);var report=await reader.ReadAsync(at.AddSeconds(-1));
        Assert.Null(Assert.Single(reader.WorkSessions).EndedAt);
        Assert.Equal("turn",Assert.Single(report.Rows).TurnId);
        await File.AppendAllTextAsync(file,Line("event_msg",new{type="turn_aborted"},2));
        report=await reader.ReadAsync(at.AddSeconds(-1));
        var ended=Assert.Single(reader.WorkSessions);
        Assert.Equal("turn",ended.TurnId);Assert.Equal("turn_aborted",ended.Outcome);Assert.NotNull(ended.EndedAt);
        var usage=Assert.Single(ConversationUsage.Calculate(report,reader.WorkSessions,[new("task","真实任务名")],at));
        Assert.Equal(100,usage.Tokens);Assert.True(usage.HasRecords);
    }
}
