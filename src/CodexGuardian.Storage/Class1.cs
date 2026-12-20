using System.Text.Json;
using System.Text;
using CodexGuardian.Core;

namespace CodexGuardian.Storage;

public sealed class JsonlQuotaHistoryStore : IQuotaHistoryStore
{
    public const long DefaultMaximumBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly long _maximumBytes;
    private TimeSpan _retention;
    private DateTimeOffset? _lastCompactedAt;
    private readonly SharedHistory _history;

    // Dashboard, tray and budget readers share one immutable snapshot per file.
    // A store keeps its file alive, but closing the last store releases the history.
    private static readonly Dictionary<string, WeakReference<SharedHistory>> Files =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private sealed class SharedHistory : SemaphoreSlim
    {
        public SharedHistory() : base(1, 1) { }
        public HistoryReadSnapshot? Snapshot;
        public QuotaHistoryEntry? LastAppended;
    }

    private static SharedHistory ForPath(string path)
    {
        lock (Files)
        {
            if (Files.TryGetValue(path, out var weak) && weak.TryGetTarget(out var current)) return current;
            if (Files.Count >= 32)
                foreach (var key in Files.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray())
                    Files.Remove(key);
            var history = new SharedHistory();
            Files[path] = new(history);
            return history;
        }
    }

    public JsonlQuotaHistoryStore(
        string? path = null,
        TimeSpan? retention = null,
        long maximumBytes = DefaultMaximumBytes)
    {
        _path = Path.GetFullPath(path ?? GuardianDataPaths.GetFilePath("quota-history.jsonl"));
        _history = ForPath(_path);
        _retention = retention ?? TimeSpan.FromDays(90);
        _maximumBytes = maximumBytes;
        ArgumentOutOfRangeException.ThrowIfLessThan(_retention, TimeSpan.FromDays(7));
        ArgumentOutOfRangeException.ThrowIfLessThan(_maximumBytes, 1024);
    }

    public void SetRetention(TimeSpan retention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retention, TimeSpan.FromDays(7));
        _retention = retention;
    }

    public async Task AppendAsync(QuotaSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if(snapshot.RefreshFailed) return;
        var entry = FromSnapshot(snapshot);
        await _history.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var before = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (before.Entries.LastOrDefault()?.CapturedAt == entry.CapturedAt ||
                _history.LastAppended?.CapturedAt == entry.CapturedAt) return;
            if (_history.LastAppended is { } last && last.AccountScope == entry.AccountScope &&
                entry.CapturedAt >= last.CapturedAt && entry.CapturedAt - last.CapturedAt < TimeSpan.FromMinutes(15) &&
                last.FiveHourRemainingPercent==entry.FiveHourRemainingPercent && last.WeeklyRemainingPercent==entry.WeeklyRemainingPercent &&
                last.FiveHourResetsAt==entry.FiveHourResetsAt && last.WeeklyResetsAt==entry.WeeklyResetsAt &&
                last.ResetCreditsAvailable==entry.ResetCreditsAvailable && last.ExtraCredits==entry.ExtraCredits &&
                JsonSerializer.Serialize(last.Buckets?.Select(b=>new {b.Id,b.Windows,b.Credits}))==JsonSerializer.Serialize(entry.Buckets?.Select(b=>new {b.Id,b.Windows,b.Credits}))) return;
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(entry);
            var line = (before.Terminated ? "" : Environment.NewLine) + json + Environment.NewLine;
            await File.AppendAllTextAsync(_path, line, cancellationToken).ConfigureAwait(false);
            var stamp = Stat();
            _history.Snapshot = null;
            if (stamp.Length == before.Stamp.Length + Encoding.UTF8.GetByteCount(line) &&
                TryParse(json, out var persisted))
            {
                // Use the persisted value so mutable provider collections cannot change history.
                var index = Bound(before.Entries, entry.CapturedAt, upper: true);
                var entries = new QuotaHistoryEntry[before.Entries.Length + 1];
                Array.Copy(before.Entries, entries, index);
                entries[index] = persisted!;
                Array.Copy(before.Entries, index, entries, index + 1, before.Entries.Length - index);
                _history.Snapshot = new(stamp, entries, true, before.Clean && index == before.Entries.Length);
                _history.LastAppended = persisted;
            }
            var exceedsSizeBudget = stamp.Length > _maximumBytes;
            if (exceedsSizeBudget ||
                _lastCompactedAt is null ||
                entry.CapturedAt - _lastCompactedAt >= TimeSpan.FromDays(1))
            {
                await CompactCoreAsync(entry.CapturedAt - _retention, cancellationToken, automatic: true).ConfigureAwait(false);
                _lastCompactedAt = entry.CapturedAt;
            }
        }
        finally
        {
            _history.Release();
        }
    }

    public async Task CompactAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await _history.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await CompactCoreAsync(now - _retention, cancellationToken).ConfigureAwait(false);
            _lastCompactedAt = now;
        }
        finally
        {
            _history.Release();
        }
    }

    public async Task<IReadOnlyList<QuotaHistoryEntry>> ReadSinceAsync(
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        await _history.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = await LoadAsync(cancellationToken).ConfigureAwait(false);
            var index = Bound(snapshot.Entries, since);
            var result = snapshot.Entries[index..];
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally { _history.Release(); }
    }

    private static int Bound(QuotaHistoryEntry[] entries, DateTimeOffset at, bool upper = false)
    {
        int left = 0, right = entries.Length;
        while (left < right)
        {
            var mid = left + (right - left) / 2;
            var time = entries[mid].CapturedAt;
            if (time < at || (upper && time == at)) left = mid + 1;
            else right = mid;
        }
        return left;
    }

    private FileStamp Stat()
    {
        var file = new FileInfo(_path);
        return file.Exists ? new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc) : default;
    }

    // Called only under the file gate. Parse UTF-8 directly and retain at most one partial line.
    private async ValueTask<HistoryReadSnapshot> LoadAsync(CancellationToken token)
    {
        var stamp = Stat();
        if (_history.Snapshot is { } hit && hit.Stamp == stamp) return hit;
        _history.LastAppended = null;
        if (stamp.Length == 0) return _history.Snapshot = new(stamp, [], true, true);

        var entries = new List<QuotaHistoryEntry>();
        var clean = true;
        var sorted = true;
        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        int pending = 0;
        void ParseRecord(ReadOnlySpan<byte> line)
        {
            if (entries.Count == 0 && line.StartsWith(Encoding.UTF8.Preamble)) line = line[Encoding.UTF8.Preamble.Length..];
            if (!TryParse(line, out var next)) { clean = false; return; }
            if (entries.Count > 0 && entries[^1].CapturedAt > next!.CapturedAt) sorted = false;
            entries.Add(next!);
        }
        void ParseLine(int start, int length)
        {
            var line = buffer.AsSpan(start, length);
            if (line.EndsWith("\r"u8)) line = line[..^1];
            int index;
            while ((index = line.IndexOf((byte)'\r')) >= 0)
            {
                ParseRecord(line[..index]);
                line = line[(index + 1)..];
            }
            ParseRecord(line);
        }
        while (true)
        {
            if (pending == buffer.Length) Array.Resize(ref buffer, checked(buffer.Length * 2));
            var read = await stream.ReadAsync(buffer.AsMemory(pending), token).ConfigureAwait(false);
            if (read == 0) break;
            var end = pending + read;
            var pos = 0;
            while (true)
            {
                var stop = Array.IndexOf(buffer, (byte)'\n', pending, end - pending);
                if (stop < 0) break;
                ParseLine(pos, stop - pos);
                pending = pos = stop + 1;
            }
            pending = end - pos;
            if (pending > 0) Buffer.BlockCopy(buffer, pos, buffer, 0, pending);
        }
        if (pending != 0) ParseLine(0, pending);
        token.ThrowIfCancellationRequested();
        var ordered = sorted ? entries.ToArray() : entries.OrderBy(e => e.CapturedAt).ToArray();
        var snapshot = new HistoryReadSnapshot(stamp, ordered, pending == 0, clean && sorted);
        _history.Snapshot = Stat() == stamp ? snapshot : null;
        return snapshot;
    }

    public static bool TryParse(string line, out QuotaHistoryEntry? entry) =>
        TryParse(Encoding.UTF8.GetBytes(line), out entry);

    private static bool TryParse(ReadOnlySpan<byte> line, out QuotaHistoryEntry? entry)
    {
        entry = null;
        try
        {
            entry = JsonSerializer.Deserialize<QuotaHistoryEntry>(line);
            if (entry is null || string.IsNullOrWhiteSpace(entry.Source)) return false;
            var fiveHourValid = entry.FiveHourRemainingPercent is >= 0 and <= 100 && entry.FiveHourResetsAt is not null;
            var fiveHourAbsent = entry.FiveHourRemainingPercent is null && entry.FiveHourResetsAt is null;
            var weeklyValid = entry.WeeklyRemainingPercent is >= 0 and <= 100 && entry.WeeklyResetsAt is not null;
            var weeklyAbsent = entry.WeeklyRemainingPercent is null && entry.WeeklyResetsAt is null;
            var bucketsValid = entry.Buckets is { Count: > 0 } buckets && buckets.All(bucket =>
                !string.IsNullOrWhiteSpace(bucket.Id) &&
                !string.IsNullOrWhiteSpace(bucket.Name) &&
                bucket.Windows is { Count: > 0 } &&
                bucket.Windows.All(window => window.UsedPercent is >= 0 and <= 100 && window.WindowMinutes > 0));
            return (fiveHourValid || weeklyValid || bucketsValid) &&
                   (fiveHourValid || fiveHourAbsent) &&
                   (weeklyValid || weeklyAbsent);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public async Task ExportSanitizedAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var entries = await ReadSinceAsync(DateTimeOffset.MinValue, cancellationToken).ConfigureAwait(false);
        var summary = new
        {
            schema = 1,
            generated_at = DateTimeOffset.UtcNow,
            privacy = "Quota percentages, reset times and provider labels only. No prompts, responses, code or credentials.",
            entries,
        };
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            destinationPath,
            JsonSerializer.Serialize(summary, IndentedJsonOptions),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _history.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(_path, string.Empty, cancellationToken).ConfigureAwait(false);
            _history.Snapshot = null;
            _history.LastAppended = null;
            _lastCompactedAt = null;
        }
        finally
        {
            _history.Release();
        }
    }

    private static QuotaHistoryEntry FromSnapshot(QuotaSnapshot snapshot) => new(
        snapshot.CapturedAt,
        snapshot.FiveHour?.RemainingPercent,
        snapshot.Weekly?.RemainingPercent,
        snapshot.FiveHour?.ResetsAt,
        snapshot.Weekly?.ResetsAt,
        snapshot.Source,
        snapshot.FiveHourObservedAt,
        snapshot.WeeklyObservedAt,
        snapshot.Buckets,
        snapshot.ResetCreditsAvailable, snapshot.AccountScope)
        {ExtraCredits=snapshot.ExtraCredits,ExtraCreditsObservedAt=snapshot.ExtraCreditsObservedAt};

    private async Task CompactCoreAsync(DateTimeOffset cutoff, CancellationToken token, bool automatic = false)
    {
        if (!File.Exists(_path)) return;
        var snapshot = await LoadAsync(token).ConfigureAwait(false);
        var entries = snapshot.Entries;
        var first = Bound(entries, cutoff);
        if (automatic && first == 0 && snapshot.Clean && snapshot.Terminated && snapshot.Stamp.Length <= _maximumBytes) return;

        var newline = Encoding.UTF8.GetBytes(Environment.NewLine);
        var lines = new List<byte[]>();
        var retainedBytes = 0L;
        var end = entries.Length;
        for (var index = entries.Length - 1; index >= first; index--)
        {
            token.ThrowIfCancellationRequested();
            var line = JsonSerializer.SerializeToUtf8Bytes(entries[index]);
            var size = line.Length + newline.Length;
            if (retainedBytes + size > _maximumBytes)
            {
                if (lines.Count > 0) break;
                end = index;
                continue;
            }
            lines.Add(line);
            retainedBytes += size;
        }
        var temp = _path + ".compacting";
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
        {
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                await output.WriteAsync(lines[i], token).ConfigureAwait(false);
                await output.WriteAsync(newline, token).ConfigureAwait(false);
            }
        }
        token.ThrowIfCancellationRequested();
        if (Stat() != snapshot.Stamp) throw new IOException("Quota history changed during compaction.");
        File.Move(temp, _path, overwrite: true);
        _history.Snapshot = new(Stat(), entries[(end - lines.Count)..end], true, true);
    }

    private readonly record struct FileStamp(long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc);
    private sealed record HistoryReadSnapshot(FileStamp Stamp, QuotaHistoryEntry[] Entries, bool Terminated, bool Clean);

    public void Dispose() => GC.SuppressFinalize(this);
}
