namespace CodexGuardian.Core;

public sealed record QuotaResetCredit(string Id, string? Title, DateTimeOffset GrantedAt,
    DateTimeOffset? ExpiresAt, string Status)
{
    public bool IsAvailable(DateTimeOffset now) => Status == "available" && (ExpiresAt is null || ExpiresAt > now);
    public double? RemainingLifetime(DateTimeOffset now) => ExpiresAt is { } end && end > GrantedAt
        ? Math.Clamp((end-now).TotalSeconds/(end-GrantedAt).TotalSeconds,0,1) : null;
}

public static class QuotaPacing
{
    public static double? TimeRemaining(QuotaWindow window, DateTimeOffset now) =>
        window.WindowMinutes > 0 && window.ResetsAt >= now
            ? Math.Clamp((window.ResetsAt-now).TotalMinutes/window.WindowMinutes*100,0,100) : null;

    public static double? Delta(QuotaWindow window, DateTimeOffset now) =>
        TimeRemaining(window,now) is { } time ? window.RemainingPercent-time : null;

    public static QuotaTarget? Select(QuotaSnapshot snapshot, string selection, DateTimeOffset now)
    {
        var targets=snapshot.GetTargets().Where(t=>t.Window.ResetsAt>now).ToArray();
        return targets.FirstOrDefault(t=>$"{t.BucketId}:{t.Window.WindowMinutes}"==selection)
            ?? targets.OrderBy(t=>t.Window.RemainingPercent).FirstOrDefault();
    }
}
