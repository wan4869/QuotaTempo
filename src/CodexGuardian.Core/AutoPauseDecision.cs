namespace CodexGuardian.Core;

public sealed record AutoPauseRules(bool Enabled=false,DateTimeOffset? ScheduledAt=null,int? RemainingPercent=null,bool OnRefill=false)
{
    public int? CountdownMinutes {get;init;}
}
[Flags]
public enum AutoPauseReason { None=0, Scheduled=1, LowQuota=2, Refilled=4 }

public sealed class AutoPauseDecision
{
    private QuotaSnapshot? _previous;
    private bool _lowLatched;
    private int? _lastThreshold;
    private DateTimeOffset? _attemptedSchedule;
    private string? _ownResetAccount;
    private DateTimeOffset? _ownResetUntil;
    private bool _ownResetPending;
    public bool IsLowLatched=>_lowLatched;
    public bool OwnResetProtected=>_ownResetPending || _ownResetUntil>DateTimeOffset.UtcNow;
    public QuotaSnapshot? Previous=>_previous;
    public void RestoreObservation(QuotaSnapshot previous,AutoPauseRules rules,bool low)
    {
        _previous=previous;
        _lastThreshold=rules.RemainingPercent;
        _lowLatched=low && rules.Enabled;
    }
    public void BeginOwnReset(string? account){_ownResetAccount=account;_ownResetPending=true;}
    public void EndOwnReset(bool confirmed,DateTimeOffset now)
    {_ownResetPending=false;_ownResetUntil=confirmed ? now.AddMinutes(5) : null;}
    public AutoPauseReason Evaluate(AutoPauseRules rules,DateTimeOffset? completedSchedule,QuotaSnapshot? snapshot,DateTimeOffset now)
    {
        var reason=AutoPauseReason.None;
        if(rules.Enabled && rules.ScheduledAt is {} at && now>=at && completedSchedule!=at && _attemptedSchedule!=at)
        {reason|=AutoPauseReason.Scheduled;_attemptedSchedule=at;}
        var target=snapshot?.GetTargets().FirstOrDefault(t=>t.BucketId=="codex" && t.Window.WindowMinutes==10080);
        if(snapshot is null || snapshot.RefreshFailed || target is null || QuotaSnapshot.GetFreshness(target.ObservedAt,now)!=DataFreshness.Fresh)return reason;
        var changedAccount=_previous?.AccountScope!=snapshot.AccountScope;
        if(!rules.Enabled || changedAccount || _lastThreshold!=rules.RemainingPercent)_lowLatched=false;
        _lastThreshold=rules.RemainingPercent;
        var remaining=target.Window.RemainingPercent;
        if(rules.Enabled && rules.RemainingPercent is {} threshold)
        {
            if(remaining>threshold)_lowLatched=false;
            else if(!_lowLatched){reason|=AutoPauseReason.LowQuota;_lowLatched=true;}
        }
        var prior=_previous?.GetTargets().FirstOrDefault(t=>t.BucketId=="codex" && t.Window.WindowMinutes==10080);
        var ownReset= !changedAccount && _ownResetAccount==snapshot.AccountScope;
        if(ownReset && _ownResetPending)return reason;
        if(!changedAccount && prior is not null && target.ObservedAt>prior.ObservedAt && prior.Window.RemainingPercent<100 && remaining==100)
        {
            if(rules.Enabled && rules.OnRefill && !(ownReset && _ownResetUntil>=now))reason|=AutoPauseReason.Refilled;
            _ownResetUntil=null;
        }
        _previous=snapshot;
        return reason;
    }
}
