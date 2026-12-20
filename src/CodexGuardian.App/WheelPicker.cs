using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Cursors=System.Windows.Input.Cursors;

namespace CodexGuardian.App;

public sealed class WheelPicker : Border
{
    private readonly TextBlock[] _rows=new TextBlock[3];
    private IReadOnlyList<string> _items=[];
    private int _index;
    private int _wheelDelta;
    private double? _pressedY;
    private int _pressedIndex;
    private bool _moved;
    public event Action? SelectionChanged;
    public int SelectedIndex
    {
        get=>_index;
        set
        {
            var next=Math.Clamp(value,0,Math.Max(0,_items.Count-1));if(next==_index)return;
            _index=next;Draw();SelectionChanged?.Invoke();
        }
    }
    public WheelPicker(string name,double selectedFontSize=27)
    {
        Focusable=true;Cursor=Cursors.Hand;Height=104;UseLayoutRounding=true;SnapsToDevicePixels=true;ClipToBounds=true;CornerRadius=new CornerRadius(12);Background=System.Windows.Media.Brushes.Transparent;
        System.Windows.Automation.AutomationProperties.SetName(this,name);
        var grid=new Grid();var highlight=new Border{Height=44,CornerRadius=new CornerRadius(10),VerticalAlignment=VerticalAlignment.Center};
        highlight.SetResourceReference(BackgroundProperty,"GlassRaised");grid.Children.Add(highlight);
        var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        for(var i=0;i<3;i++)
        {
            var text=new TextBlock{FontSize=i==1 ? selectedFontSize : 14,FontWeight=i==1 ? FontWeights.SemiBold : FontWeights.Normal,TextAlignment=TextAlignment.Center,HorizontalAlignment=System.Windows.HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Opacity=i==1 ? 1 : .45,TextTrimming=TextTrimming.CharacterEllipsis};
            text.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
            text.SetResourceReference(TextBlock.ForegroundProperty,"GlassInk");_rows[i]=text;
            stack.Children.Add(new Border{Height=i==1 ? 44 : 30,Child=text});
        }
        grid.Children.Add(stack);Child=grid;
        PreviewMouseWheel+=(_,e)=>{_wheelDelta+=e.Delta;var steps=_wheelDelta/120;_wheelDelta-=steps*120;if(steps!=0)SelectedIndex-=steps;e.Handled=true;};
        PreviewMouseLeftButtonDown+=(_,e)=>{Focus();_pressedY=e.GetPosition(this).Y;_pressedIndex=_index;_moved=false;CaptureMouse();e.Handled=true;};
        PreviewMouseMove+=(_,e)=>
        {
            if(_pressedY is not {} start)return;
            var distance=start-e.GetPosition(this).Y;if(Math.Abs(distance)>4)_moved=true;
            SelectedIndex=_pressedIndex+(int)Math.Round(distance/25);
        };
        PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if(_pressedY is null)return;
            if(!_moved){var y=e.GetPosition(this).Y;if(y<30)SelectedIndex--;else if(y>74)SelectedIndex++;}
            _pressedY=null;ReleaseMouseCapture();e.Handled=true;
        };
        LostMouseCapture+=(_,_)=>_pressedY=null;
        PreviewKeyDown+=(_,e)=>{if(e.Key is Key.Up or Key.Down){SelectedIndex+=e.Key==Key.Up ? -1 : 1;e.Handled=true;}};
    }
    public void SetItems(IReadOnlyList<string> items,int selected)
    {_items=items;_index=Math.Clamp(selected,0,Math.Max(0,items.Count-1));Draw();}
    private void Draw()
    {
        for(var i=0;i<3;i++){var at=_index+i-1;_rows[i].Text=at>=0 && at<_items.Count ? _items[at] : "";}
        System.Windows.Automation.AutomationProperties.SetHelpText(this,_items.Count>0 ? _items[_index] : "");
    }
}
