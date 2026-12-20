using System.Windows;
using System.Windows.Controls;
using CodexGuardian.Core;
using Brushes=System.Windows.Media.Brushes;

namespace CodexGuardian.App;

public sealed class ApiValueSummary : Border
{
    private readonly TextBlock _value=new(){FontSize=26,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,0)};
    private readonly TextBlock _period=new(){FontSize=14,Foreground=Brushes.Gray,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0)};
    private readonly TextBlock _heading=new(){FontSize=16};
    private DateTimeOffset? _first;
    private ApiValue? _total;
    private DateTimeOffset _readAt;
    private DateTimeOffset _cutoff;
    private bool _loading;
    private int _revision=-1;
    public ApiValueSummary()
    {
        CornerRadius=new CornerRadius(0);SetResourceReference(BackgroundProperty,"GlassCard");Padding=new Thickness(0,12,0,12);
        _period.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");
        BorderThickness=new Thickness(0);
        var body=new Grid();body.ColumnDefinitions.Add(new());body.ColumnDefinitions.Add(new(){Width=GridLength.Auto});body.RowDefinitions.Add(new(){Height=GridLength.Auto});body.RowDefinitions.Add(new(){Height=GridLength.Auto});Child=body;
        _heading.FontSize=12;_value.FontSize=13;_value.Margin=new Thickness(12,0,0,0);Grid.SetColumn(_value,1);_period.FontSize=11;_period.Visibility=Visibility.Collapsed;Grid.SetRow(_period,1);Grid.SetColumnSpan(_period,2);
        body.Children.Add(_heading);body.Children.Add(_value);body.Children.Add(_period);RefreshDisplay();
    }
    public void RefreshDisplay()
    {
        _heading.Text=Localization.Pick("截至目前 · 累计 API 参考价值","All-time estimated API value");
        _value.Text=_total is null?Localization.Pick("正在计算…","Calculating…"):CostDisplay.Format(_total);ToolTip=CostDisplay.Basis;
        if(_readAt!=default)_period.Text=_first is {} first ? Localization.Pick($"{first.ToOffset(BeijingUsage.Offset):yyyy-MM-dd} — {_readAt.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm} · 本机历史记录（含归档），非实际账单",$"{first.ToOffset(BeijingUsage.Offset):yyyy-MM-dd} — {_readAt.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm} · Local history including archives, not a bill") : Localization.Pick("暂无本机用量记录","No local usage records");
    }
    public async Task RefreshAsync(TokenUsageReport report,DateTimeOffset cutoff)
    {
        if(_loading)return;
        RefreshDisplay();
        var revision=ApiEquivalentCost.Revision;
        if(revision==_revision && cutoff==_cutoff && DateTimeOffset.UtcNow-_readAt<TimeSpan.FromMinutes(1))return;
        _loading=true;
        try
        {
            var now=DateTimeOffset.UtcNow;
            var result=await Task.Run(()=>
            {
                var rows=report.Rows.Where(r=>r.Timestamp<=now).ToArray();
                return (Cost:ApiEquivalentCost.Calculate(rows),First:rows.Length==0?(DateTimeOffset?)null:rows.Min(r=>r.Timestamp));
            });
            _revision=revision;_total=result.Cost;_cutoff=cutoff;_readAt=now;_first=result.First;RefreshDisplay();
            _period.Text=result.First is {} first?Localization.Pick($"{first.ToOffset(BeijingUsage.Offset):yyyy-MM-dd} — {now.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm} · 本机历史记录（含归档），非实际账单",$"{first.ToOffset(BeijingUsage.Offset):yyyy-MM-dd} — {now.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm} · Local history including archives, not a bill"):Localization.Pick("暂无本机用量记录","No local usage records");
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {_period.Text=Localization.Pick("累计用量读取失败，下次刷新重试。","Could not read cumulative usage. Refresh to retry.");}
        finally{_loading=false;}
        if(revision!=ApiEquivalentCost.Revision)await RefreshAsync(report,cutoff);
    }
}
