namespace CodexGuardian.Core;

public sealed record QuotaAttributionSummary(double? Points,long AttributedTokens,long TotalTokens)
{
    public double Coverage=>TotalTokens>0 ? AttributedTokens*100d/TotalTokens : 100;
}

// Account observations are not per-task bills. Allocate only observed, same-cycle
// decreases, weighted by official credit rates, cache mix and included-usage speed multipliers.
public sealed class TaskQuotaUsage
{
    private readonly Dictionary<string,(double Points,DateTimeOffset From,DateTimeOffset To)> _points=new(StringComparer.Ordinal);
    public static TaskQuotaUsage Calculate(IReadOnlyList<TokenUsageRow> rows,IEnumerable<QuotaHistoryEntry> history)
    {
        var result=new TaskQuotaUsage();
        if(NativeLedger.TryAttribute(rows,history,result._points))return result;
        var ordered=rows.OrderBy(row=>row.Timestamp).ToArray();var cursor=0;
        QuotaHistoryEntry? anchor=null,previous=null;
        foreach(var observed in QuotaObservations.StableWeeklyBalances(history).Where(p=>p.AccountScope is not null))
        {
            var point=observed;
            var continuous=previous is not null && previous.AccountScope==point.AccountScope &&
                point.WeeklyResetsAt>point.WeeklyObservedAt &&
                QuotaObservations.SameWeeklyCycle(previous,point);
            if(!continuous)anchor=point;
            previous=point;
            if(anchor is null || anchor.WeeklyRemainingPercent==point.WeeklyRemainingPercent)continue;
            while(cursor<ordered.Length && ordered[cursor].Timestamp<=anchor.WeeklyObservedAt)cursor++;
            var interval=new List<(TokenUsageRow Row,double? Weight)>();
            while(cursor<ordered.Length && ordered[cursor].Timestamp<=point.WeeklyObservedAt)
            {
                var row=ordered[cursor++];
                if(row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase))continue;
                interval.Add((row,CreditTokenProjection.IncludedWeight(row)));
            }
            if(interval.Count>0 && interval.All(item=>item.Weight is >0))
            {
                var total=interval.Sum(item=>item.Weight!.Value);
                var drop=anchor.WeeklyRemainingPercent!.Value-point.WeeklyRemainingPercent!.Value;
                foreach(var item in interval)
                {
                    result._points[item.Row.ResponseId]=(drop*item.Weight!.Value/total,anchor.WeeklyObservedAt!.Value,point.WeeklyObservedAt!.Value);
                }
            }
            anchor=point;
        }
        return result;
    }
    internal double? PointsFor(string responseId)=>_points.TryGetValue(responseId,out var points) ? points.Points : null;

    public QuotaAttributionSummary ForPeriod(IEnumerable<TokenUsageRow> rows,DateOnly first,DateOnly last,TimeSpan offset)
    {
        var start=new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),offset);
        var end=new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue),offset);
        var unique=rows.DistinctBy(row=>row.ResponseId).ToArray();
        // A cross-midnight balance change cannot be allocated to a single calendar day.
        var matched=unique.Where(row=>_points.TryGetValue(row.ResponseId,out var period) && period.From>=start && period.To<end).ToArray();
        return new(matched.Length>0 ? matched.Sum(row=>_points[row.ResponseId].Points) : unique.Length==0 ? 0 : null,
            matched.Sum(row=>row.Usage.TotalTokens),unique.Sum(row=>row.Usage.TotalTokens));
    }

    public QuotaAttributionSummary ForRows(IEnumerable<TokenUsageRow> rows)
    {
        var unique=rows.DistinctBy(row=>row.ResponseId).ToArray();
        var recorded=unique.Where(row=>_points.ContainsKey(row.ResponseId)).ToArray();
        return new(recorded.Length>0 ? recorded.Sum(row=>_points[row.ResponseId].Points) : unique.Length==0 ? 0 : null,
            recorded.Sum(row=>row.Usage.TotalTokens),unique.Sum(row=>row.Usage.TotalTokens));
    }
}
