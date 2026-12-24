using System.Windows.Threading;
using CodexGuardian.Core;
using CodexGuardian.Core.ForecastingV2;
using CodexGuardian.Providers;
using CodexGuardian.Storage;

namespace CodexGuardian.App;

public sealed record DailyBudgetState(ForecastPublication Publication,long LocalTodayTokens)
{
    public ForecastOutput Output=>Publication.Output;
    public ForecastPanelState Panel=>Publication.Panel;
    public double? ActualPoints(TokenUsageRow row)
    {
        var charges=Output.Charges.Where(c=>c.RequestId==row.ResponseId).ToArray();
        return charges.Length>0 && charges.Sum(c=>c.Tokens)==row.Usage.TotalTokens && charges.All(c=>c.Points.Center.HasValue)
            ? charges.Sum(c=>c.Points.Center!.Value) : null;
    }
}

public sealed class DailyBudgetService(string? anchorPath=null) : IDisposable
{
    private readonly CodexTokenUsageReader _reader=new();
    private Task<TokenUsageReport>? _preloaded;
    private DateTimeOffset _preloadedSince;

    internal void PreloadHistory()
    {
        if(_pending is not null)return;
        var since=BeijingClock.Midnight(DateTimeOffset.UtcNow).AddDays(-28);
        var cutoff=new TokenUsageVisibilityStore().ReadCutoff();
        _preloadedSince=cutoff>since ? cutoff : since;
        _preloaded=Task.Run(()=>_reader.ReadAsync(_preloadedSince));
        MarkHistoryUsed();
    }

    private Task<TokenUsageReport> ReadBudgetHistory(DateTimeOffset since,CancellationToken token)
    {
        var pending=_preloaded;
        _preloaded=null;
        return pending is not null && since==_preloadedSince
            ? pending.WaitAsync(token)
            : Task.Run(()=>_reader.ReadAsync(since,token),token);
    }

    private System.Windows.Threading.DispatcherTimer? _releaseTimer;
    private ForecastCoordinator? _coordinator;
    private ScopeKey? _scope;
    private Task<DailyBudgetState?>? _pending;
    private QuotaSnapshot? _snapshot;
    private WeakReference<TokenUsageReport>? _report;
    private WeakReference<IReadOnlyList<QuotaHistoryEntry>>? _history;
    private ModelSelection? _selection;
    private string? _model;
    private DateTimeOffset _requestedAt;
    private DateTimeOffset _cutoff;
    private long _revision;
    public DailyBudgetState? Latest {get;private set;}
    private QuotaSnapshot? _receiptSnapshot;
    private TokenUsageReport? _receiptReport;
    private Task<ReceiptQuotaUsage?>? _receiptPending;

    // The receipt and quick panel use 28 days of records. Only keep this second
    // reader warm for a burst of requests, independently of the live monitor.
    private void MarkHistoryUsed()
    {
        if(_releaseTimer is null)
        {
            _releaseTimer=new() { Interval=TimeSpan.FromSeconds(50) };
            _releaseTimer.Tick+=ReleaseIdleHistory;
        }
        _releaseTimer.Stop();
        _releaseTimer.Start();
    }

    private void ReleaseIdleHistory(object? sender,EventArgs e)
    {
        if(_pending is {IsCompleted:false} || _receiptPending is {IsCompleted:false})return;
        _releaseTimer?.Stop();
        var hadHistory=_reader.QuotaSnapshots.Count>0 || _receiptPending is not null;
        _preloaded=null;
        _receiptSnapshot=null;
        _receiptReport=null;
        _receiptPending=null;
        _=HistoryMemory.ReleaseAsync(_reader,hadHistory);
    }

    public Task<ReceiptQuotaUsage?> GetReceiptQuotaAsync(QuotaSnapshot snapshot,TokenUsageReport report)
    {
        if(snapshot.AccountScope is not {Length:>0} account || account=="signed-out" || !CodexAccountScope.HasSingleAccount)
            return Task.FromResult<ReceiptQuotaUsage?>(null);
        MarkHistoryUsed();
        if(_receiptSnapshot==snapshot && ReferenceEquals(_receiptReport,report) && _receiptPending is not null)return _receiptPending;
        _receiptSnapshot=snapshot;_receiptReport=report;
        return _receiptPending=LoadReceiptQuotaAsync(snapshot,report);
    }

    private async Task<ReceiptQuotaUsage?> LoadReceiptQuotaAsync(QuotaSnapshot snapshot,TokenUsageReport report)
    {
        var since=BeijingClock.Midnight(DateTimeOffset.UtcNow).AddDays(-28);
        var cutoff=new TokenUsageVisibilityStore().ReadCutoff();if(cutoff>since)since=cutoff;
        var retained=await _reader.ReadAsync(since);
        using var store=new JsonlQuotaHistoryStore();
        var history=await store.ReadSinceAsync(since);
        var now=DateTimeOffset.UtcNow;
        var rows=retained.Rows.Concat(report.Rows).Where(row=>row.Timestamp>=since && row.Timestamp<=now)
            .DistinctBy(row=>row.ResponseId).ToArray();
        var entries=history.Concat(_reader.QuotaHistoryFor(snapshot.AccountScope!)).Where(entry=>
            CodexAccountScope.Belongs(entry.AccountScope,snapshot.AccountScope) && entry.CapturedAt>=since && entry.CapturedAt<=now)
            .Append(new(snapshot.CapturedAt,snapshot.FiveHour?.RemainingPercent,snapshot.Weekly?.RemainingPercent,
                snapshot.FiveHour?.ResetsAt,snapshot.Weekly?.ResetsAt,snapshot.Source,snapshot.FiveHourObservedAt,
                snapshot.WeeklyObservedAt,AccountScope:snapshot.AccountScope)).ToArray();
        return await Task.Run(()=>ReceiptQuotaUsage.Calculate(rows,entries));
    }

    public DailyBudgetState? CachedFor(QuotaSnapshot snapshot,string? model=null)
    {
        var now=DateTimeOffset.UtcNow;
        return _scope is {} scope && _snapshot==snapshot && _model==model &&
            BeijingClock.Date(_requestedAt)==BeijingClock.Date(now) &&
            Latest?.Output.Epoch?.Deadline>now && _coordinator?.CachedFor(scope) is not null ? Latest : null;
    }

    // Called at the existing data refresh boundary; drawing and scrubbing only read results.
    public Task<DailyBudgetState?> GetAsync(QuotaSnapshot? snapshot,TokenUsageReport? existingReport=null,
        IReadOnlyList<QuotaHistoryEntry>? existingHistory=null,string? currentModel=null,ModelSelection? selection=null)
    {
        var now=DateTimeOffset.UtcNow;
        var target=snapshot?.GetTargets().FirstOrDefault(t=>t.BucketId=="codex" && t.Window.WindowMinutes==10080);
        if(snapshot?.AccountScope is not {Length:>0} account || account=="signed-out" || target is null)
        {
            _coordinator?.ActivateScope(null);_scope=null;Latest=null;_pending=null;
            return Task.FromResult<DailyBudgetState?>(null);
        }
        if(existingHistory is null || existingReport is null)MarkHistoryUsed();
        _coordinator??=new(new Lazy<JsonBudgetAnchorStore>(
            ()=>new JsonBudgetAnchorStore(anchorPath??GuardianDataPaths.GetFilePath("forecast-budget-anchors-v2.json")),
            LazyThreadSafetyMode.PublicationOnly),
            new DispatcherSynchronizationContext(System.Windows.Application.Current.Dispatcher),_=>{},_=>{});
        var scope=new ScopeKey(account,"codex");
        if(_scope!=scope){_scope=scope;Latest=null;_pending=null;_coordinator.ActivateScope(scope);}
        var cutoff=new TokenUsageVisibilityStore().ReadCutoff();
        if(_snapshot==snapshot && ReportMatches(existingReport) && HistoryMatches(existingHistory) &&
            _model==currentModel && _selection==selection && _cutoff==cutoff &&
            now-_requestedAt<TimeSpan.FromSeconds(30) && BeijingClock.Date(now)==BeijingClock.Date(_requestedAt) &&
            target.Window.ResetsAt>now && _pending is {IsFaulted:false,IsCanceled:false})return _pending;
        _snapshot=snapshot;_report=existingReport is null ? null : new(existingReport);
        _history=existingHistory is null ? null : new(existingHistory);_model=currentModel;_selection=selection;
        _cutoff=cutoff;_requestedAt=now;
        var ticket=_coordinator.BeginRefresh(scope);
        var revision=++_revision;
        return _pending=LoadAsync(ticket,snapshot,existingReport,existingHistory,currentModel,selection,now,cutoff,revision);
    }

    private bool ReportMatches(TokenUsageReport? current) => current is null ? _report is null :
        _report?.TryGetTarget(out var previous)==true &&
        (ReferenceEquals(previous,current) || previous.Rows.SequenceEqual(current.Rows));

    private bool HistoryMatches(IReadOnlyList<QuotaHistoryEntry>? current) => current is null ? _history is null :
        _history?.TryGetTarget(out var previous)==true &&
        (ReferenceEquals(previous,current) || previous.SequenceEqual(current));

    private async Task<DailyBudgetState?> LoadAsync(ForecastRefreshTicket ticket,QuotaSnapshot snapshot,
        TokenUsageReport? report,IReadOnlyList<QuotaHistoryEntry>? history,string? model,ModelSelection? selection,
        DateTimeOffset now,DateTimeOffset cutoff,long revision)
    {
        try
        {
            var since=BeijingClock.Midnight(now).AddDays(-28);if(cutoff>since)since=cutoff;
            // The compact panel supplies only its live report. Load the same
            // retained activity and session quota observations used by the dashboard.
            var retained=history is null ? await ReadBudgetHistory(since,ticket.CancellationToken) : null;
            report??=retained??await _reader.ReadAsync(since,ticket.CancellationToken);
            selection??=_reader.LatestModelSelection;
            using var store=new JsonlQuotaHistoryStore();
            history??=(await store.ReadSinceAsync(since,ticket.CancellationToken))
                .Concat(_reader.QuotaHistoryFor(ticket.Scope.Account)).ToArray();
            var (visibleRows,entries)=await Task.Run(()=>
            {
                var rows=(retained?.Rows??[]).Concat(report.Rows).Where(row=>row.Timestamp>=since && row.Timestamp<=now)
                    .DistinctBy(row=>row.ResponseId).ToArray();
                var observations=history.Where(entry=>CodexAccountScope.Belongs(entry.AccountScope,ticket.Scope.Account) && entry.CapturedAt>=since).ToArray();
                return (rows,observations);
            },ticket.CancellationToken);
            var selectedModel=model??selection?.Model;
            var selectionIsRecent=selection is not null && selection.At<=now && selection.At>=now.AddHours(-3);
            var selected=selectedModel is null || !selectionIsRecent || !CodexAccountScope.HasSingleAccount
                ? null : new ModeKey(ModelIdentity.Normalize(selectedModel),
                selection?.Model==selectedModel ? selection.Effort : "unknown",
                selection?.Model==selectedModel ? selection.ServiceTier??"unknown" : "unknown");
            // The existing ledger has no request-account proof or all-device coverage. Do not
            // label those local rows as this account, manufacture starts, or treat gaps as idle.
            var adapted=await Task.Run(()=>LegacyInputAdapter.Create(snapshot,new TokenUsageReport([]),entries,now,selected,[],[],
                revision:revision.ToString(System.Globalization.CultureInfo.InvariantCulture)),ticket.CancellationToken);
            if(adapted.Input is not {} input)return null;
            var localEstimates=CodexAccountScope.HasSingleAccount;
            var localModels=localEstimates
                ? visibleRows.Where(row=>ModelIdentity.IsUserFacing(row.Model) &&
                    !row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase))
                    .Select(row=>new LocalModelHint(row.Timestamp,row.Model)).ToArray()
                : [];
            var update=await _coordinator!.RefreshAsync(ticket,input with {LocalModels=localModels,Options=input.Options with {UseQuotaObservationModel=true}},
                new(ticket.Scope,revision,revision,revision,revision,revision,revision,revision,now),ticket.CancellationToken);
            if(update.Status==ForecastUpdateStatus.Failed)throw update.Error!;
            if(update.Publication is not {} publication)return null;
            var recorded=visibleRows.Where(row=>BeijingUsage.Date(row.Timestamp)==BeijingUsage.Date(now)).Sum(row=>row.Usage.TotalTokens);
            var output=publication.Output;
            if(output.Budget is {} budget)
            {
                var service=selection is not null && selection.Model==selectedModel ? selection.ServiceTier : null;
                var rate=localEstimates ? await Task.Run(()=>ObservedTokenBudget.Estimate(visibleRows,entries,selectedModel,service,now),ticket.CancellationToken) : null;
                var tokens=budget.RecommendedAdditionalPoints is {} allowance
                    ? allowance==0 ? 0L : rate is {} conversion ? (long?)Math.Floor(allowance*conversion.TokensPerPoint) : null : null;
                var explanation=rate is {} mapped
                    ? Localization.Pick($"按 {mapped.Model} / {mapped.Service} 和近期缓存、输出构成换算；{mapped.RecordedCalls} 条本机记录参与额度分摊。这是 Token 估算，不是官方固定 Token 余额。",
                        $"Token estimate for {mapped.Model} / {mapped.Service}, using recent cache/output mix and {mapped.RecordedCalls} allocated local records; not an official fixed Token balance.")+
                        (mapped.UsesSharedWorkload ? " 当前模型尚无完整调用，按最近已记录任务的缓存／输出构成进行情景换算。" : "")
                    : Localization.Pick("当前模型的 Token 换算暂缺匹配记录；不会用周额度百分比替换 Token 数。",
                        "Matched records for this model's Token conversion are unavailable; quota percentage does not replace Token counts.");
                output=output with {Budget=budget with {RecommendedAdditionalTokens=tokens,RecordedTodayTokens=recorded,
                    TotalWithAdditionalTokens=tokens is {} extra ? recorded+extra : null,Explanation=explanation},Notes=output.Notes.Append(explanation).ToArray()};
            }
            var notes=output.Notes.Concat(adapted.Notes).Append(Localization.Pick(
                "本机近期活动和模型用于比较历史时段；额度仍以同账号官方余额为准。今日建议按当前模型和服务模式换算 Token。",
                "Recent local activity and models inform the historical comparison. The forecast starts from official same-account balances. The daily suggestion is converted to Token for the current model and service.")).Distinct().ToArray();
            output=output with {Notes=notes};
            publication=publication with {Output=output,Panel=ForecastPresenter.Present(output,recorded,publication.Panel.BudgetBlocked)};
            var state=new DailyBudgetState(publication,recorded);
            if(_scope==ticket.Scope && _revision==revision)Latest=state;
            return state;
        }
        catch(OperationCanceledException) when(ticket.CancellationToken.IsCancellationRequested){return null;}
        catch(Exception error){_coordinator!.ReportLoadFailure(ticket,error);throw;}
    }

    public void Dispose()
    {
        if(_releaseTimer is not null)
        {
            _releaseTimer.Stop();
            _releaseTimer.Tick-=ReleaseIdleHistory;
        }
        _coordinator?.Dispose();
    }
}
