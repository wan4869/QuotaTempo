using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using Button=System.Windows.Controls.Button;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Point=System.Windows.Point;
using Panel=System.Windows.Controls.Panel;
using FontFamily=System.Windows.Media.FontFamily;
using Size=System.Windows.Size;
namespace CodexGuardian.App;
public sealed class ConversationToastWindow : Window
{
    private readonly MiniQuotaWindow _anchor;
    private readonly Canvas _feed=new(){ClipToBounds=true};
    private readonly Canvas _tearLayer=new(){IsHitTestVisible=false};
    private readonly Border _sheet;
    private readonly Button _close;
    private readonly TextBlock _title=new(){FontSize=14,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,LineHeight=20,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,MaxHeight=40};
    private readonly TextBlock _amount=new(){FontSize=25,FontWeight=FontWeights.Bold,HorizontalAlignment=System.Windows.HorizontalAlignment.Left};
    private readonly TextBlock _receiptDate=new(){FontSize=10,TextAlignment=TextAlignment.Center,Margin=new Thickness(0,9,0,18)};
    private readonly TextBlock _effort=new(),_io=new(),_speed=new();
    private readonly System.Windows.Controls.ProgressBar _cacheBar=new(){Height=3,Minimum=0,Maximum=100,BorderThickness=new Thickness(0),Margin=new Thickness(0,9,0,9)};
    private readonly TextBlock _heading=new(){FontSize=11,HorizontalAlignment=System.Windows.HorizontalAlignment.Center,Margin=new Thickness(0,4,0,5)};
    private readonly StackPanel _usageBody=new();
    private readonly StackPanel _warningBody=new(){Visibility=Visibility.Collapsed};
    private readonly TextBlock _requested=new(),_returned=new();
    private readonly TextBlock _model=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,LineHeight=16,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,MaxHeight=32,TextTrimming=TextTrimming.CharacterEllipsis};
    private readonly TextBlock _input=new();private readonly TextBlock _output=new();
    private readonly TextBlock _cache=new();private readonly TextBlock _miss=new();private readonly TextBlock _elapsed=new();
    private readonly TextBlock _consumed=new();private readonly TextBlock _weekly=new();private readonly TextBlock _fiveHour=new();private readonly TextBlock _reset=new();
    private readonly TextBlock _value=new(){FontWeight=FontWeights.SemiBold};
    private readonly TextBlock _stamp=new(){FontSize=10,LineHeight=14,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,TextWrapping=TextWrapping.Wrap};
    private readonly Button _stopBatch;
    private const double TearDurationMs=1600;
    private readonly System.Windows.Threading.DispatcherTimer _dismissTimer=new();
    private bool _dismissing;private string? _key;private Point? _pointerStart;private bool _printing;
    private QuotaSnapshot? _printedSnapshot;private DateTimeOffset _printedAt;
    private QuotaSnapshot? _quotaSnapshot;
    private TokenUsageReport? _quotaReport;
    private int _duration=-1;
    private AnimationClock? _printClock;
    private AnimationClock? _tearClock;
    private double _printFinish;
    public event EventHandler? Dismissed;
    public event EventHandler? StopBatchRequested;
    private static GuardianSettings Settings=>(System.Windows.Application.Current as App)?.Settings??new();
    private static readonly System.Media.SoundPlayer FeedSound=new(System.IO.Path.Combine(AppContext.BaseDirectory,"Assets","receipt-feed.wav"));
    public ConversationToastWindow(MiniQuotaWindow anchor,bool reduceMotion)
    {
        _anchor=anchor;Title=Localization.Pick("本轮用量小票","Turn usage receipt");Width=301;Height=570;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Background=Brushes.Transparent;ShowInTaskbar=false;ShowActivated=false;Topmost=true;UseLayoutRounding=true;SnapsToDevicePixels=true;
        FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");FontSize=11;Foreground=new SolidColorBrush(Color.FromRgb(24,27,27));System.Windows.Documents.Typography.SetNumeralAlignment(this,FontNumeralAlignment.Tabular);
        var body=new StackPanel{Margin=new Thickness(23,22,23,24)};
        var heading=new Grid();_heading.FontSize=17;_heading.FontWeight=FontWeights.Bold;_heading.Text="QuotaTempo";heading.Children.Add(_heading);
        _close=new Button{Background=Brushes.Transparent,BorderThickness=new Thickness(0),HorizontalAlignment=System.Windows.HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top};AutoPausePanel.StyleButton(_close);FluentIcons.Set(_close,"close",Localization.Pick("关闭小票","Close receipt"));_close.Width=_close.Height=22;_close.Padding=new Thickness(1);_close.Margin=new Thickness(0,-10,-12,0);_close.Click+=(_,_)=>Dismiss();heading.Children.Add(_close);body.Children.Add(heading);body.Children.Add(_receiptDate);
        _title.FontSize=16;_title.FontWeight=FontWeights.SemiBold;_title.TextAlignment=TextAlignment.Left;_title.Margin=new Thickness(0,0,0,4);body.Children.Add(_title);body.Children.Add(_usageBody);
        AddRule(_usageBody);AddRow(_usageBody,"调用模型",_model);AddRow(_usageBody,Localization.Pick("推理档位","Reasoning effort"),_effort);AddRule(_usageBody);
        var tokenHead=new Grid();tokenHead.ColumnDefinitions.Add(new());tokenHead.ColumnDefinitions.Add(new(){Width=GridLength.Auto});tokenHead.Children.Add(new TextBlock{Text="Token",FontSize=12});var callLabel=new TextBlock{Text=Localization.Pick("本次调用","This turn"),FontSize=11};Grid.SetColumn(callLabel,1);tokenHead.Children.Add(callLabel);_usageBody.Children.Add(tokenHead);_amount.Margin=new Thickness(0,7,0,11);_usageBody.Children.Add(_amount);
        AddRow(_usageBody,Localization.Pick("输入 / 输出","Input / output"),_io);AddRow(_usageBody,Localization.Pick("缓存命中","Cache hits"),_cache);_cacheBar.Foreground=new SolidColorBrush(Color.FromRgb(148,169,125));_cacheBar.Background=new SolidColorBrush(Color.FromRgb(237,239,232));_usageBody.Children.Add(_cacheBar);
        AddRow(_usageBody,Localization.Pick("输出速度","Output speed"),_speed);AddRow(_usageBody,Localization.Pick("API 参考金额","API estimate"),_value);AddRule(_usageBody);
        AddRow(_usageBody,Localization.Pick("本次消耗 · 周额度","Turn · weekly quota"),_consumed);AddRow(_usageBody,Localization.Pick("本周剩余","Weekly remaining"),_weekly);AddRow(_usageBody,Localization.Pick("5 小时剩余","5-hour remaining"),_fiveHour);_usageBody.Children.Add(new TextBlock{Text=Localization.Pick("本次额度为估算值","Turn quota is estimated"),FontSize=9,Foreground=Brushes.Gray,Margin=new Thickness(0,5,0,0)});AddRule(_usageBody);
        AddRow(_warningBody,Localization.Pick("原指定模型","Requested model"),_requested);AddRow(_warningBody,Localization.Pick("返回模型","Returned model"),_returned);_warningBody.Children.Add(new TextBlock{Text=Localization.Pick("标识不一致，请核查；不能据此证明服务端更换了模型。","IDs differ; this is not proof of a server-side substitution."),TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(0,10,0,4)});body.Children.Add(_warningBody);
        _stamp.TextAlignment=TextAlignment.Left;_stamp.FontSize=10;_stamp.Foreground=new SolidColorBrush(Color.FromRgb(139,145,124));body.Children.Add(_stamp);
        _sheet=new Border{Width=285,Background=new SolidColorBrush(Color.FromRgb(255,254,250)),Child=body,BorderBrush=new SolidColorBrush(Color.FromRgb(218,214,201)),BorderThickness=new Thickness(.5)};_feed.Children.Add(_sheet);_feed.Children.Add(_tearLayer);
        _sheet.MouseLeftButtonDown+=(_,e)=>_pointerStart=e.GetPosition(this);
        _sheet.MouseLeftButtonUp+=(_,e)=>{if(_pointerStart is null)return;_pointerStart=null;Dismiss();e.Handled=true;};
        var surface=new Border{Margin=new Thickness(4),Child=_feed};
        _stopBatch=new Button{Content=Localization.Pick("本轮不再打印","Stop this batch"),Height=28,MinHeight=0,FontSize=12,FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"),Margin=new Thickness(8,4,8,4),Padding=new Thickness(8,2,8,2),Background=new SolidColorBrush(Color.FromRgb(243,246,245)),Foreground=new SolidColorBrush(Color.FromRgb(57,102,78)),BorderBrush=new SolidColorBrush(Color.FromRgb(224,228,230)),BorderThickness=new Thickness(1),Cursor=System.Windows.Input.Cursors.Hand,
            ToolTip=Localization.Pick("停止本轮待打印小票；下一轮任务开始后恢复。","Stop queued receipts for this batch; resumes with the next batch.")};
        _stopBatch.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button"><Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="6" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Background" Value="#E8EEE1"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value=".7"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#28764F"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");
        _stopBatch.Click+=(_,e)=>{e.Handled=true;StopBatchRequested?.Invoke(this,EventArgs.Empty);};
        var outer=new Grid();outer.RowDefinitions.Add(new RowDefinition());outer.RowDefinitions.Add(new RowDefinition{Height=new GridLength(36)});
        outer.Children.Add(surface);Grid.SetRow(_stopBatch,1);outer.Children.Add(_stopBatch);Content=outer;
        SizeChanged+=(_,_)=>{if(!_printing && !_dismissing)LayoutSheet();};
        _dismissTimer.Tick+=(_,_)=>{_dismissTimer.Stop();if(Settings.ReceiptSeconds>0 && IsVisible && !_printing && !_dismissing && !IsMouseOver)Dismiss();};IsVisibleChanged+=(_,_)=>{if(!IsVisible){_dismissTimer.Stop();StopPrintAnimation();_printing=false;}};
        MouseEnter+=(_,_)=>_dismissTimer.Stop();MouseLeave+=(_,_)=>{_pointerStart=null;ArmAutoDismiss();};
        MouseMove+=(_,e)=>{if(Settings.ReceiptSeconds>0 && e.LeftButton==MouseButtonState.Pressed && _pointerStart is { } start && IsOutwardSwipe(DockEdge.Right,e.GetPosition(this)-start))Dismiss();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape && Settings.ReceiptSeconds>0){Dismiss();e.Handled=true;}};
    }
    private static void AddRule(Panel panel)=>panel.Children.Add(new Line{X1=0,X2=238,Y1=1,Y2=1,Stroke=new SolidColorBrush(Color.FromRgb(226,231,227)),StrokeThickness=1,Margin=new Thickness(0,14,0,14)});
    private static void AddRow(Panel panel,string label,TextBlock value)
    {
        var row=new Grid{Margin=new Thickness(0,2,0,2),MinHeight=16};row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(123)});row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock{Text=label,FontSize=12,LineHeight=20,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Top,Padding=new Thickness(0,0,6,0)});
        value.FontSize=12;value.LineHeight=20;value.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;value.VerticalAlignment=VerticalAlignment.Top;value.TextWrapping=TextWrapping.Wrap;value.TextAlignment=TextAlignment.Right;
        Grid.SetColumn(value,1);row.Children.Add(value);panel.Children.Add(row);
    }
    public static bool IsOutwardSwipe(DockEdge edge,Vector delta)=>edge switch{DockEdge.Left=>-delta.X>=36 && -delta.X>Math.Abs(delta.Y),DockEdge.Right=>delta.X>=36 && delta.X>Math.Abs(delta.Y),DockEdge.Top=>-delta.Y>=36 && -delta.Y>Math.Abs(delta.X),_=>delta.Y>=36 && delta.Y>Math.Abs(delta.X)};
    public void Present(ConversationUsage usage,int pending)
    {
        if(_dismissing || !Settings.ReceiptEnabled || !usage.ReadyForReceipt)return;
        _heading.Text="QuotaTempo";_usageBody.Visibility=Visibility.Visible;_warningBody.Visibility=Visibility.Collapsed;
        var changed=_key!=usage.Key;_key=usage.Key;
        if(changed){_printedAt=DateTimeOffset.UtcNow;_printedSnapshot=(System.Windows.Application.Current?.MainWindow as MainWindow)?.ViewModel.LatestSnapshot;_quotaSnapshot=null;_quotaReport=null;_consumed.Text="正在计算…";}
        _title.Text=usage.Title;_title.ToolTip=usage.Title;_amount.Text=usage.HasRecords ? NumberDisplay.Format(usage.Tokens) : "—";
        _model.Text=usage.Rows.Count==0 ? usage.Model : string.Join(" / ",usage.Rows.Select(row=>row.Model).Distinct());
        if(usage.SpeedMode is { } mode)_model.Text+=mode=="ultrafast" ? " · Ultrafast 模式" : " · Fast 模式";
        _model.ToolTip=_model.Text;_effort.Text=string.Join(" / ",usage.Rows.Select(row=>row.Effort is "" or "unknown" ? Localization.Pick("未记录","Not recorded") : row.Effort).Distinct());
        _receiptDate.Text=_printedAt.ToOffset(BeijingUsage.Offset).ToString("yyyy.MM.dd / HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        var detailed=usage.Rows.Where(r=>r.Usage.InputTokens+r.Usage.OutputTokens==r.Usage.TotalTokens).ToArray();
        var partial=!usage.HasOutputBreakdown;
        var prefix=partial ? "≥ " : "";
        _input.Text=!partial ? NumberDisplay.Format(usage.InputTokens) : detailed.Length>0 ? prefix+NumberDisplay.Format(detailed.Sum(r=>r.Usage.InputTokens)) : Localization.Pick("未记录细分","Breakdown unrecorded");
        _output.Text=!partial ? NumberDisplay.Format(usage.OutputTokens) : detailed.Length>0 ? prefix+NumberDisplay.Format(detailed.Sum(r=>r.Usage.OutputTokens)) : Localization.Pick("未记录细分","Breakdown unrecorded");
        _cache.Text=usage.CacheHitPercent is { } hit ? prefix+NumberDisplay.Format(usage.CachedInputTokens)+$" ({hit:0.#}%)" : "—";
        _miss.Text=usage.CacheHitPercent is { } hits ? prefix+NumberDisplay.Format(Math.Max(0,usage.InputTokens-usage.CachedInputTokens))+$" ({100-hits:0.#}%)" : "—";
        _io.Text=_input.Text+" / "+_output.Text;_cache.Text=usage.CacheHitPercent is {} percent ? $"{percent:0.0}%" : "—";_cacheBar.Value=usage.CacheHitPercent??0;_speed.Text=usage.OutputRate(_printedAt) is {} rate ? $"{rate:0.0} Token/s" : "—";

        var elapsed=(usage.Session.EndedAt??DateTimeOffset.UtcNow)-usage.Session.StartedAt;
        _elapsed.Text=elapsed.TotalHours>=1 ? $"{Math.Max(0,(int)elapsed.TotalHours)}:{elapsed.Minutes:00}:{elapsed.Seconds:00}" : $"{Math.Max(0,(int)elapsed.TotalMinutes):00}:{elapsed.Seconds:00}";
        var snapshot=_printedSnapshot;
        var fresh=snapshot is not null && !snapshot.RefreshFailed && snapshot.GetWeeklyFreshness(_printedAt) is DataFreshness.Fresh or DataFreshness.Stale;
        _weekly.Text=fresh && snapshot!.Weekly is { } weekly ? weekly.RemainingPercent+"%" : Localization.Pick("未读取","Unavailable");
        _fiveHour.Text=snapshot?.FiveHour is { } five && !snapshot.RefreshFailed && snapshot.GetFiveHourFreshness(_printedAt) is DataFreshness.Fresh or DataFreshness.Stale ? five.RemainingPercent+"%" : "—";
        ((FrameworkElement)_fiveHour.Parent).Visibility=QuotaDisplayPolicy.IsPro(snapshot) ? Visibility.Collapsed : Visibility.Visible;
        _reset.Text=fresh && snapshot!.Weekly is { } window ? ResetCountdown.Format(window.ResetsAt,_printedAt,Localization.IsChinese) : "—";
        ((FrameworkElement)_value.Parent).Visibility=Settings.ReceiptShowCost ? Visibility.Visible : Visibility.Collapsed;
        _value.Text=!Settings.ReceiptShowCost ? "" : usage.Rows.Count>0 ? CostDisplay.FromRows(usage.Rows) : Localization.Pick("缺少计价明细","Pricing detail unavailable");_value.ToolTip=CostDisplay.Basis;
        _stamp.Text="QuotaTempo\n"+(Settings.ReceiptSeconds==0 ? Localization.Pick("点击可关闭","Click to dismiss") : Localization.Pick($"{Settings.ReceiptSeconds} 秒后收起 · 点击可关闭",$"Closes in {Settings.ReceiptSeconds}s · click to dismiss"))+(partial ? Localization.Pick("\n细分记录不完整，≥ 为已记录下限","\nPartial breakdown; ≥ is a recorded minimum") : "");
        ShowReceipt(changed);
        if(System.Windows.Application.Current is App app && app.MainWindow is MainWindow monitor && monitor.ViewModel.LatestSnapshot is {} latest)
        {
            var report=monitor.ViewModel.TokenUsage;
            if(_quotaSnapshot!=latest || !ReferenceEquals(_quotaReport,report))
            {_quotaSnapshot=latest;_quotaReport=report;_=LoadQuotaEstimateAsync(usage,latest,report);}
        }
        else _consumed.Text="未读取到账户额度";
    }
    private async Task LoadQuotaEstimateAsync(ConversationUsage usage,QuotaSnapshot snapshot,TokenUsageReport report)
    {
        if(System.Windows.Application.Current is not App app)return;
        var estimate=await app.DailyBudget.GetReceiptQuotaAsync(snapshot,report);
        if(_key!=usage.Key || _dismissing || _quotaSnapshot!=snapshot || !ReferenceEquals(_quotaReport,report))return;
        var points=estimate?.PointsFor(usage.Rows);
        _consumed.Text=points is >=0 ? points is >0 and <.01 ? "＜0.01%（估算）" : $"≈ {points.Value:0.##}%（估算）" : "等待额度样本";
        _consumed.ToolTip=points is not null ? "按账号实际额度变化分摊；尚未覆盖的调用按模型、缓存和服务模式换算，不是官方逐次账单。" : "尚无匹配的账号余额变化或模型计价记录，不能确认本次额度。";
    }
    public void PresentMismatch(ModelMismatchNotice notice)
    {
        if(_dismissing || !Settings.ReceiptEnabled)return;
        var key="model:"+notice.ResponseId;var changed=_key!=key;_key=key;
        _heading.Text=Localization.Pick("疑似模型被更换","MODEL ID MISMATCH");
        _title.Text=notice.Title;_title.ToolTip=notice.Title;
        _requested.Text=notice.Requested;_returned.Text=notice.Returned;
        _usageBody.Visibility=Visibility.Collapsed;_warningBody.Visibility=Visibility.Visible;
        _stamp.Text=notice.At.ToOffset(BeijingUsage.Offset).ToString("MM-dd HH:mm:ss",System.Globalization.CultureInfo.InvariantCulture)+"\nresponse.model";
        ShowReceipt(changed);
    }
    private void ShowReceipt(bool changed)
    {
        var durationChanged=_duration!=Settings.ReceiptSeconds;_duration=Settings.ReceiptSeconds;
        if(_duration==0)_dismissTimer.Stop();
        else if(_dismissTimer.Interval!=TimeSpan.FromSeconds(_duration))_dismissTimer.Interval=TimeSpan.FromSeconds(_duration);
        _sheet.Height=double.NaN;_sheet.Measure(new Size(285,double.PositiveInfinity));Height=Math.Clamp(_sheet.DesiredSize.Height+48,320,760);_sheet.Height=_sheet.DesiredSize.Height;
        var wasHidden=!IsVisible;
        Position();if(wasHidden){Show();UpdateLayout();Position();}
        LayoutSheet();if(changed)Print();else if(wasHidden || durationChanged)ArmAutoDismiss();
    }
    private void LayoutSheet()
    {
        Canvas.SetLeft(_sheet,4);if(!_printing)Canvas.SetTop(_sheet,Math.Max(2,_feed.ActualHeight-_sheet.ActualHeight));
        var height=Math.Max(1,_sheet.ActualHeight);var paper=new StreamGeometry();using(var shape=paper.Open())
        {
            shape.BeginFigure(new Point(0,0),true,true);shape.LineTo(new Point(285,0),true,false);
            shape.LineTo(new Point(285,height-3),true,false);for(var x=285;x>=0;x-=4)shape.LineTo(new Point(x,height-(x%8==0 ? 3 : 0)),true,false);
        }
        paper.Freeze();_sheet.Clip=paper;
    }
    private void Print()
    {
        _dismissTimer.Stop();_pointerStart=null;StopPrintAnimation();_printing=true;var finish=Math.Max(2,_feed.ActualHeight-_sheet.ActualHeight);_printFinish=finish;
        if(Settings.ReduceMotion){Canvas.SetTop(_sheet,finish);_printing=false;ArmAutoDismiss();return;}
        var start=_feed.ActualHeight-4;var travel=start-finish;var seconds=Math.Clamp(travel/145,2.4,4.2);
        var feed=new DoubleAnimationUsingKeyFrames{Duration=TimeSpan.FromSeconds(seconds+.3)};
        feed.KeyFrames.Add(new DiscreteDoubleKeyFrame(start,KeyTime.FromTimeSpan(TimeSpan.Zero)));
        feed.KeyFrames.Add(new DiscreteDoubleKeyFrame(start,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.18))));
        feed.KeyFrames.Add(new LinearDoubleKeyFrame(start-travel*.36,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.18+seconds*.36))));
        feed.KeyFrames.Add(new DiscreteDoubleKeyFrame(start-travel*.36,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.24+seconds*.36))));
        feed.KeyFrames.Add(new LinearDoubleKeyFrame(start-travel*.72,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.24+seconds*.72))));
        feed.KeyFrames.Add(new DiscreteDoubleKeyFrame(start-travel*.72,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.30+seconds*.72))));
        feed.KeyFrames.Add(new LinearDoubleKeyFrame(finish,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(.30+seconds))));
        _printClock=(AnimationClock)feed.CreateClock(true);_printClock.Completed+=PrintCompleted;_sheet.ApplyAnimationClock(Canvas.TopProperty,_printClock);
        if(Settings.ReceiptSound)FeedSound.Play();
    }
    public void Position(){if(_dismissing)return;var area=MiniQuotaWindow.WorkAreaFor(_anchor);Left=Math.Max(area.Left,area.Right-Width-12);Top=Math.Max(area.Top,area.Bottom-Height-8);}
    public void CancelPrint()
    {
        _dismissTimer.Stop();BeginAnimation(OpacityProperty,null);StopPrintAnimation();
        Hide();ResetTear();_dismissing=false;_printing=false;Opacity=1;
    }
    private void ArmAutoDismiss()
    {
        _dismissTimer.Stop();
        if(Settings.ReceiptSeconds==0 || !IsVisible || _printing || _dismissing || IsMouseOver)return;
        _dismissTimer.Interval=TimeSpan.FromSeconds(Settings.ReceiptSeconds);_dismissTimer.Start();
    }
    internal void Dismiss()
    {
        if(_dismissing)return;_dismissing=true;_pointerStart=null;_dismissTimer.Stop();
        var current=Canvas.GetTop(_sheet);StopPrintAnimation();Canvas.SetTop(_sheet,current);_printing=false;
        if(Settings.ReduceMotion){FinishDismiss();return;}
        _stopBatch.IsEnabled=false;_stopBatch.BeginAnimation(OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(220)));
        TearPaper();
    }
    private void TearPaper()
    {
        var width=_sheet.ActualWidth;var height=_sheet.ActualHeight;
        var printedTop=Canvas.GetTop(_sheet);Canvas.SetTop(_sheet,0);_feed.UpdateLayout();
        var source=new DrawingVisual();using(var drawing=source.RenderOpen())drawing.DrawRectangle(new VisualBrush(_sheet){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,width,height),Stretch=Stretch.Fill},null,new Rect(0,0,width,height));
        var snapshot=new RenderTargetBitmap((int)Math.Ceiling(width),(int)Math.Ceiling(height),96,96,PixelFormats.Pbgra32);snapshot.Render(source);snapshot.Freeze();
        Canvas.SetTop(_sheet,printedTop);_feed.UpdateLayout();
        var paper=new ImageBrush(snapshot){ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,width,height),Stretch=Stretch.Fill};paper.Freeze();
        const int columns=7,rows=10;var random=new Random(17);var vertices=new Point[rows+1,columns+1];
        for(var row=0;row<=rows;row++)for(var column=0;column<=columns;column++)
            vertices[row,column]=new Point(column*width/columns+(column is 0 or columns ? 0 : (random.NextDouble()-.5)*width/columns*.45),row*height/rows+(row is 0 or rows ? 0 : (random.NextDouble()-.5)*height/rows*.35));
        Canvas.SetLeft(_tearLayer,Canvas.GetLeft(_sheet));Canvas.SetTop(_tearLayer,Canvas.GetTop(_sheet));
        for(var row=0;row<rows;row++)for(var column=0;column<columns;column++)
        {
            var a=vertices[row,column];var b=vertices[row,column+1];var c=vertices[row+1,column+1];var d=vertices[row+1,column];
            var outline=new StreamGeometry();using(var shape=outline.Open())
            {
                shape.BeginFigure(a,true,true);
                foreach(var (from,to) in new[]{(a,b),(b,c),(c,d),(d,a)})
                {
                    var delta=to-from;var perpendicular=new Vector(-delta.Y,delta.X);perpendicular.Normalize();
                    for(var step=1;step<=5;step++)shape.LineTo(from+delta*(step/6d)+perpendicular*(step%2==0 ? -.8 : .8),true,false);
                    shape.LineTo(to,true,false);
                }
            }
            outline.Freeze();
            var fragment=new System.Windows.Shapes.Path{Data=outline,Fill=paper,Width=width,Height=height,Stretch=Stretch.None,RenderTransformOrigin=new Point((a.X+b.X+c.X+d.X)/4/width,(a.Y+b.Y+c.Y+d.Y)/4/height)};
            var rotation=new RotateTransform();var movement=new TranslateTransform();var transforms=new TransformGroup();transforms.Children.Add(rotation);transforms.Children.Add(movement);fragment.RenderTransform=transforms;_tearLayer.Children.Add(fragment);
            var delay=TimeSpan.FromMilliseconds(row*8+random.Next(20));
            DoubleAnimation Motion(double target)=>new(0,target,TimeSpan.FromMilliseconds(TearDurationMs-240)){BeginTime=delay,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
            movement.BeginAnimation(TranslateTransform.XProperty,Motion((column-3)*3+(random.NextDouble()-.5)*8));
            movement.BeginAnimation(TranslateTransform.YProperty,Motion(8+random.NextDouble()*18));
            rotation.BeginAnimation(RotateTransform.AngleProperty,Motion((random.NextDouble()-.5)*18));
            fragment.BeginAnimation(OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(TearDurationMs-640)){BeginTime=delay+TimeSpan.FromMilliseconds(400),EasingFunction=new CubicEase{EasingMode=EasingMode.EaseIn}});
        }
        _sheet.Visibility=Visibility.Hidden;
        var finish=new DoubleAnimation(1,1,TimeSpan.FromMilliseconds(TearDurationMs));_tearClock=(AnimationClock)finish.CreateClock(true);_tearClock.Completed+=TearCompleted;_tearLayer.ApplyAnimationClock(OpacityProperty,_tearClock);
    }
    private void PrintCompleted(object? sender,EventArgs e){StopPrintAnimation();Canvas.SetTop(_sheet,_printFinish);_printing=false;ArmAutoDismiss();}
    private void StopPrintAnimation(){if(_printClock is not null){_printClock.Completed-=PrintCompleted;_printClock.Controller!.Remove();_printClock=null;}_sheet.ApplyAnimationClock(Canvas.TopProperty,null);}
    private void TearCompleted(object? sender,EventArgs e)=>FinishDismiss();
    private void ResetTear(){_stopBatch.BeginAnimation(OpacityProperty,null);_stopBatch.Opacity=1;_stopBatch.IsEnabled=true;if(_tearClock is not null){_tearClock.Completed-=TearCompleted;_tearClock.Controller!.Remove();_tearClock=null;}_tearLayer.ApplyAnimationClock(OpacityProperty,null);_tearLayer.Children.Clear();_sheet.Visibility=Visibility.Visible;}
    private void FinishDismiss(){_quotaReport=null;_quotaSnapshot=null;Hide();BeginAnimation(OpacityProperty,null);ResetTear();Opacity=1;_dismissing=false;Dismissed?.Invoke(this,EventArgs.Empty);}
}
