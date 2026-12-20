using System.Windows;
using System.Windows.Media;
using Brush=System.Windows.Media.Brush;
using Color=System.Windows.Media.Color;
using Point=System.Windows.Point;
namespace CodexGuardian.App;
public sealed class ThermalTotal : FrameworkElement
{
    private static readonly Dictionary<char,string[]> Digits=new()
    {
        ['0']=["01110","10001","10011","10101","11001","10001","01110"],['1']=["00100","01100","00100","00100","00100","00100","01110"],
        ['2']=["01110","10001","00001","00010","00100","01000","11111"],['3']=["11110","00001","00001","01110","00001","00001","11110"],
        ['4']=["00010","00110","01010","10010","11111","00010","00010"],['5']=["11111","10000","10000","11110","00001","00001","11110"],
        ['6']=["01110","10000","10000","11110","10001","10001","01110"],['7']=["11111","00001","00010","00100","01000","01000","01000"],
        ['8']=["01110","10001","10001","01110","10001","10001","01110"],['9']=["01110","10001","10001","01111","00001","00001","01110"],
        [',']=["00000","00000","00000","00000","00000","00100","01000"],['—']=["00000","00000","00000","11111","00000","00000","00000"]
    };
    private string _text="—";
    public string Text {get=>_text;set{_text=value;System.Windows.Automation.AutomationProperties.SetName(this,value+" Token");InvalidateVisual();}}
    public Brush Ink {get;set;}=new SolidColorBrush(Color.FromRgb(18,20,20));
    public ThermalTotal(){Height=34;MinWidth=120;}
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);var pitch=Math.Min(4.4,ActualWidth/Math.Max(6,_text.Length*6));var top=Math.Max(0,ActualHeight-7*pitch-3);
        for(var index=0;index<_text.Length;index++)if(Digits.TryGetValue(_text[index],out var glyph))
            for(var row=0;row<7;row++)for(var col=0;col<5;col++)if(glyph[row][col]=='1')
                drawingContext.DrawEllipse(Ink,null,new Point((index*6+col+.5)*pitch,top+(row+.5)*pitch),pitch*.4,pitch*.4);
    }
}
