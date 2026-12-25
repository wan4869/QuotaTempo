using System.IO;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.App;

public sealed class AutoPauseService : IDisposable
{
    private readonly AutoPauseDecision _decision=new();
    private bool _running;
    internal bool Busy=>_running || _decision.OwnResetProtected;
    internal bool Low=>_decision.IsLowLatched;
    internal QuotaSnapshot? Previous=>_decision.Previous;
    internal QuotaSnapshot? RestoreObservation(AutoPauseRules rules,string? observation)
    {
        var snapshot=ParseObservation(observation);
        if(snapshot is null)return null;
        _decision.RestoreObservation(snapshot,rules,Environment.GetEnvironmentVariable("QT_LOW")=="1");
        return snapshot.Freshness==DataFreshness.Fresh ? snapshot : null;
    }

    internal static QuotaSnapshot? ParseObservation(string? observation)
    {
        try
        {
            if(string.IsNullOrEmpty(observation))return null;
            var entry=System.Text.Json.JsonSerializer.Deserialize<QuotaHistoryEntry>(observation);
            if(entry is null || !Guid.TryParseExact(entry.AccountScope,"N",out _) ||
               entry.CapturedAt>DateTimeOffset.UtcNow || entry.WeeklyRemainingPercent is not (>=0 and <=100))return null;
            static QuotaWindow? Window(int? n,int minutes,DateTimeOffset? at)=>
                n is >=0 and <=100 && at.HasValue ? new QuotaWindow(100-n.Value,minutes,at.Value) : null;
            var freshness=QuotaSnapshot.GetFreshness(entry.CapturedAt,DateTimeOffset.UtcNow);
            var snapshot=new QuotaSnapshot(entry.CapturedAt,entry.Source,
                Window(entry.FiveHourRemainingPercent,300,entry.FiveHourResetsAt),
                Window(entry.WeeklyRemainingPercent,10080,entry.WeeklyResetsAt),freshness,
                entry.Buckets?.FirstOrDefault(b=>b.Id=="codex")?.PlanType,entry.FiveHourCapturedAt,entry.WeeklyCapturedAt)
                {AccountScope=entry.AccountScope,Buckets=entry.Buckets??[],ResetCreditsAvailable=entry.ResetCreditsAvailable,
                ExtraCredits=entry.ExtraCredits,ExtraCreditsObservedAt=entry.ExtraCreditsObservedAt};
            return snapshot;
        }
        catch(Exception ex) when(ex is System.Text.Json.JsonException or IOException or NotSupportedException){return null;}
    }
    private CancellationTokenSource? _execution;
    public void Configure(bool enabled)
    {
        _execution?.Cancel();
        SetStatus(enabled ? Localization.Pick("自动监测已开启","Automatic monitoring is on") : Localization.Pick("自动监测已关闭","Automatic monitoring is off"));
    }
    public void Dispose(){_execution?.Cancel();GC.SuppressFinalize(this);}
    public string Status {get;private set;}="";
    public event Action? StatusChanged;
    public void BeginOwnReset(string? account)=>_decision.BeginOwnReset(account);
    public void EndOwnReset(bool success)=>_decision.EndOwnReset(success,DateTimeOffset.UtcNow);
    private void SetStatus(string text){Status=text;StatusChanged?.Invoke();}
    public async Task CheckAsync(App app,QuotaSnapshot? snapshot)
    {
        if(_running)return;
        var reason=_decision.Evaluate(app.Settings.AutoPause,app.Settings.AutoPauseCompletedSchedule,snapshot,DateTimeOffset.UtcNow);
        if(reason==AutoPauseReason.None)return;
        _running=true;
        using var execution=new CancellationTokenSource();_execution=execution;
        try
        {
            if(reason.HasFlag(AutoPauseReason.Scheduled))await app.MarkAutoPauseScheduleAsync(app.Settings.AutoPause.ScheduledAt);
            var label=reason.HasFlag(AutoPauseReason.Scheduled) ? Localization.Pick("定时暂停","Scheduled pause") : reason.HasFlag(AutoPauseReason.Refilled) ? Localization.Pick("非本人用卡回满","Unattributed refill") : Localization.Pick("额度达到阈值","Quota threshold reached");
            SetStatus(label+Localization.Pick(" · 正在暂停 Codex 任务…"," · pausing Codex tasks…"));
            async Task<IReadOnlyList<CodexThreadInfo>> ReadCandidatesAsync(CancellationToken token)
            {
                var active=await app.Dispatcher.InvokeAsync(()=>app.MainWindow is MainWindow monitor ? monitor.ViewModel.ActiveConversations
                    .Select(task=>new CodexThreadInfo(task.Session.SessionId,task.Title){ExpectedActive=true}).ToArray() : []);
                var indexed=await Task.Run(CodexDesktopControl.Candidates,token);
                return active.Concat(indexed).DistinctBy(thread=>thread.Id).ToArray();
            }
            var result=reason.HasFlag(AutoPauseReason.Refilled)
                ? await CodexDesktopControl.PauseWithFollowUpAsync(ReadCandidatesAsync,token:execution.Token)
                : await CodexDesktopControl.PauseAllAsync(await ReadCandidatesAsync(execution.Token),token:execution.Token);
            SetStatus(result.Failed>0 ? Localization.Pick($"已确认暂停 {result.Paused} 个，{result.Failed} 个未确认，请在 Codex 检查",$"Confirmed paused {result.Paused}; {result.Failed} unconfirmed. Check Codex.") :
                result.Paused>0 ? Localization.Pick($"{label} · 已暂停 {result.Paused} 个 Codex 任务及活动目标",$"{label} · paused {result.Paused} Codex tasks and active goals") :
                Localization.Pick("未发现可暂停的本机 Codex 任务；ChatGPT 不受影响","No active local Codex tasks found; ChatGPT is unaffected"));
        }
        catch(OperationCanceledException) when(execution.IsCancellationRequested){}
        catch(Exception error) when(error is IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
        {SetStatus(Localization.Pick("暂停未全部确认，请在 Codex 检查：","Pause was not fully confirmed. Check Codex: ")+error.Message);}
        finally{_execution=null;_running=false;}
    }
}
