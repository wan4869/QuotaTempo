using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed record DailyConversationQuotaEntry(string ThreadId,string Name,string ProjectName,long Tokens,double WeeklyPoints,double Coverage);

public sealed record DailyConversationQuotaRanking(IReadOnlyList<DailyConversationQuotaEntry> Entries,int ConversationsWithUsage,int PartiallyMatchedConversations)
{
    public double TopPoints=>Entries.Sum(entry=>entry.WeeklyPoints);

    public static DailyConversationQuotaRanking Calculate(CodexUsageIndex index,TaskQuotaUsage attribution,DateOnly date,DateTimeOffset now)
    {
        var entries=new List<DailyConversationQuotaEntry>();
        var withUsage=0;var partial=0;
        foreach(var task in index.Tasks)
        {
            // Forked history is already charged to its original conversation.
            var rows=task.Rows.Where(row=>BeijingUsage.Date(row.Timestamp)==date && row.Timestamp<=now).DistinctBy(row=>row.ResponseId).ToArray();
            if(rows.Length==0)continue;
            withUsage++;
            var quota=attribution.ForPeriod(rows,date,date,BeijingUsage.Offset);
            if(quota.AttributedTokens<quota.TotalTokens)partial++;
            if(quota.Points is not >0)continue;
            entries.Add(new(task.Thread.Id,task.Thread.Name,task.ProjectName,quota.TotalTokens,quota.Points.Value,quota.Coverage));
        }
        return new(entries.OrderByDescending(entry=>entry.WeeklyPoints).ThenByDescending(entry=>entry.Tokens)
            .ThenBy(entry=>entry.ThreadId,StringComparer.Ordinal).Take(10).ToArray(),withUsage,partial);
    }
}
