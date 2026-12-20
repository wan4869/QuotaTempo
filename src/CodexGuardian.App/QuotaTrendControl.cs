using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CodexGuardian.Core;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace CodexGuardian.App;

public sealed class QuotaTrendControl : Border
{
    private readonly Canvas _plot = new() { Height = 250, Background = Brushes.Transparent, Focusable = true, ClipToBounds = true };
    private readonly TextBlock _date = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 18, 5) };
    private readonly TextBlock _consumed = new() { FontSize = 13, Margin = new Thickness(0, 0, 18, 5) };
    private readonly TextBlock _remaining = new() { FontSize = 13, Margin = new Thickness(0, 0, 0, 5) };
    private readonly TextBlock _events = new() { FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _empty = new() { Text = "暂无官方额度观测", FontSize = 13, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 64, 0, 64) };
    private readonly Button _week = new() { Content = "7 天" };
    private readonly Button _month = new() { Content = "30 天" };
    private readonly WrapPanel _summary = new();
    private IReadOnlyList<DailyQuotaCandle> _all = [];
    private DailyQuotaCandle[] _visible = [];
    private DateOnly _today = BeijingUsage.Date(DateTimeOffset.UtcNow);
    private DateOnly _first;
    private int _days = 7;
    private int _selected = -1;
    private bool _dragging;
    private bool _showCrosshair;
    private const double Left = 8, Right = 58, Top = 16, Bottom = 46;

    public QuotaTrendControl()
    {
        BorderThickness = new Thickness(0, 1, 0, 0);
        Padding = new Thickness(0, 24, 0, 4);
        SetResourceReference(BorderBrushProperty, "GlassLine");
        var body = new StackPanel(); Child = body;
        var header = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var title = new TextBlock { Text = "额度余额走势", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "GlassInk"); header.Children.Add(title);
        var controls = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        Grid.SetColumn(controls, 1); header.Children.Add(controls); body.Children.Add(header);
        foreach (var button in new[] { _week, _month })
        {
            AutoPausePanel.StyleButton(button); button.Padding = new Thickness(12, 6, 12, 6);
            button.Margin = new Thickness(4, 0, 0, 0); button.FontSize = 12; controls.Children.Add(button);
        }
        _week.Click += (_, _) => ChangeRange(7); _month.Click += (_, _) => ChangeRange(30);
        AutomationProperties.SetName(_week, "显示最近 7 天额度余额走势");
        AutomationProperties.SetName(_month, "显示最近 30 天额度余额走势");
        foreach (var text in new[] { _date, _consumed, _remaining })
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "GlassInk");
            _summary.Children.Add(text);
        }
        _events.SetResourceReference(TextBlock.ForegroundProperty, "GlassMuted");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "GlassMuted");
        body.Children.Add(_summary); body.Children.Add(_events);
        _plot.Margin = new Thickness(0, 8, 0, 0); body.Children.Add(_plot); body.Children.Add(_empty);
        var hint = new TextBlock { Text = "每日最后观测余额 · 悬停或拖动查看", FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "GlassMuted"); body.Children.Add(hint);
        AutomationProperties.SetName(_plot, "每日额度余额走势图，左右方向键选择日期");
        _plot.SizeChanged += (_, _) => Draw();
        _plot.MouseLeftButtonDown += (_, e) =>
        {
            _plot.Focus(); _dragging = true; _plot.CaptureMouse();
            SelectAt(e.GetPosition(_plot).X); e.Handled = true;
        };
        _plot.MouseMove += (_, e) => SelectAt(e.GetPosition(_plot).X);
        _plot.MouseLeave += (_, _) => { if (!_dragging) { _showCrosshair = false; Draw(); } };
        _plot.MouseLeftButtonUp += (_, e) => { _dragging = false; _plot.ReleaseMouseCapture(); e.Handled = true; };
        _plot.LostMouseCapture += (_, _) => _dragging = false;
        _plot.KeyDown += (_, e) =>
        {
            if (_visible.Length == 0 || e.Key is not (Key.Left or Key.Right)) return;
            _selected = Math.Clamp(_selected + (e.Key == Key.Left ? -1 : 1), 0, _visible.Length - 1);
            _showCrosshair = true; UpdateDetails(); Draw(); e.Handled = true;
        };
        ChangeRange(7);
    }

    public void SetData(IReadOnlyList<DailyQuotaCandle> candles, DateTimeOffset now)
    {
        _all = candles; _today = BeijingUsage.Date(now); ChangeRange(_days);
    }

    private void ChangeRange(int days)
    {
        var selected = _selected >= 0 && _selected < _visible.Length ? _visible[_selected].Date : (DateOnly?)null;
        _days = days; _first = _today.AddDays(-days + 1);
        _visible = _all.Where(candle => candle.Date >= _first && candle.Date <= _today).ToArray();
        _selected = Array.FindIndex(_visible, candle => candle.Date == selected);
        if (_selected < 0) _selected = _visible.Length - 1;
        foreach (var (button, count) in new[] { (_week, 7), (_month, 30) })
        {
            button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, count == days ? "GlassRaised" : "GlassCard");
            button.FontWeight = count == days ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _empty.Visibility = _visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _plot.Visibility = _summary.Visibility = _events.Visibility = _visible.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateDetails(); Draw();
    }

    private Brush Ink(string resource) => TryFindResource(resource) as Brush ?? Brushes.SlateGray;
    private double DayWidth => Math.Max(1, (_plot.ActualWidth - Left - Right) / _days);
    private double Center(int index) => Left + (_visible[index].Date.DayNumber - _first.DayNumber + .5) * DayWidth;

    private void SelectAt(double x)
    {
        if (_visible.Length == 0) return;
        var index = Enumerable.Range(0, _visible.Length).MinBy(i => Math.Abs(Center(i) - x));
        if (_selected == index && _showCrosshair) return;
        _selected = index; _showCrosshair = true; UpdateDetails(); Draw();
    }

    private void UpdateDetails()
    {
        if (_selected < 0) return;
        var candle = _visible[_selected];
        _date.Text = candle.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _consumed.Text = candle.Observations > 1 ? $"已观测消耗 {candle.Consumed} 个百分点" : "消耗待更多观测";
        _remaining.Text = $"最后余额 {candle.Close}%";
        _events.Text = $"{candle.Observations} 次观测" +
            (candle.ResetStarted ? " · 当日有重置" : "") +
            (candle.BalanceAdjusted ? " · 当日有余额调整" : "");
        AutomationProperties.SetHelpText(_plot, $"{_date.Text}，{_consumed.Text}，{_remaining.Text}，{_events.Text}");
    }

    private void Draw()
    {
        _plot.Children.Clear();
        if (_plot.ActualWidth <= Left + Right + 30 || _visible.Length == 0) return;
        var plotRight = _plot.ActualWidth - Right;
        var plotBottom = _plot.Height - Bottom;
        var height = plotBottom - Top;
        var low = Math.Max(0, Math.Floor((_visible.Min(c => c.Close) - 5) / 10d) * 10);
        var high = Math.Min(100, Math.Ceiling((_visible.Max(c => c.Close) + 5) / 10d) * 10);
        if (high - low < 20)
        {
            low = Math.Max(0, high - 20);
            high = Math.Min(100, low + 20);
        }
        double Y(double value) => Top + (high - value) / (high - low) * height;
        var muted = Ink("GlassMuted");
        var selectedBadgeTop = _showCrosshair && _selected >= 0
            ? Math.Clamp(Y(_visible[_selected].Close) - 10, 0, plotBottom - 10)
            : (double?)null;
        for (var tick = 0; tick <= 4; tick++)
        {
            var value = low + (high - low) * tick / 4;
            var y = Y(value);
            _plot.Children.Add(new Line { X1 = Left, X2 = plotRight, Y1 = y, Y2 = y, Stroke = Ink("GlassLine"), StrokeThickness = 1, IsHitTestVisible = false });
            if (selectedBadgeTop is not { } badgeTop || y + 7 < badgeTop || y - 7 > badgeTop + 20)
                AddLabel($"{value:0.#}%", plotRight + 9, y - 7, muted);
        }
        _plot.Children.Add(new Line { X1 = plotRight, X2 = plotRight, Y1 = Top, Y2 = plotBottom, Stroke = Ink("GlassLine"), StrokeThickness = 1, IsHitTestVisible = false });
        TextBlock? previousDate = null;
        double previousRight = double.NegativeInfinity;
        for (var day = 0; day < _days; day++)
        {
            if (day != _days - 1 && day % (_days > 7 ? 5 : 1) != 0) continue;
            var dateLabel = new TextBlock
            {
                Text = _first.AddDays(day).ToString("MM/dd", CultureInfo.InvariantCulture),
                FontSize = 10, Foreground = muted, IsHitTestVisible = false
            };
            dateLabel.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var labelWidth = dateLabel.DesiredSize.Width;
            var x = Math.Clamp(Left + (day + .5) * DayWidth - labelWidth / 2, 0, Math.Max(0, plotRight - labelWidth));
            if (x < previousRight + 6)
            {
                if (day != _days - 1) continue;
                if (previousDate is not null) _plot.Children.Remove(previousDate);
            }
            Canvas.SetLeft(dateLabel, x); Canvas.SetTop(dateLabel, plotBottom + 10);
            _plot.Children.Add(dateLabel);
            previousDate = dateLabel; previousRight = x + labelWidth;
        }
        var falling = Ink("UsageFallInk");
        var rising = Ink("UsageRiseInk");
        var accent = Ink("AccentInk");
        for (var i = 1; i < _visible.Length; i++)
        {
            var before = _visible[i - 1].Close;
            var after = _visible[i].Close;
            _plot.Children.Add(new Line
            {
                X1 = Center(i - 1), Y1 = Y(before), X2 = Center(i), Y2 = Y(after),
                Stroke = after > before ? rising : after < before ? falling : muted,
                StrokeThickness = 2, IsHitTestVisible = false
            });
        }
        for (var i = 0; i < _visible.Length; i++)
        {
            var day = _visible[i];
            var x = Center(i);
            var y = Y(day.Close);
            AddEvent(x, y, accent, true);
            if (day.ResetStarted) AddEvent(x - (day.BalanceAdjusted ? 3 : 0), y - 8, accent, true);
            if (day.BalanceAdjusted) AddEvent(x + (day.ResetStarted ? 4 : 0), y - 8, muted, false);
        }
        if (selectedBadgeTop is { } selectedY)
        {
            var candle = _visible[_selected]; var x = Center(_selected); var y = Y(candle.Close);
            var dash = new DoubleCollection { 3, 3 };
            _plot.Children.Add(new Line { X1 = x, X2 = x, Y1 = Top, Y2 = plotBottom, Stroke = muted, StrokeDashArray = dash, StrokeThickness = 1, Opacity = .7, IsHitTestVisible = false });
            _plot.Children.Add(new Line { X1 = Left, X2 = plotRight, Y1 = y, Y2 = y, Stroke = muted, StrokeDashArray = dash, StrokeThickness = 1, Opacity = .7, IsHitTestVisible = false });
            var ink = Ink("GlassInk");
            AddBadge(candle.Date.ToString("MM/dd", CultureInfo.InvariantCulture), Math.Clamp(x - 25, Left, plotRight - 50), plotBottom + 24, 50, ink);
            AddBadge($"{candle.Close}%", plotRight + 2, selectedY, 50, ink);
        }
    }

    private void AddEvent(double x, double y, Brush brush, bool filled)
    {
        var marker = new Ellipse { Width = 5, Height = 5, Fill = filled ? brush : Ink("GlassCard"), Stroke = brush, StrokeThickness = 1, IsHitTestVisible = false };
        Canvas.SetLeft(marker, x - 2.5); Canvas.SetTop(marker, y); _plot.Children.Add(marker);
    }

    private void AddLabel(string value, double x, double y, Brush brush)
    {
        var label = new TextBlock { Text = value, FontSize = 10, Foreground = brush, IsHitTestVisible = false };
        Canvas.SetLeft(label, x); Canvas.SetTop(label, y); _plot.Children.Add(label);
    }

    private void AddBadge(string value, double x, double y, double width, Brush ink)
    {
        var badge = new Border { Width = width, Height = 20, Background = Ink("GlassRaised"), CornerRadius = new CornerRadius(3), IsHitTestVisible = false,
            Child = new TextBlock { Text = value, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = ink, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
        Canvas.SetLeft(badge, x); Canvas.SetTop(badge, y); _plot.Children.Add(badge);
    }
}
