using System.Text;
using System.Text.Json;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class TokenUsageReaderRetentionTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static string Line(string type, object payload, int seconds = 0) =>
        JsonSerializer.Serialize(new { timestamp = At.AddSeconds(seconds), type, payload }) + "\r\n";
    private static string Limit(int used, int seconds = 0) =>
        Line("event_msg", new { type = "token_count", rate_limits = new
        {
            primary = new { used_percent = used, window_minutes = 300, resets_at = At.AddHours(5).ToUnixTimeSeconds() }
        } }, seconds);
    private static string Row(string id) => Line("token_usage_record", new
    {
        response_id = id, turn_id = "turn", usage = new { input_tokens = 35, output_tokens = 7, total_tokens = 42 }
    });

    [Fact]
    public async Task ReleasingOneReaderPreservesOtherReadersAndLateModelRevisions()
    {
        var home = Path.Combine(TestPaths.Root, "release-reader", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName, "test.jsonl");
        await File.WriteAllTextAsync(path,
            Line("session_meta", new { id = "fixture" }) +
            Line("event_msg", new { type = "task_started", turn_id = "turn" }) +
            Line("turn_context", new { turn_id = "turn", model = "gpt-6.3-astra", service_tier = "priority" }) +
            Row("one") + Limit(10, 2) + Limit(20) + Limit(30));
        var all = new CodexTokenUsageReader(home);
        var tray = new CodexTokenUsageReader(home, includeQuotaSnapshots: false);
        var initial = await all.ReadAsync(DateTimeOffset.MinValue);
        var lightweight = await tray.ReadAsync(DateTimeOffset.MinValue);
        Assert.Same(Assert.Single(initial.Rows), Assert.Single(lightweight.Rows));
        Assert.Equal("fast", initial.Rows[0].ServiceTier);
        Assert.Empty(tray.QuotaSnapshots);
        Assert.Collection(all.QuotaSnapshots,
            first => Assert.Equal(20, first.FiveHour!.UsedPercent),
            second => Assert.Equal(10, second.FiveHour!.UsedPercent));
        await all.ReleaseCachedDataAsync();
        Assert.Empty(all.QuotaSnapshots);
        Assert.Empty(all.RunningSessions);
        Assert.Empty(all.WorkSessions);
        Assert.Null(all.LatestModelSelection);
        Assert.Single(tray.RunningSessions);
        await File.AppendAllTextAsync(path, Line("event_msg", new { type = "item_completed" }, 3));
        Assert.Same(lightweight, await tray.ReadAsync(DateTimeOffset.MinValue));
        Assert.Equal(At.AddSeconds(3), tray.RunningSessions["fixture"]);
        await File.AppendAllTextAsync(path, Line("response.completed",
            new { response = new { id = "one", model = "gpt-6.2-sol", service_tier = "ultra_fast" } }, 4));
        var revised = Assert.Single((await tray.ReadAsync(DateTimeOffset.MinValue)).Rows);
        Assert.Equal("gpt-6.3-astra", revised.RequestedModel);
        Assert.Equal("gpt-6.2-sol", revised.ReturnedModel);
        Assert.Equal("ultrafast", revised.ServiceTier);
        Assert.Equal(42, (await all.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        Assert.Equal(2, all.QuotaSnapshots.Count);
    }

    [Fact]
    public async Task NamedReportSharesRecordsAndExportsTheDisplayName()
    {
        var row=new CodexGuardian.Core.TokenUsageRow(At,"id","raw","gpt-6.3-astra","high","resp",new(10,0,0,2,0,12));
        var raw=new CodexGuardian.Core.TokenUsageReport([row]);
        var named=raw.WithDisplayNames(new Dictionary<string,string>{{"id","QuotaTempo 测试"}});
        Assert.Same(raw.RecordedRows,named.RecordedRows);
        Assert.Same(raw.Rows,named.Rows);
        Assert.Equal("raw",raw.LabelFor(row));
        Assert.Equal("QuotaTempo 测试",Assert.Single(named.Tasks).Name);
        Assert.Equal("QuotaTempo 测试",Assert.Single(named.Sessions).TaskLabel);
        Assert.Equal("QuotaTempo 测试",Assert.Single(CodexGuardian.Core.TaskCallHistory.Turns(named.Rows,named.LabelFor)).TaskLabel);
        var csv=Path.Combine(TestPaths.Root,Guid.NewGuid().ToString("N")+".csv");
        await CodexGuardian.Storage.TokenUsageCsvExporter.ExportNamedAsync(csv,named.Rows,named.LabelFor);
        Assert.Contains("QuotaTempo 测试",await File.ReadAllTextAsync(csv));
    }

    [Fact]
    public async Task WidgetKeepsOvernightTurnAndSiblingUsageWithoutRetainingClosedHistory()
    {
        var home=Path.Combine(TestPaths.Root,"monitor-projection",Guid.NewGuid().ToString("N"));
        var folder=Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName;
        var midnight=CodexGuardian.Core.ForecastingV2.BeijingClock.Midnight(DateTimeOffset.UtcNow);
        var start=midnight.AddHours(-1);
        string Record(DateTimeOffset timestamp,string type,object payload)=>JsonSerializer.Serialize(new{timestamp,type,payload})+"\n";
        string Call(DateTimeOffset at,string id)=>Record(at,"token_usage_record",new{response_id=id,turn_id="a",usage=new{input_tokens=10,output_tokens=2,total_tokens=12}});
        var main=Path.Combine(folder,"main.jsonl");
        await File.WriteAllTextAsync(main,Record(start.AddDays(-1),"session_meta",new{id="main",model="gpt-6.3-astra"})+
            Call(start.AddDays(-1),"old")+Record(start,"event_msg",new{type="task_started",turn_id="a"})+Call(start.AddMinutes(1),"open"));
        await File.WriteAllTextAsync(Path.Combine(folder,"child.jsonl"),Record(start,"session_meta",new{id="child"})+Call(start.AddMinutes(3),"child"));
        var widget=new CodexTokenUsageReader(home,false,midnight);
        var full=new CodexTokenUsageReader(home);
        var since=midnight.AddDays(-7);
        var first=await widget.ReadAsync(since);
        Assert.Equal(24,first.Total.TotalTokens);
        Assert.Single(widget.WorkSessions);
        Assert.Equal(36,(await full.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        await File.AppendAllTextAsync(main,Call(midnight.AddMinutes(1),"fresh")+Record(midnight.AddMinutes(2),"event_msg",new{type="task_complete"}));
        Assert.Equal(36,(await widget.ReadAsync(since)).Total.TotalTokens);
        Assert.NotNull(Assert.Single(widget.WorkSessions).EndedAt);
        Assert.Equal(48,(await full.ReadAsync(DateTimeOffset.MinValue)).Total.TotalTokens);
        await widget.ReleaseCachedDataAsync();
        Assert.Equal(36,(await widget.ReadAsync(since)).Total.TotalTokens);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(32)]
    public async Task LargeLogResumesOpenTurnAndRejectsChangedPrefix(int sizeMiB)
    {
        var home=Path.Combine(TestPaths.Root,"persistent-log",Guid.NewGuid().ToString("N"));
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName,"large.jsonl");
        var cache=Path.Combine(home,"cache");
        var moved=Path.Combine(home,"cache2");
        var third=Path.Combine(home,"cache3");
        try
        {
            await File.WriteAllTextAsync(path,Line("session_meta",new{id="fixture",cwd="测试"})+
                Line("event_msg",new{type="task_started",turn_id="turn"})+
                Line("turn_context",new{turn_id="turn",model="gpt-6.3-astra",service_tier="priority"})+
                Row("a")+Limit(28)+Line("response_item",new{type="function_call",call_id="pending"},1));
            var padding=Line("response_item",new{type="message",text=new string('x',1024*1024)});
            await using(var writer=File.AppendText(path))
                for(int i=0;i<sizeMiB;i++)await writer.WriteAsync(padding);
            var first=new CodexTokenUsageReader(home,cache,false);
            Assert.Single((await first.ReadAsync(At)).Rows);
            var sidecar=Assert.Single(Directory.GetFiles(cache,"*.resume",SearchOption.AllDirectories));
            var written=File.GetLastWriteTimeUtc(sidecar);
            Directory.Move(cache,moved);
            await File.AppendAllTextAsync(path,Line("response_item",new{type="function_call_output",call_id="pending"},5)+
                Row("b")+Line("response.completed",new{response=new{id="a",model="gpt-6.2-sol"}},6)+
                Line("event_msg",new{type="task_complete"},7));
            var restored=new CodexTokenUsageReader(home,moved);
            var result=await restored.ReadAsync(At);
            Assert.Equal(written,File.GetLastWriteTimeUtc(Path.Combine(moved,Path.GetRelativePath(cache,sidecar))));
            Assert.Equal(84,result.Total.TotalTokens);
            Assert.Equal("gpt-6.2-sol",result.Rows.Single(r=>r.ResponseId=="a").ReturnedModel);
            Assert.Equal("fast",result.Rows.Single(r=>r.ResponseId=="b").ServiceTier);
            Assert.Equal(28,Assert.Single(restored.QuotaSnapshots).FiveHour!.UsedPercent);
            Assert.Single(Assert.Single(restored.WorkSessions).ToolWaits);
            Directory.Move(moved,third);
            await using(var stream=File.OpenWrite(path))
                await stream.WriteAsync(Encoding.UTF8.GetBytes(Line("session_meta",new{id="changed",cwd="测试"})));
            await File.AppendAllTextAsync(path,Row("c"));
            var changed=await new CodexTokenUsageReader(home,third).ReadAsync(At);
            Assert.All(changed.Rows,r=>Assert.Equal("changed",r.SessionId));
            Assert.Equal(126,changed.Total.TotalTokens);
        }
        finally{File.Delete(path);}
    }

    [Fact]
    public async Task TokenOnlyReadStillWritesCompleteDiskCacheAndPreservesUtf8Data()
    {
        var home = Path.Combine(TestPaths.Root, "cache-reader", Guid.NewGuid().ToString("N"));
        var first = Path.Combine(home, "cache-a");
        var second = Path.Combine(home, "cache-b");
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "sessions")).FullName, "sample.jsonl");
        var text = Line("session_meta", new { id = "session", cwd = "工作目录" }) +
            Line("turn_context", new { turn_id = "turn", padding = new string('x', 360000), model = "gpt-6.3-astra" }) +
            Row("a") + Limit(72) + Row("b");
        await File.WriteAllTextAsync(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var tray = new CodexTokenUsageReader(home, first, includeQuotaSnapshots: false);
        var report = await tray.ReadAsync(DateTimeOffset.MinValue);
        Assert.Empty(tray.QuotaSnapshots);
        Assert.Equal(84, report.Total.TotalTokens);
        Assert.Contains("工作目录", report.Rows[0].TaskLabel);
        Directory.Move(first, second);
        var reader = new CodexTokenUsageReader(home, second);
        var restored = await reader.ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal(report.Rows, restored.Rows);
        Assert.Equal(72, Assert.Single(reader.QuotaSnapshots).FiveHour!.UsedPercent);
        Assert.Same(restored.Rows[0].TaskLabel, restored.Rows[1].TaskLabel);
    }
}
