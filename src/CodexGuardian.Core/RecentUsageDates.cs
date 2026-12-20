namespace CodexGuardian.Core;

public static class RecentUsageDates
{
    public static DateOnly[] Select(IEnumerable<DateOnly> dates,int count,int page=0)
    {
        var ordered=dates.Distinct().OrderDescending();
        return (count==0 ? ordered : ordered.Skip(count*page).Take(count)).Reverse().ToArray();
    }
}
