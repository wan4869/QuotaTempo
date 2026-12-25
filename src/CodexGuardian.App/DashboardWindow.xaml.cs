using System.Windows;
using System.Windows.Controls;
using CodexGuardian.Core;
using CodexGuardian.Core.ForecastingV2;
using CodexGuardian.Providers;
using CodexGuardian.Storage;
using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using MediaSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace CodexGuardian.App;

public partial class DashboardWindow : Window, IDisposable
{
    private readonly CodexHybridQuotaProvider _provider;
    private readonly CodexTokenUsageReader _tokenReader;
    private InitialRead? _initial;
    // Explicit dashboard launches overlap I/O with WPF startup. The regular
    // widget-only entry point never starts a full-history read.
    internal sealed class InitialRead : IDisposable
    {
        internal readonly CodexHybridQuotaProvider Provider;
        internal readonly CodexTokenUsageReader Reader;
        internal readonly DateTimeOffset Cutoff=new TokenUsageVisibilityStore().ReadCutoff();
        internal readonly Task<QuotaReadResult>? Quota;
        internal readonly Task<TokenUsageReport> Usage;
        internal readonly CodexThreadTitleProvider Titles;
        internal readonly Task<IReadOnlyList<CodexThreadInfo>> Threads;
        internal readonly long Revision=CodexAppServerConnection.Shared.Revision;
        internal readonly CancellationTokenSource Lifetime;
        public void Dispose(){Lifetime.Cancel();Lifetime.Dispose();}
        internal InitialRead(bool refreshQuota=true, DashboardWindow? window=null)
        {
            Provider=window?._provider??new();
            Reader=window?._tokenReader??new();
            Titles=window?._threadTitleProvider??new();
            Lifetime=window?._lifetime??new();
            var token=Lifetime.Token;
            if(refreshQuota)
            {
                Provider.RequestActiveRefresh();
                Quota=Task.Run(()=>Provider.ReadAsync(token),token);
            }
            Usage=Task.Run(()=>Reader.ReadAsync(Cutoff,token),token);
            Threads=Task.Run(()=>Titles.ReadThreadsAsync(token),token);
        }
    }
    private readonly CodexThreadTitleProvider _threadTitleProvider;
    private readonly TokenUsageVisibilityStore _tokenUsageVisibility = new();
    private readonly JsonlQuotaHistoryStore _history;
    private TokenUsageReport _tokenUsage = new([]);
    private TokenUsageReport? _rawTokenUsage;
    private DateOnly _lastUsageDate;
    private IReadOnlyList<TaskUsageDisplayRow> _taskRows = [];
    private CodexUsageIndex _usageIndex = new([], []);
    private CodexSidebarCatalog _sidebarCatalog = new();
    private bool _updatingSidebar;
    private IReadOnlyList<UsageSidebarNode> _sidebarNodes = [];
    private string? _detailKey;
    private PinnedChatGptConversation? _cloudDetail;
    private TaskUsageDisplayRow? _selectedDetailTask;
    private int _turnPage;
    private IReadOnlyList<CodexThreadInfo> _threads = [];
    private int _insightRevision;
    private int _speedRevision;
    private bool _speedsDirty=true;
    private Func<Task>? _deferredForecast;
    private TaskQuotaUsage _taskQuota=new();
    private TaskQuotaUsage _cycleQuota=new();
    private QuotaWindow? _taskQuotaWeekly;
    private IReadOnlyList<TurnOutputSpeed> _outputSpeeds=[];
    private ILookup<(string Session,string? Turn),TurnOutputSpeed>? _speedsByTurn;
    private IReadOnlyList<CodexWorkSession> _speedSessions=[];
    private int? _lastLiveWorkingTasks;
    private QuotaSnapshot? _currentSnapshot;
    private IReadOnlyList<QuotaHistoryEntry> _quotaEntries = [];
    private readonly System.Windows.Threading.DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly System.Windows.Threading.DispatcherTimer _idleRelease = new() { Interval=TimeSpan.FromSeconds(35) };
    private HashSet<string>? _savedExpanded;
    private double? _savedOffset;
    private bool _suspended;
    private SettingsWindow? _embeddedSettings;
    public void ShowEmbeddedSettings(SettingsWindow settings)
    {
        if(!ReferenceEquals(_embeddedSettings,settings))
        {
            _embeddedSettings=settings;var surface=(Border)settings.Content;settings.Content=null;
            surface.Resources=settings.Resources;surface.BorderThickness=new Thickness(0);surface.CornerRadius=new CornerRadius(0);
            ((Grid)surface.Child).Margin=new Thickness(28,25,28,27);SettingsContent.Content=surface;
            settings.IsEmbedded=true;
        }
        if (DashboardTabs.SelectedItem is System.Windows.Controls.TabItem current && current != SettingsTab)
            _returnTab = current;
        SettingsTab.IsSelected=true;if(IsVisible)Activate();
    }
    public void EndEmbeddedSettings(SettingsWindow settings)
    {
        if(!ReferenceEquals(_embeddedSettings,settings))return;
        SettingsContent.Content=null;_embeddedSettings=null;
        if (SettingsTab.IsSelected) DashboardTabs.SelectedItem = _returnTab ?? UsageTab;
        _returnTab = null;
    }
    private void QuickPanel_Click(object sender,RoutedEventArgs e){if(System.Windows.Application.Current is App app){app.ShowMainWindow();app.ExpandQuickPanel();}}
    private int _taskGraphMode;
    private System.Windows.Controls.TabItem? _returnTab;

    private string? _trendScope;
    private int _trendRevision;
    private bool _taskSidebarDirty;
    private TokenUsageReport? _historyReport;
    private IReadOnlyDictionary<DateOnly,ObservedDailyQuota> _dailyQuota = new Dictionary<DateOnly,ObservedDailyQuota>();

    private async void TrendSwitch_Click(object sender, RoutedEventArgs e)
    {
        var showHistory = ForecastBody.Visibility == Visibility.Visible;
        ForecastBody.Visibility = showHistory ? Visibility.Collapsed : Visibility.Visible;
        QuotaTrend.Visibility = showHistory ? Visibility.Visible : Visibility.Collapsed;
        TrendSwitch.SetResourceReference(ContentControl.ContentProperty, showHistory ? "DeskPredictionButton" : "DeskTrendButton");
        if (showHistory) await UpdateQuotaTrendAsync(_quotaEntries, _trendScope);
    }

    private void DailyBackdrop_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, DailyDetailsLayer)) DismissDailyDetails();
    }

    private void DismissDailyDetails()
    {
        DailyDetailsLayer.Children.Clear();
        DailyDetailsLayer.Visibility = Visibility.Collapsed;
        DashboardTabs.IsEnabled = true;
        UsageHistory.Focus();
    }
    private void OpenSelectedCodex_Click(object sender,RoutedEventArgs e){if(_selectedDetailTask?.Id is {Length:>0} id)CodexTaskNavigation.Open(id);}
    private void TaskGraphToken_Click(object sender,RoutedEventArgs e)=>SetTaskGraph(0);
    private void TaskGraphQuota_Click(object sender,RoutedEventArgs e)=>SetTaskGraph(1);
    private void TaskGraphSpeed_Click(object sender,RoutedEventArgs e)=>SetTaskGraph(2);
    private void TaskRange_Changed(object sender,EventArgs e)
    {
        if(TaskHistoryChart is null || TaskSpeedHistory is null)return;
        TaskHistoryChart.SelectedRange=TaskRangePicker.SelectedIndex;TaskSpeedHistory.SelectedRange=TaskRangePicker.SelectedIndex;
    }
    private void SetTaskGraph(int mode)
    {
        _taskGraphMode=mode;TaskHistoryChart.Visibility=mode==2 ? Visibility.Collapsed : Visibility.Visible;TaskSpeedHistory.Visibility=mode==2 ? Visibility.Visible : Visibility.Collapsed;
        TaskHistoryChart.SelectedMetric=mode==1 ? 1 : 0;
        foreach(var (button,index) in new[]{(TaskTokenTab,0),(TaskQuotaTab,1),(TaskSpeedTab,2)}){button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,index==mode ? "TabSelected" : "GlassCard");button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,index==mode ? "AccentInk" : "GlassMuted");}
    }
    private bool _loading;
    private bool _disposed;
    public bool KeepOpen {get;private set;}
    private bool _manualCloseRequested;
    private bool _resourcesReleased;
    private readonly CancellationTokenSource _lifetime;
    private DateTimeOffset _lastLoad;
    private DateTimeOffset _lastQuotaSync;
    private string? _lastLiveModel;
    private long _lastLiveTotal;
    private string? _lastLiveResponse;

    public DashboardWindow() : this(null) { }
    internal DashboardWindow(InitialRead? initial)
    {
        _initial=initial;
        _provider=initial?.Provider ?? new();
        _tokenReader=initial?.Reader ?? new();
        _threadTitleProvider=initial?.Titles ?? new();
        _lifetime=initial?.Lifetime ?? new();
        var settings = System.Windows.Application.Current is App app ? app.Settings : new GuardianSettings();
        KeepOpen=settings.DashboardPinned;
        _history = new JsonlQuotaHistoryStore(retention: TimeSpan.FromDays(settings.HistoryRetentionDays));
        InitializeComponent();
        GlassAppearance.Refresh(this);
        ForecastExplorerView.SetCompactHeight(176);
        TaskHistoryChart.UseTaskPreview=true;TaskSpeedHistory.UseTaskPreview();
        RefreshAppearance();
        SizeChanged+=(_,_)=>UpdateSurfaceCorners();PreviewShell.SizeChanged+=(_,_)=>ArrangePreviewLayout();
        StateChanged+=(_,_)=>{UpdateSurfaceCorners();UpdateLiveRefresh();};
        var version=typeof(DashboardWindow).Assembly.GetName().Version!;VersionText.Text=$"V{version.Major}.{version.Minor}.{version.Build}";VersionText.ToolTip=$"Build {version.Major}.{version.Minor}.{version.Build}";
        IsVisibleChanged+=(_,_)=>UpdateLiveRefresh();
        FluentIcons.Set(WindowMinimize,"minimize",Localization.Pick("最小化详情窗口","Minimize details"));FluentIcons.Set(WindowMaximize,"maximize",Localization.Pick("最大化或还原详情窗口","Maximize or restore details"));FluentIcons.Set(WindowClose,"close",Localization.Pick("关闭详情窗口","Close details"));
        FluentIcons.Set(DashboardRefresh,"refresh",Localization.Pick("刷新数据","Refresh data"));
        foreach(var action in new[]{WindowMinimize,WindowMaximize,WindowClose,DashboardRefresh}){FluentIcons.StyleCompactAction(action);action.Width=28;action.Height=26;action.Margin=new Thickness(2,0,0,0);action.Background=System.Windows.Media.Brushes.Transparent;if(action.Content is UIElement glyph){action.Content=null;action.Content=new System.Windows.Controls.Viewbox{Width=14,Height=14,Child=glyph,IsHitTestVisible=false};}}
        StateChanged+=(_,_)=>FluentIcons.Set(WindowMaximize,WindowState==WindowState.Maximized?"restore":"maximize",WindowState==WindowState.Maximized?Localization.Pick("还原窗口","Restore window"):Localization.Pick("最大化窗口","Maximize window"));
        RefreshLockButton();
        _liveTimer.Tick += LiveTimer_Tick;
        _idleRelease.Tick += ReleaseWhenHidden;
    }

    internal void PrepareLayout()
    {
        if(Content is FrameworkElement root)root.Measure(new System.Windows.Size(Width,Height));
    }

    internal void StartInitialRead()
    {
        if(!IsLoaded && _initial is null)_initial=new(refreshQuota:false,window:this);
    }

    private void ArrangePreviewLayout()
    {
        var compact = PreviewShell.ActualWidth < 960;
        var inset = compact ? 14 : 25;
        BalanceColumn.Margin = new Thickness(0, 0, inset, 0);
        PreviewTodaySection.Padding = new Thickness(inset, 0, inset, 0);
        TodayShareSection.Padding = new Thickness(inset, 0, 0, 0);
        foreach (var value in new[] { SelectedTaskTotal, TaskContextSummary, TaskCacheRateValue })
            value.FontSize = PreviewShell.ActualWidth < 1000 ? 20 : 23;
    }

    private void ShowDailyDetails(DateOnly date,DateOnly end,bool official)
    {
        var detail=new DailyUsageDetailsView(_tokenUsage,_usageIndex,_taskQuota,date,end,official,Resources);
        detail.CloseRequested+=DismissDailyDetails;
        DailyDetailsLayer.Children.Clear();
        DailyDetailsLayer.Children.Add(detail);
        DailyDetailsLayer.Visibility = Visibility.Visible;
        DashboardTabs.IsEnabled = false;
        detail.Focus();
    }
    private void UpdateLiveRefresh()
    {
        if(_disposed)return;
        if(!IsVisible || WindowState==WindowState.Minimized)
        {
            _liveTimer.Stop();
            if(!_suspended)_idleRelease.Start();
            return;
        }
        _idleRelease.Stop();
        _liveTimer.Start();
        if(_suspended || (_lastLoad!=default && DateTimeOffset.Now-_lastLoad>=TimeSpan.FromSeconds(30)))
            _=LoadDataAsync();
    }

    private void ReleaseWhenHidden(object? sender, EventArgs e)
    {
        if(_loading)return;
        _idleRelease.Stop();
        if(_disposed || _suspended || IsVisible && WindowState!=WindowState.Minimized)return;
        ReleaseHistory();
    }

    // WPF automation peers may outlive a closed window. Break all references from the
    // window and its controls to the data, keeping only navigation and rendered summaries.
    private void ReleaseHistory()
    {
        var hadHistory = _rawTokenUsage is not null;
        _suspended=true;
        _insightRevision++;
        _trendRevision++;
        if(!_disposed && _sidebarNodes.Count>0)
        {
            _savedExpanded=FlattenSidebar(_sidebarNodes).Where(n=>n.IsExpanded).Select(n=>n.Key).ToHashSet(StringComparer.Ordinal);
            _savedOffset=FindScrollViewer(UsageSidebar)?.VerticalOffset;
        }
        _updatingSidebar=true;
        UsageSidebar.ItemsSource=null;
        _updatingSidebar=false;
        _sidebarNodes=[];
        _taskRows=[];
        _taskSidebarDirty=false;
        _selectedDetailTask=null;
        _rawTokenUsage=_historyReport=null;
        _tokenUsage=new([]);
        _usageIndex=new([],[]);
        _quotaEntries=[];
        _taskQuotaRows=null;
        _taskQuotaEntries=null;
        _taskQuota=new();
        _cycleQuota=new();
        _dailyQuota=new Dictionary<DateOnly,ObservedDailyQuota>();
        _speedRevision++;
        _speedsDirty=true;
        _deferredForecast=null;
        _speedSessions=[];
        _outputSpeeds=[];
        _speedsByTurn=null;
        _threads=[];
        _sidebarCatalog=new();
        ProjectContextRows.ItemsSource=ReasoningUsageRows.ItemsSource=TurnUsageRows.ItemsSource=null;
        UsageHistory.ReleaseHistory();
        TaskHistoryChart.ReleaseHistory();
        TaskSpeedHistory.ReleaseHistory();
        DailyQuotaRanking.ReleaseHistory();
        if(_disposed)
        {
            QuotaItems.ItemsSource=null;
            DailyDetailsLayer.Children.Clear();
        }
        else if(DailyDetailsLayer.Children.OfType<DailyUsageDetailsView>().FirstOrDefault() is {} detail)
            detail.ReleaseHistory();
        _=HistoryMemory.ReleaseAsync(_tokenReader,hadHistory);
    }

    private void UpdateSurfaceCorners()
    {
        var radius=WindowState==WindowState.Maximized ? 0 : 16;
        DashboardSurface.CornerRadius=new CornerRadius(radius);
        DashboardSurface.Clip=new System.Windows.Media.RectangleGeometry(new Rect(0,0,DashboardSurface.ActualWidth,DashboardSurface.ActualHeight),radius,radius);
    }
    public void RefreshAppearance()
    {
        UsageHistory.Relocalize();UpdateSurfaceCorners();
        UsageHistory.DailyDetailsRequested-=ShowDailyDetails;UsageHistory.DailyDetailsRequested+=ShowDailyDetails;
        CloudConversationDescription.Text=Localization.Pick("此处读取的是当前账户在本机缓存的置顶标题。消息正文、Token 用量及 Pro 次数未由本地接口提供。","These are pinned titles cached locally for the current account. The local interface does not provide message bodies, token usage or Pro message counts.");
        OpenCloudConversation.Content=Localization.Pick("在 ChatGPT 中打开","Open in ChatGPT");
        if (_selectedDetailTask is {} task) DisplayTaskModels(task);
    }

    private void TitleBar_MouseLeftButtonDown(object sender,System.Windows.Input.MouseButtonEventArgs e)
    {
        for(var node=e.OriginalSource as DependencyObject;node is not null && node!=this;node=node is System.Windows.Media.Visual?System.Windows.Media.VisualTreeHelper.GetParent(node):LogicalTreeHelper.GetParent(node))
            if(node is System.Windows.Controls.Primitives.ButtonBase)return;
        if(e.ClickCount==2){WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;return;}
        if(e.ButtonState==System.Windows.Input.MouseButtonState.Pressed)
        {
            if(WindowState==WindowState.Maximized)
            {
                var at=e.GetPosition(this);var ratio=at.X/ActualWidth;
                var screen=PointToScreen(at);var source=PresentationSource.FromVisual(this);
                var desktop=source?.CompositionTarget?.TransformFromDevice.Transform(screen)??screen;
                var restoredWidth=RestoreBounds.Width;WindowState=WindowState.Normal;Left=desktop.X-restoredWidth*ratio;Top=desktop.Y-Math.Min(at.Y,28);
            }
            DragMove();
        }
    }
    private void RefreshLockButton()
    {
        Topmost=KeepOpen;
        var label=KeepOpen ? Localization.Pick("取消窗口置顶","Unpin window") : Localization.Pick("置顶窗口","Pin window");
        FluentIcons.Set(WindowLock,KeepOpen?"lock":"unlock",label);
        var glyph=(UIElement)WindowLock.Content;WindowLock.Content=null;
        FluentIcons.StyleCompactAction(WindowLock);
        WindowLock.Content=new System.Windows.Controls.Viewbox{Width=16,Height=16,Child=glyph,IsHitTestVisible=false};
        WindowLock.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,KeepOpen?"TabSelected":"PreviewHeader");
    }
    private async void LockWindow_Click(object sender,RoutedEventArgs e)
    {
        e.Handled=true;
        WindowLock.IsEnabled=false;
        KeepOpen=!KeepOpen;
        RefreshLockButton();
        try
        {
            if(System.Windows.Application.Current is App app && !await app.SavePinAsync(true,KeepOpen))
            {KeepOpen=!KeepOpen;RefreshLockButton();}
        }
        finally {WindowLock.IsEnabled=true;}
    }
    private void MinimizeWindow_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    private void MaximizeWindow_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    private void CloseWindow_Click(object sender,RoutedEventArgs e){e.Handled=true;_manualCloseRequested=true;Close();}
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.OemComma &&
            System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control &&
            DashboardTabs.IsEnabled && !SettingsTab.IsSelected && System.Windows.Application.Current is App app)
        {
            e.Handled = true;
            app.ShowSettings(this);
            return;
        }
        if (e.Key == System.Windows.Input.Key.Escape && DailyDetailsLayer.IsVisible)
        {
            DismissDailyDetails();
            e.Handled = true;
            return;
        }
        if((e.Key==System.Windows.Input.Key.F4 || e.SystemKey==System.Windows.Input.Key.F4) &&
            (System.Windows.Input.Keyboard.Modifiers&System.Windows.Input.ModifierKeys.Alt)!=0)
        {e.Handled=true;_manualCloseRequested=true;Close();return;}
        base.OnPreviewKeyDown(e);
    }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if(System.Windows.Application.Current is App {IsShuttingDown:false} && !_manualCloseRequested)
        {
            e.Cancel=true;
            if(!KeepOpen)Hide();
            return;
        }
        base.OnClosing(e);
    }
    private void DashboardTabs_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!ReferenceEquals(e.OriginalSource,DashboardTabs) || DashboardTabs.SelectedItem is not System.Windows.Controls.TabItem tab || tab.Content is not FrameworkElement content)return;
        if(IsLoaded && IsVisible && !ReferenceEquals(tab,SettingsTab) && _lastLoad==default)
            _=LoadDataAsync();
        if (ReferenceEquals(tab,TasksTab))
        {
            EnsureTaskView();
            if(IsLoaded)_=RefreshProjectsAsync();
            if(_speedsDirty && !_suspended && _rawTokenUsage is not null)_=UpdateOutputSpeedsAsync(true);
        }
        if(ReferenceEquals(tab,ForecastTab) && !_suspended && _deferredForecast is {} prepare)
        {
            _deferredForecast=null;
            _=prepare();
        }
        if(DashboardTabs.Template?.FindName("DashboardSettings",DashboardTabs) is System.Windows.Controls.Button settingsAction)settingsAction.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,ReferenceEquals(tab,SettingsTab)?"TabSelected":"PreviewRail");
        content.BeginAnimation(OpacityProperty,null);content.RenderTransform=System.Windows.Media.Transform.Identity;
        if(tab.Template?.FindName("TabSurface",tab) is System.Windows.Controls.Border surface)
        {
            var transform=new System.Windows.Media.ScaleTransform(1,1);surface.RenderTransform=transform;
            if((System.Windows.Application.Current as App)?.Settings.ReduceMotion!=true)
                transform.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,new System.Windows.Media.Animation.DoubleAnimation(.92,1,TimeSpan.FromMilliseconds(160)){EasingFunction=new System.Windows.Media.Animation.CubicEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut}});
        }
    }
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateLiveRefresh();
        if(System.Windows.Application.Current is App app && app.Settings.EnablePersonalizedAnalysis &&
            app.MainWindow is MainWindow main && main.ViewModel.LatestSnapshot is {} snapshot &&
            app.DailyBudget.CachedFor(snapshot,main.ViewModel.CurrentModel) is {} cached &&
            cached.Publication.Scope.Account==CodexAccountScope.Current)
        {
            ApplyForecastVisual(cached,true);
        }
        if(WindowState!=WindowState.Minimized)await LoadDataAsync();
    }

    private async void LiveTimer_Tick(object? sender, EventArgs e)
    {
        PausePanel.Refresh();
        if(System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Pressed)return;
        if(TasksTab.IsSelected && DateTimeOffset.UtcNow-_lastProjectCheck>=TimeSpan.FromSeconds(2))
            _=RefreshProjectsAsync();
        var live=(System.Windows.Application.Current?.MainWindow as MainWindow)?.ViewModel;
        var newerBalance=live?.LatestSnapshot is {RefreshFailed:false} verified && _currentSnapshot is {} previous &&
            verified.AccountScope==CodexAccountScope.Current && verified.CapturedAt>previous.CapturedAt &&
            DateTimeOffset.Now-_lastLoad>=TimeSpan.FromSeconds(3);
        if ((_retryRead && DateTimeOffset.Now-_lastLoad>=TimeSpan.FromSeconds(5)) || newerBalance || _suspended && DateTimeOffset.Now-_lastLoad>=TimeSpan.FromSeconds(10) || DateTimeOffset.Now - _lastLoad >= TimeSpan.FromMinutes(1) || live?.CurrentModel!=_lastLiveModel || live?.WorkingTaskCount!=_lastLiveWorkingTasks ||
            (live?.TokenUsage.Total.TotalTokens!=_lastLiveTotal || (live?.TokenUsage.Rows.Count>0 ? live.TokenUsage.Rows[0].ResponseId : null)!=_lastLiveResponse)
                && DateTimeOffset.Now-_lastLoad>=TimeSpan.FromSeconds(3))
            await LoadDataAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadDataAsync(refreshQuota:true);
    }

    private async Task<QuotaReadResult> ReadQuotaAsync(InitialRead? initial,bool refresh)
    {
        if(initial?.Quota is {} pending)
        {
            _lastQuotaSync=DateTimeOffset.UtcNow;
            var result=await pending;
            _lifetime.Token.ThrowIfCancellationRequested();
            if(!refresh && initial.Revision==CodexAppServerConnection.Shared.Revision)return result;
            refresh=true;
        }
        if(refresh || DateTimeOffset.UtcNow-_lastQuotaSync>=TimeSpan.FromMinutes(5))
        {
            _provider.RequestActiveRefresh();
            _lastQuotaSync=DateTimeOffset.UtcNow;
        }
        return await _provider.ReadAsync(_lifetime.Token);
    }

    internal void ShowLivePreview(MainViewModel live)
    {
        if(!_loading || _disposed)return;
        if(_rawTokenUsage is null && !_previewTotalShown)
        {
            if(live.HasTokenUsage)ShowTodayTotal(live.TokenUsage);
            else if(live.SavedToday is {} saved && BeijingUsage.Date(saved.At)==BeijingUsage.Date(DateTimeOffset.UtcNow))
            {
                TodayTokenValue.Text=NumberDisplay.Compact(saved.Tokens);
                TodayTokenChange.Text=Localization.Pick($"上次记录 {saved.At.ToOffset(BeijingUsage.Offset):HH:mm}",$"Saved {saved.At.ToOffset(BeijingUsage.Offset):HH:mm}");
            }
        }
        if(_currentSnapshot is null && live.LatestSnapshot is {RefreshFailed:false} snapshot &&
           snapshot.AccountScope is {Length:>0} scope && scope==CodexAccountScope.Current &&
           snapshot.GetWeeklyFreshness(DateTimeOffset.UtcNow)==DataFreshness.Fresh &&
           (_previewSnapshot is null || snapshot.CapturedAt>_previewSnapshot.CapturedAt))
        {
            _previewSnapshot=snapshot;
            ApplyQuotaBuckets(snapshot);
        }
    }
    private QuotaSnapshot? _previewSnapshot;
    private bool _previewTotalShown;
    private bool _retryRead;

    private void ShowTodayTotal(TokenUsageReport report)
    {
        _previewTotalShown=true;
        TodayTokenChange.Text="";
        var now=DateTimeOffset.UtcNow;
        var today=BeijingUsage.OnDate(report,BeijingUsage.Date(now),now);
        TodayTokenValue.Text=NumberDisplay.Compact(today.TotalTokens);
        TodayTokenValue.ToolTip=NumberDisplay.Format(today.TotalTokens)+" Token";
    }

    private async Task LoadDataAsync(bool refreshQuota=false)
    {
        // Direct settings launches do not need to hydrate history or run forecasts.
        if (_disposed || _loading || SettingsTab.IsSelected) return;
        _loading = true;
        DashboardRefresh.IsEnabled = false;
        try
        {
        StatusText.Text = Localization.Text("RefreshingData");
        var liveSnapshot=(System.Windows.Application.Current?.MainWindow as MainWindow)?.ViewModel.LatestSnapshot;
        var useLive=!refreshQuota && liveSnapshot is not null && CodexAccountScope.Current is {Length:>0} liveAccount && liveSnapshot.AccountScope==liveAccount &&
            !liveSnapshot.RefreshFailed && liveSnapshot.GetWeeklyFreshness(DateTimeOffset.UtcNow)==DataFreshness.Fresh;
        if(System.Windows.Application.Current?.MainWindow is MainWindow monitor)
            ShowLivePreview(monitor.ViewModel);
        var initial=_initial;
        _initial=null;
        var quotaTask=useLive ? Task.FromResult(QuotaReadResult.Success(liveSnapshot!)) : ReadQuotaAsync(initial,refreshQuota);
        var threadsTask=initial?.Threads??Task.Run(()=>_threadTitleProvider.ReadThreadsAsync(_lifetime.Token));
        var usageCutoff = _tokenUsageVisibility.ReadCutoff();
        var usageSince = usageCutoff; // Task/project totals cover retained history; charts still filter their selected date range.
        async Task<TokenUsageReport> CompleteUsageAsync()
        {
            var report=await (initial is not null && initial.Cutoff==usageSince ? initial.Usage
                : Task.Run(() => _tokenReader.ReadAsync(usageSince,_lifetime.Token)));
            if(_tokenReader.Incomplete)
            {
                // One locked log must not hide every readable day. Keep any
                // complete view and do not use a partial report for forecasts.
                if(!_disposed && _rawTokenUsage is null && report.Rows.Count>0)
                    UsageHistory.SetData(report,[],_taskQuota,_dailyQuota);
                throw new System.IO.IOException("Incomplete local usage scan.");
            }
            return report;
        }
        var usageTask=CompleteUsageAsync();
        var settings = System.Windows.Application.Current is App app ? app.Settings : new GuardianSettings();
        // Titles, project grouping and the official balance are independent.
        // Forecasts use the same rows as the display, without their task labels.
        var inputs=UpdateInputsAsync();
        var usage=UpdateUsageAsync();
        await Task.WhenAll(UpdateForecastAsync(),UpdateBreakdownAsync());
        _retryRead=false;

        async Task UpdateInputsAsync()
        {
            var result=await quotaTask;
            _lifetime.Token.ThrowIfCancellationRequested();
            if(_currentSnapshot is null && result.Snapshot is {RefreshFailed:false} balance && !ReferenceEquals(balance,_previewSnapshot))
            {
                _previewSnapshot=balance;
                ApplyQuotaBuckets(balance);
            }
            var (snapshot,entries)=await LoadQuotaInputsAsync(result.Snapshot,usageTask,settings.HistoryRetentionDays);
            _lifetime.Token.ThrowIfCancellationRequested();
            _currentSnapshot=snapshot;
            _quotaEntries=entries;
            if(snapshot is not null)ApplyQuotaBuckets(snapshot);
            else
            {
                StatusText.Text = Localization.Text("NoTrustedQuota");
                OverviewCredits.Text=QuotaBalanceDisplay.Format(null);
                QuotaItems.ItemsSource = Array.Empty<QuotaDisplayItem>();
                BalancePlaceholder.Visibility = Visibility.Visible;
                BalanceHint.Text = StatusText.Text;
                ResetCreditsText.Text = "";
            }
        }

        async Task UpdateForecastAsync()
        {
            await inputs;
            _lifetime.Token.ThrowIfCancellationRequested();
            await ApplyQuotaUsageInsight(_currentSnapshot,usageCutoff,settings.EnablePersonalizedAnalysis,await usageTask);
        }

        async Task UpdateBreakdownAsync()
        {
            await Task.WhenAll(inputs,usage);
            _lifetime.Token.ThrowIfCancellationRequested();
            await UpdateTaskQuotaAsync();
            _lifetime.Token.ThrowIfCancellationRequested();
            DailyQuotaRanking.SetData(_usageIndex,_taskQuota);
            ApplyHistory();
            await UpdateQuotaTrendAsync(_quotaEntries,_currentSnapshot?.AccountScope??CodexAccountScope.Current);
        }

        async Task UpdateUsageAsync()
        {
            var report=await usageTask;
            _lifetime.Token.ThrowIfCancellationRequested();
            // Never block local history on a slow account probe or remote thread list.
            if(_rawTokenUsage is null)
            {
                ShowTodayTotal(report);
                UsageHistory.SetData(report,[],_taskQuota,_dailyQuota);
            }
            var threads = await threadsTask;
            _lifetime.Token.ThrowIfCancellationRequested();
            var catalog = await Task.Run(CodexSidebarCatalog.Read,_lifetime.Token);
            _lifetime.Token.ThrowIfCancellationRequested();
            _=CumulativeValue.RefreshAsync(report,usageCutoff);
            var live=(System.Windows.Application.Current?.MainWindow as MainWindow)?.ViewModel;
            _lastLiveWorkingTasks=live?.WorkingTaskCount;_lastLiveModel=live?.CurrentModel;_lastLiveTotal=live?.TokenUsage.Total.TotalTokens??0;
            _lastLiveResponse=live?.TokenUsage.Rows.Count>0 ? live.TokenUsage.Rows[0].ResponseId : null;
            var usageDate = BeijingUsage.Date(DateTimeOffset.Now);
            var unchanged = _rawTokenUsage is not null && _lastUsageDate == usageDate && (ReferenceEquals(_rawTokenUsage,report) || _rawTokenUsage.RecordedRows.SequenceEqual(report.RecordedRows)) &&
                _threads.Count == threads.Count && _threads.SequenceEqual(threads) && _sidebarCatalog.Matches(catalog);
            _rawTokenUsage = report;
            _lastUsageDate = usageDate;
            _threads = threads;
            _sidebarCatalog = catalog;
            if (!unchanged)
            {
                var (named,presentation)=await Task.Run(() =>
                {
                    var names = threads.ToDictionary(thread => thread.Id, thread => thread.Name, StringComparer.Ordinal);
                    var usage = ApplyTaskNames(report, names);
                    return (usage,PrepareTokenPresentation(usage,threads,catalog,DateTimeOffset.Now.ToOffset(BeijingUsage.Offset)));
                }, _lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                _tokenUsage = named;
                ApplyTokenPresentation(presentation);
                EnsureTaskView();
            }

            await UpdateOutputSpeedsAsync(!unchanged);
        }

        if(_disposed || _currentSnapshot is not {} snapshot)return;
        var preferred = QuotaDisplayPolicy.Select(snapshot,"auto",DateTimeOffset.UtcNow);
        StatusText.Text = snapshot.RefreshFailed ? Localization.Pick("刷新失败 · 保留上次官方额度，请稍后刷新","Refresh failed · showing previous official quota") : preferred is null
            ? Localization.Text("NoTrustedQuota")
            : Localization.Pick($"已同步 · {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):HH:mm}",$"Synced · {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):HH:mm}");
        }
        catch(OperationCanceledException) when(_lifetime.IsCancellationRequested) { }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _retryRead=true;
            if(!_disposed)StatusText.Text=Localization.Pick("部分记录暂时无法读取，稍后自动重试。","Some records are unavailable. Retrying soon.");
        }
        finally
        {
            _loading=false;
            _previewSnapshot=null;_previewTotalShown=false;
            if(_disposed)FinishDisposal();
            else {DashboardRefresh.IsEnabled=true;_lastLoad=DateTimeOffset.Now;}
        }
    }

    private async Task<(QuotaSnapshot? Snapshot,QuotaHistoryEntry[] Entries)> LoadQuotaInputsAsync(
        QuotaSnapshot? snapshot,Task<TokenUsageReport> usage,int retentionDays)
    {
        var token=_lifetime.Token;
        var scope=snapshot is null ? CodexAccountScope.Current : snapshot.AccountScope;
        var since=DateTimeOffset.UtcNow.AddDays(snapshot is null ? -90 : -retentionDays);
        return await Task.Run(async () =>
        {
            if(snapshot is not null)await _history.AppendAsync(snapshot,token).ConfigureAwait(false);
            var account=snapshot is null && scope is (null or "signed-out") ? Array.Empty<QuotaHistoryEntry>() :
                (await _history.ReadSinceAsync(since,token).ConfigureAwait(false))
                    .Where(entry=>CodexAccountScope.Belongs(entry.AccountScope,scope)).ToArray();
            await usage.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var entries=MergeObservations(_tokenReader.QuotaHistoryFor(scope),account);
            return (snapshot is null ? null : MainViewModel.BackfillLastKnownWindows(snapshot,entries),entries);
        },token).ConfigureAwait(false);
    }

    // Both readers already return chronological observations. Keep session
    // evidence first on ties so that the account sample remains the last one.
    private static QuotaHistoryEntry[] MergeObservations(IReadOnlyList<QuotaHistoryEntry> sessions,
        IReadOnlyList<QuotaHistoryEntry> account)
    {
        var merged=new QuotaHistoryEntry[sessions.Count+account.Count];
        int a=0,b=0;
        for(int i=0;i<merged.Length;i++)
            merged[i]=b==account.Count || a<sessions.Count && sessions[a].CapturedAt<=account[b].CapturedAt
                ? sessions[a++] : account[b++];
        return merged;
    }

    private void ApplyHistory()
    {
        if(_suspended && DailyDetailsLayer.Children.OfType<DailyUsageDetailsView>().FirstOrDefault() is {} detail)
            detail.ResumeHistory(_tokenUsage,_usageIndex,_taskQuota);
        _suspended=false;
        UsageHistory.SetData(_historyReport ?? _tokenUsage, _taskQuotaEntries ?? _quotaEntries, _taskQuota, _dailyQuota);
        EnsureTaskView();
    }

    private bool _checkingProjects;
    private DateTimeOffset _lastProjectCheck;
    private async Task RefreshProjectsAsync()
    {
        if(_disposed || _checkingProjects || _suspended || (_loading && _rawTokenUsage is not null))return;
        _checkingProjects=true;
        _lastProjectCheck=DateTimeOffset.UtcNow;
        try
        {
            var report=_tokenUsage;
            var previous=_sidebarCatalog;
            var initial=_rawTokenUsage is null;
            var threads=_threads;
            // Project-only changes do not generate token events. Poll the
            // small local index only while this tab is visible.
            var update=await Task.Run(()=>
            {
                var next=CodexSidebarCatalog.Read();
                var current=next.ReadLocalThreads();
                if(current.Count==0 && threads.Count>0)current=threads;
                var index=previous.Matches(next) && current.SequenceEqual(threads)
                    ? null : CodexUsageIndex.Build(report,current,next);
                return (next,current,index);
            });
            if(_disposed || _suspended || !TasksTab.IsSelected || update.index is null ||
               !ReferenceEquals(report,_tokenUsage) || !ReferenceEquals(previous,_sidebarCatalog) ||
               (initial ? _rawTokenUsage is not null : _loading))return;
            _sidebarCatalog=update.next;
            _threads=update.current;
            _usageIndex=update.index;
            _taskSidebarDirty=true;
            ShowUsageOverview();
            EnsureTaskView();
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            if(!_disposed)UsageOverviewText.Text=Localization.Pick("项目暂时无法读取，正在重试","Retrying local projects");
        }
        finally{_checkingProjects=false;}
    }

    private void EnsureTaskView()
    {
        if (!_taskSidebarDirty || TasksTab?.IsSelected != true) return;
        _taskSidebarDirty = false;
        _taskRows = _usageIndex.Tasks.Select(ToDisplayTask).ToArray();
        RebuildSidebar(preserveScroll: true);
    }

    private async Task UpdateQuotaTrendAsync(IReadOnlyList<QuotaHistoryEntry> entries,string? scope)
    {
        var now=DateTimeOffset.UtcNow;
        _trendScope=scope;
        var revision=++_trendRevision;
        if(QuotaTrend.Visibility != Visibility.Visible || _disposed) return;
        if(scope is null or "signed-out") { QuotaTrend.SetData([],now); return; }
        var candles=await Task.Run(()=>QuotaCandlesticks.Calculate(entries
            .Where(entry=>CodexAccountScope.Belongs(entry.AccountScope,scope))
            .Select(entry=>entry.AccountScope == scope ? entry : entry with {AccountScope=scope}),scope,now));
        if(!_disposed && revision==_trendRevision && QuotaTrend.Visibility==Visibility.Visible)QuotaTrend.SetData(candles,now);
    }

    private async Task UpdateOutputSpeedsAsync(bool recordsChanged)
    {
        if(TasksTab.IsSelected!=true)
        {
            _speedsDirty=true;
            return;
        }
        var roots=_threads.Where(thread=>!thread.IsSubagent && !thread.IsArchived).Select(thread=>thread.Id).ToHashSet(StringComparer.Ordinal);
        var sessions=_tokenReader.WorkSessions.Where(session=>roots.Contains(session.SessionId)).ToArray();
        if(!_speedsDirty && !recordsChanged && _speedSessions.SequenceEqual(sessions))return;
        var revision=++_speedRevision;
        var report=_tokenUsage;
        var (speeds,byTurn)=await Task.Run(()=>
        {
            var values=RecordedOutputSpeed.Turns(report.Rows,sessions,DateTimeOffset.Now)
                .Select(turn=>turn with {TaskLabel=report.LabelFor(turn.SessionId,turn.TaskLabel)}).ToArray();
            return (values,values.ToLookup(turn=>(turn.SessionId,turn.TurnId)));
        });
        if(_disposed || revision!=_speedRevision || !ReferenceEquals(report,_tokenUsage))return;
        _speedsDirty=false;
        _speedSessions=sessions;
        _outputSpeeds=speeds;
        _speedsByTurn=byTurn;
        if(!_disposed && !_taskSidebarDirty && TasksTab.IsSelected && CallHistoryDetails.Visibility==Visibility.Visible)
        {RenderSelectedSpeeds();RenderTurns();}
        else _taskSidebarDirty=true;
    }

    private IReadOnlyList<TokenUsageRow>? _taskQuotaRows;
    private IReadOnlyList<QuotaHistoryEntry>? _taskQuotaEntries;
    private bool _taskQuotaSingleAccount;
    private async Task UpdateTaskQuotaAsync()
    {
        var rows=_tokenUsage.Rows;var entries=_quotaEntries;
        var today = BeijingUsage.Date(DateTimeOffset.UtcNow);
        var current = _tokenReader.LatestModelSelection;
        var plan = _currentSnapshot?.PlanType?.Trim();
        if (!string.IsNullOrEmpty(plan)) plan = char.ToUpperInvariant(plan[0]) + plan[1..];
        var mode = CodexSpeedMode.Normalize(current?.ServiceTier) switch { "fast" => "Fast", "ultrafast" => "Ultrafast", _ => null };
        var model = current is null ? null : DisplayModel(current.Model);
        DashboardSubtitleText.Text = string.Join("  ·  ", new[] {plan, model, mode}.Where(x => !string.IsNullOrWhiteSpace(x)));
        DashboardSubtitleText.ToolTip = current is null ? null : Localization.Pick($"最近选择于 {current.At.ToOffset(BeijingUsage.Offset):MM/dd HH:mm}", $"Last selected {current.At.ToOffset(BeijingUsage.Offset):MM/dd HH:mm}");
        var singleAccount=CodexAccountScope.HasSingleAccount;
        var historyChanged=_taskQuotaEntries is null || !_taskQuotaEntries.SequenceEqual(entries);
        var attributionChanged=historyChanged || !ReferenceEquals(rows,_taskQuotaRows) || singleAccount!=_taskQuotaSingleAccount;
        if(!attributionChanged && _summaryDate==today && _summaryModel==current?.Model && _taskQuotaWeekly==_currentSnapshot?.Weekly)return;
        var weekly=_currentSnapshot?.Weekly;
        var refreshAttribution=attributionChanged || _taskQuotaWeekly!=weekly;
        if (refreshAttribution)
        {
            var observed=_currentSnapshot?.WeeklyObservedAt;
            (_taskQuota,_dailyQuota,_cycleQuota)=await Task.Run(()=>
            {
                var current=singleAccount && weekly is not null && observed is {} at && weekly.ResetsAt>DateTimeOffset.UtcNow
                    ? ModelQuotaUsage.AttributeCurrentCycle(rows.Where(row=>row.Timestamp>=weekly.ResetsAt.AddMinutes(-weekly.WindowMinutes)
                        && row.Timestamp<=at).ToArray(),entries,weekly,at) : new TaskQuotaUsage();
                return (attributionChanged ? TaskQuotaUsage.Calculate(rows,singleAccount ? entries : []) : _taskQuota,
                    historyChanged ? QuotaObservations.Daily(entries,BeijingUsage.Offset) : _dailyQuota,current);
            }, _lifetime.Token);
        }
        _taskQuotaWeekly=weekly;
        _summaryDate = today;
        _summaryModel = current?.Model;
        UpdateTodaySummary(today);
        _taskQuotaRows=rows;
        if(historyChanged)_taskQuotaEntries=entries;
        _taskQuotaSingleAccount=singleAccount;
        if(refreshAttribution && !_disposed && !_taskSidebarDirty && _selectedDetailTask is not null)
        {
            if(TasksTab.IsSelected)
            {
                ShowTaskQuota(_selectedDetailTask);
                if(attributionChanged)
                {
                    DisplayTaskModels(_selectedDetailTask);
                    TaskHistoryChart.SetScopedReport(new(_selectedDetailTask.Rows??[]),_taskQuota);
                    RenderTurns();
                }
            }
            else _taskSidebarDirty=true;
        }
    }
    private DateOnly? _summaryDate;
    private string? _summaryModel;

    internal static string DisplayModel(string model)
    {
        var id = ModelIdentity.Normalize(model);
        if (!id.StartsWith("gpt-", StringComparison.Ordinal)) return id;
        var parts = id.Split('-', 3);
        if (parts.Length < 3 || parts[2].Length == 0) return id;
        return $"GPT-{parts[1]} {char.ToUpperInvariant(parts[2][0])}{parts[2][1..]}";
    }

    private static string PointValue(double value) => value is > 0 and < .005 ? "< 0.01%" : $"{value:0.##}%";

    private void UpdateTodaySummary(DateOnly today)
    {
        var now = DateTimeOffset.UtcNow;
        var calls = _tokenUsage.Rows.Where(row => row.Timestamp <= now && BeijingUsage.Date(row.Timestamp) == today).ToArray();
        var observed = _dailyQuota.GetValueOrDefault(today);
        var measured = observed?.Known == true;
        TodayQuotaValue.Text = measured ? $"≥ {observed!.Consumed}%" : "—";
        var note = measured
            ? Localization.Pick("仅统计北京时间今天内已观测到的周额度下降。跨日变化不计入，实际消耗可能更高。", "Observed drops within today (UTC+8). Excludes changes across midnight. Actual usage may be higher.")
            : Localization.Pick("等待同一周期内的两次账户观测。", "Waiting for two readings in the same quota cycle.");
        TodayQuotaValue.ToolTip = note;
        var active = _summaryModel is null ? [] : calls.Where(row => ModelIdentity.Normalize(row.Model) == _summaryModel).ToArray();
        var sample = active.Length > 0 ? active : calls;
        var scope = active.Length > 0 ? DisplayModel(_summaryModel!) : Localization.Pick("本机", "Local");
        var matched = _taskQuota.ForPeriod(sample, today, today, BeijingUsage.Offset);
        TodayModelQuota.Text = sample.Length == 0 ? Localization.Pick("今天还没有调用", "No calls today") :
            matched.Points is {} points ? $"{scope}  ≈ {PointValue(points)}" : scope + Localization.Pick(" · 等待额度变化", " · Pending");
        TodayCoverage.Text = matched.Points is null || sample.Length == 0 ? "" :
            Localization.Pick($"匹配了 {matched.Coverage:0.#}% 的 Token", $"{matched.Coverage:0.#}% of tokens matched");
        TodayModelQuota.ToolTip = sample.Length == 0 ? note : Localization.Pick(
            $"已匹配 {matched.Coverage:0.#}% 的 {scope} Token。按模型、缓存及速度分摊已观测的周额度变化。未匹配的调用不计入估算。",
            $"Matched {matched.Coverage:0.#}% of {scope} tokens. Only observed drops are split by model, cache and speed. Unmatched calls are excluded.");
        if (active.Length > 0 && _summaryModel == "gpt-6.3-astra")
            TodayModelQuota.ToolTip += Localization.Pick("\n按 Plus / Pro 标准模式用量约为 6.2 Astra 的 3 倍估算，Fast 权重为标准的 2 倍。购买积分独立计算。", "\nPlus/Pro estimate: about 3× the standard usage of 6.2 Astra. Fast counts twice. Purchased credits are separate.");
        var value = ApiEquivalentCost.Calculate(calls);
        TodayApiValue.Text = Localization.Text("DeskApiLabel") + " " + CostDisplay.Format(value);
        TodayApiValue.ToolTip = Localization.Pick("本机今日全部模型的 API 参考价值。", "API equivalent of all local models today. ") + CostDisplay.Basis;
    }

    private static string TaskQuotaText(IEnumerable<TokenUsageRow> rows,TaskQuotaUsage attribution)
    {
        var quota=attribution.ForRows(rows);
        return quota.Points is { } points ? Localization.Pick($"已匹配区间估算消耗 {points:0.##} 个周额度百分点",$"Matched-interval estimate: {points:0.##} weekly quota points") :
            Localization.Pick("额度消耗：尚无可匹配观测区间","Quota usage: no matching observations");
    }
    private static string TurnSpeedText(TaskTurnUsage turn,ILookup<(string Session,string? Turn),TurnOutputSpeed>? lookup)
    {
        var speeds=lookup is null ? Array.Empty<TurnOutputSpeed>() :
            turn.Rows.SelectMany(row=>new[]{(row.SessionId,row.TurnId),(row.SessionId,row.RootTurnId)})
                .Distinct().SelectMany(key=>lookup[key]).ToArray();
        return speeds.Length>0 ? Localization.Pick($"平均输出 {speeds.Sum(speed=>speed.OutputTokens)/speeds.Sum(speed=>speed.Seconds):0.0} Token/s",$"Average output {speeds.Sum(speed=>speed.OutputTokens)/speeds.Sum(speed=>speed.Seconds):0.0} Token/s") :
            Localization.Pick("平均输出：时长未记录","Average output: timing unavailable");
    }

    private void ApplyQuotaBuckets(QuotaSnapshot snapshot)
    {
        OverviewCredits.Text=QuotaBalanceDisplay.Format(snapshot);
        var balances = QuotaDisplayPolicy.Targets(snapshot)
            .OrderBy(target => target.BucketId == "codex" ? 0 : 1)
            .ThenBy(target => target.Window.WindowMinutes == 10080 ? 0 : target.Window.WindowMinutes)
            .Select(target => new QuotaDisplayItem(Localization.QuotaName(target.BucketId,target.BucketName), FormatWindowLabel(target.Window.WindowMinutes), target.Window.RemainingPercent, $"{target.Window.RemainingPercent}%", FormatReset(target.Window.ResetsAt), QuotaProgressBrush(target.Window.RemainingPercent)){ResetAtText=target.Window.ResetsAt.ToOffset(BeijingUsage.Offset).ToString("MM/dd HH:mm",System.Globalization.CultureInfo.InvariantCulture)+Localization.Pick(" 重置"," reset"), IsMain=target.BucketId=="codex", IsWeek=target.Window.WindowMinutes==10080})
            .ToArray();
        QuotaItems.ItemsSource = balances;
        BalancePlaceholder.Visibility = balances.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        BalanceHint.Text = Localization.Text("NoTrustedQuota");
        ResetCreditsText.ToolTip = string.Join("\n",snapshot.ResetCredits.Select(c=>$"{c.Title??Localization.Pick("重置卡","Reset credit")} · {c.Status} · {(c.ExpiresAt is { } end ? end.ToOffset(BeijingUsage.Offset).ToString("yyyy-MM-dd HH:mm",System.Globalization.CultureInfo.InvariantCulture)+Localization.Pick(" 到期"," expiry") : Localization.Pick("未提供到期时间","Expiry not provided"))}"));
        ResetCreditsText.Text = snapshot.ResetCreditsAvailable is { } count ? Localization.Text("ResetCredits", count) : Localization.Pick("重置卡：接口未提供","Reset credits: unavailable");
    }

    private void ApplyTokenUsage(TokenUsageReport report, IReadOnlyList<CodexThreadInfo> threads)
        =>ApplyTokenPresentation(PrepareTokenPresentation(report,threads,_sidebarCatalog,DateTimeOffset.Now.ToOffset(BeijingUsage.Offset)));

    private sealed record TokenPresentation(TokenUsageReport Report,TokenUsageCounters Today,DailyTokenChange TodayChange,long SevenDayTokens,ApiValue TodayCost,ApiValue SevenDayCost,int ActiveTasks,CodexUsageIndex Index);
    private static TokenPresentation PrepareTokenPresentation(TokenUsageReport report,IReadOnlyList<CodexThreadInfo> threads,CodexSidebarCatalog catalog,DateTimeOffset now)
    {
        if(report.Rows.Count>0 && report.Rows[0].Timestamp>now)report=ApplyTaskNames(new(report.RecordedRows.Where(row=>row.Timestamp<=now).ToArray()),threads.ToDictionary(t=>t.Id,t=>t.Name,StringComparer.Ordinal));
        var todayDate = BeijingUsage.Date(now);
        var today = BeijingUsage.OnDate(report,todayDate,now);
        var daily = QuotaUsageInsightCalculator.DailyTotals(report, now);
        return new(report,today,DailyTokenComparison.Calculate(report.Rows,now),daily.Sum(item=>item.TotalTokens),
            ApiEquivalentCost.Calculate(report.Rows.Where(row=>BeijingUsage.Date(row.Timestamp)==todayDate)),
            ApiEquivalentCost.Calculate(report.Rows.Where(row=>BeijingUsage.Date(row.Timestamp)>=todayDate.AddDays(-6))),
            report.Rows.TakeWhile(row=>BeijingUsage.Date(row.Timestamp)==todayDate).Select(row=>report.LabelFor(row)).Distinct(StringComparer.Ordinal).Count(),CodexUsageIndex.Build(report,threads,catalog));
    }
    private void ApplyTokenPresentation(TokenPresentation presentation)
    {
        var report=presentation.Report;var today=presentation.Today;
        TodayTokenValue.Text = NumberDisplay.Compact(today.TotalTokens);
        TodayTokenValue.ToolTip=NumberDisplay.Format(today.TotalTokens)+" Token";
        var change=presentation.TodayChange;
        TodayTokenChange.Text=change.Percent is {} percent
            ? Localization.Pick("较昨日同期 ", "vs. yesterday ")+$"{(Math.Abs(percent)<.05 ? "0.0" : percent.ToString("+0.0;−0.0",System.Globalization.CultureInfo.CurrentCulture))}%"
            : Localization.Pick("暂无昨日同期数据","No comparison yet");
        TodayTokenChange.SetResourceReference(TextBlock.ForegroundProperty,change.Percent switch
        {
            >= .05 => "UsageRiseInk",
            <= -.05 => "UsageFallInk",
            _ => "GlassMuted"
        });
        TodayTokenChange.ToolTip=change.Percent is null
            ? "昨日同期无可比较用量"
            : $"昨日同期 {NumberDisplay.Format(change.YesterdayToSameTime)} Token · 对比截至同一时刻";
        TodayApiValue.Text=Localization.Text("DeskApiLabel")+" "+CostDisplay.Format(presentation.TodayCost);TodayApiValue.ToolTip=CostDisplay.Basis;
        SevenDayTokenValue.Text = NumberDisplay.Format(presentation.SevenDayTokens);
        SevenDayApiValue.Text=CostDisplay.Format(presentation.SevenDayCost);SevenDayApiValue.ToolTip=CostDisplay.Basis;
        CacheHitValue.Text = today.InputTokens==0 ? "—" : $"{today.CachedInputTokens*100d/today.InputTokens:F1}%";
        ActiveTasksValue.Text = presentation.ActiveTasks
            .ToString(System.Globalization.CultureInfo.CurrentCulture);
        TokenDataSourceText.Text=Localization.Text("BeijingTokenSource")+Localization.Pick(" · 不含 Auto Review"," · excludes Auto Review");
        TodayTokenCaption.Text=Localization.Text("TodayBeijingTokens");
        _historyReport = report;
        _usageIndex = presentation.Index;
        _taskSidebarDirty = true;
        ShowUsageOverview();
        TokenScanText.Text = Localization.Pick("项目与任务 · 不含已归档与 Auto Review","Projects and tasks · excludes archives and Auto Review");
    }

    private void ShowUsageOverview()
    {
        UsageOverviewText.Text=(_sidebarCatalog.UsingSavedProjects ? Localization.Pick("项目待同步 · ","Pending project sync · ") : "")+
            (_rawTokenUsage is null ? Localization.Pick("正在读取本机用量…","Reading local usage…") :
            Localization.Text("UsageOverview",NumberDisplay.Format(_usageIndex.Tasks.Sum(task=>task.Total.TotalTokens)),_usageIndex.Tasks.Count));
    }

    private void TaskSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        TaskSearchHint.Visibility = string.IsNullOrEmpty(TaskSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RebuildSidebar();
    }

    private void TaskSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || string.IsNullOrEmpty(TaskSearchBox.Text)) return;
        TaskSearchBox.Clear();
        e.Handled = true;
    }

    private void RebuildSidebar(bool preserveScroll = false)
    {
        if (UsageSidebar is null || _suspended) return;
        var selectedKey = _detailKey ?? (UsageSidebar.SelectedItem as UsageSidebarNode)?.Key;
        var expanded = _savedExpanded ?? FlattenSidebar(_sidebarNodes).Where(node => node.IsExpanded).Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        var query = TaskSearchBox.Text.Trim();
        bool Matches(string name) => name.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        UsageSidebarNode TaskNode(TaskUsageDisplayRow task) => new("task:" + task.Id, task.Name, _rawTokenUsage is null ? "—" : task.TotalText,
            TaskId:task.Id, LastActive:task.LastActive, LastActiveText:task.LastActiveText, TotalTokens:task.TotalTokens);
        var pinnedIds=_usageIndex.Tasks.Where(task=>task.Thread.IsPinned).Select(task=>task.Thread.Id).ToHashSet(StringComparer.Ordinal);
        var pinned=_taskRows.Where(task=>pinnedIds.Contains(task.Id) && Matches(task.Name)).Select(TaskNode).ToArray();
        var cloudPinned=_sidebarCatalog.ChatGptPinned.Where(chat=>Matches(chat.Title)).Select(chat=>new UsageSidebarNode("chatgpt:"+chat.Id,chat.Title,"ChatGPT",Conversation:chat)).ToArray();
        var projects = _usageIndex.Projects.Select(project => new UsageSidebarNode("scope:" + project.Key, project.Name,
            _rawTokenUsage is null ? "—" : NumberDisplay.Format(project.Total.TotalTokens), ProjectKey:project.Key, TotalTokens:project.Total.TotalTokens,
            Children: _taskRows.Where(task => task.ProjectKey == project.Key && (Matches(project.Name) || Matches(task.Name))).Select(TaskNode).ToArray()))
            .Where(node => Matches(node.Name) || node.Items.Count > 0).ToArray();
        var tasks = _taskRows.Where(task => !pinnedIds.Contains(task.Id) && task.ProjectKey.Length == 0 && Matches(task.Name)).Select(TaskNode).ToArray();
        _sidebarNodes = [..(pinned.Length+cloudPinned.Length>0 ? new UsageSidebarNode[]{new("pinned",Localization.Pick("置顶","Pinned"),"",Children:[..pinned,..cloudPinned],IsSection:true)} : []),new("projects", Localization.Text("SidebarProjects")+(_sidebarCatalog.UsingSavedProjects ? Localization.Pick(" · 待同步"," · Pending sync") : ""), "", Children: projects, IsSection: true),
            new("tasks", Localization.Text("SidebarTasks"), "", Children: tasks, IsSection: true)];
        var nodes = FlattenSidebar(_sidebarNodes).ToArray();
        var selected = nodes.FirstOrDefault(node => node.Key == selectedKey);
        if (selected is null) selected = nodes.Where(node=>node.TaskId is not null).OrderByDescending(node=>node.LastActive).FirstOrDefault() ?? projects.FirstOrDefault();
        foreach (var node in nodes)
        {
            node.IsExpanded = node.IsSection || expanded.Contains(node.Key) || query.Length > 0 || node.Items.Any(item => item == selected);
            node.IsSelected = node == selected;
        }
        var viewer = FindScrollViewer(UsageSidebar);
        var offset = preserveScroll ? _savedOffset ?? viewer?.VerticalOffset : null;
        _savedOffset=null;
        _savedExpanded=null;
        _updatingSidebar = true;
        UsageSidebar.ItemsSource = _sidebarNodes;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,()=>_updatingSidebar=false);
        if(_rawTokenUsage is null)ShowPendingSelection(selected);
        else if(preserveScroll || selected?.Key!=_detailKey || _selectedDetailTask is null)ShowSidebarNode(selected);
        TaskResultText.Text = Localization.Text("TaskResultCount", nodes.Count(node => node.TaskId is not null), _taskRows.Count);
        TaskEmptyState.Visibility = projects.Length == 0 && tasks.Length == 0 && pinned.Length+cloudPinned.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        if (offset is { } position && viewer is not null)
        {
            UsageSidebar.UpdateLayout();
            viewer.ScrollToVerticalOffset(position);
        }
    }

    private static IEnumerable<UsageSidebarNode> FlattenSidebar(IEnumerable<UsageSidebarNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in FlattenSidebar(node.Items)) yield return child;
        }
    }

    private void UsageSidebar_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if(_updatingSidebar)return;
        if(_rawTokenUsage is null)ShowPendingSelection(e.NewValue as UsageSidebarNode);
        else ShowSidebarNode(e.NewValue as UsageSidebarNode);
    }

    private void ShowPendingSelection(UsageSidebarNode? node)
    {
        _detailKey=node?.Key;
        SelectedTaskTitle.Text=node?.Name ?? Localization.Text("SelectTaskPrompt");
        TaskBreadcrumb.Text=_retryRead ? Localization.Pick("本机记录待同步","Pending usage sync") :
            Localization.Pick("正在读取本机用量…","Reading local usage…");
    }

    private void ShowSidebarNode(UsageSidebarNode? node)
    {
        CloudConversationDetails.Visibility=Visibility.Collapsed;TaskDetailScroll.Visibility=Visibility.Visible;_cloudDetail=null;
        if(node?.Conversation is {} conversation)
        {
            ShowSelectedTask(null);_detailKey=node.Key;_cloudDetail=conversation;
            TaskDetailScroll.Visibility=Visibility.Collapsed;CloudConversationDetails.Visibility=Visibility.Visible;
            CloudConversationTitle.Text=conversation.Title;
            CloudConversationUpdated.Text=conversation.UpdatedAt?.ToOffset(BeijingUsage.Offset).ToString("yyyy-MM-dd HH:mm",System.Globalization.CultureInfo.InvariantCulture)??"";
            return;
        }
        if (node?.ProjectKey is {} key && _usageIndex.Projects.FirstOrDefault(project=>project.Key==key) is {} project)
        {
            ShowSelectedTask(new("", project.Name, project.Total.TotalTokens, NumberDisplay.Format(project.Total.TotalTokens), null,
                "", project.CallCount, project.Total, project.Models, project.Key,project.Tasks.SelectMany(t=>t.Rows).ToArray()));
            SelectedTaskMeta.Text = Localization.Text("ProjectDetailMeta", project.Tasks.Count, NumberDisplay.Format(project.CallCount), project.Models.Count);
        }
        else ShowSelectedTask(node?.TaskId is {} id ? _taskRows.FirstOrDefault(task=>task.Id==id) : null);
    }
    private void OpenChatGpt_Click(object sender,RoutedEventArgs e)
    {if(_cloudDetail is {} chat)System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://chatgpt.com/c/"+Uri.EscapeDataString(chat.Id)){UseShellExecute=true});}
    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    private static TaskUsageDisplayRow ToDisplayTask(CodexTaskUsage task)
    {
        var rows=task.InheritedRows.Count==0 ? task.Rows : task.Rows.Concat(task.InheritedRows).OrderByDescending(row=>row.Timestamp).ToArray();
        var total=task.InheritedRows.Count==0 ? task.Total : TokenUsageReport.Sum(rows);
        var models=task.InheritedRows.Count==0 ? task.Models : CodexUsageIndex.MergeModels(rows.GroupBy(row=>row.Model).Select(group=>new TokenUsageModelSummary(group.Key,
            string.Join(", ",group.Select(row=>row.Effort).Distinct()),group.Aggregate(TokenUsageCounters.Empty,(sum,row)=>sum+row.Usage))));
        return new(task.Thread.Id,task.Thread.Name,total.TotalTokens,NumberDisplay.Format(total.TotalTokens),
            task.LastActive,task.LastActive?.ToOffset(BeijingUsage.Offset).ToString("yyyy-MM-dd HH:mm",System.Globalization.CultureInfo.CurrentCulture)??Localization.Text("NoVisibleUsage"),
            rows.Count,total,models,task.ProjectKey,rows,task.InheritedRows.Count);
    }

    private async Task ApplyQuotaUsageInsight(QuotaSnapshot? snapshot,DateTimeOffset usageCutoff,bool analysisEnabled,TokenUsageReport? raw=null)
    {
        if(_disposed)return;
        var revision=++_insightRevision;
        var now=DateTimeOffset.UtcNow;
        var report=raw??_tokenUsage;var entries=_quotaEntries;
        // The usage and project views do not need calibration or a forecast.
        _deferredForecast=null;
        if(!ForecastTab.IsSelected)
        {
            _deferredForecast=()=>ApplyQuotaUsageInsight(snapshot,usageCutoff,analysisEnabled,report);
            return;
        }
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if(_disposed || revision!=_insightRevision)return;
        var table=RefreshModelTableAsync(snapshot,usageCutoff,analysisEnabled,revision,report,entries);
        var service=(System.Windows.Application.Current as App)?.DailyBudget;
        DailyBudgetState? state;
        try
        {
            state=analysisEnabled && service is not null
                ? await service.GetAsync(snapshot,report,entries,_tokenReader.LatestModelSelection?.Model,_tokenReader.LatestModelSelection)
                : null;
            if(!_disposed && revision==_insightRevision)
            {
                ApplyForecastVisual(state,analysisEnabled);
            }
        }
        finally { await table; }
        if(_disposed || revision!=_insightRevision)return;
        WeeklyRemainingTokenValue.Text="—";
        if(state?.Output.Epoch?.StartedAt is {} start)
        {
            var rows=report.Rows.Where(row=>row.Timestamp>=start && row.Timestamp<=now && !row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase)).ToArray();
            WeeklyUsedTokenValue.Text=Localization.Pick("本周期本机记录 ","Local records in this cycle ")+NumberDisplay.Format(rows.Sum(row=>row.Usage.TotalTokens))+" Token\n"+CostDisplay.FromRows(rows);
        }
        else WeeklyUsedTokenValue.Text=Localization.Pick("周期起点尚未确认","Cycle start not yet confirmed");
        WeeklyTokenEstimateDetail.Text=state?.Panel.Balance??Localization.Pick("等待官方周额度","Waiting for official weekly quota");
    }


    private async Task RefreshModelTableAsync(QuotaSnapshot? snapshot,DateTimeOffset usageCutoff,bool analysisEnabled,int revision,
        TokenUsageReport report,IReadOnlyList<QuotaHistoryEntry> entries)
    {
        if(_disposed)return;
        var now=DateTimeOffset.UtcNow;
        var target=snapshot?.GetTargets().FirstOrDefault(t=>t.BucketId=="codex" && t.Window.WindowMinutes==10080);
        var models=await Task.Run(()=>
        {
            var valid=analysisEnabled && target is not null && target.Window.ResetsAt>now && QuotaSnapshot.GetFreshness(target.ObservedAt,now) is not (DataFreshness.Expired or DataFreshness.Unavailable);
            var projections=valid ? QuotaTokenCalibration.ProjectModels(report,entries,target!.Window,target.ObservedAt,now,usageCutoff,snapshot) : Array.Empty<ModelTokenProjection>();
            var totals=new Dictionary<string,long>(StringComparer.Ordinal);
            foreach(var row in report.Rows)
                totals[row.Model]=totals.GetValueOrDefault(row.Model)+row.Usage.TotalTokens;
            return (Projections:projections,Totals:totals,Credits:CreditBalanceRunway.Calculate(report,snapshot?.ExtraCredits,now));
        });
        if(_disposed || revision!=_insightRevision)return;
        ApplyModelRemaining(target,analysisEnabled,now,models.Projections,models.Totals,models.Credits);
    }

    private void ApplyModelRemaining(QuotaTarget? target, bool enabled, DateTimeOffset now,IReadOnlyList<ModelTokenProjection> projections,IReadOnlyDictionary<string,long> totals,CreditBalanceRunway? credits=null)
    {
        ModelRemainingRows.ItemsSource = Array.Empty<ModelRemainingDisplay>();
        ModelEstimateBasis.Text = Localization.Text(enabled ? "NoTrustedQuota" : "PersonalizedAnalysisOffShort");
        if(enabled && target?.Window.RemainingPercent==0 && credits is {Balance:>0} or {Unlimited:true})
        {
            ModelRemainingRows.ItemsSource=credits.Models.Select(model=>new ModelRemainingDisplay(DisplayModel(model.Model),
                model.Tokens is {} count ? Localization.Text("ModelRemainingValue",NumberDisplay.Compact(count)) : credits.Unlimited ? Localization.Pick("不限量积分","Unlimited credits") : "—",
                model.Tokens is null ? Localization.Pick("暂无该模型可用的积分换算样本","No usable credit-rate sample for this model") :
                    Localization.Pick($"积分可维持约 {NumberDisplay.Compact(model.Tokens.Value)} Token · 近30日 {model.Samples} 条调用的缓存与输出比例，含已记录速度模式。",$"Credits cover about {NumberDisplay.Compact(model.Tokens.Value)} tokens · based on {model.Samples} calls over 30 days, cache/output mix and recorded speed modes."))).ToArray();
            ModelEstimateBasis.Text=Localization.Pick("周额度已耗尽 · ","Weekly quota exhausted · ")+(credits.Unlimited ? Localization.Pick("不限量积分","Unlimited credits") :
                Localization.Pick($"剩余 {credits.Balance:0.##} 积分",$"{credits.Balance:0.##} credits remaining"))+
                (credits.ActiveDaysRemaining is {} days ? Localization.Pick($" · 按近 {credits.SampleDays} 个活跃日强度，约可维持 {days:0.#} 个使用日",$" · about {days:0.#} active usage days at the pace of the last {credits.SampleDays} active days") :
                    Localization.Pick(" · 近期计价记录不足，暂不能估算使用天数"," · insufficient priced history to estimate usage days"));
            return;
        }
        if(!enabled || target is null || target.Window.ResetsAt<=now || QuotaSnapshot.GetFreshness(target.ObservedAt,now) is DataFreshness.Expired or DataFreshness.Unavailable) return;
        ModelRemainingRows.ItemsSource=projections.OrderByDescending(row=>row.Model==_tokenReader.LatestModelSelection?.Model).ThenBy(row=>row.Tokens is null).ThenByDescending(row=>row.Tokens).Select(row=>new ModelRemainingDisplay(DisplayModel(row.Model),
            row.Tokens is { } count ? Localization.Text("ModelRemainingValue",NumberDisplay.Compact(count)) : "—",
            row.Tokens is null ? (ModelReason(row)??Localization.Text(row.Independent ? "ModelIndependentQuota" : "ModelMissingCalibration"))+Localization.Pick("\n近 30 日已记录 ","\nRecorded over 30 days: ")+NumberDisplay.Format(totals.GetValueOrDefault(row.Model))+Localization.Pick(" Token；官方未提供该模型的剩余 Token 数。"," tokens; no official remaining-token balance is provided for this model.") :
                row.Tokens==0 ? Localization.Text("QuotaExhausted") : Localization.Text("ModelRemainingRange",NumberDisplay.Compact(row.Lower!.Value),NumberDisplay.Compact(row.Upper!.Value),row.Samples)+"\n"+(ModelReason(row) is {} reason ? reason+"\n" : ""))).ToArray();
        ModelEstimateBasis.Text = Localization.Text("ModelRemainingBasis",target.Window.RemainingPercent,target.ObservedAt.ToOffset(BeijingUsage.Offset));
        if(projections.Count==0) ModelEstimateBasis.Text += " " + Localization.Text("ModelMissingCalibration");
    }
    private static string? ModelReason(ModelTokenProjection row)
    {
        if(Localization.IsChinese || row.Reason is null)return row.Reason;
        if(row.Reason.StartsWith("标准模式",StringComparison.Ordinal))return $"Standard-mode scenario · {row.Samples} quota intervals. Uses public credit rates, observed quota changes and past cache/output mix. Not an official balance or confidence interval; Fast, long context, other devices and missing records affect estimates.";
        return row.Reason switch
        {
            "未读取到该模型独立额度"=>"This model’s separate quota is unavailable.",
            "该模型的独立使用记录不足，尚不能校准额度变化"=>"Insufficient independent model usage to calibrate quota changes.",
            "仅一个校准区间，参考范围较宽"=>"Only one calibration interval; the reference range is wide.",
            _=>"Model calibration is unavailable."
        };
    }
    private sealed record ModelRemainingDisplay(string Model, string Estimate, string Detail)
    {
        public string Summary => Detail.Split('\n', 2)[0];
    }

    private void ApplyForecastVisual(DailyBudgetState? state,bool enabled)
    {
        ForecastBand.Points=[];ForecastLine.Points=[];ForecastArea.Points=[];
        ForecastExhaustionMarker.Visibility=Visibility.Collapsed;
        ForecastDays.ItemsSource=Array.Empty<ForecastDayDisplay>();
        var output=state?.Output;var panel=state?.Panel;
        ForecastPanel.Visibility=enabled ? Visibility.Visible : Visibility.Collapsed;
        ForecastExplorerView.SetForecast(enabled ? output?.Points??[] : []);
        ForecastVerdict.Text = !enabled ? Localization.Text("PersonalizedAnalysisOffShort") :
            output?.StressExhaustionAt is {} stress && output.Risk is RiskGrade.Watch or RiskGrade.High
                ? Localization.Pick($"高强度使用时，可能在 {stress.ToOffset(BeijingUsage.Offset):MM/dd HH:mm} 用完",
                    $"Heavy usage could exhaust quota on {stress.ToOffset(BeijingUsage.Offset):MMM d, HH:mm}")
                : output?.Risk == RiskGrade.Low && output.CentralLastsUntilReset == true && output.Epoch is {} cycle
                    ? Localization.Pick($"下次重置在 {cycle.Deadline.ToOffset(BeijingUsage.Offset):MM/dd HH:mm}",
                        $"Next reset on {cycle.Deadline.ToOffset(BeijingUsage.Offset):MMM d, HH:mm}")
                    : panel?.Risk ?? Localization.Pick("等待预测数据","Waiting for forecast data");
        ForecastVerdict.ToolTip=panel?.Risk;
        ForecastVerdict.Foreground=QuotaProgressBrush(output?.Risk is RiskGrade.High or RiskGrade.Exhausted ? 15 : output?.Risk==RiskGrade.Low ? 80 : 40);
        WeeklyExhaustionValue.Text=enabled ? panel?.Exhaustion??"—" : "—";
        WeeklyExhaustionDetail.Text = !enabled ? "" : output?.Basis == "quota-observation" && output.Risk != RiskGrade.Unknown
            ? Localization.Pick("根据历史活跃时段和额度变化估算。", "Based on past activity and observed quota changes.")
            : panel?.Basis ?? Localization.Pick("等待官方额度与调用证据", "Waiting for quota and call evidence");
        WeeklyExhaustionDetail.ToolTip=output is null ? null : string.Join("\n",new[] {panel?.Basis}.Concat(output.Notes));
        ForecastBalanceText.Text=panel?.Balance??"";
        ForecastDeadlineText.Text=output?.Epoch is {} epoch ? Localization.Text("ForecastResetLabel",epoch.Deadline.ToOffset(BeijingUsage.Offset)) : "";
        if(output is null)return;
        ForecastDays.ItemsSource=output.Points.GroupBy(p=>BeijingUsage.Date(p.At)).Select(day=>new ForecastDayDisplay(
            day.Key.ToString("MM-dd",System.Globalization.CultureInfo.InvariantCulture),
            day.Last().Remaining.Center is {} balance ? $"{balance:0.#}%" : "—")).ToArray();
    }

    private sealed record ForecastDayDisplay(string Date,string Remaining);

    private void Window_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e) => SmoothWheelScroller.Handle(e);

    private static TokenUsageReport ApplyTaskNames(
        TokenUsageReport report,
        Dictionary<string, string> threadNames)
    {
        var displayNames = new Dictionary<string,string>(StringComparer.Ordinal);
        // The first visible row is the latest one. No session summaries are needed for names.
        foreach(var row in report.Rows)
        {
            if (displayNames.ContainsKey(row.SessionId)) continue;
            displayNames[row.SessionId]=threadNames.TryGetValue(row.SessionId,out var name) && !string.IsNullOrWhiteSpace(name)
                ? name : Localization.Text("UntitledTask",row.Timestamp.ToOffset(BeijingUsage.Offset));
        }
        return report.WithDisplayNames(displayNames);
    }

    private void ToggleContext_Click(object sender,RoutedEventArgs e)
    {
        ContextDetails.Visibility=ContextDetails.Visibility==Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ContextToggle.Content=ContextDetails.Visibility==Visibility.Visible ? "收起上下文与推理档位" : "查看上下文与推理档位";
    }

    private void ApplyTaskContext(TaskUsageDisplayRow task)
    {
        var summary=TaskContextUsage.Calculate(task.Rows??[],task.Id);
        var members=task.Id.Length==0 ? _usageIndex.Tasks.Where(member=>member.ProjectKey==task.ProjectKey).Select(member=>(Id:member.Thread.Id,Name:member.Thread.Name)).ToArray() : [];
        var contexts=members.Select(member=>(member.Name,State:_tokenReader.ContextStates.GetValueOrDefault(member.Id))).ToArray();
        ProjectContextRows.ItemsSource=contexts.Select(item=>new {
            Name=item.Name,
            Detail=item.State is null ? Localization.Pick("该任务尚无窗口读数","No context-window reading for this task") :
                Localization.Pick($"占用 {(item.State.UsedTokens is { } u ? $"{u/1000d:0.0}K" : "压缩后待读取")} / {(item.State.WindowTokens is { } w ? $"{w/1000d:0.0}K" : "容量未记录")} · {item.State.Model}",
                    $"Used {(item.State.UsedTokens is { } n ? $"{n/1000d:0.0}K" : "waiting after compaction")} / {(item.State.WindowTokens is { } cap ? $"{cap/1000d:0.0}K" : "capacity unknown")} · {item.State.Model}")
        }).ToArray();
        var context=task.Id.Length==0 ? contexts.Where(item=>item.State is not null).Select(item=>item.State!).MaxBy(state=>state.ObservedAt) : _tokenReader.ContextStates.GetValueOrDefault(task.Id);
        string Size(long? value)=>value is { } n ? (n/1000d).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+"K" : Localization.Pick("未记录","Not recorded");
        var policy=context is null ? null : CodexContextPolicy.Read(context);
        AccumulatedContextValue.Text=Size(context?.UsedTokens);
        LatestContextValue.Text=Size(context?.WindowTokens);
        ContextWindowValue.Text=Size(policy?.ApplicableLimit);
        TaskContextSummary.Text=task.Id.Length==0 ? "—" : Size(context?.UsedTokens);
        TaskContextCapacity.Text=task.Id.Length==0 ? "查看具体对话" : context?.WindowTokens is {} capacity ? "窗口 "+Size(capacity) : "窗口读数未记录";
        var percent=context?.UsedTokens is { } used && context.WindowTokens is >0 ? used*100d/context.WindowTokens.Value : (double?)null;
        ContextOccupancyBar.Value=Math.Clamp(percent??0,0,100);ContextOccupancyBar.Visibility=percent is null ? Visibility.Collapsed : Visibility.Visible;
        ContextStateDetail.Text=context is null ? (task.Id.Length==0 ? Localization.Pick("项目没有单一上下文窗口，请选择一个任务。","A project has multiple context windows; select a task.") : Localization.Pick("暂无这个任务的窗口读数。","No context-window reading for this task."))
            : context.UsedTokens is null ? Localization.Pick("已记录压缩事件，等待压缩后的新窗口读数。","Compaction recorded; waiting for the new context reading.")
            : Localization.Pick($"最近窗口占用约 {percent:F1}% · 读数 {context.ObservedAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm:ss} · 已记录 {context.CompactionCount} 次压缩",$"Latest window occupancy approximately {percent:F1}% · {context.ObservedAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm:ss} · {context.CompactionCount} compactions recorded");
        if(task.Id.Length==0)ContextStateDetail.Text=Localization.Pick($"项目包含 {members.Length} 个任务；上方为最近活跃窗口，下方逐任务列出，各任务上下文独立，不相加。",$"{members.Length} tasks; summary shows the most recently active window. Context windows are independent; see each task below.");
        if(policy?.ConfiguredLimit is { } configured && policy.ApplicableLimit is null)
            ContextStateDetail.Text+=Localization.Pick($"。本机当前配置阈值 {Size(configured)}，与此会话记录不匹配，未套用。",$" Current config threshold {Size(configured)} does not match this session and was not applied.");
        if(policy?.ApplicableLimit is { } threshold && policy.Scope=="total" && context?.UsedTokens is { } tokens)
            ContextStateDetail.Text+=Localization.Pick($"。距配置压缩阈值 {Size(Math.Max(0,threshold-tokens))}。",$" {Size(Math.Max(0,threshold-tokens))} until the configured compaction threshold.");
        if(policy?.Scope=="body_after_prefix")ContextStateDetail.Text+=Localization.Pick(" 阈值按压缩前缀以外的新增上下文计算，不能与总占用直接比较。"," The threshold counts growth after the compacted prefix and cannot be compared directly with total occupancy.");
        if(context?.LastCompactedAt is { } compactedAt)ContextStateDetail.Text+=Localization.Pick($" 最近压缩 {compactedAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}。",$" Last compacted {compactedAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}.");
        ReasoningUsageRows.ItemsSource=summary.Efforts.Select(row=>new {
            Label=row.Model+" · "+(row.Effort is "" or "unknown" ? Localization.Pick("档位未记录","Effort not recorded") : row.Effort),
            Tokens=NumberDisplay.Format(row.Tokens)+" Token",Percent=row.TokenShare,
            Share=Localization.Pick($"{row.Calls} 次调用 · 本模型 Token 占比 {row.TokenShare:F1}% · 调用占比 {row.CallShare:F1}%",$"{row.Calls} calls · {row.TokenShare:F1}% of model tokens · {row.CallShare:F1}% of calls")
        }).ToArray();
    }

    private void ToggleCallHistory_Click(object sender,RoutedEventArgs e)
    {
        var open=CallHistoryDetails.Visibility!=Visibility.Visible;
        CallHistoryDetails.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
        CallHistoryToggle.Content=Localization.Pick(open ? "收起调用详情" : "查看调用详情",open ? "Hide call details" : "View call details");
        if(open)RenderCallHistory();
    }
    private void TurnPrevious_Click(object sender,RoutedEventArgs e){if(_turnPage>0){_turnPage--;RenderTurns();}}
    private void TurnNext_Click(object sender,RoutedEventArgs e){_turnPage++;RenderTurns();}
    private void RenderCallHistory()
    {
        TaskHistoryChart.SetScopedReport(new(_selectedDetailTask?.Rows??[]),_taskQuota);
        RenderSelectedSpeeds();
        RenderTurns();
    }
    private void RenderSelectedSpeeds()
    {
        var ids=(_selectedDetailTask?.Rows??[]).Select(row=>row.SessionId).ToHashSet(StringComparer.Ordinal);
        var speeds=_outputSpeeds.Where(speed=>ids.Contains(speed.SessionId)).ToArray();TaskSpeedHistory.SetTurns(speeds);
        var seconds=speeds.Sum(speed=>speed.Seconds);TaskAverageSpeed.Text=seconds>0 ? $"{speeds.Sum(speed=>speed.OutputTokens)/seconds:0.0} /s" : "—";
    }
    private int _turnRequest;
    private async void RenderTurns()
    {
        const int pageSize=30;
        var request=++_turnRequest;
        var task=_selectedDetailTask;
        var report=_tokenUsage;
        var quota=_taskQuota;
        var lookup=_speedsByTurn;
        var requestedPage=_turnPage;
        // A large project can contain thousands of calls in one turn. Keep
        // grouping, pricing and row formatting off the dispatcher.
        var result=await Task.Run(()=>
        {
            var turns=TaskCallHistory.Turns(task?.Rows??[],report.LabelFor);
            var page=Math.Clamp(requestedPage,0,Math.Max(0,(turns.Count-1)/pageSize));
            var items=turns.Skip(page*pageSize).Take(pageSize).Select((turn,index)=>
            {
                var speed=TurnSpeedText(turn,lookup);
                var total=turn.Total;
                var cost=CostDisplay.FromRows(turn.Rows,currency:"CNY");
                return new
                {
                    Title=$"{turn.At.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm:ss} · "+Localization.Pick($"第 {turns.Count-page*pageSize-index} 轮",$"Turn {turns.Count-page*pageSize-index}")+(task?.Id=="" ? " · "+turn.TaskLabel : ""),
                    Total=NumberDisplay.Format(total.TotalTokens)+" Token",
                    At=turn.At.ToOffset(BeijingUsage.Offset).ToString("MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture),
                    TurnLabel=Localization.Pick($"第 {turns.Count-page*pageSize-index} 轮",$"Turn {turns.Count-page*pageSize-index}"),
                    ModelEffort=string.Join(" / ",turn.Rows.Select(row=>row.Model+" · "+(row.Effort is "" or "unknown" ? Localization.Pick("档位未记录","Effort not recorded") : row.Effort)).Distinct()),
                    Input=NumberDisplay.Compact(total.InputTokens),Cached=NumberDisplay.Compact(total.CachedInputTokens),Output=NumberDisplay.Compact(total.OutputTokens),TokenCount=NumberDisplay.Compact(total.TotalTokens),
                    Models=string.Join("\n",turn.Rows.GroupBy(row=>(row.Model,row.Effort)).Select(group=>group.Key.Model+" · "+
                        (group.Key.Effort is "" or "unknown" ? Localization.Pick("档位未记录","Effort not recorded") : group.Key.Effort)+" · "+NumberDisplay.Format(group.Sum(row=>row.Usage.TotalTokens))+" Token · "+CostDisplay.FromRows(group,currency:"CNY"))),
                    Detail=Localization.Pick($"输入 {NumberDisplay.Format(total.InputTokens)} · 缓存命中 {NumberDisplay.Format(total.CachedInputTokens)} · 输出 {NumberDisplay.Format(total.OutputTokens)} · {turn.Rows.Count} 次响应",
                        $"Input {NumberDisplay.Format(total.InputTokens)} · cache hits {NumberDisplay.Format(total.CachedInputTokens)} · output {NumberDisplay.Format(total.OutputTokens)} · {turn.Rows.Count} responses"),
                    Quota=TaskQuotaText(turn.Rows,quota),Speed=speed,
                    Cost=Localization.Pick("合计 ","Total ")+cost,
                    CompactCost=cost,CompactSpeed=speed.Contains("未记录",StringComparison.Ordinal) || speed.Contains("not recorded",StringComparison.OrdinalIgnoreCase) ? "—" : speed.Replace("平均输出 ","").Replace("平均输出：","").Replace("Average output ","")
                };
            }).ToArray();
            return (page,count:turns.Count,items);
        });
        if(_disposed || _suspended || request!=_turnRequest || !ReferenceEquals(task,_selectedDetailTask))return;
        _turnPage=result.page;
        TurnPrevious.IsEnabled=_turnPage>0;
        TurnNext.IsEnabled=(_turnPage+1)*pageSize<result.count;
        TurnPageLabel.Text=Localization.Pick($"逐轮明细 · {result.count} 轮 · 第 {_turnPage+1} 页",$"Turn details · {result.count} turns · page {_turnPage+1}");
        TurnUsageRows.ItemsSource=result.items;
    }

    private void ShowSelectedTask(TaskUsageDisplayRow? task)
    {
        var detailKey = task is null ? null : string.IsNullOrEmpty(task.Id) ? "scope:" + task.ProjectKey : "task:" + task.Id;
        if (_detailKey != detailKey)
        {
            _turnRequest++;
            TurnUsageRows.ItemsSource=null;
            TurnPageLabel.Text="";
            TurnPrevious.IsEnabled=TurnNext.IsEnabled=false;
            TaskDetailScroll.ScrollToTop();_turnPage=0;CallHistoryDetails.Visibility=Visibility.Visible;ContextDetails.Visibility=Visibility.Collapsed;ContextToggle.Content="查看上下文与推理档位";
            CallHistoryToggle.Content=Localization.Pick("查看调用详情","View call details");
        }
        _detailKey = detailKey;
        _selectedDetailTask=task;
        if (task is null)
        {
            TaskBreadcrumb.Text="";
            SelectedTaskTitle.Text = Localization.Text("SelectTaskPrompt");
            SelectedTaskMeta.Text = string.Empty;
            SelectedTaskTotal.Text = string.Empty;
            SelectedTaskCost.Text = string.Empty;
            SelectedTaskCost.ToolTip = null;
            TaskQuotaLine.Visibility = Visibility.Collapsed;
            SelectedTaskQuota.Text=SelectedQuotaCoverage.Text=SelectedModelCheck.Text="";
            AccumulatedContextValue.Text=LatestContextValue.Text=ContextWindowValue.Text="—";ReasoningUsageRows.ItemsSource=null;ContextDetails.Visibility=Visibility.Collapsed;ContextOccupancyBar.Visibility=Visibility.Collapsed;ContextStateDetail.Text="";
            TaskInputValue.Text = "—";
            TaskCachedValue.Text = "—";
            TaskOutputValue.Text = "—";
            TaskReasoningValue.Text = "—";
            TaskCacheRateValue.Text = "—";TaskContextSummary.Text="—";TaskContextCapacity.Text="";
            TaskCallsValue.Text = "—";
            SelectedTaskModelCount.Text = string.Empty;
            ModelUsageChart.ItemsSource = Array.Empty<ModelUsageDisplayRow>();
            return;
        }

        SelectedTaskTitle.Text = task.Name;
        SelectedTaskMeta.Text = Localization.Text("TaskMeta", NumberDisplay.Format(task.CallCount), task.LastActiveText)+
            (task.InheritedCount>0 ? Localization.Pick($" · 含 {task.InheritedCount} 条继承响应，项目汇总不重复计入",$" · Includes {task.InheritedCount} inherited responses; not counted twice in project totals") : "");
        TaskBreadcrumb.Text=(_usageIndex.Projects.FirstOrDefault(project=>project.Key==task.ProjectKey)?.Name ?? Localization.Pick("任务","Tasks"))+"  ›  "+Localization.Pick("任务详情","Task details");
        SelectedTaskTotal.Text = NumberDisplay.Compact(task.TotalTokens);SelectedTaskTotal.ToolTip=task.TotalText+" Token";
        TaskQuotaLine.Visibility = Visibility.Visible;
        SelectedTaskCost.Text = Localization.Text("DeskApiLabel") + " " + CostDisplay.FromRows(task.Rows??[]);
        SelectedTaskCost.ToolTip = CostDisplay.Basis;
        ShowTaskQuota(task);
        var rows=task.Rows??[];var checkedCount=rows.Count(row=>row.RequestedModel is not null && row.ReturnedModel is not null);
        var mismatches=rows.Count(ModelVerification.IsMismatch);
        SelectedModelCheck.Text=Localization.Pick($"返回模型核验 {checkedCount}/{rows.Count} · "+(mismatches>0 ? $"{mismatches} 条标识不一致" : "未发现已核验标识不一致"),$"Returned-model checks {checkedCount}/{rows.Count} · "+(mismatches>0 ? $"{mismatches} ID mismatches" : "No mismatch among verified IDs"));
        if(checkedCount==0)SelectedModelCheck.Text=Localization.Pick("模型核验：官方返回模型未记录","Model check: returned model not recorded");
        SelectedTaskQuota.ToolTip = SelectedQuotaCoverage.ToolTip;
        ApplyTaskContext(task);SelectedTaskTitle.ToolTip=SelectedTaskMeta.Text + "\n" + SelectedModelCheck.Text;
        CallHistoryDetails.Visibility=Visibility.Visible;RenderCallHistory();SetTaskGraph(_taskGraphMode);
        TaskInputValue.Text = NumberDisplay.Format(task.Total.InputTokens);
        TaskCachedValue.Text = NumberDisplay.Format(task.Total.CachedInputTokens);
        TaskOutputValue.Text = NumberDisplay.Format(task.Total.OutputTokens);
        TaskReasoningValue.Text = NumberDisplay.Format(task.Total.ReasoningOutputTokens);
        TaskCacheRateValue.Text = task.Total.InputTokens == 0
            ? "0.0%"
            : $"{task.Total.CachedInputTokens * 100d / task.Total.InputTokens:F1}%";
        TaskCallsValue.Text = NumberDisplay.Format(task.CallCount);
        DisplayTaskModels(task);
    }

    private void ShowTaskQuota(TaskUsageDisplayRow task)
    {
        var coverage=_taskQuota.ForRows(task.Rows??[]);
        var current=_cycleQuota.ForRows(task.Rows??[]);
        SelectedTaskQuota.Text=coverage.TotalTokens==0 ? Localization.Pick("暂无用量记录","No usage recorded")
            : current.Points is {} points && _taskQuotaWeekly?.ResetsAt>DateTimeOffset.UtcNow
                ? Localization.Pick($"本周期约占周额度 {PointValue(points)}",$"This cycle ~{PointValue(points)} of weekly quota")
                : Localization.Pick("本周期暂无匹配额度","No matching usage this cycle");
        if(coverage.Points is {} total && coverage.TotalTokens>0)
            SelectedTaskQuota.Text+=Localization.Pick($" · 累计约 {total:0.##} 个百分点",$" · ~{total:0.##} points across cycles");
        SelectedQuotaCoverage.Text=coverage.TotalTokens==0 ? "" :
            Localization.Pick($"累计匹配 {coverage.Coverage:0.#}% 的 Token",$"{coverage.Coverage:0.#}% of total tokens matched");
        SelectedQuotaCoverage.ToolTip=Localization.Pick("按官方 credit 费率、缓存与速度模式权重分配观测下降；不是官方逐任务扣费。未覆盖记录、跨设备消耗和额度取整会影响归属，未匹配不等于零。","Observed official decreases are allocated by official credit rates, cache mix and speed-mode weights. This is not official per-task billing; missing records, other devices and rounded quota readings affect attribution. Unmatched does not mean zero.");
    }

    private void DisplayTaskModels(TaskUsageDisplayRow task)
    {
        var rows = (task.Rows ?? []).ToLookup(row => ModelIdentity.Normalize(row.Model), StringComparer.Ordinal);
        var visible = task.Models.Where(model => ModelIdentity.IsUserFacing(model.Model)).ToArray();
        SelectedTaskModelCount.Text = Localization.Text("ModelCount", visible.Length);
        ModelUsageChart.ItemsSource = visible.Select(model =>
        {
            var summary = _taskQuota.ForRows(rows[ModelIdentity.Normalize(model.Model)]);
            return ModelUsageDisplayRow.From(model, task.TotalTokens, summary);
        }).ToArray();
    }

    private static string FormatWindowLabel(int minutes) => minutes switch
    {
        300 => Localization.Text("WindowFiveHours"),
        10080 => Localization.Text("WindowWeekly"),
        _ when minutes % 1440 == 0 => Localization.Text("WindowDays", minutes / 1440),
        _ when minutes % 60 == 0 => Localization.Text("WindowHours", minutes / 60),
        _ => Localization.Text("WindowMinutes", minutes),
    };

    private static string FormatReset(DateTimeOffset resetAt)
    {
        var remaining = resetAt - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero) return Localization.Text("ResetDue");
        return remaining.TotalDays >= 1
            ? Localization.Text("ResetAfterDaysHours", (int)remaining.TotalDays, remaining.Hours)
            : Localization.Text("ResetAfterHoursMinutes", Math.Max(0, (int)remaining.TotalHours), remaining.Minutes);
    }

    private static MediaSolidColorBrush QuotaProgressBrush(int remainingPercent)
    {
        MediaSolidColorBrush brush = remainingPercent>30 ? new(MediaColor.FromRgb(81,108,193)) : new(
        remainingPercent <= 10
            ? MediaColor.FromRgb(199, 62, 58)
            : remainingPercent <= 30
                ? MediaColor.FromRgb(185, 110, 0)
                : remainingPercent <= 60
                ? MediaColor.FromRgb(23, 107, 135)
                    : MediaColor.FromRgb(17, 122, 101));
        brush.Freeze();
        return brush;
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) { if (System.Windows.Application.Current is App app) app.ShowSettings(this); }

    private async void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Localization.Text("ExportCsvTitle"), FileName = $"codex-token-usage-{DateTime.Now:yyyyMMdd}.csv", DefaultExt = ".csv", Filter = Localization.Text("CsvFilter"),
        };
        if (dialog.ShowDialog(this) != true) return;
        await TokenUsageCsvExporter.ExportNamedAsync(dialog.FileName, _tokenUsage.Rows, label:_tokenUsage.LabelFor);
        System.Windows.MessageBox.Show(this, Localization.Text("ExportCsvComplete"), Localization.Text("ExportCompleteTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    internal void RefreshPricing()
    {
        if(_disposed || _suspended || _rawTokenUsage is null || SettingsTab.IsSelected)return;
        _=CumulativeValue.RefreshAsync(_rawTokenUsage,_tokenUsageVisibility.ReadCutoff());
        if(_selectedDetailTask is not null)
            SelectedTaskCost.Text=Localization.Text("DeskApiLabel")+" "+CostDisplay.FromRows(_selectedDetailTask.Rows??[]);
    }
    public void ApplyLanguage()
    {
        ForecastExplorerView.ApplyLanguage();
        CumulativeValue.RefreshDisplay();
        UsageHistory.Relocalize();
        FluentIcons.Set(WindowMinimize,"minimize",Localization.Pick("最小化详情窗口","Minimize details"));
        FluentIcons.Set(WindowMaximize,WindowState==WindowState.Maximized?"restore":"maximize",Localization.Pick("最大化或还原详情窗口","Maximize or restore details"));
        FluentIcons.Set(WindowClose,"close",Localization.Pick("关闭详情窗口","Close details"));
        RefreshLockButton();
        FluentIcons.Set(DashboardRefresh,"refresh",Localization.Pick("刷新数据","Refresh data"));
        foreach(var action in new[]{WindowMinimize,WindowMaximize,WindowClose,DashboardRefresh}){FluentIcons.StyleCompactAction(action);action.Width=28;action.Height=26;action.Margin=new Thickness(2,0,0,0);action.Background=System.Windows.Media.Brushes.Transparent;if(action.Content is UIElement glyph){action.Content=null;action.Content=new System.Windows.Controls.Viewbox{Width=14,Height=14,Child=glyph,IsHitTestVisible=false};}}
        if(_suspended || _rawTokenUsage is null)return;
        ApplyTokenUsage(_tokenUsage, _threads);
        EnsureTaskView();
        UpdateTodaySummary(BeijingUsage.Date(DateTimeOffset.UtcNow));
        if (_currentSnapshot is { } snapshot)
        {
            ApplyQuotaBuckets(snapshot);
            _=ApplyQuotaUsageInsight(snapshot, _tokenUsageVisibility.ReadCutoff(), System.Windows.Application.Current is not App app || app.Settings.EnablePersonalizedAnalysis);
            var preferred=QuotaDisplayPolicy.Select(snapshot,"auto",DateTimeOffset.UtcNow);
            StatusText.Text=snapshot.RefreshFailed ? Localization.Pick("刷新失败 · 保留上次官方额度，请稍后刷新","Refresh failed · showing previous official quota") : preferred is null ? Localization.Text("NoTrustedQuota") : Localization.Pick($"已同步 · {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):HH:mm}",$"Synced · {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):HH:mm}");
        }
    }

    private void Window_Closed(object? sender, EventArgs e) { _embeddedSettings?.Close();_insightRevision++; Dispose(); }
    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;_insightRevision++;_lifetime.Cancel();
        _idleRelease.Stop();_idleRelease.Tick-=ReleaseWhenHidden;
        _liveTimer.Stop();_liveTimer.Tick-=LiveTimer_Tick;FinishDisposal();GC.SuppressFinalize(this);
    }
    private void FinishDisposal()
    {
        if(_loading || _resourcesReleased)return;
        _resourcesReleased=true;_history.Dispose();_lifetime.Dispose();
        if(System.Windows.Application.Current is App {IsShuttingDown:false})ReleaseHistory();
    }

    private sealed record QuotaDisplayItem(string BucketName, string WindowLabel, int RemainingPercent, string RemainingText, string ResetText, MediaBrush ProgressBrush)
    {
        public string ResetAtText {get;init;}="";
        public string RemainingNumber=>RemainingPercent.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public bool IsMain { get; init; }
        public bool IsWeek { get; init; }
        public string PreviewLabel => (IsMain ? "" : BucketName+" · ") + (IsWeek ? Localization.Pick("本周剩余","Weekly remaining") : WindowLabel+Localization.Pick("剩余"," remaining"));
        public string BalanceCaption=>Localization.Pick($"已用 {100-RemainingPercent}% · ",$"Used {100-RemainingPercent}% · ")+ResetText;
    }

    private sealed record TaskUsageDisplayRow(
        string Id,
        string Name,
        long TotalTokens,
        string TotalText,
        DateTimeOffset? LastActive,
        string LastActiveText,
        int CallCount,
        TokenUsageCounters Total,
        IReadOnlyList<TokenUsageModelSummary> Models,
        string ProjectKey,IReadOnlyList<TokenUsageRow>? Rows=null,int InheritedCount=0);

    // A TreeView container may survive a refresh. Never let its DataContext own
    // the project's full history. Resolve the current data only when selected.
    private sealed record UsageSidebarNode(string Key, string Name, string TotalText,
        string? TaskId=null, string? ProjectKey=null, DateTimeOffset? LastActive=null,
        string LastActiveText="", long TotalTokens=0,
        IReadOnlyList<UsageSidebarNode>? Children = null, bool IsSection = false,PinnedChatGptConversation? Conversation=null)
    {
        public IReadOnlyList<UsageSidebarNode> Items => Children ?? [];
        public bool IsExpanded { get; set; }
        public bool IsSelected { get; set; }
        public bool IsProject => ProjectKey is not null;
        public string CompactTotal=>IsProject || TaskId is not null ? NumberDisplay.Compact(TotalTokens) : TotalText;
        public string PreviewMeta=>TaskId is not null ? LastActiveText+" · "+NumberDisplay.Compact(TotalTokens)+" Token" : Conversation is not null ? "ChatGPT" : "";
        public string AccessibleName => Conversation is not null ? Name+" · ChatGPT" : TotalText.Length == 0 ? Name : $"{Name} · {TotalText} Token";
    }

    private sealed record ModelUsageDisplayRow(
        string Model,
        string Efforts,
        double Percent,
        string PercentText,
        string TokenText,
        MediaBrush BarBrush,
        string Quota,
        string Coverage)
    {
        public static ModelUsageDisplayRow From(TokenUsageModelSummary model, long taskTotal, QuotaAttributionSummary summary)
        {
            var percent = taskTotal <= 0 ? 0 : model.Total.TotalTokens * 100d / taskTotal;
            return new(
                DisplayModel(model.Model),
                model.Efforts,
                percent,
                $"{percent:F1}%",
                NumberDisplay.Format(model.Total.TotalTokens),
                UsageHistoryControl.ModelBrush(model.Model),
                summary.Points is {} value && summary.TotalTokens > 0 ? Localization.Pick($"周额度 ≈ {PointValue(value)}", $"Quota ~{PointValue(value)}") : Localization.Pick("额度待匹配", "Quota pending"),
                Localization.Pick($"已匹配 {summary.Coverage:0.#}% 的 Token", $"{summary.Coverage:0.#}% of tokens matched"));
        }
    }
}




