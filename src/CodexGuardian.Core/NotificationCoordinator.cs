namespace CodexGuardian.Core;

public sealed class NotificationCoordinator(TimeSpan? cooldown = null)
{
    private readonly TimeSpan _cooldown = cooldown ?? TimeSpan.FromMinutes(30);
    private DateTimeOffset? _lastDeliveredAt;
    private int? _lastRemainingPercent;
    private NotificationLevel _lastLevel = NotificationLevel.Silent;
    private string? _lastTargetKey;
    private DateTimeOffset? _silencedUntil;

    public bool ShouldDeliver(Advice advice, QuotaSnapshot snapshot, DateTimeOffset now)
    {
        if (advice.Level < NotificationLevel.Passive) return false;
        var target = advice.Target ?? snapshot.GetPreferredTarget(now);
        if (target is null) return false;
        if (_silencedUntil is { } silencedUntil && now < silencedUntil) return false;

        if (_lastDeliveredAt is { } lastDelivered && now - lastDelivered < _cooldown)
        {
            var severityIncreased = advice.Level > _lastLevel;
            var quotaDroppedMaterially = _lastRemainingPercent is { } previous &&
                                         previous - target.Window.RemainingPercent >= 5;
            var targetKey = $"{target.BucketId}:{target.Window.WindowMinutes}";
            var targetChanged = !string.Equals(_lastTargetKey, targetKey, StringComparison.Ordinal);
            if (!severityIncreased && !quotaDroppedMaterially && !targetChanged) return false;
        }

        _lastDeliveredAt = now;
        _lastRemainingPercent = target.Window.RemainingPercent;
        _lastLevel = advice.Level;
        _lastTargetKey = $"{target.BucketId}:{target.Window.WindowMinutes}";
        return true;
    }

    public void SilenceUntil(DateTimeOffset resetAt) => _silencedUntil = resetAt;

    public void ResetSilence(DateTimeOffset now)
    {
        if (_silencedUntil is { } silencedUntil && now >= silencedUntil)
            _silencedUntil = null;
    }
}
