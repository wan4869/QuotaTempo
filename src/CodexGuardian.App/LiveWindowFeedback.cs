using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Brush=System.Windows.Media.Brush;
using Color=System.Windows.Media.Color;
using Brushes=System.Windows.Media.Brushes;
using HorizontalAlignment=System.Windows.HorizontalAlignment;

namespace CodexGuardian.App;

public static class LiveWindowFeedback
{
    public static void Roll(TextBlock number,double from,double to,Func<double,string> format,string finalText,bool reduceMotion)
    {
        if(number.Tag is DispatcherTimer previous)previous.Stop();
        if(reduceMotion){number.Text=finalText;number.RenderTransform=Transform.Identity;number.Tag=null;return;}
        var watch=System.Diagnostics.Stopwatch.StartNew();
        var scale=new ScaleTransform(1,1);number.RenderTransform=scale;number.RenderTransformOrigin=new(.5,.5);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
        number.Tag=timer;
        timer.Tick+=(_,_)=>
        {
            var progress=Math.Min(1,watch.Elapsed.TotalMilliseconds/900);
            var eased=1-Math.Pow(1-progress,3);
            number.Text=progress>=1 ? finalText : format(from+(to-from)*eased);
            scale.ScaleY=.78+.22*Math.Abs(2*progress-1);
            if(progress<1)return;
            timer.Stop();number.Tag=null;number.RenderTransform=Transform.Identity;
        };
        timer.Start();
    }

    public static void Drop(TextBlock number,TextBlock badge,int previous,int remaining,bool reduceMotion,string label,bool animateNumber=true)
    {
        var drop=previous-remaining;
        badge.BeginAnimation(UIElement.OpacityProperty,null);badge.Text=$"↓{drop}%";badge.Foreground=Brushes.DarkOrange;badge.Background=Brushes.Transparent;badge.Padding=new Thickness(0);badge.Opacity=1;badge.Tag=DateTimeOffset.UtcNow.AddSeconds(6);
        badge.ToolTip=$"{label}: {previous}% → {remaining}%\n"+Localization.Pick($"下降 {drop} 个百分点",$"Down {drop} percentage points");
        if(!reduceMotion && animateNumber)
        {
            var translation=new TranslateTransform();number.RenderTransform=translation;
            translation.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(-5,0,TimeSpan.FromMilliseconds(400)){EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}});
            number.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.3,1,TimeSpan.FromMilliseconds(700)));
        }
        badge.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(reduceMotion ? 1 : 400)){BeginTime=TimeSpan.FromSeconds(6),FillBehavior=FillBehavior.HoldEnd});
    }
    public static void DropCredits(TextBlock badge,decimal previous,decimal remaining,bool reduceMotion)
    {
        badge.BeginAnimation(UIElement.OpacityProperty,null);badge.Text=Localization.Pick($"↓{previous-remaining:0.##} 积分",$"↓{previous-remaining:0.##} credits");
        badge.Foreground=Brushes.DarkOrange;badge.Background=Brushes.Transparent;badge.Padding=new Thickness(0);badge.Opacity=1;badge.Tag=DateTimeOffset.UtcNow.AddSeconds(6);
        badge.ToolTip=Localization.Pick($"积分余额 {previous:0.##} → {remaining:0.##}",$"Credit balance {previous:0.##} → {remaining:0.##}");
        badge.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(reduceMotion ? 1 : 400)){BeginTime=TimeSpan.FromSeconds(6),FillBehavior=FillBehavior.HoldEnd});
    }
    public static void ClearDrop(TextBlock badge)
    {badge.BeginAnimation(UIElement.OpacityProperty,null);badge.Text="";badge.ToolTip=null;badge.Tag=null;badge.Opacity=0;}
    public static void ExpireDrop(TextBlock badge,DateTimeOffset now)
    {if(badge.Tag is DateTimeOffset expires && now>=expires)ClearDrop(badge);}
}

