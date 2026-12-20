using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using HorizontalAlignment=System.Windows.HorizontalAlignment;
using Point=System.Windows.Point;
using Button=System.Windows.Controls.Button;

namespace CodexGuardian.App;

public sealed class CallDateRangePicker : Border
{
    private readonly Grid _surface=new();
    private readonly System.Windows.Controls.Primitives.UniformGrid _buttons=new(){Rows=1};
    private readonly Border _indicator=new(){CornerRadius=new CornerRadius(7),IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left};
    private readonly TranslateTransform _shift=new();
    private readonly DispatcherTimer _hold=new(){Interval=TimeSpan.FromMilliseconds(350)};
    private int _selectedIndex;
    private bool _held;
    private Point? _pressed;
    public event EventHandler? SelectionChanged;
    public int SelectedIndex
    {
        get=>_selectedIndex;
        set
        {
            if(value==_selectedIndex)return;
            _selectedIndex=value;
            PositionIndicator(true);SelectionChanged?.Invoke(this,EventArgs.Empty);
        }
    }
    public CallDateRangePicker()
    {
        Padding=new Thickness(3);CornerRadius=new CornerRadius(8);MinHeight=31;
        SetResourceReference(BackgroundProperty,"GlassRaised");SetResourceReference(BorderBrushProperty,"GlassLine");BorderThickness=new Thickness(0);
        _indicator.SetResourceReference(BackgroundProperty,"GlassCard");_indicator.SetResourceReference(BorderBrushProperty,"GlassRim");_indicator.BorderThickness=new Thickness(0);_indicator.RenderTransform=_shift;
        _surface.Children.Add(_indicator);_surface.Children.Add(_buttons);Child=_surface;
        var template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button"><Border Background="Transparent" Padding="4,4"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border></ControlTemplate>
""");
        for(var i=0;i<5;i++)
        {
            var index=i;var button=new Button{Template=template,FontSize=12,Margin=new Thickness(),Padding=new Thickness(),VerticalContentAlignment=VerticalAlignment.Center};button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,"GlassInk");
            button.Click+=(_,_)=>{if(index==_selectedIndex)SelectionChanged?.Invoke(this,EventArgs.Empty);else SelectedIndex=index;};_buttons.Children.Add(button);
        }
        Relocalize();
        _surface.SizeChanged+=(_,_)=>PositionIndicator(false);
        PreviewMouseLeftButtonDown+=(_,e)=>{_pressed=e.GetPosition(_surface);_hold.Start();};
        _hold.Tick+=(_,_)=>{_hold.Stop();if(_pressed is null || Mouse.LeftButton!=MouseButtonState.Pressed)return;_held=true;CaptureMouse();SelectAt(Mouse.GetPosition(_surface).X);};
        PreviewMouseMove+=(_,e)=>{if(_held)SelectAt(e.GetPosition(_surface).X);};
        PreviewMouseLeftButtonUp+=(_,e)=>{_hold.Stop();_pressed=null;if(!_held)return;SelectAt(e.GetPosition(_surface).X);_held=false;ReleaseMouseCapture();e.Handled=true;};
        LostMouseCapture+=(_,e)=>{if(!ReferenceEquals(e.OriginalSource,this))return;_held=false;_hold.Stop();_pressed=null;};
        Unloaded+=(_,_)=>{_hold.Stop();_held=false;_pressed=null;};
        PreviewMouseWheel+=(_,e)=>{SelectedIndex=Math.Clamp(SelectedIndex+(e.Delta<0 ? 1 : -1),0,4);e.Handled=true;};
        PreviewKeyDown+=(_,e)=>{if(e.Key is not (Key.Left or Key.Right))return;SelectedIndex=Math.Clamp(SelectedIndex+(e.Key==Key.Left ? -1 : 1),0,4);e.Handled=true;};
    }
    public void Relocalize()
    {
        var labels=new[]{Localization.Pick("7 天","7 days"),Localization.Pick("30 天","30 days"),Localization.Pick("90 天","90 days"),Localization.Pick("1 年","1 year"),Localization.Pick("全部","All")};
        for(var i=0;i<labels.Length;i++)((Button)_buttons.Children[i]).Content=labels[i];
        ToolTip=Localization.Pick("点击切换；长按后横向滑动选择","Click to switch; hold and slide to select");
    }
    private void SelectAt(double x)
    {if(_surface.ActualWidth>0)SelectedIndex=Math.Clamp((int)(x/_surface.ActualWidth*5),0,4);}
    private void PositionIndicator(bool animate)
    {
        var width=_surface.ActualWidth/5;_indicator.Width=width;
        var target=width*SelectedIndex;var from=_shift.X;_shift.BeginAnimation(TranslateTransform.XProperty,null);
        if(animate && (System.Windows.Application.Current as App)?.Settings.ReduceMotion!=true)
            _shift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(from,target,TimeSpan.FromMilliseconds(160)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        _shift.X=target;
        for(var i=0;i<5;i++){var button=(Button)_buttons.Children[i];button.FontWeight=i==SelectedIndex ? FontWeights.SemiBold : FontWeights.Normal;button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,i==SelectedIndex ? "AccentInk" : "GlassInk");}
    }
}
