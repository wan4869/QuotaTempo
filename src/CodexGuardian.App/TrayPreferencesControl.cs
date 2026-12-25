using System.Windows;
using System.Windows.Controls;
using CodexGuardian.Core;
using CheckBox=System.Windows.Controls.CheckBox;
using ComboBox=System.Windows.Controls.ComboBox;

namespace CodexGuardian.App;

public sealed class TrayPreferencesControl : StackPanel
{
    private StackPanel _settings;
    public StackPanel AppearanceContent {get;}=new();
    public StackPanel WidgetContent {get;}=new();
    public StackPanel ReceiptOptions {get;}=new();
    public StackPanel ReceiptContent {get;}=new();
    private readonly QuotaSnapshot? _snapshot;
    private readonly string[] _order=QuickPanelLayout.DefaultOrder;
    public GuardianSettings Settings {get;private set;}
    public TrayPreferencesControl(GuardianSettings settings,QuotaSnapshot? snapshot)
    {Settings=settings;_snapshot=snapshot;_settings=WidgetContent;BuildSettings();}
    private void SetSettings(GuardianSettings settings)=>Settings=settings;
    private void BuildSettings()
    {
        _settings=WidgetContent;
        AddChoice(Localization.Pick("托盘显示","Tray quota"),new[]{("auto",Localization.Pick("自动选择最低剩余额度","Lowest remaining quota automatically"))}.Concat(QuotaDisplayPolicy.Targets(_snapshot).Select(t=>($"{t.BucketId}:{t.Window.WindowMinutes}",$"{Localization.QuotaName(t.BucketId,t.BucketName)} · {WindowName(t.Window)}"))).ToArray(),QuotaDisplayPolicy.IsPro(_snapshot) && Settings.TrayQuota.EndsWith(":300",StringComparison.Ordinal) ? "auto" : Settings.TrayQuota,v=>Settings with {TrayQuota=v});
        AddChoice(Localization.Pick("图标样式","Tray icon style"),[("Ring",Localization.Pick("双环：额度 / 重置时间","Two rings: quota / reset time")),("Bars",Localization.Pick("双条：额度 / 重置时间","Two bars: quota / reset time")),("Percent",Localization.Pick("剩余百分比数字","Remaining percentage"))],Settings.TrayIconStyle,v=>Settings with {TrayIconStyle=v});
        _settings=AppearanceContent;
        AddChoice(Localization.Pick("明暗模式","Color scheme"),[("System",Localization.Pick("跟随系统","System")),("Light",Localization.Pick("浅色","Light")),("Dark",Localization.Pick("深色","Dark"))],Settings.TrayAppearance,v=>Settings with {TrayAppearance=v});
        _settings=WidgetContent;
        foreach(var name in _order)
        {
            var check=new CheckBox {Content=name switch {"quota"=>Localization.Pick("显示额度与重置","Show quota and reset"), "tokens"=>Localization.Pick("显示本机今日 Token","Show local tokens today"),_=>Localization.Pick("显示周期记录","Show cycle history")},IsChecked=!(Settings.HiddenTraySections??[]).Contains(name) && (name!="tokens" || !(Settings.HiddenTraySections??[]).Contains("budget")),Margin=new Thickness(0)};
            check.Click+=(_,_)=>{var hidden=(Settings.HiddenTraySections??[]).ToHashSet();if(name=="tokens")hidden.Remove("budget");if(check.IsChecked==true)hidden.Remove(name);else hidden.Add(name);SetSettings(Settings with {HiddenTraySections=hidden.ToArray()});};_settings.Children.Add(check);
        }
        foreach(var target in QuotaDisplayPolicy.Targets(_snapshot))
        {
            var key=$"{target.BucketId}:{target.Window.WindowMinutes}";
            var check=new CheckBox {Content=Localization.Pick($"显示 {Localization.QuotaName(target.BucketId,target.BucketName)} · {WindowName(target.Window)}",$"Show {Localization.QuotaName(target.BucketId,target.BucketName)} · {WindowName(target.Window)}"),IsChecked=!(Settings.HiddenTrayQuotas??[]).Contains(key),Margin=new Thickness(0,4,0,4)};
            check.Click+=(_,_)=>{var hidden=(Settings.HiddenTrayQuotas??[]).ToHashSet();if(check.IsChecked==true)hidden.Remove(key);else hidden.Add(key);SetSettings(Settings with {HiddenTrayQuotas=hidden.ToArray()});};_settings.Children.Add(check);
        }
        _settings=ReceiptContent;
        var enabled=AddReceiptToggle(Localization.Pick("任务结束时显示小票","Show receipt after completion"),Settings.ReceiptEnabled,v=>Settings with {ReceiptEnabled=v});
        System.Windows.Automation.AutomationProperties.SetAutomationId(enabled,"ReceiptEnabled");
        var receiptOptions=ReceiptOptions;
        ReceiptContent.Children.Add(receiptOptions);
        receiptOptions.SetBinding(IsEnabledProperty,new System.Windows.Data.Binding("IsChecked"){Source=enabled});
        receiptOptions.SetBinding(VisibilityProperty,new System.Windows.Data.Binding("IsChecked"){Source=enabled,Converter=new BooleanToVisibilityConverter()});
        _settings=receiptOptions;
        AddChoice(Localization.Pick("显示时长","Receipt duration"),[("3",Localization.Pick("3 秒","3s")),("8",Localization.Pick("8 秒","8s")),("15",Localization.Pick("15 秒","15s")),("0",Localization.Pick("手动关闭","Keep"))],Settings.ReceiptSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),v=>Settings with {ReceiptSeconds=int.Parse(v,System.Globalization.CultureInfo.InvariantCulture)});
        var cost=AddReceiptToggle(Localization.Pick("在小票上显示 API 参考金额","Show estimated API cost on receipts"),Settings.ReceiptShowCost,v=>Settings with {ReceiptShowCost=v});
        System.Windows.Automation.AutomationProperties.SetAutomationId(cost,"ReceiptShowCost");
        AddReceiptToggle(Localization.Pick("打印音效","Printer sound"),Settings.ReceiptSound,v=>Settings with {ReceiptSound=v});
        AddReceiptToggle(Localization.Pick("小票随悬浮窗隐藏","Hide receipts with widget"),Settings.ReceiptHideWithWidget,v=>Settings with {ReceiptHideWithWidget=v});
    }
    private CheckBox AddReceiptToggle(string label,bool selected,Func<bool,GuardianSettings> change)
    {var check=new CheckBox{Content=label,IsChecked=selected,Margin=new Thickness(0)};check.Click+=(_,_)=>SetSettings(change(check.IsChecked==true));_settings.Children.Add(check);return check;}
    private void AddChoice(string title,(string Key,string Label)[] options,string selected,Func<string,GuardianSettings> change)
    {
        var row=new Grid{Margin=new Thickness(0,2,0,2)};row.ColumnDefinitions.Add(new());row.ColumnDefinitions.Add(new(){Width=new GridLength(_settings==WidgetContent ? 230 : 312)});
        var caption=Text(title,13);caption.VerticalAlignment=VerticalAlignment.Center;row.Children.Add(caption);var combo=new ComboBox {ItemsSource=options.Select(o=>new Choice(o.Key,o.Label)).ToArray(),DisplayMemberPath="Label",SelectedValuePath="Key",SelectedValue=selected,Margin=new Thickness(0,2,0,2)};
        combo.SelectionChanged+=(_,_)=>{if(combo.SelectedValue is string value)SetSettings(change(value));};Grid.SetColumn(combo,1);row.Children.Add(combo);if(_settings!=WidgetContent){var segments=SegmentedChoice.Create(combo);Grid.SetColumn(segments,1);row.Children.Add(segments);}var separator=new Border{BorderThickness=new Thickness(0,0,0,1),Padding=new Thickness(0,2,0,2),Child=row};separator.SetResourceReference(Border.BorderBrushProperty,"GlassLine");_settings.Children.Add(separator);
    }

    private static TextBlock Text(string text,double size)=>new(){Text=text,FontSize=size,Margin=new Thickness(0)};
    private static string WindowName(QuotaWindow window)=>window.WindowMinutes==300 ? Localization.Pick("5 小时","5 hours") : window.WindowMinutes==10080 ? Localization.Pick("每周","Weekly") : Localization.Pick($"{window.WindowMinutes/60d:g} 小时",$"{window.WindowMinutes/60d:g} hours");
    private sealed record Choice(string Key,string Label)
    {
        public override string ToString()=>Label;
    }
}
