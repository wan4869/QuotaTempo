namespace CodexGuardian.Core;

// Receipts use observed balance allocations, independently of the forecast's request ledger.
public sealed class ReceiptQuotaUsage
{
    private readonly TaskQuotaUsage _observed;
    private readonly double? _weightPerPoint;
    private ReceiptQuotaUsage(TaskQuotaUsage observed,double? weightPerPoint)
        =>(_observed,_weightPerPoint)=(observed,weightPerPoint);

    public static ReceiptQuotaUsage Calculate(TokenUsageRow[] rows,IEnumerable<QuotaHistoryEntry> history)
    {
        var unique=rows.DistinctBy(row=>row.ResponseId).ToArray();
        var observed=TaskQuotaUsage.Calculate(unique,history);
        var samples=unique.Select(row=>(Points:observed.PointsFor(row.ResponseId),Weight:CreditTokenProjection.IncludedWeight(row)))
            .Where(sample=>sample.Points is >0 && sample.Weight is >0).ToArray();
        var points=samples.Sum(sample=>sample.Points!.Value);
        var weightPerPoint=points>=3 ? samples.Sum(sample=>sample.Weight!.Value)/points : (double?)null;
        return new(observed,weightPerPoint);
    }

    public double? PointsFor(IEnumerable<TokenUsageRow> rows)
    {
        var total=0d;var recorded=false;
        foreach(var row in rows.DistinctBy(row=>row.ResponseId))
        {
            recorded=true;
            var points=_observed.PointsFor(row.ResponseId);
            if(points is null && _weightPerPoint is >0 && CreditTokenProjection.IncludedWeight(row) is {} weight)
                points=weight/_weightPerPoint;
            if(points is null)return null;
            total+=points.Value;
        }
        return recorded ? total : null;
    }
}
