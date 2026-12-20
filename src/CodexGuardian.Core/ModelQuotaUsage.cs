namespace CodexGuardian.Core;

public sealed record ModelQuotaEntry(string Model,long Tokens,double? WeeklyPoints,double Coverage);
public sealed record ModelQuotaUsage(DateTimeOffset Start,DateTimeOffset End,int? AccountUsedPoints,
    double AttributedPoints,double? UnattributedPoints,IReadOnlyList<ModelQuotaEntry> Models,bool TodayOnly)
{
    public static TaskQuotaUsage AttributeCurrentCycle(IReadOnlyList<TokenUsageRow> rows,IEnumerable<QuotaHistoryEntry> history,
        QuotaWindow? weekly,DateTimeOffset capturedAt)
    {
        if(weekly is null || weekly.ResetsAt<=capturedAt)return new();
        var start=weekly.ResetsAt.AddMinutes(-weekly.WindowMinutes);
        var points=history.Where(point=>point.AccountScope is not null && point.WeeklyObservedAt>=start && point.WeeklyObservedAt<=capturedAt &&
            point.WeeklyRemainingPercent is not null && point.WeeklyResetsAt is {} reset && Math.Abs((reset-weekly.ResetsAt).TotalMinutes)<=30)
            .OrderBy(point=>point.WeeklyObservedAt).GroupBy(point=>point.WeeklyObservedAt).Select(group=>group.Last()).ToArray();
        if(points.Length==0)return new();
        var account=points[^1].AccountScope;var remaining=100;var normalized=new List<QuotaHistoryEntry>();
        foreach(var point in points.Where(point=>point.AccountScope==account))
        {
            // Stale snapshots can bounce upwards within one reset cycle. They do not replenish quota.
            remaining=Math.Max(weekly.RemainingPercent,Math.Min(remaining,point.WeeklyRemainingPercent!.Value));
            normalized.Add(point with {WeeklyRemainingPercent=remaining});
        }
        normalized.Add(new(capturedAt,null,weekly.RemainingPercent,null,weekly.ResetsAt,"current",AccountScope:account));
        return TaskQuotaUsage.Calculate(rows,normalized);
    }
    public static ModelQuotaUsage Calculate(TokenUsageReport report,TaskQuotaUsage attribution,QuotaWindow? weekly,
        DateTimeOffset now,bool todayOnly=false)
    {
        var dayStart=new DateTimeOffset(BeijingUsage.Date(now).ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset);
        if(weekly is null || weekly.ResetsAt<=now)
            return new(dayStart,now,null,0,null,[],todayOnly);
        var start=weekly.ResetsAt.AddMinutes(-weekly.WindowMinutes);
        if(todayOnly && dayStart>start)start=dayStart;
        var rows=report.Rows.Where(row=>row.Timestamp>=start && row.Timestamp<=now &&
            row.Usage.TotalTokens>0 && ModelIdentity.IsUserFacing(row.Model)).ToArray();
        var models=rows.GroupBy(row=>ModelIdentity.Normalize(row.Model),StringComparer.Ordinal).Select(group=>
        {
            var quota=attribution.ForRows(group);
            return new ModelQuotaEntry(group.Key,quota.TotalTokens,quota.Points,quota.Coverage);
        }).OrderByDescending(model=>model.WeeklyPoints??-1).ThenByDescending(model=>model.Tokens).ToArray();
        var assigned=models.Sum(model=>model.WeeklyPoints??0);
        var used=100-weekly.RemainingPercent;
        return new(start,now,used,assigned,todayOnly ? null : Math.Max(0,used-assigned),models,todayOnly);
    }
}
