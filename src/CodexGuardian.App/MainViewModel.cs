using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using CodexGuardian.Storage;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using MediaSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace CodexGuardian.App;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly CodexHybridQuotaProvider _provider = new();
    private readonly QuotaMonitor _monitor;
    private readonly JsonlQuotaHistoryStore _history = new();
    private readonly CodexTokenUsageReader _tokenUsageReader;
    private readonly CodexThreadTitleProvider _threadTitles = new();
    private readonly TokenUsageVisibilityStore _tokenUsageVisibility = new();
    private bool _isRefreshing;
    private double _fiveHourRemaining;
    private double _weeklyRemaining;
    private string _fiveHourValue = "—";
    private string _weeklyValue = "—";
    private string _fiveHourReset = string.Empty;
    private string _weeklyReset = string.Empty;
    private string _fiveHourCompactStatus = string.Empty;
    private string _weeklyCompactStatus = string.Empty;
    private string _statusText = string.Empty;
    private string _statusDetail = string.Empty;
    private string _planText = string.Empty;
    private string _freshnessText = string.Empty;
    private string _lastUpdated = string.Empty;
    private string _refreshFeedback = string.Empty;
    private string _statusIcon = "·";
    private MediaBrush _fiveHourBrush = CreateBrush("#687185");
    private MediaBrush _weeklyBrush = CreateBrush("#687185");
    private MediaBrush _statusBrush = CreateBrush("#687185");
    private BurnRatePrediction _latestPrediction = new(0, null, PredictionConfidence.None, 0);
    private string? _lastFailureCode;
    private DateTimeOffset _lastTokenRefreshAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastFileActivity = DateTimeOffset.MinValue;
    private Task _tokenRead=Task.CompletedTask;
    private TokenUsageReport? _conversationReport;
    private IReadOnlyList<CodexWorkSession>? _conversationSessions;
    private IReadOnlyList<CodexThreadInfo>? _conversationThreads;
    private readonly DateTimeOffset _usageStartedAt=MonitoringStart();
    private static DateTimeOffset MonitoringStart()
    {
        var now=DateTimeOffset.UtcNow;
        if(long.TryParse(Environment.GetEnvironmentVariable("QT_SINCE"),out var ms) && ms>=0 && ms<=now.ToUnixTimeMilliseconds())
            return DateTimeOffset.FromUnixTimeMilliseconds(ms);
        return now;
    }
    public IReadOnlyList<ConversationUsage> Conversations {get;private set;}=[];
    public IReadOnlyList<ConversationUsage> ActiveConversations {get;private set;}=[];
    public Queue<ConversationUsage> PendingConversations {get;}=[];
    public Queue<ModelMismatchNotice> PendingModelMismatches {get;}=[];
    private readonly Dictionary<string,DateTimeOffset> _seenModelMismatches=new(StringComparer.Ordinal);
    private readonly Dictionary<string,DateTimeOffset> _seenConversations=new(StringComparer.Ordinal);
    private DateTimeOffset _noticeCutoff;

    public MainViewModel()
    {
        _tokenUsageReader=new(includeQuotaSnapshots:false,monitorStartedAt:_usageStartedAt);
        _monitor = new(_provider);
        ApplyInitialText();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double FiveHourRemaining { get => _fiveHourRemaining; private set => SetField(ref _fiveHourRemaining, value); }
    public double WeeklyRemaining { get => _weeklyRemaining; private set => SetField(ref _weeklyRemaining, value); }
    public string FiveHourValue { get => _fiveHourValue; private set => SetField(ref _fiveHourValue, value); }
    public string WeeklyValue { get => _weeklyValue; private set => SetField(ref _weeklyValue, value); }
    public string FiveHourReset { get => _fiveHourReset; private set => SetField(ref _fiveHourReset, value); }
    public string WeeklyReset { get => _weeklyReset; private set => SetField(ref _weeklyReset, value); }
    public string FiveHourCompactStatus { get => _fiveHourCompactStatus; private set => SetField(ref _fiveHourCompactStatus, value); }
    public string WeeklyCompactStatus { get => _weeklyCompactStatus; private set => SetField(ref _weeklyCompactStatus, value); }
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string StatusDetail { get => _statusDetail; private set => SetField(ref _statusDetail, value); }
    public string PlanText { get => _planText; private set => SetField(ref _planText, value); }
    public string FreshnessText { get => _freshnessText; private set => SetField(ref _freshnessText, value); }
    public string LastUpdated { get => _lastUpdated; private set => SetField(ref _lastUpdated, value); }
    public string RefreshFeedback { get => _refreshFeedback; private set => SetField(ref _refreshFeedback, value); }
    public string StatusIcon { get => _statusIcon; private set => SetField(ref _statusIcon, value); }
    public MediaBrush FiveHourBrush { get => _fiveHourBrush; private set => SetField(ref _fiveHourBrush, value); }
    public MediaBrush WeeklyBrush { get => _weeklyBrush; private set => SetField(ref _weeklyBrush, value); }
    public MediaBrush StatusBrush { get => _statusBrush; private set => SetField(ref _statusBrush, value); }
    public bool IsRefreshing { get => _isRefreshing; private set => SetField(ref _isRefreshing, value); }
    internal void RestoreDisplay(QuotaSnapshot snapshot,bool reuseProbe)
    {
        LatestSnapshot=snapshot;
        if(reuseProbe)_provider.ResumeVerifiedObservation(snapshot);
    }
    public QuotaSnapshot? LatestSnapshot { get; private set; }
    public Advice? LatestAdvice { get; private set; }
    public IReadOnlyList<Advice> LatestAdvices { get; private set; } = [];
    public BurnRatePrediction LatestPrediction => _latestPrediction;
    internal bool HasTokenUsage {get;private set;}
    internal DailyUsagePreview? SavedToday {get;private set;}=DailyUsagePreview.Load();
    internal bool HasLiveUsage=>_conversationReport is not null;
    public TokenUsageReport TokenUsage { get; private set; } = new([]);
    public string? CurrentModel {get;private set;}
    public ModelSelection? CurrentSelection=>_tokenUsageReader.LatestModelSelection;
    public IReadOnlyList<CodexWorkSession> WorkSessions=>_tokenUsageReader.WorkSessions;
    public TokenUsageRow? LatestHighTokenUsage { get; private set; }

    private int _workingTaskCount;
    public int WorkingTaskCount {get=>_workingTaskCount;private set=>SetField(ref _workingTaskCount,value);}
    private string _workingStatus = "—";
    private string _capsuleUpdated = "—";
    private MediaBrush _workingBrush = CreateBrush("#8793A3");
    public string WorkingStatus { get => _workingStatus; private set => SetField(ref _workingStatus,value); }
    public string CapsuleUpdated { get => _capsuleUpdated; private set => SetField(ref _capsuleUpdated,value); }
    public MediaBrush WorkingBrush { get => _workingBrush; private set => SetField(ref _workingBrush,value); }

    public void SetHistoryRetention(int days) => _history.SetRetention(TimeSpan.FromDays(Math.Clamp(days, 30, 365)));

    public async Task RefreshAsync(
        AdvisorContext? advisorContext = null,
        bool userInitiated = false,
        CancellationToken cancellationToken = default)
    {
        if (IsRefreshing) return;
        if (userInitiated) _provider.RequestActiveRefresh();
        var previousFiveHourObservedAt = LatestSnapshot?.FiveHourObservedAt;
        var previousWeeklyObservedAt = LatestSnapshot?.WeeklyObservedAt;
        IsRefreshing = true;
        try
        {
            var context = advisorContext ?? new(false, false, false, false);
            var quotaRead=_monitor.RefreshAsync(cancellationToken);
            var tokenRead=UpdateTokenUsageAsync(context.HighResponseTokenThreshold,cancellationToken);
            await Task.WhenAll(quotaRead,tokenRead);
            var result=await quotaRead;
            LatestSnapshot=result.Snapshot;
            if (result.Snapshot is not { } snapshot)
            {
                LatestSnapshot = null;
                LatestAdvice = null;
                LatestAdvices = [];
                _lastFailureCode = result.ErrorCode;
                ApplyFailure(result.ErrorCode);
                if (userInitiated) RefreshFeedback = Localization.Text("RefreshScanFailed");
                return;
            }

            var state = await UpdateHistoryAndPredictionAsync(snapshot, cancellationToken);
            snapshot = state.Snapshot;
            var prediction = state.Prediction;
            LatestSnapshot = snapshot;
            _latestPrediction = prediction;
            _lastFailureCode = null;
            ApplySnapshotText(snapshot, prediction);
            if (userInitiated)
            {
                var fiveHourUpdated = snapshot.FiveHourObservedAt > previousFiveHourObservedAt;
                var weeklyUpdated = snapshot.WeeklyObservedAt > previousWeeklyObservedAt;
                var feedbackKey = (fiveHourUpdated, weeklyUpdated) switch
                {
                    (true, true) => "RefreshScanUpdated",
                    (true, false) => "RefreshScanFiveHourOnly",
                    (false, true) => "RefreshScanWeeklyOnly",
                    _ => "RefreshScanNoChange",
                };
                RefreshFeedback = Localization.Text(feedbackKey);
                LastUpdated = RefreshFeedback;
            }
            LatestAdvices = QuotaAdvisor.EvaluateAll(snapshot, prediction, context, DateTimeOffset.UtcNow);
            LatestAdvice = LatestAdvices.OrderByDescending(advice => advice.Level)
                .ThenBy(advice => advice.Target?.Window.RemainingPercent ?? 101)
                .FirstOrDefault() ?? new(NotificationLevel.Silent, "No actionable quota alert is present.");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    public bool RecordFileActivity()
    {
        var now=DateTimeOffset.UtcNow;var first=now-_lastFileActivity>=TimeSpan.FromSeconds(4);
        _lastFileActivity=now;return first;
    }
    public TimeSpan LiveReadDelay=>_lastTokenRefreshAt.AddMilliseconds(700)-DateTimeOffset.UtcNow;
    // Start local I/O while WPF creates the panel. The first monitor refresh
    // joins this read rather than competing for the same session-reader lock.
    internal void PreloadUsage(long threshold)
    {
        _lastTokenRefreshAt=DateTimeOffset.UtcNow;
        _tokenRead=ReadTokenUsageAsync(threshold,CancellationToken.None);
    }

    public Task RefreshLiveUsageAsync(long highResponseTokenThreshold)=>UpdateTokenUsageAsync(highResponseTokenThreshold,CancellationToken.None,immediate:true);

    private async Task UpdateTokenUsageAsync(long highResponseTokenThreshold,CancellationToken cancellationToken,bool immediate=false)
    {
        if(!_tokenRead.IsCompleted)
        {
            await _tokenRead;
            if(!immediate)return;
            // A watcher event may arrive after the in-flight scan passed this
            // file. Coalesce those notifications into a single follow-up read.
            if(_lastFileActivity<=_lastTokenRefreshAt || !_tokenRead.IsCompleted)return;
        }
        var interval=WorkingTaskCount>0 || DateTimeOffset.UtcNow-_lastFileActivity<TimeSpan.FromSeconds(4) ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(3);
        if(!immediate && DateTimeOffset.UtcNow-_lastTokenRefreshAt<interval)return;
        _lastTokenRefreshAt=DateTimeOffset.UtcNow;
        _tokenRead=ReadTokenUsageAsync(highResponseTokenThreshold,cancellationToken);
        await _tokenRead;
    }

    private async Task ReadTokenUsageAsync(long highResponseTokenThreshold, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var since = new[] { new DateTimeOffset(now.ToOffset(BeijingUsage.Offset).Date,BeijingUsage.Offset).AddDays(-7), _tokenUsageVisibility.ReadCutoff() }.Max();
        var threadsTask=Task.Run(()=>_threadTitles.ReadThreadsAsync(cancellationToken),cancellationToken);
        var read=await Task.Run(()=>_tokenUsageReader.ReadAsync(since,cancellationToken),cancellationToken);
        if(_tokenUsageReader.Incomplete)
        {
            await threadsTask;
            return;
        }
        TokenUsage=read;
        SavedToday=null;
        CurrentModel=_tokenUsageReader.LatestModelSelection?.Model??(TokenUsage.Rows.Count>0 ? TokenUsage.Rows[0].Model : _tokenUsageReader.LatestRecordedModel);
        if(!HasTokenUsage)
        {
            HasTokenUsage=true;
            if(System.Windows.Application.Current is App {IsShuttingDown:false} app)
                app.UpdateTray();
        }
        var threads = await threadsTask;
        now=DateTimeOffset.UtcNow;
        ApplyWorkingSessions(_tokenUsageReader.RunningSessions,threads,now);
        var report=TokenUsage;var sessions=_tokenUsageReader.WorkSessions;
        if(!ReferenceEquals(report,_conversationReport) || !ReferenceEquals(sessions,_conversationSessions) || !ReferenceEquals(threads,_conversationThreads))
        {
            Conversations=await Task.Run(()=>ConversationUsage.Calculate(report,sessions,threads,_usageStartedAt),cancellationToken);
            TrimNotifications(since);
            foreach(var conversation in Conversations.Where(c=>c.ReadyForReceipt).OrderBy(c=>c.Session.EndedAt))
                if(_seenConversations.TryAdd(conversation.Key,conversation.Session.StartedAt))PendingConversations.Enqueue(conversation);
            var titles=threads.ToDictionary(thread=>thread.Id,thread=>thread.Name,StringComparer.Ordinal);
            foreach(var row in TokenUsage.Rows.Where(row=>row.Timestamp>=_usageStartedAt && ModelVerification.IsMismatch(row)).OrderBy(row=>row.Timestamp))
                if(_seenModelMismatches.TryAdd(row.ResponseId,row.Timestamp))PendingModelMismatches.Enqueue(new(row.ResponseId,titles.GetValueOrDefault(row.SessionId)??row.TaskLabel,row.RequestedModel!,row.ReturnedModel!,row.Timestamp));
            _conversationReport=report;_conversationSessions=sessions;_conversationThreads=threads;
        }
        ActiveConversations=Conversations.Where(c=>c.Session.EndedAt is null &&
            _tokenUsageReader.RunningSessions.TryGetValue(c.Session.SessionId,out var at) && now-at<=TimeSpan.FromMinutes(5)).ToArray();
        LatestHighTokenUsage = TokenUsage.Rows.FirstOrDefault(row =>
            row.Timestamp >= now.AddMinutes(-5) &&
            row.Usage.TotalTokens >= Math.Max(1, highResponseTokenThreshold));
    }

    private void TrimNotifications(DateTimeOffset since)
    {
        if(since<=_noticeCutoff)return;
        _noticeCutoff=since;
        foreach(var key in _seenConversations.Where(p=>p.Value<since).Select(p=>p.Key).ToArray())_seenConversations.Remove(key);
        foreach(var key in _seenModelMismatches.Where(p=>p.Value<since).Select(p=>p.Key).ToArray())_seenModelMismatches.Remove(key);
        for(var i=PendingConversations.Count;i>0;i--)
        {
            var item=PendingConversations.Dequeue();
            if(item.Session.StartedAt>=since)PendingConversations.Enqueue(item);
        }
        for(var i=PendingModelMismatches.Count;i>0;i--)
        {
            var warning=PendingModelMismatches.Dequeue();
            if(warning.At>=since)PendingModelMismatches.Enqueue(warning);
        }
    }

    private void ApplyWorkingSessions(IReadOnlyDictionary<string,DateTimeOffset> running, IReadOnlyList<CodexThreadInfo> threads, DateTimeOffset now)
    {
        var byId = threads.ToDictionary(thread=>thread.Id,StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in running)
        {
            if (!byId.TryGetValue(pair.Key,out var thread)) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (thread.IsSubagent && thread.ParentThreadId is { } parent && seen.Add(thread.Id) && byId.TryGetValue(parent,out var owner)) thread=owner;
            if (thread.IsSubagent || thread.IsArchived) continue;
            if (now-pair.Value > TimeSpan.FromMinutes(5)) continue;
            active.Add(thread.Id);
        }
        WorkingTaskCount=active.Count;
        WorkingStatus = Localization.Text(active.Count>0 ? "CapsuleWorking" : "CapsuleIdle",active.Count);
        var color=active.Count>0 ? MediaColor.FromRgb(24,167,121) : MediaColor.FromRgb(135,147,163);
        if(WorkingBrush is not MediaSolidColorBrush brush || brush.Color!=color)WorkingBrush=new MediaSolidColorBrush(color);
    }

    public void Relocalize()
    {
        if (LatestSnapshot is { } snapshot)
        {
            ApplySnapshotText(snapshot, _latestPrediction);
            return;
        }
        if (_lastFailureCode is not null) ApplyFailure(_lastFailureCode);
        else ApplyInitialText();
    }

    public void UpdateCountdown()
    {
        if (LatestSnapshot is not { } snapshot) return;
        if (snapshot.FiveHour is { } fiveHour)
        {
            FiveHourCompactStatus = ResetCountdown.Format(fiveHour.ResetsAt, DateTimeOffset.UtcNow, Localization.LanguageCode == "zh-CN");
            FiveHourReset = FiveHourCompactStatus;
        }
        if (snapshot.Weekly is { } weekly)
        {
            WeeklyCompactStatus = ResetCountdown.Format(weekly.ResetsAt, DateTimeOffset.UtcNow, Localization.LanguageCode == "zh-CN");
            WeeklyReset = WeeklyCompactStatus;
        }
    }

    private void ApplyInitialText()
    {
        WorkingStatus = Localization.Text("CapsuleIdle",0);
        FiveHourReset = Localization.Text("WaitingMetadata");
        WeeklyReset = Localization.Text("WaitingMetadata");
        FiveHourCompactStatus = Localization.Text("WindowCompactUnavailable");
        WeeklyCompactStatus = Localization.Text("WindowCompactUnavailable");
        StatusText = Localization.Text("Connecting");
        StatusDetail = Localization.Text("RunTaskForSnapshot");
        PlanText = Localization.Text("LocalPlan");
        FreshnessText = Localization.Text("NoData");
        LastUpdated = Localization.Text("NotUpdated");
        RefreshFeedback = Localization.Text("RefreshQuota");
    }

    private void ApplySnapshotText(QuotaSnapshot snapshot, BurnRatePrediction prediction)
    {
        var now = DateTimeOffset.UtcNow;
        CapsuleUpdated = snapshot.WeeklyObservedAt is { } at ? Localization.Text("CapsuleUpdated",at.ToLocalTime()) : Localization.Text("NotUpdated");
        var fiveHourFreshness = snapshot.GetFiveHourFreshness(now);
        var weeklyFreshness = snapshot.GetWeeklyFreshness(now);
        ApplyWindow(snapshot.FiveHour, snapshot.FiveHourObservedAt, fiveHourFreshness, true);
        ApplyWindow(snapshot.Weekly, snapshot.WeeklyObservedAt, weeklyFreshness, false);
        PlanText = string.IsNullOrWhiteSpace(snapshot.PlanType) ? "CODEX" : snapshot.PlanType.ToUpperInvariant();
        var availableWindows = new[] { fiveHourFreshness, weeklyFreshness }.Count(value => value != DataFreshness.Unavailable);
        var currentWindows = new[] { fiveHourFreshness, weeklyFreshness }.Count(value => value == DataFreshness.Fresh);
        FreshnessText = currentWindows == 2
            ? Localization.Text("Live")
            : currentWindows > 0
                ? Localization.Text("Partial")
                : snapshot.Freshness switch
                {
                    DataFreshness.Stale => Localization.Text("Stale"),
                    DataFreshness.Expired => Localization.Text("Expired"),
                    _ => Localization.Text("NoData"),
                };
        StatusText = currentWindows == 2
            ? Localization.Text("SignalCurrent")
            : currentWindows > 0 || availableWindows > 0
                ? Localization.Text("PartialSignalCurrent")
                : snapshot.Freshness switch
                {
                    DataFreshness.Stale => Localization.Text("WaitingNewerEvent"),
                    _ => Localization.Text("EventExpired"),
                };
        StatusDetail = currentWindows == 2
            ? Localization.Text("LocalPrivacy")
            : currentWindows > 0 || availableWindows > 0
                ? Localization.Text("PartialSignalDetail")
                : Localization.Text("RunTaskRefresh");
        LastUpdated = Localization.Text("Captured", FormatAge(snapshot.CapturedAt));
        if (prediction.PercentPerHour > 0)
        {
            StatusDetail = prediction.EstimatedExhaustionEarliest is { } earliest &&
                           prediction.EstimatedExhaustionLatest is { } latest
                ? Localization.Text(
                    "UsingMayRunOutRange",
                    prediction.PercentPerHour,
                    earliest.ToLocalTime(),
                    latest.ToLocalTime())
                : Localization.Text("UsingResetFirst", prediction.PercentPerHour);
        }
    }

    private async Task<(QuotaSnapshot Snapshot, BurnRatePrediction Prediction)> UpdateHistoryAndPredictionAsync(
        QuotaSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        try
        {
            await _history.AppendAsync(snapshot, cancellationToken);
            var history = (await _history.ReadSinceAsync(DateTimeOffset.UtcNow.AddDays(-7), cancellationToken))
                .Where(entry=>CodexAccountScope.Belongs(entry.AccountScope,snapshot.AccountScope)).ToArray();
            snapshot = BackfillLastKnownWindows(snapshot, history);
            var now = DateTimeOffset.UtcNow;
            var target = snapshot.GetPreferredTarget(now);
            if (target is null || QuotaSnapshot.GetFreshness(target.ObservedAt, now) == DataFreshness.Expired)
                return (snapshot, new(0, null, PredictionConfidence.None, 0));
            QuotaHistoryPoint[] currentWindow;
            if (target.Window.WindowMinutes == 300)
            {
                currentWindow = history
                    .Where(entry => entry.FiveHourResetsAt == target.Window.ResetsAt && entry.FiveHourRemainingPercent is not null)
                    .Select(entry => new QuotaHistoryPoint(entry.FiveHourObservedAt!.Value, entry.FiveHourRemainingPercent!.Value))
                    .ToArray();
            }
            else if (target.Window.WindowMinutes == 10080)
            {
                currentWindow = history
                    .Where(entry => entry.WeeklyResetsAt == target.Window.ResetsAt && entry.WeeklyRemainingPercent is not null)
                    .Select(entry => new QuotaHistoryPoint(entry.WeeklyObservedAt!.Value, entry.WeeklyRemainingPercent!.Value))
                    .ToArray();
            }
            else
            {
                return (snapshot, new(0, null, PredictionConfidence.None, 0));
            }
            var prediction = QuotaPredictor.Predict(currentWindow, target.Window.ResetsAt);
            return (snapshot, prediction);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusDetail = Localization.Text("HistoryUnavailable");
            return (snapshot, new(0, null, PredictionConfidence.None, 0));
        }
    }

    private void ApplyFailure(string? errorCode)
    {
        FiveHourRemaining = 0;
        WeeklyRemaining = 0;
        FiveHourValue = "—";
        WeeklyValue = "—";
        FiveHourCompactStatus = Localization.Text("WindowCompactUnavailable");
        WeeklyCompactStatus = Localization.Text("WindowCompactUnavailable");
        FiveHourBrush = CreateBrush("#687185");
        WeeklyBrush = CreateBrush("#687185");
        StatusBrush = CreateBrush("#687185");
        FreshnessText = Localization.Text("NoData");
        StatusText = Localization.Text("SignalUnavailable");
        StatusDetail = Localization.Text(errorCode switch
        {
            "sessions_not_found" => "ProviderSessionsNotFound",
            "sessions_unreadable" => "ProviderSessionsUnreadable",
            "quota_metadata_not_found" => "ProviderMetadataNotFound",
            _ => "ProviderUnavailable",
        });
        LastUpdated = Localization.Text("NoTrustedSnapshot");
        StatusIcon = "·";
    }

    private static string FormatReset(DateTimeOffset resetAt)
    {
        var local = resetAt.ToLocalTime();
        var remaining = resetAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return Localization.Text("ResetDue");
        if (remaining < TimeSpan.FromHours(24))
            return Localization.Text("ResetsIn", (int)remaining.TotalHours, remaining.Minutes, local);
        return Localization.Text(
            "ResetsDays",
            local.ToString("ddd HH:mm", System.Globalization.CultureInfo.CurrentCulture),
            Math.Ceiling(remaining.TotalDays));
    }

    private void ApplyWindow(QuotaWindow? window, DateTimeOffset? observedAt, DataFreshness freshness, bool isFiveHour)
    {
        var remaining = window?.RemainingPercent ?? 0;
        var value = window is null ? "—" : $"{remaining}%";
        var detail = window is null
            ? Localization.Text("WindowNotReported")
            : freshness == DataFreshness.Expired && observedAt is { } oldObservation
                ? Localization.Text("LastSeen", FormatAge(oldObservation))
                : FormatReset(window.ResetsAt);
        var compact = window is null ? Localization.Text("WindowCompactUnavailable") : FormatCompactReset(window.ResetsAt);
        var brush = QuotaBrush(window, freshness);

        if (isFiveHour)
        {
            FiveHourRemaining = remaining;
            FiveHourValue = value;
            FiveHourReset = detail;
            FiveHourCompactStatus = compact;
            FiveHourBrush = brush;
        }
        else
        {
            WeeklyRemaining = remaining;
            WeeklyValue = value;
            WeeklyReset = detail;
            WeeklyCompactStatus = compact;
            WeeklyBrush = brush;
        }
        StatusBrush = WorstBrush(FiveHourBrush, WeeklyBrush);
        StatusIcon = StatusIconFor(FiveHourBrush, WeeklyBrush);
    }

    internal static QuotaSnapshot BackfillLastKnownWindows(
        QuotaSnapshot snapshot,
        IReadOnlyList<QuotaHistoryEntry> history)
    {
        var lastFiveHour = snapshot.FiveHour is null
            ? history.LastOrDefault(entry => entry.FiveHourRemainingPercent is not null && entry.FiveHourResetsAt is not null)
            : null;
        var lastWeekly = snapshot.Weekly is null
            ? history.LastOrDefault(entry => entry.WeeklyRemainingPercent is not null && entry.WeeklyResetsAt is not null)
            : null;
        return snapshot with
        {
            FiveHour = snapshot.FiveHour ?? (lastFiveHour is null ? null : new(
                100 - lastFiveHour.FiveHourRemainingPercent!.Value,
                300,
                lastFiveHour.FiveHourResetsAt!.Value)),
            Weekly = snapshot.Weekly ?? (lastWeekly is null ? null : new(
                100 - lastWeekly.WeeklyRemainingPercent!.Value,
                10080,
                lastWeekly.WeeklyResetsAt!.Value)),
            FiveHourCapturedAt = snapshot.FiveHourObservedAt ?? lastFiveHour?.FiveHourObservedAt,
            WeeklyCapturedAt = snapshot.WeeklyObservedAt ?? lastWeekly?.WeeklyObservedAt,
        };
    }

    private static string FormatCompactReset(DateTimeOffset resetAt)
    {
        return ResetCountdown.Format(resetAt, DateTimeOffset.UtcNow, Localization.LanguageCode == "zh-CN");
    }

    private static MediaSolidColorBrush QuotaBrush(QuotaWindow? window, DataFreshness freshness)
    {
        if (window is null || freshness is DataFreshness.Expired or DataFreshness.Unavailable)
            return CreateBrush("#687185");
        if (window.RemainingPercent <= 10) return CreateBrush("#C73E3A");
        if (window.RemainingPercent <= 30) return CreateBrush("#B96E00");
        if (window.RemainingPercent <= 60) return CreateBrush("#176B87");
        return CreateBrush("#117A65");
    }

    private static MediaSolidColorBrush WorstBrush(MediaBrush fiveHour, MediaBrush weekly)
    {
        var colors = new[] { fiveHour, weekly }.OfType<MediaSolidColorBrush>().Select(value => value.Color).ToArray();
        if (colors.Contains(MediaColor.FromRgb(199, 62, 58))) return CreateBrush("#C73E3A");
        if (colors.Contains(MediaColor.FromRgb(185, 110, 0))) return CreateBrush("#B96E00");
        if (colors.Contains(MediaColor.FromRgb(23, 107, 135))) return CreateBrush("#176B87");
        if (colors.Contains(MediaColor.FromRgb(17, 122, 101))) return CreateBrush("#117A65");
        return CreateBrush("#687185");
    }

    private static string StatusIconFor(MediaBrush fiveHour, MediaBrush weekly)
    {
        var colors = new[] { fiveHour, weekly }
            .OfType<MediaSolidColorBrush>()
            .Select(value => value.Color)
            .ToArray();
        if (colors.Contains(MediaColor.FromRgb(199, 62, 58))) return "!";
        if (colors.Contains(MediaColor.FromRgb(185, 110, 0))) return "▲";
        if (colors.Contains(MediaColor.FromRgb(23, 107, 135))) return "●";
        if (colors.Contains(MediaColor.FromRgb(17, 122, 101))) return "●";
        return "·";
    }

    private static MediaSolidColorBrush CreateBrush(string color) => new((MediaColor)MediaColorConverter.ConvertFromString(color));

    private static string FormatAge(DateTimeOffset capturedAt)
    {
        var age = DateTimeOffset.UtcNow - capturedAt;
        if (age < TimeSpan.FromMinutes(1)) return Localization.Text("JustNow");
        if (age < TimeSpan.FromHours(1)) return Localization.Text("MinutesAgo", (int)age.TotalMinutes);
        return Localization.Text("HoursAgo", (int)age.TotalHours);
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(propertyName));
    }

    public void Dispose()
    {
        _monitor.Dispose();
        _history.Dispose();
    }
}




