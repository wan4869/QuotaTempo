namespace CodexGuardian.Core;

public sealed record TokenCalibration(double TokensPerPoint, double Lower, double Upper, int Samples, bool Historical);

public static class QuotaTokenCalibration
{
    public static TokenCalibration? Estimate(IReadOnlyList<QuotaHistoryEntry> history, TokenUsageRow[] rows,
        DateTimeOffset reset, DateTimeOffset observed, int remaining, DateTimeOffset cutoff, string? targetModel = null)
    {
        targetModel=targetModel is null ? null : ModelIdentity.Normalize(targetModel);
        var points=CalibrationPoints(history,reset,observed,remaining,cutoff);
        return Estimate(points,rows,rows.OrderBy(row=>row.Timestamp).ToArray(),reset,observed,targetModel);
    }

    private static QuotaHistoryEntry[] CalibrationPoints(IReadOnlyList<QuotaHistoryEntry> history,DateTimeOffset reset,
        DateTimeOffset observed,int remaining,DateTimeOffset cutoff)
    {
        var scope=history.LastOrDefault(point=>point.AccountScope is not null)?.AccountScope;
        return QuotaObservations.StableWeeklyBalances(history.Append(new(observed,null,remaining,null,reset,"current",AccountScope:scope)))
            .Where(point=>point.WeeklyObservedAt>=cutoff && point.WeeklyObservedAt<=observed &&
                point.WeeklyRemainingPercent is not null && point.WeeklyResetsAt>point.WeeklyObservedAt &&
                point.WeeklyObservedAt>=point.WeeklyResetsAt.Value.AddDays(-7))
            .ToArray();
    }

    private static TokenCalibration? Estimate(QuotaHistoryEntry[] points,TokenUsageRow[] rows,TokenUsageRow[] orderedRows,
        DateTimeOffset reset,DateTimeOffset observed,string? targetModel)
    {
        var referenceRows = targetModel is null ? rows : rows.Where(row=>ModelIdentity.Normalize(row.Model)==targetModel).ToArray();
        var referenceSince=referenceRows.Length==0 ? DateTimeOffset.MinValue : referenceRows.Max(item=>item.Timestamp).AddHours(-6);
        var reference = referenceRows.Where(row=>row.Timestamp>=referenceSince).ToArray();
        var referenceModels = Shares(reference);
        var referenceCache = CacheShare(reference);
        var speed = targetModel is null ? null : Speed(referenceRows.MaxBy(row=>row.Timestamp)?.ServiceTier);
        var minimumDrop = targetModel is null ? 5 : 2;
        var minimumDuration = TimeSpan.FromMinutes(targetModel is null ? 30 : 15);
        var samples = new List<Sample>();
        var cursor=0;
        QuotaHistoryEntry? anchor = null;
        int? previous = null;
        foreach (var point in points)
        {
            if (anchor is null || Math.Abs((point.WeeklyResetsAt!.Value-anchor.WeeklyResetsAt!.Value).TotalMinutes)>30 || point.WeeklyRemainingPercent > previous)
                anchor = point;
            previous = point.WeeklyRemainingPercent;
            var drop = anchor.WeeklyRemainingPercent!.Value - point.WeeklyRemainingPercent!.Value;
            if (drop < minimumDrop || point.WeeklyObservedAt - anchor.WeeklyObservedAt < minimumDuration) continue;
            while(cursor<orderedRows.Length && orderedRows[cursor].Timestamp<=anchor.WeeklyObservedAt)cursor++;
            var first=cursor;
            while(cursor<orderedRows.Length && orderedRows[cursor].Timestamp<=point.WeeklyObservedAt)cursor++;
            var interval=orderedRows[first..cursor];
            // Mixed models and speed modes use the metered-weight calibration.
            if (targetModel is not null && interval.Any(row=>ModelIdentity.Normalize(row.Model)!=targetModel || Speed(row.ServiceTier)!=speed))
            {
                anchor=point;
                continue;
            }
            var total = interval.Sum(row => row.Usage.TotalTokens);
            if (total > 0)
            {
                var models = Shares(interval);
                var similarity = referenceModels.Sum(model => Math.Min(model.Value, models.GetValueOrDefault(model.Key)));
                var cacheSimilarity = 1 / (1 + 10 * Math.Abs(CacheShare(interval) - referenceCache));
                var weight = drop * Math.Pow(0.5, (observed - point.WeeklyObservedAt!.Value).TotalDays / 7)
                    * Math.Max(0.01, Math.Pow(similarity, 4)) * cacheSimilarity;
                samples.Add(new(total/(double)drop, total/(double)(drop+1), total/(double)(drop-1), weight, Math.Abs((point.WeeklyResetsAt!.Value-reset).TotalMinutes)<=30));
            }
            anchor = point;
        }
        if (samples.Count == 0) return null;
        var ordered = samples.OrderBy(sample => sample.Rate).ToArray();
        var rate = Quantile(ordered.Select(sample => (sample.Rate,sample.Weight)),0.5);
        return new(rate,Quantile(ordered.OrderBy(sample => sample.Lower).Select(sample => (sample.Lower,sample.Weight)),0.25),
            Quantile(ordered.OrderBy(sample => sample.Upper).Select(sample => (sample.Upper,sample.Weight)),0.75),
            samples.Count, !samples.Any(sample => sample.Current));
    }

    public static IReadOnlyList<ModelTokenProjection> ProjectModels(TokenUsageReport report, IReadOnlyList<QuotaHistoryEntry> history,
        QuotaWindow window, DateTimeOffset observed, DateTimeOffset now, DateTimeOffset cutoff,QuotaSnapshot? snapshot=null)
    {
        var since = new DateTimeOffset(now.Date,now.Offset).AddDays(-29);
        if(cutoff>since) since=cutoff;
        var visible = report.Rows.Where(row=>row.Timestamp>=since && row.Timestamp<=now).Select(row=>
        {
            var model=ModelIdentity.Normalize(row.Model);
            return row.Model==model ? row : row with {Model=model};
        }).ToArray();
        var mainRows = visible.Where(row=>!row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase)).ToArray();
        var mainFresh=window.ResetsAt>now && QuotaSnapshot.GetFreshness(observed,now) is DataFreshness.Fresh or DataFreshness.Stale;
        var creditModels=mainFresh ? CreditTokenProjection.Estimate(mainRows,history,window,observed) : new Dictionary<string,ModelTokenProjection>();
        var calibrationRows=mainFresh ? mainRows.Where(row=>row.Timestamp<=observed).ToArray() : [];
        var orderedRows=calibrationRows.OrderBy(row=>row.Timestamp).ToArray();
        var points=mainFresh ? CalibrationPoints(history,window.ResetsAt,observed,window.RemainingPercent,since) : [];
        return visible.Select(row=>row.Model).Where(model=>model is not "unknown" and not "codex-auto-review")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(model=>
            {
                var independent=model.Contains("spark",StringComparison.OrdinalIgnoreCase);
                var modelWindow=window;var modelObserved=observed;var modelHistory=history;var modelRows=mainRows;
                if(independent)
                {
                    var bucket=snapshot?.Buckets.FirstOrDefault(b=>b.Name.Contains("spark",StringComparison.OrdinalIgnoreCase)||b.Id.Contains("spark",StringComparison.OrdinalIgnoreCase));
                    var own=bucket?.Windows.FirstOrDefault(w=>w.WindowMinutes==10080)??(bucket?.Windows is {Count:>0} windows ? windows[0] : null);
                    if(own is null)return new ModelTokenProjection(model,null,null,null,0,true){Reason="未读取到该模型独立额度"};
                    modelWindow=own;modelObserved=bucket!.ObservedAt??snapshot!.CapturedAt;modelRows=visible.Where(row=>row.Model==model).ToArray();
                    modelHistory=history.Select(h=>
                    {
                        var b=h.Buckets?.FirstOrDefault(b=>b.Id==bucket.Id);var w=b?.Windows.FirstOrDefault(w=>w.WindowMinutes==own.WindowMinutes);
                        return new QuotaHistoryEntry(b?.ObservedAt??h.CapturedAt,null,w?.RemainingPercent,null,w?.ResetsAt,h.Source);
                    }).Where(h=>h.WeeklyRemainingPercent is not null).ToArray();
                }
                var modelFresh=independent
                    ? modelWindow.ResetsAt>now && QuotaSnapshot.GetFreshness(modelObserved,now) is DataFreshness.Fresh or DataFreshness.Stale
                    : mainFresh;
                TokenCalibration? sample=null;
                if(modelFresh)
                {
                    sample=independent
                        ? Estimate(modelHistory,modelRows.Where(r=>r.Timestamp<=modelObserved).ToArray(),modelWindow.ResetsAt,modelObserved,modelWindow.RemainingPercent,since,model)
                        : Estimate(points,calibrationRows,orderedRows,window.ResetsAt,observed,ModelIdentity.Normalize(model));
                }
                if(modelFresh && modelWindow.RemainingPercent==0) return new ModelTokenProjection(model,0,0,0,sample?.Samples ?? 0,independent);
                if(sample is null && !independent && creditModels.TryGetValue(model,out var projected))return projected;
                return new ModelTokenProjection(model,
                    sample is null ? null : (long)Math.Round(sample.TokensPerPoint*modelWindow.RemainingPercent),
                    sample is null ? null : (long)Math.Round(sample.Lower*modelWindow.RemainingPercent),
                    sample is null ? null : (long)Math.Round(sample.Upper*modelWindow.RemainingPercent),sample?.Samples ?? 0,independent){Reason=sample is null ? "该模型的独立使用记录不足，尚不能校准额度变化" : sample.Samples<2 ? "仅一个校准区间，参考范围较宽" : null};
            }).ToArray();
    }

    private static string Speed(string? service) => service?.Trim().ToLowerInvariant() switch
    {
        null or "default" or "auto" or "standard" => "standard",
        "priority" or "fast" => "fast",
        var other => other
    };

    private static Dictionary<string,double> Shares(TokenUsageRow[] rows)
    {
        var total = Math.Max(1, rows.Sum(row => row.Usage.TotalTokens));
        return rows.GroupBy(row => row.Model, StringComparer.Ordinal).ToDictionary(group => group.Key,group => group.Sum(row => row.Usage.TotalTokens)/(double)total,StringComparer.Ordinal);
    }
    private static double CacheShare(TokenUsageRow[] rows) => rows.Sum(row => row.Usage.CachedInputTokens)/(double)Math.Max(1,rows.Sum(row => row.Usage.TotalTokens));
    private static double Quantile(IEnumerable<(double Value,double Weight)> values, double quantile)
    {
        var items=values.ToArray(); var target=items.Sum(item=>item.Weight)*quantile; var sum=0d;
        foreach(var item in items) { sum+=item.Weight; if(sum>=target)return item.Value; }
        return items[^1].Value;
    }
    private sealed record Sample(double Rate,double Lower,double Upper,double Weight,bool Current);
}

public sealed record ModelTokenProjection(string Model, long? Tokens, long? Lower, long? Upper, int Samples, bool Independent) {public string? Reason {get;init;}}
