using System.Windows;
using Point=System.Windows.Point;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CodexGuardian.App;

public static class WindowTransition
{
    private static readonly Dictionary<Window,Action> Running=[];
    public static void Cancel(Window window)
    {if(Running.TryGetValue(window,out var finish))finish();}
    public static Task AnimateAsync(Window window,bool appearing,bool reduceMotion)
    {
        Cancel(window);
        if(window.Content is not FrameworkElement content)return Task.CompletedTask;
        window.BeginAnimation(UIElement.OpacityProperty,null);
        var scale=new ScaleTransform(1,1);content.RenderTransform=scale;content.RenderTransformOrigin=WindowDocking.EdgeOrigin(window is MiniQuotaWindow mini ? mini.Dock : window is TrayPanelWindow panel ? panel.AnchorDock : new(DockEdge.Right,0));
        if(reduceMotion){window.Opacity=1;return Task.CompletedTask;}
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var duration=TimeSpan.FromMilliseconds(appearing ? 160 : 100);
        var ease=new CubicEase {EasingMode=EasingMode.EaseOut};
        var opacity=new DoubleAnimation(appearing ? 0 : 1,appearing ? 1 : 0,duration){EasingFunction=ease};
        var grow=new DoubleAnimation(appearing ? .99 : 1,appearing ? 1 : .99,duration){EasingFunction=ease};
        DependencyPropertyChangedEventHandler? visibility=null;
        void Finish()
        {
            if(!completion.TrySetResult())return;
            Running.Remove(window);
            window.IsVisibleChanged-=visibility;
            window.BeginAnimation(UIElement.OpacityProperty,null);window.Opacity=appearing ? 1 : 0;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
            content.RenderTransform=Transform.Identity;
        }
        Running[window]=Finish;
        visibility=(_,_)=>{if(!window.IsVisible)Finish();};
        window.IsVisibleChanged+=visibility;
        opacity.Completed+=(_,_)=>Finish();
        window.BeginAnimation(UIElement.OpacityProperty,opacity);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,grow);scale.BeginAnimation(ScaleTransform.ScaleYProperty,grow);
        return completion.Task;
    }
}
