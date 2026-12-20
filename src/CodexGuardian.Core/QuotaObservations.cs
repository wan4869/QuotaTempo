namespace CodexGuardian.Core;

public sealed record ObservedQuotaPoint(DateTimeOffset At,int Remaining,DateTimeOffset Reset);
public sealed record ObservedQuotaGap(DateTimeOffset Start,DateTimeOffset End);
public sealed record ObservedQuotaSeries(IReadOnlyList<ObservedQuotaPoint> Points,IReadOnlyList<ObservedQuotaGap> Gaps,
    int Consumed,bool IsLowerBound,DateTimeOffset Start,DateTimeOffset End);

public static class QuotaObservations
{
    public static IEnumerable<QuotaHistoryEntry> StableWeeklyBalances(IEnumerable<QuotaHistoryEntry> history)
    {
        QuotaHistoryEntry? previous=null;
        var ordered=history.Where(p=>p.WeeklyObservedAt is not null && p.WeeklyResetsAt is not null).ToArray();
        // CapturedAt is sorted by the store, but a delayed weekly observation can arrive out of order.
        for (var i=1; i<ordered.Length; i++)
        {
            if (ordered[i-1].WeeklyObservedAt <= ordered[i].WeeklyObservedAt) continue;
            ordered=ordered.OrderBy(p=>p.WeeklyObservedAt).ToArray();
            break;
        }
        var count=0;
        foreach(var entry in ordered)
        {
            if(count==0 || ordered[count-1].WeeklyObservedAt!=entry.WeeklyObservedAt) count++;
            ordered[count-1]=entry; // The stable sort preserves the last entry at each timestamp.
        }
        for(var i=0;i<count;i++)
        {
            var entry=ordered[i];
            var next=i+1<count && ordered[i+1].AccountScope==entry.AccountScope ? ordered[i+1] : null;
            var point=entry;
            if(previous is not null && previous.AccountScope==entry.AccountScope && next is not null && IsStaleRebound(
                (previous.WeeklyObservedAt!.Value,previous.WeeklyRemainingPercent!.Value,previous.WeeklyResetsAt!.Value),
                (entry.WeeklyObservedAt!.Value,entry.WeeklyRemainingPercent!.Value,entry.WeeklyResetsAt!.Value),
                (next.WeeklyRemainingPercent!.Value,next.WeeklyResetsAt!.Value)))
            {
                point=entry with {WeeklyRemainingPercent=previous.WeeklyRemainingPercent};
            }
            yield return point;previous=point;
        }
    }
    private static ObservedQuotaPoint StablePoint(ObservedQuotaPoint previous,ObservedQuotaPoint point,ObservedQuotaPoint? next)
        =>next is not null && IsStaleRebound((previous.At,previous.Remaining,previous.Reset),
            (point.At,point.Remaining,point.Reset),(next.Remaining,next.Reset)) ? point with {Remaining=previous.Remaining} : point;

    // Suppress an isolated stale rebound only when the next observation returns below
    // the preceding balance. A sustained increase establishes a new consumption anchor.
    private static bool IsStaleRebound((DateTimeOffset At,int Remaining,DateTimeOffset Reset) previous,
        (DateTimeOffset At,int Remaining,DateTimeOffset Reset) point,(int Remaining,DateTimeOffset Reset) next)
        =>next.Remaining<=previous.Remaining &&
            Math.Abs((next.Reset-point.Reset).TotalMinutes)<=30 &&
            point.Remaining<100 && point.Remaining>previous.Remaining && point.Reset>point.At && previous.Reset>previous.At &&
            Math.Abs((point.Reset-previous.Reset).TotalMinutes)<=30;

    public static IReadOnlyDictionary<DateOnly,ObservedDailyQuota> Daily(IEnumerable<QuotaHistoryEntry> history,TimeSpan? offset=null)
    {
        DateOnly Date(DateTimeOffset at)=>DateOnly.FromDateTime(at.ToOffset(offset??BeijingUsage.Offset).DateTime);
        var result=new Dictionary<DateOnly,ObservedDailyQuota>();
        QuotaHistoryEntry? previous=null;
        DateOnly date=default;
        DateOnly? crossFrom=null;
        int consumed=0, remaining=0, cross=0;
        var known=false;
        foreach(var point in StableWeeklyBalances(history))
        {
            var nextDate=Date(point.WeeklyObservedAt!.Value);
            var sameDay=previous is not null && nextDate==date;
            if (!sameDay)
            {
                if(previous is not null) result[date]=new(consumed,known,remaining,cross,crossFrom);
                consumed=cross=0;
                known=false;
                crossFrom=null;
            }
            remaining=point.WeeklyRemainingPercent!.Value;
            if(previous is not null && (point.AccountScope==previous.AccountScope || point.AccountScope is null || previous.AccountScope is null) &&
                SameWeeklyCycle(previous,point))
            {
                var drop=previous.WeeklyRemainingPercent!.Value-remaining;
                if(sameDay){consumed+=drop;known=true;}
                else {cross=drop;crossFrom=date;}
            }
            date=nextDate;
            previous=point;
        }
        if(previous is not null) result[date]=new(consumed,known,remaining,cross,crossFrom);
        return result;
    }

    internal static bool SameWeeklyCycle(QuotaHistoryEntry a, QuotaHistoryEntry b) =>
        SameCycle(a.WeeklyRemainingPercent!.Value,a.WeeklyResetsAt!.Value,b.WeeklyRemainingPercent!.Value,b.WeeklyResetsAt!.Value);

    public static ObservedQuotaSeries Calculate(IEnumerable<QuotaHistoryEntry> history,QuotaTarget target,
        DateTimeOffset start,DateTimeOffset end,bool currentCycleOnly=true)
    {
        var points=new List<ObservedQuotaPoint>();
        foreach(var entry in history)
        {
            var bucket=entry.Buckets?.FirstOrDefault(b=>b.Id==target.BucketId);
            var window=bucket?.Windows.FirstOrDefault(w=>w.WindowMinutes==target.Window.WindowMinutes);
            var at=bucket?.ObservedAt??entry.CapturedAt;
            if(window is null && target.BucketId=="codex")
            {
                var weekly=target.Window.WindowMinutes==10080;
                var remaining=weekly ? entry.WeeklyRemainingPercent : entry.FiveHourRemainingPercent;
                var reset=weekly ? entry.WeeklyResetsAt : entry.FiveHourResetsAt;
                at=(weekly ? entry.WeeklyObservedAt : entry.FiveHourObservedAt)??entry.CapturedAt;
                if(remaining is { } value && reset is { } date) window=new(100-value,target.Window.WindowMinutes,date);
            }
            if(window is not null && at>=start && at<=end && window.ResetsAt>=at && (!currentCycleOnly || Math.Abs((window.ResetsAt-target.Window.ResetsAt).TotalMinutes)<=30))
                points.Add(new(at,window.RemainingPercent,window.ResetsAt));
        }
        var ordered=points.OrderBy(p=>p.At).GroupBy(p=>p.At).Select(group=>group.Last()).ToArray();
        return Summarize(ordered,start,end);
    }
    public static ObservedQuotaSeries Slice(ObservedQuotaSeries series,DateTimeOffset start,DateTimeOffset end)=>
        Summarize(series.Points.Where(point=>point.At>=start && point.At<=end).ToArray(),start,end);

    private static ObservedQuotaSeries Summarize(ObservedQuotaPoint[] ordered,DateTimeOffset start,DateTimeOffset end)
    {
        var gaps=new List<ObservedQuotaGap>();var consumed=0;var lower=false;
        var cursor=start;ObservedQuotaPoint? consumptionAnchor=null;
        for(var i=0;i<ordered.Length;i++)
        {
            var point=ordered[i];
            if(point.At-cursor>TimeSpan.FromMinutes(30)) {gaps.Add(new(cursor,point.At));lower=true;}
            var effective=consumptionAnchor is null ? point : StablePoint(consumptionAnchor,point,i+1<ordered.Length ? ordered[i+1] : null);
            if(consumptionAnchor is not null)
            {
                if(SameCycle(consumptionAnchor,effective)) consumed+=Math.Max(0,consumptionAnchor.Remaining-effective.Remaining);
                else lower=true;
            }
            consumptionAnchor=effective;
            cursor=point.At;
        }
        if(end-cursor>TimeSpan.FromMinutes(30)){gaps.Add(new(cursor,end));lower=true;}
        if(ordered.Length==0 || ordered[0].At-start>TimeSpan.FromMinutes(15) || end-ordered[^1].At>TimeSpan.FromMinutes(15))lower=true;
        return new(ordered,gaps,consumed,lower,start,end);
    }
    public static bool SameCycle(ObservedQuotaPoint a,ObservedQuotaPoint b)=>
        SameCycle(a.Remaining,a.Reset,b.Remaining,b.Reset);
    private static bool SameCycle(int before,DateTimeOffset beforeReset,int after,DateTimeOffset afterReset) =>
        after<=before && Math.Abs((afterReset-beforeReset).TotalMinutes)<=30;
}

public sealed record ObservedDailyQuota(int Consumed,bool Known,int Remaining,int CrossDayConsumed,DateOnly? CrossDayFrom);
