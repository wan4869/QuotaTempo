using System.Windows;
using System.Windows.Controls;
using Binding=System.Windows.Data.Binding;
using System.Windows.Media;
using Color=System.Windows.Media.Color;

namespace CodexGuardian.App;

internal static class GlassAppearance
{
    public static bool IsDark=> System.Windows.Application.Current is App app &&
        (app.Settings.TrayAppearance=="Dark" || app.Settings.TrayAppearance=="System" &&
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int mode && mode==0);

    public static void RefreshAll()
    {
        foreach(Window window in System.Windows.Application.Current.Windows)
            if(window.Resources.Contains("GlassSurface")){Refresh(window);if(window is DashboardWindow dashboard)dashboard.RefreshAppearance();}
    }

    public static void ApplyMenuTheme(ContextMenu menu,Window owner)
    {
        menu.SetResourceReference(FrameworkElement.StyleProperty,typeof(ContextMenu));
        menu.ItemContainerStyle=(Style)System.Windows.Application.Current.FindResource(typeof(MenuItem));
        menu.PlacementTarget=owner;menu.FontFamily=owner.FontFamily;menu.FontSize=13;
        foreach(var pair in new[]{("MenuSurface","GlassSurface"),("MenuInk","GlassInk"),("MenuBorder","GlassLine"),("MenuHighlight","TabSelected"),("AccentInk","AccentInk")})
            menu.Resources[pair.Item1]=owner.FindResource(pair.Item2);
        menu.Resources["MenuRadius"]=new CornerRadius(10);
        menu.Resources["MenuItemRadius"]=new CornerRadius(6);
        menu.Resources["MenuSubRadius"]=new CornerRadius(10);
    }

    public static void Refresh(Window window)
    {
        var dark=IsDark;
        Set("UsageRiseInk",dark ? "#FF979A" : "#B92F3E");
        Set("UsageFallInk",dark ? "#81D4A3" : "#217A4D");
        window.Resources["CardLineWidth"]=new Thickness(0);
        window.Resources["CardShadow"]=null;
        {
            Set("PreviewRail",dark ? "#282E38" : "#F8F9FB");Set("PreviewHeader",dark ? "#272D36" : "#FAFBFC");
            Set("GlassSurface",dark ? "#242830" : "#FFFFFF");Set("GlassCard",dark ? "#242830" : "#FFFFFF");
            Set("GlassRaised",dark ? "#303641" : "#F1F3F7");Set("GlassInk",dark ? "#F0F2F6" : "#202733");
            Set("GlassMuted",dark ? "#ADB5C2" : "#657080");Set("GlassLine",dark ? "#414956" : "#E5E8EE");
            Set("GlassRim",dark ? "#566172" : "#D9DFE9");Set("AccentInk",dark ? "#A8B8E6" : "#4962B9");Set("TabSelected",dark ? "#35415B" : "#EDF1F9");
            window.FontFamily=new System.Windows.Media.FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");
            window.Resources["WindowRadius"]=new CornerRadius(16);window.Resources["CardRadius"]=new CornerRadius(8);window.Resources["ControlRadius"]=new CornerRadius(8);
        }
        void Set(string key,string color)
        {
            var brush=new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(color));
            brush.Freeze();
            window.Resources[key]=brush;
        }
    }

}
