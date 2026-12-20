using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using CodexGuardian.Storage;
namespace CodexGuardian.Tests;
public class Usage140Tests
{
    [Fact]
    public void OutputRateCountsOutputOnlyAndStopsWithTheTurn()
    {
        var at=DateTimeOffset.UtcNow;var row=new TokenUsageRow(at.AddSeconds(10),"root","任务","gpt-6-sol","medium","response",new(1000,0,0,200,0,1200),"turn");
        var usage=new ConversationUsage(new("root",at,null,"turn"),"任务",1200,true){OutputTokens=200,Rows=[row]};
        Assert.Equal(20,usage.OutputRate(at.AddSeconds(10)));Assert.Equal(20,usage.OutputRate(at.AddSeconds(20)));
        Assert.Equal(20,(usage with {Session=usage.Session with {EndedAt=at.AddSeconds(10)}}).OutputRate(at.AddMinutes(2)));
        Assert.Null((usage with {HasRecords=false}).OutputRate(at));
        Assert.Null((usage with {Rows=[row with {Usage=new(0,0,0,0,0,1200)}],HasOutputBreakdown=false}).OutputRate(at.AddSeconds(20)));
    }
    [Theory]
    [InlineData(100,100,140)]
    [InlineData(240,100,140)]
    [InlineData(100,100,100)]
    public async Task PartialModernRecordsKeepUncoveredLegacyUsage(int modern,int first,int second)
    {
        var home=Path.Combine(TestPaths.Root,"partial-v140-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path.Combine(home,"sessions"));var at=DateTimeOffset.UtcNow;
        string Line(string type,object payload,int seconds)=>JsonSerializer.Serialize(new{timestamp=at.AddSeconds(seconds),type,payload});
        object Info(int total,int last)=>new {type="token_count",info=new {total_token_usage=new {input_tokens=total,total_tokens=total},last_token_usage=new {input_tokens=last,total_tokens=last}}};
        await File.WriteAllLinesAsync(Path.Combine(home,"sessions","fixture.jsonl"),[
            Line("session_meta",new {id="root"},0),Line("turn_context",new {turn_id="t",model="gpt-6.1-sol",effort="high"},0),
            Line("event_msg",Info(first,first),1),Line("event_msg",Info(first+second,second),2),
            Line("token_usage_record",new {turn_id="t",response_id="m",model="gpt-6.1-sol",usage=new {input_tokens=modern,total_tokens=modern}},3)]);
        var report=await new CodexTokenUsageReader(home).ReadAsync(DateTimeOffset.MinValue);
        Assert.Equal(first+second,report.Total.TotalTokens);Assert.Equal(modern==240 ? 1 : 2,report.Rows.Count);
    }
    [Fact]
    public async Task CreditOnlyDecreasesArePersistedAndCrossDayChangesAreNotInvented()
    {
        var at=new DateTimeOffset(2026,10,1,23,59,0,BeijingUsage.Offset);var path=Path.Combine(TestPaths.Root,"credits-v140-"+Guid.NewGuid().ToString("N")+".jsonl");
        using var store=new JsonlQuotaHistoryStore(path);
        QuotaSnapshot Snapshot(DateTimeOffset time,decimal balance)=>new(time,"fixture",null,new(30,10080,at.AddDays(3)),DataFreshness.Fresh)
            {AccountScope="one",ExtraCredits=new(balance,false,true),ExtraCreditsObservedAt=time};
        await store.AppendAsync(Snapshot(at,100));await store.AppendAsync(Snapshot(at.AddSeconds(20),90));await store.AppendAsync(Snapshot(at.AddMinutes(2),80));
        var entries=await store.ReadSinceAsync(DateTimeOffset.MinValue);Assert.Equal(3,entries.Count);
        var days=CreditUsageHistory.Daily(entries,BeijingUsage.Offset);Assert.Equal(10,days[new(2026,10,1)].Decrease);
        Assert.Equal(10,days[new(2026,10,2)].CrossDayDecrease);Assert.Equal(0,days[new(2026,10,2)].Decrease);
        var utc=CreditUsageHistory.Daily(entries,TimeSpan.Zero);Assert.Equal(20,utc[new(2026,10,1)].Decrease);
    }
}
