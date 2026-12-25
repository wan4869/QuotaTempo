using System.Windows;
using System.Windows.Controls;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using CodexGuardian.Storage;

namespace CodexGuardian.App;

public sealed class QuotaObservationControl : StackPanel
{
    private readonly ForecastExplorer _explorer=new(true);
    private readonly TextBlock _summary=new(){FontSize=11,TextWrapping=TextWrapping.Wrap,MinHeight=18};
    private readonly TextBlock _range=new(){FontSize=10,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)};
    private QuotaHistoryEntry[] _entries=[];
    private QuotaTarget? _target;
    private DateTimeOffset _now=DateTimeOffset.UtcNow;
    private int _request;
    public QuotaObservationControl(bool showTitle=true)
    {
        _explorer.UseCompactHeader(showTitle ? Localization.Pick("额度记录","Quota history") : Localization.Pick("周期记录","Cycle history"));
        _explorer.SetObservations(new([],[],0,true,_now.AddHours(-24),_now),false,loading:!showTitle);
        _explorer.ObservationViewportChanged+=ShowSummary;
        Children.Add(_explorer);Children.Add(_summary);Children.Add(_range);_summary.Visibility=Visibility.Collapsed;_range.Visibility=Visibility.Collapsed;
    }
    public async Task SetSnapshotAsync(QuotaSnapshot snapshot,bool previewOnly=false)
    {
        var request=++_request;
        try
        {
            var now=DateTimeOffset.UtcNow;
            var target=snapshot.GetTargets().FirstOrDefault(t=>t.BucketId=="codex"&&t.Window.WindowMinutes==10080)??QuotaDisplayPolicy.Select(snapshot,"auto",now);
            if(target is null){_target=null;_entries=[];_now=now;RenderHistory();return;}
            var cycleStart=target.Window.ResetsAt.AddMinutes(-target.Window.WindowMinutes);
            var start=cycleStart<now.AddDays(-7) ? cycleStart : now.AddDays(-7);
            var rows=await Task.Run(async ()=>
            {
                using var history=new JsonlQuotaHistoryStore();
                var entries=(await history.ReadSinceAsync(start).ConfigureAwait(false))
                    .Where(e=>CodexAccountScope.Belongs(e.AccountScope,snapshot.AccountScope));
                var live=new QuotaHistoryEntry(snapshot.CapturedAt,snapshot.FiveHour?.RemainingPercent,snapshot.Weekly?.RemainingPercent,
                    snapshot.FiveHour?.ResetsAt,snapshot.Weekly?.ResetsAt,snapshot.Source,snapshot.FiveHourObservedAt,snapshot.WeeklyObservedAt,snapshot.Buckets,AccountScope:snapshot.AccountScope);
                return (previewOnly || snapshot.RefreshFailed ? entries : entries.Append(live)).ToArray();
            });
            if(request!=_request)return;
            _entries=rows;
            _target=target;_now=now;
            RenderHistory();
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            if(request!=_request)return;
            if(_target is null)RenderHistory();
            _summary.Text=Localization.Pick("历史暂时读取失败，请稍后刷新","History unavailable; refresh to retry");
        }
    }
    private void RenderHistory()
    {
        const bool currentCycle=false;
        if(_target is null)
        {
            _explorer.SetObservations(new([],[],0,true,_now.AddHours(-24),_now),currentCycle);
            _summary.Text=Localization.Pick("暂无可信额度记录","No trusted quota history");_range.Text="";return;
        }
        var start=currentCycle ? _target.Window.ResetsAt.AddMinutes(-_target.Window.WindowMinutes) : _now.AddDays(-7);
        if(start>=_now)
        {
            _explorer.SetObservations(new([],[],0,true,_now.AddHours(-24),_now),currentCycle);
            _summary.Text=Localization.Pick("等待当前额度周期开始","Waiting for this quota cycle");_range.Text="";return;
        }
        var series=QuotaObservations.Calculate(_entries,_target,start,_now,currentCycle);
        ShowSummary(QuotaObservations.Slice(series,start>_now.AddHours(-24) ? start : _now.AddHours(-24),_now));
        _explorer.SetObservations(series,currentCycle);
    }
    private void ShowSummary(ObservedQuotaSeries series)
    {
        _summary.Text=Localization.Pick($"可见时段已观测消耗 {(series.IsLowerBound ? "≥ " : "")}{series.Consumed} 个百分点",$"Visible interval consumption {(series.IsLowerBound ? "≥ " : "")}{series.Consumed} percentage points");
        _range.Text=$"{series.Start.ToOffset(BeijingUsage.Offset):MM-dd HH:mm} — {series.End.ToOffset(BeijingUsage.Offset):MM-dd HH:mm}";
    }
}
