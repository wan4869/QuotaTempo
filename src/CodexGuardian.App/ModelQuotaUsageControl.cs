using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodexGuardian.Core;
using Button=System.Windows.Controls.Button;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Orientation=System.Windows.Controls.Orientation;

namespace CodexGuardian.App;

public sealed class ModelQuotaUsageControl : System.Windows.Controls.UserControl
{
    private readonly TextBlock _title=new(){FontSize=18,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
    private readonly StackPanel _rows=new();
    private readonly TextBlock _summary=new(){FontSize=14,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,14)};
    private readonly TextBlock _range=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
    private readonly Button _cycle;
    private readonly Button _today;
    private TokenUsageReport _report=new([]);
    private TaskQuotaUsage _attribution=new();
    private QuotaWindow? _weekly;
    private bool _todayOnly;
    private DateOnly _renderDate;
    public ModelQuotaUsageControl()
    {
        var panel=new StackPanel();
        var header=new DockPanel();
        var tabs=new StackPanel{Orientation=Orientation.Horizontal};
        _cycle=PeriodButton(Localization.Pick("本周期","This cycle"),false);
        _today=PeriodButton(Localization.Pick("今天","Today"),true);
        tabs.Children.Add(_cycle);tabs.Children.Add(_today);DockPanel.SetDock(tabs,Dock.Right);header.Children.Add(tabs);
        header.Children.Add(_title);
        panel.Children.Add(header);_summary.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");panel.Children.Add(_summary);
        panel.Children.Add(_rows);_range.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");panel.Children.Add(_range);
        Content=panel;IsVisibleChanged+=(_,_)=>{if(IsVisible)Render();};Relocalize();
    }
    private Button PeriodButton(string title,bool today)
    {
        var button=new Button{Content=title,FontSize=13,Padding=new Thickness(12,6,12,6),Margin=new Thickness(4,0,0,0),MinHeight=32};
        button.SetResourceReference(StyleProperty,"FloatingActionButton");button.Click+=(_,_)=>{_todayOnly=today;Render();};return button;
    }
    public void SetData(TokenUsageReport report,TaskQuotaUsage attribution,QuotaWindow? weekly)
    {
        var date=BeijingUsage.Date(DateTimeOffset.UtcNow);
        var changed=!ReferenceEquals(_report,report) || !ReferenceEquals(_attribution,attribution) || _weekly!=weekly || _renderDate!=date;
        _report=report;_attribution=attribution;_weekly=weekly;_renderDate=date;
        if(changed && IsVisible)Render();
    }
    public void Relocalize()
    {_title.Text=Localization.Pick("各模型周额度用量","Weekly quota by model");_cycle.Content=Localization.Pick("本周期","This cycle");_today.Content=Localization.Pick("今天","Today");Render();}
    private void Render()
    {
        if(_cycle is null)return;
        _cycle.SetResourceReference(BackgroundProperty,_todayOnly ? "GlassRaised" : "TabSelected");
        _today.SetResourceReference(BackgroundProperty,_todayOnly ? "TabSelected" : "GlassRaised");
        _cycle.FontWeight=_todayOnly ? FontWeights.Normal : FontWeights.SemiBold;
        _today.FontWeight=_todayOnly ? FontWeights.SemiBold : FontWeights.Normal;
        var data=ModelQuotaUsage.Calculate(_report,_attribution,_weekly,DateTimeOffset.UtcNow,_todayOnly);
        _rows.Children.Clear();
        _summary.Text=data.AccountUsedPoints is not { } used ? Localization.Pick("等待本周官方额度及重置时间","Waiting for the official weekly quota and reset time") : _todayOnly
            ? Localization.Pick($"今日已归因 {data.AttributedPoints:0.##}% 周额度",$"Attributed today: {data.AttributedPoints:0.##}% of weekly quota")
            : Localization.Pick($"本周期官方已用 {used}% · 已归因 {data.AttributedPoints:0.##}% · 未归因 {data.UnattributedPoints:0.##}%",$"Official cycle usage {used}% · attributed {data.AttributedPoints:0.##}% · unattributed {data.UnattributedPoints:0.##}%");
        if(data.Models.Count==0)_rows.Children.Add(new TextBlock{Text=Localization.Pick("此范围暂无可归因的本机调用","No attributable local calls in this range"),FontSize=14,Margin=new Thickness(0,4,0,4)});
        var maximum=Math.Max(.01,data.Models.MaxBy(model=>model.WeeklyPoints??0)?.WeeklyPoints??.01);
        foreach(var model in data.Models)
        {
            var row=new Grid{Margin=new Thickness(0,0,0,14)};
            row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            row.RowDefinitions.Add(new(){Height=GridLength.Auto});row.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var name=new TextBlock{Text=model.Model,FontSize=14,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,0,16,0),ToolTip=model.Model};row.Children.Add(name);
            var value=new TextBlock{Text=model.WeeklyPoints is { } points ? (points is >0 and <.005 ? "<0.01%" : $"{points:0.##}%") : Localization.Pick("未匹配","Unmatched"),FontSize=16,FontWeight=FontWeights.SemiBold,HorizontalAlignment=HorizontalAlignment.Right};Grid.SetColumn(value,1);row.Children.Add(value);
            var track=new Grid{Height=6,Margin=new Thickness(0,8,0,0)};track.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0,model.WeeklyPoints??0),GridUnitType.Star)});track.ColumnDefinitions.Add(new(){Width=new GridLength(Math.Max(0,maximum-(model.WeeklyPoints??0)),GridUnitType.Star)});
            var rail=new Border{CornerRadius=new CornerRadius(3)};rail.SetResourceReference(Border.BackgroundProperty,"GlassLine");Grid.SetColumnSpan(rail,2);track.Children.Add(rail);
            if(model.WeeklyPoints is >0)track.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=UsageHistoryControl.ModelBrush(model.Model)});
            Grid.SetRow(track,1);row.Children.Add(track);
            var detail=new TextBlock{Text=NumberDisplay.Compact(model.Tokens)+" Token",FontSize=12,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(14,6,0,0),ToolTip=Localization.Pick($"已匹配观测的 Token 占比 {model.Coverage:0.#}%",$"Tokens matched to observations: {model.Coverage:0.#}%")};detail.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");Grid.SetColumn(detail,1);Grid.SetRow(detail,1);row.Children.Add(detail);_rows.Children.Add(row);
        }
        _range.Text=$"{data.Start.ToOffset(BeijingUsage.Offset):MM-dd HH:mm} — {data.End.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}\n"+
            Localization.Pick("按账户额度变化与模型计价归因估算；不是官方逐模型账单。","Estimated attribution from account quota changes and model pricing; not an official per-model bill.");
    }
}
