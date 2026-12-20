namespace CodexGuardian.Core;

public sealed record TaskTurnUsage(string Key,DateTimeOffset At,string TaskLabel,IReadOnlyList<TokenUsageRow> Rows)
{
    public TokenUsageCounters Total => Rows.Aggregate(TokenUsageCounters.Empty,(sum,row)=>sum+row.Usage);
}

public static class TaskCallHistory
{
    public static IReadOnlyList<TaskTurnUsage> Turns(IEnumerable<TokenUsageRow> rows,Func<TokenUsageRow,string>? label=null) => rows
        .Where(row=>ModelIdentity.IsUserFacing(row.Model) && row.Usage.TotalTokens>0)
        .GroupBy(row=>!string.IsNullOrWhiteSpace(row.RootTurnId) ? row.RootTurnId :
            !string.IsNullOrWhiteSpace(row.TurnId) ? row.SessionId+":"+row.TurnId : row.ResponseId,StringComparer.Ordinal)
        .Select(group=>new TaskTurnUsage(group.Key,group.Min(row=>row.Timestamp),label?.Invoke(group.First())??group.First().TaskLabel,group.OrderBy(row=>row.Timestamp).ToArray()))
        .OrderByDescending(turn=>turn.At).ToArray();
}
