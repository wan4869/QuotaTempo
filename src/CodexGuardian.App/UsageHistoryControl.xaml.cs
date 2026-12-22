using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CodexGuardian.Core;
using CodexGuardian.Providers;
using Brush=System.Windows.Media.Brush;
using SolidColorBrush=System.Windows.Media.SolidColorBrush;
using ColorConverter=System.Windows.Media.ColorConverter;

namespace CodexGuardian.App;

public partial class UsageHistoryControl : System.Windows.Controls.UserControl
{
    public bool UseTaskPreview {get;set;}
    public event Action<DateOnly,DateOnly,bool>? DailyDetailsRequested;
    private void DailyDetails_Click(object sender,RoutedEventArgs e)
    {if(DayList.SelectedItem is DayRow day)DailyDetailsRequested?.Invoke(day.Date,day.End,Official);}
    public int SelectedRange {get=>RangePicker.SelectedIndex;set=>RangePicker.SelectedIndex=value;}
    public int SelectedMetric {get=>MetricMode.SelectedIndex;set=>MetricMode.SelectedIndex=value;}
    private TokenUsageReport _report=new([]);
    private bool _scoped;
    private bool _scopedInitialized;
    private bool _quotaTrend;
    private bool _scopedDateSelected;
    private TaskQuotaUsage _quotaAttribution=new();
    private bool QuotaTrend=>_quotaTrend;
    private IReadOnlyList<QuotaHistoryEntry> _history=[];
    private TokenUsageReport? _recentReport;
    private DateOnly _recentDate;
    private bool _suspended;
    private AccountDailyUsage? _official;
    private string? _officialScope;
    private bool _ready;
    private int _page;
    private int _request;
    private bool _failed;
    private DateTimeOffset _lastFetch;
    private Task<AccountDailyUsage?>? _officialFetch;
    private DayRow[] _display=[];
    private System.Windows.Shapes.Ellipse? _trendSelection;
    private Border? _trendBubble;
    private readonly TextBlock _trendDetail=new(){FontSize=13,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    private double _trendPeak;
    private double _barMaximum=1;
    private double _barStep=1;
    private IReadOnlyDictionary<DateOnly,ObservedDailyQuota> _dailyQuota=new Dictionary<DateOnly,ObservedDailyQuota>();
    private static readonly string[] Colors=["#287A9D","#9564B5","#C58B28","#279477","#C36183","#596DA9","#BD6241","#A89932","#3B9AA3","#916E50","#6E8B48"];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Brush> ModelBrushes=new(StringComparer.Ordinal);
    public UsageHistoryControl()
    {
        InitializeComponent();
        SizeChanged+=(_,_)=>ArrangeHistory();_ready=true;UpdatePickerLabels();
        
        TrendCanvas.MouseLeave+=(_,_)=>{if(_trendBubble is not null)_trendBubble.Visibility=Visibility.Collapsed;if(_trendSelection is not null)_trendSelection.Visibility=Visibility.Collapsed;};
        DayList.IsVisibleChanged+=(_,_)=>CenterSelectedDate();
        DayList.SizeChanged+=(_,e)=>{if(e.WidthChanged)CenterSelectedDate();};
        DateAxis.SizeChanged += (_, _) => DrawDateAxis();
        DayList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => DrawDateAxis()));
    }
    private void CenterSelectedDate()=>Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,()=>
    {
        if(FindScroll(DayList) is {ScrollableWidth:>0} scroll)
            scroll.ScrollToHorizontalOffset(Math.Clamp((DayList.SelectedIndex+.5)*scroll.ExtentWidth/Math.Max(1,DayList.Items.Count)-scroll.ViewportWidth/2,0,scroll.ScrollableWidth));
    });
    private void EarlierDay_Click(object sender, RoutedEventArgs e) => MoveSelection(-1);
    private void LaterDay_Click(object sender, RoutedEventArgs e) => MoveSelection(1);
    private void MoveSelection(int step)
    {
        var target = DayList.SelectedIndex + step;
        if (target < 0 || target >= _display.Length) return;
        SelectTrendDate(target);
        CenterSelectedDate();
    }

    private void ArrangeHistory()
    {
        SelectionSummary.Visibility=UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;
        DaySummary.Visibility=UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;DailyDetailsButton.Visibility=UseTaskPreview || _scoped ? Visibility.Collapsed : Visibility.Visible;DayTimeRange.Visibility=UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;if(UseTaskPreview || _scoped)CacheDetail.Visibility=Visibility.Collapsed;
        ModelLegend.Visibility=UseTaskPreview && !QuotaTrend && _display.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        HistoryContent.ColumnDefinitions[1].Width=new GridLength(UseTaskPreview?0:ActualWidth>=920?303:ActualWidth>=750?270:236);
        
        SelectedDayPanel.Visibility=UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;
        SelectedDayPanel.Margin=new Thickness(0);

        EarlierDay.Visibility = LaterDay.Visibility = _scoped || UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;
        var wrap = !UseTaskPreview && (ActualWidth < 890 || Granularity.SelectedIndex > 1);
        Grid.SetRow(SelectedDayActions,wrap?1:0);Grid.SetColumn(SelectedDayActions,wrap?0:1);Grid.SetColumnSpan(SelectedDayActions,wrap?2:1);
        SelectedDayActions.HorizontalAlignment=wrap ? System.Windows.HorizontalAlignment.Left : System.Windows.HorizontalAlignment.Right;SelectedDayActions.Margin=new Thickness(0,wrap?10:0,0,0);
        if(DayList.Tag is double minimumWidth)
            DayList.Height=(double)Resources["HistoryPlotHeight"]+(double)Resources["HistoryDateLabelHeight"]+23+(minimumWidth>Math.Max(0,DayList.ActualWidth) ? SystemParameters.HorizontalScrollBarHeight+4 : 0);
    }
    private void ToggleRecordOptions_Click(object sender,RoutedEventArgs e)=>RecordOptions.Visibility=RecordOptions.Visibility==Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    private bool Official=>RecordSource.SelectedIndex==1;
    private int Days=>RangePicker.SelectedIndex switch {1=>30,2=>90,3=>365,4=>0,_=>7};
    private IReadOnlyDictionary<DateOnly,DailyCreditDecrease>? _dailyCredits;
    private bool _bindingDays;

    internal void ReleaseHistory()
    {
        _request++;
        _suspended=true;
        _recentReport=null;
        _report=new([]);
        _history=[];
        _quotaAttribution=new();
        _dailyCredits=null;
        _dailyQuota=new Dictionary<DateOnly,ObservedDailyQuota>();
        DailyDetailsButton.IsEnabled=false;
    }

    public void SetData(TokenUsageReport report, IReadOnlyList<QuotaHistoryEntry> history,
        TaskQuotaUsage attribution, IReadOnlyDictionary<DateOnly,ObservedDailyQuota> localDays)
    {
        var date=BeijingUsage.Date(DateTimeOffset.UtcNow);
        var newHistory=_suspended || !ReferenceEquals(_history,history);
        _suspended=false;
        if(!newHistory && ReferenceEquals(_report,report) && _recentDate==date && ReferenceEquals(_quotaAttribution,attribution))return;
        _recentReport=report; _recentDate=date; _report=report;
        _quotaAttribution=attribution;
        if(newHistory)
        {
            _history=history;
            _dailyCredits=null;
            _dailyQuota=Official ? QuotaObservations.Daily(history,TimeSpan.Zero) : localDays;
        }
        if(_ready)Render();
    }

    public void SetScopedReport(TokenUsageReport report,TaskQuotaUsage? attribution=null)
    {
        _suspended=false;_scoped=true;_report=report;_recentReport=report;_quotaAttribution=attribution??new();ScopeMetrics.Visibility=Visibility.Visible;HistorySourceRow.Visibility=UseTaskPreview?Visibility.Collapsed:Visibility.Visible;
        RecordOptions.Visibility=Visibility.Collapsed;
        if(!_scopedInitialized){_scopedInitialized=true;Granularity.SelectedIndex=1;RangePicker.SelectedIndex=0;}
        TrendCanvas.Visibility=Visibility.Visible;DayList.Visibility=Visibility.Collapsed;
        TrendCanvas.Height=210;
        HistoryTitle.Text=Localization.Pick("每日调用趋势","Daily call trend");HistoryTitle.FontSize=17;
        DayQuotaSummary.Visibility=QuotaLegend.Visibility=Visibility.Collapsed;CacheDetail.Visibility=Visibility.Collapsed;
        Grid.SetColumnSpan((FrameworkElement)DayModels.Parent,3);
        Render();
    }
    public void Relocalize()
    {
        UpdatePickerLabels();
        if(_recentReport is not null || _official is not null)Render();
        else
        {
            DailyDetailsButton.IsEnabled=false;
            CacheDetail.Visibility=Visibility.Collapsed;
            EmptyText.Text=Localization.Pick("正在读取用量记录…","Loading usage records…");
            EmptyText.Visibility=Visibility.Visible;
        }
    }
    private void UpdatePickerLabels()
    {
        RangePicker.Relocalize();
        ((ListBoxItem)MetricMode.Items[0]).Content="Token";((ListBoxItem)MetricMode.Items[1]).Content=Localization.Pick("额度","Quota");
    }

    private double? TrendValue(DayRow day)=>QuotaTrend ? _scoped ? day.AttributedQuota : day.QuotaKnown ? day.QuotaDrop : null : day.Known ? day.Total : null;

    private void Metric_Changed(object sender,SelectionChangedEventArgs e){if(!_ready)return;_quotaTrend=MetricMode.SelectedIndex==1;Render();}
    private async void Range_SelectionChanged(object sender,EventArgs e){if(!_ready)return;_page=0;_scopedDateSelected=false;await LoadAsync();}
    private async void Source_Changed(object sender,SelectionChangedEventArgs e){if(!_ready)return;_dailyCredits=null;_dailyQuota=QuotaObservations.Daily(_history,Official ? TimeSpan.Zero : BeijingUsage.Offset);_page=0;await LoadAsync();}
    private async void Previous_Click(object sender,RoutedEventArgs e){if(Days==0)return;_page++;await LoadAsync();}
    private async void Next_Click(object sender,RoutedEventArgs e){if(_page==0)return;_page--;await LoadAsync();}
    private async Task LoadAsync()
    {
        if(_suspended)return;
        var request=++_request;var official=Official;
        EmptyText.Text=Localization.Pick("正在读取用量记录…","Loading usage records…");EmptyText.Visibility=Visibility.Visible;
        try
        {
            if(_scoped){Render();return;}
            if(official)
            {
                var scope=await CodexAccountScope.ReadAsync(default);
                if(_officialScope!=scope){_official=null;_officialScope=scope;_lastFetch=default;_officialFetch=null;}
                if(_official is null && scope is not null){_official=await CodexAccountUsageProvider.ReadCachedAsync(scope);if(request!=_request)return;if(_official is not null)_lastFetch=_official.ReadAt;}
                if(_official is not null)Render();
                if(_official is null || DateTimeOffset.UtcNow-_lastFetch>=TimeSpan.FromMinutes(1))
                {
                    var pending=_officialFetch??=CodexAccountUsageProvider.ReadAsync();
                    var usage=await pending;if(ReferenceEquals(_officialFetch,pending))_officialFetch=null;
                    if(request!=_request)return;
                    if(_officialScope!=scope){_official=null;_officialScope=scope;}
                    _failed=usage is null;
                    if(usage is not null)_official=usage;
                    _lastFetch=DateTimeOffset.UtcNow;
                }
                if(_recentReport is not null)_report=_recentReport;
            }
            else
            {
                var since=new CodexGuardian.Storage.TokenUsageVisibilityStore().ReadCutoff();
                var report=_recentReport ?? await Task.Run(()=>new CodexTokenUsageReader(includeQuotaSnapshots:false).ReadAsync(since));
                if(request!=_request)return;_report=report;_failed=false;
            }
            Render();
        }
        catch(Exception ex) when(ex is System.IO.IOException or System.Text.Json.JsonException or UnauthorizedAccessException or FormatException)
        {if(request==_request){_failed=true;EmptyText.Text=Localization.Pick("读取失败，请重新选择日期或刷新。","Loading failed. Select a range or refresh to retry.");EmptyText.Visibility=Visibility.Visible;}}
    }
    private void Granularity_Changed(object sender,SelectionChangedEventArgs e){if(_ready)Render();}
    private void Render()
    {
        if(_suspended)return;
        ScopeMetrics.Visibility=Visibility.Visible;HistorySourceRow.Visibility=UseTaskPreview?Visibility.Collapsed:Visibility.Visible;
        RecordSource.Visibility=HistoryOptionsButton.Visibility=_scoped ? Visibility.Collapsed : Visibility.Visible;
        TrendCanvas.Visibility=_scoped ? Visibility.Visible : Visibility.Collapsed;DayList.Visibility=_scoped ? Visibility.Collapsed : Visibility.Visible;
        if(UseTaskPreview){HistoryHeader.Visibility=Visibility.Collapsed;ScopeMetrics.Visibility=Visibility.Collapsed;SelectedDayPanel.Visibility=Visibility.Collapsed;HistoryContent.ColumnDefinitions[1].Width=new GridLength(UseTaskPreview?0:ActualWidth>=920?303:ActualWidth>=750?270:236);}
        Resources["HistoryPlotHeight"]=UseTaskPreview ? 132d : 160d;Resources["HistoryQuotaVisibility"]=Visibility.Collapsed;
        var now=DateTimeOffset.UtcNow;var today=Official ? DateOnly.FromDateTime(now.UtcDateTime) : BeijingUsage.Date(now);
        DateOnly RecordDate(TokenUsageRow row)=>Official ? DateOnly.FromDateTime(row.Timestamp.UtcDateTime) : BeijingUsage.Date(row.Timestamp);
        var allDates=(Official ? (_official?.Days.Where(day=>day.TotalTokens>0 && day.Date<=today).Select(day=>day.Date)??[]) :
            _report.Rows.Where(row=>row.Timestamp<=now && row.Usage.TotalTokens>0).Select(RecordDate)).Distinct().ToArray();
        _page=Math.Clamp(_page,0,Days==0 ? 0 : Math.Max(0,(allDates.Length-1)/Days));
        var dates=RecentUsageDates.Select(allDates,Days,_page);var selectedDates=dates.ToHashSet();
        var first=dates.FirstOrDefault(today);var end=dates.LastOrDefault(today);
        var mode=Granularity.SelectedIndex;
        var weekly=mode==2 || mode==0 && Days==90;var monthly=mode==3 || mode==0 && (Days==365 || Days==0);
        var dateHeight=monthly ? 32d : 20d;Resources["HistoryDateLabelHeight"]=dateHeight;
        // Reserve both the date row and the horizontal scrollbar, including at narrow widths.
        DayList.Height=(UseTaskPreview ? 132d : 160d)+dateHeight+7+12+2+SystemParameters.HorizontalScrollBarHeight+4;
        DateOnly Bucket(DateOnly date)=>monthly ? new(date.Year,date.Month,1) : weekly ? date.AddDays(-((int)date.DayOfWeek+6)%7) : date;
        var rows=_report.Rows.Where(r=>r.Timestamp<=now && selectedDates.Contains(RecordDate(r))).ToArray();
        var officialDays=(_official?.Days??[]).Where(d=>selectedDates.Contains(d.Date)).ToArray();
        var localTotal=rows.Sum(row=>row.Usage.TotalTokens);
        var total=Official ? officialDays.Sum(d=>d.TotalTokens) : localTotal;
        string DisplayModel(string model)=>ModelIdentity.IsUserFacing(model) ? model : Localization.Pick("其他","Other");
        var models=rows.Select(r=>DisplayModel(r.Model)).Distinct().ToDictionary(name=>name,ModelBrush);
        ModelLegend.Visibility=UseTaskPreview ? Visibility.Visible : Visibility.Collapsed;
        ModelLegendBasis.Visibility=Official ? Visibility.Visible : Visibility.Collapsed;
        ModelLegendBasis.Text=Localization.Pick("蓝柱：官方总量 · 右侧彩柱：本机同日模型采样（UTC），非官方分类","Blue: official totals · colored stack: local UTC-day model sample, not official categories");
        ModelLegend.ItemsSource=rows.GroupBy(r=>DisplayModel(r.Model)).Select(g=>new {Model=g.Key,Tokens=g.Sum(r=>r.Usage.TotalTokens)}).OrderByDescending(m=>m.Tokens)
            .Select(m=>new ModelLegendEntry(DashboardWindow.DisplayModel(m.Model),models[m.Model],$"{m.Tokens*100d/Math.Max(1,localTotal):F1}%")).ToArray();
        var byBucket=rows.GroupBy(r=>Bucket(RecordDate(r))).ToDictionary(g=>g.Key,g=>g.ToArray());
        var recordedByBucket=_report.RecordedRows.Where(row=>row.Timestamp<=now && selectedDates.Contains(RecordDate(row)))
            .GroupBy(row=>Bucket(RecordDate(row))).ToDictionary(group=>group.Key,group=>group.ToArray());
        var remoteBuckets=officialDays.GroupBy(d=>Bucket(d.Date)).ToDictionary(g=>g.Key,g=>g.ToArray());
        var slots=new List<(DateOnly Start,DateOnly End,TokenUsageRow[] Rows,long Total,bool Known)>();
        foreach(var group in dates.GroupBy(Bucket).OrderBy(group=>group.Key))
        {
            var date=group.Key;var a=group.Min();var b=group.Max();
            var local=byBucket.GetValueOrDefault(date,[]);
            var remote=remoteBuckets.GetValueOrDefault(date,[]);
            slots.Add((a,b,local,Official ? remote.Sum(d=>d.TotalTokens) : local.Sum(r=>r.Usage.TotalTokens),Official ? remote.Length==group.Count() : local.Length>0));
        }
        var peak=slots.Select(s=>s.Total).DefaultIfEmpty(0).Max();
        var scalePeak=Official ? Math.Max(peak,slots.Select(slot=>slot.Rows.Sum(row=>row.Usage.TotalTokens)).DefaultIfEmpty(0).Max()) : peak;
        var maximum=ChartMaximum(scalePeak);
        HistoryAxis.Visibility=Visibility.Collapsed;BarAxes.Visibility=UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;
        static string Axis(double n)=>n>=1000000 ? $"{n/1000000:0.#}M" : n>=1000 ? $"{n/1000:0.#}K" : $"{n:0.#}";
        _barMaximum=maximum;_barStep=ChartStep(scalePeak);AxisTop.Text=Axis(maximum);AxisMid.Text=Axis(maximum/2);AxisZero.Text="0";
        var previous=(DayList.SelectedItem as DayRow)?.Date;
        var priorScroll=FindScroll(DayList);
        var preserveScroll=priorScroll is {ScrollableWidth:>0} && slots.Count==_display.Length &&
            slots.Select(s=>s.Start).SequenceEqual(_display.Select(d=>d.Date));
        var horizontalOffset=priorScroll?.HorizontalOffset??0;
        var attributedTotal=_quotaAttribution.ForRows(rows);
        _display=slots.Select((slot,index)=>
        {
            var attributed=_quotaAttribution.ForPeriod(slot.Rows,slot.Start,slot.End,Official ? TimeSpan.Zero : BeijingUsage.Offset);
            var grouped=slot.Rows.GroupBy(r=>DisplayModel(r.Model)).Select(g=>new {Model=g.Key,Tokens=g.Sum(r=>r.Usage.TotalTokens),Rows=g.ToArray()}).OrderByDescending(m=>m.Tokens).ToArray();
            var slotTotal=grouped.Sum(model=>model.Tokens);
            var plotHeight=UseTaskPreview ? 130d : 160d;
            var parts=Official ? new[]{new Segment(slot.Total*plotHeight/maximum,BrushesForOfficial(),Localization.Pick($"官方记录：{NumberDisplay.Format(slot.Total)} Token",$"Official: {NumberDisplay.Format(slot.Total)} tokens"))} : grouped.OrderByDescending(m=>ModelOrder(m.Model)).ThenBy(m=>m.Model).Select(m=>new Segment(m.Tokens*plotHeight/maximum,models[m.Model],$"{m.Model}: {NumberDisplay.Format(m.Tokens)}")).ToArray();
            var breakdown=grouped.Select(m=>
            {
                var value=ApiEquivalentCost.Calculate(m.Rows);
                var modelQuota=_quotaAttribution.ForPeriod(m.Rows,slot.Start,slot.End,Official ? TimeSpan.Zero : BeijingUsage.Offset).Points;
                return new ModelBreakdown(m.Model,QuotaTrend ? modelQuota is { } points ? $"{points:0.##} pp" : "—" : NumberDisplay.Format(m.Tokens),QuotaTrend ? modelQuota is { } q && attributed.Points is >0 and { } sum ? $"{q*100/sum:F1}%" : "—" : $"{m.Tokens*100d/Math.Max(1,slotTotal):F1}%",models[m.Model],CostWithQuota(CostDisplay.Format(value),modelQuota),value.PricedTokens>0 ? value.Usd : null,value.Complete){QuotaPoints=modelQuota,RecordedTokens=m.Tokens,ApiCost=CostDisplay.Format(value)};
            }).ToArray();
            if(QuotaTrend)breakdown=breakdown.OrderByDescending(model=>model.QuotaPoints??-1).ToArray();
            var quotaDrop=0;var quotaKnown=false;int? quotaRemaining=null;var crossDay=0;
            foreach(var day in dates.Where(date=>date>=slot.Start && date<=slot.End))
                if(_dailyQuota.TryGetValue(day,out var observation))
                {
                    quotaRemaining=observation.Remaining;
                    if(observation.Known){quotaKnown=true;quotaDrop+=observation.Consumed;}
                    if(observation.CrossDayFrom is { } from && from>=slot.Start){quotaKnown=true;quotaDrop+=observation.CrossDayConsumed;}
                    else crossDay+=observation.CrossDayConsumed;
                }
            var quotaText=Official || _scoped || slots.Count>31 ? "" : quotaKnown ? $"≥{quotaDrop}%{(crossDay>0 ? "*" : "")}" : quotaRemaining is { } balance ? Localization.Pick($"余{balance}%",$"{balance}% left") : "—";
            breakdown=breakdown.Select(model=>model with {ObservedQuota=quotaKnown ? quotaDrop : null}).ToArray();
            var dateText=slot.Start==slot.End ? $"{slot.Start:yyyy-MM-dd}" : $"{slot.Start:yyyy-MM-dd} — {slot.End:yyyy-MM-dd}";
            var label=slot.Start.ToString(monthly ? Localization.Pick("yyyy\nMM月","yyyy\nMMM") : "MM/dd",CultureInfo.InvariantCulture);
            var count=slot.Rows.Aggregate(TokenUsageCounters.Empty,(sum,r)=>sum+r.Usage);
            var comparison=TokenUsageReconciliation.Compare(recordedByBucket.GetValueOrDefault(Bucket(slot.Start),[]),Official && slot.Known ? slot.Total : null);
            return new DayRow(slot.Start,slot.End,Days==7 ? (Official && !slot.Known ? "—" : NumberDisplay.Compact(slot.Total)) : "",label,slot.Total,
                dateText+" · "+(Official && !slot.Known && slot.Total==0 ? Localization.Pick("接口未返回记录","No record returned") : NumberDisplay.Format(slot.Total)+" Token")+(slot.Known ? "" : Official ? Localization.Pick("（日期记录不完整）"," (incomplete date coverage)") : Localization.Pick("（没有本机记录）"," (no local records)")),parts,breakdown,count,slot.Known,CostDisplay.FromRows(slot.Rows),quotaDrop,quotaKnown,quotaText,quotaRemaining,crossDay){Comparison=comparison,AttributedQuota=slot.Rows.Length>0 ? attributed.Points : null,AttributionCoverage=slot.Rows.Length>0 ? attributed.Coverage : 0,ShowLocalSample=Official,LocalSegments=Official ? grouped.OrderByDescending(m=>ModelOrder(m.Model)).ThenBy(m=>m.Model).Select(m=>new Segment(m.Tokens*plotHeight/maximum,models[m.Model],Localization.Pick($"本机采样 {m.Model}: {NumberDisplay.Format(m.Tokens)} Token",$"Local sample {m.Model}: {NumberDisplay.Format(m.Tokens)} tokens"))).ToArray() : []};
        }).ToArray();
        if(QuotaTrend && (!_scoped || UseTaskPreview))
        {
            double QuotaValue(DayRow day)=>_scoped ? day.AttributedQuota??0 : day.QuotaDrop;
            bool Known(DayRow day)=>_scoped ? day.AttributedQuota is not null : day.QuotaKnown;
            var quotaPeak=ChartMaximum(_display.Where(Known).Select(QuotaValue).DefaultIfEmpty(0).Max());
            _barMaximum=quotaPeak;_barStep=ChartStep(_display.Where(Known).Select(QuotaValue).DefaultIfEmpty(0).Max());AxisTop.Text=$"{quotaPeak:0.#}%";AxisMid.Text=$"{quotaPeak/2:0.#}%";AxisZero.Text="0%";
            _display=_display.Select(day=>day with{Label=Known(day) ? $"≈{QuotaValue(day):0.##}%" : "—",Segments=Known(day) ? [new Segment(QuotaValue(day)*(UseTaskPreview ? 130d : 160d)/quotaPeak,ModelBrush("quota-observation"),Localization.Pick($"已观测至少 {day.QuotaDrop}% 周额度",$"Observed at least {day.QuotaDrop}% weekly quota"))] : [],LocalSegments=[],ShowLocalSample=false,ToolTip=day.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+" · "+(day.QuotaKnown ? $"≥{day.QuotaDrop}%" : Localization.Pick("缺少额度观测","Quota observation missing"))}).ToArray();
        }
        // Keep the full month in view. Longer custom daily ranges retain their horizontal scroll.
        var fit = slots.Count <= 31 && (!Official || slots.Count <= 12);
        ScrollViewer.SetHorizontalScrollBarVisibility(DayList, fit ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        DayList.Tag = fit ? 0d : slots.Count * (Official ? 32d : 15d);
        TrendCanvas.Visibility = _scoped && (!UseTaskPreview || _display.Length > 1) ? Visibility.Visible : Visibility.Collapsed;
        var observedDays = _display.Where(day => day.QuotaKnown).ToArray();
        HistoryTotal.Text = QuotaTrend
            ? observedDays.Length == 0 ? "—" : $"≥ {observedDays.Average(day => day.QuotaDrop):0.##}%"
            : (Official && officialDays.Length == 0 ? "—" : (Official && slots.Any(s => !s.Known) ? "≥ " : "") + NumberDisplay.Compact(total));
        HistoryTotalUnit.Text = QuotaTrend
            ? Localization.Pick(weekly ? "周均消耗" : monthly ? "月均消耗" : "日均消耗", weekly ? "Weekly average" : monthly ? "Monthly average" : "Daily average")
            : "Token · " + Localization.Text("DeskPeriod");
        HistoryTotal.ToolTip = QuotaTrend
            ? Localization.Pick("仅平均有观测的时段。数值是这些时段内已记录的周额度消耗下限。", "Average recorded weekly quota drop across periods with observations.")
            : NumberDisplay.Format(total) + " Token";
        DayList.Height=(UseTaskPreview ? 132d : 160d)+dateHeight+23+((double)DayList.Tag>Math.Max(0,DayList.ActualWidth) ? SystemParameters.HorizontalScrollBarHeight+4 : 0);
        var activeDayCount = dates.Length < end.DayNumber - first.DayNumber + 1
            ? Localization.Pick($" · {dates.Length} 个使用日", $" · {dates.Length} active days") : "";
        ChartPeriod.Text = dates.Length == 0 ? "" : $"{first:yyyy/MM/dd} — {end:yyyy/MM/dd}" + activeDayCount;
        ChartPeriod.Visibility=UseTaskPreview ? Visibility.Collapsed : Visibility.Visible;
        // Rebinding raises both an unselect and a select event. Draw details once, after labels settle.
        _bindingDays=true;
        try
        {
            DayList.ItemsSource=_display;
            DayList.SelectedItem=_display.FirstOrDefault(d=>d.Date==previous)??_display.LastOrDefault();
        }
        finally { _bindingDays=false; }
        ArrangeHistory();
        if(preserveScroll)
        {
            // ListBox resets its offset as ItemsSource changes. A live refresh
            // must not pull a manually scrolled timeline back to the selected bar.
            var current=_display;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,()=>
            {
                if(ReferenceEquals(_display,current) && DayList.IsVisible && (DayList.SelectedItem as DayRow)?.Date==previous)
                    priorScroll!.ScrollToHorizontalOffset(horizontalOffset);
            });
        }
        else CenterSelectedDate();
        DrawTrend();DrawBarAxes();
        PeriodTotal.Text=Official && officialDays.Length==0 ? Localization.Pick("暂无官方数据","No official usage data") : Localization.Pick($"范围合计 {(Official && slots.Any(s=>!s.Known) ? "≥ " : "")}{NumberDisplay.Format(total)} Token",$"Range total {(Official && slots.Any(s=>!s.Known) ? "≥ " : "")}{NumberDisplay.Format(total)} tokens");
        RangeSummary.Text=$"{first:yyyy-MM-dd} — {end:yyyy-MM-dd} · "+(Official ? Localization.Pick("官方账户汇总 · UTC","Official account totals · UTC") : Localization.Pick("本机实际记录","Local records"))+
            (weekly ? Localization.Pick(" · 按周汇总"," · Weekly totals") : monthly ? Localization.Pick(" · 按月汇总"," · Monthly totals") : "");
        PeakText.Text=Localization.Pick($"纵轴 0 — {NumberDisplay.Compact((long)maximum)} Token · 最高日 {NumberDisplay.Compact(peak)} Token",$"Scale 0 — {NumberDisplay.Compact((long)maximum)} tokens · Peak {NumberDisplay.Compact(peak)} tokens");
        RecordHintText.Text=Localization.Pick("范围按最近有调用的日期选择，空闲日期不占名额。点击查看完整日期与明细。","Ranges select the latest dates with calls; idle dates do not count. Select a date for details.");
        if(_scoped){RangeSummary.Text=$"{first:yyyy-MM-dd} — {end:yyyy-MM-dd} · "+Localization.Pick($"{dates.Length} 个调用日",$"{dates.Length} call dates");RecordHintText.Text+=Localization.Pick(" 直线连接记录点，中间没有调用；左右方向键切换。"," Straight lines connect records across idle periods; use Left/Right to move.");}
        var requested=Days==0 ? Localization.Pick("全部调用日","All call dates") : Localization.Pick($"最近 {Days} 个调用日",$"Latest {Days} call dates");
        RangeSummary.Text+=" · "+requested+Localization.Pick($" · 显示 {dates.Length}/{allDates.Length} 天",$" · showing {dates.Length}/{allDates.Length} dates");
        PeriodTotal.FontSize=_scoped ? 18 : 14;PeriodTotal.FontWeight=_scoped ? FontWeights.SemiBold : FontWeights.Normal;
        QuotaLegend.Text=Localization.Pick("柱下为额度消耗下限；单点显示剩余，*表示跨日变化。","Below bars: observed consumption; single samples show remaining quota; * means a cross-day interval.");
        QuotaLegend.Visibility=Visibility.Collapsed;
        PeriodCost.Text=Official ? Localization.Pick("官方汇总缺少计价明细","Official totals lack pricing details") : CostWithQuota(CostDisplay.FromRows(rows),attributedTotal.Points);PeriodCost.ToolTip=CostDisplay.Basis;
        PreviousPeriod.IsEnabled=Days!=0 && allDates.Length>Days*(_page+1);NextPeriod.IsEnabled=_page>0;EmptyText.Visibility=_failed || total==0 || Official && slots.Any(s=>!s.Known) ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text=_failed ? (_official is null ? Localization.Pick("当前账户未提供官方用量；可切回本机记录。","Official usage is unavailable for this account. Select local records.") : Localization.Pick("刷新失败，正在显示上次官方结果。","Refresh failed; showing the previous official result.")) : Official ? Localization.Pick("接口未返回的日期保留为空缺，合计仅含已返回记录。","Missing dates remain gaps. Totals include returned records only.") : Localization.Pick("此范围没有本机调用记录，不代表账户用量为零。","No local calls in this range; account usage may still exist.");
        if(QuotaTrend)
        {
            ModelLegend.Visibility=Visibility.Collapsed;PeriodCost.Visibility=Visibility.Collapsed;DayCost.Visibility=Visibility.Visible;
            HistoryTitle.Text=_scoped ? Localization.Pick("每日额度调用趋势","Daily quota usage trend") : Localization.Text("UsageRecords");
            PeriodTotal.Text=attributedTotal.Points is { } sum ? Localization.Pick($"范围内已匹配消耗 {sum:0.##} 个周额度百分点 · 覆盖 {attributedTotal.Coverage:0.#}% Token",$"Matched usage {sum:0.##} weekly quota points · {attributedTotal.Coverage:0.#}% token coverage") : Localization.Pick("暂无可匹配的额度观测","No matched quota observations");
            var quotaMaximum=_display.Select(day=>day.AttributedQuota??0).DefaultIfEmpty(0).Max();
            PeakText.Text=Localization.Pick($"最高日 {quotaMaximum:0.##} 个周额度百分点",$"Peak day {quotaMaximum:0.##} weekly quota points");
            RecordHintText.Text=Localization.Pick("所选任务／项目的观测归属估算；范围按调用日期选择，直线连接观测点。缺少额度观测的调用日不补算为零。","Task/project attribution estimates. Ranges use call dates; straight lines connect observations. Calls without quota samples are not filled as zero.");
            EmptyText.Visibility=(_scoped ? attributedTotal.Points is null : !_display.Any(day=>day.QuotaKnown)) ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text=Localization.Pick("没有可匹配的额度观测，不代表消耗为零。","No matched quota observations; this does not mean zero usage.");
        }
        else
        {
            PeriodCost.Visibility=DayCost.Visibility=Visibility.Visible;
            if(_scoped)HistoryTitle.Text=Localization.Pick("每日调用趋势","Daily call trend");
        }
        QuotaLegend.Visibility=Visibility.Collapsed;
        DayList_SelectionChanged(this,new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,Array.Empty<object>(),Array.Empty<object>()));

    }
    private void BarAxes_SizeChanged(object sender,SizeChangedEventArgs e)=>DrawBarAxes();
    // UniformGrid clips content to each bar. Lay out ticks across the entire viewport instead.
    private void DrawDateAxis()
    {
        if (_scoped || DateAxis is null) return;
        DateAxis.Children.Clear();
        var width = DateAxis.ActualWidth;
        var count = _display.Length;
        if (width < 40 || count == 0) return;
        var scroller = FindScroll(DayList);
        var extent = Math.Max(width, DayList.Tag is double minimum ? minimum : 0);
        var offset = scroller?.HorizontalOffset ?? 0;
        var ticks = Math.Min(count, Math.Max(2, (int)(extent / 45)));
        for (var n = 0; n < ticks; n++)
        {
            var index = ticks == 1 ? 0 : (int)Math.Round(n * (count - 1d) / (ticks - 1));
            var center = (index + .5) * extent / count - offset;
            if (center < 0 || center > width) continue;
            var selected = DayList.SelectedIndex == index;
            var label = new TextBlock
            {
                Text = _display[index].DateLabel, FontSize = 11, Width = 40, TextAlignment = TextAlignment.Center,
                LineHeight = 14, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, selected ? "AccentInk" : "GlassMuted");
            Canvas.SetLeft(label, Math.Clamp(center - 20, 0, width - 40));
            DateAxis.Children.Add(label);
        }
    }
    private void DrawBarAxes()
    {
        BarAxes.Children.Clear();if(UseTaskPreview || BarAxes.ActualWidth<60)return;
        for(var value=0d;value<=_barMaximum+_barStep/2;value+=_barStep)
        {
            var y=160-value/_barMaximum*160;
            var line=new System.Windows.Shapes.Line{X1=44,X2=BarAxes.ActualWidth-8,Y1=y,Y2=y,Stroke=(Brush)FindResource("GlassLine"),StrokeThickness=1};BarAxes.Children.Add(line);
            var text=QuotaTrend?$"{value:0.#}%":value>=1000000000?$"{value/1000000000:0.#}B":value>=1000000?$"{value/1000000:0.#}M":value>=1000?$"{value/1000:0.#}K":$"{value:0.#}";
            var label=new TextBlock{Text=text,FontSize=11,Width=36,TextAlignment=TextAlignment.Right,Foreground=(Brush)FindResource("GlassMuted")};Canvas.SetTop(label,y-7);BarAxes.Children.Add(label);
        }
    }
    private static double ChartStep(double peak)
    {
        peak=Math.Max(1,peak);var order=Math.Pow(10,Math.Floor(Math.Log10(peak/5)));var fraction=peak/5/order;
        return (fraction<=1?1:fraction<=2?2:fraction<=5?5:10)*order;
    }
    // Same 1/2/5 tick spacing and headroom as the approved preview.
    private static double ChartMaximum(double peak)
    {
        peak=Math.Max(1,peak);
        var order=Math.Pow(10,Math.Floor(Math.Log10(peak/5)));
        var fraction=peak/5/order;
        var step=(fraction<=1 ? 1 : fraction<=2 ? 2 : fraction<=5 ? 5 : 10)*order;
        return (Math.Ceiling(peak/step)+(peak%step==0 ? 1 : 0))*step;
    }
    private void DrawTrend()
    {
        if(!_scoped)return;
        if(_trendDetail.Parent is Border oldBubble)oldBubble.Child=null;
        TrendCanvas.Children.Clear();_trendSelection=null;_trendBubble=null;
        if(TrendCanvas.ActualWidth<40 || _display.Length==0)return;
        var width=TrendCanvas.ActualWidth-24;var height=Math.Max(60,TrendCanvas.ActualHeight-50);
        var peak=Math.Max(1,_display.Max(day=>TrendValue(day)??0));
        _trendPeak=peak;
        var line=new System.Windows.Shapes.Polyline{Stroke=new SolidColorBrush(System.Windows.Media.Color.FromRgb(85,120,138)),StrokeThickness=2.2,IsHitTestVisible=false};
        var labelCount=Math.Min(7,_display.Length);
        var labels=Enumerable.Range(0,labelCount).Select(i=>labelCount==1 ? 0 : (int)Math.Round(i*(_display.Length-1d)/(labelCount-1))).ToHashSet();
        for(var index=0;index<_display.Length;index++)
        {
            var x=TrendX(index);
            var value=TrendValue(_display[index]);var y=12+height*(1-(value??0)/peak);
            if(value is not null)line.Points.Add(new(x,y));
            if(value is not null && (_display.Length<=30 || index%Math.Max(1,_display.Length/30)==0))
            {
                var dot=new System.Windows.Shapes.Ellipse{Width=4,Height=4,Fill=line.Stroke,IsHitTestVisible=false};
                Canvas.SetLeft(dot,x-dot.Width/2);Canvas.SetTop(dot,y-dot.Height/2);TrendCanvas.Children.Add(dot);
            }
            if(labels.Contains(index))
            {
                var label=new TextBlock{Text=_display[index].Date.ToString(_display[0].Date.Year!=_display[^1].Date.Year ? "yyyy-MM-dd" : "MM-dd",CultureInfo.InvariantCulture),FontSize=11,Foreground=Foreground,IsHitTestVisible=false};
                Canvas.SetLeft(label,Math.Clamp(x-18,0,Math.Max(0,width-15)));Canvas.SetTop(label,TrendCanvas.ActualHeight-26);TrendCanvas.Children.Add(label);
            }
        }
        TrendCanvas.Children.Insert(0,line);
        _trendSelection=new System.Windows.Shapes.Ellipse{Width=9,Height=9,Fill=line.Stroke,IsHitTestVisible=false};TrendCanvas.Children.Add(_trendSelection);
        _trendBubble=new Border{Child=_trendDetail,CornerRadius=new CornerRadius(6),Padding=new Thickness(9,6,9,6),IsHitTestVisible=false};
        _trendBubble.SetResourceReference(Border.BackgroundProperty,"GlassRaised");_trendBubble.SetResourceReference(Border.BorderBrushProperty,"GlassLine");_trendBubble.BorderThickness=new Thickness(.7);
        TrendCanvas.Children.Add(_trendBubble);UpdateTrendSelection();
    }
    private void UpdateTrendSelection()
    {
        if(!_scoped)return;
        if(_display.Length==0)return;
        if(_trendSelection is null){DrawTrend();return;}
        var index=DayList.SelectedIndex;if(index<0)return;
        if(!_scopedDateSelected){_trendSelection.Visibility=Visibility.Collapsed;if(_trendBubble is not null)_trendBubble.Visibility=Visibility.Collapsed;return;}
        if(_trendBubble is not null)_trendBubble.Visibility=Visibility.Visible;
        var x=TrendX(index);
        var value=TrendValue(_display[index]);_trendSelection.Visibility=value is null ? Visibility.Collapsed : Visibility.Visible;
        var y=12+Math.Max(60,TrendCanvas.ActualHeight-50)*(1-(value??0)/_trendPeak);
        Canvas.SetLeft(_trendSelection,x-4.5);Canvas.SetTop(_trendSelection,y-4.5);
        if(_trendBubble is not null)
        {
            var day=_display[index];_trendDetail.Text=$"{day.Date:yyyy-MM-dd}"+(day.End==day.Date ? "" : $" — {day.End:yyyy-MM-dd}")+"\n"+
                (QuotaTrend ? value is { } quota ? Localization.Pick($"观测估算 {quota:0.##} 个周额度百分点",$"Observed estimate {quota:0.##} weekly quota points") : Localization.Pick("没有可匹配的额度观测","No matching quota observations") : NumberDisplay.Format(day.Total)+" Token");
            _trendBubble.Measure(new System.Windows.Size(Math.Max(80,TrendCanvas.ActualWidth-12),double.PositiveInfinity));
            var left=x+10;if(left+_trendBubble.DesiredSize.Width>TrendCanvas.ActualWidth-6)left=x-_trendBubble.DesiredSize.Width-10;
            Canvas.SetLeft(_trendBubble,Math.Max(4,left));Canvas.SetTop(_trendBubble,Math.Clamp(y-_trendBubble.DesiredSize.Height/2,4,Math.Max(4,TrendCanvas.ActualHeight-_trendBubble.DesiredSize.Height-32)));
        }
    }
    private void Trend_SizeChanged(object sender,SizeChangedEventArgs e)=>DrawTrend();
    private void Trend_MouseMove(object sender,System.Windows.Input.MouseEventArgs e)
    {
        if(_display.Length==0)return;
        var index=TrendIndex(e.GetPosition(TrendCanvas));
        TrendCanvas.ToolTip=QuotaTrend ? $"{_display[index].Date:yyyy-MM-dd} · "+(TrendValue(_display[index]) is { } quota ? Localization.Pick($"观测估算 {quota:0.##} 个周额度百分点",$"Observed estimate {quota:0.##} weekly quota points") : Localization.Pick("没有可匹配观测","No matching observations")) : _display[index].ToolTip;
        if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed)SelectTrendDate(index);
    }
    private double TrendX(int index)=>12+(TrendCanvas.ActualWidth-24)*(_display[index].Date.DayNumber-_display[0].Date.DayNumber)/(double)Math.Max(1,_display[^1].Date.DayNumber-_display[0].Date.DayNumber);
    private int TrendIndex(System.Windows.Point at)
    {
        var day=_display[0].Date.DayNumber+Math.Clamp((at.X-12)/Math.Max(1,TrendCanvas.ActualWidth-24),0,1)*(_display[^1].Date.DayNumber-_display[0].Date.DayNumber);
        var low=0;var high=_display.Length-1;
        while(low<high){var mid=(low+high)/2;if(_display[mid].Date.DayNumber<day)low=mid+1;else high=mid;}
        return low>0 && day-_display[low-1].Date.DayNumber<_display[low].Date.DayNumber-day ? low-1 : low;
    }
    private void SelectTrendDate(int index)
    {
        var same=DayList.SelectedIndex==index;if(_scopedDateSelected && same)return;
        _scopedDateSelected=true;DayList.SelectedIndex=index;
        if(same)DayList_SelectionChanged(this,new SelectionChangedEventArgs(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent,Array.Empty<object>(),Array.Empty<object>()));
    }
    private void Trend_MouseDown(object sender,System.Windows.Input.MouseButtonEventArgs e){if(_display.Length>0)SelectTrendDate(TrendIndex(e.GetPosition(TrendCanvas)));TrendCanvas.Focus();e.Handled=true;}
    private void Trend_KeyDown(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key is not (System.Windows.Input.Key.Left or System.Windows.Input.Key.Right) || _display.Length==0)return;
        SelectTrendDate(Math.Clamp(DayList.SelectedIndex+(e.Key==System.Windows.Input.Key.Left ? -1 : 1),0,_display.Length-1));e.Handled=true;
    }
    private static int ModelOrder(string model)=>ModelIdentity.Normalize(model) switch{"gpt-6.3-astra"=>-3,"gpt-6.2-astra"=>-2,"gpt-6.2-sol"=>-1,"gpt-6-astra"=>0,"gpt-6.1-sol"=>1,"gpt-5.6-luna"=>2,"gpt-6.1-terra"=>3,"gpt-5.6-sol"=>4,_=>5};
    internal static Brush ModelBrush(string model)=>ModelBrushes.GetOrAdd(ModelIdentity.Normalize(model),CreateModelBrush);
    private static Brush CreateModelBrush(string name)
    {
        if(name is "其他" or "other"){var other=new SolidColorBrush(System.Windows.Media.Color.FromRgb(153,165,174));other.Freeze();return other;}
        var index=name switch
        {
            "gpt-6-astra"=>0,"gpt-6.1-sol"=>10,"gpt-6-sol"=>1,"gpt-6-luna"=>2,
            "gpt-5.6-sol"=>3,"gpt-5.6-terra"=>4,"gpt-5.6-luna"=>5,
            "gpt-5.4-mini"=>6,"gpt-5.4"=>7,"gpt-5.5"=>8,
            "gpt-5.3-codex-spark"=>9,
            _=>StableColorIndex(name)
        };
        var colors=Colors;var color=name switch{"quota-observation"=>"#516CC1","gpt-6.3-astra"=>"#516CC1","gpt-6.2-astra"=>"#AD7754","gpt-6.2-sol"=>"#37908C","gpt-5.6-sol"=>"#C36183","gpt-6-astra"=>"#8B6CC1","gpt-6.1-sol"=>"#3C9392","gpt-6.1-terra"=>"#CB7954","gpt-5.6-luna"=>"#BE923B",_=>colors[index%colors.Length]};
        var brush=new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(color));brush.Freeze();return brush;
    }
    private static IEnumerable<Grid> PlotGrids(DependencyObject root)
    {
        for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(root,i);if(child is Grid grid && grid.Name=="BarPlot")yield return grid;
            foreach(var item in PlotGrids(child))yield return item;
        }
    }
    private static ScrollViewer? FindScroll(DependencyObject element)
    {
        if(element is ScrollViewer scroll)return scroll;
        for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(element);i++)
            if(FindScroll(System.Windows.Media.VisualTreeHelper.GetChild(element,i)) is { } child)return child;
        return null;
    }
    private static int StableColorIndex(string name)
    {
        uint value=2166136261;
        foreach(var letter in name)value=unchecked((value^letter)*16777619);
        return (int)(value%(uint)Colors.Length);
    }
    private static SolidColorBrush BrushesForOfficial()=>new SolidColorBrush(System.Windows.Media.Color.FromRgb(23,107,135));
    private void DayList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(_bindingDays)return;
        DrawDateAxis();
        EarlierDay.IsEnabled = DayList.SelectedIndex > 0;
        LaterDay.IsEnabled = DayList.SelectedIndex >= 0 && DayList.SelectedIndex + 1 < DayList.Items.Count;
        EarlierDay.Opacity = EarlierDay.IsEnabled ? 1 : .36;
        LaterDay.Opacity = LaterDay.IsEnabled ? 1 : .36;
        DailyDetailsButton.IsEnabled=DayList.SelectedItem is DayRow;
        RecordComparison.Visibility=Visibility.Collapsed;
        PeriodTotal.Visibility=_scoped && !_scopedDateSelected && _display.Length>0 ? Visibility.Collapsed : Visibility.Visible;
        PeriodCost.Visibility=QuotaTrend || _scoped && !_scopedDateSelected && _display.Length>0 ? Visibility.Collapsed : Visibility.Visible;
        if(_scoped && !UseTaskPreview && !_scopedDateSelected && _display.Length>0)
        {
            var first=_display[0].Date;var last=_display[^1].End;
            DaySummary.Text=Localization.Pick($"范围汇总 · {_display.Length} 个调用日",$"Range summary · {_display.Length} call dates");
            DayTimeRange.Text=$"{first:MM-dd} — {last:MM-dd}";
            SelectedTokenValue.Text=QuotaTrend ? _display.Any(day=>day.AttributedQuota is not null) ? $"{_display.Sum(day=>day.AttributedQuota??0):0.##} pp" : Localization.Pick("暂无可匹配观测","No matched observations") : NumberDisplay.Format(_display.Sum(day=>day.Total))+" Token";
            DayCost.Text=QuotaTrend ? "" : PeriodCost.Text;DayCost.ToolTip=CostDisplay.Basis+Localization.Pick("\n周额度按官方观测变化与模型、缓存、速度模式分配估算；未匹配不等于零。","\nWeekly quota is estimated from observed changes, model/cache mix and speed mode; unmatched does not mean zero.");DayQuotaSummary.Text=DayCreditSummary.Text="";DayModels.Text=Localization.Pick("点击或拖动图表查看某一天的模型明细","Select or drag on the chart for one day's model details");DayModelRows.ItemsSource=Array.Empty<ModelBreakdown>();CacheDetail.Visibility=Visibility.Collapsed;
            UpdateTrendSelection();return;
        }
        if(DayList.SelectedItem is not DayRow day)
        {
            RecordComparison.Visibility=Visibility.Collapsed;
            TaskDaySelection.Visibility = Visibility.Collapsed;
            DetailDate.Text="暂无调用明细";DaySummary.Text=Localization.Pick("暂无调用记录","No recorded calls");SelectedTokenValue.Text="—";
            DayCost.Text=DayQuotaSummary.Text=DayCreditSummary.Text="";DayModels.Text="";DayModelRows.ItemsSource=Array.Empty<ModelBreakdown>();CacheDetail.Visibility=Visibility.Collapsed;
            return;
        }
        UpdateTrendSelection();
        RecordComparison.Visibility=_scoped?Visibility.Collapsed:Visibility.Visible;
        var windowStart=new DateTimeOffset(day.Date.ToDateTime(TimeOnly.MinValue),Official ? TimeSpan.Zero : BeijingUsage.Offset).ToOffset(BeijingUsage.Offset);
        var windowEnd=new DateTimeOffset(day.End.AddDays(1).ToDateTime(TimeOnly.MinValue),Official ? TimeSpan.Zero : BeijingUsage.Offset).ToOffset(BeijingUsage.Offset);
        var comparison=day.Comparison;
        RecordComparison.Text=$"记录窗口 {windowStart:MM-dd HH:mm} — {windowEnd:MM-dd HH:mm}";
        if(Official)
        {
            RecordComparison.Text+=$"\n本机可见调用 {NumberDisplay.Format(comparison.VisibleTokens)} · 已隐藏调用 {NumberDisplay.Format(comparison.HiddenTokens)}\n本机合计 {NumberDisplay.Format(comparison.RecordedTokens)} Token";
            if(comparison.Difference is {} difference)
                RecordComparison.Text+=difference==0 ? " · 与官方汇总一致" : $"\n{(difference>0 ? "官方多出" : "本机多出")} {NumberDisplay.Format(Math.Abs(difference))} Token · 尚未匹配";
            if(_official is not null)RecordComparison.Text+=$"\n官方读取于 {_official.ReadAt.ToOffset(BeijingUsage.Offset):MM-dd HH:mm} · 汇总可能延迟";
        }
        else if(comparison.HiddenTokens>0)
            RecordComparison.Text+=$"\n仅统计本机可见任务；另有 {NumberDisplay.Format(comparison.HiddenTokens)} Token 的隐藏调用未计入上方数字。";
        DailyDetailsButton.ToolTip=day.Date==day.End?Localization.Pick("查看当日明细","Day details"):Localization.Pick("查看区间明细","Period details");
        DetailDate.Text=(day.Date==day.End ? $"{day.Date:MM/dd}" : $"{day.Date:MM/dd} – {day.End:MM/dd}")+" · "+Localization.Text("DeskCallDetails");
        DaySummary.Text=(_scoped ? Localization.Pick("选中调用日 · ","Selected call date · ") : "")+(day.End==day.Date ? $"{day.Date:yyyy/MM/dd}" : $"{day.Date:MM/dd} – {day.End:MM/dd}");
        SelectedTokenValue.Text=Official && !day.Known && day.Total==0 ? Localization.Pick("接口未返回数据","No data returned") : $"{(Official && !day.Known ? "≥ " : "")}{NumberDisplay.Format(day.Total)}";
        SelectedUnit.Visibility=QuotaTrend ? Visibility.Collapsed : Visibility.Visible;
        DayCost.Visibility=Visibility.Visible;DayCost.Text=Official ? day.Counters.TotalTokens>0 ? Localization.Pick("本机采样 ","Local sample ")+day.Cost : "" : Localization.Text("DeskCashLabel")+" "+day.Cost;DayCost.ToolTip=CostDisplay.Basis+Localization.Pick("\n周额度按官方观测变化与模型、缓存、速度模式分配估算；未匹配不等于零。","\nWeekly quota is estimated from observed changes, model/cache mix and speed mode; unmatched does not mean zero.");
        DayQuotaSummary.Text=day.QuotaKnown ? Localization.Pick($"当日账户额度消耗 ≥{day.QuotaDrop}% · 已记录区间",$"Daily quota consumed ≥{day.QuotaDrop}% · recorded intervals")
            : day.QuotaRemaining is { } remaining ? Localization.Pick($"当日最新观测剩余 {remaining}% · 单点记录不足以计算消耗。",$"Latest observation: {remaining}% remaining; one sample cannot determine consumption.") : Localization.Pick("当日尚无额度观测记录。","No quota observation for this day.");
        if(day.CrossDay>0)DayQuotaSummary.Text+=Localization.Pick($" 另有 {day.CrossDay} 个百分点跨日变化，无法精确分配到各日。",$" Another {day.CrossDay} points span multiple dates and cannot be assigned to one day.");
        DayTimeRange.Text="";DayModels.Text=Official ? Localization.Pick("官方日汇总未提供模型与缓存细分，不能从本机记录强行补齐。","Official daily totals do not include model or cache details.") : day.Models.Length==0 ? Localization.Pick("没有本机记录","No local records") : Localization.Pick($"消耗最多：{day.Models[0].Model}",$"Top model: {day.Models[0].Model}");
        if(!Official && day.Models.Any(model=>model.QuotaPoints is not null))
            DayModels.Text=Localization.Pick($"额度消耗最多：{day.Models.MaxBy(model=>model.QuotaPoints??-1)!.Model}",$"Largest quota use: {day.Models.MaxBy(model=>model.QuotaPoints??-1)!.Model}");
        else if(!Official && day.Models.Length>0)
        {
            var mainModels=day.Models.Where(model=>!model.Model.Contains("spark",StringComparison.OrdinalIgnoreCase)).ToArray();
            var priced=mainModels.Where(model=>model.EstimatedUsd is not null).ToArray();
            DayModels.Text=priced.Length==0 ? Localization.Pick("缺少主额度模型价格，无法比较额度贡献。","Main-quota model prices are unavailable; contribution cannot be compared.")
                : priced.Length<mainModels.Length || mainModels.Any(model=>!model.Complete)
                    ? Localization.Pick($"已计价模型中 API 等价值最高：{priced.MaxBy(model=>model.EstimatedUsd)!.Model}（其他模型价格不完整）",$"Highest API-equivalent value among priced models: {priced.MaxBy(model=>model.EstimatedUsd)!.Model} (others incomplete)")
                    : Localization.Pick($"API 等价值最高（主额度贡献参考）：{priced.MaxBy(model=>model.EstimatedUsd)!.Model}",$"Highest API-equivalent value (main-quota proxy): {priced.MaxBy(model=>model.EstimatedUsd)!.Model}");
        }
        if(Official)DayModels.Text=Localization.Pick($"本机 UTC 同日采样 {NumberDisplay.Format(day.Counters.TotalTokens)} Token · 下方模型和缓存只属于本机采样，不是官方细分。",
            $"Local UTC-day sample: {NumberDisplay.Format(day.Counters.TotalTokens)} tokens. Models and cache below are local samples, not official breakdowns.");
        if(QuotaTrend && _scoped)
        {
            SelectedTokenValue.Text=day.AttributedQuota is { } quota ? Localization.Pick($"{quota:0.##} 个周额度百分点",$"{quota:0.##} weekly quota points") : Localization.Pick("暂无可匹配观测","No matched observations");
            DayQuotaSummary.Visibility=Visibility.Visible;DayQuotaSummary.Text=Localization.Pick($"已匹配区间估算 · 覆盖 {day.AttributionCoverage:0.#}% Token",$"Matched-interval estimate · {day.AttributionCoverage:0.#}% token coverage");
            DayModels.Text=Localization.Pick("各模型的已匹配额度消耗（pp 为周额度百分点）","Matched quota by model (pp = weekly quota points)");
        }
        else if(QuotaTrend)
        {
            SelectedTokenValue.Text=day.QuotaKnown ? Localization.Pick($"≥{day.QuotaDrop}% 周额度",$"Observed ≥{day.QuotaDrop} weekly quota points") : Localization.Pick("暂无可匹配观测","No matched observations");
            DayQuotaSummary.Visibility=Visibility.Visible;
        }
        else if(_scoped)DayQuotaSummary.Visibility=Visibility.Collapsed;
        DayQuotaSummary.ToolTip=DayQuotaSummary.Text;SelectedTokenValue.ToolTip=RecordComparison.Text+"\n"+DayQuotaSummary.Text+"\n"+DayCreditSummary.Text;
        if(!_scoped)
        {
            var matched=day.AttributedQuota??0;
            if(day.QuotaKnown)
                DayQuotaSummary.Text=Localization.Pick($"已观测消耗 ≥{day.QuotaDrop:0.##}% 周额度 · 其中已匹配分摊 ≈{matched:0.##}% · 未匹配 {Math.Max(0,day.QuotaDrop-matched):0.##}%",
                    $"Observed ≥{day.QuotaDrop:0.##}% weekly quota · allocated ≈{matched:0.##}% · unmatched {Math.Max(0,day.QuotaDrop-matched):0.##}%")
                    +(day.CrossDay>0 ? Localization.Pick($" · 另有 {day.CrossDay}% 跨日变化",$" · another {day.CrossDay}% spans dates") : "");
            DayQuotaSummary.Visibility=Visibility.Visible;
            DayQuotaSummary.ToolTip=DayQuotaSummary.Text;
            if(day.QuotaKnown)
            {
                var extra = day.CrossDay > 0 ? Localization.Pick(" · 跨日另计"," · excludes cross-day") : "";
                var share = matched > 0 ? Localization.Pick($"已分摊 {matched:0.##}%", $"{matched:0.##}% allocated") : Localization.Pick("待匹配", "Unmatched");
                DayQuotaSummary.Text = QuotaTrend ? share + extra :
                    Localization.Pick($"周额度 ≥ {day.QuotaDrop:0.##}%", $"Weekly quota ≥ {day.QuotaDrop:0.##}%") +
                    (Math.Abs(day.QuotaDrop - matched) > .005 ? " · " + share : "") + extra;
            }
            DayModels.Text=Official ? Localization.Pick("以下为本机同日调用的额度分摊估算，官方汇总不提供模型扣点明细。","Model quota allocations below use local same-day calls; official totals do not include model quota details.")
                : Localization.Pick("按本机调用、缓存及速度模式分摊估算；其他设备和漏记会影响结果。","Estimated allocation by local calls, cache and speed mode; other devices and missing calls affect attribution.");
            DayModels.Visibility=Official ? Visibility.Visible : Visibility.Collapsed;DayModelRows.ToolTip=DayModels.Text;
        }
        DayCreditSummary.Visibility=Visibility.Collapsed;
        DayModelRows.Margin=new Thickness(0);DayModelRows.ItemsSource=day.Models.Select(model=>model with{QuotaMode=QuotaTrend,TokenSharePercent=model.RecordedTokens*100d/Math.Max(1,day.Counters.TotalTokens)}).OrderByDescending(model=>model.DisplaySharePercent).ToArray();CacheDetail.Visibility=_scoped || day.Counters.InputTokens==0 ? Visibility.Collapsed : Visibility.Visible;
        var creditDays=_dailyCredits??=CreditUsageHistory.Daily(_history,Official ? TimeSpan.Zero : BeijingUsage.Offset);
        var credits=Enumerable.Range(0,day.End.DayNumber-day.Date.DayNumber+1).Select(i=>creditDays.GetValueOrDefault(day.Date.AddDays(i))).Where(value=>value is not null).ToArray();
        DayCreditSummary.Visibility=Visibility.Collapsed;
        var spent=credits.Sum(value=>value!.Decrease);var gap=credits.Sum(value=>value!.CrossDayDecrease);
        DayCreditSummary.Text=credits.Length==0 ? Localization.Pick("积分：尚无可计算的余额变化记录（不代表扣款为零）。","Credits: no usable balance-change observations; this does not mean zero consumption.")
            : Localization.Pick($"账户积分余额减少 ≥{spent:0.##}",$"Account credit balance decreased by at least {spent:0.##}");
        var endAt=new DateTimeOffset(day.End.AddDays(1).ToDateTime(TimeOnly.MinValue),Official ? TimeSpan.Zero : BeijingUsage.Offset);
        var point=spent<=0 ? null : _history.Where(entry=>entry.CapturedAt<endAt && entry.WeeklyRemainingPercent is not null && entry.WeeklyResetsAt is not null).MaxBy(entry=>entry.CapturedAt);
        var creditRate=spent<=0 || point is null ? null : CreditTokenProjection.CreditsPerPoint(_report.Rows.ToArray(),_history,new(100-point.WeeklyRemainingPercent!.Value,10080,point.WeeklyResetsAt!.Value),point.WeeklyObservedAt!.Value);
        if(spent>0 && creditRate is >0)DayCreditSummary.Text+=Localization.Pick($" · 约相当于 {(double)spent/creditRate.Value:0.##}% 周额度（历史换算，非官方兑换）。",$" · approximately {(double)spent/creditRate.Value:0.##}% of weekly quota (historical estimate, not an official exchange).");
        else if(spent>0)DayCreditSummary.Text+=Localization.Pick(" · 缺少积分/额度匹配样本，暂不换算。"," · no matched credit/quota calibration to convert.");
        DayCreditSummary.Visibility=!_scoped && (spent>0 || gap>0) ? Visibility.Visible : Visibility.Collapsed;
        if(gap>0)DayCreditSummary.Text+=Localization.Pick($" 另有 {gap:0.##} 积分跨日变化，不能分配到本日。",$" Another {gap:0.##} credits span dates and cannot be assigned to this day.");
        var input=day.Counters.InputTokens;var cached=day.Counters.CachedInputTokens;var uncached=Math.Max(0,input-cached);
        CacheDaySummary.Text=input==0 ? Localization.Text("CacheNoInput") : $"缓存命中 {cached*100d/input:0.0}%";
        CacheMissSummary.Text=input==0 ? "未命中 —" : $"未命中 {uncached*100d/input:0.0}%";
        CacheDetail.ToolTip=$"命中输入 {NumberDisplay.Format(cached)} Token\n未命中输入 {NumberDisplay.Format(uncached)} Token";
        CacheHitColumn.Width=new GridLength(input==0 ? 0 : cached,GridUnitType.Star);CacheMissColumn.Width=new GridLength(input==0 ? 1 : uncached,GridUnitType.Star);
        CacheHitCount.Text=Localization.Text("CacheHitTokens",NumberDisplay.Format(cached));CacheMissCount.Text=Localization.Text("CacheMissTokens",NumberDisplay.Format(uncached));CacheRatioChart.Visibility=input==0 ? Visibility.Collapsed : Visibility.Visible;
        TaskDaySelection.Visibility=UseTaskPreview ? Visibility.Visible : Visibility.Collapsed;TaskDaySelection.Text=DaySummary.Text+" · "+SelectedTokenValue.Text;
        if (UseTaskPreview && _display.Length == 1)
        {
            var amount = QuotaTrend
                ? day.AttributedQuota is {} points ? Localization.Pick($"周额度约 {points:0.##}%", $"~{points:0.##}% weekly quota") : Localization.Pick("额度待匹配", "Quota pending")
                : NumberDisplay.Format(day.Total) + " Token";
            TaskDaySelection.Text = $"{day.Date:yyyy/MM/dd}    ·    {amount}";
        }
        ModelLegend.Visibility=UseTaskPreview && !QuotaTrend && _display.Length > 1 ? Visibility.Visible : Visibility.Collapsed;

    }
    private static string CostWithQuota(string cost,double? points)=>cost+" · "+(points is {} value
        ? Localization.Pick($"≈ {value:0.##}% 周额度",$"≈ {value:0.##}% weekly quota")
        : Localization.Pick("额度未匹配","Quota unmatched"));
    private sealed record Segment(double Height,Brush Brush,string ToolTip);
    private sealed record ModelBreakdown(string Model,string Tokens,string Share,Brush Brush,string Cost,decimal? EstimatedUsd,bool Complete)
    {
        public string ApiCost {get;init;}="";
        public string ModelLabel => DashboardWindow.DisplayModel(Model);
        public bool QuotaMode {get;init;}
        public double TokenSharePercent {get;init;}
        public double DisplaySharePercent=>QuotaMode ? QuotaSharePercent : TokenSharePercent;
        public string DisplayAmount=>QuotaMode ? QuotaText : TokenText;
        public string DisplayDetail=>QuotaMode ? TokenText : QuotaText;
        public string DisplayShare=>QuotaMode && QuotaPoints is null ? "未匹配" : $"{DisplaySharePercent:0.#}%";
        public double? QuotaPoints {get;init;}
        public long RecordedTokens {get;init;}
        public double? ObservedQuota {get;init;}
        public string QuotaText=>QuotaPoints is {} points ? Localization.Pick($"≈ {points:0.##}% 周额度",$"≈ {points:0.##}% weekly quota") : Localization.Pick("额度未匹配","Quota unmatched");
        public string TokenText=>NumberDisplay.Format(RecordedTokens)+" Token";
        public double QuotaSharePercent=>QuotaPoints is {} points && ObservedQuota is >0 and {} total ? Math.Clamp(points*100/total,0,100) : 0;
        public string QuotaShare=>QuotaPoints is not null && ObservedQuota is >0 ? Localization.Pick($"占已观测额度 {QuotaSharePercent:0.#}%",$"{QuotaSharePercent:0.#}% of observed quota") : "";
    };
    private sealed record DayRow(DateOnly Date,DateOnly End,string Label,string DateLabel,long Total,string ToolTip,Segment[] Segments,ModelBreakdown[] Models,TokenUsageCounters Counters,bool Known,string Cost,int QuotaDrop,bool QuotaKnown,string QuotaText,int? QuotaRemaining,int CrossDay){public RecordedTokenComparison Comparison {get;init;}=new(0,0,0,null);public double? AttributedQuota {get;init;}public double AttributionCoverage {get;init;}public bool ShowLocalSample {get;init;}public Segment[] LocalSegments {get;init;}=[];};
    private sealed record ModelLegendEntry(string Model,Brush Brush,string Share);
}


