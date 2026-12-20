using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CodexGuardian.Core.ForecastingV2;

/// <summary>Creates an immutable, strictly as-of view. It does not infer collection coverage.</summary>
public static class EvidenceBuilder
{
    public static EvidenceView Build(ForecastInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Scope);
        if (string.IsNullOrWhiteSpace(input.Scope.Account) || string.IsNullOrWhiteSpace(input.Scope.Bucket))
            throw new ArgumentException("An explicit account and quota bucket are required.", nameof(input));

        var now = input.Now;
        // Select the version first, then hide future/uncompleted fields in that version.
        // Selecting a finished version before filtering AvailableAt would leak final Tokens.
        var calls = input.Calls.Where(c => SameScope(c.Scope, input.Scope) && c.AvailableAt <= now &&
                !string.IsNullOrWhiteSpace(c.RequestId))
            .GroupBy(c => c.RequestId, StringComparer.Ordinal)
            .Select(g => g.OrderBy(c => c.Revision).ThenBy(c => c.AvailableAt).Last())
            .Select(c => VisibleCall(c, now)).OfType<CallEvent>()
            .OrderBy(c => c.StartedAt ?? c.CompletedAt ?? c.AvailableAt)
            .ThenBy(c => c.RequestId, StringComparer.Ordinal).ToArray();

        var quotas = input.Quotas.Where(q => SameScope(q.Scope, input.Scope) &&
                q.AvailableAt <= now && q.ObservedAt <= now && double.IsFinite(q.Remaining) &&
                q.Remaining is >= 0 and <= 100 && double.IsFinite(q.RoundingHalfWidth) &&
                q.RoundingHalfWidth is >= 0 and <= 100)
            .GroupBy(q => q.ObservedAt)
            .Select(g => g.OrderBy(q => q.AvailableAt).Last())
            .OrderBy(q => q.ObservedAt).ToArray();

        var coverage = input.Coverage.Where(c => SameScope(c.Scope, input.Scope) &&
                c.AvailableAt <= now && c.From < now && c.To > c.From)
            .Select(c => c with { To = c.To < now ? c.To : now })
            .Where(c => c.To > c.From).OrderBy(c => c.From).ToArray();
        // A known future-effective price is usable for a future scenario. A future-known
        // price is not usable even when its EffectiveFrom has been backdated.
        var rates = input.Rates.Where(r => r.KnownAt <= now).ToArray();
        var epochs = SplitEpochs(input.Scope, quotas);
        var last = epochs.Count > 0 ? epochs[^1] : null;
        var epoch = last is null ? null : new EpochInfo(last.Key, last.StartedAt,
            last.Quotas[^1].ResetsAt, last.Quotas[^1], last.Restored);
        var visibleInput = input with { Calls = calls, Quotas = quotas, Coverage = coverage, Rates = rates,
            Anchor = input.Anchor is { } a && (a.CreatedAt > now || a.IdentityKnownAt > now ||
                !SameScope(a.Scope, input.Scope)) ? null : input.Anchor };
        return new(visibleInput, calls, quotas, coverage, rates, epoch);
    }

    private static CallEvent? VisibleCall(CallEvent call, DateTimeOffset now)
    {
        if (call.StartedAt > now) return null;
        var completed = call.CompletedAt is { } at && at <= now &&
            (call.StartedAt is null || at >= call.StartedAt) ? call.CompletedAt : null;
        var state = call.State;
        if (completed is not null && (state is CallState.Unknown or CallState.Running)) state = CallState.Completed;
        if (completed is null && call.CompletedAt > now && state == CallState.Completed)
            state = call.StartedAt is null ? CallState.Unknown : CallState.Running;
        var slices = call.MeterSlices.Where(s => s.AvailableAt <= now && s.From <= s.To && s.To <= now)
            .OrderBy(s => s.From).ThenBy(s => s.To).ToArray();
        return call with { CompletedAt = completed, Tokens = completed is null ? null : call.Tokens,
            MeterSlices = slices, State = state };
    }

    internal static bool SameScope(ScopeKey? left, ScopeKey right) => left is not null &&
        string.Equals(left.Account, right.Account, StringComparison.Ordinal) &&
        string.Equals(left.Bucket, right.Bucket, StringComparison.Ordinal);

    internal static IReadOnlyList<ObservedEpoch> SplitEpochs(ScopeKey scope, IReadOnlyList<QuotaSample> quotas)
    {
        var result = new List<ObservedEpoch>();
        List<QuotaSample>? current = null;
        QuotaSample? previous = null;
        var usedIdentities = new HashSet<string>(StringComparer.Ordinal);
        string? blockKey = null;
        DateTimeOffset? relatedDeadline = null;
        foreach (var q in quotas)
        {
            var resetChanged = previous is not null && previous.ResetsAt != q.ResetsAt;
            var rise = previous is not null && q.Remaining - previous.Remaining >
                previous.RoundingHalfWidth + q.RoundingHalfWidth + 1e-9;
            var restored = q.ExplicitRestore || (!resetChanged && rise);
            if (previous is null || resetChanged || restored)
            {
                // A refill/early deadline change is an intervention in the existing
                // observation block. Only after every related official deadline has
                // elapsed can a newly observed window start another block. This is
                // conservative visible grouping, not proof of statistical independence.
                if (blockKey is null || (resetChanged && q.ObservedAt >= relatedDeadline))
                {
                    blockKey = ScopePart(scope.Account) + ScopePart(scope.Bucket) + "block:" +
                        q.ResetsAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);
                    relatedDeadline = q.ResetsAt;
                }
                else if (q.ResetsAt > relatedDeadline) relatedDeadline = q.ResetsAt;
                // A normal epoch key does not depend on the earliest received sample: a late
                // ordinary observation must not reset today's frozen budget. A detected
                // restoration needs its own identity even when the official deadline is unchanged.
                var identity = ScopePart(scope.Account) + ScopePart(scope.Bucket) +
                    q.ResetsAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);
                if (restored) identity += ":restore:" + q.ObservedAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);
                if (!usedIdentities.Add(identity))
                {
                    // A deadline that changes away and later changes back is still a new
                    // observed segment, not a return to the former budget ledger.
                    identity += ":transition:" + q.ObservedAt.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);
                    usedIdentities.Add(identity);
                }
                current = new List<QuotaSample>();
                // This is a conservative evidence boundary, not an inferred actual reset instant.
                var started = previous is null && !restored ? (DateTimeOffset?)null : q.ObservedAt;
                result.Add(new(identity, blockKey, started, restored, current));
            }
            current!.Add(q);
            previous = q;
        }
        return result;
    }

    private static string ScopePart(string value) => value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value + ":";

    internal static DateTimeOffset Shift(DateTimeOffset at, double minutes)
    {
        try { return at.AddMinutes(minutes); }
        catch (ArgumentOutOfRangeException) { return minutes < 0 ? DateTimeOffset.MinValue : DateTimeOffset.MaxValue; }
    }
}

internal sealed record ObservedEpoch(string Key, string BlockKey, DateTimeOffset? StartedAt, bool Restored,
    IReadOnlyList<QuotaSample> Quotas);

/// <summary>
/// Calibrates quota-points per explicit relative weight. No API-dollar conversion or built-in
/// model/service price is supplied. Historical attribution never reads SelectedMode.
/// </summary>
public static class QuotaCostCalibration
{
    private sealed record WeightedPiece(CallEvent Call, DateTimeOffset From, DateTimeOffset To,
        DateTimeOffset AvailableAt, TokenShape Tokens, RateVersion Rate, double Weight);
    private sealed record Sample(string Mode, string Unit, string Block, DateTimeOffset End,
        double Lower, double Center, double Upper);
    private enum Failure { None, Skip, Extend }

    public static string Key(ModeKey mode) => Canonical(mode.Model) + "|" + Canonical(mode.Service);

    public static CalibrationResult Fit(EvidenceView evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        var options = evidence.Input.Options;
        var minimumIntervals = Math.Max(3, options.MinimumCostIntervals);
        var minimumDrop = Math.Max(0, options.MinimumCalibrationDrop);
        var minimumMinutes = Math.Max(1, options.MinimumCalibrationMinutes);
        var guard = Math.Max(0, options.TimingGuardMinutes);
        var historyFrom = EvidenceBuilder.Shift(evidence.Input.Now, -1440d * Math.Max(1, options.HistoryDays));
        var notes = new HashSet<string>(StringComparer.Ordinal);
        var samples = new List<Sample>();
        var charges = new List<HistoricalCharge>();
        var acceptedCycles = new HashSet<string>(StringComparer.Ordinal);
        var acceptedIntervals = 0;
        if (guard > 0)
            notes.Add($"边界±{guard}分钟是时序敏感性假设，不是官方上报延迟保证；边界仍有潜在消耗的区间不参与校准。");
        if (EvidenceBuilder.SplitEpochs(evidence.Input.Scope, evidence.Quotas).Any(e => e.Restored))
            notes.Add("明确恢复或超过取整误差的余额上升已建立新epoch；StartedAt是首次确认新段的观测边界，不是猜测的真实恢复时刻。");
        notes.Add("周期计数将同一官方截止时间下的恢复、相关期限尚未过去时的期限更改合为一组；这是当时可见的周期分组，不保证统计独立。");
        if (evidence.Calls.Any(c => c.Tokens?.CacheWrite > 0 || c.MeterSlices.Any(s => s.Tokens.CacheWrite > 0)))
            notes.Add("缓存写Token按声明属于非缓存输入；必须提供CacheWritePerMillion并替换对应输入成本。缺少该价格或声明与此包含关系冲突时保持未知，不重复相加。");

        foreach (var epoch in EvidenceBuilder.SplitEpochs(evidence.Input.Scope, evidence.Quotas))
        {
            var points = epoch.Quotas.Where(q => q.ObservedAt >= historyFrom).ToArray();
            if (points.Length < 2) continue;
            var anchor = points[0];
            foreach (var end in points.Skip(1))
            {
                if (anchor.ObservedAt >= anchor.ResetsAt || end.ObservedAt >= end.ResetsAt)
                {
                    notes.Add("官方重置时刻之后仍属于旧窗口的观测未用于校准。");
                    anchor = end;
                    continue;
                }
                if (IsCensored(anchor) || IsCensored(end))
                {
                    notes.Add("余额接近0或明确耗尽的区间受到需求删失，未用于费用校准或精确任务归属。");
                    anchor = end;
                    continue;
                }
                var drop = anchor.Remaining - end.Remaining;
                var rounding = anchor.RoundingHalfWidth + end.RoundingHalfWidth;
                if (drop < minimumDrop || drop <= rounding ||
                    (end.ObservedAt - anchor.ObservedAt).TotalMinutes < minimumMinutes) continue;

                var left = EvidenceBuilder.Shift(anchor.ObservedAt, -guard);
                var right = EvidenceBuilder.Shift(end.ObservedAt, guard);
                if (guard > 0 && PotentialConsumption(evidence.Calls, left,
                        EvidenceBuilder.Shift(anchor.ObservedAt, guard)))
                {
                    notes.Add("校准起点的时序敏感性窗口仍有潜在消耗，已跳过该起点。");
                    anchor = end;
                    continue;
                }
                if (guard > 0 && PotentialConsumption(evidence.Calls,
                        EvidenceBuilder.Shift(end.ObservedAt, -guard), right))
                {
                    notes.Add("校准终点仍有潜在消耗，保留锚点并等待更晚的安静观测。");
                    continue;
                }
                if (!Covered(evidence.Coverage, left, right, out var coverageAvailableAt))
                {
                    notes.Add("缺少当时已知的全账号连续采集覆盖；官方下降没有被强行分给本地调用。");
                    // A missing prefix will not become sound by extending its right endpoint.
                    anchor = end;
                    continue;
                }

                var failure = IntervalPieces(evidence, anchor.ObservedAt, end.ObservedAt,
                    out var pieces, out var reason);
                if (failure != Failure.None)
                {
                    notes.Add(reason);
                    if (failure == Failure.Skip) anchor = end;
                    continue;
                }
                var weight = pieces.Sum(p => p.Weight);
                var units = pieces.Where(p => p.Weight > 0).Select(p => p.Rate.WeightUnit)
                    .Distinct(StringComparer.Ordinal).ToArray();
                if (pieces.Count == 0 || !double.IsFinite(weight) || weight <= 0 || units.Length != 1)
                {
                    notes.Add(units.Length > 1 ? "同一区间的相对权重单位不一致，未混合校准。" :
                        "官方下降缺少可解释的正用量权重，未将未知消耗当成零或分摊给其他请求。");
                    anchor = end;
                    continue;
                }

                var lowDrop = Math.Max(0, drop - rounding);
                var highDrop = drop + rounding;
                var lowFactor = lowDrop / weight;
                var centerFactor = drop / weight;
                var highFactor = highDrop / weight;
                if (!double.IsFinite(lowFactor) || !double.IsFinite(centerFactor) || !double.IsFinite(highFactor) ||
                    lowFactor <= 0 || centerFactor < 4 * double.Epsilon || highFactor > double.MaxValue / 4)
                {
                    notes.Add("费用换算因子超出可表示的有效正数范围，区间未用于数值估计。");
                    anchor = end;
                    continue;
                }
                var modes = pieces.Where(p => p.Weight > 0).Select(p => Key(p.Call.Mode))
                    .Distinct(StringComparer.Ordinal).ToArray();
                var mode = modes.Length == 1 ? modes[0] : "";
                samples.Add(new(mode, units[0], epoch.BlockKey, end.ObservedAt, lowFactor, centerFactor, highFactor));
                acceptedIntervals++;
                acceptedCycles.Add(epoch.BlockKey);
                foreach (var piece in pieces)
                {
                    var available = Max(piece.AvailableAt, anchor.AvailableAt, end.AvailableAt,
                        coverageAvailableAt, piece.Rate.KnownAt);
                    var share = piece.Weight / weight;
                    charges.Add(new(piece.Call.RequestId, available, piece.From, piece.To,
                        piece.Call.CompletedAt ?? piece.To, piece.Tokens.Total,
                        new(lowDrop * share, drop * share, highDrop * share), epoch.Key,
                        $"完整观测区间按历史相对费率权重估算分摊；版本{piece.Rate.Version}；非官方逐请求账单"));
                }
                anchor = end;
            }
        }

        var factors = new Dictionary<string, CostFactor>(StringComparer.Ordinal);
        foreach (var group in samples.Where(s => s.Mode.Length > 0).GroupBy(s => s.Mode, StringComparer.Ordinal))
        {
            // Units cannot be mixed, even for an identically named model/service.
            var unit = group.MaxBy(s => s.End)!.Unit;
            var usable = group.Where(s => s.Unit == unit).ToArray();
            if (usable.Length >= minimumIntervals) factors[group.Key] = Summarize(usable, false, unit);
        }
        if (options.AllowPooledCostFallback)
        {
            var modes = evidence.Rates.Select(r => new ModeKey(r.Model, "", r.Service))
                .Concat(evidence.Calls.Select(c => c.Mode)).DistinctBy(Key);
            foreach (var mode in modes)
            {
                if (factors.ContainsKey(Key(mode))) continue;
                var rate = FindRate(evidence, mode, evidence.Input.Now);
                if (rate is null) continue;
                var pool = samples.Where(s => s.Unit == rate.WeightUnit).ToArray();
                if (pool.Length < minimumIntervals) continue;
                factors[Key(mode)] = Summarize(pool, true, rate.WeightUnit);
            }
            if (factors.Values.Any(f => f.Pooled))
                notes.Add("已显式启用跨模型/服务借用校准；Pooled范围仅是更宽的敏感性假设，不是该模式独立校准或概率区间。");
        }
        if (factors.Count == 0)
            notes.Add($"没有模式满足至少{minimumIntervals}个完整费用区间；未来费用保持未知，已有完整区间的历史估算归属仍可保留。");
        if (samples.Any(s => s.Mode.Length == 0))
            notes.Add("混合模型/服务区间只能形成区间归属估算；未在默认模式下据此解出各模型独立换算率。");
        if (charges.Count > 0)
            notes.Add("历史归属区间包含快照取整误差；请求间分摊依赖声明的相对费率，不能证明逐请求真实额度成本。");
        return new(factors, charges.OrderBy(c => c.From).ThenBy(c => c.To)
            .ThenBy(c => c.RequestId, StringComparer.Ordinal).ToArray(), notes.Order(StringComparer.Ordinal).ToArray(),
            acceptedIntervals, acceptedCycles.Count);
    }

    public static AmountBand Price(EvidenceView evidence, CalibrationResult calibration, ModeKey mode,
        TokenShape shape, DateTimeOffset at)
    {
        var rate = FindRate(evidence, mode, at);
        var weight = rate is null ? null : Weight(rate, shape);
        if (weight is null || !calibration.Factors.TryGetValue(Key(mode), out var factor) ||
            (factor.Pooled && !evidence.Input.Options.AllowPooledCostFallback) ||
            !SameUnit(factor, rate!.WeightUnit) || factor.Intervals < Math.Max(3, evidence.Input.Options.MinimumCostIntervals) ||
            !double.IsFinite(factor.Lower) || !double.IsFinite(factor.Center) || !double.IsFinite(factor.Upper) ||
            factor.Lower <= 0 || factor.Center < factor.Lower || factor.Upper < factor.Center)
            return new(0, null, null);
        var lower = weight.Value * factor.Lower;
        var center = weight.Value * factor.Center;
        var upper = weight.Value * factor.Upper;
        return double.IsFinite(lower) && double.IsFinite(center) && double.IsFinite(upper) &&
            lower >= 0 && center >= lower && upper >= center ? new(lower, center, upper) : new(0, null, null);
    }

    public static double? ReferenceWeight(EvidenceView evidence, ModeKey mode, TokenShape shape, DateTimeOffset at)
    {
        var rate = FindRate(evidence, mode, at);
        return rate is null ? null : Weight(rate, shape);
    }

    /// <summary>
    /// For historical or metered Tokens located only within a time span. A version change
    /// inside the span cannot be resolved by applying the price at its completion time.
    /// The caller may instead pass actual smaller meter slices when they are available.
    /// </summary>
    public static AmountBand PriceSpan(EvidenceView evidence, CalibrationResult calibration, ModeKey mode,
        TokenShape shape, DateTimeOffset from, DateTimeOffset to) =>
        RateForSpan(evidence, mode, from, to) is null ? new(0, null, null) : Price(evidence, calibration, mode, shape, from);

    private static CostFactor Summarize(IReadOnlyList<Sample> samples, bool pooled, string unit)
    {
        var ordered = samples.Select(s => s.Center).Order().ToArray();
        var center = ordered[(ordered.Length - 1) / 2] / 2 + ordered[ordered.Length / 2] / 2;
        // Small samples and timing/systematic uncertainty do not justify tight limits.
        // These explicit multipliers are scenario sensitivities, never confidence levels.
        var lower = Math.Min(samples.Min(s => s.Lower), center * (pooled ? .25 : .5));
        var upper = Math.Max(samples.Max(s => s.Upper), center * (pooled ? 4 : 2));
        var basis = "unit=" + Uri.EscapeDataString(unit) + ";" +
            (pooled ? "显式跨模式借用；中位数与宽敏感性范围" : "同模型同服务纯区间；中位数与宽敏感性范围");
        return new(lower, center, upper, samples.Count,
            samples.Select(s => s.Block).Distinct(StringComparer.Ordinal).Count(), basis, pooled);
    }

    private static bool SameUnit(CostFactor factor, string unit) =>
        factor.Basis.StartsWith("unit=" + Uri.EscapeDataString(unit) + ";", StringComparison.Ordinal);

    private static Failure IntervalPieces(EvidenceView evidence, DateTimeOffset from, DateTimeOffset to,
        out List<WeightedPiece> pieces, out string reason)
    {
        pieces = new List<WeightedPiece>();
        reason = "";
        foreach (var call in evidence.Calls)
        {
            if (StoppedBy(call) <= from || call.StartedAt > to ||
                (call.StartedAt == to && call.CompletedAt != to)) continue;
            if (call.Tokens is { Valid: false })
                return Failed(Failure.Skip, "调用Token计数不符合已声明的包含关系，相关区间未校准。", out reason);
            if (!ValidSlices(call))
                return Failed(Failure.Skip, "计量片段重叠、越界或计数冲突，相关区间保持未知。", out reason);
            if (call.Tokens is { Valid: true, Total: 0 }) continue;

            var exhaustive = ExhaustivelyMetered(call);
            var contained = call.StartedAt is { } start && start >= from && call.CompletedAt is { } end && end <= to;
            if (!exhaustive && contained && call.Tokens is { } total)
            {
                if (!AddPiece(evidence, call, call.StartedAt!.Value, call.CompletedAt!.Value,
                        call.AvailableAt, total, pieces))
                    return Failed(Failure.Skip, "缺少明确模型/服务/有效费率，或整笔调用跨费率变化而无法定位Token；区间未校准。", out reason);
                continue;
            }

            var relevant = call.MeterSlices.Where(s => Intersects(s.From, s.To, from, to)).ToArray();
            if (relevant.Any(s => s.From < from))
                return Failed(Failure.Skip, "计量片段跨越校准起点，不能把该片段Token强行分到起点之后。", out reason);
            if (relevant.Any(s => s.To > to))
                return Failed(Failure.Extend, "计量片段跨越校准终点，等待更晚观测，不按完成时间硬切消耗。", out reason);
            if (!exhaustive)
            {
                var overlapFrom = call.StartedAt is { } began && began > from ? began : from;
                var stopped = StoppedBy(call);
                var overlapTo = stopped < to ? stopped : to;
                if (!MeterCovers(relevant, overlapFrom, overlapTo))
                {
                    var canExtend = call.StartedAt >= from && stopped > to;
                    return Failed(canExtend ? Failure.Extend : Failure.Skip,
                        "有未完成、缺少开始时刻或跨区间且无连续计量的调用；其最终Token没有倒灌或被按时长猜分。", out reason);
                }
            }
            foreach (var slice in relevant)
                if (!AddPiece(evidence, call, slice.From, slice.To, Max(call.AvailableAt, slice.AvailableAt), slice.Tokens, pieces))
                    return Failed(Failure.Skip, "计量片段缺少可适用的明确费率，整个官方下降区间未强行归属。", out reason);
        }
        return Failure.None;
    }

    private static bool AddPiece(EvidenceView evidence, CallEvent call, DateTimeOffset from, DateTimeOffset to,
        DateTimeOffset availableAt, TokenShape tokens, List<WeightedPiece> result)
    {
        if (tokens.Valid && tokens.Total == 0) return true;
        var rate = RateForSpan(evidence, call.Mode, from, to);
        var weight = rate is null ? null : Weight(rate, tokens);
        if (rate is null || weight is null) return false;
        result.Add(new(call, from, to, availableAt, tokens, rate, weight.Value));
        return true;
    }

    private static RateVersion? FindRate(EvidenceView evidence, ModeKey mode, DateTimeOffset at)
    {
        if (!Explicit(mode.Model) || !Explicit(mode.Service)) return null;
        // Choose the newest effective version first. An expired/invalid new version
        // must not silently fall back to an older open-ended version.
        var rate = evidence.Rates.Where(r => r.KnownAt <= evidence.Input.Now && r.EffectiveFrom <= at &&
                Canonical(r.Model) == Canonical(mode.Model) && Canonical(r.Service) == Canonical(mode.Service))
            .OrderBy(r => r.EffectiveFrom).ThenBy(r => r.KnownAt).ThenBy(r => r.Version, StringComparer.Ordinal).LastOrDefault();
        if (rate is null || (rate.EffectiveTo is { } until && at >= until) || !ValidRate(rate)) return null;
        return rate;
    }

    private static RateVersion? RateForSpan(EvidenceView evidence, ModeKey mode, DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from) return null;
        var rate = FindRate(evidence, mode, from);
        if (rate is null || to == from) return rate;
        var last = FindRate(evidence, mode, to.AddTicks(-1));
        if (last != rate) return null;
        var boundaries = evidence.Rates.Where(r => Canonical(r.Model) == Canonical(mode.Model) &&
                Canonical(r.Service) == Canonical(mode.Service))
            .SelectMany(r => r.EffectiveTo is { } until ? new[] { r.EffectiveFrom, until } : new[] { r.EffectiveFrom })
            .Where(t => t > from && t < to).Distinct();
        return boundaries.Any(t => FindRate(evidence, mode, t) != rate) ? null : rate;
    }

    private static bool ValidRate(RateVersion r) => Explicit(r.Model) && Explicit(r.Service) &&
        !string.IsNullOrWhiteSpace(r.Version) && !string.IsNullOrWhiteSpace(r.WeightUnit) &&
        !string.IsNullOrWhiteSpace(r.Evidence) &&
        (r.EffectiveTo is null || r.EffectiveTo > r.EffectiveFrom) &&
        double.IsFinite(r.InputPerMillion) && r.InputPerMillion >= 0 &&
        double.IsFinite(r.CachedPerMillion) && r.CachedPerMillion >= 0 &&
        double.IsFinite(r.OutputPerMillion) && r.OutputPerMillion >= 0 &&
        double.IsFinite(r.ExplicitServiceMultiplier) && r.ExplicitServiceMultiplier > 0 &&
        (r.CacheWritePerMillion is null || double.IsFinite(r.CacheWritePerMillion.Value) && r.CacheWritePerMillion >= 0);

    private static double? Weight(RateVersion rate, TokenShape shape)
    {
        if (!shape.Valid) return null;
        // TokenShape declares writes inside non-cached Input. A separate write price
        // replaces that part of input; it is never added to already charged input.
        if (shape.CacheWrite > 0 && (!rate.CacheWriteIncludedInInput || rate.CacheWritePerMillion is null)) return null;
        var ordinary = shape.Input - shape.Cached - shape.CacheWrite;
        var weighted = (ordinary * rate.InputPerMillion + shape.Cached * rate.CachedPerMillion +
            shape.CacheWrite * (rate.CacheWritePerMillion ?? rate.InputPerMillion) +
            shape.Output * rate.OutputPerMillion) / 1_000_000d * rate.ExplicitServiceMultiplier;
        return double.IsFinite(weighted) && weighted >= 0 ? weighted : null;
    }

    private static bool ValidSlices(CallEvent call)
    {
        // There is no slice identity in this DTO. Ambiguous duplicate deltas must
        // be repaired by the adapter, not silently deduplicated or charged twice.
        if (call.MeterSlices.Distinct().Count() != call.MeterSlices.Count) return false;
        DateTimeOffset? previousEnd = null;
        foreach (var slice in call.MeterSlices)
        {
            if (!slice.Tokens.Valid || slice.To < slice.From || slice.From < call.StartedAt ||
                slice.To > StoppedBy(call) || (previousEnd is { } end && slice.From < end)) return false;
            previousEnd = slice.To;
        }
        if (call.Tokens is not { Valid: true } total) return true;
        return Sum(call.MeterSlices, t => t.Input) <= total.Input &&
            Sum(call.MeterSlices, t => t.Cached) <= total.Cached &&
            Sum(call.MeterSlices, t => t.CacheWrite) <= total.CacheWrite &&
            Sum(call.MeterSlices, t => t.Output) <= total.Output &&
            Sum(call.MeterSlices, t => t.Reasoning) <= total.Reasoning &&
            Sum(call.MeterSlices, t => t.Total) <= total.Total;
    }

    private static bool ExhaustivelyMetered(CallEvent call) => call.Tokens is { Valid: true } total &&
        call.MeterSlices.Count > 0 && Sum(call.MeterSlices, t => t.Input) == total.Input &&
        Sum(call.MeterSlices, t => t.Cached) == total.Cached && Sum(call.MeterSlices, t => t.CacheWrite) == total.CacheWrite &&
        Sum(call.MeterSlices, t => t.Output) == total.Output && Sum(call.MeterSlices, t => t.Reasoning) == total.Reasoning &&
        Sum(call.MeterSlices, t => t.Total) == total.Total;

    private static decimal Sum(IEnumerable<MeterSlice> slices, Func<TokenShape, long> selector) =>
        slices.Sum(s => (decimal)selector(s.Tokens));

    private static bool MeterCovers(IReadOnlyList<MeterSlice> slices, DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from) return false;
        if (to == from) return slices.Any(s => s.From == from && s.To == to);
        var cursor = from;
        foreach (var slice in slices.OrderBy(s => s.From))
        {
            if (slice.To <= cursor) continue;
            if (slice.From > cursor) return false;
            cursor = slice.To;
            if (cursor >= to) return true;
        }
        return false;
    }

    private static bool PotentialConsumption(IReadOnlyList<CallEvent> calls, DateTimeOffset from, DateTimeOffset to)
    {
        foreach (var call in calls)
        {
            if (call.Tokens is { Valid: true, Total: 0 }) continue;
            if (ValidSlices(call) && ExhaustivelyMetered(call))
            {
                if (call.MeterSlices.Any(s => s.Tokens.Total > 0 && Intersects(s.From, s.To, from, to))) return true;
                continue;
            }
            var start = call.StartedAt ?? DateTimeOffset.MinValue;
            var end = StoppedBy(call);
            if (Intersects(start, end, from, to)) return true;
        }
        return false;
    }

    private static bool Covered(IReadOnlyList<CoverageSpan> spans, DateTimeOffset from, DateTimeOffset to,
        out DateTimeOffset availableAt)
    {
        var cursor = from;
        availableAt = DateTimeOffset.MinValue;
        foreach (var span in spans.Where(s => s.AllAccountCalls && s.To > from && s.From < to).OrderBy(s => s.From))
        {
            if (span.To <= cursor) continue;
            if (span.From > cursor) return false;
            cursor = span.To;
            if (span.AvailableAt > availableAt) availableAt = span.AvailableAt;
            if (cursor >= to) return true;
        }
        return cursor >= to;
    }

    private static bool Intersects(DateTimeOffset from, DateTimeOffset to, DateTimeOffset left, DateTimeOffset right) =>
        from == to ? from > left && from <= right : from < right && to > left;
    private static bool IsCensored(QuotaSample q) => q.ExplicitExhausted || q.Remaining <= q.RoundingHalfWidth;
    // A terminal state with no exact end timestamp proves only that the task had
    // stopped by AvailableAt. It does not invent a precise consumption end time.
    private static DateTimeOffset StoppedBy(CallEvent call) => call.CompletedAt ??
        (call.State is CallState.Cancelled or CallState.Failed or CallState.Completed ? call.AvailableAt : DateTimeOffset.MaxValue);
    private static string Canonical(string? value) => value?.Trim().ToLowerInvariant() ?? "";
    private static bool Explicit(string? value) => Canonical(value) is not "" and not "unknown" and not "unspecified" and not "null";
    private static DateTimeOffset Max(params DateTimeOffset[] values) => values.Max();
    private static Failure Failed(Failure failure, string message, out string reason) { reason = message; return failure; }
}
