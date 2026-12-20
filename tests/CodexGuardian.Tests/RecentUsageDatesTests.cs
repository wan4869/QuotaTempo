using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public class RecentUsageDatesTests
{
    [Fact] public void SelectsLatestCallDatesAcrossIdleMonths()
    {
        var first=new DateOnly(2025,1,1);var dates=Enumerable.Range(0,12).Select(i=>first.AddDays(i*45)).ToArray();
        Assert.Equal(dates.Skip(5),RecentUsageDates.Select(dates,7));
        Assert.Equal(dates.Take(5),RecentUsageDates.Select(dates,7,1));
    }
    [Theory] [InlineData(7)] [InlineData(30)] [InlineData(90)] [InlineData(365)]
    public void CountsDistinctCallDatesRatherThanCalendarSpan(int count)
    {
        var dates=Enumerable.Range(0,400).Select(i=>new DateOnly(2020,1,1).AddDays(i*3)).ToArray();
        Assert.Equal(dates.TakeLast(count),RecentUsageDates.Select(dates.Concat(dates),count));
    }
    [Fact] public void AllAndEmptyRemainExact()
    {
        DateOnly[] dates=[new(2026,10,1),new(2026,1,5)];
        Assert.Equal(dates.Order(),RecentUsageDates.Select(dates,0));Assert.Empty(RecentUsageDates.Select([],7));
    }
}
