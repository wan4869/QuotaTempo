namespace CodexGuardian.Core.ForecastingV2;

internal static class ObservedQuotaBlocks
{
    private sealed record Plan(DateTimeOffset From, DateTimeOffset To, AmountBand Use, double RhythmMass);

    internal static void Apply(
        DemandStep[] steps, IReadOnlyList<QuotaSample> observations, int[] cycles,
        Func<DateTimeOffset, (int Index, double Balance)?> locate,
        DateTimeOffset now, DateTimeOffset cutoff, double halfLifeDays, double stress)
    {
        var firstBlock = now.AddHours(12);
        if (steps.Length == 0 || steps[^1].To <= firstBlock) return;

        halfLifeDays = Math.Min(7, halfLifeDays);
        var trainingEnd = BeijingClock.Midnight(now).AddHours(now.ToOffset(BeijingClock.Offset).Hour >= 12 ? 12 : 0);
        var rhythm = new double[24];
        var exposureByHour = new double[24];
        double consumed = 0, elapsed = 0;
        for (var i = 1; i < observations.Count; i++)
        {
            var a = observations[i - 1];
            var b = observations[i];
            if (a.ObservedAt < cutoff || a.ObservedAt >= trainingEnd ||
                (b.ObservedAt > trainingEnd && b.Remaining != a.Remaining) || cycles[i] != cycles[i - 1] || a.Remaining <= 0 ||
                b.ObservedAt > a.ResetsAt) continue;
            var observedEnd = Bands.Min(b.ObservedAt, trainingEnd);
            var hours = (observedEnd - a.ObservedAt).TotalHours;
            if (hours <= 0 || hours > 168) continue;

            var weight = Math.Pow(.5, (now - observedEnd).TotalDays / halfLifeDays);
            var drop = a.Remaining - b.Remaining;
            consumed += weight * drop;
            elapsed += weight * hours;
            // A long observation gap can inform overall pace, but cannot locate work within the gap.
            if (hours > 1.5 && drop > 0) continue;
            var rate = weight * drop / hours;
            for (var from = a.ObservedAt; from < observedEnd;)
            {
                var local = from.ToOffset(BeijingClock.Offset);
                var to = HourEnd(local, observedEnd);
                rhythm[local.Hour] += rate * (to - from).TotalHours;
                exposureByHour[local.Hour] += weight * (to - from).TotalHours;
                from = to;
            }
        }
        if (elapsed <= 0) return;

        // Smooth across neighboring hours before allocating a measured block total.
        // This can keep real quiet periods flat without putting an entire block in one slot.
        for (var hour = 0; hour < 24; hour++)
            rhythm[hour] = exposureByHour[hour] > 0 ? rhythm[hour] / exposureByHour[hour] : 0;
        var shape = new double[24];
        for (var hour = 0; hour < 24; hour++)
            shape[hour] = (rhythm[(hour + 23) % 24] + 2 * rhythm[hour] + rhythm[(hour + 1) % 24]) / 4;
        var shapeTotal = shape.Sum();
        var dailyPace = consumed / elapsed * 24;

        double Mass(DateTimeOffset from, DateTimeOffset to)
        {
            double sum = 0;
            for (var at = from; at < to;)
            {
                var local = at.ToOffset(BeijingClock.Offset);
                var end = HourEnd(local, to);
                sum += shape[local.Hour] * (end - at).TotalHours;
                at = end;
            }
            return sum;
        }

        Plan? ForecastBlock(DateTimeOffset from)
        {
            const int blockHours = 12;
            var to = from.AddHours(blockHours);
            var mass = Mass(from, to);
            var prior = dailyPace * (shapeTotal > 0 ? mass / shapeTotal : .5);
            var samples = new List<(double Use, double Weight)>();
            var weekday = from.ToOffset(BeijingClock.Offset).DayOfWeek;
            for (var start = from.AddDays(-1); start >= cutoff; start = start.AddDays(-1))
            {
                var end = start.AddHours(blockHours);
                if (end > trainingEnd || locate(start) is not {} a || locate(end) is not {} b ||
                    a.Balance <= 0 || cycles[a.Index] != cycles[b.Index] ||
                    end > observations[a.Index].ResetsAt) continue;

                var day = start.ToOffset(BeijingClock.Offset).DayOfWeek;
                var weekdayWeight = day == weekday ? 2 : Weekend(day) == Weekend(weekday) ? 1 : .5;
                samples.Add((Math.Max(0, a.Balance - b.Balance),
                    weekdayWeight * Math.Pow(.5, (now - start).TotalDays / halfLifeDays)));
            }

            var band = new AmountBand(prior / stress, prior, prior * stress);
            double nearUpper = prior;
            if (samples.Count >= 3)
            {
                var sorted = samples.OrderBy(sample => sample.Use).ToArray();
                var weight = sorted.Sum(sample => sample.Weight);
                double Estimate(double quantile)
                {
                    var remaining = weight * quantile;
                    foreach (var sample in sorted)
                    {
                        remaining -= sample.Weight;
                        if (remaining <= 0)
                            return (sample.Use * samples.Count + 4 * prior) / (samples.Count + 4);
                    }
                    return prior;
                }

                nearUpper = Estimate(.8);
                band = new(Estimate(.2), Estimate(.5), nearUpper);
            }

            // Keep the model-aware first day unless a half-day estimate exceeds its historical high-use reference.
            if (from < now.AddHours(24))
            {
                var nearUse = steps.Where(step => step.To > from && step.From < to).Sum(step =>
                    step.QuotaDemand.Center!.Value * Bands.OverlapMinutes(step.From, step.To, from, to) /
                    (step.To - step.From).TotalMinutes);
                if (nearUse <= nearUpper) return null;
            }
            return new(from, to, band, mass);
        }

        var plans = new List<Plan>();
        for (var from = firstBlock; from < steps[^1].To; from = from.AddHours(12))
            if (ForecastBlock(from) is {} plan) plans.Add(plan);

        var planIndex = 0;
        for (var i = 0; i < steps.Length && planIndex < plans.Count; i++)
        {
            var step = steps[i];
            if (step.To <= plans[planIndex].From) continue;
            var revised = Bands.Zero;
            var fraction = 0d;
            for (; planIndex < plans.Count && plans[planIndex].From < step.To; planIndex++)
            {
                var plan = plans[planIndex];
                var from = Bands.Max(step.From, plan.From);
                var to = Bands.Min(step.To, plan.To);
                var share = plan.RhythmMass > 0 ? Mass(from, to) / plan.RhythmMass : (to - from).TotalHours / 12;
                revised = Bands.Add(revised, Bands.Scale(plan.Use, share));
                fraction += (to - from) / (step.To - step.From);
                if (plan.To > step.To) break;
            }
            var retained = Bands.Scale(step.QuotaDemand, Math.Max(0, 1 - fraction));
            steps[i] = step with { QuotaDemand = Bands.Add(retained, revised) };
        }
    }

    private static DateTimeOffset HourEnd(DateTimeOffset local, DateTimeOffset limit)
    {
        var end = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset).AddHours(1);
        return Bands.Min(end, limit);
    }

    private static bool Weekend(DayOfWeek day) => day is DayOfWeek.Saturday or DayOfWeek.Sunday;
}
