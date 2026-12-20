using CodexGuardian.Core;
using CodexGuardian.Providers;
using System.Text.Json;

namespace CodexGuardian.Tests;

public class ContextAndUsageFeatureTests
{
    [Fact]
    public void AutoReviewIsExcludedFromBothTokenAndValueTotals()
    {
        var now=DateTimeOffset.UtcNow;
        TokenUsageRow Row(string model)=>new(now,"s","task",model,"high",model,new(10000,9000,0,1000,0,11000));
        var rows=new[]{Row("gpt-6.1-sol"),Row("codex-auto-review")};
        var report=new TokenUsageReport(rows);
        Assert.Single(report.Rows);Assert.Equal(11000,report.Total.TotalTokens);
        var value=ApiEquivalentCost.Calculate(rows);Assert.Equal(0,value.UnpricedTokens);Assert.Equal(.0129m,value.Usd);
    }

    [Fact]
    public void ContextAndEffortSharesArePerModelAndIncludeRootLatestRequest()
    {
        var now=DateTimeOffset.UtcNow;
        var rows=new[]{new TokenUsageRow(now,"root","task","gpt-6.1-sol","high","1",new(90,50,0,10,0,100)){InputContextTokens=90,ModelContextWindow=1000},
            new TokenUsageRow(now.AddMinutes(-1),"root","task","gpt-6.1-sol","medium","2",new(270,200,0,30,0,300)),
            new TokenUsageRow(now.AddSeconds(1),"child","task","gpt-6-luna","low","3",new(45,0,0,5,0,50))};
        var result=TaskContextUsage.Calculate(rows,"root");
        Assert.Equal(405,result.AccumulatedInput);Assert.Equal(90,result.LatestInput);Assert.Equal(1000,result.ContextWindow);
        var high=result.Efforts.Single(x=>x.Model=="gpt-6.1-sol"&&x.Effort=="high");Assert.Equal(25,high.TokenShare);Assert.Equal(50,high.CallShare);
    }

    [Fact]
    public async Task ReaderRecoversQuotaContextAndExactLegacyUsageDetails()
    {
        var home=Path.Combine(TestPaths.Root,"context-reader-"+Guid.NewGuid().ToString("N"));var dir=Path.Combine(home,"sessions");Directory.CreateDirectory(dir);
        var now=DateTimeOffset.UtcNow.AddMinutes(-3);var reset=now.AddDays(7);
        object Usage(long input,long cached,long output,long total)=>new {input_tokens=input,cached_input_tokens=cached,output_tokens=output,total_tokens=total};
        var lines=new[]{JsonSerializer.Serialize(new {timestamp=now,type="session_meta",payload=new {id="root",cwd=home}}),
            JsonSerializer.Serialize(new {timestamp=now,type="turn_context",payload=new {turn_id="t",model="gpt-6.1-sol",effort="high"}}),
            JsonSerializer.Serialize(new {timestamp=now.AddSeconds(1),type="event_msg",payload=new {type="token_count",info=new {total_token_usage=Usage(10000,9000,1000,11000),last_token_usage=Usage(10000,9000,1000,11000),model_context_window=128000},rate_limits=new {limit_id="codex",primary=new {used_percent=20,window_minutes=10080,resets_at=reset.ToUnixTimeSeconds()}}}}),
            JsonSerializer.Serialize(new {timestamp=now.AddSeconds(2),type="token_usage_record",payload=new {response_id="r",turn_id="t",model="gpt-6.1-sol",usage=Usage(0,0,0,11000)}})};
        await File.WriteAllLinesAsync(Path.Combine(dir,"rollout-fixture.jsonl"),lines);
        var reader=new CodexTokenUsageReader(home);var report=await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Single(report.Rows);Assert.Equal(10000,report.Rows[0].Usage.InputTokens);Assert.Equal(128000,report.Rows[0].ModelContextWindow);
        Assert.True(ApiEquivalentCost.Calculate(report.Rows).Complete);Assert.Single(reader.QuotaSnapshots);Assert.Equal(80,reader.QuotaSnapshots[0].Weekly!.RemainingPercent);
    }

    [Fact]
    public void LateHigherQuotaSamplesDoNotDoubleCountConsumption()
    {
        var now=DateTimeOffset.UtcNow.Date;var at=new DateTimeOffset(now,TimeSpan.Zero);var reset=at.AddDays(6);
        var values=new[]{70,68,69,67};var history=values.Select((v,i)=>new QuotaHistoryEntry(at.AddMinutes(i*5),null,v,null,reset,"fixture")).ToArray();
        Assert.Equal(3,QuotaObservations.Daily(history)[BeijingUsage.Date(at)].Consumed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CurrentContextIsPerWindowAndInvalidatedAfterCompaction(bool newReading)
    {
        var home=Path.Combine(TestPaths.Root,"window-context-"+Guid.NewGuid().ToString("N"));var dir=Path.Combine(home,"sessions");Directory.CreateDirectory(dir);
        var now=DateTimeOffset.UtcNow.AddMinutes(-2);
        object Usage(int total)=>new {input_tokens=total-2,output_tokens=2,total_tokens=total};
        var lines=new List<string>{JsonSerializer.Serialize(new {timestamp=now,type="session_meta",payload=new {id="root",cwd=home}}),
            JsonSerializer.Serialize(new {timestamp=now,type="turn_context",payload=new {turn_id="t",model="gpt-6.1-sol",model_auto_compact_token_limit=940}}),
            JsonSerializer.Serialize(new {timestamp=now.AddSeconds(1),type="event_msg",payload=new {type="token_count",info=new {total_token_usage=Usage(5000),last_token_usage=Usage(92),model_context_window=1000}}}),
            JsonSerializer.Serialize(new {timestamp=now.AddSeconds(2),type="compacted",payload=new {}})};
        if(newReading)lines.Add(JsonSerializer.Serialize(new {timestamp=now.AddSeconds(3),type="event_msg",payload=new {type="token_count",info=new {total_token_usage=Usage(5012),last_token_usage=Usage(12),model_context_window=1000}}}));
        await File.WriteAllLinesAsync(Path.Combine(dir,"rollout-window.jsonl"),lines);
        var reader=new CodexTokenUsageReader(home);await reader.ReadAsync(DateTimeOffset.MinValue);
        var context=reader.ContextStates["root"];Assert.Equal(newReading ? 12L : (long?)null,context.UsedTokens);Assert.Equal(1,context.CompactionCount);
        Assert.Equal(1000,context.WindowTokens);Assert.Equal(940,CodexContextPolicy.Read(context).ApplicableLimit);
    }
}
