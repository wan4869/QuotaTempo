using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CodexGuardian.Core;
using Button=System.Windows.Controls.Button;
using Thumb=System.Windows.Controls.Primitives.Thumb;
using Brushes=System.Windows.Media.Brushes;
using Cursors=System.Windows.Input.Cursors;
using Color=System.Windows.Media.Color;

namespace CodexGuardian.App;

public sealed class AutoPauseArmWindow : Window
{
    private readonly Button _confirm=new();
    private readonly Border _slide;
    private readonly Grid _track=new(){Height=44};
    private readonly Border _fill=new(){HorizontalAlignment=System.Windows.HorizontalAlignment.Left,CornerRadius=new CornerRadius(22)};
    private readonly TextBlock _instruction=new(){FontSize=13,HorizontalAlignment=System.Windows.HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    private readonly Thumb _handle;
    private readonly TranslateTransform _shift=new();
    private bool _reviewed;
    private bool _dragging;
    private double _position;
    private double Maximum=>Math.Max(0,_track.ActualWidth-44);
    public bool Confirmed {get;private set;}
    public AutoPauseArmWindow(AutoPauseRules rules)
    {
        Title=Localization.Pick("开启自动监测","Enable automatic monitoring");Width=440;SizeToContent=SizeToContent.Height;
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;Topmost=true;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        GlassAppearance.Refresh(this);
        var body=new StackPanel{Margin=new Thickness(24)};
        var surface=new Border{Child=body,CornerRadius=new CornerRadius(18),BorderThickness=new Thickness(1)};
        surface.SetResourceReference(Border.BackgroundProperty,"GlassSurface");surface.SetResourceReference(Border.BorderBrushProperty,"GlassLine");
        SetResourceReference(ForegroundProperty,"GlassInk");Content=surface;
        body.Children.Add(new TextBlock{Text=Title,FontSize=22,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,14)});
        var lines=new List<string>();
        if(rules.CountdownMinutes is {} duration && rules.ScheduledAt is not null)
            lines.Add(Localization.Pick($"倒计时：{duration/60:00} 小时 {duration%60:00} 分钟（松手后开始）",$"Countdown: {duration/60:00}h {duration%60:00}m (starts after release)"));
        else if(rules.ScheduledAt is {} at)lines.Add(Localization.Pick($"定时：{at.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm}",$"Scheduled: {at.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm}"));
        if(rules.RemainingPercent is {} percent)lines.Add(Localization.Pick($"周额度剩余 ≤ {percent}%",$"Weekly quota remaining ≤ {percent}%"));
        if(rules.OnRefill)lines.Add(Localization.Pick("非本人用卡回满（包含自然重置）","Unattributed refill, including scheduled resets"));
        body.Children.Add(new TextBlock{Text=string.Join("\n",lines),TextWrapping=TextWrapping.Wrap,FontSize=14,LineHeight=24});
        body.Children.Add(new TextBlock{Text=Localization.Pick("满足任一条件，将暂停本机 Codex 任务及活动目标；ChatGPT 对话不受影响。","Any matching rule pauses local Codex tasks and active goals. ChatGPT conversations are excluded."),TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,12,0,16)});
        _confirm.Content=Localization.Pick("确认这些规则","Confirm these rules");_confirm.Padding=new Thickness(14,10,14,10);

        StyleAction(_confirm,true);body.Children.Add(_confirm);
        _slide=new Border{Child=_track,Padding=new Thickness(4),CornerRadius=new CornerRadius(26),Visibility=Visibility.Collapsed};
        _slide.SetResourceReference(Border.BackgroundProperty,"GlassRaised");_fill.SetResourceReference(Border.BackgroundProperty,"GlassCard");
        _track.Children.Add(_fill);_track.Children.Add(_instruction);
        _handle=new Thumb{Width=44,Height=44,HorizontalAlignment=System.Windows.HorizontalAlignment.Left,RenderTransform=_shift,Cursor=Cursors.Hand,Focusable=false};
        var face=new FrameworkElementFactory(typeof(Border));face.SetValue(Border.CornerRadiusProperty,new CornerRadius(22));face.SetValue(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(38,114,96)));
        var arrow=new FrameworkElementFactory(typeof(System.Windows.Shapes.Path));arrow.SetValue(System.Windows.Shapes.Path.DataProperty,Geometry.Parse("M 14 22 L 30 22 M 24 16 L 30 22 L 24 28"));arrow.SetValue(System.Windows.Shapes.Shape.StrokeProperty,Brushes.White);arrow.SetValue(System.Windows.Shapes.Shape.StrokeThicknessProperty,2d);face.AppendChild(arrow);
        _handle.Template=new ControlTemplate(typeof(Thumb)){VisualTree=face};_track.Children.Add(_handle);body.Children.Add(_slide);
        System.Windows.Automation.AutomationProperties.SetName(_handle,Localization.Pick("向右拖到底并松开，开启自动监测","Drag fully right and release to enable monitoring"));
        _confirm.Click+=(_,_)=>{_reviewed=true;_confirm.Visibility=Visibility.Collapsed;_slide.Visibility=Visibility.Visible;ResetDrag();};
        _handle.DragStarted+=(_,_)=>{_shift.BeginAnimation(TranslateTransform.XProperty,null);_dragging=_reviewed;};
        _handle.DragDelta+=(_,e)=>{if(_dragging)SetPosition(_position+e.HorizontalChange);};
        _handle.DragCompleted+=(_,e)=>CompleteDrag(e.Canceled,Mouse.LeftButton==MouseButtonState.Released);
        Deactivated+=(_,_)=>{if(_dragging)_handle.CancelDrag();};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){Close();e.Handled=true;}};
        var cancel=new Button{Content=Localization.Pick("取消","Cancel"),Padding=new Thickness(14,8,14,8),Margin=new Thickness(0,12,0,0)};
        StyleAction(cancel,false);cancel.Click+=(_,_)=>Close();body.Children.Add(cancel);
    }
    private static void StyleAction(Button button,bool primary)
    {
        button.FontSize=14;button.Cursor=Cursors.Hand;
        button.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button"><Border x:Name="Face" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="10" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Face" Property="Opacity" Value="0.85"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="Face" Property="Opacity" Value="0.65"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#268F78"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");
        if(primary){button.Background=new SolidColorBrush(Color.FromRgb(38,114,96));button.Foreground=Brushes.White;button.BorderBrush=Brushes.Transparent;}
        else{button.SetResourceReference(Button.BackgroundProperty,"GlassCard");button.SetResourceReference(Button.BorderBrushProperty,"GlassLine");button.SetResourceReference(Button.ForegroundProperty,"GlassInk");}
    }
    private void SetPosition(double position)
    {
        _position=Math.Clamp(position,0,Maximum);_shift.X=_position;_fill.Width=_position+44;
        _instruction.Text=_position>=Maximum && Maximum>1 ? Localization.Pick("松开鼠标，开启监测","Release to enable monitoring") : Localization.Pick("向右拖动，开启监测","Slide right to enable monitoring");
    }
    private void ResetDrag(){_dragging=false;SetPosition(0);}
    private void CompleteDrag(bool canceled,bool released)
    {
        if(_reviewed && _dragging && !canceled && released && Maximum>1 && _position>=Maximum)
        {Confirmed=true;Close();return;}
        ResetDrag();
    }
}
