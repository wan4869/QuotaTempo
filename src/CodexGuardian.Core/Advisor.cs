namespace CodexGuardian.Core;

public sealed record AdvisorContext(
    bool IsFullScreen,
    bool IsPresenting,
    bool IsDoNotDisturb,
    bool AlreadyNotified,
    bool IsCoding = false,
    int LowQuotaThreshold = 30,
    double RapidBurnPercentPerHour = 10,
    long HighResponseTokenThreshold = 100_000);

public sealed record Advice(
    NotificationLevel Level,
    string Reason,
    string? Message = null,
    QuotaTarget? Target = null,
    string AlertKind = "quota");

public static class QuotaAdvisor
{
    public static Advice Evaluate(
        QuotaSnapshot snapshot,
        BurnRatePrediction prediction,
        AdvisorContext context,
        DateTimeOffset now)
    {
        var advice = EvaluateAll(snapshot, prediction, context, now);
        return advice.Count == 0
            ? new(NotificationLevel.Silent, "No actionable quota alert is present.")
            : advice.OrderByDescending(item => item.Level)
                .ThenBy(item => item.Target?.Window.RemainingPercent ?? 101)
                .First();
    }

    public static IReadOnlyList<Advice> EvaluateAll(
        QuotaSnapshot snapshot,
        BurnRatePrediction prediction,
        AdvisorContext context,
        DateTimeOffset now)
    {
        var targets = snapshot.GetTargets()
            .Where(target =>
                QuotaSnapshot.GetFreshness(target.ObservedAt, now) is DataFreshness.Fresh or DataFreshness.Stale &&
                target.Window.ResetsAt > now.AddMinutes(1))
            .ToArray();
        if (targets.Length == 0 || context.IsDoNotDisturb || context.IsPresenting || context.IsFullScreen || context.AlreadyNotified)
            return [];

        var advice = new List<Advice>();
        foreach (var target in targets)
        {
            var window = target.Window;
            var untilReset = window.ResetsAt - now;
            if (window.RemainingPercent <= 10)
            {
                if (untilReset > TimeSpan.FromMinutes(30))
                {
                    var level = context.IsCoding ? NotificationLevel.Passive : NotificationLevel.Active;
                    advice.Add(new(level, "Quota is critically low with time left to act.",
                        $"{target.BucketName}: {window.RemainingPercent}% remaining; resets in {FormatDuration(untilReset)}.",
                        target,
                        "remaining-10"));
                }
                continue;
            }
            if (window.RemainingPercent <= Math.Clamp(context.LowQuotaThreshold, 10, 30))
            {
                var band = window.RemainingPercent <= 20 ? 20 : 30;
                advice.Add(new(NotificationLevel.Passive, "Quota crossed a configured remaining threshold.",
                    $"{target.BucketName}: {window.RemainingPercent}% remaining; resets in {FormatDuration(untilReset)}.",
                    target,
                    $"remaining-{band}"));
            }
        }

        var preferredTarget = snapshot.GetPreferredTarget(now);
        if (prediction.EstimatedExhaustionAt is { } exhaustion &&
            preferredTarget is not null &&
            exhaustion < preferredTarget.Window.ResetsAt &&
            prediction.Confidence >= PredictionConfidence.Medium)
        {
            advice.Add(new(NotificationLevel.Passive, "A trusted trend predicts exhaustion before reset.",
                $"At the current pace, {preferredTarget.BucketName} may run out around {exhaustion:HH:mm}.",
                preferredTarget,
                "forecast"));
        }
        else if (prediction.PercentPerHour >= context.RapidBurnPercentPerHour &&
            prediction.SampleCount >= 3 &&
            preferredTarget is not null)
        {
            advice.Add(new(NotificationLevel.Passive, "Quota is being consumed faster than the configured threshold.",
                $"{preferredTarget.BucketName} is using {prediction.PercentPerHour:F1}% per hour.",
                preferredTarget,
                "rapid-burn"));
        }

        return advice;
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}h {duration.Minutes}m"
            : $"{Math.Max(1, duration.Minutes)}m";
}
