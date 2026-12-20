namespace CodexGuardian.Core;

public sealed record QuotaHistoryEntry(
    DateTimeOffset CapturedAt,
    int? FiveHourRemainingPercent,
    int? WeeklyRemainingPercent,
    DateTimeOffset? FiveHourResetsAt,
    DateTimeOffset? WeeklyResetsAt,
    string Source,
    DateTimeOffset? FiveHourCapturedAt = null,
    DateTimeOffset? WeeklyCapturedAt = null,
    IReadOnlyList<QuotaBucket>? Buckets = null,
    int? ResetCreditsAvailable = null, string? AccountScope = null)
{
    public QuotaCreditBalance? ExtraCredits {get;init;}
    public DateTimeOffset? ExtraCreditsObservedAt {get;init;}
    public DateTimeOffset? FiveHourObservedAt => FiveHourRemainingPercent is null ? null : FiveHourCapturedAt ?? CapturedAt;
    public DateTimeOffset? WeeklyObservedAt => WeeklyRemainingPercent is null ? null : WeeklyCapturedAt ?? CapturedAt;
}

public interface IQuotaHistoryStore : IDisposable
{
    Task AppendAsync(QuotaSnapshot snapshot, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QuotaHistoryEntry>> ReadSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default);
}
