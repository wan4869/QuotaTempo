using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CodexGuardian.Core;
using Button=System.Windows.Controls.Button;
using TextBox=System.Windows.Controls.TextBox;
using KeyEventArgs=System.Windows.Input.KeyEventArgs;
using Control=System.Windows.Controls.Control;
using Color=System.Windows.Media.Color;
using Brushes=System.Windows.Media.Brushes;

namespace CodexGuardian.App;

// Inline month calendar, with year/month selection and a separate 24-hour time field.
public sealed class ScheduleDateTimePicker : Grid
{
    private readonly Button _heading=new();
    private readonly UniformGrid _days=new(){Columns=7};
    private readonly UniformGrid _choices=new(){Columns=3};
    private readonly StackPanel _calendar=new();
    private readonly StackPanel _time=new();
    private readonly TextBlock _selected=new(){FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    private readonly TextBox[] _clock=new TextBox[3];
    private readonly TextBlock _clockError=new(){FontSize=12,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
    private readonly bool _dateOnly;
    private readonly List<Action> _localizers=[];
    private DateOnly _date;
    private DateOnly _month;
    private int _yearStart;
    private int _view; // 0: days, 1: years, 2: months
    private bool _loading;
    public event Action? SelectionChanged;
    public DateOnly SelectedDate=>_date;
    public ScheduleDateTimePicker():this(false){}
    public ScheduleDateTimePicker(bool dateOnly)
    {
        _dateOnly=dateOnly;
        var navigation=new Grid{Margin=new Thickness(0,0,0,10)};
        navigation.ColumnDefinitions.Add(new());navigation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});navigation.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
        AutoPausePanel.StyleButton(_heading);_heading.HorizontalContentAlignment=System.Windows.HorizontalAlignment.Left;_heading.FontWeight=FontWeights.SemiBold;
        _heading.Click+=(_,_)=>{_view=_view==0 ? 1 : 0;_yearStart=Math.Max(1,_month.Year-(_month.Year%12));RenderCalendar();};navigation.Children.Add(_heading);
        for(var i=0;i<2;i++)
        {
            var direction=i==0 ? -1 : 1;var button=new Button{Width=32,Height=32,Padding=new Thickness(8)};AutoPausePanel.StyleButton(button);
            var path=new System.Windows.Shapes.Path{Data=Geometry.Parse(i==0 ? "M 8 2 L 3 7 L 8 12" : "M 3 2 L 8 7 L 3 12"),StrokeThickness=1.6,Width=12,Height=14};path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"GlassInk");button.Content=path;
            System.Windows.Automation.AutomationProperties.SetName(button,i==0 ? "Previous period" : "Next period");
            button.Click+=(_,_)=>Move(direction);Grid.SetColumn(button,i+1);navigation.Children.Add(button);
        }
        _calendar.Children.Add(navigation);_calendar.Children.Add(_days);_calendar.Children.Add(_choices);Children.Add(_calendar);
        _selected.SetResourceReference(TextBlock.ForegroundProperty,"GlassInk");_time.Children.Add(_selected);
        var clock=new UniformGrid{Columns=3,Margin=new Thickness(0,16,0,0)};
        var cn=new[]{"时","分","秒"};var en=new[]{"Hour","Minute","Second"};
        for(var i=0;i<3;i++)
        {
            var index=i;var column=new StackPanel{Margin=new Thickness(0,0,i==2 ? 0 : 8,0)};
            var input=new TextBox{FontSize=23,FontWeight=FontWeights.SemiBold,TextAlignment=TextAlignment.Center,HorizontalContentAlignment=System.Windows.HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,MinWidth=62,MaxLength=4,Padding=new Thickness(4,10,4,10),BorderThickness=new Thickness(0)};
            input.Typography.NumeralAlignment=FontNumeralAlignment.Tabular;
            input.SetResourceReference(Control.ForegroundProperty,"GlassInk");input.SetResourceReference(Control.BackgroundProperty,"GlassRaised");
            input.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="TextBox"><Border x:Name="Face" Background="{TemplateBinding Background}" CornerRadius="10" BorderBrush="Transparent" BorderThickness="1" Padding="{TemplateBinding Padding}"><ScrollViewer x:Name="PART_ContentHost"/></Border><ControlTemplate.Triggers><Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="Face" Property="BorderBrush" Value="#267260"/></Trigger></ControlTemplate.Triggers></ControlTemplate>
""");
            System.Windows.Automation.AutomationProperties.SetName(input,cn[i]);
            input.TextChanged+=(_,_)=>Changed();input.PreviewMouseWheel+=(_,e)=>{Step(index,e.Delta>0 ? 1 : -1);e.Handled=true;};
            input.PreviewKeyDown+=(_,e)=>ClockKey(index,e);input.LostKeyboardFocus+=(_,_)=>{if(int.TryParse(input.Text,out var v)&&v>=0&&v<(index==0 ? 24 : 60))input.Text=v.ToString("00",CultureInfo.InvariantCulture);};
            _clock[i]=input;column.Children.Add(input);var label=Label(cn[i],en[i],12);label.HorizontalAlignment=System.Windows.HorizontalAlignment.Center;label.Margin=new Thickness(0,5,0,0);column.Children.Add(label);clock.Children.Add(column);
        }
        _time.Children.Add(clock);
        _clockError.Foreground=new SolidColorBrush(Color.FromRgb(163,79,57));_time.Children.Add(_clockError);
        var today=new Button{Margin=new Thickness(0,16,0,0),HorizontalAlignment=System.Windows.HorizontalAlignment.Left};AutoPausePanel.StyleButton(today);_localizers.Add(()=>today.Content=Localization.Pick("回到今天","Today"));today.Click+=(_,_)=>SelectDate(BeijingUsage.Date(DateTimeOffset.UtcNow));_time.Children.Add(today);Children.Add(_time);
        SizeChanged+=(_,_)=>LayoutContent();SetValue(DateTimeOffset.UtcNow.AddHours(1));Relocalize();
    }
    private TextBlock Label(string cn,string en,double size)
    {var b=new TextBlock{FontSize=size,TextWrapping=TextWrapping.Wrap};b.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");_localizers.Add(()=>b.Text=Localization.Pick(cn,en));return b;}
    private void LayoutContent()
    {
        if(_dateOnly){_time.Visibility=Visibility.Collapsed;return;}
        var wide=ActualWidth>=500;ColumnDefinitions.Clear();RowDefinitions.Clear();
        ColumnDefinitions.Add(new(){Width=wide ? new GridLength(1.15,GridUnitType.Star) : new GridLength(1,GridUnitType.Star)});
        if(wide)ColumnDefinitions.Add(new());RowDefinitions.Add(new(){Height=GridLength.Auto});if(!wide)RowDefinitions.Add(new(){Height=GridLength.Auto});
        Grid.SetColumn(_time,wide ? 1 : 0);Grid.SetRow(_time,wide ? 0 : 1);_time.Margin=wide ? new Thickness(28,8,0,0) : new Thickness(0,18,0,0);
    }
    public void SetValue(DateTimeOffset value)
    {
        _loading=true;var local=value.ToOffset(BeijingUsage.Offset);_date=DateOnly.FromDateTime(local.DateTime);_month=new(_date.Year,_date.Month,1);_view=0;
        var numbers=new[]{local.Hour,local.Minute,local.Second};for(var i=0;i<3;i++)_clock[i].Text=numbers[i].ToString("00",CultureInfo.InvariantCulture);
        _loading=false;RenderCalendar();
    }
    public void Relocalize(){foreach(var localize in _localizers)localize();RenderCalendar();}
    private void ClockKey(int i,KeyEventArgs e){if(e.Key is Key.Up or Key.Down){Step(i,e.Key==Key.Up ? 1 : -1);e.Handled=true;}}
    private void Step(int i,int delta){if(!int.TryParse(_clock[i].Text,out var n))return;var max=i==0 ? 24 : 60;_clock[i].Text=((n+delta+max)%max).ToString("00",CultureInfo.InvariantCulture);}
    private void Changed(){if(_loading)return;_clockError.Text=TryGetValue(out _,out var error)?"":error;SelectionChanged?.Invoke();}
    private void SelectDate(DateOnly value){_date=value;_month=new(value.Year,value.Month,1);_view=0;RenderCalendar();Changed();}
    private void Move(int direction)
    {
        if(_view==1)_yearStart=Math.Clamp(_yearStart+direction*12,1,9988);
        else if(_view==2)_month=new(Math.Clamp(_month.Year+direction,1,9999),_month.Month,1);
        else if(!(_month.Year==1&&_month.Month==1&&direction<0)&&!(_month.Year==9999&&_month.Month==12&&direction>0))_month=_month.AddMonths(direction);
        RenderCalendar();
    }
    private static Button Cell(string text,Action action,bool selected=false,bool today=false)
    {
        var b=new Button{Content=text,Height=36,Margin=new Thickness(2),Padding=new Thickness(3),FontSize=13};AutoPausePanel.StyleButton(b);b.Click+=(_,_)=>action();
        if(selected){b.Background=new SolidColorBrush(Color.FromRgb(38,114,96));b.Foreground=Brushes.White;}
        else if(today){b.FontWeight=FontWeights.Bold;b.BorderThickness=new Thickness(1);b.BorderBrush=new SolidColorBrush(Color.FromRgb(38,114,96));}
        return b;
    }
    private void RenderCalendar()
    {
        _days.Children.Clear();_choices.Children.Clear();_days.Visibility=_view==0 ? Visibility.Visible : Visibility.Collapsed;_choices.Visibility=_view==0 ? Visibility.Collapsed : Visibility.Visible;
        _selected.Text=_date.ToString(Localization.LanguageCode.StartsWith("zh",StringComparison.Ordinal) ? "yyyy年M月d日 dddd" : "ddd, d MMM yyyy",CultureInfo.GetCultureInfo(Localization.LanguageCode.StartsWith("zh",StringComparison.Ordinal) ? "zh-CN" : "en-US"));
        if(_view==1)
        {
            _heading.Content=$"{_yearStart} – {_yearStart+11}";
            for(var i=0;i<12;i++){var y=_yearStart+i;_choices.Children.Add(Cell(y.ToString(CultureInfo.InvariantCulture),()=>{_month=new(y,_month.Month,1);_view=2;RenderCalendar();},y==_date.Year));}return;
        }
        if(_view==2)
        {
            _heading.Content=_month.Year.ToString(CultureInfo.InvariantCulture);
            for(var i=1;i<=12;i++){var m=i;_choices.Children.Add(Cell(Localization.Pick($"{m}月",CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m)),()=>{_month=new(_month.Year,m,1);_view=0;RenderCalendar();},m==_date.Month&&_month.Year==_date.Year));}return;
        }
        _heading.Content=_month.ToString(Localization.Pick("yyyy年M月","MMMM yyyy"),CultureInfo.GetCultureInfo(Localization.LanguageCode.StartsWith("zh",StringComparison.Ordinal) ? "zh-CN" : "en-US"));
        var names=Localization.LanguageCode.StartsWith("zh",StringComparison.Ordinal) ? new[]{"一","二","三","四","五","六","日"} : new[]{"M","T","W","T","F","S","S"};
        foreach(var name in names){var label=new TextBlock{Text=name,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center,FontSize=12};label.SetResourceReference(TextBlock.ForegroundProperty,"GlassMuted");_days.Children.Add(label);}
        var offset=((int)_month.DayOfWeek+6)%7;for(var i=0;i<42;i++)
        {
            var number=i-offset+1;if(number<1||number>DateTime.DaysInMonth(_month.Year,_month.Month)){_days.Children.Add(new Border{Height=36,Margin=new Thickness(2)});continue;}
            var day=new DateOnly(_month.Year,_month.Month,number);var cell=Cell(number.ToString(CultureInfo.InvariantCulture),()=>SelectDate(day),day==_date,day==BeijingUsage.Date(DateTimeOffset.UtcNow));
            if(_dateOnly)cell.IsEnabled=day<=BeijingUsage.Date(DateTimeOffset.UtcNow);_days.Children.Add(cell);
        }
    }
    public bool TryGetValue(out DateTimeOffset value,out string error)
    {
        value=default;error="";var values=new int[3];
        for(var i=0;i<3;i++)if(!int.TryParse(_clock[i].Text,NumberStyles.None,CultureInfo.InvariantCulture,out values[i])||values[i]<0||values[i]>=(i==0 ? 24 : 60))
        {error=Localization.Pick("时间格式：小时 00–23，分钟和秒 00–59。","Use 00–23 for hours and 00–59 for minutes and seconds.");return false;}
        value=new DateTimeOffset(_date.ToDateTime(new TimeOnly(values[0],values[1],values[2])),BeijingUsage.Offset);return true;
    }
}
