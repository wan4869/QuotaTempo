using Point=System.Windows.Point;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using Button=System.Windows.Controls.Button;
using ProgressBar=System.Windows.Controls.ProgressBar;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using FontFamily=System.Windows.Media.FontFamily;
using Cursors=System.Windows.Input.Cursors;
using Orientation=System.Windows.Controls.Orientation;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Forms=System.Windows.Forms;

namespace CodexGuardian.App;

public sealed class MiniQuotaWindow : Window
{
    private readonly App _app;
    private readonly MainWindow _monitor;
    private decimal? _previousCredits;
    private bool _showingCredits;
    private readonly TextBlock _weekly=new() {FontSize=29,FontWeight=FontWeights.SemiBold};
    private readonly ColumnDefinition _fiveHourColumn=new();
    private readonly StackPanel _weeklyModule=new(){Margin=new Thickness(0,0,16,0)};
    private readonly StackPanel _fiveHourModule=new(){Margin=new Thickness(16,0,0,0)};
    private bool? _pro;
    private readonly TextBlock _fiveHour=new() {FontSize=29,FontWeight=FontWeights.SemiBold};
    private readonly TextBlock _weeklyLabel=new(){FontSize=10};
    private readonly TextBlock _fiveHourLabel=new(){FontSize=10};
    private readonly ProgressBar _weeklyTrack=new(){Height=3,Maximum=100,BorderThickness=new Thickness(0),Margin=new Thickness(0,5,0,0)};
    private readonly ProgressBar _fiveHourTrack=new(){Height=3,Maximum=100,BorderThickness=new Thickness(0),Margin=new Thickness(0,5,0,0)};
    private readonly TextBlock _reset=new() {FontSize=11,FontWeight=FontWeights.SemiBold};
    private readonly TextBlock _working=new() {FontSize=11};
    private readonly TextBlock _updated=new() {FontSize=10,FontWeight=FontWeights.Medium};
    private readonly TextBlock _statusCount=new(){FontSize=11,FontWeight=FontWeights.Medium,Margin=new Thickness(7,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    private readonly Border _statusBadge;
    private readonly StackPanel _taskRows=new();
    private readonly ScrollViewer _taskScroll;
    private readonly Dictionary<string,(TextBlock Title,TextBlock Amount,ProgressBar Cache,TextBlock Parts,TextBlock Elapsed,TextBlock Speed)> _taskViews=[];
    private readonly Dictionary<string,long> _lastTokens=[];
    private ConversationToastWindow? _toast;
    private bool _receiptBatchMuted;
    public System.Windows.Media.Brush ToastBackground=>_surface.Background;
    public System.Windows.Media.Brush ToastBorder=>_surface.BorderBrush;
    public System.Windows.Media.Brush ToastCardBackground=>_quotaModule.Background;
    public System.Windows.Media.Brush ToastCardBorder=>_quotaModule.BorderBrush;
    private readonly Border _surface;
    private readonly Border _quotaModule;
    private readonly Border _taskModule;
    private readonly Button _expand;
    private readonly Button _refresh;
    private readonly Button _hide;
    private readonly WindowStateStore _positionStore=new();
    private Point? _taskDragStart;
    private readonly BitmapCache _moveCache=new();
    private CacheMode? _cacheBeforeMove;
    private bool _trackingDrag;
    private EventHandler? _snapFrame;
    private Point? _transitionCenter;
    public Point ExpandButtonCenter=>_expand.TranslatePoint(new Point(_expand.ActualWidth/2,_expand.ActualHeight/2),this)+new System.Windows.Vector(Left,Top);
    public void MatchCollapseButton(Point center)
    {
        _transitionCenter=center;
    }
    private string? _monitorName;
    public DockCorner Corner {get;private set;}=DockCorner.TopRight;
    public bool IsSnapping {get;private set;}
    public EdgeDock Dock {get;private set;}=new(DockEdge.Right,0);
    public event EventHandler? DockChanged;
    private readonly TextBlock _drop=new(){FontSize=11,FontWeight=FontWeights.SemiBold,Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock _fiveDrop=new(){FontSize=10,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};
    private bool _hasVisibleBaseline;
    private QuotaWindow? _previousWeekly;
    private QuotaWindow? _previousFive;
    private string? _previousAccount;
    private bool? _dark;
    private Border? _weeklyTile;
    private Border? _fiveHourTile;

    public MiniQuotaWindow(App app,MainWindow monitor,bool anchorOnly=false)
    {
        _app=app;_monitor=monitor;Title=Localization.Pick("QuotaTempo · 悬浮窗","QuotaTempo · Widget");Width=336;Height=60;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Background=Brushes.Transparent;ShowInTaskbar=false;ShowActivated=false;Topmost=true;
        FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");UseLayoutRounding=true;SnapsToDevicePixels=true;
        var saved=_positionStore.Load();Corner=saved?.Corner??DockCorner.TopRight;_monitorName=saved?.Monitor;
        Dock=saved?.Edge is { } edge ? new(edge,Math.Clamp(saved.EdgeOffset,0,1)) : new(WindowDocking.Right(Corner)?DockEdge.Right:DockEdge.Left,WindowDocking.Bottom(Corner)?1:0);
        Closed+=(_,_)=>{StopSnap();_toast?.Close();};
        LocationChanged+=(_,_)=>{if(!_trackingDrag && !IsSnapping && _toast?.IsVisible==true)_toast.Position();};
        if(anchorOnly)
        {
            // The resident draws the widget. No second visual tree or context menu is needed.
            _expand=new();_refresh=new();_hide=new();_taskScroll=new();
            _surface=new();_taskModule=new();_quotaModule=new();_statusBadge=new();
            return;
        }
        var header=new Grid();header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        _expand=new Button{Cursor=Cursors.Hand};_refresh=new Button{Cursor=Cursors.Hand};_hide=new Button{Cursor=Cursors.Hand};
        foreach(var action in new[]{_refresh,_hide,_expand}){AutoPausePanel.StyleButton(action);action.Width=30;action.Height=32;action.Padding=new Thickness(4);action.Margin=new Thickness(0,0,4,0);}
        FluentIcons.Set(_refresh,"refresh",Localization.Pick("刷新额度","Refresh quota"));FluentIcons.Set(_hide,"minimize",Localization.Pick("隐藏浮窗","Hide widget"));FluentIcons.Set(_expand,"collapse",Localization.Pick("展开面板","Expand panel"));
        _refresh.Click+=Refresh_Click;_hide.Click+=(_,_)=>{StopSnap();app.HideMainWindow();};_expand.Click+=(_,_)=>{StopSnap();_app.ExpandQuickPanel();};
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};actions.Children.Add(_refresh);actions.Children.Add(_hide);actions.Children.Add(_expand);Grid.SetColumn(actions,1);header.Children.Add(actions);
        _weekly.FontSize=21;_weekly.FontWeight=FontWeights.Bold;_weeklyLabel.FontSize=11;_weeklyLabel.VerticalAlignment=VerticalAlignment.Center;_weeklyLabel.Margin=new Thickness(7,2,0,0);
        _weeklyModule.Orientation=Orientation.Horizontal;_weeklyModule.Margin=new Thickness(0);_weeklyModule.Children.Add(_weekly);_weeklyModule.Children.Add(_weeklyLabel);
        _weeklyLabel.Visibility=Visibility.Collapsed;_weeklyTile=new Border{Child=_weeklyModule};
        _statusCount.Margin=new Thickness(0);
        _statusBadge=new Border{Background=Brushes.Transparent,Child=_statusCount,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,0,0)};
        _weeklyModule.Children.Add(_statusBadge);
        var heading=new StackPanel();heading.Children.Add(_weeklyTile);
        _reset.FontSize=11;_reset.FontWeight=FontWeights.Normal;_reset.Margin=new Thickness(0,5,0,0);heading.Children.Add(_reset);header.Children.Add(heading);
        _fiveHourModule.Orientation=Orientation.Horizontal;_fiveHourLabel.Text=Localization.Pick("5 小时剩余","5-hour left");_fiveHourLabel.FontSize=11;_fiveHour.FontSize=14;_fiveHour.Margin=new Thickness(8,0,0,0);_fiveHourModule.Children.Add(_fiveHourLabel);_fiveHourModule.Children.Add(_fiveHour);_fiveHourTile=new Border{Child=_fiveHourModule,Margin=new Thickness(0,6,0,0)};
        var content=new StackPanel();content.Children.Add(header);content.Children.Add(_fiveHourTile);
        _quotaModule=new Border{Height=60,Padding=new Thickness(12,7,10,7),Child=content};
        _taskScroll=new ScrollViewer{Content=_taskRows,MaxHeight=150,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Visibility=Visibility.Collapsed};
        _working.Visibility=Visibility.Collapsed;_taskModule=new Border{BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(12,7,12,7),Child=_taskScroll};
        var modules=new StackPanel();modules.Children.Add(_quotaModule);modules.Children.Add(_taskModule);
        _surface=new Border{CornerRadius=new CornerRadius(13),BorderThickness=new Thickness(1),Padding=new Thickness(0),Child=modules};Content=_surface;
        var menu=new ContextMenu();var hide=new MenuItem {Header=Localization.Pick("隐藏小窗（从边缘把手恢复）","Hide widget (restore from edge handle)")};hide.Click+=(_,_)=>app.HideMainWindow();menu.Items.Add(hide);var corners=new MenuItem {Header=Localization.Pick("快捷吸附（也可拖动到任意边缘）","Dock to corner (or drag to any edge)")};
        foreach(var corner in Enum.GetValues<DockCorner>())
        {
            var entry=new MenuItem {Header=corner switch {DockCorner.TopLeft=>Localization.Pick("左上角","Top left"),DockCorner.TopRight=>Localization.Pick("右上角","Top right"),DockCorner.BottomLeft=>Localization.Pick("左下角","Bottom left"),_=>Localization.Pick("右下角","Bottom right")},IsCheckable=true,Tag=corner};
            entry.Click+=(_,_)=>SnapTo(corner);corners.Items.Add(entry);
        }
        menu.Items.Insert(0,corners);menu.Items.Insert(1,new Separator());
        menu.Opened+=(_,_)=>{menu.Resources["MenuSurface"]=Resources["GlassRaised"];menu.Resources["MenuInk"]=Foreground;menu.Resources["MenuRadius"]=new CornerRadius(10);menu.Resources["MenuItemRadius"]=new CornerRadius(6);menu.Resources["MenuSubRadius"]=new CornerRadius(10);menu.Resources["MenuBorder"]=Resources["GlassLine"];menu.Resources["AccentInk"]=Resources["AccentInk"];foreach(var item in corners.Items.OfType<MenuItem>())item.IsChecked=Dock.Edge==(WindowDocking.Right((DockCorner)item.Tag)?DockEdge.Right:DockEdge.Left) && Dock.Offset==(WindowDocking.Bottom((DockCorner)item.Tag)?1:0);};
        ContextMenu=menu;
        PreviewMouseLeftButtonDown+=DragStart;
        PreviewMouseLeftButtonUp+=(_,_)=>_taskDragStart=null;
        PreviewMouseMove+=(_,e)=>
        {
            if(_taskDragStart is not {} start || e.LeftButton!=MouseButtonState.Pressed)return;
            if((e.GetPosition(this)-start).Length<2)return;
            _taskDragStart=null;BeginWindowDrag();
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible){_hasVisibleBaseline=false;LiveWindowFeedback.ClearDrop(_drop);LiveWindowFeedback.ClearDrop(_fiveDrop);if(_app.IsMainWindowHiddenByUser)HideReceiptWithWidget();}};
        UpdateExpandIcon();
        _refresh.Content=PreviewActionGlyph("M20 7v5h-5M4 17v-5h5M19 10a7 7 0 0 0-12-5L4 8m1 6a7 7 0 0 0 12 5l3-3",_refresh);
        _hide.Content=PreviewActionGlyph("M5 12h14",_hide);
        foreach(var action in new[]{_refresh,_hide,_expand}){FluentIcons.StyleCompactAction(action);action.Margin=new Thickness(0,0,3,0);action.VerticalAlignment=VerticalAlignment.Center;}_expand.Margin=new Thickness(2,0,0,0);_expand.Width=28;_expand.Height=28;StyleExpandButton();_expand.ToolTip=Localization.Pick("展开速览","Open quick panel");System.Windows.Automation.AutomationProperties.SetName(_expand,Localization.Pick("展开速览","Open quick panel"));
        _refresh.Margin=_hide.Margin=new Thickness(0,0,3,0);
        RefreshView();
    }
    internal void PrepareAnchor(string? physicalCenter)
    {
        Title="QuotaTempo.PanelAnchor";
        var hwnd=new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        if(physicalCenter?.Split(',') is [var x,var y] && int.TryParse(x,out var px) && int.TryParse(y,out var py))
        {
            SetWindowPos(hwnd,IntPtr.Zero,px-160,py-30,0,0,0x0015);
            if(_positionStore.Load() is { Edge: { } edge } state)
                Dock=new(edge,Math.Clamp(state.EdgeOffset,0,1));
        }
    }

    public void ShowDocked(bool forTransition=false)
    {
        WindowTransition.Cancel(this);StopSnap();BeginAnimation(OpacityProperty,null);Opacity=forTransition ? 0 : 1;Show();UpdateLayout();
        if(_monitorName is { } name && Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).DeviceName!=name && Forms.Screen.AllScreens.FirstOrDefault(screen=>screen.DeviceName==name) is { } screen)
        {
            // Move the HWND onto the remembered display first so WPF applies that display's DPI.
            var handle=new System.Windows.Interop.WindowInteropHelper(this).Handle;
            SetWindowPos(handle,IntPtr.Zero,screen.WorkingArea.Left+16,screen.WorkingArea.Top+16,0,0,0x0015);
            UpdateLayout();
        }
        RefreshView();UpdateLayout();
        var area=WorkAreaFor(this);
        var point=_transitionCenter is { } center
            ? new Point(Math.Clamp(center.X-_expand.TranslatePoint(new Point(_expand.ActualWidth/2,_expand.ActualHeight/2),this).X,area.Left+8,Math.Max(area.Left+8,area.Right-ActualWidth-8)),
                Math.Clamp(center.Y-_expand.TranslatePoint(new Point(_expand.ActualWidth/2,_expand.ActualHeight/2),this).Y,area.Top+8,Math.Max(area.Top+8,area.Bottom-ActualHeight-8)))
            : WindowDocking.EdgePosition(area,ActualWidth,ActualHeight,Dock);
        _transitionCenter=null;
        Left=point.X;Top=point.Y;UpdateExpandIcon();DockChanged?.Invoke(this,EventArgs.Empty);Opacity=forTransition?0:1;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,()=>
        {
            foreach(var view in _taskViews.Values){view.Title.InvalidateVisual();view.Amount.InvalidateVisual();}
        });
    }
    public void SnapTo(DockCorner corner,bool animate=true)
    {
        Corner=corner;
        SnapToEdge(new(WindowDocking.Right(corner)?DockEdge.Right:DockEdge.Left,WindowDocking.Bottom(corner)?1:0),animate);
    }
    public void SnapToEdge(EdgeDock dock,bool animate=true,System.Windows.Vector? releaseVelocity=null)
    {
        StopSnap(resumeFeedback:releaseVelocity is null);Dock=new(dock.Edge,Math.Clamp(dock.Offset,0,1));UpdateExpandIcon();
        var from=new Point(Left,Top);var target=WindowDocking.EdgePosition(WorkAreaFor(this),ActualWidth,ActualHeight,Dock);
        var source=PresentationSource.FromVisual(this);var handle=new System.Windows.Interop.WindowInteropHelper(this).Handle;
        void Move(Point point)
        {
            var pixel=(source?.CompositionTarget?.TransformToDevice??Matrix.Identity).Transform(point);
            SetWindowPos(handle,IntPtr.Zero,(int)Math.Round(pixel.X),(int)Math.Round(pixel.Y),0,0,0x0015);
        }
        _monitorName=Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).DeviceName;
        void Finish()
        {
            IsSnapping=false;Move(target);DockChanged?.Invoke(this,EventArgs.Empty);
            _= _positionStore.SaveAsync(new(target.X,target.Y,true,true,Corner,_monitorName,Dock.Edge,Dock.Offset));
            RestoreMoveCache();RefreshView();
        }
        if(!animate || _app.Settings.ReduceMotion){Finish();return;}
        IsSnapping=true;
        var duration=TimeSpan.FromMilliseconds(110);
        var watch=System.Diagnostics.Stopwatch.StartNew();
        EventHandler? frame=null;
        frame=(_,_)=>
        {
            var progress=Math.Min(1,watch.Elapsed.TotalMilliseconds/duration.TotalMilliseconds);
            var point=WindowDocking.GlidePoint(from,target,new System.Windows.Vector(),progress,duration.TotalSeconds);
            Move(point);
            if(progress<1)return;
            CompositionTarget.Rendering-=frame;_snapFrame=null;Finish();
        };
        _snapFrame=frame;CompositionTarget.Rendering+=frame;
    }
    private void StopSnap(bool resumeFeedback=true)
    {
        if(_snapFrame is not null){CompositionTarget.Rendering-=_snapFrame;_snapFrame=null;}
        IsSnapping=false;
        if(resumeFeedback){RestoreMoveCache();}
    }
    private void RestoreMoveCache()
    {
        if(!ReferenceEquals(_surface.CacheMode,_moveCache))return;
        _surface.CacheMode=_cacheBeforeMove;_cacheBeforeMove=null;
    }
    private void DragStart(object sender,MouseButtonEventArgs e)
    {
        CodexThreadLink? link=null;
        for(var node=e.OriginalSource as DependencyObject;node is not null;node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if(node is System.Windows.Controls.Primitives.ButtonBase || node is MenuItem)return;
            if(node is FrameworkElement{Tag:CodexThreadLink target})link=target;
        }
        if(e.LeftButton!=MouseButtonState.Pressed)return;
        if(link is not null)
        {
            if(e.ClickCount==2){_taskDragStart=null;if(!CodexTaskNavigation.Open(link.ThreadId))_working.Text=Localization.Pick("无法打开 Codex 对话","Unable to open Codex conversation");e.Handled=true;}
            else _taskDragStart=e.GetPosition(this);
            return;
        }
        BeginWindowDrag();
    }
    private void BeginWindowDrag()
    {
        StopSnap(resumeFeedback:false);
        _trackingDrag=true;_cacheBeforeMove=_surface.CacheMode;_surface.CacheMode=_moveCache;
        
        var hasOrigin=GetCursorPos(out var origin);
        var moved=false;
        try{DragMove();moved=true;}finally{_trackingDrag=false;if(!moved){RestoreMoveCache();}}
        var travel=0d;
        if(hasOrigin && GetCursorPos(out var released))
            travel=(PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice??Matrix.Identity)
                .Transform(new System.Windows.Vector(released.X-origin.X,released.Y-origin.Y)).Length;
        SnapToEdge(WindowDocking.PredictEdge(WorkAreaFor(this),new Rect(Left,Top,ActualWidth,ActualHeight),new System.Windows.Vector(),Dock.Edge,travel),releaseVelocity:new System.Windows.Vector());
    }
    private void UpdateExpandIcon()
    {
        var icon=PreviewActionGlyph("M6 9l6 6 6-6",_expand);icon.Width=icon.Height=20;
        ((System.Windows.Shapes.Path)((Canvas)icon.Child).Children[0]).StrokeThickness=1.75;_expand.Content=icon;
    }
    private void StyleExpandButton()
    {
        _expand.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
  <Border x:Name="Face" CornerRadius="14" Background="{DynamicResource MiniExpandSurface}" BorderBrush="Transparent" BorderThickness="1">
    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Background" Value="{DynamicResource TabSelected}"/><Setter Property="Foreground" Value="{DynamicResource AccentInk}"/></Trigger>
    <Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".65"/></Trigger>
    <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{DynamicResource AccentInk}"/></Trigger>
    <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value=".4"/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>
""");
    }
    private static Viewbox PreviewActionGlyph(string geometry,Button owner)
    {
        var path=new System.Windows.Shapes.Path{Data=Geometry.Parse(geometry),StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        path.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,new System.Windows.Data.Binding(nameof(Foreground)){Source=owner});
        var canvas=new Canvas{Width=24,Height=24,IsHitTestVisible=false};canvas.Children.Add(path);return new Viewbox{Width=18,Height=18,Child=canvas,IsHitTestVisible=false};
    }
    private async void Refresh_Click(object sender,RoutedEventArgs e)
    {
        if(!_refresh.IsEnabled)return;_refresh.IsEnabled=false;
        var rotation=new RotateTransform();((FrameworkElement)_refresh.Content).RenderTransformOrigin=new Point(.5,.5);((FrameworkElement)_refresh.Content).RenderTransform=rotation;
        if(!_app.Settings.ReduceMotion)rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(850)){RepeatBehavior=RepeatBehavior.Forever});
        try{await _monitor.RefreshFromTrayAsync();RefreshView();}
        finally{rotation.BeginAnimation(RotateTransform.AngleProperty,null);_refresh.IsEnabled=true;}
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd,IntPtr insertAfter,int x,int y,int width,int height,uint flags);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorPoint {public int X;public int Y;}
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);
    public static Rect WorkAreaFor(Window window)
    {
        var hwnd=new System.Windows.Interop.WindowInteropHelper(window).Handle;
        var area=Forms.Screen.FromHandle(hwnd).WorkingArea;
        var transform=PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice??Matrix.Identity;
        var first=transform.Transform(new Point(area.Left,area.Top));var last=transform.Transform(new Point(area.Right,area.Bottom));
        return new Rect(first,last);
    }
    public void RefreshView()
    {
        if(_trackingDrag || IsSnapping)return;
        if(!IsVisible){RefreshCompletionToast();return;}
        RefreshAppearance();
        var snapshot=_monitor.ViewModel.LatestSnapshot;var now=DateTimeOffset.UtcNow;
        var pro=QuotaDisplayPolicy.IsPro(snapshot);
        
        if(_pro!=pro){_pro=pro;LiveWindowFeedback.ClearDrop(_drop);LiveWindowFeedback.ClearDrop(_fiveDrop);}
        _fiveHourModule.Visibility=pro ? Visibility.Collapsed : Visibility.Visible;
        _fiveHourTile!.Visibility=pro ? Visibility.Collapsed : Visibility.Visible;
        _fiveHourColumn.Width=pro ? new GridLength(0) : new GridLength(1,GridUnitType.Star);
        _weeklyModule.Margin=pro ? new Thickness(0) : new Thickness(0,0,16,0);
        var weekly=snapshot?.Weekly;var five=pro ? null : snapshot?.FiveHour;
        var stale=weekly is null || snapshot is null || snapshot.RefreshFailed || QuotaSnapshot.GetFreshness(snapshot.WeeklyObservedAt??snapshot.CapturedAt,now)!=DataFreshness.Fresh;
        var color=stale ? Color.FromRgb(135,142,151) : weekly?.RemainingPercent<=10 ? Color.FromRgb(208,66,66) : weekly?.RemainingPercent<=30 ? Color.FromRgb(180,126,24) : Color.FromRgb(22,150,123);
        var sameAccount=_previousAccount==snapshot?.AccountScope;
        var liveChange=_hasVisibleBaseline && snapshot is not null && now-snapshot.CapturedAt<TimeSpan.FromSeconds(10);_hasVisibleBaseline=true;
        LiveWindowFeedback.ExpireDrop(_drop,now);LiveWindowFeedback.ExpireDrop(_fiveDrop,now);
        if(weekly is not null && liveChange && !stale && sameAccount && _previousWeekly is { } oldWeekly && weekly.ResetsAt==oldWeekly.ResetsAt && weekly.RemainingPercent!=oldWeekly.RemainingPercent)
            LiveWindowFeedback.Roll(_weekly,oldWeekly.RemainingPercent,weekly.RemainingPercent,value=>value.ToString("F1",System.Globalization.CultureInfo.InvariantCulture)+"%",$"{weekly.RemainingPercent}%",_app.Settings.ReduceMotion);
        else _weekly.Text=weekly is null ? "—" : $"{weekly.RemainingPercent}%";
        _weekly.Foreground=stale || weekly?.RemainingPercent<=30 ? new SolidColorBrush(color) : _dark==true ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(23,33,39));
        if(!stale && weekly?.RemainingPercent>10)_weekly.Foreground=(System.Windows.Media.Brush)Resources["GlassInk"];
        var creditBalance=snapshot?.ExtraCredits?.Balance;
        var showCredits=weekly?.RemainingPercent==0 && creditBalance is >0;
        if(_showingCredits!=showCredits){LiveWindowFeedback.ClearDrop(_drop);_showingCredits=showCredits;}
        _weeklyLabel.Text=showCredits ? Localization.Pick("积分余额","Credits remaining") : "";
        _weeklyLabel.Visibility=showCredits ? Visibility.Visible : Visibility.Collapsed;
        _weeklyTrack.Visibility=showCredits ? Visibility.Collapsed : Visibility.Visible;
        if(showCredits)
        {
            var text=creditBalance!.Value.ToString("0.##",System.Globalization.CultureInfo.CurrentCulture);
            _weekly.FontSize=text.Length>8 ? 18 : 22;
            var at=snapshot?.ExtraCreditsObservedAt;var fresh=at is {} creditAt && now-creditAt<TimeSpan.FromSeconds(10);
            if(liveChange && sameAccount && fresh && _previousCredits is {} before && before!=creditBalance)
                LiveWindowFeedback.Roll(_weekly,(double)before,(double)creditBalance.Value,value=>value.ToString("0.##",System.Globalization.CultureInfo.CurrentCulture),text,_app.Settings.ReduceMotion);
            else _weekly.Text=text;
            _weekly.Foreground=new SolidColorBrush(Color.FromRgb(22,150,123));
            if(liveChange && sameAccount && fresh && _previousCredits is {} prior && prior>creditBalance)
                LiveWindowFeedback.DropCredits(_drop,prior,creditBalance.Value,_app.Settings.ReduceMotion);
            _weekly.ToolTip=QuotaBalanceDisplay.Details(snapshot);
        }
        else {_weekly.FontSize=21;_weekly.ToolTip=null;}
        _previousCredits=creditBalance;
        _weeklyTrack.Value=weekly?.RemainingPercent??0;_weeklyTrack.Foreground=new SolidColorBrush(color);
        if(five is not null && liveChange && !stale && sameAccount && _previousFive is { } oldFive && five.ResetsAt==oldFive.ResetsAt && five.RemainingPercent!=oldFive.RemainingPercent)
            LiveWindowFeedback.Roll(_fiveHour,oldFive.RemainingPercent,five.RemainingPercent,value=>value.ToString("F1",System.Globalization.CultureInfo.InvariantCulture)+"%",$"{five.RemainingPercent}%",_app.Settings.ReduceMotion);
        else _fiveHour.Text=five is null ? "—" : $"{five.RemainingPercent}%";
        _fiveHourTrack.Value=five?.RemainingPercent??0;_fiveHourTrack.Foreground=new SolidColorBrush(stale ? Color.FromRgb(135,142,151) : five?.RemainingPercent<=10 ? Color.FromRgb(208,66,66) : five?.RemainingPercent<=30 ? Color.FromRgb(180,126,24) : Color.FromRgb(22,150,123));
        _fiveHour.Foreground=stale || five?.RemainingPercent<=30 ? _fiveHourTrack.Foreground : _dark==true ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(23,33,39));
        _reset.Text=weekly is null ? Localization.Pick("等待 Codex 额度数据","Waiting for Codex quota") : ResetCountdown.Format(weekly.ResetsAt,now,Localization.IsChinese)+Localization.Pick("后重置"," until reset");
        _reset.ToolTip=weekly is null ? Localization.Pick("接口未提供周额度","Weekly quota not provided") : $"{weekly.ResetsAt.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm:ss}";
        UpdateStatus(_monitor.ViewModel.WorkingTaskCount,stale);
        UpdateTasks(_monitor.ViewModel.ActiveConversations);
        RefreshCompletionToast();
        if(!showCredits && liveChange && !stale && _previousAccount==snapshot?.AccountScope && weekly is not null && _previousWeekly is { } previous && weekly.ResetsAt==previous.ResetsAt && weekly.RemainingPercent<previous.RemainingPercent)
            LiveWindowFeedback.Drop(_weekly,_drop,previous.RemainingPercent,weekly.RemainingPercent,_app.Settings.ReduceMotion,Localization.Pick("周","Week"),false);
        if(liveChange && !stale && _previousAccount==snapshot?.AccountScope && five is not null && _previousFive is {} previousFive && five.ResetsAt==previousFive.ResetsAt && five.RemainingPercent<previousFive.RemainingPercent)
        {
            LiveWindowFeedback.Drop(_fiveHour,_fiveDrop,previousFive.RemainingPercent,five.RemainingPercent,_app.Settings.ReduceMotion,"5h",false);
        }
        _previousWeekly=weekly;_previousFive=five;_previousAccount=snapshot?.AccountScope;
        _updated.Text=snapshot is null ? Localization.Pick("读取中","Loading") : stale ? Localization.Pick("待更新","Stale") : Localization.Pick($"同步 {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):HH:mm}",$"Sync {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):HH:mm}");
        _updated.ToolTip=snapshot is null ? Localization.Pick("尚未读取","Not read yet") : Localization.Pick($"更新于 {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm:ss}",$"Updated {snapshot.CapturedAt.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm:ss}");
    }

    private void RefreshAppearance()
    {
        var dark=GlassAppearance.IsDark;
        if(_dark==dark)return;
        _dark=dark;
        Foreground=dark ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(32,33,36));_expand.Foreground=_refresh.Foreground=_hide.Foreground=Foreground;
        GlassAppearance.Refresh(this);
        var muted=new SolidColorBrush(dark ? Color.FromRgb(174,190,201) : Color.FromRgb(91,108,120));
        Resources["MiniTaskInk"]=new SolidColorBrush(dark ? Color.FromRgb(218,225,214) : Color.FromRgb(65,75,94));
        Resources["MiniExpandSurface"]=new SolidColorBrush(dark ? Color.FromRgb(48,56,51) : Color.FromRgb(237,241,249));
        Resources["MiniMuted"]=muted;Resources["MiniTimerSurface"]=new SolidColorBrush(dark ? Color.FromArgb(34,255,255,255) : Color.FromArgb(110,255,255,255));
        _reset.Foreground=_updated.Foreground=_weeklyLabel.Foreground=_fiveHourLabel.Foreground=muted;
        _weeklyTrack.Background=_fiveHourTrack.Background=new SolidColorBrush(dark ? Color.FromArgb(44,192,216,229) : Color.FromArgb(45,66,94,111));
        _taskModule.Padding=new Thickness(12,7,12,7);_taskModule.Margin=new Thickness(0);_taskScroll.MaxHeight=150;
        foreach(var tile in new[]{_weeklyTile,_fiveHourTile})if(tile is not null){tile.Background=Brushes.Transparent;tile.BorderThickness=new Thickness(0);tile.Padding=new Thickness(0);tile.Margin=new Thickness(0);tile.Effect=null;}
        {
            _surface.Background=(System.Windows.Media.Brush)Resources["GlassSurface"];_surface.CornerRadius=new CornerRadius(13);_surface.Padding=new Thickness(0);_surface.BorderBrush=new SolidColorBrush(dark ? Color.FromRgb(86,97,114) : Color.FromRgb(197,205,216));_surface.BorderThickness=new Thickness(1);
            _quotaModule.Background=_taskModule.Background=Brushes.Transparent;_quotaModule.CornerRadius=_taskModule.CornerRadius=new CornerRadius(0);
            _quotaModule.Padding=new Thickness(12,7,10,7);_taskModule.Padding=new Thickness(12,7,12,7);_taskModule.Margin=new Thickness(0);
            _taskModule.BorderThickness=new Thickness(0,1,0,0);_taskModule.SetResourceReference(Border.BorderBrushProperty,"GlassLine");
            _refresh.Background=_hide.Background=Brushes.Transparent;
        }
        _taskViews.Clear();_lastTokens.Clear();
    }

    private void UpdateStatus(int count,bool offline)
    {
        var working=!offline && count>0;
        var label=offline ? Localization.Pick("离线","Offline") : working ? Localization.Pick("工作中","Working") : Localization.Pick("空闲","Idle");
        _statusBadge.ToolTip=offline ? Localization.Pick("无法读取最新额度，保留上次记录。","Latest quota is unavailable; showing the last observation.") : working ? Localization.Pick($"{count} 个任务正在运行，详情见下方",$"{count} running tasks, listed below") : label;
        _statusBadge.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,label);_statusCount.Text=label;
        _statusCount.Foreground=offline ? Brushes.Gray : working ? (_dark==true ? Brushes.MediumSpringGreen : Brushes.SeaGreen) : (System.Windows.Media.Brush)Resources["GlassInk"];
    }

    private void UpdateTasks(IReadOnlyList<ConversationUsage> active)
    {
        var visibleCount=Math.Max(active.Count,_monitor.ViewModel.WorkingTaskCount>0 ? 1 : 0);
        _taskModule.Visibility=visibleCount>0 ? Visibility.Visible : Visibility.Collapsed;
        _taskScroll.Visibility=visibleCount>0 ? Visibility.Visible : Visibility.Collapsed;
        _working.Visibility=Visibility.Collapsed;
        var idle=visibleCount==0;
        var width=idle ? 264d : 336d;
        _quotaModule.Padding=idle ? new Thickness(12,4,10,4) : new Thickness(12,7,10,7);
        _reset.Margin=new Thickness(0,idle ? 1 : 5,0,0);
        _quotaModule.Height=idle ? (_pro==true ? 52 : 72) : (_pro==true ? 60 : 80);
        if(_showingCredits)_weeklyLabel.Text=idle ? Localization.Pick("积分","credits") : Localization.Pick("积分余额","Credits remaining");
        var height=_quotaModule.Height+(visibleCount>0 ? 14+Math.Min(3,visibleCount)*50 : 0);
        if(Math.Abs(Height-height)>.5 || Math.Abs(Width-width)>.5)
        {
            Width=width;Height=height;
            if(IsVisible)
            {
                var point=WindowDocking.EdgePosition(WorkAreaFor(this),Width,Height,Dock);
                Left=point.X;Top=point.Y;DockChanged?.Invoke(this,EventArgs.Empty);
            }
            _toast?.Position();
        }
        if(active.Count==0)
        {
            
            if(visibleCount>0 && (_taskRows.Children.Count!=1 || _taskViews.Count>0)){_taskViews.Clear();_lastTokens.Clear();_taskRows.Children.Clear();_taskRows.Children.Add(new TextBlock{Text=Localization.Pick("正在工作 · 等待 Codex 写入 Token","Working · waiting for Codex token record"),FontSize=11,Margin=new Thickness(0,12,0,0)});}
            else if(visibleCount==0){_taskRows.Children.Clear();_taskViews.Clear();_lastTokens.Clear();}
            return;
        }
        if(_taskViews.Count!=active.Count || active.Any(c=>!_taskViews.ContainsKey(c.Key)))
        {
            _taskRows.Children.Clear();_taskViews.Clear();_lastTokens.Clear();
            foreach(var conversation in active)
            {
                var row=new StackPanel{Height=50,Background=Brushes.Transparent,Tag=new CodexThreadLink(conversation.Session.SessionId),ToolTip=Localization.Pick("双击在 Codex 中打开此任务","Double-click to open this task in Codex")};
                var title=new TextBlock{FontSize=12,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,0,10,0)};
                var elapsed=new TextBlock{FontSize=12,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Right};elapsed.SetResourceReference(TextBlock.ForegroundProperty,"MiniMuted");
                var heading=new Grid();heading.ColumnDefinitions.Add(new());heading.ColumnDefinitions.Add(new(){Width=GridLength.Auto});heading.Children.Add(title);Grid.SetColumn(elapsed,1);heading.Children.Add(elapsed);row.Children.Add(heading);
                var amount=new TextBlock{FontSize=12,FontWeight=FontWeights.Medium};amount.SetResourceReference(TextBlock.ForegroundProperty,"AccentInk");
                var speed=new TextBlock{FontSize=13,FontWeight=FontWeights.Medium};speed.SetResourceReference(TextBlock.ForegroundProperty,"MiniTaskInk");
                var parts=new TextBlock{FontSize=13,Margin=new Thickness(5,0,0,0)};parts.SetResourceReference(TextBlock.ForegroundProperty,"MiniTaskInk");
                var data=new Grid{Margin=new Thickness(0,4,0,0)};data.ColumnDefinitions.Add(new());data.ColumnDefinitions.Add(new(){Width=GridLength.Auto});data.Children.Add(amount);var right=new StackPanel{Orientation=Orientation.Horizontal};right.Children.Add(speed);right.Children.Add(parts);Grid.SetColumn(right,1);data.Children.Add(right);row.Children.Add(data);
                var bar=new ProgressBar{Height=3,MinHeight=3,Maximum=100,Margin=new Thickness(0,5,0,0),Background=new SolidColorBrush(Color.FromRgb(237,239,232)),Foreground=new SolidColorBrush(Color.FromRgb(130,147,183)),BorderThickness=new Thickness(0)};row.Children.Add(bar);
                _taskRows.Children.Add(row);_taskViews[conversation.Key]=(title,amount,bar,parts,elapsed,speed);
            }
            _taskScroll.ScrollToTop();
        }
        foreach(var conversation in active)
        {
            var view=_taskViews[conversation.Key];view.Title.Text=conversation.Title;view.Title.ToolTip=conversation.Title;
            var text=conversation.HasRecords ? NumberDisplay.Compact(conversation.Tokens)+" Token" : Localization.Pick("等待记录","Waiting");
            if(_lastTokens.TryGetValue(conversation.Key,out var previous) && previous>0 && previous!=conversation.Tokens && conversation.HasRecords)
                LiveWindowFeedback.Roll(view.Amount,previous,conversation.Tokens,value=>NumberDisplay.Compact((long)Math.Round(value))+" Token",text,_app.Settings.ReduceMotion);
            else view.Amount.Text=text;
            _lastTokens[conversation.Key]=conversation.Tokens;
            view.Cache.Value=conversation.CacheHitPercent??0;
            view.Parts.Text=conversation.CacheHitPercent is {} hit
                ? Localization.Pick($"· 缓存 {hit:F0}%",$"· Cache {hit:F0}%")
                : Localization.Pick("· 缓存 —","· Cache —");
            view.Parts.ToolTip=Localization.Pick($"输入 {NumberDisplay.Format(conversation.InputTokens)} · 命中 {NumberDisplay.Format(conversation.CachedInputTokens)}",$"Input {NumberDisplay.Format(conversation.InputTokens)} · cached {NumberDisplay.Format(conversation.CachedInputTokens)}");
            var duration=DateTimeOffset.UtcNow-conversation.Session.StartedAt;
            if(duration<TimeSpan.Zero)duration=TimeSpan.Zero;
            var time=duration.TotalHours>=1 ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}" : $"{duration.Minutes:00}:{duration.Seconds:00}";
            view.Elapsed.Text=time;
            view.Elapsed.ToolTip=Localization.Pick($"本轮已工作 {time}",$"Working for {time}");
            view.Speed.Text=conversation.OutputRate(DateTimeOffset.UtcNow) is { } rate ? $"{rate:0.0} /s" : conversation.HasRecords ? "— /s" : "— /s";
            view.Speed.ToolTip=conversation.Model+"\n"+Localization.Pick("主任务已记录输出Token÷从任务开始到最新有效记录的时长（完成后用结束时长），扣除已记录工具等待；有首Token时间时扣除首次等待。第一条有效记录即可显示，包含推理输出，不叠加并行子任务速率。数据未写入时不能提前读取；不是逐Token瞬时生成速度。","Recorded primary output divided by task time through the latest valid record, or completion. Excludes recorded tool waits and initial token wait when available. One valid record is enough. Includes reasoning; parallel subagent rates are not added. Unwritten data cannot be read early. Not instantaneous token-stream speed.");
        }
    }

    private bool _showingModelMismatch;
    private void RefreshCompletionToast()
    {
        var conversations=_monitor.ViewModel.Conversations;
        var pending=_monitor.ViewModel.PendingConversations;
        var warnings=_monitor.ViewModel.PendingModelMismatches;
        if(!_app.Settings.ReceiptEnabled){_toast?.CancelPrint();pending.Clear();warnings.Clear();return;}
        if(_app.IsMainWindowHiddenByUser && _app.Settings.ReceiptHideWithWidget && _app.Settings.ReceiptSeconds!=0){_toast?.CancelPrint();return;}
        if(_receiptBatchMuted)
        {
            pending.Clear();warnings.Clear();
            if(_monitor.ViewModel.ActiveConversations.Count==0 && _monitor.ViewModel.WorkingTaskCount==0)_receiptBatchMuted=false;
            return;
        }
        if(pending.Count==0 && warnings.Count==0)return;
        // Finish the visible receipt before changing its kind.
        if(_toast?.IsVisible!=true)_showingModelMismatch=warnings.Count>0;
        var current=pending.Count>0 ? conversations.FirstOrDefault(c=>c.Key==pending.Peek().Key && c.ReadyForReceipt)??pending.Peek() : null;
        if(!_showingModelMismatch && current?.ReadyForReceipt!=true)return;
        if(_toast is null)
        {
            _toast=new ConversationToastWindow(this,_app.Settings.ReduceMotion);
            _toast.Dismissed+=(_,_)=>{if(_showingModelMismatch){if(warnings.Count>0)warnings.Dequeue();}else if(pending.Count>0)pending.Dequeue();RefreshCompletionToast();};
            _toast.StopBatchRequested+=(_,_)=>{_receiptBatchMuted=true;pending.Clear();warnings.Clear();_toast.Dismiss();};
        }
        if(_showingModelMismatch && warnings.Count>0)_toast.PresentMismatch(warnings.Peek());
        else if(current is not null)_toast.Present(current,pending.Count);
    }
    internal bool HasVisibleReceipt=>_toast?.IsVisible==true;
    public bool ReceiptBatchMuted=>_receiptBatchMuted;
    public void SetReceiptBatchMuted(bool muted){_receiptBatchMuted=muted;if(muted){_toast?.CancelPrint();_monitor.ViewModel.PendingConversations.Clear();_monitor.ViewModel.PendingModelMismatches.Clear();}}
    public void HideReceiptWithWidget(){if(_app.Settings.ReceiptHideWithWidget && _app.Settings.ReceiptSeconds!=0)_toast?.CancelPrint();}
}


