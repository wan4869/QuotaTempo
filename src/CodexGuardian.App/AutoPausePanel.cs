using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CodexGuardian.Core;
using Button=System.Windows.Controls.Button;
using CheckBox=System.Windows.Controls.CheckBox;
using Control=System.Windows.Controls.Control;
using Color=System.Windows.Media.Color;
using Brushes=System.Windows.Media.Brushes;
using Orientation=System.Windows.Controls.Orientation;

namespace CodexGuardian.App;

public sealed class AutoPausePanel : Border
{
    private readonly CheckBox _enabled=new();
    private readonly Button[] _modes=new Button[3];
    private readonly ScheduleDateTimePicker _schedule=new();
    private readonly Button _dateButton=new();
    private readonly Button _percentButton=new();
    private readonly Popup _calendarPopup=new(){AllowsTransparency=true,StaysOpen=false,Placement=PlacementMode.Top};
    private readonly Popup _quotaPopup=new(){AllowsTransparency=true,StaysOpen=false,Placement=PlacementMode.Top};
    private readonly StackPanel _quota=new();
    private readonly StackPanel _refill=new();
    private readonly WheelPicker _percent=new("Weekly remaining",32){Width=120};
    private readonly TextBlock _status=new(){FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _rule=new(){FontSize=12,TextWrapping=TextWrapping.Wrap};
    private readonly Button _apply=new();
    private readonly List<Action> _localizers=[];
    private readonly Func<AutoPauseRules,Task> _applyRules;
    private AutoPauseRules _appliedRules;
    private int _mode;
    private bool _loading;
    private bool _changing;
    private bool _dirty;
    private string _language="";
    public AutoPausePanel():this((System.Windows.Application.Current as App)?.Settings.AutoPause??new()){}
    public AutoPausePanel(AutoPauseRules rules,Func<AutoPauseRules,Task>? applyRules=null)
    {
        _appliedRules=rules;_applyRules=applyRules??(updated=>((App)System.Windows.Application.Current).ApplyAutoPauseRulesAsync(updated));
        CornerRadius=new CornerRadius(0);Padding=new Thickness(0,18,0,8);BorderThickness=new Thickness(0,1,0,0);SetResourceReference(BorderBrushProperty,"GlassLine");SetResourceReference(BackgroundProperty,"GlassCard");
        var body=new StackPanel();Child=body;
        var header=new DockPanel();_enabled.Width=42;_enabled.Height=26;_enabled.VerticalAlignment=VerticalAlignment.Center;
        _enabled.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox"><Border x:Name="Track" Background="{DynamicResource GlassLine}" CornerRadius="13" BorderThickness="1" BorderBrush="Transparent"><Ellipse x:Name="Knob" Width="20" Height="20" Margin="2" HorizontalAlignment="Left" Fill="White"/></Border><ControlTemplate.Triggers><Trigger Property="IsChecked" Value="True"><Setter TargetName="Track" Property="Background" Value="{DynamicResource AccentInk}"/><Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource AccentInk}"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");
        _localizers.Add(()=>System.Windows.Automation.AutomationProperties.SetName(_enabled,Localization.Pick("自动暂停开关","Auto-pause switch")));
        DockPanel.SetDock(_enabled,Dock.Right);header.Children.Add(_enabled);header.Children.Add(Label("自动暂停","Auto-pause",16,true));body.Children.Add(header);
        var controls=new WrapPanel{Margin=new Thickness(0,12,0,0)};body.Children.Add(controls);
        var tabs=new UniformGrid{Columns=3};var tabSurface=new Border{CornerRadius=new CornerRadius(8),Padding=new Thickness(3),Margin=new Thickness(0,0,12,8),Child=tabs};tabSurface.SetResourceReference(BackgroundProperty,"GlassRaised");controls.Children.Add(tabSurface);
        var chinese=new[]{"定时暂停","额度低于","额度回满"};var english=new[]{"Scheduled","Quota threshold","Quota refilled"};
        for(var i=0;i<3;i++){var index=i;var button=new Button{Padding=new Thickness(12,8,12,8)};StyleButton(button);_localizers.Add(()=>button.Content=Localization.Pick(chinese[index],english[index]));button.Click+=(_,_)=>SelectMode(index);_modes[i]=button;tabs.Children.Add(button);}
        StyleButton(_dateButton);_dateButton.Padding=new Thickness(12,10,12,10);_dateButton.Margin=new Thickness(0,0,0,8);_dateButton.SetResourceReference(Control.BackgroundProperty,"GlassRaised");controls.Children.Add(_dateButton);
        _calendarPopup.PlacementTarget=_dateButton;var calendarBody=new StackPanel();calendarBody.Children.Add(_schedule);
        var done=new Button{HorizontalAlignment=System.Windows.HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0)};StyleButton(done);_localizers.Add(()=>done.Content=Localization.Pick("完成","Done"));done.Click+=(_,_)=>_calendarPopup.IsOpen=false;calendarBody.Children.Add(done);
        var calendarSurface=new Border{Width=570,Padding=new Thickness(18),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,0,8),Child=calendarBody};calendarSurface.SetResourceReference(BackgroundProperty,"GlassSurface");calendarSurface.SetResourceReference(BorderBrushProperty,"GlassLine");_calendarPopup.Child=calendarSurface;body.Children.Add(_calendarPopup);
        _dateButton.Click+=(_,_)=>_calendarPopup.IsOpen=!_calendarPopup.IsOpen;
        StyleButton(_percentButton);_percentButton.Padding=new Thickness(12,10,12,10);_percentButton.SetResourceReference(Control.BackgroundProperty,"GlassRaised");
        _quotaPopup.PlacementTarget=_percentButton;var percentSurface=new Border{Padding=new Thickness(12),CornerRadius=new CornerRadius(12),BorderThickness=new Thickness(1),Child=_percent,Margin=new Thickness(0,0,0,8)};percentSurface.SetResourceReference(BackgroundProperty,"GlassSurface");percentSurface.SetResourceReference(BorderBrushProperty,"GlassLine");_quotaPopup.Child=percentSurface;body.Children.Add(_quotaPopup);_percentButton.Click+=(_,_)=>_quotaPopup.IsOpen=!_quotaPopup.IsOpen;
        var quotaRow=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=System.Windows.HorizontalAlignment.Center};
        var before=Label("周额度剩余","Weekly remaining",15);before.VerticalAlignment=VerticalAlignment.Center;before.Margin=new Thickness(0,0,18,0);quotaRow.Children.Add(before);quotaRow.Children.Add(_percentButton);
        var after=Label("或更低时暂停","or lower",15);after.VerticalAlignment=VerticalAlignment.Center;after.Margin=new Thickness(18,0,0,0);quotaRow.Children.Add(after);_quota.Children.Add(quotaRow);
        _quota.Margin=new Thickness(0,0,0,8);controls.Children.Add(_quota);
        var refillTitle=Label("回满 100% 时暂停","Pause at 100%",14,true);refillTitle.Margin=new Thickness(0,0,0,4);_refill.Children.Add(refillTitle);
        var refillHelp=Label("包含自然重置；本人使用重置卡恢复的额度不触发。","Includes scheduled resets; your own reset card does not trigger a pause.",13);refillHelp.Margin=new Thickness(0);_refill.Children.Add(refillHelp);_refill.MaxWidth=390;controls.Children.Add(_refill);
        var footer=new Grid{Margin=new Thickness(0,4,0,0)};footer.ColumnDefinitions.Add(new());footer.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        var messages=new StackPanel{Margin=new Thickness(0,0,12,0)};_status.SetResourceReference(TextBlock.ForegroundProperty,"GlassInk");_rule.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");_rule.Margin=new Thickness(0,4,0,0);messages.Children.Add(_status);messages.Children.Add(_rule);footer.Children.Add(messages);
        StyleButton(_apply);_apply.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,"AccentInk");_apply.Foreground=Brushes.White;_apply.Padding=new Thickness(16,9,16,9);_apply.VerticalAlignment=VerticalAlignment.Center;_localizers.Add(()=>_apply.Content=Localization.Pick("应用更改","Apply changes"));Grid.SetColumn(_apply,1);footer.Children.Add(_apply);body.Children.Add(footer);
        _enabled.Click+=async(_,_)=>await ToggleAsync();_apply.Click+=async(_,_)=>await ApplyDraftAsync();
        _schedule.SelectionChanged+=DraftChanged;_percent.SelectionChanged+=DraftChanged;
        Loaded+=(_,_)=>{if(System.Windows.Application.Current is App app)app.AutoPause.StatusChanged+=Refresh;Refresh();};
        Unloaded+=(_,_)=>{if(System.Windows.Application.Current is App app)app.AutoPause.StatusChanged-=Refresh;};
        LoadRules(rules);Refresh();
    }
    private TextBlock Label(string cn,string en,double size,bool bold=false)
    {var b=new TextBlock{FontSize=size,FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal,TextWrapping=TextWrapping.Wrap};b.SetResourceReference(TextBlock.ForegroundProperty,"GlassInk");_localizers.Add(()=>b.Text=Localization.Pick(cn,en));return b;}
    internal static void StyleButton(Button b)
    {
        b.SetResourceReference(Control.ForegroundProperty,"GlassInk");b.Background=Brushes.Transparent;b.BorderBrush=Brushes.Transparent;b.BorderThickness=new Thickness(0);b.FontSize=13;b.Padding=new Thickness(10,7,10,7);
        b.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button"><Border x:Name="Face" Background="{TemplateBinding Background}" CornerRadius="9" Padding="{TemplateBinding Padding}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"><ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value="0.72"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="{DynamicResource AccentInk}"/><Setter TargetName="Face" Property="BorderThickness" Value="1"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.45"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");b.HorizontalContentAlignment=System.Windows.HorizontalAlignment.Center;
    }
    private void LoadRules(AutoPauseRules rules)
    {
        _loading=true;_appliedRules=rules;_enabled.IsChecked=rules.Enabled;_mode=rules.ScheduledAt is not null ? 0 : rules.RemainingPercent is not null ? 1 : rules.OnRefill ? 2 : 0;
        _schedule.SetValue(rules.ScheduledAt??DateTimeOffset.UtcNow.AddHours(1));_percent.SetItems(Enumerable.Range(0,101).Select(n=>$"{n}%").ToArray(),rules.RemainingPercent??10);
        _dirty=false;_loading=false;UpdateMode();
    }
    private void SelectMode(int mode){if(mode==_mode)return;_mode=mode;DraftChanged();}
    private void UpdateMode()
    {
        _dateButton.Visibility=_mode==0 ? Visibility.Visible : Visibility.Collapsed;
        if(_mode!=0)_calendarPopup.IsOpen=false;if(_mode!=1)_quotaPopup.IsOpen=false;
        if(_schedule.TryGetValue(out var date,out _))_dateButton.Content=date.ToOffset(BeijingUsage.Offset).ToString("yyyy/MM/dd  HH:mm:ss",CultureInfo.InvariantCulture)+"  ▾";
        _percentButton.Content=_percent.SelectedIndex.ToString(CultureInfo.InvariantCulture)+"%  ▾";_quota.Visibility=_mode==1 ? Visibility.Visible : Visibility.Collapsed;_refill.Visibility=_mode==2 ? Visibility.Visible : Visibility.Collapsed;
        for(var i=0;i<3;i++){if(i==_mode){_modes[i].SetResourceReference(Control.BackgroundProperty,"GlassCard");_modes[i].FontWeight=FontWeights.SemiBold;}else{_modes[i].Background=Brushes.Transparent;_modes[i].FontWeight=FontWeights.Normal;}System.Windows.Automation.AutomationProperties.SetHelpText(_modes[i],i==_mode ? Localization.Pick("已选择","Selected") : "");}
        _apply.Visibility=_dirty&&_appliedRules.Enabled ? Visibility.Visible : Visibility.Collapsed;
    }
    private void DraftChanged(){if(_loading)return;_dirty=true;UpdateMode();RefreshStatus();}
    public void Refresh()
    {
        if(!_changing && System.Windows.Application.Current is App app && app.Settings.AutoPause!=_appliedRules)LoadRules(app.Settings.AutoPause);
        if(_language!=Localization.LanguageCode){_language=Localization.LanguageCode;foreach(var localize in _localizers)localize();_schedule.Relocalize();UpdateMode();}RefreshStatus();
    }
    private void RefreshStatus()
    {
        var label=_appliedRules.Enabled ? Localization.Pick("监测中","Monitoring") : Localization.Pick("未开启","Off");
        if(_dirty&&_appliedRules.Enabled)label+=Localization.Pick(" · 更改尚未应用"," · changes not applied");
        if(_status.Text!=label)_status.Text=label;
        var summary=Localization.Pick("只暂停本机 Codex 任务，ChatGPT 对话不受影响。","Pauses local Codex tasks only; ChatGPT is unaffected.");
        if(_appliedRules.Enabled)
        {
            summary=_appliedRules.ScheduledAt is {} at ? at.ToOffset(BeijingUsage.Offset).ToString("yyyy/MM/dd HH:mm:ss",CultureInfo.InvariantCulture)+Localization.Pick(" 暂停"," · pause") : _appliedRules.RemainingPercent is {} percent ? Localization.Pick($"周额度 ≤ {percent}% 时暂停",$"Pause when weekly quota ≤ {percent}%") : Localization.Pick("非本人用卡回满时暂停","Pause on unattributed refill");
            var status=(System.Windows.Application.Current as App)?.AutoPause.Status;
            if(!string.IsNullOrEmpty(status)&&status!=Localization.Pick("自动监测已开启","Automatic monitoring is on")&&status!=Localization.Pick("自动监测已关闭","Automatic monitoring is off"))summary+="\n"+status;
        }
        if(_rule.Text!=summary)_rule.Text=summary;
    }
    public bool TryBuild(out AutoPauseRules rules,out string error)
    {
        error="";rules=new();DateTimeOffset? at=null;
        if(_mode==0){if(!_schedule.TryGetValue(out var selected,out error))return false;if(selected<=DateTimeOffset.UtcNow){error=Localization.Pick("请选择未来的日期与时间。","Choose a future date and time.");return false;}at=selected;}
        rules=new(_appliedRules.Enabled,at,_mode==1 ? _percent.SelectedIndex : null,_mode==2);return true;
    }
    private async Task ToggleAsync()
    {
        var enable=_enabled.IsChecked==true;_enabled.IsChecked=_appliedRules.Enabled;if(_changing)return;
        if(!enable){await SaveAsync(_appliedRules with{Enabled=false});return;}
        if(!TryBuild(out var rules,out var error)){_status.Text=error;return;}await SaveAsync(rules with{Enabled=true});
    }
    private async Task ApplyDraftAsync(){if(!TryBuild(out var rules,out var error)){_status.Text=error;return;}await SaveAsync(rules);}
    private async Task SaveAsync(AutoPauseRules rules)
    {
        if(_changing)return;_changing=true;_enabled.IsEnabled=false;_apply.IsEnabled=false;
        try{await _applyRules(rules);LoadRules(rules);RefreshStatus();}
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException){_status.Text=Localization.Pick("保存失败，监测未改变：","Save failed; monitoring is unchanged: ")+error.Message;}
        finally{_changing=false;_enabled.IsEnabled=true;_apply.IsEnabled=true;_enabled.IsChecked=_appliedRules.Enabled;}
    }
}
