using System;
using System.Collections.Generic;
using System.Linq;

namespace CodexGuardian.Core.ForecastingV2;

internal static class Bands
{
    internal static readonly AmountBand Zero = new(0, 0, 0);
    internal static readonly AmountBand Unknown = new(0, null, null);
    internal static AmountBand Add(AmountBand a, AmountBand b) => new(a.Lower + b.Lower,
        a.Center.HasValue && b.Center.HasValue ? a.Center.Value + b.Center.Value : null,
        a.Upper.HasValue && b.Upper.HasValue ? a.Upper.Value + b.Upper.Value : null);
    internal static AmountBand Scale(AmountBand a, double scale) => scale == 0 ? Zero : new(
        a.Lower * scale, a.Center * scale, a.Upper * scale);
    internal static AmountBand Remaining(AmountBand balance, AmountBand demand) => balance.Upper is 0 ? Zero : new(
        demand.Upper is { } upper ? Math.Max(0, balance.Lower - upper) : 0,
        balance.Center is { } center && demand.Center is { } use ? Math.Max(0, center - use) : null,
        balance.Upper is { } high ? Math.Max(0, high - demand.Lower) : null);
    internal static AmountBand Sum(IEnumerable<AmountBand> values) => values.Aggregate(Zero, Add);
    internal static double Quantile(IEnumerable<double> values, double q)
    {
        var a = values.Where(double.IsFinite).Order().ToArray();
        if (a.Length == 0) return 0;
        var x = Math.Clamp(q, 0, 1) * (a.Length - 1);
        var i = (int)Math.Floor(x);
        return a[i] + (a[Math.Min(i + 1, a.Length - 1)] - a[i]) * (x - i);
    }
    internal static double RobustMean(IEnumerable<double> values)
    {
        var a = values.Where(x => double.IsFinite(x) && x >= 0).ToArray();
        if (a.Length == 0) return 0;
        // With few samples there is no basis to trim away the largest task.
        var cap = a.Length >= 10 ? Quantile(a, .9) : a.Max();
        return a.Average(x => Math.Min(x, cap));
    }
    internal static long? TokenCount(double? value) => value is { } n && double.IsFinite(n) && n >= 0 && n < long.MaxValue
        ? (long)Math.Round(n, MidpointRounding.AwayFromZero) : null;
    internal static bool Covers(IEnumerable<CoverageSpan> source, DateTimeOffset from, DateTimeOffset to,
        Func<CoverageSpan, bool> predicate)
    {
        if (to <= from) return true;
        var cursor = from;
        foreach (var span in source.Where(predicate).Where(s => s.To > from && s.From < to).OrderBy(s => s.From))
        {
            if (span.From > cursor) return false;
            if (span.To > cursor) cursor = span.To;
            if (cursor >= to) return true;
        }
        return false;
    }
    internal static double OverlapMinutes(DateTimeOffset from, DateTimeOffset to, DateTimeOffset left, DateTimeOffset right)
        => Math.Max(0, (Min(to, right) - Max(from, left)).TotalMinutes);
    internal static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a <= b ? a : b;
    internal static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;
}
