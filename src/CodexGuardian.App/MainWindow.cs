using System.Windows;
using System.Windows.Threading;
using CodexGuardian.Core;
using CodexGuardian.Storage;

namespace CodexGuardian.App;

// The application uses this invisible window as its lifetime owner. The
// floating widget and dashboard are the only visual monitoring surfaces.
public sealed class MainWindow : Window, IDisposable
{
    private bool _disposed;
    private readonly MainViewModel _viewModel = new();
    private readonly NotificationCoordinator _notificationCoordinator = new();
    private readonly NotificationDecisionStore _notificationDecisions = new();
    private readonly DispatcherTimer _refreshTimer;
    private readonly DispatcherTimer _countdownTimer;
    private readonly DispatcherTimer _activityReadTimer;
    private CodexSessionActivityObserver? _activityObserver;
    private int _activityDispatchQueued;
    private bool _activityImmediateRead;
    private bool _activityReadPending;
    private bool _activityReadRunning;

    public MainWindow()
    {
        ShowInTaskbar=false;
        Closed+=(_,_)=>Dispose();
        _refreshTimer = new(TimeSpan.FromSeconds(15), DispatcherPriority.Background, RefreshTimer_Tick, Dispatcher);
        _countdownTimer = new(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) =>
        {
            _viewModel.UpdateCountdown();
            if(System.Windows.Application.Current is App current)await current.AutoPause.CheckAsync(current,_viewModel.LatestSnapshot);
        }, Dispatcher);
        _activityReadTimer = new(TimeSpan.FromMilliseconds(40), DispatcherPriority.Normal, ActivityReadTimer_Tick, Dispatcher);
        // DispatcherTimer's four-argument constructor starts immediately.
        // A standby window must not poll, run rules or watch sessions.
        _refreshTimer.Stop();
        _countdownTimer.Stop();
        _activityReadTimer.Stop();
        if (System.Windows.Application.Current is App app) ApplySettings(app.Settings);
    }

    private async void RefreshTimer_Tick(object? sender, EventArgs e) => await RefreshQuotaAsync();

    public void ApplySettings(GuardianSettings settings)
    {
        _refreshTimer.Interval=TimeSpan.FromSeconds(settings.RefreshSeconds);
        _viewModel.SetHistoryRetention(settings.HistoryRetentionDays);
        _viewModel.Relocalize();
    }

    private async Task RefreshQuotaAsync(bool userInitiated = false)
    {
        var settings = System.Windows.Application.Current is App app ? app.Settings : new GuardianSettings();
        var context = UserContextDetector.Capture(settings) with
        {
            LowQuotaThreshold = settings.LowQuotaThreshold,
            RapidBurnPercentPerHour = settings.RapidBurnPercentPerHour,
            HighResponseTokenThreshold = settings.HighResponseTokenThreshold,
        };
        await _viewModel.RefreshAsync(context, userInitiated);
        if(System.Windows.Application.Current is App trayApp) trayApp.UpdateTray();

        if (_viewModel.LatestSnapshot is not { } snapshot) return;

        foreach (var advice in _viewModel.LatestAdvices)
            await HandleQuotaAdviceAsync(snapshot, advice);
    }

    private async Task HandleQuotaAdviceAsync(QuotaSnapshot snapshot, Advice advice)
    {

        var now = DateTimeOffset.UtcNow;
        if (advice.Level == NotificationLevel.Active)
            advice = advice with { Level = NotificationLevel.Passive };
        var alreadyDelivered = await _notificationDecisions.WasDeliveredAsync(advice, snapshot);
        var shouldDeliver = !alreadyDelivered && _notificationCoordinator.ShouldDeliver(advice, snapshot, now);
        await _notificationDecisions.TryAppendIfChangedAsync(advice, snapshot, shouldDeliver, now);
        if (!shouldDeliver) return;

        if (advice.Level == NotificationLevel.Passive)
            ShowPassiveAdvice();

    }

    public MainViewModel ViewModel => _viewModel;
    internal void WatchSessions()
    {
        _activityObserver=new();
        _activityObserver.ActivityObserved+=ActivityObserver_ActivityObserved;
    }

    public async Task StartMonitoringAsync()
    {
        await RefreshQuotaAsync();
        if(!_disposed){_refreshTimer.Start();_countdownTimer.Start();}
    }
    public Task RefreshFromTrayAsync()=>RefreshQuotaAsync(userInitiated:true);

    public void SilenceUntil(DateTimeOffset resetAt) => _notificationCoordinator.SilenceUntil(resetAt);

    private static void ShowPassiveAdvice()
    {
        // Tray-only mode does not reveal a desktop window for passive notifications.
        if(System.Windows.Application.Current is App app) app.UpdateTray();
    }

    private void ActivityObserver_ActivityObserved(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _activityDispatchQueued,1)!=0) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _activityDispatchQueued,0);
            _activityImmediateRead|=_viewModel.RecordFileActivity();
            _activityReadPending=true;
            if(!_activityReadRunning)ScheduleActivityRead();
        }, DispatcherPriority.Normal);
    }

    private void ScheduleActivityRead()
    {
        if(_activityReadTimer.IsEnabled && !_activityImmediateRead)return;
        if(_activityReadTimer.IsEnabled && _activityReadTimer.Interval==TimeSpan.FromMilliseconds(40))return;
        var delay=_activityImmediateRead ? TimeSpan.Zero : _viewModel.LiveReadDelay;
        _activityReadTimer.Stop();
        _activityReadTimer.Interval=delay>TimeSpan.FromMilliseconds(40) ? delay : TimeSpan.FromMilliseconds(40);
        _activityReadTimer.Start();
    }

    private async void ActivityReadTimer_Tick(object? sender, EventArgs e)
    {
        _activityReadTimer.Stop();
        if(!_activityReadPending || _activityReadRunning)return;
        _activityReadPending=false;_activityReadRunning=true;
        _activityImmediateRead=false;
        try
        {
            var app=System.Windows.Application.Current as App;
            await _viewModel.RefreshLiveUsageAsync(app?.Settings.HighResponseTokenThreshold??1);
            if(app is {IsShuttingDown:false})app.UpdateTray();
        }
        finally
        {
            _activityReadRunning=false;
            if(_activityReadPending && !Dispatcher.HasShutdownStarted)ScheduleActivityRead();
        }
    }

    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;
        _refreshTimer.Stop();
        _countdownTimer.Stop();
        _activityReadTimer.Stop();
        if(_activityObserver is not null)
        {
            _activityObserver.ActivityObserved -= ActivityObserver_ActivityObserved;
            _activityObserver.Dispose();
        }
        _viewModel.Dispose();
        _notificationDecisions.Dispose();
        GC.SuppressFinalize(this);
    }
}





