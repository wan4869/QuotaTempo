namespace CodexGuardian.Core;

public static class DailyQuotaAllowance
{
    public static double Recommend(IReadOnlyList<QuotaHistoryEntry> history,double opening,
        DateTimeOffset now,DateTimeOffset deadline,DateTimeOffset cycleStart)
    {
        var today=BeijingUsage.Date(now);var midnight=new DateTimeOffset(now.Date,BeijingUsage.Offset);
        if(deadline<=midnight.AddDays(1))return opening;
        var samples=QuotaObservations.Daily(history).Where(day=>day.Key<today && day.Key>=today.AddDays(-42) && day.Value.Known)
            .Select(day=>(Date:day.Key,Use:(double)day.Value.Consumed)).ToArray();
        var calendarDays=Math.Max(1,Math.Ceiling((deadline-(midnight>cycleStart ? midnight : cycleStart)).TotalDays));
        if(samples.Length<7)return opening*.98/calendarDays;
        var mean=samples.Average(day=>day.Use);
        if(mean<=0)return opening*.98/calendarDays;
        double Demand(DateOnly date)
        {
            var peers=samples.Where(day=>day.Date.DayOfWeek==date.DayOfWeek).ToArray();
            return (peers.Sum(day=>day.Use)+mean)/(peers.Length+1);
        }
        var todayDemand=Demand(today);var future=0d;
        for(var date=today.AddDays(1);date<=BeijingUsage.Date(deadline);date=date.AddDays(1))
        {
            var start=new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset);
            future+=Demand(date)*Math.Clamp((deadline-start).TotalDays,0,1);
        }
        var available=opening*.98;
        var balanced=available*todayDemand/Math.Max(.01,todayDemand+future);
        var typicalHigh=samples.Where(day=>day.Date.DayOfWeek==today.DayOfWeek).Select(day=>day.Use).Order().ToArray();
        var upper=typicalHigh.Length>0 ? typicalHigh[(int)Math.Round((typicalHigh.Length-1)*.9)] : todayDemand;
        var spare=Math.Max(0,available-future);
        return Math.Clamp(Math.Max(balanced,Math.Min(upper,spare)),0,opening);
    }
}
