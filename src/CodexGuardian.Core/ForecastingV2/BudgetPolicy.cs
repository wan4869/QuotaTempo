using System;
using System.Collections.Generic;
using System.Linq;

namespace CodexGuardian.Core.ForecastingV2;

public static class BudgetPolicy
{
    // Additional means NEW work from now, excluding already-running tasks.
    internal static TodayBudget? Calculate(EvidenceView view, CalibrationResult calibration, AmountBand current,
        IReadOnlyList<DemandStep> steps, IReadOnlyList<AmountBand> newQuota, IReadOnlyList<AmountBand> running,
        IReadOnlyList<CallEvent> completed)
    {
        var input = view.Input;
        var epoch = view.Epoch!;
        var resolvedAnchor = JsonBudgetAnchorStore.ResolveCandidates(input.Anchor is { } supplied
            ? new[] { supplied } : Array.Empty<BudgetAnchor>(), input.Scope, epoch, BeijingClock.Date(input.Now), input.Now);
        if (resolvedAnchor.Blocked) return null;
        if (current.Center is not { } remaining || !double.IsFinite(remaining)) return null;
        var runningTotal = Bands.Sum(running);
        if (runningTotal.Center is not { } committed) return null;
        var midnight = BeijingClock.Midnight(input.Now);
        var todayEnd = Bands.Min(midnight.AddDays(1), epoch.Deadline);
        var sameDayReset = epoch.Deadline <= midnight.AddDays(1);
        var allNew = Bands.Sum(newQuota);
        var todayDemand = Bands.Zero;
        for (var i = 0; i < steps.Count; i++)
        {
            var f = Bands.OverlapMinutes(steps[i].From, steps[i].To, input.Now, todayEnd) /
                (steps[i].To - steps[i].From).TotalMinutes;
            todayDemand = Bands.Add(todayDemand, Bands.Scale(newQuota[i], f));
        }
        // Release the sensitivity reserve continuously near the official reset. It is not an
        // official minimum balance and may be spent; no automatic pause or card use is performed.
        var hours = Math.Max(0, (epoch.Deadline - input.Now).TotalHours);
        var uncertainty = allNew.Center is { } dc && allNew.Upper is { } du ? Math.Max(0, du - dc) : remaining * .1;
        var buffer = sameDayReset ? 0 : Math.Min(remaining * .15,
            Math.Max(epoch.Latest.RoundingHalfWidth, uncertainty * .25) * Math.Min(1, hours / 24));
        var free = Math.Max(0, remaining - committed - buffer);
        double allowance;
        string allocationReason;
        if (allNew.Center is { } total && todayDemand.Center is { } today && total > 0)
        {
            var later = Math.Max(0, total - today);
            allowance = total <= free ? Math.Max(0, free - later) : free * today / total;
            allocationReason = total <= free
                ? "先留出已有任务和今天之后的中心需求，剩余可用于今天的新任务。"
                : "预计新任务需求超过可分配额度，按今天与以后预计需求比例分配。";
        }
        else
        {
            var share = (todayEnd - input.Now).TotalMinutes / Math.Max(1, (epoch.Deadline - input.Now).TotalMinutes);
            allowance = free * Math.Clamp(share, 0, 1);
            allocationReason = "需求证据不足，暂按剩余北京时间时长分配；这是低证据建议，不是预测今天一定用得完。";
        }
        allowance = Math.Clamp(allowance, 0, Math.Max(0, remaining - committed));
        var anchor = resolvedAnchor.Anchor ?? new BudgetAnchor(input.Scope, epoch.Key,
            BeijingClock.Date(input.Now), input.Now, allowance, input.Revision)
            { OfficialDeadline = epoch.Deadline, IdentityKnownAt = input.Now };
        var recordedToday = RecordedTodayTokens(view);
        var comparison = CompareWithAnchor(view, calibration.Charges, anchor, recordedToday);
        long? extraTokens = null;
        if (input.Scenario == ScenarioMode.ContinueSelection && input.SelectedMode is { } selected &&
            ForecastEngine.RepresentativeShape(completed, selected) is { } shape)
        {
            var rate = QuotaCostCalibration.PriceSpan(view, calibration, selected, shape, input.Now, todayEnd);
            if (rate.Center is > 0) extraTokens = Bands.TokenCount(allowance / rate.Center.Value * 1_000_000d);
        }
        var sum = extraTokens.HasValue && recordedToday <= long.MaxValue - extraTokens.Value
            ? recordedToday + extraTokens.Value : (long?)null;
        var explanation = allocationReason + $" 已有任务预计占用 {committed:0.##} 个百分点；敏感性预留 {buffer:0.##} 个百分点。" +
            "初始建议从其建立时刻起适用于新发起任务，后续建议不会覆盖它；超出初始建议并不等于必须停用。" +
            (extraTokens is null ? " 未来Token建议未知：可能缺少场景/组成/成本证据，或今日区间内存在费率变化。" : "");
        return new(anchor, allowance, extraTokens, recordedToday, sum, comparison.Tokens, comparison.Complete, explanation);
    }

    private static bool ValidAnchor(BudgetAnchor? anchor, EvidenceView view) => anchor is not null &&
        anchor.Scope == view.Input.Scope && anchor.Epoch == view.Epoch!.Key &&
        (anchor.OfficialDeadline is null || anchor.OfficialDeadline == view.Epoch.Deadline) &&
        anchor.LocalDate == BeijingClock.Date(view.Input.Now) && anchor.CreatedAt <= view.Input.Now &&
        (anchor.IdentityKnownAt is null || anchor.IdentityKnownAt <= view.Input.Now) &&
        anchor.CreatedAt >= BeijingClock.Midnight(view.Input.Now) &&
        double.IsFinite(anchor.AllowancePoints) && anchor.AllowancePoints >= 0;

    public static long RecordedTodayTokens(EvidenceView view)
    {
        var today = BeijingClock.Date(view.Input.Now);
        var total = view.Calls.Where(c => c.CompletedAt <= view.Input.Now && c.CompletedAt is { } end &&
            BeijingClock.Date(end) == today && c.Tokens is { Valid: true }).Sum(c => (decimal)c.Tokens!.Total);
        if (total > long.MaxValue) throw new OverflowException("当日Token总数超过Int64范围。");
        return (long)total;
    }

    // The threshold is in quota points; Token come only from the recorded calls themselves.
    // The chronological within-call fraction is an attribution estimate, not metered task billing.
    public static (long? Tokens, bool Complete) CompareWithAnchor(EvidenceView view,
        IReadOnlyList<HistoricalCharge> charges, BudgetAnchor anchor, long? recordedToday = null)
    {
        if (!ValidAnchor(anchor, view)) return (null, false);
        var since = anchor.CreatedAt;
        if (view.Calls.Any(c => c.StartedAt >= since && (c.CompletedAt is null || c.Tokens is not { Valid: true })))
            return (null, false);
        var calls = view.Calls.Where(c => c.CompletedAt > since && c.CompletedAt <= view.Input.Now &&
            BeijingClock.Date(c.CompletedAt!.Value) == anchor.LocalDate).ToArray();
        // A call whose start is unknown cannot be assigned to "new work after this anchor".
        if (calls.Any(c => c.StartedAt is null)) return (null, false);
        calls = calls.Where(c => c.StartedAt >= since).OrderBy(c => c.StartedAt)
            .ThenBy(c => c.CompletedAt).ThenBy(c => c.RequestId, StringComparer.Ordinal).ToArray();
        var complete = Bands.Covers(view.Coverage, since, view.Input.Now, c => c.AllAccountCalls);
        var byRequest = charges.Where(c => c.AvailableAt <= view.Input.Now && c.Epoch == anchor.Epoch)
            .GroupBy(c => c.RequestId).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var orderedPieces = new List<HistoricalCharge>();
        foreach (var call in calls)
        {
            if (call.Tokens is not { Valid: true } tokens || !byRequest.TryGetValue(call.RequestId, out var pieces)) return (null, false);
            // No extrapolation of an unclosed interval and no dropping a missing earlier cost.
            var chargedTokens = pieces.Sum(p => (decimal)p.Tokens);
            if (chargedTokens != tokens.Total || pieces.Any(p => p.Points.Center is null || p.From < since)) return (null, false);
            orderedPieces.AddRange(pieces);
        }
        var ledger = orderedPieces.OrderBy(p => p.From).ThenBy(p => p.To).ThenBy(p => p.RequestId, StringComparer.Ordinal).ToArray();
        if (ledger.Zip(ledger.Skip(1)).Any(p => p.First.To > p.Second.From)) return (null, false);
        double spent = 0, excess = 0;
        foreach (var piece in ledger)
        {
            var points = piece.Points.Center!.Value;
            if (!double.IsFinite(points) || points < 0) return (null, false);
            if (points > 0)
            {
                var fraction = Math.Clamp((spent + points - anchor.AllowancePoints) / points, 0, 1);
                excess += piece.Tokens * fraction;
                spent += points;
            }
        }
        if (!complete) return (null, false);
        var maximum = recordedToday ?? RecordedTodayTokens(view);
        return (Bands.TokenCount(Math.Clamp(excess, 0, maximum)), true);
    }
}
