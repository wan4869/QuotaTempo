using CodexGuardian.Core.ForecastingV2;

namespace CodexGuardian.App;

public sealed record ForecastPanelState(string Balance,string Exhaustion,string Risk,
    string TodayRecordedTokens,string AdditionalBudget,string InitialBudgetExcess,
    string Basis,IReadOnlyList<ForecastPoint> Series,IReadOnlyList<string> Notes)
{
    public bool BudgetBlocked { get; init; }
}

public static class ForecastPresenter
{
    public static ForecastPanelState Present(ForecastOutput output,long recordedTodayTokens,bool budgetBlocked=false)
    {
        var balance=output.CurrentBalance?.Center is {} r
            ? Localization.Pick($"当前估计余 {r:0.#}%",$"Estimated current balance {r:0.#}%")
            : output.Epoch is {} epoch ? Localization.Pick($"最后观测 {epoch.Latest.Remaining:0.#}% · {Local(epoch.Latest.ObservedAt)}",
                $"Last observed {epoch.Latest.Remaining:0.#}% · {Local(epoch.Latest.ObservedAt)}")
                : Localization.Pick("暂无官方周额度","No official weekly quota");
        var exhaustion=output.Status switch
        {
            ForecastStatus.AwaitingReset=>Localization.Pick("等待重置确认","Awaiting reset confirmation"),
            ForecastStatus.StaleSnapshot=>Localization.Pick("等待更新额度","Awaiting fresh quota"),
            _=>output.Risk==RiskGrade.Exhausted ? Localization.Pick("已确认耗尽","Confirmed exhausted")
                : output.CentralExhaustionAt is {} at ? Local(at)
                : output.CentralLastsUntilReset==true ? Localization.Pick("预计可用至重置","Expected to last until reset")
                : Localization.Pick("证据不足，暂不估算","Insufficient evidence")
        };
        var risk=output.Risk switch
        {
            RiskGrade.Low=>Localization.Pick("压力场景下仍可维持","Sufficient in the stress scenario"),
            RiskGrade.Watch=>Localization.Pick("压力场景可能提前耗尽","May run out in the stress scenario"),
            RiskGrade.High=>Localization.Pick("中心场景预计提前耗尽","Expected to run out in the central scenario"),
            RiskGrade.Exhausted=>Localization.Pick("已有明确耗尽证据","Explicit exhaustion evidence"),
            _=>Localization.Pick("风险未定","Risk undetermined")
        };
        if(output.Basis=="quota-observation")risk=output.Risk switch
        {
            RiskGrade.Low=>Localization.Pick("按历史作息，预计可用至重置","Historical activity is expected to last until reset"),
            RiskGrade.Watch=>Localization.Pick("预计可到重置，高强度使用需留意","Expected to reach reset; watch higher usage"),
            RiskGrade.High=>Localization.Pick("按历史作息，预计重置前用完","Historical activity is expected to run out before reset"),
            _=>Localization.Pick("等待连续额度记录","Waiting for continuous quota observations")
        };
        var budget=output.Budget;
        var additional=budget?.RecommendedAdditionalTokens is {} tokens
            ? NumberDisplay.Format(tokens)+" Token"
            : budgetBlocked ? Localization.Pick("预算基准待核对，暂不估算","Budget estimate paused pending baseline review")
            : output.Status==ForecastStatus.StaleSnapshot ? Localization.Pick("离线 · 等待最新额度","Offline · waiting for current quota")
            : output.Status==ForecastStatus.AwaitingReset ? Localization.Pick("等待重置后的额度","Waiting for quota after reset")
            : budget is null ? Localization.Pick("额度记录不足，暂不估算","Not enough quota history for an estimate")
            : Localization.Pick("当前模型暂无 Token 换算记录","No Token conversion records for this model");
        var excess=budget?.AttributionComplete==true && budget.TokensBeyondFrozenAnchor is {} beyond
            ? NumberDisplay.Format(beyond)+" Token"
            : Localization.Pick("超额归属待确认","Excess attribution unavailable");
        var basis=output.Basis=="quota-observation"
            ? Localization.Pick("按历史活跃时段与工作强度预测 · Token 按当前模型估算", "Forecast from historical activity and working intensity · Token estimate for the current model")
            : Localization.Pick("负载情景预测，不是概率或使用保证。","Workload scenarios, not probabilities or guarantees.");
        if(budget is not null)basis=Localization.Pick($"初始建议自 {Local(budget.ProposedAnchor.CreatedAt)} 起 · ",
            $"Initial suggestion from {Local(budget.ProposedAnchor.CreatedAt)} · ")+basis;
        if(output.StressExhaustionAt is {} stress && output.Risk!=RiskGrade.Unknown)
            basis+=Localization.Pick($" 压力场景 {Local(stress)} 用完。",$" Stress scenario runs out at {Local(stress)}.");
        return new(balance,exhaustion,risk,NumberDisplay.Format(recordedTodayTokens),additional,excess,basis,output.Points,output.Notes)
            { BudgetBlocked = budgetBlocked };
    }
    private static string Local(DateTimeOffset at)=>at.ToOffset(BeijingClock.Offset).ToString("MM-dd HH:mm",System.Globalization.CultureInfo.InvariantCulture)+"";
}
