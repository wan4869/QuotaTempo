namespace CodexGuardian.Core;

// Codex credit rates, verified 2026-12-12:
// https://learn.chatgpt.com/docs/pricing#token-rates
public static class CreditTokenProjection
{
    private static readonly Dictionary<string,(double Input,double Cached,double Output)> Rates=new(StringComparer.Ordinal)
    {
        ["gpt-6.3-astra"]=(200,10,1000),
        ["gpt-6.2-astra"]=(200,10,1000),["gpt-6.2-sol"]=(50,2.5,250),
        ["gpt-6-astra"]=(250,25,1250),["gpt-6.1-sol"]=(50,2.5,250),["gpt-6.1-terra"]=(25,1.25,125),["gpt-6-sol"]=(50,5,250),["gpt-6-luna"]=(2.5,.25,12.5),["gpt-5.6-sol"]=(100,10,500),
        ["gpt-5.6-terra"]=(50,5,300),["gpt-5.6-luna"]=(5,.5,30),
        ["gpt-5.4-mini"]=(18.75,1.875,113),["gpt-5.4"]=(62.5,6.25,375),["gpt-5.5"]=(125,12.5,750)
    };
    public static double? Credits(TokenUsageRow row)=>Credits(row.Model,row.Usage)*SpeedMultiplier(row.Model,row.ServiceTier,false,row.Timestamp);
    public static double? IncludedWeight(TokenUsageRow row)=>IncludedWeight(row.Model,row.Usage,row.ServiceTier);
    // Plus/Pro included usage is approximately 3x 6.2 Astra at Standard speed.
    // Only weight observed shared-quota drops. Purchased credits and API prices stay independent.
    // https://help.openai.com/en/articles/20001275-chatgpt-work-and-codex
    public static double? IncludedWeight(string model, TokenUsageCounters usage, string? serviceTier)
    {
        var weight = Credits(model, usage) * SpeedMultiplier(model, serviceTier, true, default);
        return CodexSpeedMode.IsAstra63(model) ? weight / 3d : weight;
    }
    private static double? SpeedMultiplier(string model,string? tier,bool included,DateTimeOffset at)
    {
        tier=CodexSpeedMode.Normalize(tier);
        if (CodexSpeedMode.IsAstra63(model))
            return tier switch { null or "default" or "standard" or "auto" => 1, "fast" => 2, _ => null };
        if(CodexSpeedMode.IsGpt62(model) && tier is "fast" or "ultrafast")
            return included && tier=="ultrafast" ? 6 : CodexSpeedMode.Gpt62BilledMultiplier(tier,at);
        return tier switch {null or "default" or "standard" or "auto"=>1,"fast"=>included ? 2.5 : 2,"ultrafast"=>included ? 8 : 6,_=>null};
    }

    public static double? Credits(string model,TokenUsageCounters u)
    {
        if(!Rates.TryGetValue(ModelIdentity.Normalize(model),out var rate))return null;
        if(u.TotalTokens!=u.InputTokens+u.OutputTokens || u.CachedInputTokens>u.InputTokens)return null;
        return ((u.InputTokens-u.CachedInputTokens)*rate.Input+u.CachedInputTokens*rate.Cached+u.OutputTokens*rate.Output)/1_000_000d;
    }
    public static IReadOnlyDictionary<string,ModelTokenProjection> Estimate(TokenUsageRow[] rows,IReadOnlyList<QuotaHistoryEntry> history,QuotaWindow window,DateTimeOffset observed)
    {
        var samples=CalibrationSamples(rows,history,window,observed,included:true);
        var result=new Dictionary<string,ModelTokenProjection>(StringComparer.Ordinal);
        if(samples.Count==0)return result;
        var capacity=Median(samples.Select(s=>s.Rate))*window.RemainingPercent;
        var low=samples.Min(s=>s.Low)*window.RemainingPercent;var high=samples.Max(s=>s.High)*window.RemainingPercent;
        var weighted=rows.Select(row=>(Row:row,Cost:IncludedWeight(row))).OrderBy(item=>item.Row.Timestamp).ToArray();
        foreach(var group in weighted.Where(r=>r.Cost is not null && r.Row.Timestamp<=observed).GroupBy(r=>ModelIdentity.Normalize(r.Row.Model)))
        {
            var tokens=group.Sum(r=>r.Row.Usage.TotalTokens);var credits=group.Sum(r=>r.Cost!.Value);
            if(tokens<=0 || credits<=0)continue;
            var perToken=credits/tokens;
            var dailyRates=group.GroupBy(r=>BeijingUsage.Date(r.Row.Timestamp)).Select(day=>day.Sum(r=>r.Cost!.Value)/Math.Max(1,day.Sum(r=>r.Row.Usage.TotalTokens))).Where(rate=>rate>0).ToArray();
            result[group.Key]=new(group.Key,(long)Math.Round(capacity/perToken),(long)Math.Round(low/Math.Max(perToken,dailyRates.Max())),(long)Math.Round(high/Math.Min(perToken,dailyRates.Min())),samples.Count,false)
            {Reason=$"按已记录调用组成估算 · {samples.Count} 个额度区间 / 该模型 {group.Count()} 条调用。模型费率结合订阅模式倍率与实际额度下降；不是官方 Token 余额。缓存、长上下文、跨设备及未记录的模式会影响结果。"};
        }
        return result;
    }

    internal static double? IncludedWeightPerPoint(TokenUsageRow[] rows, IReadOnlyList<QuotaHistoryEntry> history, QuotaWindow window, DateTimeOffset observed)
    {
        var samples = CalibrationSamples(rows, history, window, observed, included: true);
        return samples.Count == 0 ? null : Median(samples.Select(s => s.Rate));
    }

    public static double? CreditsPerPoint(TokenUsageRow[] rows,IReadOnlyList<QuotaHistoryEntry> history,QuotaWindow window,DateTimeOffset observed)
    {
        var samples=CalibrationSamples(rows,history,window,observed);
        return samples.Count==0 ? null : Median(samples.Select(s=>s.Rate));
    }

    private static double Median(IEnumerable<double> values){var a=values.Order().ToArray();return (a[(a.Length-1)/2]+a[a.Length/2])/2;}

    private static List<(double Rate,double Low,double High)> CalibrationSamples(TokenUsageRow[] rows,IReadOnlyList<QuotaHistoryEntry> history,QuotaWindow window,DateTimeOffset observed,bool included=false)
    {
        var samples=new List<(double Rate,double Low,double High)>();
        QuotaHistoryEntry? anchor=null;int? previous=null;
        var weighted=rows.Select(row=>(Row:row,Cost:included ? IncludedWeight(row) : Credits(row))).OrderBy(item=>item.Row.Timestamp).ToArray();
        var points=QuotaObservations.StableWeeklyBalances(history.Append(new(observed,null,window.RemainingPercent,null,window.ResetsAt,"current",AccountScope:history.LastOrDefault(point=>point.AccountScope is not null)?.AccountScope)))
            .Where(p=>p.WeeklyObservedAt<=observed && p.WeeklyResetsAt is {} reset && Math.Abs((reset-window.ResetsAt).TotalMinutes)<=30 && p.WeeklyRemainingPercent is not null); // Already ordered and deduplicated.
        var cursor=0;
        foreach(var point in points)
        {
            if(anchor is null || point.WeeklyRemainingPercent>previous)anchor=point;
            previous=point.WeeklyRemainingPercent;
            var drop=anchor.WeeklyRemainingPercent!.Value-point.WeeklyRemainingPercent!.Value;
            if(drop<3 || point.WeeklyObservedAt-anchor.WeeklyObservedAt<TimeSpan.FromMinutes(15))continue;
            while(cursor<weighted.Length && weighted[cursor].Row.Timestamp<=anchor.WeeklyObservedAt)cursor++;
            var first=cursor;
            while(cursor<weighted.Length && weighted[cursor].Row.Timestamp<=point.WeeklyObservedAt)cursor++;
            double? credits=0;
            for(int i=first;i<cursor && credits.HasValue;i++)credits+=weighted[i].Cost;
            if(credits is >0) samples.Add((credits.Value/drop,credits.Value/(drop+1),credits.Value/(drop-1)));
            anchor=point;
        }
        return samples;
    }
}
