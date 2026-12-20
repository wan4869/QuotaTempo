using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CodexGuardian.App;

internal static class SmoothWheelScroller
{
    // A wheel gesture belongs to the nearest scrollable surface, including
    // the first and last pixel. Never pass a remainder up to the dashboard.
    public static void Handle(MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta==0 || SystemParameters.WheelScrollLines==0) return;
        for (var node=e.OriginalSource as DependencyObject; node!=null; node=Parent(node))
        {
            if (node is WheelPicker or CallDateRangePicker or System.Windows.Controls.TextBox or System.Windows.Controls.Slider) return;
            if (node is not ScrollViewer view) continue;
            var vertical=view.VerticalScrollBarVisibility!=ScrollBarVisibility.Disabled && view.ScrollableHeight>0;
            var horizontal=view.HorizontalScrollBarVisibility!=ScrollBarVisibility.Disabled && view.ScrollableWidth>0;
            if (!vertical && !horizontal) continue;
            e.Handled=true;
            var across=horizontal && (!vertical || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            var page=across ? view.ViewportWidth : view.ViewportHeight;
            var step=SystemParameters.WheelScrollLines<0 ? page : SystemParameters.WheelScrollLines*(view.CanContentScroll ? 1d : 16d);
            var distance=e.Delta/120d*step;
            if(across)view.ScrollToHorizontalOffset(Math.Clamp(view.HorizontalOffset-distance,0,view.ScrollableWidth));
            else view.ScrollToVerticalOffset(Math.Clamp(view.VerticalOffset-distance,0,view.ScrollableHeight));
            return;
        }
    }

    private static DependencyObject? Parent(DependencyObject value) =>
        value is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(value) :
        (value as FrameworkContentElement)?.Parent;
}
