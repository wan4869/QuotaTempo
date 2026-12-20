using System.Text.Json;
using CodexGuardian.Core;

namespace CodexGuardian.Storage;

public sealed record NotificationDecisionEntry(
    DateTimeOffset EvaluatedAt,
    NotificationLevel Level,
    string Reason,
    string Outcome,
    DateTimeOffset FiveHourResetsAt,
    string? AlertKey = null);

public sealed class NotificationDecisionStore : IDisposable
{
    private const long MaximumLogBytes = 512 * 1024;
    private const int CompactedEntryCount = 500;
    private readonly string _path;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private string? _lastSignature;

    public NotificationDecisionStore(string? path = null)
    {
        _path = path ?? GuardianDataPaths.GetFilePath("notification-decisions.jsonl");
    }

    public async Task<bool> TryAppendIfChangedAsync(
        Advice advice,
        QuotaSnapshot snapshot,
        bool delivered,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var target = advice.Target ?? snapshot.GetPreferredTarget(now);
        if (target is null) return false;
        var outcome = delivered ? "delivered" : "suppressed";
        var alertKey = BuildAlertKey(advice, target);
        var signature = $"{advice.Level}|{advice.Reason}|{outcome}|{alertKey}";
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (signature == _lastSignature) return false;
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var entry = new NotificationDecisionEntry(
                now,
                advice.Level,
                advice.Reason,
                outcome,
                target.Window.ResetsAt,
                alertKey);
            await File.AppendAllTextAsync(
                _path,
                JsonSerializer.Serialize(entry) + Environment.NewLine,
                cancellationToken).ConfigureAwait(false);
            _lastSignature = signature;
            if (new FileInfo(_path).Length > MaximumLogBytes)
                await CompactAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> WasDeliveredAsync(
        Advice advice,
        QuotaSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var target = advice.Target ?? snapshot.GetPreferredTarget(DateTimeOffset.UtcNow);
        if (target is null || !File.Exists(_path)) return false;
        var alertKey = BuildAlertKey(advice, target);
        try
        {
            await using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                useAsync: true);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                NotificationDecisionEntry? entry;
                try { entry = JsonSerializer.Deserialize<NotificationDecisionEntry>(line); }
                catch (JsonException) { continue; }
                if (entry?.Outcome == "delivered" && string.Equals(entry.AlertKey, alertKey, StringComparison.Ordinal))
                    return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return false;
    }

    private static string BuildAlertKey(Advice advice, QuotaTarget target) =>
        $"{target.AlertKey}:{advice.AlertKind}";

    private async Task CompactAsync(CancellationToken cancellationToken)
    {
        var lines = await File.ReadAllLinesAsync(_path, cancellationToken).ConfigureAwait(false);
        var retained = lines.TakeLast(CompactedEntryCount);
        await File.WriteAllLinesAsync(_path, retained, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _writeLock.Dispose();
}
