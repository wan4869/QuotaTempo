using System.Buffers;
using System.Text;
using System.Text.Json;
using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed class CodexSessionQuotaProvider : IQuotaProvider
{
    private const int TailBytes = 4 * 1024 * 1024;
    private readonly string _sessionsRoot;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, CachedFileSnapshot> _fileCache = new(StringComparer.OrdinalIgnoreCase);

    public CodexSessionQuotaProvider(string? sessionsRoot = null, TimeProvider? timeProvider = null)
    {
        _sessionsRoot = sessionsRoot ?? Path.Combine(
            Environment.GetEnvironmentVariable("USERPROFILE") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".codex",
            "sessions");
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string Name => "Codex local session metadata";

    public async Task<QuotaReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_sessionsRoot))
            return QuotaReadResult.Failure("sessions_not_found", "Codex session directory was not found.");

        string[] files;
        try
        {
            files = new DirectoryInfo(_sessionsRoot).EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories)
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .Take(12)
                .Select(info => info.FullName)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return QuotaReadResult.Failure("sessions_unreadable", exception.Message);
        }

        var activeFiles = files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var cachedFile in _fileCache.Keys.Where(file => !activeFiles.Contains(file)).ToArray())
            _fileCache.Remove(cachedFile);

        QuotaSnapshot? aggregate = null;
        foreach (var file in files)
        {
            var snapshot = await ReadLatestFromFileAsync(file, cancellationToken).ConfigureAwait(false);
            aggregate = Merge(aggregate, snapshot, _timeProvider.GetUtcNow());
        }

        if (aggregate is not null) return QuotaReadResult.Success(aggregate);

        return QuotaReadResult.Failure(
            "quota_metadata_not_found",
            "No Codex rate-limit metadata was found. Run a Codex task, then refresh.");
    }

    private async Task<QuotaSnapshot?> ReadLatestFromFileAsync(
        string file,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(file);
        if (_fileCache.TryGetValue(file, out var cached) &&
            fileInfo.Exists && cached.Created == fileInfo.CreationTimeUtc && cached.Length == fileInfo.Length &&
            cached.LastWriteTimeUtc == fileInfo.LastWriteTimeUtc)
            return cached.Snapshot;

        try
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var length = stream.Length;
            var count = (int)Math.Min(length, TailBytes);
            var start = length - count;
            stream.Position = start;
            var bytes = ArrayPool<byte>.Shared.Rent(count);
            try
            {
                await stream.ReadExactlyAsync(bytes.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                var latest = ScanTail(bytes.AsMemory(0, count), start > 0, cancellationToken);
                if (fileInfo.Exists && fileInfo.Length == length)
                    _fileCache[file] = new(length, fileInfo.LastWriteTimeUtc, fileInfo.CreationTimeUtc, latest);
                return latest;
            }
            finally { ArrayPool<byte>.Shared.Return(bytes); }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private QuotaSnapshot? ScanTail(ReadOnlyMemory<byte> tail, bool skipPartial, CancellationToken token)
    {
        QuotaSnapshot? latest = null;
        if (!skipPartial && tail.Span.StartsWith(Encoding.UTF8.Preamble)) tail = tail[Encoding.UTF8.Preamble.Length..];
        while (!tail.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var end = tail.Span.IndexOfAny((byte)'\r', (byte)'\n');
            var line = end < 0 ? tail : tail[..end];
            tail = end < 0 ? default : tail[(end + 1)..];
            if (skipPartial) { skipPartial = false; continue; }
            // Avoid decoding multi-megabyte tool output and images just to find a quota event.
            if (line.Span.IndexOf("\"rate_limits\""u8) < 0) continue;
            if (SessionRateLimitParser.TryParse(line, _timeProvider.GetUtcNow(), out var parsed))
                latest = Merge(latest, parsed, _timeProvider.GetUtcNow());
        }
        return latest;
    }

    internal static QuotaSnapshot? Merge(QuotaSnapshot? current, QuotaSnapshot? candidate, DateTimeOffset now)
    {
        if (candidate is null) return current;
        if (current is null) return candidate with { Freshness = QuotaSnapshot.GetFreshness(candidate.CapturedAt, now) };

        var useCandidateFiveHour = candidate.FiveHour is not null &&
            (current.FiveHour is null || candidate.FiveHourObservedAt >= current.FiveHourObservedAt);
        var useCandidateWeekly = candidate.Weekly is not null &&
            (current.Weekly is null || candidate.WeeklyObservedAt >= current.WeeklyObservedAt);
        var capturedAt = current.CapturedAt >= candidate.CapturedAt ? current.CapturedAt : candidate.CapturedAt;
        var newer = candidate.CapturedAt >= current.CapturedAt ? candidate : current;
        var creditSource=new[]{current,candidate}.Where(s=>s.AccountScope==newer.AccountScope && s.ExtraCredits is not null)
            .OrderByDescending(s=>s.ExtraCreditsObservedAt??s.CapturedAt).FirstOrDefault();

        return new(
            capturedAt,
            newer.Source,
            useCandidateFiveHour ? candidate.FiveHour : current.FiveHour,
            useCandidateWeekly ? candidate.Weekly : current.Weekly,
            QuotaSnapshot.GetFreshness(capturedAt, now),
            newer.PlanType ?? current.PlanType ?? candidate.PlanType,
            useCandidateFiveHour ? candidate.FiveHourObservedAt : current.FiveHourObservedAt,
            useCandidateWeekly ? candidate.WeeklyObservedAt : current.WeeklyObservedAt)
        {
            Buckets = MergeBuckets(current, candidate),
            ResetCreditsAvailable = newer.ResetCreditsAvailable,
            ResetCredits = newer.ResetCredits,
            AccountScope = newer.AccountScope,
            RefreshFailed = newer.RefreshFailed,
            ExtraCredits=creditSource?.ExtraCredits,
            ExtraCreditsObservedAt=creditSource?.ExtraCreditsObservedAt??creditSource?.CapturedAt,
        };
    }

    private static QuotaBucket[] MergeBuckets(QuotaSnapshot current, QuotaSnapshot candidate)
    {
        var buckets = new Dictionary<string, QuotaBucket>(StringComparer.OrdinalIgnoreCase);
        var orderedSnapshots = current.CapturedAt <= candidate.CapturedAt
            ? new[] { current, candidate }
            : new[] { candidate, current };
        foreach (var source in orderedSnapshots)
        {
            foreach (var bucket in source.Buckets)
                buckets[bucket.Id] = bucket;
        }
        return buckets.Values.ToArray();
    }

    private sealed record CachedFileSnapshot(long Length, DateTime LastWriteTimeUtc, DateTime Created, QuotaSnapshot? Snapshot);
}

public static class SessionRateLimitParser
{
    public static bool TryParse(string line, DateTimeOffset now, out QuotaSnapshot? snapshot) =>
        TryParse(Encoding.UTF8.GetBytes(line), now, out snapshot);

    internal static bool TryParse(ReadOnlyMemory<byte> line, DateTimeOffset now, out QuotaSnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (!root.TryGetProperty("payload", out var payload) ||
                !payload.TryGetProperty("rate_limits", out var limits) ||
                limits.ValueKind != JsonValueKind.Object)
                return false;

            QuotaWindow? fiveHour = null;
            QuotaWindow? weekly = null;
            foreach (var propertyName in new[] { "primary", "secondary" })
            {
                if (!limits.TryGetProperty(propertyName, out var element) ||
                    !TryReadWindow(element, out var window)) continue;
                if (window!.WindowMinutes == 300) fiveHour = window;
                else if (window.WindowMinutes == 10080) weekly = window;
            }
            if (fiveHour is null && weekly is null) return false;

            var capturedAt = ReadTimestamp(root, now);
            var planType = limits.TryGetProperty("plan_type", out var plan) && plan.ValueKind == JsonValueKind.String
                ? plan.GetString()
                : null;

            var windows = new[] { fiveHour, weekly }.Where(window => window is not null).Cast<QuotaWindow>().ToArray();
            snapshot = new(
                capturedAt,
                "Codex local session metadata",
                fiveHour!,
                weekly!,
                QuotaSnapshot.GetFreshness(capturedAt, now),
                planType,
                fiveHour is null ? null : capturedAt,
                weekly is null ? null : capturedAt)
            {
                Buckets = [new("codex", "Codex 主额度", windows, planType, capturedAt)],
            };
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryReadWindow(JsonElement element, out QuotaWindow? window)
    {
        window = null;
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("used_percent", out var usedElement) ||
            !element.TryGetProperty("window_minutes", out var minutesElement) ||
            !element.TryGetProperty("resets_at", out var resetElement) ||
            !minutesElement.TryGetInt32(out var minutes) ||
            !resetElement.TryGetInt64(out var resetUnix) ||
            !usedElement.TryGetDouble(out var usedValue) ||
            usedValue is < 0 or > 100 ||
            minutes <= 0)
            return false;

        var used = (int)Math.Round(usedValue, MidpointRounding.AwayFromZero);
        window = new(used, minutes, DateTimeOffset.FromUnixTimeSeconds(resetUnix));
        return true;
    }

    private static DateTimeOffset ReadTimestamp(JsonElement root, DateTimeOffset fallback)
    {
        if (root.TryGetProperty("timestamp", out var timestamp) &&
            timestamp.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(timestamp.GetString(), out var parsed))
            return parsed;

        return fallback;
    }
}
