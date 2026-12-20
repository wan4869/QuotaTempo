using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using Button=System.Windows.Controls.Button;
using Brush=System.Windows.Media.Brush;
using Orientation=System.Windows.Controls.Orientation;
using Path=System.Windows.Shapes.Path;

namespace CodexGuardian.App;

public sealed class DailyConversationRankingControl : Border
{
    private readonly Button _dateButton=new();
    private readonly Button _next;
    private readonly TextBlock _dateText=new();
    private readonly TextBlock _count=new(){FontSize=12};
    private readonly TextBlock _total=new(){FontSize=12,FontWeight=FontWeights.SemiBold,HorizontalAlignment=System.Windows.HorizontalAlignment.Right};
    private readonly TextBlock _footer=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,22)};
    private readonly TextBlock _empty=new(){FontSize=13,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(14,44,14,48),Text="正在读取当天用量…"};
    private readonly StackPanel _table=new();
    private readonly HashSet<string> _expandedRows=[];
    private readonly Button _more=new();
    private bool _showAll;
    private readonly Popup _calendar=new(){AllowsTransparency=true,StaysOpen=false,Placement=PlacementMode.Bottom};
    private readonly ScheduleDateTimePicker _picker=new(true);
    private readonly List<Grid> _rowGrids=[];
    private CodexUsageIndex? _index;
    private TaskQuotaUsage? _quota;
    private DateOnly _date=BeijingUsage.Date(DateTimeOffset.UtcNow);
    private DateOnly _today=BeijingUsage.Date(DateTimeOffset.UtcNow);
    private bool _settingDate;

    public DailyConversationRankingControl()
    {
        Padding=new Thickness(0,24,0,0);BorderThickness=new Thickness(0,1,0,0);SetResourceReference(BorderBrushProperty,"GlassLine");
        var body=new StackPanel();Child=body;
        var header=new Grid{Margin=new Thickness(0,0,0,18)};
        header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        header.RowDefinitions.Add(new(){Height=GridLength.Auto});header.RowDefinitions.Add(new(){Height=GridLength.Auto});body.Children.Add(header);
        var title=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,22,8),VerticalAlignment=VerticalAlignment.Center};
        title.Children.Add(Text("每日对话额度排行",16,true));
        var info=new Button{Width=25,Height=25,Padding=new Thickness(4),Margin=new Thickness(6,0,0,0)};AutoPausePanel.StyleButton(info);info.Padding=new Thickness(4);
        info.Content=Icon("M8,1 A7,7 0 1 1 7.99,1 M8,7 L8,11 M8,4 L8,4.5",16);
        info.ToolTip="按所选日期内的周额度消耗排序。同一对话的调用合并，子任务并入所属对话；继承的历史不重复计费。额度按官方余额变化分摊估算。";
        System.Windows.Automation.AutomationProperties.SetName(info,"查看额度统计口径");title.Children.Add(info);header.Children.Add(title);
        var dates=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,8),HorizontalAlignment=System.Windows.HorizontalAlignment.Right};Grid.SetColumn(dates,1);header.Children.Add(dates);
        SizeChanged+=(_,_)=>{var narrow=ActualWidth<600;Grid.SetRow(dates,narrow?1:0);Grid.SetColumn(dates,narrow?0:1);Grid.SetColumnSpan(dates,narrow?2:1);Grid.SetColumnSpan(title,narrow?2:1);dates.HorizontalAlignment=narrow?System.Windows.HorizontalAlignment.Left:System.Windows.HorizontalAlignment.Right;};
        var previous=Arrow(false,"排行前一天");previous.Click+=(_,_)=>SelectDate(_date.AddDays(-1));dates.Children.Add(previous);
        AutoPausePanel.StyleButton(_dateButton);_dateButton.Padding=new Thickness(11,8,11,8);_dateButton.BorderThickness=new Thickness(1);_dateButton.SetResourceReference(BorderBrushProperty,"GlassLine");
        var dateContent=new StackPanel{Orientation=Orientation.Horizontal};var calendarIcon=Icon("M2,4 L14,4 L14,15 L2,15 Z M5,2 L5,6 M11,2 L11,6 M2,8 L14,8",16);calendarIcon.Margin=new Thickness(0,0,8,0);dateContent.Children.Add(calendarIcon);
        _dateText.FontSize=12;dateContent.Children.Add(_dateText);var chevron=Icon("M2,5 L6,9 L10,5",12);chevron.Margin=new Thickness(9,0,0,0);dateContent.Children.Add(chevron);_dateButton.Content=dateContent;dates.Children.Add(_dateButton);
        var next=Arrow(true,"排行后一天");_next=next;next.Click+=(_,_)=>SelectDate(_date.AddDays(1));dates.Children.Add(next);
        var today=new Button{Content="今天",FontSize=12};AutoPausePanel.StyleButton(today);today.Visibility=Visibility.Collapsed;today.Click+=(_,_)=>SelectDate(BeijingUsage.Date(DateTimeOffset.UtcNow));dates.Children.Add(today);
        _calendar.PlacementTarget=_dateButton;
        var calendarSurface=new Border{Width=306,Padding=new Thickness(16),CornerRadius=new CornerRadius(12),Margin=new Thickness(10,7,10,12),Child=_picker,
            Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=20,ShadowDepth=4,Opacity=.16}};
        calendarSurface.SetResourceReference(BackgroundProperty,"GlassSurface");_calendar.Child=calendarSurface;body.Children.Add(_calendar);
        _dateButton.Click+=(_,_)=>
        {
            if(!_calendar.IsOpen){_settingDate=true;_picker.SetValue(new DateTimeOffset(_date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset));_settingDate=false;}
            _calendar.IsOpen=!_calendar.IsOpen;
        };
        _picker.SelectionChanged+=()=>{if(_settingDate)return;SelectDate(_picker.SelectedDate);_calendar.IsOpen=false;_dateButton.Focus();};
        var summary=new Grid{Margin=new Thickness(0,0,0,10)};summary.Children.Add(_count);summary.Children.Add(_total);body.Children.Add(summary);
        body.Children.Add(_table);body.Children.Add(_empty);AutoPausePanel.StyleButton(_more);_more.HorizontalAlignment=System.Windows.HorizontalAlignment.Left;_more.FontSize=12;_more.Margin=new Thickness(0,10,0,0);_more.Click+=(_,_)=>{_showAll=!_showAll;Render();};body.Children.Add(_more);body.Children.Add(_footer);
        foreach(var text in new[]{_count,_footer,_empty})text.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");
        _total.SetResourceReference(TextBlock.ForegroundProperty,"GlassInk");
        _dateText.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
        SizeChanged+=(_,_)=>LayoutRows();UpdateDate();
    }

    internal void ReleaseHistory()
    {
        _index=null;
        _quota=null;
        _rowGrids.Clear();
        _table.Children.Clear();
    }

    public void SetData(CodexUsageIndex index,TaskQuotaUsage quota)
    {
        var today=BeijingUsage.Date(DateTimeOffset.UtcNow);var changedDay=today!=_today;
        if(!changedDay && ReferenceEquals(_index,index) && ReferenceEquals(_quota,quota))return;
        if(changedDay && _date==_today)_date=today;
        _today=today;_index=index;_quota=quota;Render();
    }
    public void SelectDate(DateOnly date){_showAll=false;_date=date;UpdateDate();Render();}
    private void UpdateDate()
    {
        _dateText.Text=_date.ToString("yyyy/MM/dd",CultureInfo.InvariantCulture);_next.IsEnabled=_date<BeijingUsage.Date(DateTimeOffset.UtcNow);
        System.Windows.Automation.AutomationProperties.SetName(_dateButton,"选择排行日期 "+_dateText.Text);
    }
    private void Render()
    {
        UpdateDate();if(_index is null || _quota is null)return;
        var result=DailyConversationQuotaRanking.Calculate(_index,_quota,_date,DateTimeOffset.UtcNow);
        _table.Children.Clear();_rowGrids.Clear();
        _count.Text=result.Entries.Count==0 ? "暂无可排名记录" : $"前 {result.Entries.Count} 名"+(_date==_today ? " · 截至目前" : "");
        _total.Text=$"合计 ≈ {result.TopPoints:0.00}% 周额度";_total.Visibility=result.Entries.Count>0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Visibility=result.Entries.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text=result.ConversationsWithUsage==0 ? "这一天暂无可展示的记录" : $"这一天的额度尚未匹配\n已有 {result.ConversationsWithUsage} 个对话用量，缺少可归属到当天的额度观测。";
        _footer.Text=result.PartiallyMatchedConversations>0 ? $"仅按已匹配额度排名；{result.PartiallyMatchedConversations} 个对话含未匹配用量。" : "按周额度分摊估算，未匹配的用量不计为零。";
        _footer.Visibility=result.Entries.Count>0 ? Visibility.Visible : Visibility.Collapsed;
        _more.Visibility=result.Entries.Count>5?Visibility.Visible:Visibility.Collapsed;_more.Content=_showAll?"收起对话":"查看全部 "+result.Entries.Count+" 个对话";if(result.Entries.Count==0)return;
        var heading=RowGrid();heading.Background=Resource("GlassRaised");
        var labels=new[]{"#","对话","周额度消耗","Token"};
        for(var i=0;i<4;i++){var label=Text(labels[i],11);label.Margin=new Thickness(i==0?9:0,10,i==2?22:0,10);label.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");if(i>=2)label.TextAlignment=TextAlignment.Right;Grid.SetColumn(label,i);heading.Children.Add(label);}
        _table.Children.Add(heading);
        for(var i=0;i<(_showAll?result.Entries.Count:Math.Min(5,result.Entries.Count));i++)
        {
            var entry=result.Entries[i];var row=RowGrid();row.Margin=new Thickness(0,16,0,16);
            var rank=Text((i+1).ToString(CultureInfo.InvariantCulture),13,i==0);rank.Margin=new Thickness(9,0,0,0);rank.SetResourceReference(TextBlock.ForegroundProperty,i==0?"AccentInk":"GlassMuted");row.Children.Add(rank);
            var names=new StackPanel{Margin=new Thickness(0,0,12,0)};names.Children.Add(Text(entry.Name,12));
            if(entry.ProjectName.Length>0){var project=Text(entry.ProjectName,11);project.Margin=new Thickness(0,3,0,0);project.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");names.Children.Add(project);}
            names.ToolTip=entry.Name;
            var expanded=_expandedRows.Contains(entry.ThreadId);
            var arrow=new Button{Content=DisclosureIcon(expanded),Margin=new Thickness(0,0,4,0)};
            FluentIcons.StyleCompactAction(arrow);arrow.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button"><Border Background="Transparent"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter Property="Opacity" Value="0.65"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");arrow.Width=28;arrow.Height=28;arrow.Padding=new Thickness(0);arrow.Background=System.Windows.Media.Brushes.Transparent;System.Windows.Automation.AutomationProperties.SetName(arrow,(expanded?"收起":"展开")+entry.Name+"的当日模型用量");
            row.Children.Remove(rank);var rankRow=new StackPanel{Orientation=Orientation.Horizontal};rankRow.Children.Add(arrow);rank.Margin=new Thickness(0);rankRow.Children.Add(rank);row.Children.Add(rankRow);Grid.SetColumn(names,1);row.Children.Add(names);
            var quota=new StackPanel{HorizontalAlignment=System.Windows.HorizontalAlignment.Right,Margin=new Thickness(0,0,22,0)};
            var value=Text(entry.WeeklyPoints<.005?"<0.01%":$"≈ {entry.WeeklyPoints:0.00}%",13,true);value.TextAlignment=TextAlignment.Right;value.SetResourceReference(TextBlock.ForegroundProperty,"AccentInk");quota.Children.Add(value);
            quota.ToolTip=$"本日记录 {NumberDisplay.Format(entry.Tokens)} Token，额度匹配覆盖 {entry.Coverage:0.#}%。";Grid.SetColumn(quota,2);row.Children.Add(quota);
            var tokens=Text(NumberDisplay.Format(entry.Tokens),12);tokens.TextAlignment=TextAlignment.Right;tokens.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");Grid.SetColumn(tokens,3);row.Children.Add(tokens);
            var rowsBody=new StackPanel();rowsBody.Children.Add(row);
            var breakdown=new StackPanel{Margin=new Thickness(16,8,16,12)};
            var reveal=new Border{Child=breakdown,Margin=new Thickness(64,0,0,0),CornerRadius=new CornerRadius(8),ClipToBounds=true,Height=expanded?double.NaN:0,IsHitTestVisible=expanded};reveal.SetResourceReference(BackgroundProperty,"GlassRaised");
            if(expanded)FillModels(breakdown,entry.ThreadId);
            rowsBody.Children.Add(reveal);
            arrow.Click+=(_,_)=>
            {
                var show=!_expandedRows.Contains(entry.ThreadId);
                if(show){_expandedRows.Add(entry.ThreadId);FillModels(breakdown,entry.ThreadId);}else _expandedRows.Remove(entry.ThreadId);
                AnimateDisclosure(reveal,breakdown,(FrameworkElement)arrow.Content,show,()=>_expandedRows.Contains(entry.ThreadId)==show);
                System.Windows.Automation.AutomationProperties.SetName(arrow,(show?"收起":"展开")+entry.Name+"的当日模型用量");
            };
            var line=new Border{BorderThickness=new Thickness(0,0,0,i==result.Entries.Count-1?0:1),Child=rowsBody};line.SetResourceReference(BorderBrushProperty,"GlassLine");_table.Children.Add(line);
        }
        LayoutRows();
    }
    private void FillModels(StackPanel panel,string id)
    {
        panel.Children.Clear();
        var task=_index!.Tasks.First(item=>item.Thread.Id==id);
        var rows=task.Rows.Where(row=>BeijingUsage.Date(row.Timestamp)==_date && row.Timestamp<=DateTimeOffset.UtcNow).DistinctBy(row=>row.ResponseId);
        foreach(var group in rows.GroupBy(row=>ModelIdentity.Normalize(row.Model)).OrderByDescending(group=>group.Sum(row=>row.Usage.TotalTokens)))
        {
            var grid=new Grid{Margin=new Thickness(0,8,0,8)};grid.ColumnDefinitions.Add(new());grid.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            var name=new StackPanel();var heading=new StackPanel{Orientation=Orientation.Horizontal};heading.Children.Add(new System.Windows.Shapes.Ellipse{Width=7,Height=7,Fill=UsageHistoryControl.ModelBrush(group.Key),Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});var label=Text(group.Key,12,true);heading.Children.Add(label);name.Children.Add(heading);
            var effort=Text(string.Join(" / ",group.Select(row=>row.Effort).Distinct())+" · "+string.Join(" / ",group.Select(row=>row.ServiceTier??"速度未记录").Distinct()),11);effort.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");effort.Margin=new Thickness(0,4,0,0);name.Children.Add(effort);grid.Children.Add(name);
            var usage=new StackPanel{HorizontalAlignment=System.Windows.HorizontalAlignment.Right};var tokens=Text(NumberDisplay.Format(group.Sum(row=>row.Usage.TotalTokens))+" Token",12);tokens.TextAlignment=TextAlignment.Right;usage.Children.Add(tokens);
            var points=_quota!.ForPeriod(group,_date,_date,BeijingUsage.Offset).Points;var cost=Text(CostDisplay.FromRows(group)+" · "+(points is {} value?$"≈ {value:0.##}% 周额度":"额度未匹配"),12);cost.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");cost.Margin=new Thickness(0,4,0,0);usage.Children.Add(cost);Grid.SetColumn(usage,1);grid.Children.Add(usage);panel.Children.Add(grid);
            var input=group.Sum(row=>row.Usage.InputTokens);var cached=group.Sum(row=>row.Usage.CachedInputTokens);var output=group.Sum(row=>row.Usage.OutputTokens);
            var composition=new Grid{Height=5,Margin=new Thickness(0,2,0,8)};var values=new[]{Math.Max(0,input-cached),cached,output};var colors=new[]{"#A5B5D1","#6983BD","#C0A3D9"};
            for(var part=0;part<3;part++){composition.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0,values[part]),GridUnitType.Star)});var segment=new Border{Background=(Brush)new BrushConverter().ConvertFromString(colors[part])!};Grid.SetColumn(segment,part);composition.Children.Add(segment);}panel.Children.Add(composition);
            var counts=Text($"未缓存输入 {NumberDisplay.Format(Math.Max(0,input-cached))} · 缓存输入 {NumberDisplay.Format(cached)} · 输出 {NumberDisplay.Format(output)}",11);counts.TextWrapping=TextWrapping.Wrap;counts.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");panel.Children.Add(counts);
        }
    }
    private static Viewbox DisclosureIcon(bool expanded)
    {
        var canvas=new Canvas{Width=24,Height=24,IsHitTestVisible=false};
        var path=new Path{Data=Geometry.Parse("M9,6 L15,12 L9,18"),StrokeThickness=1.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"GlassMuted");canvas.Children.Add(path);
        return new Viewbox{Width=16,Height=16,Child=canvas,IsHitTestVisible=false,RenderTransformOrigin=new System.Windows.Point(.5,.5),RenderTransform=new RotateTransform(expanded?90:0)};
    }
    private static void AnimateDisclosure(Border reveal,StackPanel content,FrameworkElement icon,bool expanded,Func<bool> isCurrent)
    {
        var rotation=(RotateTransform)icon.RenderTransform;
        var start=reveal.ActualHeight;var angle=rotation.Angle;
        reveal.BeginAnimation(HeightProperty,null);rotation.BeginAnimation(RotateTransform.AngleProperty,null);content.BeginAnimation(OpacityProperty,null);
        content.Measure(new System.Windows.Size(Math.Max(1,reveal.ActualWidth),double.PositiveInfinity));var target=expanded?content.DesiredSize.Height:0;
        reveal.IsHitTestVisible=expanded;
        if(System.Windows.Application.Current is App {Settings.ReduceMotion:true}){reveal.Height=expanded?double.NaN:0;content.Opacity=1;rotation.Angle=expanded?90:0;return;}
        reveal.Height=start;content.Opacity=1;rotation.Angle=expanded?90:0;
        var easing=new System.Windows.Media.Animation.CubicEase{EasingMode=System.Windows.Media.Animation.EasingMode.EaseOut};
        var height=new System.Windows.Media.Animation.DoubleAnimation(start,target,TimeSpan.FromMilliseconds(200)){EasingFunction=easing,FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop};
        height.Completed+=(_,_)=>{if(isCurrent())reveal.Height=expanded?double.NaN:0;};
        reveal.BeginAnimation(HeightProperty,height);
        rotation.BeginAnimation(RotateTransform.AngleProperty,new System.Windows.Media.Animation.DoubleAnimation(angle,expanded?90:0,TimeSpan.FromMilliseconds(180)){EasingFunction=easing});
        content.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(expanded?.35:1,expanded?1:0,TimeSpan.FromMilliseconds(160)){FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
    }
    private Grid RowGrid()
    {
        var grid=new Grid();foreach(var width in new[]{new GridLength(64),new GridLength(1,GridUnitType.Star),new GridLength(180),new GridLength(150)})grid.ColumnDefinitions.Add(new(){Width=width});
        _rowGrids.Add(grid);return grid;
    }
    private void LayoutRows()
    {
        var hideTokens=ActualWidth<600;var compact=ActualWidth<800;
        foreach(var row in _rowGrids)
        {
            row.ColumnDefinitions[2].Width=new GridLength(hideTokens?100:compact?137:180);row.ColumnDefinitions[3].Width=new GridLength(hideTokens?0:compact?121:150);
            foreach(var child in row.Children.OfType<FrameworkElement>())if(Grid.GetColumn(child)==3)child.Visibility=hideTokens?Visibility.Collapsed:Visibility.Visible;
        }
    }
    private static TextBlock Text(string text,double size,bool bold=false)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center,Typography={NumeralAlignment=FontNumeralAlignment.Tabular}};
    private static Path Icon(string data,double size){var path=new Path{Data=Geometry.Parse(data),StrokeThickness=1.4,Width=size,Height=size,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"GlassMuted");return path;}
    private static Button Arrow(bool next,string label)
    {
        var button=new Button{Width=31,Height=34,Margin=new Thickness(2,0,2,0)};AutoPausePanel.StyleButton(button);button.Padding=new Thickness(8);
        button.Content=Icon(next?"M4,2 L10,8 L4,14":"M10,2 L4,8 L10,14",14);System.Windows.Automation.AutomationProperties.SetName(button,label);return button;
    }
    private Brush Resource(string key)=>(Brush)FindResource(key);
}
