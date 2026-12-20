namespace CodexGuardian.Core;

public sealed record ModelEffortUsage(string Model,string Effort,int Calls,long Tokens,double TokenShare,double CallShare);
public sealed record TaskContextSummary(long AccumulatedInput,long LatestInput,long? ContextWindow,string LatestModel,IReadOnlyList<ModelEffortUsage> Efforts);
public sealed record ConversationContextSnapshot(string SessionId,string Model,DateTimeOffset ObservedAt,long? UsedTokens,long? WindowTokens,
    long? AutoCompactLimit,string LimitScope,int CompactionCount,DateTimeOffset? LastCompactedAt);

public static class TaskContextUsage
{
    public static TaskContextSummary Calculate(IEnumerable<TokenUsageRow> rows,string? rootSession=null)
    {
        var visible=rows.Where(row=>ModelIdentity.IsUserFacing(row.Model)).ToArray();
        var root=visible.Where(row=>row.SessionId==rootSession).ToArray();
        var latest=(root.Length>0 ? root : visible).OrderByDescending(row=>row.Timestamp).FirstOrDefault();
        var efforts=visible.GroupBy(row=>ModelIdentity.Normalize(row.Model)).SelectMany(model=>model.GroupBy(row=>row.Effort.Trim().ToLowerInvariant())
            .Select(group=>new ModelEffortUsage(model.Key,group.Key,group.Count(),group.Sum(row=>row.Usage.TotalTokens),
                group.Sum(row=>row.Usage.TotalTokens)*100d/Math.Max(1,model.Sum(row=>row.Usage.TotalTokens)),group.Count()*100d/model.Count())))
            .OrderBy(row=>row.Model).ThenByDescending(row=>row.Tokens).ToArray();
        return new(visible.Sum(row=>row.Usage.InputTokens),latest?.InputContextTokens??latest?.Usage.InputTokens??0,latest?.ModelContextWindow,latest?.Model??"",efforts);
    }
}
