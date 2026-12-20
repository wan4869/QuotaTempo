namespace CodexGuardian.Core;

public sealed class ModelQuotaScenario
{
    public string Model {get;}
    public double? TokensPerPoint {get;}
    private readonly double? _weightPerPoint;
    private readonly TokenUsageRow[] _rows;
    private readonly IReadOnlyList<QuotaHistoryEntry> _history;
    private readonly QuotaWindow _window;
    private readonly DateTimeOffset _observed;
    private readonly DateTimeOffset _cutoff;
    private readonly Dictionary<string,double?> _rates=[];

    public ModelQuotaScenario(string model,TokenUsageRow[] rows,IReadOnlyList<QuotaHistoryEntry> history,
        QuotaWindow window,DateTimeOffset observed,DateTimeOffset cutoff)
    {
        Model=ModelIdentity.Normalize(model);_rows=rows;_history=history;_window=window;_observed=observed;_cutoff=cutoff;
        _weightPerPoint=CreditTokenProjection.IncludedWeightPerPoint(rows,history,window,observed);
        var own=rows.Where(row=>ModelIdentity.Normalize(row.Model)==Model).OrderByDescending(row=>row.Timestamp).ToArray();
        var reference=own.Length>0 ? own.Where(row=>row.Timestamp>=own[0].Timestamp.AddHours(-6)).ToArray() : rows.Take(20).ToArray();
        var credits=reference.Select(row=>CreditTokenProjection.IncludedWeight(Model,row.Usage,null)).ToArray();
        var tokens=reference.Sum(row=>row.Usage.TotalTokens);
        TokensPerPoint=_weightPerPoint is >0 && credits.Length>0 && credits.All(cost=>cost is not null) && credits.Sum()>0 && tokens>0
            ? _weightPerPoint.Value*tokens/credits.Sum() : Rate(Model);
    }

    public double? ActualPoints(TokenUsageRow row) => _weightPerPoint is >0 && CreditTokenProjection.IncludedWeight(row) is { } credits
        ? credits/_weightPerPoint : Rate(row.Model) is >0 and { } rate ? row.Usage.TotalTokens/rate : null;

    // Same recorded workload/cache shape, priced as continuing with the selected model.
    public double? FuturePoints(TokenUsageRow row) => _weightPerPoint is >0 && CreditTokenProjection.IncludedWeight(Model,row.Usage,null) is { } credits
        ? credits/_weightPerPoint : TokensPerPoint is >0 and { } rate ? row.Usage.TotalTokens/rate : null;

    private double? Rate(string model)
    {
        if(!_rates.TryGetValue(model,out var rate))
            _rates[model]=rate=QuotaTokenCalibration.Estimate(_history,_rows,_window.ResetsAt,_observed,_window.RemainingPercent,_cutoff,model)?.TokensPerPoint;
        return rate;
    }
}
