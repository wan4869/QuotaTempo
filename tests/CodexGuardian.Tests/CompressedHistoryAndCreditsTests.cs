using System.Text;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class CompressedHistoryAndCreditsTests
{
    private static readonly DateTimeOffset Now=new(2026,10,17,12,0,0,BeijingUsage.Offset);
    private static TokenUsageRow Row(string id,DateTimeOffset at,string? tier=null)=>new(at,"thread","Task","gpt-6-sol","ultra",id,new(1000,0,0,100,0,1100)){ServiceTier=tier};
    [Fact]
    public async Task CompressedHistoryRestoresUsageAndDeduplicatesARawCopy()
    {
        var home=Path.Combine(Path.GetTempPath(),"quota-compressed-"+Guid.NewGuid().ToString("N"));var sessions=Path.Combine(home,"sessions");Directory.CreateDirectory(sessions);
        try
        {
            var json="""
                {"type":"session_meta","payload":{"id":"thread","session_id":"thread"}}
                {"type":"turn_context","payload":{"turn_id":"t","model":"gpt-6-sol","reasoning_effort":"ultra"}}
                {"timestamp":"2026-10-16T12:00:00Z","ordinal":5,"type":"token_usage_record","payload":{"turn_id":"t","response_id":"r1","usage":{"input_tokens":1000,"cached_input_tokens":0,"output_tokens":100,"total_tokens":1100}}}
                """+"\n";
            await using(var file=File.Create(Path.Combine(sessions,"record.jsonl.zst")))
            await using(var compressed=new ZstdSharp.CompressionStream(file))
                await compressed.WriteAsync(Encoding.UTF8.GetBytes(json));
            var reader=new CodexTokenUsageReader(home);var restored=await reader.ReadAsync(DateTimeOffset.MinValue);
            Assert.Equal(1100,restored.Total.TotalTokens);Assert.Equal(5,Assert.Single(restored.Rows).RecordOrdinal);Assert.Equal("gpt-6-sol",restored.Rows[0].Model);
            await File.WriteAllTextAsync(Path.Combine(sessions,"record.jsonl"),json);
            Assert.Single((await reader.ReadAsync(DateTimeOffset.MinValue)).Rows);
        }
        finally{Directory.Delete(home,true);}
    }
    [Fact]
    public async Task NonSeekableDecoderPreservesLargeLinesAndFollowingRecords()
    {
        var json="{\"timestamp\":\"2026-10-16T12:00:00Z\",\"type\":\"turn_context\",\"payload\":{\"padding\":\""+new string('x',40000)+"\",\"model\":\"gpt-6-sol\"}}\r\n"+
            "{\"timestamp\":\"2026-10-16T12:00:01Z\",\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"content\":\""+new string('y',80000)+"\"}}\n{\"type\":\"done\"}\n";
        using var bytes=new MemoryStream();using(var compressed=new ZstdSharp.CompressionStream(bytes,leaveOpen:true))compressed.Write(Encoding.UTF8.GetBytes(json));bytes.Position=0;
        using var decompressed=new ZstdSharp.DecompressionStream(bytes);using var reader=new TokenUsageJsonlReader(decompressed);
        Assert.Equal(json[..json.IndexOf('\r')],await reader.ReadLineAsync(default));
        Assert.Contains("response_item",await reader.ReadLineAsync(default));Assert.Equal("{\"type\":\"done\"}",await reader.ReadLineAsync(default));Assert.Null(await reader.ReadLineAsync(default));
    }
    [Fact]
    public void PaidCreditsAndIncludedQuotaUseDifferentFastMultipliers()
    {
        var standard=Row("a",Now.AddMinutes(-30));var fast=Row("b",Now.AddMinutes(-20),"fast");
        Assert.Equal(.075,CreditTokenProjection.Credits(standard)!.Value,8);Assert.Equal(.15,CreditTokenProjection.Credits(fast)!.Value,8);
        var reset=Now.AddDays(2);QuotaHistoryEntry[] history=[new(Now.AddHours(-1),null,100,null,reset,"fixture",AccountScope:"a"),new(Now,null,93,null,reset,"fixture",AccountScope:"a")];
        var quota=TaskQuotaUsage.Calculate([standard,fast],history);Assert.Equal(2,quota.ForRows([standard]).Points!.Value,8);Assert.Equal(5,quota.ForRows([fast]).Points!.Value,8);
    }
    [Fact]
    public void CreditRunwayRemainsAvailableWhenWeeklyQuotaIsExhausted()
    {
        var result=CreditBalanceRunway.Calculate(new([Row("a",Now.AddMinutes(-1),"fast")]),new(30,false,true),Now);
        Assert.Equal(220000,Assert.Single(result.Models).Tokens);Assert.Equal(200,result.ActiveDaysRemaining!.Value,8);
        var unknown=CreditBalanceRunway.Calculate(new([Row("a",Now) with {Model="unpriced-model"}]),new(30,false,true),Now);
        Assert.Null(Assert.Single(unknown.Models).Tokens);Assert.Null(unknown.ActiveDaysRemaining);
    }
    [Fact]
    public void QuotaSnapshotBounceCannotCreateExtraDailyConsumption()
    {
        var reset=Now.AddDays(2);QuotaHistoryEntry[] history=[new(Now.AddHours(-4),null,100,null,reset,"fixture",AccountScope:"a"),new(Now.AddHours(-2),null,90,null,reset,"fixture",AccountScope:"a"),new(Now.AddHours(-1.5),null,95,null,reset,"fixture",AccountScope:"a"),new(Now,null,80,null,reset,"fixture",AccountScope:"a")];
        var rows=new[]{Row("a",Now.AddHours(-3)),Row("b",Now.AddHours(-1))};var quota=TaskQuotaUsage.Calculate(rows,history);
        Assert.Equal(20,quota.ForRows(rows).Points!.Value,8);
    }
}
