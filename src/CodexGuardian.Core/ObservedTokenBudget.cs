namespace CodexGuardian.Core;

public sealed record ObservedTokenRate(double TokensPerPoint,string Model,string Service,int RecordedCalls)
{
    public bool UsesSharedWorkload {get;init;}
}

// Local allocation estimate, not an official per-model Token balance. Reuse the same
// quota intervals, model/cache weights and Fast multipliers as the daily model details.
public static class ObservedTokenBudget
{
    public static ObservedTokenRate? Estimate(TokenUsageRow[] rows,IReadOnlyList<QuotaHistoryEntry> history,
        string? selectedModel,string? service,DateTimeOffset now)
    {
        var recorded=rows.Where(row=>row.Timestamp<=now && ModelIdentity.IsUserFacing(row.Model))
            .OrderByDescending(row=>row.Timestamp).ToArray();
        var model=ModelIdentity.Normalize(selectedModel??recorded.FirstOrDefault()?.Model??"unknown");
        var own=recorded.Where(row=>ModelIdentity.Normalize(row.Model)==model).ToArray();
        service??=own.FirstOrDefault()?.ServiceTier??"standard";
        // Reprice a recorded workload for a newly selected model; do not invent calls for it.
        var usable=recorded.Where(row=>CreditTokenProjection.IncludedWeight(model,row.Usage,service) is >0).ToArray();
        var sameModel=usable.Where(row=>ModelIdentity.Normalize(row.Model)==model).ToArray();
        var source=sameModel.Length>0 ? sameModel : usable;
        if(source.Length==0)return null;
        var reference=source.Where(row=>row.Timestamp>=source[0].Timestamp.AddHours(-6)).ToArray();
        var attribution=TaskQuotaUsage.Calculate(rows,history.Where(entry=>entry.CapturedAt<=now && entry.WeeklyObservedAt<=now));
        var matched=rows.Where(row=>row.Timestamp<=now && !row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase))
            .Select(row=>(Points:attribution.PointsFor(row.ResponseId),Weight:CreditTokenProjection.IncludedWeight(row)))
            .Where(item=>item.Points is >0 && item.Weight is >0).ToArray();
        var points=matched.Sum(item=>item.Points!.Value);
        if(points<3)return null;
        var shape=reference.Select(row=>CreditTokenProjection.IncludedWeight(model,row.Usage,service)).ToArray();
        if(shape.Any(weight=>weight is null) || shape.Sum()<=0)return null;
        var perPoint=matched.Sum(item=>item.Weight!.Value)/points;
        var tokens=reference.Sum(row=>row.Usage.TotalTokens);
        return new(perPoint*tokens/shape.Sum()!.Value,model,service,matched.Length){UsesSharedWorkload=sameModel.Length==0};
    }
}
