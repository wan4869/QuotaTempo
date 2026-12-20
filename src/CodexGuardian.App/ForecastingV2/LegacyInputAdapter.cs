// Add this file to the EXISTING application/core that already owns the types in the attachment.
// Do not add it to the standalone Core/QuotaForecast.Core.csproj.
using System;
using System.Collections.Generic;
using System.Linq;
using CodexGuardian.Core.ForecastingV2;

namespace CodexGuardian.Core;

public sealed record LegacyAdapterResult(ForecastInput? Input, IReadOnlyList<string> Notes);

public static class LegacyInputAdapter
{
    private static readonly string[] MissingScope = ["缺少明确账号作用域或官方周窗口，不能创建跨账号推定。"];
    /// <summary>
    /// readCallEvidence returns immutable, genuinely observed timing/account metadata. A null
    /// result never implies a known start time or verified account. For an old import, the
    /// import's observation time is AvailableAt; Timestamp is only its record/completion ledger time.
    /// </summary>
    public static LegacyAdapterResult Create(QuotaSnapshot snapshot, TokenUsageReport report,
        IReadOnlyList<QuotaHistoryEntry> history, DateTimeOffset now, ModeKey? selectedMode,
        IReadOnlyList<RateVersion> rates, IReadOnlyList<CoverageSpan> coverage,
        Func<TokenUsageRow, CallEvent?>? readCallEvidence = null,
        Func<QuotaHistoryEntry, DateTimeOffset?>? readQuotaAvailableAt = null,
        BudgetAnchor? anchor = null, string revision = "", bool legacyRowsVerifiedForThisScope = false,
        IReadOnlyList<CallEvent>? additionalCallEvidence = null)
    {
        var notes = new HashSet<string>();
        var target = snapshot.GetTargets().FirstOrDefault(t => t.BucketId == "codex" && t.Window.WindowMinutes == 10080);
        var window = target?.Window ?? (snapshot.Buckets is {Count: > 0} ? null : snapshot.Weekly);
        if (string.IsNullOrWhiteSpace(snapshot.AccountScope) || window is null || window.WindowMinutes != 10080)
            return new(null, MissingScope);
        var scope = new ScopeKey(snapshot.AccountScope, target?.BucketId ?? "codex");
        var calls = new List<CallEvent>();
        var rawRequestIds = (additionalCallEvidence ?? Array.Empty<CallEvent>())
            .Where(c => c.Scope == scope && c.AvailableAt <= now && (c.StartedAt is null || c.StartedAt <= now))
            .Select(c => c.RequestId).ToHashSet(StringComparer.Ordinal);
        foreach (var row in report.Rows.Where(r => r.Timestamp <= now))
        {
            var evidence = readCallEvidence?.Invoke(row);
            if (evidence is not null)
            {
                if (evidence.Scope != scope || evidence.RequestId != row.ResponseId || evidence.SessionId != row.SessionId)
                { notes.Add("调用元数据与目标账号/桶/请求身份不符，未合并。"); continue; }
                calls.Add(evidence);
            }
            else if (rawRequestIds.Contains(row.ResponseId))
            {
                // Legacy file ordinals and real event revisions are different sequences.
                // Do not let an imported fallback outrank a genuine open/final event.
                continue;
            }
            else if (legacyRowsVerifiedForThisScope && !row.Model.Contains("spark", StringComparison.OrdinalIgnoreCase))
            {
                var u = row.Usage;
                calls.Add(new(scope, row.ResponseId, row.SessionId, now, null, row.Timestamp,
                    new(row.Model, row.Effort, row.ServiceTier ?? "unknown"),
                    new(u.InputTokens, u.CachedInputTokens, u.CacheWriteInputTokens, u.OutputTokens,
                        u.ReasoningOutputTokens, u.TotalTokens), WorkSource.Unknown)
                { Revision = row.RecordOrdinal ?? 0, State = CallState.Completed });
                notes.Add("旧调用按本次导入时间可见、按原时间戳计记录日；缺少真实发起时间，不能重建过去的活动状态。");
            }
            else notes.Add("没有本账号的调用归属证据，旧调用没有被自动贴到当前账号。");
        }
        // Starts, open tasks, terminal events without a Token row, and their immutable
        // meter revisions must be accepted even when the legacy report has no matching row.
        foreach (var call in additionalCallEvidence ?? Array.Empty<CallEvent>())
        {
            if (call.Scope == scope) calls.Add(call);
            else notes.Add("原始调用事件不属于目标账号/桶，未合并。");
        }
        var quotas = new List<QuotaSample>();
        foreach (var entry in history)
        {
            if (!string.Equals(entry.AccountScope, scope.Account, StringComparison.Ordinal)) continue;
            DateTimeOffset? observed = entry.WeeklyObservedAt;
            DateTimeOffset? reset = entry.WeeklyResetsAt;
            double? remaining = entry.WeeklyRemainingPercent;
            if (entry.Buckets is { Count: > 0 })
            {
                var bucket = entry.Buckets.FirstOrDefault(b => b.Id == scope.Bucket);
                var historicalWindow = bucket?.Windows.FirstOrDefault(w => w.WindowMinutes == 10080);
                if (historicalWindow is null || bucket?.ObservedAt is null)
                { notes.Add("历史包含额度桶，但目标周桶或其观测时刻缺失，未用顶层其他窗口代替。"); continue; }
                observed = bucket.ObservedAt; reset = historicalWindow.ResetsAt; remaining = historicalWindow.RemainingPercent;
            }
            // Only the legacy bucket-less format uses its original Codex Weekly fields.
            if (observed is null || reset is null || remaining is null) continue;
            var known = readQuotaAvailableAt?.Invoke(entry);
            if (known is null) notes.Add("旧额度快照缺少首次可见时间，按本次导入时才可见；不据此伪造严格历史回放。");
            quotas.Add(new(scope, observed.Value, known ?? now, reset.Value, remaining.Value));
        }
        // This exact live snapshot is known now. Its ObservedAt can legitimately be older.
        var snapshotObserved = target?.ObservedAt ?? snapshot.WeeklyObservedAt ?? snapshot.CapturedAt;
        quotas.Add(new(scope, snapshotObserved, now, window.ResetsAt, window.RemainingPercent));
        if (selectedMode is { } mode && string.IsNullOrWhiteSpace(mode.Service))
        { selectedMode = mode with { Service = "unknown" }; notes.Add("未来服务模式未知，未默认为标准服务。"); }
        var input = new ForecastInput(scope, now, calls, quotas, coverage.Where(c => c.Scope == scope).ToArray(), rates)
        { SelectedMode = selectedMode, Anchor = anchor, Revision = revision };
        return new(input, notes.Distinct().ToArray());
    }
}
