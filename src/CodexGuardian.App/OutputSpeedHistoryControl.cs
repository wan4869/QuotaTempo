using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CodexGuardian.Core;
using UserControl=System.Windows.Controls.UserControl;
using Button=System.Windows.Controls.Button;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using Orientation=System.Windows.Controls.Orientation;
using Rectangle=System.Windows.Shapes.Rectangle;
using Point=System.Windows.Point;

namespace CodexGuardian.App;

public sealed class OutputSpeedHistoryControl : UserControl
{
    private readonly TextBlock _heading=new(){FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _summary=new(){FontSize=14,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,10)};
    private readonly ForecastExplorer _explorer=new();
    private readonly StackPanel _calls=new();
    private readonly CallDateRangePicker _rangePicker=new(){Width=286};
    private IReadOnlyDictionary<DateOnly,TurnOutputSpeed[]> _callsByDate=new Dictionary<DateOnly,TurnOutputSpeed[]>();
    private IReadOnlyList<DailyOutputSpeed> _days=[];
    private int _range=7;
    private int _callPage;
    private DateOnly? _callDate;
    private DateOnly? _selected;
    private TurnOutputSpeed[] _visibleTurns=[];
    private int _visibleDates,_availableDates;

    public int SelectedRange {get=>_rangePicker.SelectedIndex;set=>_rangePicker.SelectedIndex=value;}
    private bool _taskPreview;
    public void UseTaskPreview(){_taskPreview=true;_heading.Visibility=_rangePicker.Visibility=Visibility.Collapsed;_summary.FontSize=12;var border=(Border)Content;border.Padding=new Thickness(0);border.Margin=new Thickness(0);border.Background=Brushes.Transparent;}
    public OutputSpeedHistoryControl()
    {
        var body=new StackPanel();var header=new DockPanel();var ranges=new StackPanel{Orientation=Orientation.Horizontal};
        ranges.Children.Add(_rangePicker);
        DockPanel.SetDock(ranges,Dock.Right);header.Children.Add(ranges);header.Children.Add(_heading);
        body.Children.Add(header);body.Children.Add(_summary);body.Children.Add(_explorer);body.Children.Add(_calls);
        var surface=new Border{Child=body,Padding=new Thickness(14),Margin=new Thickness(0,16,0,0)};
        surface.SetResourceReference(Border.BackgroundProperty,"GlassCard");surface.SetResourceReference(Border.CornerRadiusProperty,"CardRadius");Content=surface;
        _rangePicker.SelectionChanged+=(_,_)=>{_range=new[]{7,30,90,365,0}[_rangePicker.SelectedIndex];_selected=null;Render();};
        _explorer.HistoryDateSelected+=date=>{if(_selected!=date){_selected=date;SelectDay(date);}};
    }
    internal void ReleaseHistory()
    {
        _callsByDate=new Dictionary<DateOnly,TurnOutputSpeed[]>();
        _days=[];
        _visibleTurns=[];
        _calls.Children.Clear();
    }

    public void SetTurns(IReadOnlyList<TurnOutputSpeed> turns)
    {
        _callsByDate=turns.GroupBy(turn=>BeijingUsage.Date(turn.At)).ToDictionary(group=>group.Key,group=>group.OrderByDescending(turn=>turn.At).ToArray());
        _days=RecordedOutputSpeed.Daily(turns);Render();
    }
    private void Render()
    {
        _heading.Text=Localization.Pick("每日平均输出速度","Daily output speed");
        _rangePicker.Relocalize();
        var today=BeijingUsage.Date(DateTimeOffset.Now);
        var dates=RecentUsageDates.Select(_days.Where(day=>day.Date<=today).Select(day=>day.Date),_range);
        var selectedDates=dates.ToHashSet();var visible=_days.Where(day=>selectedDates.Contains(day.Date)).ToArray();
        _visibleDates=dates.Length;_availableDates=_days.Count(day=>day.Date<=today);_visibleTurns=dates.SelectMany(date=>_callsByDate.GetValueOrDefault(date,[])).ToArray();
        var first=dates.FirstOrDefault(today);var end=dates.LastOrDefault(today);
        if(_selected is not null && !selectedDates.Contains(_selected.Value))_selected=null;
        _explorer.Visibility = _taskPreview && visible.Length <= 1 ? Visibility.Collapsed : Visibility.Visible;
        _explorer.SetHistory(visible,first,end,_selected);SelectDay(_selected);
    }
    private void SelectDay(DateOnly? date)
    {
        if(date!=_callDate){_callPage=0;_callDate=date;}
        _calls.Children.Clear();var day=_days.FirstOrDefault(item=>item.Date==date);
        var mean=_visibleTurns.Length>0 ? _visibleTurns.Sum(turn=>(double)turn.OutputTokens)/_visibleTurns.Sum(turn=>turn.Seconds) : 0;
        var range=_range==0 ? Localization.Pick("全部调用日","All call dates") : Localization.Pick($"最近 {_range} 个调用日",$"Latest {_range} call dates");
        var visibleDates=_visibleTurns.Select(turn=>BeijingUsage.Date(turn.At)).ToArray();
        var interval=visibleDates.Length>0 ? $"{visibleDates.Min():yyyy-MM-dd} — {visibleDates.Max():yyyy-MM-dd}" : "";
        _summary.Text=range+Localization.Pick($" · 显示 {_visibleDates}/{_availableDates} 天 · {_visibleTurns.Length} 轮",$" · showing {_visibleDates}/{_availableDates} dates · {_visibleTurns.Length} turns")+"\n"+interval+"\n"+(_visibleTurns.Length==0 ? Localization.Pick("暂无有效时长和输出记录。","No recorded output with valid timing.") : Localization.Pick($"范围均速 {mean:0.0} Token/s",$"Range average {mean:0.0} Token/s"))+(day is null ? "" : Localization.Pick($" · 选中 {day.Date:yyyy-MM-dd}：{day.Average:0.0} Token/s",$" · selected {day.Date:yyyy-MM-dd}: {day.Average:0.0} Token/s"));
        if (_taskPreview && _visibleDates == 1 && visibleDates.Length > 0)
            _summary.Text = Localization.Pick($"{visibleDates[0]:yyyy/MM/dd}    ·    {_visibleTurns.Length} 轮    ·    平均 {mean:0.0} Token/s",
                $"{visibleDates[0]:yyyy/MM/dd}    ·    {_visibleTurns.Length} turns    ·    {mean:0.0} tokens/s");
        _summary.ToolTip=Localization.Pick("实线为每日平均输出速度，浅色范围为当日各轮最低／最高均速。扣除首 Token 等待及已记录工具等待，包含推理 Token；按最后输出记录的日期归类。结束未记录时显示阶段均速，不是实时生成速度。","Line: daily output average. Band: daily min/max turn averages, excluding recorded first-token and tool waits. Includes reasoning tokens; grouped by the last output-record date. Uncompleted calls show stage averages, not streaming speed.");
        var turns=date is {} selected ? _callsByDate.GetValueOrDefault(selected,[]) : [];
        const int pageSize=30;_callPage=Math.Clamp(_callPage,0,Math.Max(0,(turns.Length-1)/pageSize));
        foreach(var turn in turns.Skip(_callPage*pageSize).Take(pageSize))
        {
            var grid=new Grid{Margin=new Thickness(0,5,0,5)};grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            grid.Children.Add(new TextBlock{Text=turn.At.ToOffset(BeijingUsage.Offset).ToString("HH:mm:ss",CultureInfo.InvariantCulture),FontSize=13});
            var value=new TextBlock{Text=$"{turn.Rate:0.0} Token/s · "+NumberDisplay.Format(turn.OutputTokens)+Localization.Pick(" 输出"," output"),FontSize=13,FontWeight=FontWeights.SemiBold};Grid.SetColumn(value,1);grid.Children.Add(value);_calls.Children.Add(grid);
            _calls.Children.Add(new TextBlock{Text=turn.TaskLabel+" · "+turn.Model+" · "+turn.Effort+(turn.IsPartial ? Localization.Pick(" · 阶段均速（结束未记录）"," · stage average (end unrecorded)") : ""),FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,7),Foreground=(Brush)FindResource("GlassMuted")});
        }
        if(turns.Length>pageSize)
        {
            var pager=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=System.Windows.HorizontalAlignment.Right,Margin=new Thickness(0,7,0,0)};
            var previous=new Button{Content="‹",IsEnabled=_callPage>0,Padding=new Thickness(10,4,10,4)};var next=new Button{Content="›",IsEnabled=(_callPage+1)*pageSize<turns.Length,Padding=new Thickness(10,4,10,4)};
            previous.Click+=(_,_)=>{_callPage--;SelectDay(date);};next.Click+=(_,_)=>{_callPage++;SelectDay(date);};
            pager.Children.Add(previous);pager.Children.Add(new TextBlock{Text=$"{_callPage+1}/{(turns.Length+pageSize-1)/pageSize}",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,8,0)});pager.Children.Add(next);_calls.Children.Add(pager);
        }
    }
}
