using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Binding=System.Windows.Data.Binding;
using Control=System.Windows.Controls.Control;
using Button=System.Windows.Controls.Button;
using ComboBox=System.Windows.Controls.ComboBox;
namespace CodexGuardian.App;
internal static class SegmentedChoice
{
    public static FrameworkElement Create(ComboBox source)
    {
        var options=new UniformGrid{Rows=1};var face=new Border{CornerRadius=new CornerRadius(7),Padding=new Thickness(3),Child=options};face.SetResourceReference(Border.BackgroundProperty,"GlassRaised");
        var buttons=new List<Button>();
        for(var i=0;i<source.Items.Count;i++)
        {
            var index=i;var item=source.Items[i];var button=new Button{Margin=new Thickness(0),FontSize=12,MinHeight=28,Padding=new Thickness(8,5,8,5),Cursor=System.Windows.Input.Cursors.Hand};
            AutoPausePanel.StyleButton(button);button.Padding=new Thickness(8,5,8,5);
            button.SetBinding(ContentControl.ContentProperty,new Binding(item is ComboBoxItem ? "Content" : source.DisplayMemberPath){Source=item});
            button.Click+=(_,_)=>source.SelectedIndex=index;options.Children.Add(button);buttons.Add(button);
        }
        void Refresh(){for(var i=0;i<buttons.Count;i++){buttons[i].SetResourceReference(Control.BackgroundProperty,i==source.SelectedIndex ? "GlassCard" : "GlassRaised");buttons[i].SetResourceReference(Control.ForegroundProperty,i==source.SelectedIndex ? "AccentInk" : "GlassMuted");buttons[i].FontWeight=i==source.SelectedIndex ? FontWeights.SemiBold : FontWeights.Normal;}}
        source.SelectionChanged+=(_,_)=>Refresh();source.Visibility=Visibility.Collapsed;Refresh();return face;
    }
}
