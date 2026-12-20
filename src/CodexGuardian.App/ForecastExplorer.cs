using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CodexGuardian.Core;
using CodexGuardian.Core.ForecastingV2;
using Color=System.Windows.Media.Color;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Brushes=System.Windows.Media.Brushes;
using Slider=System.Windows.Controls.Slider;
using ComboBox=System.Windows.Controls.ComboBox;
using Rectangle=System.Windows.Shapes.Rectangle;
namespace CodexGuardian.App;

public sealed class ForecastExplorer : StackPanel
{
    private readonly bool _compact;
    private readonly Canvas _chart=new(){Height=136,ClipToBounds=true,Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.Cross};
    public void UseCompactHeader(string title)
    {
        Children.Remove(_span);_span.Width=202;_span.HorizontalAlignment=HorizontalAlignment.Right;
        var header=new Grid{Margin=new Thickness(0,0,0,10)};header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});header.Children.Add(new TextBlock{Text=title,FontSize=13,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});Grid.SetColumn(_span,1);header.Children.Add(_span);Children.Insert(0,header);
    }
    public void SetCompactHeight(double height){_chart.Height=height;}
    private readonly Slider _cursor=new(){Minimum=0,TickFrequency=1,IsSnapToTickEnabled=false,Margin=new Thickness(0,10,0,0)};
    private readonly System.Windows.Controls.ListBox _span=new(){ItemsSource=new[]{Localization.Pick("12 小时","Next 12 hours"),Localization.Pick("24 小时","Next 24 hours"),Localization.Pick("到重置","Until reset")},SelectedIndex=2,Width=210,HorizontalAlignment=HorizontalAlignment.Right};
    private readonly TextBlock _detail=new(){FontSize=13,TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,7,0,0)};
    private IReadOnlyList<RhythmPoint> _points=[];
    private bool _forecastScenario;
    private bool _historical;
    private bool _settingHistory;
    private bool _showHistorySelection;
    private bool _observational;
    private bool _loadingObservations;
    private ObservedQuotaSeries? _observations;
    private bool _currentCycle=true;
    public event Action<ObservedQuotaSeries>? ObservationViewportChanged;
    private double[] _spans=[12,24,0];
    private DateTimeOffset _first,_last;
    private double _speedMaximum=1;
    private IReadOnlyDictionary<DateOnly,DailyOutputSpeed> _speedDays=new Dictionary<DateOnly,DailyOutputSpeed>();
    private DateOnly[] _historyDates=[];
    private readonly List<UIElement> _historyShapes=[];
    public event Action<DateOnly>? HistoryDateSelected;
    private double LeftInset=>_historical ? 46 : 28;
    private double PlotWidth=>Math.Max(1,_chart.ActualWidth-LeftInset-6);
    private double SelectedSpan=>_span.SelectedIndex>=0 && _span.SelectedIndex<_spans.Length && _spans[_span.SelectedIndex]>0 ? _spans[_span.SelectedIndex] : (_last-_first).TotalHours;
    private double Baseline=>_chart.Height-46;
    private double Y(double value)=>_historical ? Baseline-value/_speedMaximum*(Baseline-32) : Baseline-Math.Clamp(value,0,100)*(Baseline-32)/100;
    private double _viewStart;
    private double _viewHours;
    private bool _scrubbing;
    private bool _drawQueued;
    private bool _selectionVisible;
    private void DismissSelection()
    {
        _selectionVisible=false;_showHistorySelection=false;UpdateSelection();
    }
    private double _pointerY=80;
    private Line? _cursorLine;
    private Line? _levelLine;
    private Border? _bubble;
    private Polygon? _band;
    private Polyline? _medianLine;
    private readonly List<TextBlock> _timeLabels=[];
    public ForecastExplorer():this(false){}
    public ForecastExplorer(bool compact)
    {
        _compact=compact;
        if(compact){_chart.Height=104;_detail.FontSize=11;_cursor.Visibility=Visibility.Collapsed;}
        _span.Style=(Style)System.Windows.Markup.XamlReader.Parse("""
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ListBox"><Setter Property="Background" Value="{DynamicResource GlassRaised}"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="3"/><Setter Property="Height" Value="32"/><Setter Property="FontSize" Value="11"/><Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/><Setter Property="ScrollViewer.VerticalScrollBarVisibility" Value="Disabled"/><Setter Property="ItemsPanel"><Setter.Value><ItemsPanelTemplate><UniformGrid Rows="1"/></ItemsPanelTemplate></Setter.Value></Setter><Setter Property="ItemContainerStyle"><Setter.Value><Style TargetType="ListBoxItem"><Setter Property="HorizontalContentAlignment" Value="Center"/><Setter Property="Foreground" Value="{DynamicResource GlassMuted}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><Border x:Name="Surface" CornerRadius="5" Background="Transparent" Padding="6,4" BorderThickness="1" BorderBrush="Transparent"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsSelected" Value="True"><Setter TargetName="Surface" Property="Background" Value="{DynamicResource GlassCard}"/><Setter Property="Foreground" Value="{DynamicResource AccentInk}"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Surface" Property="BorderBrush" Value="{DynamicResource AccentInk}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style></Setter.Value></Setter></Style>
""");
        if(!compact)
        {
            _span.Width=double.NaN;
            _span.Style=(Style)System.Windows.Markup.XamlReader.Parse("""
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ListBox"><Setter Property="Background" Value="Transparent"/><Setter Property="BorderThickness" Value="0"/><Setter Property="Height" Value="26"/><Setter Property="FontSize" Value="11"/><Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/><Setter Property="ScrollViewer.VerticalScrollBarVisibility" Value="Disabled"/><Setter Property="ItemsPanel"><Setter.Value><ItemsPanelTemplate><StackPanel Orientation="Horizontal"/></ItemsPanelTemplate></Setter.Value></Setter><Setter Property="ItemContainerStyle"><Setter.Value><Style TargetType="ListBoxItem"><Setter Property="Foreground" Value="{DynamicResource GlassMuted}"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><Border x:Name="Item" Background="Transparent" Margin="13,0,0,0" Padding="0,4" BorderThickness="0,0,0,1" BorderBrush="Transparent"><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property="IsSelected" Value="True"><Setter TargetName="Item" Property="BorderBrush" Value="{DynamicResource AccentInk}"/><Setter Property="Foreground" Value="{DynamicResource AccentInk}"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Item" Property="Background" Value="{DynamicResource GlassRaised}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style></Setter.Value></Setter></Style>
""");
        }
        _cursor.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider"><Grid Height="24"><Border Height="4" CornerRadius="2" Background="#D6E4E7" VerticalAlignment="Center"/><Track x:Name="PART_Track" Minimum="{TemplateBinding Minimum}" Maximum="{TemplateBinding Maximum}" Value="{TemplateBinding Value}"><Track.DecreaseRepeatButton><RepeatButton Command="Slider.DecreaseLarge" Opacity="0"/></Track.DecreaseRepeatButton><Track.Thumb><Thumb Width="14" Height="14"><Thumb.Template><ControlTemplate TargetType="Thumb"><Ellipse Fill="White" Stroke="#178B80" StrokeThickness="2"/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton Command="Slider.IncreaseLarge" Opacity="0"/></Track.IncreaseRepeatButton></Track></Grid></ControlTemplate>
""");
        _cursor.Visibility=Visibility.Collapsed;
        _chart.Focusable=true;
        Children.Add(_span);Children.Add(_chart);Children.Add(_cursor);
        Children.Add(new TextBlock {Text=Localization.Pick("按住图表查看历史习惯预测的时间与剩余额度。","Drag on the chart to inspect the historical-rhythm forecast."),FontSize=12,Foreground=Brushes.Gray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)});
        ((TextBlock)Children[Children.Count-1]).Visibility=Visibility.Collapsed;
        _chart.MouseLeave+=(_,_)=>{if(!_scrubbing)DismissSelection();};
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)DismissSelection();};
        _chart.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==System.Windows.Input.Key.Escape){_scrubbing=false;_chart.ReleaseMouseCapture();DismissSelection();e.Handled=true;}
            else if(e.Key is System.Windows.Input.Key.Left or System.Windows.Input.Key.Right){_selectionVisible=true;_showHistorySelection=true;_cursor.Value+=e.Key==System.Windows.Input.Key.Left ? -_cursor.SmallChange : _cursor.SmallChange;UpdateSelection();e.Handled=true;}
        };
        _chart.MouseLeftButtonDown+=(_,e)=>{if(!_historical && _points.Count<2)return;_scrubbing=true;_selectionVisible=true;_showHistorySelection=true;_chart.Focus();_chart.CaptureMouse();_pointerY=e.GetPosition(_chart).Y;SelectAt(e.GetPosition(_chart).X);UpdateSelection();e.Handled=true;};
        _chart.MouseMove+=(_,e)=>{if(_scrubbing){_pointerY=e.GetPosition(_chart).Y;SelectAt(e.GetPosition(_chart).X);}};
        _chart.MouseLeftButtonUp+=(_,e)=>{_scrubbing=false;_chart.ReleaseMouseCapture();if(!_chart.IsMouseOver)DismissSelection();e.Handled=true;};
        _chart.LostMouseCapture+=(_,_)=>{_scrubbing=false;if(!_chart.IsMouseOver)DismissSelection();};
        _span.SelectionChanged+=(_,_)=>QueueDraw();_cursor.ValueChanged+=(_,_)=>CursorChanged();_chart.SizeChanged+=(_,_)=>QueueDraw();
    }
    public void SetForecast(IReadOnlyList<ForecastPoint> points)=>SetPointsCore(points.Select(p=>new RhythmPoint(
        p.At,p.Remaining.Center??double.NaN,p.Remaining.Lower,p.Remaining.Upper??double.NaN)).ToArray(),true);
    public void SetPoints(IReadOnlyList<RhythmPoint> points)=>SetPointsCore(points,false);
    private void SetPointsCore(IReadOnlyList<RhythmPoint> points,bool scenario)
    {
        if(!_historical && !_observational && _forecastScenario==scenario && _points.SequenceEqual(points))return;
        _forecastScenario=scenario;
        var wasObserved=_observational;_observational=false;_spans=[12,24,0];
        _historical=false;_span.Visibility=Visibility.Visible;
        if(wasObserved){_span.ItemsSource=new[]{Localization.Pick("12 小时","Next 12 hours"),Localization.Pick("24 小时","Next 24 hours"),Localization.Pick("到重置","Until reset")};_span.SelectedIndex=2;}
        _points=points;_first=points.Count>0 ? points[0].At : default;_last=points.Count>0 ? points[^1].At : default;
        _cursor.SmallChange=1;_cursor.TickFrequency=1;_cursor.Maximum=points.Count<2 ? 0 : (_last-_first).TotalHours;_cursor.IsEnabled=points.Count>1;Draw();
    }
    public void SetObservations(ObservedQuotaSeries series,bool currentCycle=true,bool loading=false)
    {
        _loadingObservations=loading;
        _forecastScenario=false;
        var selectedAt=_first.AddHours(_cursor.Value);
        var changedScope=_currentCycle!=currentCycle;_currentCycle=currentCycle;
        var previous=_last;var follow=!_observational || _cursor.Value>=(_last-_first).TotalHours-.02;
        _observational=true;_historical=false;_observations=series;_first=series.Start;_last=series.End;
        _points=series.Points.Select(point=>new RhythmPoint(point.At,point.Remaining,point.Remaining,point.Remaining)).ToArray();
        _spans=[24,48,72,168];_span.Visibility=Visibility.Visible;
        var selected=_span.SelectedIndex;_span.ItemsSource=new[]{Localization.Pick("24 小时","24 hours"),Localization.Pick("2 天","2 days"),Localization.Pick("3 天","3 days"),Localization.Pick("7 天","7 days")};_span.SelectedIndex=previous==default ? 0 : Math.Clamp(selected,0,3);
        _cursor.Maximum=Math.Max(0,(_last-_first).TotalHours);_cursor.SmallChange=.25;_cursor.IsEnabled=_points.Count>1;
        if(follow || changedScope)_cursor.Value=_cursor.Maximum;
        else _cursor.Value=Math.Clamp((selectedAt-_first).TotalHours,0,_cursor.Maximum);
        ApplyLanguage();
    }
    public void SetHistory(IReadOnlyList<DailyOutputSpeed> days,DateOnly first,DateOnly last,DateOnly? selected)
    {
        _forecastScenario=false;
        _settingHistory=true;_showHistorySelection=selected is not null;
        _historical=true;_span.Visibility=Visibility.Collapsed;
        _observational=false;
        _first=new(first.ToDateTime(new TimeOnly(12,0)),BeijingUsage.Offset);
        _last=new(last.ToDateTime(new TimeOnly(12,0)),BeijingUsage.Offset);
        _speedDays=days.Where(day=>day.Date>=first && day.Date<=last).ToDictionary(day=>day.Date);
        _historyDates=_speedDays.Keys.Order().ToArray();
        _points=_speedDays.Values.OrderBy(day=>day.Date).Select(day=>new RhythmPoint(new(day.Date.ToDateTime(new TimeOnly(12,0)),BeijingUsage.Offset),day.Average,day.Low,day.High)).ToArray();
        _speedMaximum=Math.Max(1,Math.Ceiling(_points.Select(point=>point.Upper).DefaultIfEmpty(1).Max()*1.12));
        _cursor.SmallChange=24;_cursor.TickFrequency=24;_cursor.Maximum=(_last-_first).TotalHours;_cursor.IsEnabled=_cursor.Maximum>0;
        _cursor.Value=Math.Clamp(((selected??last).DayNumber-first.DayNumber)*24,0,_cursor.Maximum);ApplyLanguage();_settingHistory=false;
    }
    public void ApplyLanguage()
    {
        var selected=_span.SelectedIndex;
        _span.ItemsSource=_observational ? new[]{Localization.Pick("24 小时","24 hours"),Localization.Pick("2 天","2 days"),Localization.Pick("3 天","3 days"),Localization.Pick("7 天","7 days")} : new[]{Localization.Pick("12 小时","Next 12 hours"),Localization.Pick("24 小时","Next 24 hours"),Localization.Pick("到重置","Until reset")};
        _span.SelectedIndex=selected;
        if(Children[Children.Count-1] is TextBlock hint)hint.Text=_observational ? Localization.Pick("拖动图表或滑块查看；灰色为缺少观测的时段。","Drag the chart or slider; gray marks periods without observations.") : _historical ? Localization.Pick("拖动查看调用日的均速及最低／最高范围；直线连接记录点，中间无调用，不补算速度。","Drag to inspect recorded call days and min/max ranges. Straight lines connect records; no speed is filled for idle dates.") : Localization.Pick("按住图表查看历史习惯预测的时间与剩余额度。","Drag on the chart to inspect the historical-rhythm forecast.");
        Draw();
    }
    private void SelectAt(double x)
    {
        if(!_historical && _points.Count<2 || _chart.ActualWidth<=LeftInset+6)return;
        _cursor.Value=_viewStart+Math.Clamp((x-LeftInset)/PlotWidth,0,1)*_viewHours;
    }
    private void QueueDraw()
    {
        if(_drawQueued)return;_drawQueued=true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render,()=>{_drawQueued=false;Draw();});
    }
    private void Draw()
    {
        if(_compact)_chart.Height=_points.Count==0 && !_loadingObservations ? 42 : 104;
        if(_detail.Parent is System.Windows.Controls.Panel previousBody)previousBody.Children.Remove(_detail);
        _chart.Children.Clear();_historyShapes.Clear();_bubble=null;_cursorLine=null;_levelLine=null;if(_points.Count==0 || !_historical && !_observational && _points.Count<2 || _chart.ActualWidth<80){_detail.Text=_loadingObservations ? Localization.Pick("正在读取周期记录…","Loading cycle history…") : _observational ? Localization.Pick("暂无额度观测","No quota observations") : _historical ? Localization.Pick("暂无输出速度记录","No output speed records") : Localization.Pick("等待有效预测","Waiting for a valid forecast");_detail.Foreground=Brushes.SlateGray;_chart.Children.Add(_detail);return;}
        var first=_first;var last=_last;var total=(last-first).TotalHours;
        var hours=_historical ? total : SelectedSpan;
        hours=_historical ? Math.Max(1,total) : Math.Max(_observational ? 1d/3600 : 1,Math.Min(hours,total));
        if(!_scrubbing){_viewStart=Math.Clamp(_cursor.Value-hours/2,0,Math.Max(0,total-hours));_viewHours=hours;}
        var width=PlotWidth;
        var baseY=Baseline;

        foreach(var quota in _historical ? new[]{0,_speedMaximum/2,_speedMaximum} : new double[]{0,50,100})
        {
            var label=new TextBlock{Text=_historical ? quota.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture) : $"{quota}%",FontSize=11,Foreground=Brushes.Gray};Canvas.SetTop(label,Y(quota)-5);_chart.Children.Add(label);
            _chart.Children.Add(new Line{X1=LeftInset,X2=width+LeftInset,Y1=Y(quota),Y2=Y(quota),Stroke=Brushes.LightGray,StrokeThickness=.6});
        }
        _band=new Polygon {Fill=new SolidColorBrush(Color.FromArgb(28,105,131,189)),IsHitTestVisible=false};_chart.Children.Add(_band);
        _medianLine=new Polyline{Stroke=new SolidColorBrush(Color.FromRgb(105,131,189)),StrokeThickness=1.4,IsHitTestVisible=false};_chart.Children.Add(_medianLine);
        _cursorLine=new Line{Y1=16,Y2=baseY+2,Stroke=Brushes.DarkGoldenrod,IsHitTestVisible=false};_chart.Children.Add(_cursorLine);
        _detail.FontSize=_observational ? 11 : 13;_detail.Margin=new Thickness(0,0,8,0);_detail.SetResourceReference(TextBlock.ForegroundProperty,"GlassInk");
        var detailBody=new Grid();detailBody.ColumnDefinitions.Add(new());detailBody.ColumnDefinitions.Add(new(){Width=GridLength.Auto});detailBody.Children.Add(_detail);
        var dismiss=new System.Windows.Controls.Button{VerticalAlignment=VerticalAlignment.Top};AutoPausePanel.StyleButton(dismiss);FluentIcons.Set(dismiss,"close",Localization.Pick("关闭图表详情","Dismiss chart detail"));dismiss.Width=dismiss.Height=22;dismiss.Padding=new Thickness(1);Grid.SetColumn(dismiss,1);detailBody.Children.Add(dismiss);dismiss.Click+=(_,e)=>{DismissSelection();e.Handled=true;};
        _bubble=new Border{Child=detailBody,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(10,7,6,7),IsHitTestVisible=true};_bubble.SetResourceReference(Border.BackgroundProperty,"GlassRaised");_bubble.SetResourceReference(Border.BorderBrushProperty,"GlassLine");
        _levelLine=new Line{X1=LeftInset,X2=width+LeftInset,Stroke=Brushes.DarkGoldenrod,StrokeThickness=.7,IsHitTestVisible=false};_chart.Children.Add(_levelLine);
        _timeLabels.Clear();for(var i=0;i<3;i++){var label=new TextBlock{FontSize=11,TextAlignment=TextAlignment.Center,IsHitTestVisible=false};Canvas.SetTop(label,baseY+12);_timeLabels.Add(label);_chart.Children.Add(label);}
        _chart.Children.Add(_bubble);UpdateViewport();UpdateSelection();
    }
    private void CursorChanged()
    {
        if(_historical && !_settingHistory)_showHistorySelection=true;
        if(!_historical && !_observational && _points.Count<2 || _bubble is null){Draw();return;}
        var total=(_last-_first).TotalHours;
        var hours=_historical ? Math.Max(1,total) : Math.Max(_observational ? 1d/3600 : 1,Math.Min(total,SelectedSpan));
        var nextStart=Math.Clamp(_cursor.Value-hours/2,0,Math.Max(0,total-hours));
        if(!_scrubbing && nextStart!=_viewStart){_viewStart=nextStart;UpdateViewport();}
        UpdateSelection();
    }
    private void UpdateViewport()
    {
        if(_forecastScenario){DrawForecastScenario();return;}
        if(_historical){DrawHistory();return;}
        if(_observational){DrawObservations();return;}
        if(_band is null || _medianLine is null)return;
        var start=_first.AddHours(_viewStart);var end=start.AddHours(_viewHours);var width=PlotWidth;
        double X(DateTimeOffset at)=>LeftInset+(at-start).TotalHours/_viewHours*width;

        var visible=_points.Where(p=>p.At>start && p.At<end).Prepend(Interpolate(start)).Append(Interpolate(end)).ToArray();
        var band=new PointCollection();var line=new PointCollection();
        foreach(var point in visible){band.Add(new(X(point.At),Y(point.Upper)));line.Add(new(X(point.At),Y(point.Median)));}
        foreach(var point in visible.Reverse())band.Add(new(X(point.At),Y(point.Lower)));
        band.Freeze();line.Freeze();_band.Points=band;_medianLine.Points=line;
        for(var i=0;i<3;i++){var at=start.AddHours(_viewHours*i/2);_timeLabels[i].Text=at.ToOffset(BeijingUsage.Offset).ToString("MM-dd\nHH:mm",System.Globalization.CultureInfo.InvariantCulture);Canvas.SetLeft(_timeLabels[i],Math.Clamp(X(at)-16,26,width-5));}
    }
    private void UpdateSelection()
    {
        if(_bubble is null || _cursorLine is null || _levelLine is null)return;
        if(!_selectionVisible || _historical && !_showHistorySelection){_bubble.Visibility=_cursorLine.Visibility=_levelLine.Visibility=Visibility.Collapsed;return;}
        _bubble.Visibility=_cursorLine.Visibility=_levelLine.Visibility=Visibility.Visible;
        var selected=_first.AddHours(_cursor.Value);var width=PlotWidth;
        if(_historical)
        {
            selected=_first.AddDays(Math.Round(_cursor.Value/24));
            if(_historyDates.Length>0)
            {
                var date=BeijingUsage.Date(selected);var index=Array.BinarySearch(_historyDates,date);
                if(index<0)
                {
                    index=Math.Min(~index,_historyDates.Length-1);
                    if(index>0 && date.DayNumber-_historyDates[index-1].DayNumber<_historyDates[index].DayNumber-date.DayNumber)index--;
                }
                selected=new(_historyDates[index].ToDateTime(new TimeOnly(12,0)),BeijingUsage.Offset);
            }
        }
        var x=LeftInset+((selected-_first).TotalHours-_viewStart)/_viewHours*width;
        var y=80d;string text;
        if(_historical)
        {
            var date=BeijingUsage.Date(selected);var sample=_speedDays.GetValueOrDefault(date);
            _levelLine.Visibility=sample is null ? Visibility.Collapsed : Visibility.Visible;
            if(sample is not null)y=Y(sample.Average);
            text=$"{date:yyyy-MM-dd}\n"+(sample is null ? Localization.Pick("没有有效速度记录","No valid speed record") : Localization.Pick($"均速 {sample.Average:0.0} Token/s\n最低 {sample.Low:0.0} · 最高 {sample.High:0.0} · {sample.Turns} 轮",$"Average {sample.Average:0.0} Token/s\nLow {sample.Low:0.0} · high {sample.High:0.0} · {sample.Turns} turns"));
            if(!_settingHistory)HistoryDateSelected?.Invoke(date);
        }
        else if(_observational)
        {
            var start=_first.AddHours(_viewStart);var end=start.AddHours(_viewHours);
            var sample=_points.Where(point=>point.At>=start && point.At<=end).MinBy(point=>Math.Abs((point.At-selected).TotalSeconds));
            _levelLine.Visibility=sample is null ? Visibility.Collapsed : Visibility.Visible;
            if(sample is null)text=Localization.Pick("该时段没有额度观测","No quota observations in this interval");
            else
            {
                selected=sample.At;x=LeftInset+((selected-_first).TotalHours-_viewStart)/_viewHours*width;y=Y(sample.Median);
                var records=_observations!.Points.Where(point=>point.At>=start && point.At<=selected).ToArray();var consumed=0;
                for(var i=1;i<records.Length;i++)if(QuotaObservations.SameCycle(records[i-1],records[i]))consumed+=records[i-1].Remaining-records[i].Remaining;
                text=Localization.Pick($"观测 {selected.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\n剩余 {sample.Median:0}% · 此段已观测消耗 {consumed}%",$"Observed {selected.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\nRemaining {sample.Median:0}% · observed interval use {consumed}%");
            }
        }
        else
        {
            var sample=Interpolate(selected);
            var known=double.IsFinite(sample.Median);y=known ? Y(sample.Median) : 80;
            _levelLine.Visibility=known ? Visibility.Visible : Visibility.Collapsed;
            text=!known ? Localization.Pick($"{selected.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\n此时段中心场景未知",$"{selected.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\nCentral scenario unknown") : Localization.Pick($"{selected.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\n预计剩余 {sample.Median:F1}%",$"{selected.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\nExpected remaining {sample.Median:F1}%");
        }
        _cursorLine.X1=x;_cursorLine.X2=x;_levelLine.Y1=y;_levelLine.Y2=y;
        if(_detail.Text!=text)_detail.Text=text;
        _bubble.Measure(new System.Windows.Size(Math.Max(80,width-10),double.PositiveInfinity));
        var bubbleX=x+10;
        if(bubbleX+_bubble.DesiredSize.Width>_chart.ActualWidth-6)bubbleX=x-_bubble.DesiredSize.Width-10;
        Canvas.SetLeft(_bubble,Math.Max(4,bubbleX));Canvas.SetTop(_bubble,Math.Clamp((_scrubbing?_pointerY:y)-_bubble.DesiredSize.Height/2,4,Math.Max(4,Baseline-_bubble.DesiredSize.Height)));
    }
    private void DrawObservations()
    {
        foreach(var shape in _historyShapes)_chart.Children.Remove(shape);_historyShapes.Clear();
        var start=_first.AddHours(_viewStart);var end=start.AddHours(_viewHours);
        double X(DateTimeOffset at)=>LeftInset+(at-start).TotalHours/_viewHours*PlotWidth;
        void Add(UIElement shape){_historyShapes.Add(shape);_chart.Children.Insert(0,shape);}
        ObservationViewportChanged?.Invoke(QuotaObservations.Slice(_observations!,start,end));
        foreach(var gap in _observations!.Gaps.Where(gap=>gap.End>start && gap.Start<end))
        {
            var x1=X(gap.Start>start ? gap.Start : start);var x2=X(gap.End<end ? gap.End : end);
            var shade=new Rectangle{Width=Math.Max(0,x2-x1),Height=Baseline-32,Fill=new SolidColorBrush(Color.FromArgb(24,130,140,150)),IsHitTestVisible=false};Canvas.SetLeft(shade,x1);Canvas.SetTop(shade,32);Add(shade);
        }
        var geometry=new StreamGeometry();using(var drawing=geometry.Open())
        {
            for(var i=0;i<_observations.Points.Count;i++)
            {
                var point=_observations.Points[i];var position=new System.Windows.Point(X(point.At),Y(point.Remaining));
                if(i==0)drawing.BeginFigure(position,false,false);
                else
                {
                    var previous=_observations.Points[i-1];
                    // A refill is a step at the new observation, not missing history or consumption.
                    if(point.Remaining>previous.Remaining)drawing.LineTo(new System.Windows.Point(X(point.At),Y(previous.Remaining)),true,false);
                    drawing.LineTo(position,true,false);
                }
            }
        }
        geometry.Freeze();Add(new System.Windows.Shapes.Path{Data=geometry,Stroke=new SolidColorBrush(Color.FromRgb(105,131,189)),StrokeThickness=1.4,IsHitTestVisible=false});
        if(_points.Count==1){var point=_points[0];var dot=new Ellipse{Width=4,Height=4,Fill=Brushes.Teal,IsHitTestVisible=false};Canvas.SetLeft(dot,X(point.At)-2);Canvas.SetTop(dot,Y(point.Median)-2);Add(dot);}
        for(var i=0;i<3;i++){var at=start.AddHours(_viewHours*i/2);_timeLabels[i].Text=at.ToOffset(BeijingUsage.Offset).ToString("MM-dd\nHH:mm",System.Globalization.CultureInfo.InvariantCulture);Canvas.SetLeft(_timeLabels[i],Math.Clamp(X(at)-18,LeftInset-2,LeftInset+PlotWidth-36));}
    }
    private void DrawForecastScenario()
    {
        foreach(var shape in _historyShapes)_chart.Children.Remove(shape);_historyShapes.Clear();
        var start=_first.AddHours(_viewStart);var end=start.AddHours(_viewHours);
        double X(DateTimeOffset at)=>LeftInset+(at-start).TotalHours/_viewHours*PlotWidth;
        var visible=_points.Where(p=>p.At>start && p.At<end).Prepend(Interpolate(start)).Append(Interpolate(end));
        var geometry=new StreamGeometry();var known=false;var connected=false;
        using(var drawing=geometry.Open())foreach(var point in visible)
        {
            if(!double.IsFinite(point.Median)){connected=false;continue;}
            var position=new System.Windows.Point(X(point.At),Y(point.Median));known=true;
            if(connected)drawing.LineTo(position,true,false);else drawing.BeginFigure(position,false,false);
            connected=true;
        }
        geometry.Freeze();
        var curve=new System.Windows.Shapes.Path{Data=geometry,Stroke=_medianLine!.Stroke,StrokeThickness=1.6,IsHitTestVisible=false};
        _historyShapes.Add(curve);_chart.Children.Insert(0,curve);
        if(!known)
        {
            var missing=new TextBlock{Text=Localization.Pick("证据不足，暂无可绘制的预测曲线","Insufficient evidence to draw a forecast"),FontSize=12,IsHitTestVisible=false};
            missing.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");Canvas.SetLeft(missing,LeftInset+8);Canvas.SetTop(missing,52);_historyShapes.Add(missing);_chart.Children.Add(missing);
        }
        for(var i=0;i<3;i++){var at=start.AddHours(_viewHours*i/2);_timeLabels[i].Text=at.ToOffset(BeijingUsage.Offset).ToString("MM-dd\nHH:mm",System.Globalization.CultureInfo.InvariantCulture);Canvas.SetLeft(_timeLabels[i],Math.Clamp(X(at)-16,26,PlotWidth-5));}
    }
    private void DrawHistory()
    {
        foreach(var shape in _historyShapes)_chart.Children.Remove(shape);_historyShapes.Clear();
        var ink=Brushes.Teal;
        double X(DateTimeOffset at)=>LeftInset+(at-_first).TotalHours/_viewHours*PlotWidth;
        void Add(UIElement shape){_historyShapes.Add(shape);_chart.Children.Insert(0,shape);}
        void Segment(List<RhythmPoint> run)
        {
            if(run.Count==0)return;
            var band=new Polygon{Fill=new SolidColorBrush(Color.FromArgb(35,55,140,190)),IsHitTestVisible=false};
            foreach(var point in run)band.Points.Add(new(X(point.At),Y(point.Upper)));
            foreach(var point in run.AsEnumerable().Reverse())band.Points.Add(new(X(point.At),Y(point.Lower)));
            Add(band);
            var line=new Polyline{Stroke=ink,StrokeThickness=2,IsHitTestVisible=false};
            foreach(var point in run)
            {
                line.Points.Add(new(X(point.At),Y(point.Median)));
                var dot=new Ellipse{Width=5,Height=5,Fill=ink,IsHitTestVisible=false};Canvas.SetLeft(dot,X(point.At)-2.5);Canvas.SetTop(dot,Y(point.Median)-2.5);Add(dot);
                if(run.Count==1)Add(new Line{X1=X(point.At),X2=X(point.At),Y1=Y(point.Lower),Y2=Y(point.Upper),Stroke=ink,Opacity=.4,StrokeThickness=2,IsHitTestVisible=false});
            }
            Add(line);
        }
        Segment(_points.ToList());
        for(var i=0;i<3;i++)
        {
            var at=_first.AddHours((_last-_first).TotalHours*i/2);_timeLabels[i].Text=at.ToOffset(BeijingUsage.Offset).ToString(_first.Year!=_last.Year ? "yyyy-MM-dd" : "MM-dd",System.Globalization.CultureInfo.InvariantCulture);
            Canvas.SetLeft(_timeLabels[i],Math.Clamp(X(at)-18,LeftInset-2,LeftInset+PlotWidth-36));
        }
    }
    private RhythmPoint Interpolate(DateTimeOffset at)
    {
        var right=1;while(right<_points.Count-1&&_points[right].At<at)right++;
        var a=_points[right-1];var b=_points[right];if(at==a.At)return a;if(at==b.At)return b;var t=Math.Clamp((at-a.At).TotalSeconds/Math.Max(1,(b.At-a.At).TotalSeconds),0,1);
        return new(at,a.Median+(b.Median-a.Median)*t,a.Lower+(b.Lower-a.Lower)*t,a.Upper+(b.Upper-a.Upper)*t);
    }
}

