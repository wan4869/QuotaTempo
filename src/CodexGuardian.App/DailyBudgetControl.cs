using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CodexGuardian.Core;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
namespace CodexGuardian.App;

public sealed class DailyBudgetControl : StackPanel
{
    private readonly TextBlock _state=new(){FontSize=12,FontWeight=FontWeights.Normal,Text=Localization.Pick("剩余预算","Budget remaining")};
    private readonly TextBlock _remaining=new(){FontSize=25,FontWeight=FontWeights.SemiBold,Text=Localization.Pick("读取中…","Loading…"),Margin=new Thickness(0),TextWrapping=TextWrapping.Wrap};
    private int _request;
    public DailyBudgetControl()
    {
        _state.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");
        _remaining.FontSize=24;
        _remaining.TextWrapping=TextWrapping.NoWrap;
        Children.Add(_state);
        Children.Add(new Viewbox{Child=_remaining,Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,
            HorizontalAlignment=System.Windows.HorizontalAlignment.Left,MaxHeight=30,Margin=new Thickness(0,9,0,0)});
    }
    public async Task RefreshAsync(QuotaSnapshot snapshot,DailyBudgetService service,bool enabled,TokenUsageReport? report=null,string? currentModel=null,ModelSelection? selection=null)
    {
        var request=++_request;
        if(!enabled){_state.Text=Localization.Pick("个性化估算已关闭","Personalized estimates are off");_remaining.Text="—";ToolTip=Localization.Pick("可在设置中开启","Enable in Settings");return;}
        if(service.CachedFor(snapshot,currentModel) is { } cached)Apply(cached,snapshot.RefreshFailed);
        try {var insight=await service.GetAsync(snapshot,report,currentModel:currentModel,selection:selection);if(request==_request)Apply(insight,snapshot.RefreshFailed);}
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {if(request==_request){_state.Text=Localization.Pick("预算暂时无法读取","Budget unavailable");_remaining.Text="—";ToolTip=Localization.Pick("请稍后刷新","Refresh to retry");}}
    }
    public void Apply(DailyBudgetState? state,bool stale=false)
    {
        var budget=state?.Output.Budget;
        var excess=budget?.AttributionComplete==true && budget.TokensBeyondFrozenAnchor is >0;
        _remaining.Foreground=excess ? Brushes.Firebrick : (System.Windows.Media.Brush)FindResource("GlassInk");
        _state.Text=excess ? Localization.Pick("超出初始建议（估算）","Above initial suggestion (estimate)") : Localization.Pick("今日建议剩余 Token","Suggested Token remaining today");
        var amount=excess ? budget?.TokensBeyondFrozenAnchor : budget?.RecommendedAdditionalTokens;
        _remaining.Text=amount is long tokens ? NumberDisplay.Compact(tokens)
            : state?.Panel.BudgetBlocked==true ? Localization.Pick("基准待核对","Check baseline") : "—";
        var note=(stale ? Localization.Pick("旧额度数据 · ","Old quota data · ") : "")+(state?.Panel.Balance??Localization.Pick("等待官方周额度","Waiting for official weekly quota"));
        ToolTip=state is null ? note : note+"\n"+state.Panel.AdditionalBudget+"\n"+state.Panel.Basis+"\n"+state.Panel.InitialBudgetExcess+"\n"+string.Join("\n",state.Output.Notes);
    }
}
