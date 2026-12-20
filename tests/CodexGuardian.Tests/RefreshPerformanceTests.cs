using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class RefreshPerformanceTests
{
    [Fact]
    public async Task GrowthWithOldWriteTimeReusesCheckpointAndDetectsReplacement()
    {
        var home = Path.Combine(TestPaths.Root,"growing",Guid.NewGuid().ToString("N"));
        var folder = Directory.CreateDirectory(Path.Combine(home,"sessions"));
        var path = Path.Combine(folder.FullName,"sample.jsonl");
        var now = DateTimeOffset.UtcNow;
        var oldStamp = now.UtcDateTime.AddHours(-3);
        var reader = new CodexTokenUsageReader(home);
        await File.WriteAllTextAsync(path,Row("a",now,10));
        File.SetLastWriteTimeUtc(path,oldStamp);
        await reader.ReadAsync(DateTimeOffset.MinValue);
        await File.AppendAllTextAsync(path,Row("b",now,20));
        File.SetLastWriteTimeUtc(path,oldStamp);
        var active = await reader.ReadAsync(DateTimeOffset.MinValue);
        await File.AppendAllTextAsync(path,Row("c",now,30));
        File.SetLastWriteTimeUtc(path,oldStamp);
        var grown = await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal(60,grown.Total.TotalTokens);
        Assert.Same(active.Rows[0],grown.Rows[0]);
        await File.WriteAllTextAsync(path,Row("replacement",now,42)+new string(' ',1024)+"\n");
        File.SetLastWriteTimeUtc(path,oldStamp);
        Assert.Equal("replacement",Assert.Single((await reader.ReadAsync(DateTimeOffset.MinValue)).Rows).ResponseId);
    }

    [Fact]
    public async Task ActivityOnlyUpdateKeepsReportButPublishesCurrentSessionStatus()
    {
        var home = Path.Combine(TestPaths.Root,"activity",Guid.NewGuid().ToString("N"));
        var folder = Directory.CreateDirectory(Path.Combine(home,"sessions"));
        var path = Path.Combine(folder.FullName,"sample.jsonl");
        var now=DateTimeOffset.UtcNow;
        var reader=new CodexTokenUsageReader(home);
        await File.WriteAllTextAsync(path,Row("a",now,10));
        var before = await reader.ReadAsync(DateTimeOffset.MinValue);
        var quotas = reader.QuotaSnapshots;
        Assert.Empty(reader.RunningSessions);
        await File.AppendAllTextAsync(path,JsonSerializer.Serialize(new { type="event_msg", timestamp=now, payload=new { type="task_started",turn_id="new" } })+"\n");
        Assert.Same(before,await reader.ReadAsync(DateTimeOffset.MinValue));
        Assert.Same(quotas,reader.QuotaSnapshots);
        Assert.Single(reader.RunningSessions);
        Assert.Single(reader.WorkSessions);
    }

    [Fact]
    public async Task CacheHandlesAppendRewriteRangesAndConcurrentRequests()
    {
        var home=Path.Combine(TestPaths.Root,"cache32",Guid.NewGuid().ToString("N"));
        var folder=Path.Combine(home,"sessions");Directory.CreateDirectory(folder);var file=Path.Combine(folder,"fixture.jsonl");
        var now=DateTimeOffset.UtcNow;await File.WriteAllTextAsync(file,Row("a",now.AddDays(-10),100)+Row("b",now,200));
        var reader=new CodexTokenUsageReader(home);
        Assert.Equal(200,(await reader.ReadAsync(now.AddDays(-7))).Rows.Sum(r=>r.Usage.TotalTokens));
        Assert.Equal(200,(await reader.ReadAsync(now.AddDays(-7))).Rows.Sum(r=>r.Usage.TotalTokens));
        Assert.Equal(300,(await reader.ReadAsync(DateTimeOffset.MinValue)).Rows.Sum(r=>r.Usage.TotalTokens));
        await File.AppendAllTextAsync(file,Row("c",now,300));
        Assert.Equal(600,(await reader.ReadAsync(DateTimeOffset.MinValue)).Rows.Sum(r=>r.Usage.TotalTokens));
        var reads=await Task.WhenAll(reader.ReadAsync(now.AddDays(-1)),reader.ReadAsync(DateTimeOffset.MinValue));
        Assert.Equal(500,reads[0].Rows.Sum(r=>r.Usage.TotalTokens));Assert.Equal(600,reads[1].Rows.Sum(r=>r.Usage.TotalTokens));
        await File.WriteAllTextAsync(file,Row("d",now,400));
        Assert.Equal(400,(await reader.ReadAsync(DateTimeOffset.MinValue)).Rows.Sum(r=>r.Usage.TotalTokens));
        File.Move(file,Path.Combine(folder,"renamed.jsonl"));
        Assert.Single((await reader.ReadAsync(DateTimeOffset.MinValue)).Rows);
    }
    [Fact]
    public async Task MalformedUsageDoesNotAbortTheValidRows()
    {
        var home=Path.Combine(TestPaths.Root,"cache32",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(home,"sessions"));
        var now=DateTimeOffset.UtcNow;
        await File.WriteAllTextAsync(Path.Combine(home,"sessions","mixed.jsonl"),"{\"type\":\"token_usage_record\",\"timestamp\":\"2026-09-14T00:00:00Z\",\"payload\":{\"usage\":{\"total_tokens\":\"invalid\"}}}\n"+Row("a",now,250));
        Assert.Equal(250,(await new CodexTokenUsageReader(home).ReadAsync(DateTimeOffset.MinValue)).Rows.Sum(r=>r.Usage.TotalTokens));
    }
    [Fact]
    public async Task ReadersShareCacheButKeepTheirReportAndStatusIndependent()
    {
        var home=Path.Combine(TestPaths.Root,"shared-cache",Guid.NewGuid().ToString("N"));
        var folder=Path.Combine(home,"sessions");Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"sample.jsonl");var now=DateTimeOffset.UtcNow;
        await File.WriteAllTextAsync(file,Row("a",now.AddDays(-10),100)+Row("b",now,200));
        var recent=new CodexTokenUsageReader(home);var all=new CodexTokenUsageReader(home);
        var report=await recent.ReadAsync(now.AddDays(-7));
        var running=recent.RunningSessions;var sessions=recent.WorkSessions;var contexts=recent.ContextStates;var quotas=recent.QuotaSnapshots;
        Assert.Same(report,await recent.ReadAsync(now.AddDays(-7)));
        Assert.Same(running,recent.RunningSessions);Assert.Same(sessions,recent.WorkSessions);
        Assert.Same(contexts,recent.ContextStates);Assert.Same(quotas,recent.QuotaSnapshots);
        Assert.Equal(300,(await all.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        Assert.Equal(200,(await recent.ReadAsync(now.AddDays(-7))).Total.TotalTokens);
        await File.AppendAllTextAsync(file,Row("c",now,300));
        Assert.Equal(600,(await all.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        Assert.Equal(500,(await recent.ReadAsync(now.AddDays(-7))).Total.TotalTokens);
        File.Delete(file);
        Assert.Empty((await recent.ReadAsync(now.AddDays(-7))).Rows);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NarrowRefreshPreservesSharedCacheCoverageAfterFileChanges(bool rewrite)
    {
        var home=Path.Combine(TestPaths.Root,"cache-coverage",Guid.NewGuid().ToString("N"));
        var folder=Path.Combine(home,"sessions");Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"sample.jsonl");var now=DateTimeOffset.UtcNow;var since=now.AddDays(-7);
        await File.WriteAllTextAsync(file,Row("old",now.AddDays(-10),100)+Row("current",now,200));
        var all=new CodexTokenUsageReader(home);var recent=new CodexTokenUsageReader(home);
        Assert.Equal(300,(await all.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        if(rewrite)await File.WriteAllTextAsync(file,Row("old",now.AddDays(-10),150)+Row("changed",now,250)+Row("new",now,300));
        else await File.AppendAllTextAsync(file,Row("new",now,300));
        var recentReport=await recent.ReadAsync(since);
        var allReport=await all.ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal(rewrite ? 550 : 500,recentReport.Total.TotalTokens);
        Assert.Equal(rewrite ? 700 : 600,allReport.Total.TotalTokens);
        Assert.All(recentReport.Rows,row=>Assert.Same(row,allReport.Rows.Single(candidate=>candidate.ResponseId==row.ResponseId)));
        Assert.Same(recentReport,await recent.ReadAsync(since));
    }
    [Fact]
    public void ReportReusesNormalizedRowsAndClonesOnlyChangedModelNames()
    {
        var at=DateTimeOffset.UtcNow;
        var unchanged=new TokenUsageRow(at,"session","task","gpt-6.1-sol","high","normalized",new(100,0,0,0,0,100));
        var alias=unchanged with {ResponseId="alias",Model="GPT-6.1-SOL-2026-08-21"};
        var hidden=unchanged with {ResponseId="hidden",Model="codex-auto-review"};
        var report=new TokenUsageReport([unchanged,alias,hidden]);
        Assert.Equal(2,report.Rows.Count);Assert.Equal(200,report.Total.TotalTokens);
        Assert.Same(unchanged,report.Rows.Single(row=>row.ResponseId=="normalized"));
        var normalized=report.Rows.Single(row=>row.ResponseId=="alias");
        Assert.NotSame(alias,normalized);Assert.Equal(alias with {Model="gpt-6.1-sol"},normalized);
        Assert.Equal("GPT-6.1-SOL-2026-08-21",alias.Model);
    }
    [Theory]
    [InlineData(10)]
    [InlineData(40000)]
    public async Task LargeBodiesKeepToolTimingContextAndReturnedModel(int bodyLength)
    {
        var home=Path.Combine(TestPaths.Root,"metadata",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(home,"sessions"));
        var at=new DateTimeOffset(2026,10,10,0,0,0,TimeSpan.Zero);var body=new string('x',bodyLength);
        string Line(string type,object payload,int second)=>JsonSerializer.Serialize(new{timestamp=at.AddSeconds(second),type,payload})+Environment.NewLine;
        var log=Line("session_meta",new{id="session",cwd="fixture"},0)
            +Line("turn_context",new{turn_id="turn",model="gpt-6.1-sol",reasoning_effort="high"},0)
            +Line("event_msg",new{type="task_started",turn_id="turn"},0)
            +Line("response_item",new{type="custom_tool_call",id="call-item",call_id="call",input=body},1)
            +Line("response_item",new{type="custom_tool_call_output",id="output-item",call_id="call",output=body},6)
            +Line("event_msg",new{type="item_completed",item=body},7)
            +Line("response_item",new{type="message",role="assistant",content=body},8)
            +Line("compacted",new{message=body},9)
            +Line("event_msg",new{type="response.completed",response=new{@object="response",id="response",model="gpt-6-sol",output=body}},10)
            +Line("token_usage_record",new{turn_id="turn",response_id="response",usage=new{input_tokens=100,output_tokens=200,total_tokens=300}},10)
            +Line("event_msg",new{type="task_complete",turn_id="turn",duration_ms=11000},11);
        await File.WriteAllTextAsync(Path.Combine(home,"sessions","sample.jsonl"),log);
        var reader=new CodexTokenUsageReader(home);var report=await reader.ReadAsync(at.AddSeconds(-1));
        Assert.Equal(300,report.Total.TotalTokens);Assert.Equal("gpt-6-sol",Assert.Single(report.Rows).ReturnedModel);
        var session=Assert.Single(reader.WorkSessions);Assert.Equal(5,session.ToolWaitSeconds(at,at.AddSeconds(11)));
        Assert.Equal(11000,session.DurationMilliseconds);Assert.Equal(1,reader.ContextStates["session"].CompactionCount);
        Assert.Empty(reader.RunningSessions);
    }
    [Theory]
    [InlineData(32767)]
    [InlineData(32768)]
    [InlineData(32769)]
    public async Task BoundedReaderKeepsSmallLinesAndShortensLargeBodies(int length)
    {
        const string prefix="{\"timestamp\":\"2026-10-10T00:00:00Z\",\"type\":\"response_item\",\"payload\":{\"type\":\"custom_tool_call_output\",\"call_id\":\"call\",\"output\":\"";
        var line=prefix+new string('x',length-prefix.Length-3)+"\"}}";
        using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(line));
        using var reader=new TokenUsageJsonlReader(stream);
        var result=await reader.ReadLineAsync(default);
        if(length<=32768)Assert.Equal(line,result);
        else
        {
            Assert.True(result!.Length<256);
            using var document=JsonDocument.Parse(result);
            Assert.Equal("call",document.RootElement.GetProperty("payload").GetProperty("call_id").GetString());
        }
    }
    [Fact]
    public async Task BoundedReaderHandlesBomUtf8EscapesCrLfAndFinalLine()
    {
        const string prefix="{\"timestamp\":\"2026-10-10T00:00:00Z\",\"type\":\"response_item\",\"payload\":{\"type\":\"custom_tool_call_output\",\"call_id\":\"call\",\"output\":\"";
        const string small="{\"type\":\"other\",\"payload\":{}}";
        var first="\uFEFF"+small+"\r\n";
        var large=prefix+new string('x',65535-System.Text.Encoding.UTF8.GetByteCount(first)-prefix.Length)+"\\u4e2d中文🙂\\\"tail\"}}";
        var final="{\"timestamp\":\"2026-10-10T00:00:01Z\",\"type\":\"compacted\",\"payload\":{\"message\":\""+new string('y',70000)+"\"}}";
        using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(first+large+"\r\n"+final));
        using var reader=new TokenUsageJsonlReader(stream);
        Assert.Equal(small,await reader.ReadLineAsync(default));
        var output=await reader.ReadLineAsync(default);Assert.True(output!.Length<256);
        using var outputDocument=JsonDocument.Parse(output);
        Assert.Equal("custom_tool_call_output",outputDocument.RootElement.GetProperty("payload").GetProperty("type").GetString());
        var compacted=await reader.ReadLineAsync(default);Assert.True(compacted!.Length<256);
        using var compactedDocument=JsonDocument.Parse(compacted);
        Assert.Equal("compacted",compactedDocument.RootElement.GetProperty("type").GetString());
        Assert.Null(await reader.ReadLineAsync(default));
    }
    [Theory]
    [InlineData("")]
    [InlineData("\"}")]
    [InlineData("\\q\"}}")]
    [InlineData("\\u12xz\"}}")]
    [InlineData("\",}}")]
    [InlineData("\"}}{}")]
    public async Task BoundedReaderDoesNotRepairInvalidLargeJson(string ending)
    {
        var line="{\"timestamp\":\"2026-10-10T00:00:00Z\",\"type\":\"compacted\",\"payload\":{\"message\":\""+new string('x',70000)+ending;
        using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(line));
        using var reader=new TokenUsageJsonlReader(stream);
        Assert.Equal(string.Empty,await reader.ReadLineAsync(default));
    }
    [Theory]
    [InlineData("rate_limits","{}")]
    [InlineData("response","{}")]
    [InlineData("rate_lim\\u0069ts","{}")]
    [InlineData("call_id","\"second\"")]
    [InlineData("object","\"response\"")]
    public async Task LateMetadataAcrossBlockBoundariesUsesOriginalLineAndKeepsNextLine(string property,string value)
    {
        const string prefix="{\"timestamp\":\"2026-10-10T00:00:00Z\",\"type\":\"response_item\",\"payload\":{\"type\":\"custom_tool_call_output\",\"call_id\":\"call\",\"output\":\"";
        var line=prefix+new string('x',65532-prefix.Length-2)+"\",\""+property+"\":"+value+"}}";
        const string next="{\"type\":\"other\",\"payload\":{}}";
        using var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(line+"\n"+next));
        using var reader=new TokenUsageJsonlReader(stream);
        Assert.Equal(line,await reader.ReadLineAsync(default));
        Assert.Equal(next,await reader.ReadLineAsync(default));
        Assert.Null(await reader.ReadLineAsync(default));
    }
    [Fact]
    public async Task IncompleteLargeCompactionOnlyAppliesAfterAppend()
    {
        var home=Path.Combine(TestPaths.Root,"partial-large-line",Guid.NewGuid().ToString("N"));
        var folder=Path.Combine(home,"sessions");Directory.CreateDirectory(folder);var file=Path.Combine(folder,"sample.jsonl");
        var at=new DateTimeOffset(2026,10,10,0,0,0,TimeSpan.Zero);
        var initial=JsonSerializer.Serialize(new {timestamp=at,type="session_meta",payload=new {id="session"}})+"\n"
            +"{\"timestamp\":\"2026-10-10T00:00:01Z\",\"type\":\"compacted\",\"payload\":{\"message\":\""+new string('x',70000);
        await File.WriteAllTextAsync(file,initial);
        var reader=new CodexTokenUsageReader(home);await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Empty(reader.ContextStates);
        await File.AppendAllTextAsync(file,"\"}}\n");
        await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal(1,reader.ContextStates["session"].CompactionCount);
    }

    [Fact]
    public async Task AppendedOutputKeepsTurnModelTimingAndExactTokenTotal()
    {
        var home = Path.Combine(TestPaths.Root, "append-timing", Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(home, "sessions");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "live.jsonl");
        var now = DateTimeOffset.UtcNow;
        string Line(string type, object payload, int seconds) =>
            JsonSerializer.Serialize(new {timestamp=now.AddSeconds(seconds), type, payload}) + "\n";

        await File.WriteAllTextAsync(file,
            Line("session_meta", new {id="session"}, 0) +
            Line("event_msg", new {type="task_started", turn_id="turn"}, 0) +
            Line("turn_context", new {turn_id="turn", model="gpt-6.1-sol", effort="high"}, 0) +
            Line("response_item", new {type="function_call", call_id="tool"}, 1) +
            Line("token_usage_record", new {response_id="response", turn_id="turn",
                usage=new {input_tokens=100, output_tokens=50, total_tokens=150}}, 2));
        var reader = new CodexTokenUsageReader(home);
        var original = await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal("gpt-6.1-sol", Assert.Single(original.Rows).Model);
        Assert.Null(Assert.Single(reader.WorkSessions).EndedAt);

        var completion = Line("response.completed", new {response=new {id="response", model="gpt-6-luna"}}, 7);
        await File.AppendAllTextAsync(file, completion[..(completion.Length / 2)]);
        Assert.Equal(150, (await reader.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        await File.AppendAllTextAsync(file, completion[(completion.Length / 2)..] +
            Line("response_item", new {type="function_call_output", call_id="tool"}, 8) +
            Line("event_msg", new {type="task_complete", duration_ms=9000}, 9));

        var revised = Assert.Single((await reader.ReadAsync(DateTimeOffset.MinValue)).Rows);
        Assert.Equal("gpt-6-luna", revised.Model);
        Assert.Equal("gpt-6.1-sol", revised.RequestedModel);
        Assert.Equal(150, revised.Usage.TotalTokens);
        var finished = Assert.Single(reader.WorkSessions);
        Assert.Equal(now.AddSeconds(9), finished.EndedAt);
        Assert.Equal(9000, finished.DurationMilliseconds);
        Assert.Single(finished.ToolWaits);
    }
    [Fact]
    public void CurrentCycleExcludesPriorResetAndKeepsKnownEndpoints()
    {
        var now=DateTimeOffset.UtcNow;var reset=now.AddDays(4);var target=new QuotaTarget("codex","Codex",new(20,10080,reset),now);
        QuotaHistoryEntry[] history=[new(now.AddDays(-1),null,10,null,reset.AddDays(-2),"old"),new(now.AddHours(-2),null,95,null,reset,"current"),new(now,null,80,null,reset,"current")];
        var series=QuotaObservations.Calculate(history,target,reset.AddDays(-7),now);
        Assert.Equal(2,series.Points.Count);Assert.Equal(15,series.Consumed);Assert.True(series.IsLowerBound);Assert.NotEmpty(series.Gaps);
        Assert.All(series.Points,p=>Assert.Equal(reset,p.Reset));
    }
    private static string Row(string id,DateTimeOffset at,long count)=>JsonSerializer.Serialize(new {type="token_usage_record",timestamp=at,payload=new {response_id=id,usage=new {input_tokens=count,output_tokens=0,total_tokens=count}}})+Environment.NewLine;
}
