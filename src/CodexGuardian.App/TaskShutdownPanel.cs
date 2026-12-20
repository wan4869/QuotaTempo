using CheckBox=System.Windows.Controls.CheckBox;
using Button=System.Windows.Controls.Button;
using Application=System.Windows.Application;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CodexGuardian.Core;
using CodexGuardian.Providers;
namespace CodexGuardian.App;

public sealed class TaskShutdownService : IDisposable
{
    private readonly TaskShutdownDecision _decision=new();
    private readonly Func<IReadOnlyList<string>,CancellationToken,Task<bool>> _idle;
    private readonly Action _shutdown;
    private bool _checking;
    private CancellationTokenSource? _execution;
    private DateTimeOffset _nextCheck;
    public bool Enabled=>_decision.Enabled;
    public string Status {get;private set;}="关闭";
    public event Action? Changed;
    public event Action? CountdownStarted;
    public TaskShutdownService():this(CheckIdleAsync,()=>Process.Start(new ProcessStartInfo
        {FileName=Path.Combine(Environment.SystemDirectory,"shutdown.exe"),Arguments="/s /f /t 0",UseShellExecute=false,CreateNoWindow=true})){}
    public TaskShutdownService(Func<IReadOnlyList<string>,CancellationToken,Task<bool>> idle,Action shutdown){_idle=idle;_shutdown=shutdown;}
    public void Arm(IReadOnlyList<CodexWorkSession> sessions,DateTimeOffset now)
    {_execution?.Cancel();_execution?.Dispose();_execution=new();_decision.Arm(sessions,now);_nextCheck=now;SetStatus("已开启 · 等待 Codex 任务全部完成");}
    public void Cancel(){_execution?.Cancel();_decision.Cancel();SetStatus("关闭");}
    public void Dispose(){Cancel();_execution?.Dispose();}
    private void SetStatus(string status){Status=status;Changed?.Invoke();}
    public async Task CheckAsync(IReadOnlyList<CodexWorkSession> sessions,DateTimeOffset now)
    {
        if(!Enabled)return;
        _decision.Observe(sessions);
        if(!_decision.Completed){SetStatus("监测中 · 等待任务成功完成");return;}
        if(_decision.ShutdownAt is {} at && now<at){SetStatus($"全部完成 · {Math.Max(0,(int)Math.Ceiling((at-now).TotalSeconds))} 秒后关机");return;}
        if(_checking || now<_nextCheck)return;
        _checking=true;var token=_execution!.Token;
        try
        {
            if(!await _idle(_decision.ThreadIds,token))
            {_decision.WaitForTasks();_nextCheck=now.AddSeconds(5);SetStatus("等待 Codex 确认任务及目标均已结束");return;}
            if(token.IsCancellationRequested || !Enabled || !_decision.Completed)return;
            if(_decision.ShutdownAt is null){_decision.ConfirmIdle(now);SetStatus("全部完成 · 30 秒后关机");CountdownStarted?.Invoke();}
            else{_decision.Cancel();SetStatus("正在请求 Windows 强制关机");_shutdown();}
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception error) when(error is IOException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {_decision.Cancel();SetStatus("关机监测已停止："+error.Message);}
        finally{_checking=false;}
    }
    private static async Task<bool> CheckIdleAsync(IReadOnlyList<string> ids,CancellationToken token)
    {
        using var desktop=new CodexDesktopControl();await desktop.ConnectAsync(token);
        foreach(var id in ids)
        {var state=await desktop.ReadStateAsync(id,token);if(state is null || CodexDesktopControl.IsActiveCodex(state.Value))return false;}
        return true;
    }
}

public sealed class TaskShutdownPanel : Border
{
    private readonly TaskShutdownService _service;
    private readonly CheckBox _toggle=new(){Width=42,Height=26,VerticalAlignment=VerticalAlignment.Center};
    private readonly TextBlock _status=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
    private static Window? _countdown;
    private bool _syncing;
    public TaskShutdownPanel():this(((App)Application.Current).TaskShutdown){}
    public TaskShutdownPanel(TaskShutdownService service)
    {
        _service=service;BorderThickness=new Thickness(0,1,0,0);Padding=new Thickness(0,18,0,8);SetResourceReference(BorderBrushProperty,"GlassLine");
        var body=new StackPanel();Child=body;var header=new DockPanel();DockPanel.SetDock(_toggle,Dock.Right);header.Children.Add(_toggle);
        header.Children.Add(new TextBlock{Text="任务完成后关机",FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});body.Children.Add(header);
        _toggle.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="CheckBox"><Border x:Name="Track" Background="{DynamicResource GlassLine}" CornerRadius="13" BorderBrush="Transparent" BorderThickness="1"><Ellipse x:Name="Knob" Fill="White" Width="20" Height="20" Margin="2" HorizontalAlignment="Left"/></Border><ControlTemplate.Triggers><Trigger Property="IsChecked" Value="True"><Setter TargetName="Track" Property="Background" Value="{DynamicResource AccentInk}"/><Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource AccentInk}"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");
        System.Windows.Automation.AutomationProperties.SetName(_toggle,"任务全部完成后自动关机开关");
        var note=new TextBlock{Text="仅本次运行有效。全部完成后倒计时 30 秒，可取消；随后强制关闭应用并关机，未保存的内容会丢失。",FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};note.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");body.Children.Add(note);body.Children.Add(_status);
        _toggle.Checked+=(_,_)=>{if(!_syncing)_service.Arm(((MainWindow)((App)Application.Current).MainWindow).ViewModel.Conversations.Select(c=>c.Session).ToArray(),DateTimeOffset.UtcNow);};
        _toggle.Unchecked+=(_,_)=>{if(!_syncing)_service.Cancel();};
        Loaded+=(_,_)=>{_service.Changed+=Refresh;Refresh();};
        Unloaded+=(_,_)=>{_service.Changed-=Refresh;};
    }
    private void Refresh(){_syncing=true;_toggle.IsChecked=_service.Enabled;_syncing=false;_status.Text=_service.Status;}
    public static void ShowCountdown(TaskShutdownService service)
    {
        if(_countdown is not null)return;
        var text=new TextBlock{Text=service.Status,FontSize=20,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,16)};
        var cancel=new Button{Content="取消关机",Padding=new Thickness(18,10,18,10)};AutoPausePanel.StyleButton(cancel);cancel.Click+=(_,_)=>service.Cancel();
        var body=new StackPanel();body.Children.Add(text);body.Children.Add(cancel);var surface=new Border{Child=body,Padding=new Thickness(24),CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(1)};surface.SetResourceReference(BackgroundProperty,"GlassSurface");surface.SetResourceReference(BorderBrushProperty,"GlassLine");
        var window=new Window{Title="Codex 任务已完成",Width=380,SizeToContent=SizeToContent.Height,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=System.Windows.Media.Brushes.Transparent,Topmost=true,WindowStartupLocation=WindowStartupLocation.CenterScreen,Content=surface};
        GlassAppearance.Refresh(window);window.SetResourceReference(Window.ForegroundProperty,"GlassInk");window.FontFamily=new System.Windows.Media.FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");
        _countdown=window;void Update(){text.Text=service.Status;if(!service.Enabled)_countdown?.Close();}service.Changed+=Update;
        window.Closed+=(_,_)=>{service.Changed-=Update;_countdown=null;if(service.Enabled)service.Cancel();};window.Show();
    }
}
