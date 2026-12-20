using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using CodexGuardian.Core;
using Button=System.Windows.Controls.Button;
using Cursor=System.Windows.Input.Cursor;
using Thumb=System.Windows.Controls.Primitives.Thumb;
using Point=System.Windows.Point;
using Color=System.Windows.Media.Color;
using Brush=System.Windows.Media.Brush;
using Brushes=System.Windows.Media.Brushes;
using ColorConverter=System.Windows.Media.ColorConverter;
using HorizontalAlignment=System.Windows.HorizontalAlignment;

namespace CodexGuardian.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design","CA1001:Types that own disposable fields should be disposable",Justification="The WPF Closed event disposes the per-window sound player.")]
public sealed class ResetLeverWindow : Window
{
    private ResetLeverState _state=ResetLeverState.Ready;
    private readonly Func<Task<string?>> _consume;
    private readonly ResetLeverCountdown _countdown=new();
    private readonly System.Windows.Threading.DispatcherTimer _countdownTimer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    private int _lastSecond=-1;
    private readonly System.Windows.Threading.DispatcherTimer _dismissTimer=new(){Interval=TimeSpan.FromMilliseconds(1600)};
    private readonly System.Media.SoundPlayer _sound=new();
    private readonly TranslateTransform _travel=new();
    private readonly ResetReadout _display=new();
    private const double LeverScale=192d/68;
    private readonly Thumb _handle;
    private readonly Button _close;
    private double _position;
    private static readonly Color Amber=Color.FromRgb(255,188,95);
    private static readonly Color Green=Color.FromRgb(132,237,184);
    private static readonly Color Red=Color.FromRgb(255,126,109);
    private static bool Reduced=>System.Windows.Application.Current is App app && app.Settings.ReduceMotion;

    public ResetLeverWindow(QuotaResetCredit credit,Func<Task<string?>> consume)
    {
        _consume=consume;Title=Localization.Pick("使用重置卡","Use reset credit");
        WindowStyle=WindowStyle.None;AllowsTransparency=true;Background=Brushes.Transparent;ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;Topmost=true;WindowStartupLocation=WindowStartupLocation.Manual;
        Width=440;Height=530;
        FontFamily=new System.Windows.Media.FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");
        var root=new Grid();
        var device=new Canvas{Width=440,Height=530,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};root.Children.Add(device);
        Border Part(double x,double y,double width,double height,Brush surface,double radius=3)
        {
            var part=new Border{Width=width,Height=height,Background=surface,CornerRadius=new CornerRadius(radius)};
            Canvas.SetLeft(part,x);Canvas.SetTop(part,y);device.Children.Add(part);return part;
        }
        // Preserve the photographed silver head and dark pedestal; the grip stays a solid piece.
        Part(84,226,238,258,Brush("#101215"),3).Effect=new DropShadowEffect{BlurRadius=24,ShadowDepth=12,Opacity=.45};
        Part(80,218,232,260,new LinearGradientBrush(new GradientStopCollection{new(Color.FromRgb(70,73,76),0),new(Color.FromRgb(44,46,49),.14),new(Color.FromRgb(53,55,58),.86),new(Color.FromRgb(28,30,33),1)},new Point(0,0),new Point(1,0)),2);
        Part(80,218,2,260,Brush("#777B80"),0);
        Part(58,479,280,24,Brush("#15181B"),2);
        Part(58,474,280,13,new LinearGradientBrush(Color.FromRgb(79,83,88),Color.FromRgb(32,35,39),90),2);
        Part(64,46,282,190,Brush("#101316"),4);
        var side=new System.Windows.Shapes.Path{Data=Geometry.Parse("M338,34 L351,47 L351,235 L338,224 Z"),Fill=new LinearGradientBrush(Color.FromRgb(160,164,166),Color.FromRgb(49,54,58),0)};device.Children.Add(side);
        Part(312,236,10,238,new LinearGradientBrush(Color.FromRgb(24,27,31),Color.FromRgb(8,11,14),0),0);
        Part(58,34,280,190,Metal(),3).Effect=new DropShadowEffect{BlurRadius=7,ShadowDepth=5,Opacity=.3};
        Part(60,36,276,1,Brush("#F9FAFA"),0);Part(60,37,1,183,Brush("#F7F7F5"),0);
        Part(61,220,274,3,Brush("#959A9E"),0);
        var screen=Part(113,71,170,114,Brush("#141918"),5);screen.BorderBrush=Brush("#858C8E");screen.BorderThickness=new Thickness(2);
        screen.Child=_display;
        Part(117,75,162,1,Brush("#52605C"),0);
        _handle=new Thumb{Width=280,Height=44,RenderTransform=_travel,Focusable=true,Cursor=LeverCursors.Grab};
        AutomationProperties.SetName(_handle,Localization.Pick("重置拉杆：拉到底开始十秒倒计时，上拉或点击取消可取消","Reset lever: fully down starts a ten-second countdown; pull up or cancel to stop"));
        var factory=new FrameworkElementFactory(typeof(Grid));
        var grip=new FrameworkElementFactory(typeof(Border));grip.SetValue(FrameworkElement.HeightProperty,44d);grip.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Bottom);grip.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));
        grip.SetValue(Border.BackgroundProperty,new LinearGradientBrush(new GradientStopCollection{new(Color.FromRgb(109,118,122),0),new(Color.FromRgb(246,247,244),.13),new(Color.FromRgb(219,224,223),.28),new(Color.FromRgb(163,171,175),.56),new(Color.FromRgb(104,115,121),.84),new(Color.FromRgb(43,52,58),1)},new Point(0,0),new Point(0,1)));
        grip.SetValue(Border.EffectProperty,new DropShadowEffect{BlurRadius=12,ShadowDepth=9,Opacity=.65});
        var glint=new FrameworkElementFactory(typeof(Border));glint.SetValue(FrameworkElement.HeightProperty,1d);glint.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Top);glint.SetValue(FrameworkElement.MarginProperty,new Thickness(12,5,12,0));glint.SetValue(Border.BackgroundProperty,Brush("#CFFFFFFF"));grip.AppendChild(glint);factory.AppendChild(grip);
        _handle.Template=new ControlTemplate(typeof(Thumb)){VisualTree=factory};Canvas.SetLeft(_handle,58);Canvas.SetTop(_handle,238);device.Children.Add(_handle);
        var closeVisual=new FrameworkElementFactory(typeof(Border));closeVisual.SetValue(Border.BackgroundProperty,Brush("#F0F0ED"));closeVisual.SetValue(Border.CornerRadiusProperty,new CornerRadius(22));var presenter=new FrameworkElementFactory(typeof(ContentPresenter));presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);closeVisual.AppendChild(presenter);
        _close=new Button{Foreground=Brush("#252A2E"),FontSize=14,Width=44,Height=44,Cursor=System.Windows.Input.Cursors.Hand,Template=new ControlTemplate(typeof(Button)){VisualTree=closeVisual}};
        FluentIcons.Set(_close,"close",Localization.Pick("取消","Cancel"));_close.Width=_close.Height=44;_close.Padding=new Thickness(0);_close.HorizontalContentAlignment=HorizontalAlignment.Center;_close.VerticalContentAlignment=VerticalAlignment.Center;
        _close.FocusVisualStyle=FluentIcons.ActionFocusStyle;
        _close.Click+=(_,_)=>CancelOrClose();Canvas.SetLeft(_close,364);Canvas.SetTop(_close,459);device.Children.Add(_close);
        _handle.ToolTip=credit.ExpiresAt is {} expiry ? Localization.Pick($"卡片有效期至 {expiry.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm}",$"Credit expires {expiry.ToOffset(BeijingUsage.Offset):yyyy-MM-dd HH:mm}") : null;
        Content=root;SetScreen("--","",Color.FromRgb(83,94,86));
        _handle.DragStarted+=(_,_)=>_handle.Cursor=LeverCursors.Grabbing;
        _handle.DragDelta+=(_,e)=>MoveLever(Math.Clamp(_position+e.VerticalChange/LeverScale,0,68));
        _handle.DragCompleted+=(_,_)=>{_handle.Cursor=LeverCursors.Grab;if(_state==ResetLeverState.Ready && _position<68)MoveLever(0);};
        _handle.KeyDown+=(_,e)=>{if(e.Key==Key.Down){MoveLever(Math.Min(68,_position+17));e.Handled=true;}else if(e.Key==Key.Up){MoveLever(Math.Max(0,_position-17));e.Handled=true;}};
        _countdownTimer.Tick+=(_,_)=>CountdownTick();
        _dismissTimer.Tick+=(_,_)=>{_dismissTimer.Stop();Close();};
        Loaded+=(_,_)=>{var work=MiniQuotaWindow.WorkAreaFor(Owner??this);Left=work.Left+(work.Width-Width)/2;Top=work.Top+(work.Height-Height)/2;_handle.Focus();};
        Closed+=(_,_)=>{_countdownTimer.Stop();_countdown.PullUp();_dismissTimer.Stop();_display.StopReveal();_sound.Stop();_sound.Dispose();};
        Closing+=(_,e)=>{if(_state==ResetLeverState.Submitting)e.Cancel=true;};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){CancelOrClose();e.Handled=true;}};

    }
    private static SolidColorBrush Brush(string color)=>new((Color)ColorConverter.ConvertFromString(color));
    private static LinearGradientBrush Metal()=>new(new GradientStopCollection{new(Color.FromRgb(249,249,245),0),new(Color.FromRgb(217,219,218),.12),new(Color.FromRgb(239,240,237),.46),new(Color.FromRgb(188,192,192),.84),new(Color.FromRgb(228,230,227),1)},new Point(0,0),new Point(1,1));
    private void SetScreen(string number,string status,Color color)
    {
        AutomationProperties.SetHelpText(_display,status);
        var result=_state is ResetLeverState.Completed or ResetLeverState.Failed || number=="NO";
        _display.Set(number,color,result,!Reduced,result ? ()=>PlayFeedback(number=="OK" ? "reset-success.wav" : "reset-negative.wav") : null);
    }
    private void PlayFeedback(string name)
    {
        _sound.Stop();_sound.SoundLocation=Path.Combine(AppContext.BaseDirectory,"Assets",name);_sound.Load();_sound.Play();
    }
    private void CancelOrClose()
    {
        if(_state==ResetLeverState.Submitting || _dismissTimer.IsEnabled)return;
        if(_state is ResetLeverState.Completed or ResetLeverState.Failed){Close();return;}
        _countdownTimer.Stop();_countdown.PullUp();
        _state=ResetLeverState.Failed;_handle.IsEnabled=false;_close.IsEnabled=false;
        SetScreen("NO",Localization.Pick("已取消","CANCELLED"),Red);_dismissTimer.Start();
    }
    private void MoveLever(double value)
    {
        if(_state is not (ResetLeverState.Ready or ResetLeverState.Counting))return;
        _position=value;_travel.Y=value*LeverScale;
        if(_state==ResetLeverState.Counting && value<68)
        {
            _countdownTimer.Stop();_countdown.PullUp();_state=ResetLeverState.Ready;
            SetScreen("NO",Localization.Pick("已取消","CANCELLED"),Red);return;
        }
        if(_state==ResetLeverState.Ready && value>=68)
        {
            _countdown.PullDown(DateTimeOffset.UtcNow);_state=ResetLeverState.Counting;_lastSecond=-1;
            CountdownTick();_countdownTimer.Start();
        }
    }
    private void CountdownTick()
    {
        if(_state!=ResetLeverState.Counting)return;
        var seconds=_countdown.SecondsRemaining(DateTimeOffset.UtcNow);
        if(seconds!=_lastSecond)
        {
            _lastSecond=seconds;SetScreen(seconds.ToString("00",System.Globalization.CultureInfo.InvariantCulture),Localization.Pick("上拉取消","UP TO CANCEL"),Amber);
        }
        if(seconds==0)_=SubmitAsync();
    }
    private async Task SubmitAsync()
    {
        if(_state!=ResetLeverState.Counting || !_countdown.TryBeginSubmission(DateTimeOffset.UtcNow))return;
        _countdownTimer.Stop();
        _state=ResetLeverState.Submitting;_handle.IsEnabled=false;_close.IsEnabled=false;
        SetScreen("--",Localization.Pick("重置中","RESETTING"),Amber);
        string? outcome;
        try{outcome=await _consume();}
        catch(Exception error) when(error is IOException or System.Text.Json.JsonException){outcome=null;}
        var success=outcome is "reset" or "alreadyRedeemed";_state=success ? ResetLeverState.Completed : ResetLeverState.Failed;_close.IsEnabled=true;
        var message=outcome switch
        {
            "reset"=>Localization.Pick("重置成功","RESET COMPLETE"),
            "alreadyRedeemed"=>Localization.Pick("重置已完成","ALREADY RESET"),
            "nothingToReset"=>Localization.Pick("无需重置","NO RESET NEEDED"),
            "noCredit"=>Localization.Pick("卡片不可用","NO CREDIT"),
            "accountChanged"=>Localization.Pick("账户已切换","ACCOUNT CHANGED"),
            _=>Localization.Pick("结果未确认","UNCONFIRMED")
        };
        SetScreen(success ? "OK" : "NO",message,success ? Green : Red);
        FluentIcons.Set(_close,"close",Localization.Pick("关闭","Close"));_close.Width=_close.Height=44;_close.Padding=new Thickness(0);_close.HorizontalContentAlignment=HorizontalAlignment.Center;_close.VerticalContentAlignment=VerticalAlignment.Center;
        _close.FocusVisualStyle=FluentIcons.ActionFocusStyle;
    }

}

internal sealed class ResetReadout : FrameworkElement
{
    private string _value="--";
    private Color _color=Colors.Gray;
    private bool _result;
    private static readonly DependencyProperty SpreadProperty=DependencyProperty.Register("Spread",typeof(double),typeof(ResetReadout),new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Dictionary<char,string[]> Glyphs=new()
    {
        ['0']=["01110","10001","10011","10101","11001","10001","01110"],['1']=["00100","01100","00100","00100","00100","00100","01110"],
        ['2']=["01110","10001","00001","00010","00100","01000","11111"],['3']=["11110","00001","00001","01110","00001","00001","11110"],
        ['4']=["00010","00110","01010","10010","11111","00010","00010"],['5']=["11111","10000","10000","11110","00001","00001","11110"],
        ['6']=["01110","10000","10000","11110","10001","10001","01110"],['7']=["11111","00001","00010","00100","00100","00100","00100"],
        ['8']=["01110","10001","10001","01110","10001","10001","01110"],['9']=["01110","10001","10001","01111","00001","00001","01110"],
        ['N']=["10001","11001","11001","10101","10011","10011","10001"],['O']=["01110","10001","10001","10001","10001","10001","01110"],
        ['K']=["10001","10010","10100","11000","10100","10010","10001"],['-']=["00000","00000","00000","11111","00000","00000","00000"]
    };
    public void Set(string value,Color color,bool result,bool animate,Action? revealed=null)
    {
        _value=value;_color=color;_result=result;AutomationProperties.SetName(this,value);
        BeginAnimation(SpreadProperty,null);SetValue(SpreadProperty,result ? 1d : 0d);
        if(result && animate)
        {
            var reveal=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(460));
            reveal.Completed+=(_,_)=>revealed?.Invoke();BeginAnimation(SpreadProperty,reveal);
        }
        else revealed?.Invoke();
        InvalidateVisual();
    }
    public void StopReveal()=>BeginAnimation(SpreadProperty,null);
    protected override AutomationPeer OnCreateAutomationPeer()=>new FrameworkElementAutomationPeer(this);
    protected override void OnRender(DrawingContext dc)
    {
        const int columns=25,rows=15;
        var cell=Math.Min(ActualWidth/columns,ActualHeight/rows);if(cell<=0)return;
        var left=(ActualWidth-columns*cell)/2;var top=(ActualHeight-rows*cell)/2;
        var spread=(double)GetValue(SpreadProperty);var radius=Math.Sqrt(12*12+7*7)*spread;
        var dark=new SolidColorBrush(Color.FromRgb(22,30,25));
        var field=new SolidColorBrush(Color.FromRgb((byte)(_color.R*.48),(byte)(_color.G*.48),(byte)(_color.B*.48)));
        var ink=new SolidColorBrush(_result ? Color.FromRgb((byte)(180+_color.R*.29),(byte)(180+_color.G*.29),(byte)(180+_color.B*.29)) : _color);
        for(var y=0;y<rows;y++)for(var x=0;x<columns;x++)
        {
            var lit=_result && Math.Sqrt((x-12)*(x-12)+(y-7)*(y-7))<=radius;
            var gx=x-7;var gy=y-4;var digit=gx/6;var column=gx%6;
            var glyph=(!_result || spread>=.99) && gy>=0 && gy<7 && gx>=0 && digit<_value.Length && column<5 && Glyphs[_value[digit]][gy][column]=='1';
            dc.DrawRectangle(glyph ? ink : lit ? field : dark,null,new Rect(left+x*cell+.7,top+y*cell+.7,Math.Max(0,cell-1.4),Math.Max(0,cell-1.4)));
        }
    }
}

internal static class LeverCursors
{
    public static Cursor Grab {get;}=Create(false);
    public static Cursor Grabbing {get;}=Create(true);
    private static Cursor Create(bool closed)
    {
        var geometry=Geometry.Parse(closed ? "M8,13 C8,10 11,10 11,13 L11,10 C11,7 14,7 14,10 L14,9 C14,6 17,6 17,9 L17,10 C17,7 20,7 20,10 L20,12 C20,9 23,10 23,13 L23,20 C23,25 19,28 15,28 C11,28 8,26 6,22 L3,17 C1,14 4,12 6,15 L8,18 Z" : "M10,18 L10,6 C10,3 13,3 13,6 L13,13 L13,3 C13,0 16,0 16,3 L16,13 L16,4 C16,1 19,1 19,4 L19,14 L19,7 C19,4 22,4 22,7 L22,20 C22,25 19,28 15,28 C11,28 8,26 6,23 L2,18 C0,15 3,13 5,16 Z");
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen())dc.DrawGeometry(Brushes.White,new System.Windows.Media.Pen(Brush("#28352D"),1.1){LineJoin=PenLineJoin.Round},geometry);
        var bitmap=new RenderTargetBitmap(32,32,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var pixels=new byte[4096];bitmap.CopyPixels(pixels,128,0);
        using var data=new MemoryStream();using(var writer=new BinaryWriter(data,System.Text.Encoding.UTF8,true))
        {
            writer.Write((ushort)0);writer.Write((ushort)2);writer.Write((ushort)1);writer.Write((byte)32);writer.Write((byte)32);writer.Write((byte)0);writer.Write((byte)0);writer.Write((ushort)14);writer.Write((ushort)13);writer.Write(4264);writer.Write(22);
            writer.Write(40);writer.Write(32);writer.Write(64);writer.Write((ushort)1);writer.Write((ushort)32);writer.Write(0);writer.Write(4096);writer.Write(0);writer.Write(0);writer.Write(0);writer.Write(0);
            for(var row=31;row>=0;row--)writer.Write(pixels,row*128,128);writer.Write(new byte[128]);
        }
        data.Position=0;return new Cursor(data);
    }
    private static SolidColorBrush Brush(string value)=>new((Color)ColorConverter.ConvertFromString(value));
}
