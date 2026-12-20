namespace CodexGuardian.Core;

public enum DataFreshness
{
    Fresh,
    Stale,
    Expired,
    Unavailable,
}

public enum PredictionConfidence
{
    None,
    Low,
    Medium,
    High,
}

public enum NotificationLevel
{
    Silent,
    Ambient,
    Passive,
    Active,
}

public sealed record QuotaWindow(
    int UsedPercent,
    int WindowMinutes,
    DateTimeOffset ResetsAt)
{
    public int RemainingPercent => Math.Clamp(100 - UsedPercent, 0, 100);
}

public sealed record QuotaBucket(
    string Id,
    string Name,
    IReadOnlyList<QuotaWindow> Windows,
    string? PlanType = null,
    DateTimeOffset? ObservedAt = null)
{
    public QuotaCreditBalance? Credits {get;init;}
}

public sealed record QuotaCreditBalance(decimal? Balance,bool Unlimited,bool HasCredits);

public sealed record QuotaTarget(
    string BucketId,
    string BucketName,
    QuotaWindow Window,
    DateTimeOffset ObservedAt)
{
    public string AlertKey => $"quota:{BucketId}:{Window.WindowMinutes}:{Window.ResetsAt.ToUnixTimeSeconds()}";
}

public sealed record QuotaSnapshot(
    DateTimeOffset CapturedAt,
    string Source,
    QuotaWindow? FiveHour,
    QuotaWindow? Weekly,
    DataFreshness Freshness,
    string? PlanType = null,
    DateTimeOffset? FiveHourCapturedAt = null,
    DateTimeOffset? WeeklyCapturedAt = null)
{
    public IReadOnlyList<QuotaBucket> Buckets { get; init; } = [];
    public int? ResetCreditsAvailable { get; init; }
    public IReadOnlyList<QuotaResetCredit> ResetCredits { get; init; } = [];
    public string? AccountScope { get; init; }
    public bool RefreshFailed { get; init; }
    public QuotaCreditBalance? ExtraCredits {get;init;}
    public DateTimeOffset? ExtraCreditsObservedAt {get;init;}

    public DateTimeOffset? FiveHourObservedAt => FiveHour is null ? null : FiveHourCapturedAt ?? CapturedAt;
    public DateTimeOffset? WeeklyObservedAt => Weekly is null ? null : WeeklyCapturedAt ?? CapturedAt;

    public DataFreshness GetFiveHourFreshness(DateTimeOffset now) =>
        FiveHourObservedAt is { } observedAt ? GetFreshness(observedAt, now) : DataFreshness.Unavailable;

    public DataFreshness GetWeeklyFreshness(DateTimeOffset now) =>
        WeeklyObservedAt is { } observedAt ? GetFreshness(observedAt, now) : DataFreshness.Unavailable;

    public IReadOnlyList<QuotaTarget> GetTargets()
    {
        if (Buckets.Count > 0)
        {
            return Buckets
                .SelectMany(bucket => bucket.Windows.Select(window =>
                    new QuotaTarget(bucket.Id, bucket.Name, window, bucket.ObservedAt ?? CapturedAt)))
                .ToArray();
        }

        var targets = new List<QuotaTarget>(2);
        if (FiveHour is not null)
            targets.Add(new("codex", "Codex", FiveHour, FiveHourObservedAt ?? CapturedAt));
        if (Weekly is not null)
            targets.Add(new("codex", "Codex", Weekly, WeeklyObservedAt ?? CapturedAt));
        return targets;
    }

    public QuotaTarget? GetPreferredTarget(DateTimeOffset now)
    {
        var current = GetTargets()
            .Where(target => GetFreshness(target.ObservedAt, now) is DataFreshness.Fresh or DataFreshness.Stale)
            .ToArray();
        if (current.Length == 0) return null;

        var primary = current.Where(target => string.Equals(target.BucketId, "codex", StringComparison.OrdinalIgnoreCase));
        return primary.OrderBy(target => target.Window.WindowMinutes).FirstOrDefault()
            ?? current.OrderBy(target => target.Window.WindowMinutes).First();
    }

    public static DataFreshness GetFreshness(DateTimeOffset capturedAt, DateTimeOffset now)
    {
        var age = now - capturedAt;
        if (age <= TimeSpan.FromMinutes(5)) return DataFreshness.Fresh;
        if (age <= TimeSpan.FromHours(1)) return DataFreshness.Stale;
        return DataFreshness.Expired;
    }
}

public sealed record QuotaReadResult(QuotaSnapshot? Snapshot, string? ErrorCode, string? Message)
{
    public bool IsSuccess => Snapshot is not null;

    public static QuotaReadResult Success(QuotaSnapshot snapshot) => new(snapshot, null, null);

    public static QuotaReadResult Failure(string errorCode, string message) =>
        new(null, errorCode, message);
}

public interface IQuotaProvider
{
    string Name { get; }

    Task<QuotaReadResult> ReadAsync(CancellationToken cancellationToken = default);
}
