using System.Configuration;
using System.Data;
using System.Windows;
using System.Drawing;
using Forms = System.Windows.Forms;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application, IDisposable
{
    internal sealed record TaskPreview(string Key,string Title,long Start,long Tokens,double? Hit,double? Rate);
    internal sealed record WidgetSnapshot(System.Text.Json.JsonElement Observation,int Count,TaskPreview[] Tasks,
        string Mode,string Anchor,bool Fresh,bool Hidden,bool Muted,bool Low,long Since,System.Text.Json.JsonElement Preview);
    internal QuotaSnapshot? PanelPreview {get;private set;}
    internal WidgetSnapshot? StartupWidget {get;private set;}
    private bool _returnToWidget;
    private bool _openingFromWidget;
    private string? _residentCenter;
    private System.IO.StreamWriter? _residentOutput;
    private string? _lastResidentState;
    private bool _monitorReady;
    private int _idleTicks;
    private Forms.NotifyIcon? _trayIcon;
    private TrayPanelWindow? _trayPanel;
    private MiniQuotaWindow? _miniWindow;
    private HiddenWidgetHandle? _hiddenHandle;
    private bool _transitioning;
    private int _panelTransitionVersion;
    private bool _panelRequested;
    private Icon? _quotaIcon;
    private readonly System.Windows.Threading.DispatcherTimer _trayTimer=new() {Interval=TimeSpan.FromSeconds(1)};
    private DashboardWindow? _dashboardWindow;
    private DashboardWindow.InitialRead? _initialRead;
    private SettingsWindow? _settingsWindow;
    private string? _trayDrawingKey;
    private string? _floatingLanguage;
    private Mutex? _singleInstanceMutex;
    private Icon? _applicationIcon;
    private System.Windows.Controls.ContextMenu? _trayMenu;

    public GuardianSettingsStore SettingsStore { get; } = new();
    public DailyBudgetService DailyBudget {get;}=new();
    public AutoPauseService AutoPause {get;}=new();
    public TaskShutdownService TaskShutdown {get;}=new();
    private readonly SemaphoreSlim _settingsUpdate=new(1,1);
    public async Task ApplyAutoPauseRulesAsync(AutoPauseRules rules)
    {
        await _settingsUpdate.WaitAsync();
        try
        {
            var updated=Settings with {AutoPause=rules};
            await SettingsStore.SaveAsync(updated);Settings=updated;
            AutoPause.Configure(rules.Enabled);UpdateTray();
        }
        finally{_settingsUpdate.Release();}
    }
    public async Task MarkAutoPauseScheduleAsync(DateTimeOffset? at)
    {
        await _settingsUpdate.WaitAsync();
        try
        {
            var updated=Settings with {AutoPauseCompletedSchedule=at};
            await SettingsStore.SaveAsync(updated);Settings=updated;
        }
        finally{_settingsUpdate.Release();}
    }
    public async Task<GuardianSettings> SaveSettingsAsync(GuardianSettings settings)
    {
        await _settingsUpdate.WaitAsync();
        try
        {
            // Monitoring is applied by its explicit arming flow; an older settings window cannot re-enable it.
            var updated=settings with {AutoPause=Settings.AutoPause,AutoPauseCompletedSchedule=Settings.AutoPauseCompletedSchedule,
                DashboardPinned=Settings.DashboardPinned,QuickPanelPinned=Settings.QuickPanelPinned,UsagePlans=Settings.UsagePlans};
            await SettingsStore.SaveAsync(updated);Settings=updated;return updated;
        }
        finally{_settingsUpdate.Release();}
    }
    public GuardianSettings Settings { get; private set; } = new();

    public bool ReceiptBatchMuted=>_miniWindow?.ReceiptBatchMuted==true;
    public void SetReceiptBatchMuted(bool muted)=>_miniWindow?.SetReceiptBatchMuted(muted);
    public bool IsShuttingDown { get; private set; }
    public bool IsMainWindowHiddenByUser { get; private set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var mode=Environment.GetEnvironmentVariable("QT_PANEL");
        _returnToWidget=e.Args.Contains("--ui-host") && mode is not null;
        var commands=_returnToWidget ? new System.IO.StreamReader(Console.OpenStandardInput(),System.Text.Encoding.UTF8) : null;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var launch=commands is null ? null : Task.Run(commands.ReadLine);
        var prices=Task.Run(ModelPriceSync.Load);
        Settings = SettingsStore.Load();
        Localization.Apply(Settings.LanguageCode);
        _floatingLanguage=Localization.LanguageCode;
        if(commands is not null)
        {
            // Build only the hidden shell during a hover. The resident passes
            // its monitoring start before launch, and live data on release.
            if(!launch!.IsCompleted)
            {
                var monitor=new MainWindow();
                MainWindow=monitor;
                _miniWindow=new MiniQuotaWindow(this,monitor,true);
                if(!launch.IsCompleted)
                {
                    _miniWindow.PrepareAnchor(null);
                    _trayPanel=new TrayPanelWindow(this,monitor);
                    _trayPanel.PrepareLayout();
                }
            }
            try
            {
                if(await launch is {} line)
                    StartupWidget=System.Text.Json.JsonSerializer.Deserialize<WidgetSnapshot>(line);
            }
            catch(Exception ex) when(ex is System.Text.Json.JsonException or System.IO.IOException) { }
            if(StartupWidget is not {} startup)
            {
                commands.Dispose();
                Shutdown(73);
                return;
            }
            mode=startup.Mode;
            Environment.SetEnvironmentVariable("QT_SINCE",startup.Since.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Environment.SetEnvironmentVariable("QT_LOW",startup.Low ? "1":"0");
        }
        _singleInstanceMutex = new Mutex(initiallyOwned: true, "Local\\CodexQuotaDesk.App", out var isFirstInstance);
        if (!isFirstInstance)
        {
            commands?.Dispose();
            Shutdown();
            return;
        }
        var dashboard=mode is "dashboard" or "settings" || e.Args.Contains("--dashboard",StringComparer.OrdinalIgnoreCase);
        if(dashboard && mode!="settings")_initialRead=new();
        var initialQuota=StartupWidget?.Observation.ValueKind==System.Text.Json.JsonValueKind.Object
            ? AutoPause.RestoreObservation(Settings.AutoPause,StartupWidget.Observation.GetRawText()) : null;
        if(!_returnToWidget && Settings.FollowCodex)FollowCodexRegistration.TryApply(true);

        MainWindow ??= new MainWindow();
        var quick=_returnToWidget && mode=="quick";
        if(quick && initialQuota is null && StartupWidget is {} widget)
        {
            var source=widget.Preview.ValueKind==System.Text.Json.JsonValueKind.Object ? widget.Preview : widget.Observation;
            if(source.ValueKind==System.Text.Json.JsonValueKind.Object &&
               AutoPauseService.ParseObservation(source.GetRawText()) is {} preview &&
               preview.Weekly?.ResetsAt>DateTimeOffset.UtcNow &&
               preview.GetTargets().All(t=>t.Window.ResetsAt>DateTimeOffset.UtcNow))
                PanelPreview=preview;
        }
        if(initialQuota is not null)((MainWindow)MainWindow).ViewModel.RestoreDisplay(initialQuota,
            quick && StartupWidget?.Fresh==true);
        _miniWindow??=new MiniQuotaWindow(this,(MainWindow)MainWindow,_returnToWidget);
        _openingFromWidget=_returnToWidget && mode=="quick";
        // A panel host uses the mini window only for receipt ownership and
        // monitor geometry. Rust keeps the same visible widget and hit targets.
        if(_returnToWidget)
        {
            _residentCenter=StartupWidget?.Anchor;
            if(!quick)_miniWindow.PrepareAnchor(_residentCenter);
        }
        else _miniWindow.ShowDocked();
        if(_returnToWidget && StartupWidget?.Muted==true)SetReceiptBatchMuted(true);
        if(_returnToWidget && StartupWidget?.Hidden==true)HideMainWindow();
        if(mode=="settings")_=Dispatcher.BeginInvoke(()=>ShowSettings());
        else if(dashboard)_=Dispatcher.BeginInvoke(ShowDashboard);

        if(commands is not null)
        {
            _residentOutput=new System.IO.StreamWriter(Console.OpenStandardOutput(),new System.Text.UTF8Encoding(false)){AutoFlush=true};
            // A blocking Windows pipe must not compete with log reads or
            // forecasts on the thread pool, especially during a cold start.
            new Thread(()=>ReadResidentCommands(commands))
                {IsBackground=true,Name="QuotaTempo panel commands"}.Start();
            if(mode=="quick")ExpandQuickPanel();
            else PublishResidentState();
        }
        else
        {
            _trayMenu = CreateTrayMenu();

            _applicationIcon = string.IsNullOrWhiteSpace(Environment.ProcessPath)
                ? null
                : Icon.ExtractAssociatedIcon(Environment.ProcessPath);
            _trayIcon = new Forms.NotifyIcon
            {
                Icon = _applicationIcon ?? SystemIcons.Information,
                Text = Localization.Text("TrayTooltip"),
                Visible = true,
            };
            _trayIcon.MouseClick += (_, args) =>
            {
                if(args.Button==Forms.MouseButtons.Left)Dispatcher.BeginInvoke(ToggleMainWindowVisibility);
                else if(args.Button==Forms.MouseButtons.Right)Dispatcher.BeginInvoke(()=>{if(_trayMenu is { } menu){menu.Placement=System.Windows.Controls.Primitives.PlacementMode.MousePoint;menu.IsOpen=true;}});
            };
        }
        // Allow WPF to present the resident snapshot before touching session
        // directories or starting the live reader on a cold launch.
        if(quick)await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
        if(IsShuttingDown)return;
        ((MainWindow)MainWindow).WatchSessions();
        if(quick)((MainWindow)MainWindow).ViewModel.PreloadUsage(Settings.HighResponseTokenThreshold);
        await prices;
        if(IsShuttingDown)return;
        CodexAppServerConnection.Shared.Updated += AppServer_Updated;
        TaskShutdown.CountdownStarted+=()=>TaskShutdownPanel.ShowCountdown(TaskShutdown);
        _trayTimer.Tick+=async (_,_)=>
        {
            if(CostDisplay.RefreshDue)_=RefreshRatesOnScheduleAsync();
            if(ModelPriceSync.Due(((MainWindow)MainWindow).ViewModel.CurrentModel))_=RefreshPricesAsync();
            await ((MainWindow)MainWindow).ViewModel.RefreshLiveUsageAsync(Settings.HighResponseTokenThreshold);
            if(!IsShuttingDown){UpdateTray();if(TaskShutdown.Enabled)await TaskShutdown.CheckAsync(((MainWindow)MainWindow).ViewModel.Conversations.Select(c=>c.Session).ToArray(),DateTimeOffset.UtcNow);}
            if(_returnToWidget && !IsShuttingDown)TryReturnToWidget();
        };_trayTimer.Start();
        _=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,async ()=>
        {
            _=RefreshRatesOnScheduleAsync();
            _=RefreshPricesAsync();
            await ((MainWindow)MainWindow).StartMonitoringAsync();
            _monitorReady=true;
            PanelPreview=null;
            _trayPanel?.RefreshView();
        });
        if(e.Args.Contains("--tray-panel",StringComparer.OrdinalIgnoreCase)) _=Dispatcher.BeginInvoke(ShowMainWindow);
    }

    private void TryReturnToWidget()
    {
        if(!_monitorReady || _dashboardWindow?.IsVisible==true || _settingsWindow is not null ||
           _trayPanel?.IsVisible==true || _panelRequested || _transitioning || _trayMenu?.IsOpen==true ||
           _miniWindow?.HasVisibleReceipt==true || _miniWindow?.IsSnapping==true ||
           TaskShutdown.Enabled || AutoPause.Busy || _settingsUpdate.CurrentCount==0 ||
           MainWindow is not MainWindow monitor || monitor.ViewModel.IsRefreshing ||
           Windows.Cast<Window>().Any(w=>w.IsVisible && w!=_miniWindow && w!=_hiddenHandle))
        { _idleTicks=0;return; }
        if(++_idleTicks<2)return;
        PublishResidentState();
        Environment.SetEnvironmentVariable("QT_EXIT",IsMainWindowHiddenByUser?"74":"73");
        RequestExit();
    }

    private static QuotaHistoryEntry? Observation(QuotaSnapshot? snapshot)=>snapshot is null ? null : new QuotaHistoryEntry(
        snapshot.CapturedAt,snapshot.FiveHour?.RemainingPercent,snapshot.Weekly?.RemainingPercent,
        snapshot.FiveHour?.ResetsAt,snapshot.Weekly?.ResetsAt,snapshot.Source,
        snapshot.FiveHourCapturedAt,snapshot.WeeklyCapturedAt,snapshot.Buckets,snapshot.ResetCreditsAvailable,snapshot.AccountScope)
        {ExtraCredits=snapshot.ExtraCredits,ExtraCreditsObservedAt=snapshot.ExtraCreditsObservedAt};

    private void PublishResidentState(string? ack=null)
    {
        if(StartupWidget is not null && MainWindow is MainWindow current && current.ViewModel.HasLiveUsage)StartupWidget=null;
        if(_openingFromWidget || _residentOutput is null || IsShuttingDown || MainWindow is not MainWindow monitor)return;
        var snapshot=monitor.ViewModel.LatestSnapshot;
        var state=System.Text.Json.JsonSerializer.Serialize(new {
            Expanded=_trayPanel?.IsVisible==true,Refreshing=monitor.ViewModel.IsRefreshing,
            Panel=true,Ack=ack,Hidden=IsMainWindowHiddenByUser,Muted=ReceiptBatchMuted,Low=AutoPause.Low,
            Previous=Observation(AutoPause.Previous),Snapshot=Observation(snapshot),
            Failed=snapshot?.RefreshFailed??_monitorReady,
            Display=new{Settings.TrayQuota,Settings.TrayIconStyle,Settings.LowQuotaThreshold,
                Settings.TrayAppearance,Settings.NumberDisplayMode,Settings.NumberGroupingMode,Settings.ReduceMotion}
        });
        if(ack is null && state==_lastResidentState)return;
        try{_residentOutput.WriteLine(state);_lastResidentState=state;}
        catch(System.IO.IOException){Dispatcher.BeginInvoke(RequestExit);}
    }

    private void ReadResidentCommands(System.IO.StreamReader reader)
    {
        using(reader)
        {
            try
            {
                while(reader.ReadLine() is {} command)
                {
                    if(Dispatcher.HasShutdownStarted)return;
                    Dispatcher.Invoke(()=>
                    {
                        if(IsShuttingDown)return;
                        _idleTicks=0;
                        var action=command.Split(':',2);
                        switch(action[0])
                        {
                            case "quick":
                                if(action.Length==2)_residentCenter=action[1];
                                if(!IsMainWindowHiddenByUser)ExpandQuickPanel();
                                break;
                            case "refresh": _=RefreshFromWidgetAsync();break;
                            case "toggle": ToggleMainWindowVisibility();break;
                            case "dashboard": ShowDashboard();break;
                            case "settings": ShowSettings();break;
                            case "exit": RequestExit();return;
                        }
                        PublishResidentState(action[0]);
                    },System.Windows.Threading.DispatcherPriority.Normal);
                }
            }
            catch(Exception ex) when(ex is System.IO.IOException or OperationCanceledException){ }
        }
        if(!Dispatcher.HasShutdownStarted)_=Dispatcher.BeginInvoke(RequestExit);
    }

    private async Task RefreshFromWidgetAsync()
    {
        if(MainWindow is MainWindow monitor)await monitor.RefreshFromTrayAsync();
        if(!IsShuttingDown)PublishResidentState();
    }

    private void AppServer_Updated()=>Dispatcher.BeginInvoke(async ()=>await ((MainWindow)MainWindow).RefreshFromTrayAsync());

    public void ShowMainWindow()
    {
        if(MainWindow is not MainWindow monitor) return;
        IsMainWindowHiddenByUser=false;
        StopTransition();
        _trayPanel?.Dismiss();
        _hiddenHandle?.Hide();
        if(!_returnToWidget)_miniWindow?.ShowDocked();
        PublishResidentState();
    }
    private void StopTransition()
    {
        _panelTransitionVersion++;
        _panelRequested=false;
        _transitioning=false;
        _openingFromWidget=false;
        if(_miniWindow is not null)WindowTransition.Cancel(_miniWindow);
        if(_trayPanel is not null)WindowTransition.Cancel(_trayPanel);
    }
    public async void ToggleQuickPanel()=>await SetQuickPanelExpandedAsync(_transitioning ? !_panelRequested : _trayPanel?.IsVisible!=true);
    public async void ExpandQuickPanel()=>await SetQuickPanelExpandedAsync(true);
    public async void CollapseQuickPanel()=>await SetQuickPanelExpandedAsync(false);
    private async Task SetQuickPanelExpandedAsync(bool expanded)
    {
        if(expanded && IsMainWindowHiddenByUser)return;
        _panelRequested=expanded;
        _idleTicks=0;
        if(_transitioning)return;
        if(MainWindow is not MainWindow monitor || _miniWindow is null)return;
        _transitioning=true;
        var transitionVersion=_panelTransitionVersion;
        try
        {
            while(_panelRequested!=(_trayPanel?.IsVisible==true))
            {
                if(IsMainWindowHiddenByUser)break;
                if(_panelRequested)
                {
                    _trayPanel ??= new TrayPanelWindow(this,monitor);
                    if(!_returnToWidget)await WindowTransition.AnimateAsync(_miniWindow,false,Settings.ReduceMotion);
                    if(transitionVersion!=_panelTransitionVersion)break;
                    if(IsMainWindowHiddenByUser)break;
                    if(!_panelRequested){if(!_returnToWidget)_miniWindow.ShowDocked();break;}
                    if(_returnToWidget)_miniWindow.PrepareAnchor(_residentCenter);
                    else _miniWindow.Hide();
                    var fromWidget=_openingFromWidget;
                    _trayPanel.ShowBelow(_miniWindow,!fromWidget,_residentCenter);
                    _openingFromWidget=false;
                    PublishResidentState();
                    // The cold handoff already waits for the host. Do not begin
                    // another transparent frame and fade from zero on top of it.
                    if(!fromWidget)await WindowTransition.AnimateAsync(_trayPanel,true,Settings.ReduceMotion);
                    else await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                    if(transitionVersion!=_panelTransitionVersion)break;
                    System.Windows.Input.Mouse.Synchronize();
                    if(_returnToWidget && _dashboardWindow is null)
                        _=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,PrepareDashboard);
                }
                else
                {
                    await WindowTransition.AnimateAsync(_trayPanel!,false,Settings.ReduceMotion);
                    if(transitionVersion!=_panelTransitionVersion)break;
                    if(IsMainWindowHiddenByUser)break;
                    if(!_returnToWidget)_miniWindow.MatchCollapseButton(_trayPanel!.CollapseButtonCenter);
                    _trayPanel!.Dismiss();
                    if(_returnToWidget)PublishResidentState();
                    else
                    {
                        _miniWindow.ShowDocked(true);
                        await WindowTransition.AnimateAsync(_miniWindow,true,Settings.ReduceMotion);
                    }
                    if(transitionVersion!=_panelTransitionVersion)break;
                    System.Windows.Input.Mouse.Synchronize();
                }
            }
        }
        finally{if(transitionVersion==_panelTransitionVersion)_transitioning=false;}
    }
    public void HideMainWindow()
    {
        IsMainWindowHiddenByUser=true;
        StopTransition();
        _trayPanel?.Dismiss();
        _miniWindow?.Hide();
        if(_miniWindow is { } mini)
        {
            mini.HideReceiptWithWidget();
            if(!_returnToWidget)
            {
                _hiddenHandle??=new HiddenWidgetHandle(ShowMainWindow);
                _hiddenHandle.ShowFrom(mini,Settings.ReduceMotion);
            }
        }
        PublishResidentState();
    }
    public void ToggleMainWindowVisibility()
    {
        if(!IsMainWindowHiddenByUser) HideMainWindow();else ShowMainWindow();
    }
    public async Task<bool> SavePinAsync(bool dashboard,bool pinned)
    {
        await _settingsUpdate.WaitAsync();
        try
        {
            var next=dashboard ? Settings with {DashboardPinned=pinned} : Settings with {QuickPanelPinned=pinned};
            await SettingsStore.SaveAsync(next);
            Settings=next;
            return true;
        }
        catch(Exception ex) when(ex is System.IO.IOException or UnauthorizedAccessException)
        {
            System.Windows.MessageBox.Show("无法保存置顶状态，请检查设置文件是否可写。","QuotaTempo",MessageBoxButton.OK,MessageBoxImage.Warning);
            return false;
        }
        finally { _settingsUpdate.Release(); }
    }
    public void UpdateTray()
    {
        _miniWindow?.RefreshView();
        if(_returnToWidget)
        {
            _trayPanel?.RefreshView();
            if(_dashboardWindow?.IsVisible==true && MainWindow is MainWindow main)
                _dashboardWindow.ShowLivePreview(main.ViewModel);
            PublishResidentState();
            return;
        }
        if(_trayIcon is null || MainWindow is not MainWindow monitor) return;
        var snapshot=monitor.ViewModel.LatestSnapshot;var now=DateTimeOffset.UtcNow;
        var selected=snapshot is null ? null : QuotaDisplayPolicy.Select(snapshot,Settings.TrayQuota,now);
        var stale=snapshot is null || snapshot.RefreshFailed || QuotaSnapshot.GetFreshness(snapshot.CapturedAt,now)!=DataFreshness.Fresh;
        var percent=selected?.Window.RemainingPercent;
        var time=selected is null ? null : QuotaPacing.TimeRemaining(selected.Window,now);
        var color=stale ? Color.Gray : percent<=Settings.LowQuotaThreshold ? Color.FromArgb(208,66,66)
            : time is { } remaining && percent<remaining ? Color.FromArgb(209,143,34) : Color.FromArgb(22,150,123);
        var drawingKey=$"{Settings.TrayIconStyle}:{percent}:{(int)(time??0)}:{color.ToArgb()}:{stale}";
        if(drawingKey!=_trayDrawingKey)
        {
        _trayDrawingKey=drawingKey;
        using var bitmap=new Bitmap(32,32);
        using(var graphics=Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var track=new Pen(Color.FromArgb(125,140,150),3);using var fill=new Pen(color,3);
            if(Settings.TrayIconStyle=="Percent")
            {
                using var font=new Font("Segoe UI",percent==100 ? 13 : 16,System.Drawing.FontStyle.Bold,GraphicsUnit.Pixel);
                using var brush=new SolidBrush(color);using var format=new StringFormat {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
                graphics.DrawString(percent?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?",font,brush,new RectangleF(0,0,32,32),format);
            }
            else if(Settings.TrayIconStyle=="Bars")
            {
                graphics.DrawLine(track,4,11,28,11);graphics.DrawLine(track,4,22,28,22);
                graphics.DrawLine(fill,4,11,4+24*(percent??0)/100f,11);
                graphics.DrawLine(fill,4,22,4+24*(float)(time??0)/100f,22);
            }
            else
            {
                graphics.DrawEllipse(track,3,3,26,26);graphics.DrawEllipse(track,10,10,12,12);
                if(percent is >0) graphics.DrawArc(fill,3,3,26,26,-90,percent.Value*3.6f);
                if(time is >0) graphics.DrawArc(fill,10,10,12,12,-90,(float)time.Value*3.6f);
            }
            if(stale) {using var brush=new SolidBrush(Color.DarkOrange);graphics.FillEllipse(brush,23,23,8,8);}
        }
        var handle=bitmap.GetHicon();Icon next;
        try {using var native=Icon.FromHandle(handle);next=(Icon)native.Clone();}
        finally {DestroyIcon(handle);}
        _trayIcon.Icon=next;_quotaIcon?.Dispose();_quotaIcon=next;
        }
        var label=selected is null ? Localization.Pick("QuotaTempo · 暂无额度","QuotaTempo · No quota") : $"{"QuotaTempo"} {selected.Window.RemainingPercent}% · {(selected.Window.WindowMinutes==300 ? Localization.Pick("5小时","5 hours") : selected.Window.WindowMinutes==10080 ? Localization.Pick("周额度","weekly") : selected.BucketName)}";
        var tooltip=label+"\n"+(selected is null ? Localization.Pick("点击查看详情","Click for details") : ResetCountdown.Format(selected.Window.ResetsAt,now,Localization.IsChinese))+ (stale ? Localization.Pick(" · 数据待更新"," · Out of date") : "");
        _trayIcon.Text=tooltip.Length>63 ? tooltip[..63] : tooltip;
        _trayPanel?.RefreshView();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    public void RequestExit()
    {
        IsShuttingDown = true;
        MainWindow?.Close();
        Shutdown();
    }

    public void ShowSettings(Window? requestedOwner = null)
    {
        
        if(_settingsWindow is { } existing)
        {
            ShowDashboardWithSettings(existing);
            return;
        }
        if(MainWindow is not MainWindow widget)return;
        var dialog=new SettingsWindow(SettingsStore,Settings) {WindowStartupLocation=WindowStartupLocation.CenterScreen};
        _settingsWindow=dialog;
        dialog.Closed+=(_,_)=>
        {
            _settingsWindow=null;_dashboardWindow?.EndEmbeddedSettings(dialog);
            if(dialog.SavedSettings is not { } saved)return;
            Settings=saved;GlassAppearance.RefreshAll();Localization.Apply(saved.LanguageCode);widget.ApplySettings(saved);
            RefreshLanguageViews();UpdateTray();
        };
        ShowDashboardWithSettings(dialog);
    }

    public void RefreshLanguageViews()
    {
        if(_floatingLanguage!=Localization.LanguageCode && MainWindow is MainWindow monitor && _miniWindow is {} mini)
        {
            _floatingLanguage=Localization.LanguageCode;
            var showPanel=_trayPanel?.IsVisible==true;var showMini=mini.IsVisible;
            var left=mini.Left;var top=mini.Top;
            _trayPanel?.Dismiss();_trayPanel?.Close();_trayPanel=null;
            mini.Close();_miniWindow=new MiniQuotaWindow(this,monitor,_returnToWidget);
            if(IsMainWindowHiddenByUser)_hiddenHandle?.RefreshAppearance(_miniWindow);
            if(_returnToWidget)_miniWindow.PrepareAnchor(_residentCenter);
            else if(showMini || showPanel){_miniWindow.ShowDocked();_miniWindow.Left=left;_miniWindow.Top=top;}
            if(showPanel)
            {
                _trayPanel=new TrayPanelWindow(this,monitor);
                _trayPanel.ShowBelow(_miniWindow,false,_residentCenter);_miniWindow.Hide();
            }
        }
        _dashboardWindow?.ApplyLanguage();RefreshTrayLocalization();UpdateTray();
        if(_settingsWindow is {IsVisible:true} settings)settings.Activate();
    }
    public void RefreshEquivalentValues(){_dashboardWindow?.ApplyLanguage();if(_trayPanel?.IsVisible==true)_trayPanel.RefreshView(force:true);_settingsWindow?.RefreshRateStatus();}
    private async Task RefreshPricesAsync()
    {
        var revision=ApiEquivalentCost.Revision;
        var refresh=ModelPriceSync.RefreshAsync(((MainWindow)MainWindow).ViewModel.CurrentModel);
        _settingsWindow?.RefreshRateStatus();
        await refresh;
        if(IsShuttingDown)return;
        _settingsWindow?.RefreshRateStatus();
        if(revision!=ApiEquivalentCost.Revision)
        {
            RefreshEquivalentValues();
            _dashboardWindow?.RefreshPricing();
            _miniWindow?.RefreshView();
        }
    }
    private async Task RefreshRatesOnScheduleAsync()
    {
        var changed=await CostDisplay.RefreshDailyAsync();
        if(IsShuttingDown)return;
        if(changed)RefreshEquivalentValues();
        else _settingsWindow?.RefreshRateStatus();
    }
    public async Task SaveUsagePlansAsync(IReadOnlyList<CodexGuardian.Core.PlannedCodexUse> plans)
    {
        await _settingsUpdate.WaitAsync();
        try
        {
            var settings=Settings with {UsagePlans=plans};
            await SettingsStore.SaveAsync(settings);
            Settings=settings;
        }
        finally{_settingsUpdate.Release();}
    }

    // Wait for the quick panel's first animation to finish. No history,
    // account request or live timers until the user actually opens details.
    private void PrepareDashboard()
    {
        if(IsShuttingDown || _trayPanel?.IsVisible!=true || _dashboardWindow is not null)return;
        var window=new DashboardWindow();
        _dashboardWindow=window;
        window.Closed+=(_,_)=>_dashboardWindow=null;
        window.PrepareLayout();
    }

    public void ShowDashboard()=>ShowDashboardWithSettings(null);

    private void ShowDashboardWithSettings(SettingsWindow? initialSettings)
    {
        StopTransition();
        if(!_returnToWidget && _trayPanel?.IsVisible==true)_miniWindow?.MatchCollapseButton(_trayPanel.CollapseButtonCenter);
        _trayPanel?.Dismiss();
        if(!_returnToWidget && !IsMainWindowHiddenByUser)_miniWindow?.ShowDocked();
        PublishResidentState();
        if (_dashboardWindow is null)
        {
            if(initialSettings is null)_initialRead??=new DashboardWindow.InitialRead(refreshQuota:false);
            _dashboardWindow = new DashboardWindow(_initialRead);
            _initialRead=null;
            _dashboardWindow.Closed += (_, _) => _dashboardWindow = null;
        }
        if(initialSettings is not null)_dashboardWindow.ShowEmbeddedSettings(initialSettings);
        else _dashboardWindow.StartInitialRead();
        if (_dashboardWindow.WindowState == WindowState.Minimized) _dashboardWindow.WindowState = WindowState.Normal;
        _dashboardWindow.Show();
        _dashboardWindow.Activate();
    }

    private System.Windows.Controls.ContextMenu CreateTrayMenu()
    {
        var menu=new System.Windows.Controls.ContextMenu{MinWidth=208,SnapsToDevicePixels=true,UseLayoutRounding=true};
        if(_miniWindow is {} owner)GlassAppearance.ApplyMenuTheme(menu,owner);
        void Add(string key,Action action){var item=new System.Windows.Controls.MenuItem{Header=Localization.Text(key),Icon=FluentIcons.Element(key switch {"TrayShow"=>"maximize","TrayTimeline"=>"context","TraySettings"=>"settings",_=>"close"})};item.Click+=(_,_)=>action();menu.Items.Add(item);}
        Add("TrayShow",ToggleMainWindowVisibility);Add("TrayTimeline",ShowDashboard);Add("TraySettings",()=>ShowSettings());
        menu.Items.Add(new System.Windows.Controls.Separator());Add("TrayExit",RequestExit);
        menu.Opened+=(_,_)=>
        {
            ((System.Windows.Controls.MenuItem)menu.Items[0]).Header=Localization.Text(_miniWindow?.IsVisible==true || _trayPanel?.IsVisible==true ? "TrayHide" : "TrayShow");
            if(_miniWindow is { } mini)GlassAppearance.ApplyMenuTheme(menu,mini);
        };
        return menu;
    }

    private void RefreshTrayLocalization()
    {
        var previous = _trayMenu;
        _trayMenu = CreateTrayMenu();
        if (_trayIcon is not null)
        {
            _trayIcon.Text = Localization.Text("TrayTooltip");
        }
        if(previous is not null)previous.IsOpen=false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Dispose();
        base.OnExit(e);
    }

    public void Dispose()
    {
        _residentOutput?.Dispose();_residentOutput=null;
        _initialRead?.Dispose();_initialRead=null;
        _trayTimer.Stop();
        TaskShutdown.Dispose();AutoPause.Dispose();
        DailyBudget.Dispose();
        _settingsUpdate.Dispose();
        CodexAppServerConnection.Shared.Updated-=AppServer_Updated;
        CodexAppServerConnection.Shared.Dispose();
        CodexThreadTitleProvider.CloseIndex();
        _trayPanel?.Close();_trayPanel=null;
        _hiddenHandle?.Close();_hiddenHandle=null;
        _miniWindow?.Close();_miniWindow=null;
        _quotaIcon?.Dispose();_quotaIcon=null;
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        
        _applicationIcon?.Dispose();
        _applicationIcon = null;
        if(_trayMenu is not null)_trayMenu.IsOpen=false;
        _trayMenu = null;
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        GC.SuppressFinalize(this);
    }
}


