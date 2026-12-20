using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using Button=System.Windows.Controls.Button;
using ProgressBar=System.Windows.Controls.ProgressBar;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using Orientation=System.Windows.Controls.Orientation;

namespace CodexGuardian.App;

public sealed class DailyUsageDetailsView : Border
{
    private TokenUsageReport _report;
    private CodexUsageIndex _index;
    private TaskQuotaUsage _quota;
    private readonly bool _official;
    private readonly StackPanel _body=new();
    private readonly TextBlock _breadcrumb=new(){FontSize=12};
    private readonly Button _back;
    private DateOnly _date;
    private DateOnly _end;
    private string? _session;
    private int _group;
    private int _requestLimit=30;
    public event Action? CloseRequested;

    public DailyUsageDetailsView(TokenUsageReport report,CodexUsageIndex index,TaskQuotaUsage quota,DateOnly date,DateOnly end,bool official,ResourceDictionary theme)
    {
        _report=report;_index=index;_quota=quota;_date=date;_end=end;_official=official;Resources.MergedDictionaries.Add(theme);
        Width=660;MaxWidth=660;HorizontalAlignment=System.Windows.HorizontalAlignment.Right;Margin=new Thickness(24);CornerRadius=new CornerRadius(16);BorderThickness=new Thickness(1);Focusable=true;
        SetResourceReference(BackgroundProperty,"GlassSurface");SetResourceReference(BorderBrushProperty,"GlassLine");
        var root=new Grid();root.RowDefinitions.Add(new(){Height=new GridLength(60)});root.RowDefinitions.Add(new());Child=root;
        var header=new Grid{Margin=new Thickness(24,0,24,0)};header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var trail=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};_back=Action("‹",()=>{_session=null;Render();});_back.ToolTip="返回每日对话";_back.Width=26;trail.Children.Add(_back);_breadcrumb.Margin=new Thickness(8,0,0,0);trail.Children.Add(_breadcrumb);header.Children.Add(trail);
        var close=Action("×",()=>CloseRequested?.Invoke());close.Width=28;close.FontSize=21;close.ToolTip=Localization.Pick("关闭用量详情 (Esc)", "Close usage details (Esc)");
        System.Windows.Automation.AutomationProperties.SetAutomationId(close,"CloseDailyDetails");
        System.Windows.Automation.AutomationProperties.SetName(close,(string)close.ToolTip);
        Grid.SetColumn(close,1);header.Children.Add(close);
        var headerRule=new Border{Child=header,BorderThickness=new Thickness(0,0,0,1)};headerRule.SetResourceReference(BorderBrushProperty,"GlassLine");root.Children.Add(headerRule);
        var scroll=new ScrollViewer{Content=_body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new Thickness(32,24,32,24)};Grid.SetRow(scroll,1);root.Children.Add(scroll);
        Loaded+=(_,_)=>{if(Parent is FrameworkElement parent)MaxWidth=Math.Max(0,parent.ActualWidth-48);};
        KeyDown+=(_,e)=>{if(e.Key==Key.Escape){CloseRequested?.Invoke();e.Handled=true;}};
        Render();
    }
    internal void ReleaseHistory()
    {
        _body.Children.Clear();
        _index=new([],[]);
        _report=new([]);
        _quota=new();
    }

    internal void ResumeHistory(TokenUsageReport report,CodexUsageIndex index,TaskQuotaUsage quota)
    {
        _index=index;
        _report=report;
        _quota=quota;
        Render();
    }

    private TokenUsageRow[] DayRows()=>_report.Rows.Where(row=>row.Timestamp<=DateTimeOffset.UtcNow && (_official?DateOnly.FromDateTime(row.Timestamp.UtcDateTime):BeijingUsage.Date(row.Timestamp))>=_date && (_official?DateOnly.FromDateTime(row.Timestamp.UtcDateTime):BeijingUsage.Date(row.Timestamp))<=_end).ToArray();
    private string Title(string session,IEnumerable<TokenUsageRow> rows)=>_index.Tasks.FirstOrDefault(task=>task.Thread.Id==session)?.Thread.Name??_report.LabelFor(rows.First());
    private void Render()
    {
        _body.Children.Clear();_back.IsEnabled=_session is not null;_breadcrumb.Text=_session is null?"每日详情":"每日详情 / 对话用量";
        var all=DayRows();var rows=_session is null?all:all.Where(row=>row.SessionId==_session).ToArray();
        var dateRow=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,20)};
        dateRow.Children.Add(Action("‹",()=>MoveDate(-1)));dateRow.Children.Add(Text(_date.ToString("yyyy/MM/dd",CultureInfo.InvariantCulture)+(_end==_date?"":" — "+_end.ToString("yyyy/MM/dd",CultureInfo.InvariantCulture)),12));
        var next=Action("›",()=>MoveDate(1));next.IsEnabled=_end<BeijingUsage.Date(DateTimeOffset.UtcNow);dateRow.Children.Add(next);_body.Children.Add(dateRow);
        _body.Children.Add(Text(_session is null?(_date==_end?"每日用量":"区间用量"):rows.Length==0?"所选对话":Title(_session,rows),20,true));
        var subtitle=Text(_session is null?$"{all.Select(row=>row.SessionId).Distinct().Count()} 个对话 · 本机记录":"仅统计所选时段",12);subtitle.Margin=new Thickness(0,8,0,0);Muted(subtitle);_body.Children.Add(subtitle);
        if(_official){var note=Text("这里展示本机同日明细；官方日汇总不提供逐对话记录。",12);note.Margin=new Thickness(0,8,0,0);Muted(note);_body.Children.Add(note);}
        var total=rows.Sum(row=>row.Usage.TotalTokens);var metrics=new Grid{Margin=new Thickness(0,24,0,0)};
        foreach(var weight in new[]{1.2,1d,1d})metrics.ColumnDefinitions.Add(new(){Width=new GridLength(weight,GridUnitType.Star)});
        var values=new[]{("Token",NumberDisplay.Format(total)),("周额度消耗",Quota(rows)),("API 参考价值",CostDisplay.FromRows(rows))};
        for(var i=0;i<values.Length;i++){var cell=new StackPanel{Margin=new Thickness(0,0,16,0)};var caption=Text(values[i].Item1,12);Muted(caption);cell.Children.Add(caption);var value=Text(values[i].Item2,20,true);value.Margin=new Thickness(0,8,0,0);cell.Children.Add(new Viewbox{Child=value,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=System.Windows.HorizontalAlignment.Left,MaxHeight=36});Grid.SetColumn(cell,i);metrics.Children.Add(cell);}_body.Children.Add(metrics);
        var distribution=Section();var tabs=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,20)};distribution.Children.Add(tabs);
        var captions=new[]{"模型","推理档位","速度模式"};for(var i=0;i<captions.Length;i++){var mode=i;var button=Action(captions[i],()=>{_group=mode;Render();});button.Margin=new Thickness(0);button.Padding=new Thickness(12,10,12,10);button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,_group==i?"AccentInk":"GlassMuted");var edge=new Border{Child=button,BorderThickness=new Thickness(0,0,0,_group==i?2:0)};edge.SetResourceReference(BorderBrushProperty,"AccentInk");tabs.Children.Add(edge);}
        string KeyFor(TokenUsageRow row)=>_group switch{1=>string.IsNullOrWhiteSpace(row.Effort)?"未记录":row.Effort,2=>string.IsNullOrWhiteSpace(row.ServiceTier)?"未记录":row.ServiceTier,_=>ModelIdentity.Normalize(row.Model)};
        foreach(var group in rows.GroupBy(KeyFor).OrderByDescending(group=>group.Sum(row=>row.Usage.TotalTokens)))
        {
            var amount=group.Sum(row=>row.Usage.TotalTokens);var share=amount*100d/Math.Max(1,total);var brush=_group==0?UsageHistoryControl.ModelBrush(group.Key):Resource("AccentInk");
            var line=new Grid{Margin=new Thickness(0,0,0,10)};line.ColumnDefinitions.Add(new());line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var label=Text(_group==0 ? DashboardWindow.DisplayModel(group.Key) : group.Key,14);label.Foreground=brush;line.Children.Add(label);var ratio=Text($"{share:0.0}%",12);Grid.SetColumn(ratio,1);line.Children.Add(ratio);distribution.Children.Add(line);
            distribution.Children.Add(new ProgressBar{Value=share,Maximum=100,Height=7,MinHeight=7,Foreground=brush,Background=Resource("GlassLine"),BorderThickness=new Thickness(0)});
            var detail=new Grid{Margin=new Thickness(0,8,0,20)};detail.ColumnDefinitions.Add(new());detail.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var tokens=Text(NumberDisplay.Format(amount)+" Token",12);Muted(tokens);detail.Children.Add(tokens);var points=Text(Quota(group),12);Muted(points);Grid.SetColumn(points,1);detail.Children.Add(points);distribution.Children.Add(detail);
        }
        if(rows.Length==0)distribution.Children.Add(Text("这一天暂无本机调用记录",13));
        var calls=Section();calls.Children.Add(Text(_session is null?"当日对话":"当日调用",16,true));
        if(_session is null)
        {
            foreach(var conversation in all.GroupBy(row=>row.SessionId).OrderByDescending(group=>group.Sum(row=>row.Usage.TotalTokens)))
            {
                var id=conversation.Key;var button=Action("",()=>{_session=id;_requestLimit=30;Render();});button.HorizontalContentAlignment=System.Windows.HorizontalAlignment.Stretch;button.Padding=new Thickness(0,14,0,14);
                var line=new Grid();line.ColumnDefinitions.Add(new(){Width=new GridLength(20)});line.ColumnDefinitions.Add(new());line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});line.Children.Add(Text("›",16));var name=Text(Title(id,conversation),13);Grid.SetColumn(name,1);line.Children.Add(name);var info=new StackPanel{Margin=new Thickness(12,0,0,0)};info.Children.Add(Text(NumberDisplay.Format(conversation.Sum(row=>row.Usage.TotalTokens)),13,true));var q=Text(Quota(conversation),11);Muted(q);info.Children.Add(q);Grid.SetColumn(info,2);line.Children.Add(info);button.Content=line;calls.Children.Add(Rule(button));
            }
        }
        else foreach(var request in rows.OrderByDescending(row=>row.Timestamp).Take(_requestLimit))
        {
            var line=new Grid{Margin=new Thickness(0,12,0,12)};line.ColumnDefinitions.Add(new());line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});var name=new StackPanel();name.Children.Add(Text(request.Timestamp.ToOffset(_official?TimeSpan.Zero:BeijingUsage.Offset).ToString("HH:mm:ss",CultureInfo.InvariantCulture)+" · "+request.Model,12));var effort=Text(request.Effort,11);Muted(effort);name.Children.Add(effort);line.Children.Add(name);var info=new StackPanel();info.Children.Add(Text(NumberDisplay.Format(request.Usage.TotalTokens)+" Token",12));var cost=Text(CostDisplay.FromRows([request]),11);Muted(cost);info.Children.Add(cost);Grid.SetColumn(info,1);line.Children.Add(info);calls.Children.Add(Rule(line));
        }
        if(_session is not null && rows.Length>_requestLimit)calls.Children.Add(Action("显示更多调用",()=>{_requestLimit+=30;Render();}));
        var basis=Text("额度按官方余额变化与本机调用分摊估算，未匹配不计为零。",11);basis.Margin=new Thickness(0,24,0,0);Muted(basis);_body.Children.Add(basis);
    }
    private void MoveDate(int days){days*=(_end.DayNumber-_date.DayNumber+1);_date=_date.AddDays(days);_end=_end.AddDays(days);_session=null;_requestLimit=30;Render();}
    private string Quota(IEnumerable<TokenUsageRow> rows)=>_quota.ForRows(rows.ToArray()).Points is {} points?$"≈ {points:0.##}%":"未匹配";
    private StackPanel Section(){var content=new StackPanel();var border=new Border{Child=content,Margin=new Thickness(0,28,0,0),Padding=new Thickness(0,20,0,0),BorderThickness=new Thickness(0,1,0,0)};border.SetResourceReference(BorderBrushProperty,"GlassLine");_body.Children.Add(border);return content;}
    private static Border Rule(UIElement child){var b=new Border{Child=child,BorderThickness=new Thickness(0,0,0,1)};b.SetResourceReference(BorderBrushProperty,"GlassLine");return b;}
    private static Button Action(string label,Action action){var b=new Button{Content=label,Margin=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};AutoPausePanel.StyleButton(b);b.BorderThickness=new Thickness(1);b.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button"><Border Padding="{TemplateBinding Padding}" Background="Transparent" BorderThickness="0,0,0,1" BorderBrush="Transparent" x:Name="Face"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{DynamicResource AccentInk}"/></Trigger><Trigger Property="IsMouseOver" Value="True"><Setter Property="Opacity" Value="0.75"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");if(label is "‹" or "›" or "×")
        {b.Padding=new Thickness(4);b.Content=new System.Windows.Shapes.Path{Data=Geometry.Parse(label=="×"?"M2,2 L12,12 M12,2 L2,12":label=="‹"?"M9,2 L4,7 L9,12":"M4,2 L9,7 L4,12"),Width=14,Height=14,StrokeThickness=1.4,Stroke=Brushes.SlateGray,IsHitTestVisible=false};}
        b.Click+=(_,_)=>action();return b;}
    private static TextBlock Text(string text,double size,bool bold=false)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    private static void Muted(TextBlock text)=>text.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");
    private Brush Resource(string name)=>(Brush)FindResource(name);
}
