using ProgressBar=System.Windows.Controls.ProgressBar;
using Brushes=System.Windows.Media.Brushes;
using Point=System.Windows.Point;
using FontFamily=System.Windows.Media.FontFamily;
using Cursors=System.Windows.Input.Cursors;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using ColorConverter=System.Windows.Media.ColorConverter;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CodexGuardian.Core;
using CodexGuardian.Storage;
using Forms=System.Windows.Forms;
using Button=System.Windows.Controls.Button;
using CheckBox=System.Windows.Controls.CheckBox;
using Color=System.Windows.Media.Color;
using Brush=System.Windows.Media.Brush;

namespace CodexGuardian.App;

public sealed class TrayPanelWindow : Window
{
    private readonly App _app;
    private readonly MainWindow _monitor;
    private readonly StackPanel _sections=new();
    private ResetLeverWindow? _resetWindow;

    public System.Windows.Point CollapseButtonCenter=>_collapseButton.TranslatePoint(new System.Windows.Point(_collapseButton.ActualWidth/2,_collapseButton.ActualHeight/2),this)+new System.Windows.Vector(Left,Top);
    private readonly Button _lockButton;
    private int _lastTaskCount=-1;
    private readonly Dictionary<string,TextBlock> _drops=[];
    private readonly Dictionary<string,TextBlock> _values=[];
    private readonly Dictionary<string,ProgressBar> _bars=[];
    private QuotaObservationControl? _historyView;
    private DailyBudgetControl? _budgetView;
    private string? _budgetModel;
    private ModelSelection? _budgetSelection;
    private DateTimeOffset _budgetReadAt;
    private DateTimeOffset _historyReadAt;
    private string? _layoutKey;
    private bool? _dark;
    private TextBlock? _todayTokens;
    private TextBlock? _todayCost;
    private TextBlock? _extraBalance;
    private TextBlock? _creditDrop;
    private TokenUsageReport? _tokenReport;
    private TokenUsageReport? _budgetReport;
    private System.Windows.Interop.HwndSource? _themeSource;
    private DateOnly _tokenDate;
    public bool IsPanelLocked {get;private set;}
    private bool _suppressDeactivation;
    private readonly StackPanel _taskSummary=new(){Margin=new Thickness(0,12,0,0)};
    private readonly Dictionary<string,(TextBlock Title,TextBlock Time,TextBlock Amount,TextBlock Detail,TextBlock Speed,ProgressBar Cache)> _taskViews=[];
    private readonly TextBlock _updated=new();
    private readonly TextBlock _working=new();
    private readonly Dictionary<string,TextBlock> _countdowns=[];
    private readonly Dictionary<string,(ProgressBar Time,TextBlock Pace)> _pacing=[];
    private QuotaSnapshot? _rendered;
    private System.Drawing.Rectangle? _workArea;
    private Window? _anchor;
    private readonly Button _collapseButton;
    public DockCorner AnchorCorner=>(_anchor as MiniQuotaWindow)?.Corner??DockCorner.TopRight;
    public EdgeDock AnchorDock=>(_anchor as MiniQuotaWindow)?.Dock??new(DockEdge.Right,0);
    public DateTimeOffset LastDeactivatedAt { get; private set; }
    private GuardianSettings? _renderedSettings;
    private readonly Border _surface;
    private Brush _ink=Brushes.Black;
    private Brush _muted=Brushes.Gray;
    private Brush _line=Brushes.LightGray;
    private readonly string[] _order=QuickPanelLayout.DefaultOrder;

    public TrayPanelWindow(App app,MainWindow monitor)
    {

        _app=app;_monitor=monitor;Title=Localization.Pick("QuotaTempo · 速览","QuotaTempo · Quick view");Width=380;SizeToContent=SizeToContent.Height;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;Background=Brushes.Transparent;
        ShowInTaskbar=false;IsPanelLocked=app.Settings.QuickPanelPinned;Topmost=IsPanelLocked;UseLayoutRounding=true;SnapsToDevicePixels=true;FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");FontSize=13;
        Resources=(ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
<SolidColorBrush x:Key="SettingsRaised" Color="#FFF0F4F8"/><SolidColorBrush x:Key="SettingsHairline" Color="#FFCDD8E5"/><SolidColorBrush x:Key="SettingsMuted" Color="#FF5B6C80"/>        <Style TargetType="ComboBox">
            <Setter Property="Background" Value="{StaticResource SettingsRaised}" />
            <Setter Property="Foreground" Value="#FF142033" />
            <Setter Property="BorderBrush" Value="{StaticResource SettingsHairline}" />
            <Setter Property="BorderThickness" Value="1" />
            <Setter Property="Padding" Value="8,5" />
            <Setter Property="MinHeight" Value="32" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBox">
                <Grid>
                    <ToggleButton x:Name="DropDownToggle" Focusable="False" Foreground="{TemplateBinding Foreground}" IsChecked="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}" ClickMode="Press">
                        <ToggleButton.Template><ControlTemplate TargetType="ToggleButton">
                            <Border Background="{StaticResource SettingsRaised}" BorderBrush="{StaticResource SettingsHairline}" BorderThickness="1" CornerRadius="7" Padding="9,5">
                                <Grid><ContentPresenter Content="{Binding SelectionBoxItem, RelativeSource={RelativeSource AncestorType=ComboBox}}" TextElement.Foreground="{TemplateBinding Foreground}" VerticalAlignment="Center" /><Path Data="M 0 0 L 4 4 L 8 0" Stroke="{StaticResource SettingsMuted}" StrokeThickness="1.5" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="8,0,1,0" /></Grid>
                            </Border>
                        </ControlTemplate></ToggleButton.Template>
                    </ToggleButton>
                    <Popup x:Name="PART_Popup" Placement="Bottom" IsOpen="{TemplateBinding IsDropDownOpen}" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
                        <Border Background="{StaticResource SettingsRaised}" BorderBrush="{StaticResource SettingsHairline}" BorderThickness="1" CornerRadius="8" Margin="0,4,0,0" MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource AncestorType=ComboBox}}" Padding="4">
                            <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel IsItemsHost="True" /></ScrollViewer>
                        </Border>
                    </Popup>
                </Grid>
                <ControlTemplate.Triggers><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45" /></Trigger></ControlTemplate.Triggers>
            </ControlTemplate></Setter.Value></Setter>
        </Style>
        <Style TargetType="ComboBoxItem">
            <Setter Property="Background" Value="{StaticResource SettingsRaised}" />
            <Setter Property="Foreground" Value="#FF142033" />
            <Setter Property="Padding" Value="8,5" />
            <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ComboBoxItem"><Border x:Name="ItemSurface" Background="{TemplateBinding Background}" CornerRadius="5" Padding="{TemplateBinding Padding}"><ContentPresenter TextElement.Foreground="{TemplateBinding Foreground}" /></Border><ControlTemplate.Triggers><Trigger Property="IsHighlighted" Value="True"><Setter TargetName="ItemSurface" Property="Background" Value="#FFE5EEF5" /><Setter Property="Foreground" Value="#FF142033" /></Trigger><Trigger Property="IsSelected" Value="True"><Setter TargetName="ItemSurface" Property="Background" Value="#FFD5E8EF" /><Setter Property="Foreground" Value="#FF0F5E78" /></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
        </Style>

 <Style TargetType="Button"><Setter Property="HorizontalContentAlignment" Value="Center"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="b" CornerRadius="7" Padding="{TemplateBinding Padding}" Background="{TemplateBinding Background}" BorderThickness="1" BorderBrush="Transparent"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="#187D939D"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="b" Property="Background" Value="#357D939D"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType="ProgressBar"><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ProgressBar"><Grid><Border Background="{TemplateBinding Background}" CornerRadius="3"/><Grid x:Name="PART_Track"><Border x:Name="PART_Indicator" HorizontalAlignment="Left" Background="{TemplateBinding Foreground}" CornerRadius="3"/></Grid></Grid></ControlTemplate></Setter.Value></Setter></Style>
 
</ResourceDictionary>
""");
        GlassAppearance.Refresh(this);
        _surface=new Border {CornerRadius=new CornerRadius(26),BorderThickness=new Thickness(1),Padding=new Thickness(16,0,16,12)};
        var content=new StackPanel();var header=new DockPanel {LastChildFill=true};
        var actions=new StackPanel {Orientation=Orientation.Horizontal};DockPanel.SetDock(actions,Dock.Right);
        var refresh=IconAction("refresh",Localization.Pick("刷新额度","Refresh quota"),async()=>{await _monitor.RefreshFromTrayAsync();RefreshView();});
        actions.Children.Add(IconAction("settings",Localization.Pick("设置","Settings"),()=>_app.ShowSettings()));
        _lockButton=IconAction("lock",Localization.Pick("取消保持打开","Stop keeping open"),TogglePanelLock);
        System.Windows.Automation.AutomationProperties.SetAutomationId(_lockButton,"QuickPanelLock");UpdateLock();actions.Children.Add(_lockButton);actions.Children.Add(refresh);
        _collapseButton=IconAction("collapse",Localization.Pick("收起","Collapse"),()=>_app.CollapseQuickPanel());actions.Children.Add(_collapseButton);header.Children.Add(actions);
        _working.FontSize=18;_working.FontWeight=FontWeights.SemiBold;_working.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(_working);var headerFrame=new Border{Child=header,Height=52,Padding=new Thickness(0,10,0,10),BorderThickness=new Thickness(0,0,0,1)};headerFrame.SetResourceReference(Border.BorderBrushProperty,"GlassLine");content.Children.Add(headerFrame);
        _working.Margin=new Thickness(0);
        var headerMenu=new System.Windows.Controls.ContextMenu();
        var keepOpen=new System.Windows.Controls.MenuItem{Header=Localization.Pick("保持面板打开","Keep panel open"),IsCheckable=true};keepOpen.Click+=(_,_)=>TogglePanelLock();headerMenu.Items.Add(keepOpen);
        headerMenu.Opened+=(_,_)=>{keepOpen.IsChecked=IsPanelLocked;headerMenu.Resources["MenuSurface"]=Resources["GlassRaised"];headerMenu.Resources["MenuInk"]=Foreground;headerMenu.Resources["MenuBorder"]=Resources["GlassLine"];headerMenu.Resources["AccentInk"]=Resources["AccentInk"];};header.ContextMenu=headerMenu;
        _updated.FontSize=11;_updated.Visibility=Visibility.Collapsed;content.Children.Add(_updated);
        content.Children.Add(_sections);
        _taskSummary.Margin=new Thickness(0);var taskFrame=new Border{Child=_taskSummary,Padding=new Thickness(0,12,0,12),BorderThickness=new Thickness(0,0,0,1)};taskFrame.SetResourceReference(Border.BorderBrushProperty,"GlassLine");taskFrame.SetBinding(UIElement.VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=_taskSummary});content.Children.Add(taskFrame);
        var open=Action("额度与用量",()=>_app.ShowDashboard());
        var openContent=new Grid();openContent.ColumnDefinitions.Add(new(){Width=GridLength.Auto});openContent.ColumnDefinitions.Add(new());openContent.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var openIcon=FluentIcons.Element("layout");openIcon.Margin=new Thickness(0,0,12,0);openContent.Children.Add(openIcon);
        var openLabel=new TextBlock{Text="额度与用量",FontSize=14,FontWeight=FontWeights.Medium,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(openLabel,1);openContent.Children.Add(openLabel);
        var openArrow=new System.Windows.Shapes.Path{Data=Geometry.Parse("M0,0 L5,5 L0,10"),StrokeThickness=1.5,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};openArrow.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"GlassMuted");Grid.SetColumn(openArrow,2);openContent.Children.Add(openArrow);
        open.Content=openContent;open.HorizontalContentAlignment=HorizontalAlignment.Stretch;open.Padding=new Thickness(10);open.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,"GlassRaised");System.Windows.Automation.AutomationProperties.SetName(open,"查看额度与用量");
        open.HorizontalAlignment=HorizontalAlignment.Stretch;open.Margin=new Thickness(0,12,0,0);content.Children.Add(open);
        _surface.Child=new ScrollViewer {Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};Content=_surface;
        Deactivated+=(_,_)=>{LastDeactivatedAt=DateTimeOffset.UtcNow;if(!IsPanelLocked && !_suppressDeactivation)_app.CollapseQuickPanel();};
        IsVisibleChanged+=(_,_)=>{
            if(IsVisible)return;
            _tokenReport=_budgetReport=null;
            foreach(var badge in _drops.Values)LiveWindowFeedback.ClearDrop(badge);
        };
        Closed+=(_,_)=>{_themeSource?.RemoveHook(ThemeWindowMessage);if(_anchor is MiniQuotaWindow mini)mini.DockChanged-=Anchor_DockChanged;};
        SizeChanged+=(_,_)=>PositionOnScreen();PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){_app.CollapseQuickPanel();e.Handled=true;}};
    }
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _themeSource=(System.Windows.Interop.HwndSource)PresentationSource.FromVisual(this);
        _themeSource.AddHook(ThemeWindowMessage);
    }
    private IntPtr ThemeWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if((message is 0x001A or 0x031A) && _app.Settings.TrayAppearance=="System" && _dark!=GlassAppearance.IsDark)
        {_renderedSettings=null;RefreshView();}
        return IntPtr.Zero;
    }
    public void ShowAtTray()
    {
        _anchor=null;
        RefreshView(force:true);
        // Cursor identifies the taskbar monitor, including secondary monitors and vertical taskbars.
        _workArea=Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        Show();UpdateLayout();PositionOnScreen();Activate();
    }
    private async void TogglePanelLock()
    {
        if(!_lockButton.IsEnabled)return;
        _lockButton.IsEnabled=false;
        IsPanelLocked=!IsPanelLocked;
        UpdateLock();
        try
        {
            if(!await _app.SavePinAsync(false,IsPanelLocked)){IsPanelLocked=!IsPanelLocked;UpdateLock();}
        }
        finally{_lockButton.IsEnabled=true;}
    }
    private void UpdateLock()
    {
        Topmost=IsPanelLocked;
        SetPanelIcon(_lockButton,IsPanelLocked ? "lock" : "unlock",
            IsPanelLocked ? Localization.Pick("取消速览置顶","Unpin quick panel") : Localization.Pick("置顶速览","Pin quick panel"));
        _lockButton.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,IsPanelLocked ? "TabSelected" : "GlassSurface");
        _lockButton.ToolTip=IsPanelLocked ? "已置顶，切换窗口时保持打开" : "未置顶，切换窗口时自动收起";
    }
    public void Dismiss()
    {
        _suppressDeactivation=true;
        try{Hide();}finally{_suppressDeactivation=false;}
    }
    private Point? _residentAnchor;
    public void ShowBelow(Window anchor,bool forTransition=false,string? physicalCenter=null)
    {
        _residentAnchor=null;
        if(physicalCenter?.Split(',') is [var x,var y] && int.TryParse(x,out var px) && int.TryParse(y,out var py))
        {
            var transform=PresentationSource.FromVisual(anchor)?.CompositionTarget?.TransformFromDevice??Matrix.Identity;
            _residentAnchor=transform.Transform(new Point(px,py));
        }
        if(_anchor is MiniQuotaWindow old)old.DockChanged-=Anchor_DockChanged;
        _anchor=anchor;_workArea=null;
        if(anchor is MiniQuotaWindow mini)mini.DockChanged+=Anchor_DockChanged;
        Opacity=0;Show();RefreshView(force:true);UpdateLayout();PositionOnScreen();Opacity=forTransition?0:1;Activate();
    }
    private void Anchor_DockChanged(object? sender,EventArgs e)=>PositionOnScreen();
    private void PositionOnScreen()
    {
        if(!IsVisible)return;
        if(_anchor is { } anchor)
        {
            var anchorArea=MiniQuotaWindow.WorkAreaFor(anchor);
            MaxHeight=Math.Max(160,anchorArea.Height-24);
            var position=_residentAnchor??WindowDocking.FollowEdge(anchorArea,new Rect(anchor.Left,anchor.Top,anchor.ActualWidth,anchor.ActualHeight),ActualWidth,ActualHeight,AnchorDock);
            if(anchor is MiniQuotaWindow miniature && _collapseButton.ActualWidth>0)
            {
                var target=_residentAnchor??miniature.ExpandButtonCenter;var local=_collapseButton.TranslatePoint(new System.Windows.Point(_collapseButton.ActualWidth/2,_collapseButton.ActualHeight/2),this);
                position=new(Math.Clamp(target.X-local.X,anchorArea.Left+8,Math.Max(anchorArea.Left+8,anchorArea.Right-ActualWidth-8)),Math.Clamp(target.Y-local.Y,anchorArea.Top+8,Math.Max(anchorArea.Top+8,anchorArea.Bottom-ActualHeight-8)));
            }
            Left=position.X;Top=position.Y;
            _collapseButton.ToolTip=Localization.Pick("收起","Collapse");
            return;
        }
        if(_workArea is not { } areaPixels)return;
        var area=areaPixels;
        var transform=PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var origin=transform.Transform(new Point(area.Left,area.Top));var end=transform.Transform(new Point(area.Right,area.Bottom));
        MaxHeight=Math.Max(180,end.Y-origin.Y-16);
        Left=Math.Max(origin.X+8,end.X-ActualWidth-8);Top=Math.Max(origin.Y+8,end.Y-ActualHeight-8);
    }
    public void RefreshView(bool force=false)
    {
        if(!force && !IsVisible) return;
        var snapshot=_monitor.ViewModel.LatestSnapshot;var settings=_app.Settings;var now=DateTimeOffset.UtcNow;

        foreach(var badge in _drops.Values)LiveWindowFeedback.ExpireDrop(badge,now);
        if(_creditDrop is not null)LiveWindowFeedback.ExpireDrop(_creditDrop,now);
        var preview=_monitor.ViewModel.HasLiveUsage ? null : _app.StartupWidget;
        var count=preview?.Count??_monitor.ViewModel.WorkingTaskCount;
        if(count!=_lastTaskCount)
        {
            _lastTaskCount=count;
            _working.Text=count>0 ? Localization.Pick($"● 工作中 · {count} 个任务",$"● Working · {count} tasks") : Localization.Pick("○ 待命","○ Idle");
            _working.FontWeight=count>0 ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _updated.Text=snapshot is null ? Localization.Pick("正在读取额度…","Loading quota…") : Localization.Pick($"更新于 {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm:ss}",$"Updated {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm:ss}")+
            (snapshot.RefreshFailed ? Localization.Pick(" · 刷新失败，保留上次结果"," · Refresh failed; showing previous data") : QuotaSnapshot.GetFreshness(snapshot.CapturedAt,now)!=DataFreshness.Fresh ? Localization.Pick(" · 数据已过期"," · Out of date") : "");
        var key=snapshot is null ? "none" : snapshot.AccountScope+":"+QuotaDisplayPolicy.IsPro(snapshot)+":"+string.Join(";",QuotaDisplayPolicy.Targets(snapshot).Select(t=>$"{t.BucketId}:{t.Window.WindowMinutes}"))+":"+snapshot.ResetCreditsAvailable+":"+string.Join(";",snapshot.ResetCredits.Select(c=>$"{c.Id}:{c.Status}:{c.ExpiresAt}"));
        if(key!=_layoutKey || settings!=_renderedSettings)
        {
            _layoutKey=key;_renderedSettings=settings;
            SetAppearance();BuildSections(snapshot);
        }
        if(snapshot is not null && _budgetView is not null && (force || _budgetReport!=_monitor.ViewModel.TokenUsage || _budgetModel!=_monitor.ViewModel.CurrentModel || _budgetSelection!=_monitor.ViewModel.CurrentSelection || now-_budgetReadAt>=TimeSpan.FromSeconds(30)))
        {_budgetReadAt=now;_budgetReport=_monitor.ViewModel.TokenUsage;_budgetModel=_monitor.ViewModel.CurrentModel;_budgetSelection=_monitor.ViewModel.CurrentSelection;_= _budgetView.RefreshAsync(snapshot,_app.DailyBudget,settings.EnablePersonalizedAnalysis,_budgetReport,_budgetModel,_budgetSelection);}
        UpdateTaskSummary(preview?.Tasks??_monitor.ViewModel.ActiveConversations.Take(3).Select(t=>
            new App.TaskPreview(t.Key,t.Title,t.Session.StartedAt.ToUnixTimeMilliseconds(),t.Tokens,t.CacheHitPercent,t.OutputRate(now))).ToArray(),now);
        var previousSnapshot=_rendered;_rendered=snapshot;
        if(_extraBalance is not null){_extraBalance.Text=QuotaBalanceDisplay.Format(snapshot);_extraBalance.ToolTip=QuotaBalanceDisplay.Details(snapshot);}
        if(_creditDrop is not null && previousSnapshot?.AccountScope==snapshot?.AccountScope &&
            previousSnapshot?.ExtraCredits?.Balance is {} oldCredits && snapshot?.ExtraCredits?.Balance is {} balance && balance<oldCredits &&
            snapshot.ExtraCreditsObservedAt is {} creditAt && now-creditAt<TimeSpan.FromSeconds(10) && IsVisible)
            LiveWindowFeedback.DropCredits(_creditDrop,oldCredits,balance,settings.ReduceMotion);
        if(snapshot is not null && _historyView is not null && (force || now-_historyReadAt>=TimeSpan.FromMinutes(1)))
        {_historyReadAt=now;_= _historyView.SetSnapshotAsync(snapshot);}
        var report=_monitor.ViewModel.TokenUsage;var date=BeijingUsage.Date(now);
        if(_todayTokens is not null && (force || _tokenReport!=report || _tokenDate!=date))
        {_tokenReport=_monitor.ViewModel.HasLiveUsage ? report : null;_tokenDate=date;UpdateTodayUsage(report,now);}
        if(snapshot is null) return;
        foreach(var target in QuotaDisplayPolicy.Targets(snapshot))
        {
            var windowKey=$"{target.BucketId}:{target.Window.WindowMinutes}";
            if(_values.TryGetValue(windowKey,out var number))
            {
                number.Text=$"{target.Window.RemainingPercent}%";
                var previous=previousSnapshot?.GetTargets().FirstOrDefault(t=>t.BucketId==target.BucketId && t.Window.WindowMinutes==target.Window.WindowMinutes);
                var bar=_bars[windowKey];bar.Foreground=target.Window.RemainingPercent<=10 ? Brushes.IndianRed : target.Window.RemainingPercent<=30 ? Brushes.DarkGoldenrod : (Brush)Resources["AccentInk"];
                if(!force && !snapshot.RefreshFailed && now-snapshot.CapturedAt<TimeSpan.FromSeconds(10) && previousSnapshot?.AccountScope==snapshot.AccountScope && previous is not null && previous.Window.ResetsAt==target.Window.ResetsAt && previous.Window.RemainingPercent>target.Window.RemainingPercent)
                {
                    LiveWindowFeedback.Drop(number,_drops[windowKey],previous.Window.RemainingPercent,target.Window.RemainingPercent,settings.ReduceMotion,target.Window.WindowMinutes==300 ? "5h" : Localization.Pick("周","Week"));
                    if(!settings.ReduceMotion)bar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,new System.Windows.Media.Animation.DoubleAnimation(previous.Window.RemainingPercent,target.Window.RemainingPercent,TimeSpan.FromMilliseconds(600)) {FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
                }
                bar.Value=target.Window.RemainingPercent;
            }
            if(_countdowns.TryGetValue(windowKey,out var text)) text.Text=ResetCountdown.Format(target.Window.ResetsAt,now,Localization.IsChinese)+Localization.Pick("后重置"," until reset")+"\n"+target.Window.ResetsAt.ToOffset(BeijingUsage.Offset).ToString("MM/dd HH:mm",System.Globalization.CultureInfo.InvariantCulture);
            if(_pacing.TryGetValue(windowKey,out var controls))
            {
                var time=QuotaPacing.TimeRemaining(target.Window,now);controls.Time.Value=time??0;
                controls.Pace.Text=snapshot.RefreshFailed ? Localization.Pick("旧数据，仅供参考","Old data, reference only") : time is null ? Localization.Pick("等待重置后的新数据","Waiting for data after reset") :
                    target.Window.RemainingPercent>=time ? Localization.Pick($"节奏正常 · 周期时间剩余 {time:F0}%",$"On pace · {time:F0}% of cycle time left") : Localization.Pick($"消耗偏快 · 落后均匀预算 {time-target.Window.RemainingPercent:F0} 个百分点",$"Fast usage · {time-target.Window.RemainingPercent:F0} points below even pace");
            }
        }
    }
    private void UpdateTaskSummary(App.TaskPreview[] visibleTasks,DateTimeOffset now)
    {
        _taskSummary.Visibility=visibleTasks.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        if(!_taskViews.Keys.SequenceEqual(visibleTasks.Select(task=>task.Key)))
        {
            _taskViews.Clear();_taskSummary.Children.Clear();
            foreach(var task in visibleTasks)
            {
                var card=new StackPanel{Margin=new Thickness(4,6,4,6)};
                var title=Text(task.Title,12);title.MaxHeight=20;title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;card.Children.Add(title);
                var amountRow=new Grid{Margin=new Thickness(0,9,0,0)};amountRow.ColumnDefinitions.Add(new());amountRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var amount=Text("",16);amount.FontWeight=FontWeights.Medium;amountRow.Children.Add(amount);var speed=Text("",12);speed.Foreground=_muted;Grid.SetColumn(speed,1);amountRow.Children.Add(speed);card.Children.Add(amountRow);
                var cacheRow=new Grid{Margin=new Thickness(0,9,0,0)};cacheRow.ColumnDefinitions.Add(new());cacheRow.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var detail=Text("",12);detail.Foreground=_muted;cacheRow.Children.Add(detail);var elapsed=Text("",12);elapsed.Foreground=_muted;Grid.SetColumn(elapsed,1);cacheRow.Children.Add(elapsed);card.Children.Add(cacheRow);
                var bar=Bar(0,3);bar.Margin=new Thickness(0,6,0,0);bar.Foreground=new SolidColorBrush(Color.FromRgb(130,147,183));card.Children.Add(bar);_taskSummary.Children.Add(card);_taskViews[task.Key]=(title,elapsed,amount,detail,speed,bar);
            }
        }
        foreach(var task in visibleTasks)
        {
            var view=_taskViews[task.Key];view.Title.Text=task.Title;view.Title.ToolTip=task.Title;
            var duration=TimeSpan.FromMilliseconds(Math.Max(0,now.ToUnixTimeMilliseconds()-task.Start));view.Time.Text=duration.TotalHours>=1 ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}" : $"{duration.Minutes:00}:{duration.Seconds:00}";
            view.Amount.Text=NumberDisplay.Compact(task.Tokens)+" Token";
            view.Speed.Text=task.Rate is {} speed ? $"{speed:0.#} Token/s" : "— Token/s";view.Detail.Text="缓存命中 "+(task.Hit is {} hit ? $"{hit:0.0}%" : "—");view.Cache.Value=task.Hit??0;
        }
    }
    private void SetAppearance()
    {
        var dark=_app.Settings.TrayAppearance=="Dark" || _app.Settings.TrayAppearance=="System" &&
            Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int mode && mode==0;
        _dark=dark;Width=380;
        GlassAppearance.Refresh(this);
        _surface.SetResourceReference(Border.BackgroundProperty,"GlassSurface");
        _ink=(Brush)Resources["GlassInk"];_muted=(Brush)Resources["GlassMuted"];
        _line=(Brush)Resources["GlassLine"];_surface.CornerRadius=new CornerRadius(16);
        Resources["PanelInk"]=_ink;_surface.SetResourceReference(Border.BorderBrushProperty,"GlassRim");Foreground=_ink;_updated.Foreground=_muted;
    }
    private void BuildSections(QuotaSnapshot? snapshot)
    {

        _sections.Children.Clear();_countdowns.Clear();_pacing.Clear();_values.Clear();_bars.Clear();_drops.Clear();_historyView=null;_budgetView=null;_extraBalance=null;_creditDrop=null;_todayTokens=null;_todayCost=null;
        if(snapshot is null){_sections.Children.Add(Text(Localization.Pick("暂无可信额度；请确认 Codex 已登录，然后点击刷新。","No trusted quota. Sign in to Codex and refresh."),13));return;}
        foreach(var name in _order)
        {
            if((_app.Settings.HiddenTraySections??[]).Contains(name))continue;
            var block=new StackPanel();StackPanel? resetDetails=null;
            if(name=="quota")foreach(var target in QuotaDisplayPolicy.Targets(snapshot).Where(t=>!(_app.Settings.HiddenTrayQuotas??[]).Contains($"{t.BucketId}:{t.Window.WindowMinutes}")))
            {
                var window=target.Window;var key=$"{target.BucketId}:{window.WindowMinutes}";
                var row=new Grid();row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var percent=Text($"{window.RemainingPercent}%",target.BucketId=="codex" ? 37 : 24);percent.FontWeight=FontWeights.SemiBold;percent.LineHeight=41;percent.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
                percent.Margin=new Thickness(0,8,0,0);var value=new StackPanel{Orientation=Orientation.Horizontal};value.Children.Add(percent);
                var badge=new TextBlock{FontSize=11,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(5,3,0,0)};value.Children.Add(badge);_drops[key]=badge;var left=new StackPanel();left.Children.Add(Text(WindowName(window)+Localization.Pick("剩余"," remaining"),12));left.Children.Add(value);row.Children.Add(left);block.Children.Add(row);_values[key]=percent;
                var quotaBar=Bar(window.RemainingPercent,6);quotaBar.Margin=new Thickness(0,8,0,10);_bars[key]=quotaBar;block.Children.Add(quotaBar);var time=Bar(0,2);time.Visibility=Visibility.Collapsed;block.Children.Add(time);
                var countdown=Text("",12);countdown.MaxWidth=180;countdown.TextAlignment=TextAlignment.Right;countdown.VerticalAlignment=VerticalAlignment.Center;countdown.Margin=new Thickness(12,0,0,0);Grid.SetColumn(countdown,1);row.Children.Add(countdown);_countdowns[key]=countdown;
                var pace=Text("",11);pace.Visibility=Visibility.Collapsed;block.Children.Add(pace);_pacing[key]=(time,pace);
            }
            if(name=="quota")
            {
                _extraBalance=Text(QuotaBalanceDisplay.Format(snapshot),11);_extraBalance.ToolTip=QuotaBalanceDisplay.Details(snapshot);
                _creditDrop=new TextBlock{FontSize=11,FontWeight=FontWeights.SemiBold,Margin=new Thickness(6,0,0,0),Opacity=0};
                var balanceLine=new Grid{Margin=new Thickness(0)};balanceLine.ColumnDefinitions.Add(new());balanceLine.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var creditLine=new StackPanel{Orientation=Orientation.Horizontal};creditLine.Children.Add(_extraBalance);creditLine.Children.Add(_creditDrop);balanceLine.Children.Add(creditLine);block.Children.Add(balanceLine);
                if(!(_app.Settings.HiddenTraySections??[]).Contains("resets"))
                {
                    resetDetails=new StackPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,0)};block.Children.Add(resetDetails);var details=resetDetails;
                    var cards=Action(snapshot.ResetCreditsAvailable is {} count ? Localization.Pick($"重置卡  {count} 张",$"Reset cards  {count}") : Localization.Pick("重置卡  —","Reset cards  —"),()=>details.Visibility=details.Visibility==Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
                    cards.FontSize=11;cards.Background=Brushes.Transparent;cards.Padding=new Thickness(4,0,4,0);cards.IsEnabled=snapshot.ResetCredits.Any(c=>c.IsAvailable(DateTimeOffset.UtcNow));Grid.SetColumn(cards,1);balanceLine.Children.Add(cards);
                }
            }
            if(name=="quota" && resetDetails is not null)
            {
                foreach(var credit in snapshot.ResetCredits.Where(c=>c.IsAvailable(DateTimeOffset.UtcNow)))
                {
                    var cardHeader=new DockPanel{Margin=new Thickness(0,8,0,0)};
                    var use=Action(Localization.Pick("使用","Use"),()=>ShowResetLever(credit));DockPanel.SetDock(use,Dock.Right);cardHeader.Children.Add(use);
                    cardHeader.Children.Add(Text(credit.Title??Localization.Pick("额度重置卡","Quota reset credit"),13));resetDetails.Children.Add(cardHeader);
                    resetDetails.Children.Add(Bar((credit.RemainingLifetime(DateTimeOffset.UtcNow)??1)*100,3));
                    resetDetails.Children.Add(Text(credit.ExpiresAt is { } end ? Localization.Pick($"{end.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm} 到期",$"Expires {end.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm}") : Localization.Pick("未提供到期时间","Expiry not provided"),11));
                }
                resetDetails.ToolTip=Localization.Pick("重置卡需主动使用，不计入自动重置预测。","Reset credits require manual use and are excluded from automatic reset forecasts.");
            }
            if(name=="budget")
            {
                var budgetRow=new Grid();budgetRow.ColumnDefinitions.Add(new(){Width=new GridLength(1.1,GridUnitType.Star)});budgetRow.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
                _budgetView=new DailyBudgetControl();var budgetSide=new Border{Child=_budgetView,BorderThickness=new Thickness(1,0,0,0),Padding=new Thickness(12,0,0,0),Margin=new Thickness(12,0,0,0)};budgetSide.SetResourceReference(Border.BorderBrushProperty,"GlassLine");Grid.SetColumn(budgetSide,1);budgetRow.Children.Add(budgetSide);_budgetReadAt=DateTimeOffset.MinValue;
                if(!(_app.Settings.HiddenTraySections??[]).Contains("tokens"))
                {
                    var today=new StackPanel();today.Children.Add(Text("本机今日 Token",12));_todayTokens=Text("",24);_todayTokens.FontWeight=FontWeights.SemiBold;_todayTokens.TextWrapping=TextWrapping.NoWrap;
                    today.Children.Add(new Viewbox{Child=_todayTokens,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=System.Windows.HorizontalAlignment.Left,MaxHeight=30,Margin=new Thickness(0,9,0,0)});
                    _todayCost=Text("",11);_todayCost.Foreground=_muted;_todayCost.Margin=new Thickness(0,7,0,0);today.Children.Add(_todayCost);budgetRow.Children.Add(today);UpdateTodayUsage(_monitor.ViewModel.TokenUsage,DateTimeOffset.UtcNow);
                }
                block.Children.Add(budgetRow);
            }
            if(name=="history")
            {_historyView=new QuotaObservationControl(showTitle:false);block.Children.Add(_historyView);_historyReadAt=DateTimeOffset.MinValue;}
            _sections.Children.Add(new Border{Tag=name,Child=block,Padding=new Thickness(0,12,0,12),
                BorderThickness=new Thickness(0,0,0,1),BorderBrush=_line,Background=Brushes.Transparent});
        }
    }
    private void UpdateTodayUsage(TokenUsageReport report,DateTimeOffset now)
    {
        if(_todayTokens is null)return;
        if(!_monitor.ViewModel.HasLiveUsage)
        {
            _todayTokens.Text="—";_todayTokens.ToolTip=null;
            if(_todayCost is not null)_todayCost.Text=Localization.Pick("读取中…","Loading…");
            return;
        }
        var rows=report.Rows.Where(r=>BeijingUsage.Date(r.Timestamp)==BeijingUsage.Date(now) && r.Timestamp<=now).ToArray();
        _todayTokens.Text=NumberDisplay.Compact(rows.Sum(r=>r.Usage.TotalTokens));
        if(_todayCost is not null)_todayCost.Text=CostDisplay.FromRows(rows);
        _todayTokens.ToolTip=NumberDisplay.Format(rows.Sum(r=>r.Usage.TotalTokens))+" Token\n"+CostDisplay.Basis;

    }
    private void ShowResetLever(QuotaResetCredit credit)
    {
        if(_resetWindow is {} existing){existing.Activate();return;}
        var account=_monitor.ViewModel.LatestSnapshot?.AccountScope;
        var requestId=Guid.NewGuid().ToString("N");
        _resetWindow=new ResetLeverWindow(credit,async()=>
        {
            if(account!=_monitor.ViewModel.LatestSnapshot?.AccountScope)return "accountChanged";
            if(!credit.IsAvailable(DateTimeOffset.UtcNow))return "noCredit";
            _app.AutoPause.BeginOwnReset(account);
            string? outcome=null;
            try{outcome=await CodexGuardian.Providers.ResetCreditConsumer.ConsumeAsync(credit.Id,requestId);}
            finally{_app.AutoPause.EndOwnReset(outcome is "reset" or "alreadyRedeemed");}
            if(outcome is "reset" or "alreadyRedeemed"){await _monitor.RefreshFromTrayAsync();RefreshView(force:true);}
            return outcome;
        }){Owner=this};
        _suppressDeactivation=true;
        _resetWindow.Closed+=(_,_)=>{_resetWindow=null;_suppressDeactivation=false;};
        _resetWindow.Show();
    }
    private TextBlock Text(string value,double size)=>new() {Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,Foreground=_ink,VerticalAlignment=VerticalAlignment.Center};
    private static string WindowName(QuotaWindow window)=>window.WindowMinutes==300 ? Localization.Pick("5 小时","5 hours") : window.WindowMinutes==10080 ? Localization.Pick("本周","Weekly") : Localization.Pick($"{window.WindowMinutes/60d:g} 小时",$"{window.WindowMinutes/60d:g} hours");
    private static ProgressBar Bar(double value,double height)=>new() {Value=value,Maximum=100,Height=height,Margin=new Thickness(0,6,0,2),Foreground=new SolidColorBrush(Color.FromRgb(108,127,171)),Background=new SolidColorBrush(Color.FromRgb(215,221,224)),BorderThickness=new Thickness(0)};
    private Button IconAction(string icon,string label,Action handler)
    {var button=Action(label,handler);SetPanelIcon(button,icon,label);button.Background=Brushes.Transparent;button.Margin=new Thickness(2,0,0,0);return button;}
    private static void SetPanelIcon(Button button,string icon,string label)
    {
        FluentIcons.Set(button,icon,label);FluentIcons.StyleCompactAction(button);
        var glyph=(UIElement)button.Content;button.Content=null;button.Content=new Viewbox{Width=16,Height=16,Stretch=Stretch.Uniform,Child=glyph,IsHitTestVisible=false};
    }
    private Button Action(string label,Action handler)
    {
        var button=new Button {FocusVisualStyle=FluentIcons.ActionFocusStyle,Content=label,Padding=new Thickness(8,6,8,6),Margin=new Thickness(4,0,0,0),Cursor=Cursors.Hand,Background=new SolidColorBrush(Color.FromArgb(12,64,80,100)),Foreground=_ink,BorderThickness=new Thickness(0)};
        button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"PanelInk");
        button.Click+=(_,_)=>handler();return button;
    }
}




