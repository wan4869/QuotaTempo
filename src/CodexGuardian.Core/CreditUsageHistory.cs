namespace CodexGuardian.Core;

public sealed record DailyCreditDecrease(decimal Decrease,decimal CrossDayDecrease,bool Known);
public static class CreditUsageHistory
{
    public static IReadOnlyDictionary<DateOnly,DailyCreditDecrease> Daily(IEnumerable<QuotaHistoryEntry> history,TimeSpan offset)
    {
        var points=history.Select(entry=>new {At=entry.ExtraCreditsObservedAt??entry.CapturedAt,
            Balance=entry.ExtraCredits?.Balance??entry.Buckets?.FirstOrDefault(bucket=>bucket.Id=="codex")?.Credits?.Balance,entry.AccountScope})
            .Where(point=>point.Balance is not null).OrderBy(point=>point.At).DistinctBy(point=>(point.At,point.AccountScope)).ToArray();
        var result=new Dictionary<DateOnly,DailyCreditDecrease>();
        for(var index=1;index<points.Length;index++)
        {
            var previous=points[index-1];var current=points[index];
            if(previous.AccountScope!=current.AccountScope)continue;
            var date=DateOnly.FromDateTime(current.At.ToOffset(offset).DateTime);
            var oldDate=DateOnly.FromDateTime(previous.At.ToOffset(offset).DateTime);
            var drop=Math.Max(0,previous.Balance!.Value-current.Balance!.Value);
            var day=result.GetValueOrDefault(date)??new(0,0,false);
            result[date]=date==oldDate ? day with {Decrease=day.Decrease+drop,Known=true} : day with {CrossDayDecrease=day.CrossDayDecrease+drop};
        }
        return result;
    }
}
