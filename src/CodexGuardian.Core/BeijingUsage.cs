namespace CodexGuardian.Core;
public static class BeijingUsage
{
    public static readonly TimeSpan Offset=TimeSpan.FromHours(8);
    public static DateOnly Date(DateTimeOffset timestamp)=>DateOnly.FromDateTime(timestamp.ToOffset(Offset).DateTime);
    public static TokenUsageCounters OnDate(TokenUsageReport report,DateOnly date,DateTimeOffset now)=>report.Rows
        .Where(row=>row.Timestamp<=now && Date(row.Timestamp)==date).Aggregate(TokenUsageCounters.Empty,(sum,row)=>sum+row.Usage);
}
public sealed record CodexWorkSession(string SessionId,DateTimeOffset StartedAt,DateTimeOffset? EndedAt,string? TurnId=null,string? Outcome=null)
{
    public double? DurationMilliseconds {get;init;}
    public double? TimeToFirstTokenMilliseconds {get;init;}
    public IReadOnlyList<RecordedToolWait> ToolWaits {get;init;}=[];
    public double ToolWaitSeconds(DateTimeOffset start,DateTimeOffset end)
    {
        double seconds=0;var cursor=start;
        foreach(var wait in ToolWaits.OrderBy(w=>w.Start))
        {
            var left=wait.Start>cursor ? wait.Start : cursor;var right=wait.End<end ? wait.End : end;
            if(right<=left)continue;seconds+=(right-left).TotalSeconds;cursor=right;
        }
        return seconds;
    }
}
public sealed record PlannedCodexUse(DateOnly Date,int StartMinute,int DurationMinutes);

public sealed record RecordedToolWait(DateTimeOffset Start,DateTimeOffset End);
