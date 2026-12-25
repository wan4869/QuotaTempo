using System;
using System.Collections.Generic;

namespace CodexGuardian.Core.ForecastingV2;

public sealed record ScopeKey(string Account, string Bucket);
public sealed record ModeKey(string Model, string Effort, string Service);
public enum WorkSource { Unknown, Interactive, Background }
public enum CallState { Unknown, Running, Completed, Cancelled, Failed }
public enum ForecastStatus { Ready, LimitedEvidence, InsufficientEvidence, StaleSnapshot, AwaitingReset }
public enum RiskGrade { Unknown, Low, Watch, High, Exhausted }
public enum ScenarioMode { ContinueSelection, HistoricalMix }

// Cached input is a subset of Input; Reasoning is a subset of Output.
public sealed record TokenShape(long Input, long Cached, long CacheWrite, long Output, long Reasoning, long Total)
{
    public bool Valid => Input >= 0 && Cached >= 0 && CacheWrite >= 0 && Output >= 0 && Reasoning >= 0 &&
        Total >= 0 && Cached <= Input && CacheWrite <= Input - Cached && Reasoning <= Output &&
        (decimal)Total == (decimal)Input + Output;
}

// Append immutable revisions. AvailableAt means when this exact version became observable.
public sealed record CallEvent(ScopeKey Scope, string RequestId, string SessionId, DateTimeOffset AvailableAt,
    DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt, ModeKey Mode, TokenShape? Tokens,
    WorkSource Source = WorkSource.Unknown)
{
    public long Revision { get; init; }
    public CallState State { get; init; } = CallState.Unknown;
    // These are measured deltas, never manufactured from a final response.
    public IReadOnlyList<MeterSlice> MeterSlices { get; init; } = Array.Empty<MeterSlice>();
}
public sealed record MeterSlice(DateTimeOffset From, DateTimeOffset To, DateTimeOffset AvailableAt, TokenShape Tokens);

public sealed record QuotaSample(ScopeKey Scope, DateTimeOffset ObservedAt, DateTimeOffset AvailableAt,
    DateTimeOffset ResetsAt, double Remaining)
{
    public bool ExplicitRestore { get; init; }
    public bool ExplicitExhausted { get; init; }
    // If unknown, no claim is made that an integer 0 is exact exhaustion.
    public double RoundingHalfWidth { get; init; } = 1;
}

// Proven collection coverage. A file's earliest timestamp is NOT coverage evidence.
public sealed record CoverageSpan(ScopeKey Scope, DateTimeOffset From, DateTimeOffset To, DateTimeOffset AvailableAt,
    bool AllAccountCalls, bool RequestStarts)
{
    // Explicit evidence that a lack of starts was not forced by exhausted quota.
    public bool DemandUncensored { get; init; }
}

// Relative metered-use weights, not subscription billing or a fixed weekly Token budget.
// Service must be explicit. Effort is not a speed tier. No built-in prices are supplied.
public sealed record RateVersion(string Version, DateTimeOffset KnownAt, DateTimeOffset EffectiveFrom,
    DateTimeOffset? EffectiveTo, string Model, string Service, double InputPerMillion,
    double CachedPerMillion, double OutputPerMillion, double ExplicitServiceMultiplier)
{
    public double? CacheWritePerMillion { get; init; }
    public bool CacheWriteIncludedInInput { get; init; } = true;
    public string Evidence { get; init; } = "";
    public string WeightUnit { get; init; } = "relative-usage-weight";
}

public sealed record BudgetAnchor(ScopeKey Scope, string Epoch, DateOnly LocalDate, DateTimeOffset CreatedAt,
    double AllowancePoints, string ForecastRevision)
{
    // This is an official window identity, not an inferred duration or a forecast reset.
    public DateTimeOffset? OfficialDeadline { get; init; }
    // A late observation can change the observed epoch key without changing this financial
    // baseline. This exact association becomes usable only at IdentityKnownAt; never backfill it.
    public DateTimeOffset? IdentityKnownAt { get; init; }
}

public sealed record BudgetAnchorResolution(BudgetAnchor? Anchor, bool RequiresWrite,
    bool IsNewBaseline, bool Blocked, string? Note);

public sealed record ForecastOptions
{
    public int HistoryDays { get; init; } = 28;
    public int BinMinutes { get; init; } = 15;
    public double HalfLifeDays { get; init; } = 14;
    public int MinimumCoveredDays { get; init; } = 8;
    public int MinimumCostIntervals { get; init; } = 3;
    public double MinimumCalibrationDrop { get; init; } = 3;
    public int MinimumCalibrationMinutes { get; init; } = 30;
    // A modeling sensitivity allowance, not a claimed official reporting-lag guarantee.
    public int TimingGuardMinutes { get; init; } = 15;
    public int MaximumSnapshotAgeMinutes { get; init; } = 60;
    public double ActivityPriorBins { get; init; } = 8;
    public double RecentDecayHours { get; init; } = 3;
    public double UpperWorkQuantile { get; init; } = .9;
    public double LowerWorkQuantile { get; init; } = .1;
    public bool CalculateDailyBudget { get; init; } = true;
    public bool UseQuotaObservationModel { get; init; }
    public bool AllowPooledCostFallback { get; init; }
    public string Version { get; init; } = "quota-v2-2026-10-19";
}

// Behavioral hints have no request/account attribution or collection-coverage claim.
public sealed record LocalActivityHint(DateTimeOffset From,DateTimeOffset To);

// A local model hint describes a recorded use, with no claim of account-wide coverage.
public sealed record LocalModelHint(DateTimeOffset At, string Model);

public sealed record ForecastInput(ScopeKey Scope, DateTimeOffset Now, IReadOnlyList<CallEvent> Calls,
    IReadOnlyList<QuotaSample> Quotas, IReadOnlyList<CoverageSpan> Coverage, IReadOnlyList<RateVersion> Rates)
{
    public IReadOnlyList<LocalActivityHint> LocalActivity { get; init; } = Array.Empty<LocalActivityHint>();
    public IReadOnlyList<LocalModelHint> LocalModels { get; init; } = Array.Empty<LocalModelHint>();
    public ModeKey? SelectedMode { get; init; }
    public ScenarioMode Scenario { get; init; } = ScenarioMode.ContinueSelection;
    public BudgetAnchor? Anchor { get; init; }
    public ForecastOptions Options { get; init; } = new();
    public string Revision { get; init; } = "";
}

// A null upper means unbounded/unsupported by available evidence, never zero.
public sealed record AmountBand(double Lower, double? Center, double? Upper);
public sealed record ForecastPoint(DateTimeOffset At, AmountBand Remaining);
public sealed record DemandStep(DateTimeOffset From, DateTimeOffset To, AmountBand NewWorkTokens,
    AmountBand QuotaDemand, double? ActiveProbability);
public sealed record CostFactor(double Lower, double Center, double Upper, int Intervals, int Cycles,
    string Basis, bool Pooled);
public sealed record HistoricalCharge(string RequestId, DateTimeOffset AvailableAt, DateTimeOffset From,
    DateTimeOffset To, DateTimeOffset RecordedAt, long Tokens, AmountBand Points, string Epoch, string Basis);
public sealed record EpochInfo(string Key, DateTimeOffset? StartedAt, DateTimeOffset Deadline,
    QuotaSample Latest, bool Restored);
public sealed record EvidenceView(ForecastInput Input, IReadOnlyList<CallEvent> Calls,
    IReadOnlyList<QuotaSample> Quotas, IReadOnlyList<CoverageSpan> Coverage,
    IReadOnlyList<RateVersion> Rates, EpochInfo? Epoch);
public sealed record CalibrationResult(IReadOnlyDictionary<string, CostFactor> Factors,
    IReadOnlyList<HistoricalCharge> Charges, IReadOnlyList<string> Notes, int Intervals, int IndependentCycles);

public sealed record TodayBudget(BudgetAnchor ProposedAnchor, double? RecommendedAdditionalPoints,
    long? RecommendedAdditionalTokens, long RecordedTodayTokens, long? TotalWithAdditionalTokens,
    long? TokensBeyondFrozenAnchor, bool AttributionComplete, string Explanation);

public sealed record ForecastOutput(ForecastStatus Status, RiskGrade Risk, string Reason,
    EpochInfo? Epoch, AmountBand? CurrentBalance, IReadOnlyList<ForecastPoint> Points,
    IReadOnlyList<DemandStep> Demand, DateTimeOffset? CentralExhaustionAt, DateTimeOffset? StressExhaustionAt,
    bool? CentralLastsUntilReset, TodayBudget? Budget, int CoveredDays, int CostIntervals,
    int IndependentCostCycles, IReadOnlyList<string> Notes)
{
    public IReadOnlyList<HistoricalCharge> Charges { get; init; } = Array.Empty<HistoricalCharge>();
    public string Basis { get; init; } = "request-evidence";
    public double? ExhaustionProbability { get; }
    public string BandMeaning { get; } = "经验负载和成本敏感性场景；不是概率区间";
}

public static class BeijingClock
{
    public static readonly TimeSpan Offset = TimeSpan.FromHours(8);
    public static DateOnly Date(DateTimeOffset at) => DateOnly.FromDateTime(at.ToOffset(Offset).DateTime);
    public static DateTimeOffset Midnight(DateTimeOffset at) => new(Date(at).ToDateTime(TimeOnly.MinValue), Offset);
    public static DateTimeOffset Floor(DateTimeOffset at, int minutes = 15)
    {
        var local = at.ToOffset(Offset);
        return Midnight(local).AddMinutes(Math.Floor(local.TimeOfDay.TotalMinutes / minutes) * minutes);
    }
}
