using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Button=System.Windows.Controls.Button;
using Brushes=System.Windows.Media.Brushes;
using Color=System.Windows.Media.Color;
using Cursors=System.Windows.Input.Cursors;

namespace CodexGuardian.App;

public sealed class HiddenWidgetHandle : Window
{
    private readonly Border _grip=new(){CornerRadius=new CornerRadius(2),Opacity=.28,IsHitTestVisible=false};
    private readonly Button _restore;
    private bool _reduceMotion;

    public HiddenWidgetHandle(Action restore)
    {
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Background=Brushes.Transparent;ShowInTaskbar=false;ShowActivated=false;Topmost=true;
        UseLayoutRounding=true;SnapsToDevicePixels=true;
        _restore=new Button{Background=new SolidColorBrush(Color.FromArgb(1,128,128,128)),BorderThickness=new Thickness(0),Cursor=Cursors.Hand};
        _restore.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button"><Border Background="{TemplateBinding Background}"/></ControlTemplate>
""");
        _restore.Click+=(_,_)=>restore();
        var surface=new Grid();surface.Children.Add(_restore);surface.Children.Add(_grip);Content=surface;
        MouseEnter+=(_,_)=>Emphasize(true);MouseLeave+=(_,_)=>Emphasize(false);
        _restore.GotKeyboardFocus+=(_,_)=>Emphasize(true);_restore.LostKeyboardFocus+=(_,_)=>Emphasize(false);
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)_grip.BeginAnimation(OpacityProperty,null);};
    }

    public void ShowFrom(MiniQuotaWindow anchor,bool reduceMotion)
    {
        _reduceMotion=reduceMotion;
        RefreshAppearance(anchor);_grip.BeginAnimation(OpacityProperty,null);_grip.Opacity=.28;
        var vertical=anchor.Dock.Edge is DockEdge.Left or DockEdge.Right;
        Width=vertical ? 14 : 52;Height=vertical ? 52 : 14;
        _grip.Width=vertical ? 3 : 30;_grip.Height=vertical ? 30 : 3;
        _grip.HorizontalAlignment=anchor.Dock.Edge switch {DockEdge.Left=>System.Windows.HorizontalAlignment.Left,DockEdge.Right=>System.Windows.HorizontalAlignment.Right,_=>System.Windows.HorizontalAlignment.Center};
        _grip.VerticalAlignment=anchor.Dock.Edge switch {DockEdge.Top=>VerticalAlignment.Top,DockEdge.Bottom=>VerticalAlignment.Bottom,_=>VerticalAlignment.Center};
        void Position()
        {
            var area=MiniQuotaWindow.WorkAreaFor(anchor);
            Left=anchor.Dock.Edge switch {DockEdge.Left=>area.Left,DockEdge.Right=>area.Right-Width,_=>Math.Clamp(anchor.Left+anchor.ActualWidth/2-Width/2,area.Left,area.Right-Width)};
            Top=anchor.Dock.Edge switch {DockEdge.Top=>area.Top,DockEdge.Bottom=>area.Bottom-Height,_=>Math.Clamp(anchor.Top+anchor.ActualHeight/2-Height/2,area.Top,area.Bottom-Height)};
        }
        Position();if(!IsVisible)Show();Position();
    }

    public void RefreshAppearance(MiniQuotaWindow anchor)
    {
        Title=Localization.Pick("打开 Codex 浮窗","Show Codex widget");
        _restore.ToolTip=Title;System.Windows.Automation.AutomationProperties.SetName(_restore,Title);
        _grip.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding(nameof(Foreground)){Source=anchor});
    }

    private void Emphasize(bool active)
    {
        var value=active ? .85 : .28;
        if(_reduceMotion){_grip.BeginAnimation(OpacityProperty,null);_grip.Opacity=value;}
        else _grip.BeginAnimation(OpacityProperty,new DoubleAnimation(value,TimeSpan.FromMilliseconds(120)));
    }
}
