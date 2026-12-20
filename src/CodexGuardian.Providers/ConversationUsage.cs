using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed record ConversationUsage(CodexWorkSession Session,string Title,long Tokens,bool HasRecords,long InputTokens=0,long CachedInputTokens=0)
{
    public string Key=>$"{Session.SessionId}:{Session.StartedAt:O}";
    public double? CacheHitPercent=>InputTokens>0 ? Math.Clamp(CachedInputTokens*100d/InputTokens,0,100) : null;
    public long OutputTokens {get;init;}
    public string Model {get;init;}="";
    public bool HasOutputBreakdown {get;init;}=true;
    public IReadOnlyList<TokenUsageRow> Rows {get;init;}=[];
    public bool ReadyForReceipt=>Session.EndedAt is not null && HasRecords && Tokens>0;
    public string? SpeedMode=>Rows.Where(row=>RecordedOutputSpeed.IsPrimaryOutput(Session,row))
        .Select(row=>CodexSpeedMode.Normalize(row.ServiceTier)).LastOrDefault(tier=>tier is "fast" or "ultrafast");
    public double? OutputRate(DateTimeOffset now)=>HasRecords ? RecordedOutputSpeed.Rate(Session,Rows,now) : null;

    public static IReadOnlyList<ConversationUsage> Calculate(TokenUsageReport report,
        IReadOnlyList<CodexWorkSession> sessions,IReadOnlyList<CodexThreadInfo> threads,DateTimeOffset since)
    {
        var byId=threads.ToDictionary(t=>t.Id,StringComparer.Ordinal);
        var roots=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var thread in threads)
        {
            var root=thread;var seen=new HashSet<string>(StringComparer.Ordinal);
            while(root.IsSubagent && root.ParentThreadId is {} parent && seen.Add(root.Id) && byId.TryGetValue(parent,out var owner))root=owner;
            if(!root.IsSubagent && !root.IsArchived)roots[thread.Id]=root.Id;
        }
        var selected=sessions.Where(s=>(s.EndedAt is null || s.EndedAt>=since) && roots.GetValueOrDefault(s.SessionId)==s.SessionId).ToArray();
        if(selected.Length==0)return [];
        var activeRoots=selected.Select(s=>s.SessionId).ToHashSet(StringComparer.Ordinal);
        var rows=report.Rows.Where(r=>roots.TryGetValue(r.SessionId,out var root) && activeRoots.Contains(root)).ToLookup(r=>roots[r.SessionId]);
        return selected.OrderBy(s=>s.StartedAt).Select(s=>
            {
                var usage=rows[s.SessionId].Where(r=>!string.IsNullOrEmpty(s.TurnId) && r.RootTurnId==s.TurnId ? true : r.SessionId==s.SessionId && !string.IsNullOrEmpty(s.TurnId) && !string.IsNullOrEmpty(r.TurnId)
                    ? r.TurnId==s.TurnId
                    : r.Timestamp>=s.StartedAt && (s.EndedAt is null || r.Timestamp<=s.EndedAt)).ToArray();
                return new ConversationUsage(s,byId[s.SessionId].Name,usage.Sum(r=>r.Usage.TotalTokens),usage.Length>0,
                    usage.Sum(r=>r.Usage.InputTokens),usage.Sum(r=>r.Usage.CachedInputTokens))
                {Rows=usage,OutputTokens=usage.Sum(r=>r.Usage.OutputTokens),HasOutputBreakdown=usage.All(r=>r.Usage.InputTokens+r.Usage.OutputTokens==r.Usage.TotalTokens),Model=usage.Where(r=>RecordedOutputSpeed.IsPrimaryOutput(s,r)).MaxBy(r=>r.Timestamp)?.Model??""};
            }).ToArray();
    }
}
