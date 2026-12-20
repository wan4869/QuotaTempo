using CodexGuardian.Core;

namespace CodexGuardian.App;

internal static class QuotaDisplayPolicy
{
    public static bool IsPro(QuotaSnapshot? snapshot)
    {
        var plan=snapshot?.PlanType ?? snapshot?.Buckets.FirstOrDefault(b=>b.Id=="codex")?.PlanType;
        return plan?.Trim().ToLowerInvariant() is "pro" or "prolite";
    }

    // Display only: keep the provider's windows intact for accounting and alerts.
    public static IEnumerable<QuotaTarget> Targets(QuotaSnapshot? snapshot)=>
        (snapshot?.GetTargets() ?? []).Where(t=>!IsPro(snapshot) || t.Window.WindowMinutes!=300);

    public static QuotaTarget? Select(QuotaSnapshot snapshot,string selection,DateTimeOffset now)
    {
        var targets=Targets(snapshot).Where(t=>t.Window.ResetsAt>now).ToArray();
        return targets.FirstOrDefault(t=>$"{t.BucketId}:{t.Window.WindowMinutes}"==selection)
            ?? targets.OrderBy(t=>t.Window.RemainingPercent).FirstOrDefault();
    }
}
