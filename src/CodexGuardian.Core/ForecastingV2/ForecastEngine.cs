using System;
using System.Collections.Generic;
using System.Linq;

namespace CodexGuardian.Core.ForecastingV2;

public static class ForecastEngine
{
    private sealed record Bin(DateTimeOffset At, WorkSource Source, bool Active, double? Tokens);
    private sealed record Window(DateTimeOffset From, DateTimeOffset To);
    private sealed record Lane(WorkSource Source, Bin[] Bins, CallEvent[] Completed, double DurationMinutes);
    private sealed record ActivityState(double RecentYes, double RecentExposure, bool HasState,
        double Transitions, double NextActive);

    public static ForecastOutput Calculate(ForecastInput input)
    {
        Validate(input.Options);
        var view = EvidenceBuilder.Build(input);
        var epoch = view.Epoch;
        if (epoch is null) return Empty(ForecastStatus.InsufficientEvidence, "没有本账号、此额度桶当时可见的官方周额度。", null);
        if (epoch.Deadline <= input.Now)
            return Empty(ForecastStatus.AwaitingReset, "已到官方重置时刻，等待新快照确认余额和周期。", epoch);
        if ((epoch.Deadline - input.Now).TotalDays > 8)
            return Empty(ForecastStatus.InsufficientEvidence, "周窗口的重置时刻超出可解释范围，需核对输入。", epoch);
        if ((input.Now - epoch.Latest.ObservedAt).TotalMinutes > input.Options.MaximumSnapshotAgeMinutes)
            return Empty(ForecastStatus.StaleSnapshot, "官方快照过期；保留最后观测，不把未知余额写成零。", epoch);

        if (input.Options.UseQuotaObservationModel) return ObservedQuotaForecast.Calculate(view);
        var calibration = QuotaCostCalibration.Fit(view);
        var notes = new List<string>(calibration.Notes);
        var windows = MakeWindows(input.Now, epoch.Deadline, input.Options.BinMinutes);
        var complete = view.Calls.Where(c => c.CompletedAt <= input.Now && c.StartedAt is not null &&
            c.StartedAt >= BeijingClock.Midnight(input.Now).AddDays(-input.Options.HistoryDays) &&
            c.State is not CallState.Cancelled and not CallState.Failed &&
            c.Tokens is { Valid: true } && c.CompletedAt > c.StartedAt).ToArray();
        var bins = BuildBins(view);
        var exposureCount = bins.Count(b => b.Source == WorkSource.Unknown);
        var coveredDays = exposureCount * input.Options.BinMinutes / 1440;
        var enough = coveredDays >= input.Options.MinimumCoveredDays;
        if (!enough) notes.Add($"只有 {coveredDays} 个等效完整需求观测日；缺失/额度阻断时段未记为零。");
        if (view.Calls.Any(c => c.StartedAt is null))
            notes.Add("部分请求没有发起时间：其完成 Token 仍计入账本，但不用于推断何时发起工作。");

        var newWork = Enumerable.Repeat(Bands.Zero, windows.Length).ToArray();
        var newQuota = Enumerable.Repeat(Bands.Zero, windows.Length).ToArray();
        var activeProbability = new double[windows.Length];
        var lanes = Enum.GetValues<WorkSource>().Select(source =>
        {
            var peers = complete.Where(c => c.Source == source).ToArray();
            var durations = peers.Select(c => (c.CompletedAt!.Value - c.StartedAt!.Value).TotalMinutes).ToArray();
            return new Lane(source, bins.Where(b => b.Source == source).ToArray(), peers,
                durations.Length > 0 ? Math.Max(1, Bands.Quantile(durations, .5)) : 0);
        }).ToArray();

        if (enough)
        {
            foreach (var lane in lanes)
            {
                // A lane with no observed starts has no estimated magnitude for an unseen new task.
                // Do not turn empty intensity samples into a numerical zero-demand forecast.
                if (!lane.Bins.Any(b => b.Active)) continue;
                var intensities = lane.Bins.Where(b => b.Active && b.Tokens.HasValue).Select(b => b.Tokens!.Value).ToArray();
                if (intensities.Length < 3 || lane.DurationMinutes <= 0)
                {
                    notes.Add($"{lane.Source} 的已结算工作量/耗时样本不足，保留未知需求。");
                    for (var i = 0; i < windows.Length; i++)
                    { newQuota[i] = Bands.Add(newQuota[i], Bands.Unknown); newWork[i] = Bands.Add(newWork[i], Bands.Unknown); }
                    continue;
                }
                var modeMix = FutureModes(input, lane);
                if (modeMix.Length == 0)
                {
                    for (var i = 0; i < windows.Length; i++)
                    { newQuota[i] = Bands.Add(newQuota[i], Bands.Unknown); newWork[i] = Bands.Add(newWork[i], Bands.Unknown); }
                    continue;
                }
                var shapes = modeMix.Select(m => (m.Mode, m.Weight, Shape: RepresentativeShape(complete, m.Mode))).ToArray();
                var laneLow = Bands.Quantile(intensities, input.Options.LowerWorkQuantile);
                var laneMean = Bands.RobustMean(intensities);
                // Preserve the untrimmed tail in the stress scenario.
                var laneHigh = Math.Max(intensities.Average(), Bands.Quantile(intensities, input.Options.UpperWorkQuantile));
                var recentIntensity = RecentIntensity(view, lane.Source);
                var activityState = RecentState(view, lane);
                var censoredIntensity = lane.Bins.Any(b => b.Active && !b.Tokens.HasValue);
                if (censoredIntensity) notes.Add($"{lane.Source} 的部分历史启动桶仍有未结算任务；压力工作量上界保持未知。");
                for (var i = 0; i < windows.Length; i++)
                {
                    var window = windows[i];
                    var horizon = ((window.From + (window.To - window.From) / 2) - input.Now).TotalHours;
                    var probability = Activity(view, lane, activityState, window.From, horizon);
                    activeProbability[i] = 1 - (1 - activeProbability[i]) * (1 - probability.Center);
                    var recency = Math.Exp(-horizon / input.Options.RecentDecayHours);
                    var load = recentIntensity is { } recent ? laneMean * (1 - recency * .5) + recent * recency * .5 : laneMean;
                    var fraction = (window.To - window.From).TotalMinutes / input.Options.BinMinutes;
                    var amount = new AmountBand(probability.Lower * laneLow * fraction,
                        probability.Center * load * fraction, censoredIntensity ? null : probability.Upper * Math.Max(laneHigh, load) * fraction);
                    var at = window.From + (window.To - window.From) / 2;
                    // Work arriving in a bucket is spread over an empirical duration. This is a
                    // timing scenario, not a claim that final-response Token were uniformly metered.
                    Spread(windows, at, lane.DurationMinutes, amount, newWork);
                    var finish = at.AddMinutes(lane.DurationMinutes);
                    for (var j = i; j < windows.Length && windows[j].From < finish; j++)
                    {
                        var from = Bands.Max(at, windows[j].From);
                        var to = Bands.Min(finish, windows[j].To);
                        if (to <= from) continue;
                        var fractionOfWork = (to - from).TotalMinutes / lane.DurationMinutes;
                        var price = Bands.Zero;
                        foreach (var m in shapes)
                            price = Bands.Add(price, m.Shape is null ? Bands.Unknown : Bands.Scale(
                                QuotaCostCalibration.PriceSpan(view, calibration, m.Mode, m.Shape, from, to), m.Weight / 1_000_000d));
                        newQuota[j] = Bands.Add(newQuota[j], Multiply(Bands.Scale(amount, fractionOfWork), price));
                    }
                }
            }
            if (!lanes.Any(l => l.Bins.Any(b => b.Active)))
            {
                notes.Add("已观测时段没有工作量样本，未来新工作规模未知。");
                for (var i = 0; i < windows.Length; i++) { newQuota[i] = Bands.Unknown; newWork[i] = Bands.Unknown; }
            }
        }
        else
        {
            for (var i = 0; i < windows.Length; i++) { newQuota[i] = Bands.Unknown; newWork[i] = Bands.Unknown; }
        }

        var running = Enumerable.Repeat(Bands.Zero, windows.Length).ToArray();
        var afterSnapshot = ObservedAfterSnapshot(view, calibration, notes);
        foreach (var call in view.Calls.Where(c => c.CompletedAt is null))
        {
            if (call.State is CallState.Cancelled or CallState.Failed or CallState.Completed)
            {
                var stopUpper = Bands.Min(input.Now, call.AvailableAt);
                afterSnapshot = Bands.Add(afterSnapshot, MeteredRunningAfter(view, calibration, call, stopUpper) ?? Bands.Unknown);
                continue;
            }
            if (call.State != CallState.Running || call.StartedAt is null)
            {
                notes.Add("存在缺少终态的请求；无法确定是否仍在运行，其未来需求保留未知。");
                for (var i = 0; i < running.Length; i++) running[i] = Bands.Unknown;
                afterSnapshot = Bands.Add(afterSnapshot, MeteredRunningAfter(view, calibration, call) ?? Bands.Unknown);
                continue;
            }
            var tail = RunningTail(view, calibration, call, complete, windows, notes);
            for (var i = 0; i < windows.Length; i++) running[i] = Bands.Add(running[i], tail.Future[i]);
            afterSnapshot = Bands.Add(afterSnapshot, tail.AfterSnapshot);
        }
        if (!Bands.Covers(view.Coverage, epoch.Latest.ObservedAt, input.Now, c => c.AllAccountCalls))
        {
            afterSnapshot = Bands.Add(afterSnapshot, Bands.Unknown);
            notes.Add("官方快照至判断时刻缺少全账号完整采集覆盖；跨设备/漏采消耗未知，当前余额不以本地零调用代替。");
        }
        var latest = epoch.Latest;
        var official = new AmountBand(Math.Max(0, latest.Remaining - latest.RoundingHalfWidth), latest.Remaining,
            Math.Min(100, latest.Remaining + latest.RoundingHalfWidth));
        var current = latest.ExplicitExhausted ? Bands.Zero : Bands.Remaining(official, afterSnapshot);
        var steps = windows.Select((w, i) => new DemandStep(w.From, w.To, newWork[i],
            Bands.Add(newQuota[i], running[i]), enough ? activeProbability[i] : null)).ToArray();
        var points = new List<ForecastPoint> { new(input.Now, current) };
        var cumulative = Bands.Zero;
        DateTimeOffset? centralExhaustion = latest.ExplicitExhausted || current.Center is <= 0 ? input.Now : null;
        DateTimeOffset? stressExhaustion = current.Lower <= 0 ? input.Now : null;
        foreach (var step in steps)
        {
            centralExhaustion ??= Crossing(step, current.Center, cumulative.Center, step.QuotaDemand.Center);
            stressExhaustion ??= Crossing(step, current.Lower, cumulative.Upper, step.QuotaDemand.Upper);
            cumulative = Bands.Add(cumulative, step.QuotaDemand);
            points.Add(new(step.To, Bands.Remaining(current, cumulative)));
        }
        // A crossing exactly at the official reset is not an EARLY exhaustion.
        if (centralExhaustion == epoch.Deadline) centralExhaustion = null;
        if (stressExhaustion == epoch.Deadline) stressExhaustion = null;
        bool? lasts = latest.ExplicitExhausted ? false : current.Center is { } b && cumulative.Center is { } demand
            ? (bool?)(b > 0 && demand <= b + 1e-9) : null;
        if (lasts == true) centralExhaustion = null;
        var fullyPriced = lasts.HasValue && cumulative.Upper.HasValue && current.Center.HasValue;
        var risk = latest.ExplicitExhausted ? RiskGrade.Exhausted :
            centralExhaustion.HasValue && current.Center.HasValue ? RiskGrade.High :
            !fullyPriced || !enough ? RiskGrade.Unknown : stressExhaustion.HasValue ? RiskGrade.Watch : RiskGrade.Low;
        var status = !enough || !lasts.HasValue ? ForecastStatus.InsufficientEvidence :
            !fullyPriced || calibration.IndependentCycles < 3 || view.Calls.Any(c => c.StartedAt is null) ||
            calibration.Factors.Values.Any(f => f.Pooled) ? ForecastStatus.LimitedEvidence : ForecastStatus.Ready;
        var reason = latest.ExplicitExhausted ? "有明确额度耗尽证据。" : lasts switch
        {
            true => "按当前未来用量场景，中心轨迹可维持至官方重置。",
            false => "按当前未来用量场景，中心余额预计无法维持至官方重置。",
            null => "现有证据不足以判断能否维持至重置；未知成本或需求未按零处理。"
        };
        notes.Add("区间是经验负载/成本/时间分摊场景，不是概率区间，也不是所有可能需求的保证上限。");
        notes.Add(input.Scenario == ScenarioMode.ContinueSelection && input.SelectedMode is not null
            ? "新交互/来源未知任务继续当前选择至重置；已有任务和自动后台任务保留各自模式。Token 工作量条件化于所见任务，模型改变也可能改变实际输出规模。"
            : "未指定持续模型场景，未来工作沿用各来源的历史模式组合。");
        var budget = !input.Options.CalculateDailyBudget ? null : BudgetPolicy.Calculate(view, calibration, current, steps, newQuota, running, complete);
        if (budget is null && view.Input.Anchor is { } originalAnchor)
        {
            var anchorCheck = JsonBudgetAnchorStore.ResolveCandidates(new[] { originalAnchor }, input.Scope,
                epoch, BeijingClock.Date(input.Now), input.Now);
            if (anchorCheck.Blocked) notes.Add(anchorCheck.Note ?? "旧预算基准与当前额度段的对应关系不明，未静默重建基准。");
        }
        return new(status, risk, reason, epoch, current, points, steps, centralExhaustion, stressExhaustion,
            lasts, budget, coveredDays, calibration.Intervals, calibration.IndependentCycles, notes.Distinct().ToArray()) { Charges = calibration.Charges };
    }

    private static ForecastOutput Empty(ForecastStatus status, string reason, EpochInfo? epoch) =>
        new(status, RiskGrade.Unknown, reason, epoch, null, Array.Empty<ForecastPoint>(), Array.Empty<DemandStep>(),
            null, null, null, null, 0, 0, 0, new[] { reason });

    private static void Validate(ForecastOptions o)
    {
        if (o.BinMinutes != 15 || o.HistoryDays is < 1 or > 180 || o.MinimumCoveredDays < 1 ||
            o.HalfLifeDays <= 0 || !double.IsFinite(o.HalfLifeDays) || o.RecentDecayHours <= 0 ||
            !double.IsFinite(o.RecentDecayHours) || o.ActivityPriorBins <= 0 || !double.IsFinite(o.ActivityPriorBins) ||
            o.MinimumCostIntervals < 1 || o.MinimumCalibrationDrop <= 0 || !double.IsFinite(o.MinimumCalibrationDrop) || o.MinimumCalibrationMinutes < 1 ||
            o.TimingGuardMinutes < 0 || o.MaximumSnapshotAgeMinutes < 1 ||
            !double.IsFinite(o.LowerWorkQuantile) || !double.IsFinite(o.UpperWorkQuantile) ||
            o.LowerWorkQuantile < 0 || o.UpperWorkQuantile > 1 || o.LowerWorkQuantile >= o.UpperWorkQuantile)
            throw new ArgumentException("无效预测参数；本实现只支持15分钟桶。");
    }

    private static Window[] MakeWindows(DateTimeOffset now, DateTimeOffset end, int minutes)
    {
        var result = new List<Window>();
        for (var from = now; from < end;)
        {
            var to = Bands.Min(BeijingClock.Floor(from, minutes).AddMinutes(minutes), end);
            result.Add(new(from, to)); from = to;
        }
        return result.ToArray();
    }

    private static Bin[] BuildBins(EvidenceView view)
    {
        var input = view.Input;
        var first = BeijingClock.Midnight(input.Now).AddDays(-input.Options.HistoryDays);
        var today = BeijingClock.Midnight(input.Now);
        var lookup = view.Calls.Where(c => c.StartedAt >= first && c.StartedAt < today)
            .ToLookup(c => (At: BeijingClock.Floor(c.StartedAt!.Value), c.Source));
        var result = new List<Bin>();
        for (var at = first; at < today; at = at.AddMinutes(input.Options.BinMinutes))
        {
            var end = at.AddMinutes(input.Options.BinMinutes);
            if (!Bands.Covers(view.Coverage, at, end, s => s.RequestStarts && s.DemandUncensored)) continue;
            // A known zero/denial invalidates a purported uncensored exposure.
            if (QuotaBlocked(view, at, end)) continue;
            foreach (var source in Enum.GetValues<WorkSource>())
            {
                var starts = lookup[(at, source)].ToArray();
                var settled = starts.All(c => c.CompletedAt <= input.Now && c.Tokens is { Valid: true });
                result.Add(new(at, source, starts.Length > 0,
                    settled ? starts.Sum(c => (double)c.Tokens!.Total) : null));
            }
        }
        return result.ToArray();
    }

    private static bool QuotaBlocked(EvidenceView view, DateTimeOffset from, DateTimeOffset to)
    {
        var prior = view.Quotas.LastOrDefault(q => q.ObservedAt <= from);
        if (prior is not null && prior.ResetsAt > from &&
            (prior.ExplicitExhausted || prior.Remaining <= prior.RoundingHalfWidth)) return true;
        return view.Quotas.Any(q => q.ObservedAt > from && q.ObservedAt < to &&
            (q.ExplicitExhausted || q.Remaining <= q.RoundingHalfWidth));
    }

    private static (double Lower, double Center, double Upper) Activity(EvidenceView view, Lane lane,
        ActivityState state, DateTimeOffset at, double horizonHours)
    {
        var o = view.Input.Options;
        var global = lane.Bins.Length == 0 ? 0 : lane.Bins.Count(b => b.Active) / (double)lane.Bins.Length;
        var minute = at.ToOffset(BeijingClock.Offset).TimeOfDay.TotalMinutes;
        double yes = 0, exposure = 0;
        foreach (var b in lane.Bins)
        {
            var local = b.At.ToOffset(BeijingClock.Offset);
            var distance = Math.Abs(local.TimeOfDay.TotalMinutes - minute);
            distance = Math.Min(distance, 1440 - distance);
            if (distance > 60) continue;
            var age = Math.Max(0, (view.Input.Now - b.At).TotalDays);
            var dayWeight = local.DayOfWeek == at.ToOffset(BeijingClock.Offset).DayOfWeek ? 2 :
                Weekend(local.DayOfWeek) == Weekend(at.ToOffset(BeijingClock.Offset).DayOfWeek) ? 1 : .5;
            var weight = Math.Pow(.5, age / o.HalfLifeDays) * dayWeight * (1 - distance / 75);
            exposure += weight; if (b.Active) yes += weight;
        }
        var clock = (yes + o.ActivityPriorBins * global) / (exposure + o.ActivityPriorBins);
        var recent = (state.RecentYes + 4 * clock) / (state.RecentExposure + 4);
        var stateRate = (state.NextActive + 8 * clock) / (state.Transitions + 8);
        var fade = Math.Exp(-horizonHours / o.RecentDecayHours);
        var conditional = state.HasState ? .5 * recent + .5 * stateRate : recent;
        var center = Math.Clamp(clock * (1 - fade) + conditional * fade, 0, 1);
        // Sensitivity width, not a Bayesian credible interval or calibrated probability band.
        var width = Math.Sqrt(Math.Max(.01, center * (1 - center)) / (exposure + 4));
        return (Math.Max(0, center - width), center, Math.Min(1, center + 2 * width));
    }

    private static ActivityState RecentState(EvidenceView view, Lane lane)
    {
        var o = view.Input.Options;
        double recentYes = 0, recentExposure = 0;
        var starts = view.Calls.Where(c => c.Source == lane.Source && c.StartedAt >= view.Input.Now.AddHours(-3) &&
            c.StartedAt <= view.Input.Now).Select(c => c.StartedAt!.Value).ToArray();
        var from = BeijingClock.Floor(view.Input.Now).AddHours(-2);
        for (var bin = from; bin < view.Input.Now; bin = bin.AddMinutes(o.BinMinutes))
        {
            var end = Bands.Min(bin.AddMinutes(o.BinMinutes), view.Input.Now);
            if (!Bands.Covers(view.Coverage, bin, end, s => s.RequestStarts && s.DemandUncensored) || QuotaBlocked(view, bin, end)) continue;
            var fraction = (end - bin).TotalMinutes / o.BinMinutes;
            recentExposure += fraction;
            if (starts.Any(t => t >= bin && t < end)) recentYes += fraction;
        }
        // Regularize a one-step state transition toward the local clock probability.
        var byAt = lane.Bins.ToDictionary(b => b.At);
        var latestFrom = BeijingClock.Floor(view.Input.Now).AddMinutes(-o.BinMinutes);
        var hasState = Bands.Covers(view.Coverage, latestFrom, latestFrom.AddMinutes(o.BinMinutes),
            s => s.RequestStarts && s.DemandUncensored) && !QuotaBlocked(view, latestFrom, latestFrom.AddMinutes(o.BinMinutes));
        var state = starts.Any(t => t >= latestFrom && t < latestFrom.AddMinutes(o.BinMinutes));
        double transitions = 0, nextActive = 0;
        if (hasState)
            foreach (var b in lane.Bins.Where(b => b.Active == state))
                if (byAt.TryGetValue(b.At.AddMinutes(o.BinMinutes), out var next))
                { transitions++; if (next.Active) nextActive++; }
        return new(recentYes, recentExposure, hasState, transitions, nextActive);
    }

    private static bool Weekend(DayOfWeek day) => day is DayOfWeek.Saturday or DayOfWeek.Sunday;
    private static double? RecentIntensity(EvidenceView view, WorkSource source)
    {
        var groups = view.Calls.Where(c => c.Source == source && c.StartedAt >= view.Input.Now.AddHours(-4) &&
            c.StartedAt < view.Input.Now).GroupBy(c => BeijingClock.Floor(c.StartedAt!.Value)).ToArray();
        var settled = groups.Where(g => g.All(c => c.CompletedAt <= view.Input.Now && c.Tokens is { Valid: true }))
            .Select(g => g.Sum(c => (double)c.Tokens!.Total)).ToArray();
        return settled.Length >= 2 ? Bands.RobustMean(settled) : null;
    }

    private static (ModeKey Mode, double Weight)[] FutureModes(ForecastInput input, Lane lane)
    {
        if (input.Scenario == ScenarioMode.ContinueSelection && input.SelectedMode is { } selected && lane.Source != WorkSource.Background)
            return new[] { (selected, 1d) };
        var groups = lane.Completed.Where(c => c.Tokens!.Total > 0).GroupBy(c => c.Mode)
            .Select(g => (Mode: g.Key, Weight: g.Sum(c => (double)c.Tokens!.Total))).ToArray();
        var total = groups.Sum(g => g.Weight);
        return total > 0 ? groups.Select(g => (g.Mode, g.Weight / total)).ToArray() : Array.Empty<(ModeKey, double)>();
    }

    internal static TokenShape? RepresentativeShape(IEnumerable<CallEvent> source, ModeKey mode)
    {
        var all = source.Where(c => c.Tokens is { Valid: true } && c.Tokens.Total > 0).ToArray();
        var own = all.Where(c => c.Mode == mode).OrderByDescending(c => c.CompletedAt).Take(50).ToArray();
        var peers = own.Length >= 3 ? own : all.Where(c => c.Mode.Effort == mode.Effort).OrderByDescending(c => c.CompletedAt).Take(50).ToArray();
        if (peers.Length == 0) peers = all.OrderByDescending(c => c.CompletedAt).Take(50).ToArray();
        var total = peers.Sum(c => (double)c.Tokens!.Total);
        if (total <= 0) return null;
        long Part(Func<TokenShape, long> select) => (long)Math.Round(peers.Sum(c => (double)select(c.Tokens!)) / total * 1_000_000);
        var input = Math.Clamp(Part(s => s.Input), 0, 1_000_000);
        var cached = Math.Clamp(Part(s => s.Cached), 0, input);
        var write = Math.Clamp(Part(s => s.CacheWrite), 0, input - cached);
        var output = 1_000_000 - input;
        return new(input, cached, write, output, Math.Clamp(Part(s => s.Reasoning), 0, output), 1_000_000);
    }

    private static AmountBand Multiply(AmountBand a, AmountBand b) => new(a.Lower * b.Lower,
        a.Center.HasValue && b.Center.HasValue ? a.Center.Value * b.Center.Value : null,
        a.Upper.HasValue && b.Upper.HasValue ? a.Upper.Value * b.Upper.Value : null);
    private static void Spread(Window[] windows, DateTimeOffset start, double minutes, AmountBand total, AmountBand[] output)
    {
        var end = start.AddMinutes(minutes);
        for (var i = 0; i < windows.Length; i++)
        {
            if (windows[i].From >= end) break;
            var fraction = Bands.OverlapMinutes(start, end, windows[i].From, windows[i].To) / minutes;
            if (fraction > 0) output[i] = Bands.Add(output[i], Bands.Scale(total, fraction));
        }
    }

    private static AmountBand ObservedAfterSnapshot(EvidenceView view, CalibrationResult calibration, List<string> notes)
    {
        var observed = view.Epoch!.Latest.ObservedAt;
        var boundary = ConfirmedPeriodBoundary(view);
        var result = Bands.Zero;
        foreach (var call in view.Calls.Where(c => c.CompletedAt <= observed &&
            (boundary is null || c.CompletedAt > boundary) &&
            c.CompletedAt > observed.AddMinutes(-view.Input.Options.TimingGuardMinutes)))
        {
            var cost = call.Tokens is { Valid: true } t && call.StartedAt is { } start ?
                QuotaCostCalibration.PriceSpan(view, calibration, call.Mode, t, start, call.CompletedAt!.Value) : Bands.Unknown;
            result = Bands.Add(result, new(0, 0, cost.Upper));
            notes.Add("快照前短时内完成的请求可能尚未全部入账；仅在压力场景追加其成本。时间保护窗是敏感性参数，并非官方延迟上限。");
        }
        foreach (var call in view.Calls.Where(c => c.CompletedAt > observed && c.CompletedAt <= view.Input.Now))
        {
            if (call.Tokens is not { Valid: true } tokens) { result = Bands.Add(result, Bands.Unknown); continue; }
            var price = call.StartedAt is { } started ? QuotaCostCalibration.PriceSpan(view, calibration,
                call.Mode, tokens, started, call.CompletedAt!.Value) : Bands.Unknown;
            if (TryMetered(call, view.Input.Now, out var slices))
            {
                // A complete validated metering partition replaces, rather than adds to, final Tokens.
                foreach (var s in slices)
                {
                    if (s.To <= observed) continue;
                    var cost = QuotaCostCalibration.PriceSpan(view, calibration, call.Mode, s.Tokens, s.From, s.To);
                    var fraction = Bands.OverlapMinutes(s.From, s.To, observed, view.Input.Now) / (s.To - s.From).TotalMinutes;
                    result = Bands.Add(result, s.From >= observed ? cost : new(0, cost.Center * fraction, cost.Upper));
                }
            }
            else if (call.StartedAt is { } start)
            {
                if (start >= observed) result = Bands.Add(result, price);
                else
                {
                    var duration = (call.CompletedAt!.Value - start).TotalMinutes;
                    var fraction = duration > 0 ? (call.CompletedAt!.Value - observed).TotalMinutes / duration : 1;
                    result = Bands.Add(result, new(0, price.Center * fraction, price.Upper));
                    notes.Add("有请求跨越当前额度快照；按已知执行时段作中心分摊，完整成本作为压力敏感性。");
                }
            }
            else
            {
                result = Bands.Add(result, new(0, null, price.Upper));
                notes.Add("快照后完成的请求缺少发起时间，不能确定有多少消耗发生在快照之后。");
            }
        }
        return result;
    }

    private static DateTimeOffset? ConfirmedPeriodBoundary(EvidenceView view)
    {
        var epochs = EvidenceBuilder.SplitEpochs(view.Input.Scope, view.Quotas);
        if (epochs.Count == 0) return null;
        var current = epochs[^1];
        if (current.Restored) return current.StartedAt;
        if (epochs.Count < 2) return null;
        var priorDeadline = epochs[^2].Quotas[^1].ResetsAt;
        // A natural reset uses the previously observed official deadline. For an early
        // changed deadline, only the first confirmed new segment is identifiable.
        return current.StartedAt is { } start && priorDeadline <= start ? priorDeadline : current.StartedAt;
    }

    private sealed record Tail(AmountBand[] Future, AmountBand AfterSnapshot);
    private static Tail RunningTail(EvidenceView view, CalibrationResult calibration, CallEvent running,
        CallEvent[] complete, Window[] windows, List<string> notes)
    {
        var future = Enumerable.Repeat(Bands.Zero, windows.Length).ToArray();
        var age = (view.Input.Now - running.StartedAt!.Value).TotalMinutes;
        var candidates = complete.Where(c => c.Mode == running.Mode && c.Source == running.Source &&
            c.RequestId != running.RequestId && (c.CompletedAt!.Value - c.StartedAt!.Value).TotalMinutes > age).ToArray();
        var knownAfter = MeteredRunningAfter(view, calibration, running);
        if (candidates.Length < 3)
        {
            notes.Add("进行中任务超出相似任务的可估计尾部，或相似样本不足；其剩余需求未知。");
            for (var i = 0; i < future.Length; i++) future[i] = Bands.Unknown;
            return new(future, knownAfter ?? Bands.Unknown);
        }
        var knownParts = running.MeterSlices.Where(s => s.AvailableAt <= view.Input.Now && s.To <= view.Input.Now &&
            s.From >= running.StartedAt && s.To > s.From && s.Tokens.Valid).OrderBy(s => s.From).ToArray();
        var meteringOkay = knownParts.Zip(knownParts.Skip(1)).All(p => p.First.To <= p.Second.From);
        if (!meteringOkay) notes.Add("进行中任务计量片段重叠，片段未用于确定已消耗量。");
        var sampleFutures = new List<AmountBand[]>();
        var samplePast = new List<AmountBand>();
        // Condition on elapsed duration and observed progress; never infer a task ended merely
        // because it outlived the longest completed sample.
        foreach (var peer in candidates)
        {
            var duration = (peer.CompletedAt!.Value - peer.StartedAt!.Value).TotalMinutes;
            var timeRemaining = duration - age;
            var total = (double)peer.Tokens!.Total;
            if (!TrySubtractMeteredShape(peer.Tokens!, meteringOkay ? knownParts : Array.Empty<MeterSlice>(), out var remainingShape)) continue;
            var fullyMetered = meteringOkay && BandsCoverSlices(knownParts, running.StartedAt.Value, view.Input.Now);
            var residual = fullyMetered ? remainingShape.Total : Math.Min(remainingShape.Total, Math.Max(0, total * (1 - age / duration)));
            var finish = view.Input.Now.AddMinutes(timeRemaining);
            // Preserve the donor's joint duration, Token composition and workload.
            // Averaging composition first would lose their correlation in long-task tails.
            var a = windows.Select(w =>
            {
                var from = Bands.Max(view.Input.Now, w.From);
                var to = Bands.Min(finish, w.To);
                if (to <= from || residual == 0 || remainingShape.Total == 0) return Bands.Zero;
                var fraction = residual / remainingShape.Total * (to - from).TotalMinutes / timeRemaining;
                return Bands.Scale(QuotaCostCalibration.PriceSpan(view, calibration, running.Mode,
                    remainingShape, from, to), fraction);
            }).ToArray();
            sampleFutures.Add(a);
            var since = Bands.Max(view.Epoch!.Latest.ObservedAt, running.StartedAt.Value);
            samplePast.Add(since >= view.Input.Now || total == 0 ? Bands.Zero :
                Bands.Scale(QuotaCostCalibration.PriceSpan(view, calibration, running.Mode, peer.Tokens!,
                    since, view.Input.Now), (view.Input.Now - since).TotalMinutes / duration));
        }
        if (sampleFutures.Count < 3)
        {
            notes.Add("扣除实测Token各组成后，没有足够相容的历史长任务；剩余需求未知。");
            return new(Enumerable.Repeat(Bands.Unknown, windows.Length).ToArray(), knownAfter ?? Bands.Unknown);
        }
        for (var i = 0; i < windows.Length; i++)
        {
            future[i] = SummarizeTail(sampleFutures.Select(a => a[i]).ToArray());
        }
        var after = knownAfter ?? SummarizeTail(samplePast.ToArray());
        notes.Add("进行中任务采用相似已完成任务的条件尾部；没有连续计量时，快照后消耗和任务内匀速分摊均为情景假设。");
        return new(future, after);
    }

    private static bool TrySubtractMeteredShape(TokenShape whole, MeterSlice[] parts, out TokenShape remaining)
    {
        long? Rest(Func<TokenShape, long> part)
        {
            var value = (decimal)part(whole) - parts.Sum(s => (decimal)part(s.Tokens));
            return value >= 0 && value <= long.MaxValue ? (long)value : null;
        }
        var input = Rest(s => s.Input); var cached = Rest(s => s.Cached); var write = Rest(s => s.CacheWrite);
        var output = Rest(s => s.Output); var reasoning = Rest(s => s.Reasoning); var total = Rest(s => s.Total);
        remaining = new(0, 0, 0, 0, 0, 0);
        if (input is null || cached is null || write is null || output is null || reasoning is null || total is null) return false;
        remaining = new(input.Value, cached.Value, write.Value, output.Value, reasoning.Value, total.Value);
        return remaining.Valid;
    }

    private static AmountBand SummarizeTail(AmountBand[] samples)
    {
        if (samples.Length == 0) return Bands.Unknown;
        double? center = samples.All(s => s.Center.HasValue) ? samples.Average(s => s.Center!.Value) : null;
        var uppers = samples.Where(s => s.Upper.HasValue).Select(s => s.Upper!.Value).ToArray();
        double? upper = uppers.Length == samples.Length ? Math.Max(uppers.Average(), Bands.Quantile(uppers, .9)) : null;
        return new(0, center, upper);
    }

    private static AmountBand? MeteredRunningAfter(EvidenceView view, CalibrationResult calibration, CallEvent call,
        DateTimeOffset? until = null)
    {
        var from = Bands.Max(view.Epoch!.Latest.ObservedAt, call.StartedAt ?? view.Epoch.Latest.ObservedAt);
        var to = until ?? view.Input.Now;
        if (from >= to) return Bands.Zero;
        var parts = call.MeterSlices.Where(s => s.AvailableAt <= view.Input.Now && s.To <= to &&
            (call.StartedAt is null || s.From >= call.StartedAt) && s.To > s.From && s.Tokens.Valid).OrderBy(s => s.From).ToArray();
        if (parts.Zip(parts.Skip(1)).Any(p => p.First.To > p.Second.From) || !BandsCoverSlices(parts, from, to)) return null;
        return Bands.Sum(parts.Where(s => s.To > from).Select(s =>
        {
            var price = QuotaCostCalibration.PriceSpan(view, calibration, call.Mode, s.Tokens, s.From, s.To);
            var fraction = Bands.OverlapMinutes(s.From, s.To, from, to) / (s.To - s.From).TotalMinutes;
            return s.From >= from ? price : new AmountBand(0, price.Center * fraction, price.Upper);
        }));
    }

    private static bool BandsCoverSlices(MeterSlice[] slices, DateTimeOffset from, DateTimeOffset to)
    {
        var cursor = from;
        foreach (var s in slices.Where(s => s.To > from))
        { if (s.From > cursor) return false; cursor = Bands.Max(cursor, s.To); }
        return cursor >= to;
    }
    private static bool TryMetered(CallEvent call, DateTimeOffset now, out MeterSlice[] slices)
    {
        slices = call.MeterSlices.Where(s => s.AvailableAt <= now && s.To <= now).OrderBy(s => s.From).ToArray();
        if (call.Tokens is null || slices.Length == 0 || slices.Any(s => s.To <= s.From || !s.Tokens.Valid ||
            call.StartedAt is { } start && s.From < start || call.CompletedAt is { } end && s.To > end) ||
            slices.Zip(slices.Skip(1)).Any(p => p.First.To > p.Second.From)) return false;
        // Check all components, not just Total; a malformed partition cannot be used as metering.
        return (decimal)slices.Sum(s => (decimal)s.Tokens.Input) == call.Tokens.Input &&
            slices.Sum(s => (decimal)s.Tokens.Cached) == call.Tokens.Cached &&
            slices.Sum(s => (decimal)s.Tokens.CacheWrite) == call.Tokens.CacheWrite &&
            slices.Sum(s => (decimal)s.Tokens.Output) == call.Tokens.Output &&
            slices.Sum(s => (decimal)s.Tokens.Reasoning) == call.Tokens.Reasoning &&
            slices.Sum(s => (decimal)s.Tokens.Total) == call.Tokens.Total;
    }
    private static DateTimeOffset? Crossing(DemandStep step, double? capacity, double? before, double? demand)
    {
        if (capacity is not { } c || before is not { } b || demand is not { } d || d <= 0 || b >= c || b + d < c) return null;
        return step.From + TimeSpan.FromTicks((long)((step.To - step.From).Ticks * Math.Clamp((c - b) / d, 0, 1)));
    }
}
