using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.ComponentModel;
using CodexGuardian.Storage;
using Microsoft.Win32;
using WpfMessageBox = System.Windows.MessageBox;

namespace CodexGuardian.App;

public partial class SettingsWindow : Window, IDisposable
{
    public bool IsEmbedded {get;set;}
    private readonly GuardianSettingsStore _store;
    private readonly TrayPreferencesControl _trayPreferences;
    private readonly GuardianSettings _initialSettings;
    private bool _isInitializing = true;
    private bool _previewCommitted;
    private bool _disposed;

    public SettingsWindow(
        GuardianSettingsStore store,
        GuardianSettings settings)
    {
        _initialSettings = settings;
        InitializeComponent();
        GlassAppearance.Refresh(this);
        _store = store;
        _trayPreferences=new TrayPreferencesControl(settings,(System.Windows.Application.Current.MainWindow as MainWindow)?.ViewModel.LatestSnapshot);
        TrayPreferencesHost.Children.Add(_trayPreferences.AppearanceContent);WidgetPreferencesHost.Children.Add(_trayPreferences.WidgetContent);ReceiptPreferencesHost.Children.Add(_trayPreferences.ReceiptContent);
        PauseReceiptBatch.SetBinding(VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=_trayPreferences.ReceiptOptions});
        PauseReceiptBatch.IsChecked=(System.Windows.Application.Current as App)?.ReceiptBatchMuted==true;
        StartWithWindows.IsChecked = settings.StartWithWindows;
        FollowCodex.IsChecked = settings.FollowCodex;
        DoNotDisturb.IsChecked = settings.DoNotDisturb;
        SelectByTag(LowQuotaThreshold, settings.LowQuotaThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SelectByTag(RapidBurnThreshold, settings.RapidBurnPercentPerHour.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        SelectByTag(HighTokenThreshold, settings.HighResponseTokenThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ReduceMotion.IsChecked = settings.ReduceMotion;
        EnablePersonalizedAnalysis.IsChecked = settings.EnablePersonalizedAnalysis;
        SelectByTag(NumberGroupingMode, settings.NumberGroupingMode);SelectByTag(NumberDisplayMode,settings.NumberDisplayMode);
        SelectByTag(ValueCurrency,settings.ValueCurrency);RefreshRateStatus();

        foreach (var item in HistoryRetention.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), settings.HistoryRetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                HistoryRetention.SelectedItem = item;
                break;
            }
        }
        HistoryRetention.SelectedIndex = Math.Max(0, HistoryRetention.SelectedIndex);


        foreach (var item in RefreshInterval.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), settings.RefreshSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                RefreshInterval.SelectedItem = item;
                break;
            }
        }
        RefreshInterval.SelectedIndex = Math.Max(0, RefreshInterval.SelectedIndex);
        foreach(var choice in new[]{NumberGroupingMode,ValueCurrency,NumberDisplayMode})
        {
            var container=(Grid)choice.Parent;var segments=SegmentedChoice.Create(choice);segments.Width=312;Grid.SetColumn(segments,1);segments.VerticalAlignment=VerticalAlignment.Center;container.Children.Add(segments);
        }
        _isInitializing = false;
    }

    public void RefreshRateStatus()=>RateStatus.Text=CostDisplay.RateStatus+"  ·  "+ModelPriceSync.Status;
    public GuardianSettings? SavedSettings { get; private set; }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEmbedded && e.ChangedButton == MouseButton.Left) DragMove();
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        SavedSettings = BuildSettings() with {AutoPause=(System.Windows.Application.Current as App)?.Settings.AutoPause??_initialSettings.AutoPause,AutoPauseCompletedSchedule=(System.Windows.Application.Current as App)?.Settings.AutoPauseCompletedSchedule};

        if (SavedSettings.FollowCodex && !FollowCodexRegistration.IsWatcherAvailable)
        {
            WpfMessageBox.Show(this, Localization.Text("FollowCodexUnavailable"), Localization.Text("Settings"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            SavedSettings = null;
            return;
        }

        if (!StartupRegistration.TryApply(SavedSettings.StartWithWindows) ||
            !FollowCodexRegistration.TryApply(SavedSettings.FollowCodex))
        {
            StartupRegistration.TryApply(_initialSettings.StartWithWindows);
            FollowCodexRegistration.TryApply(_initialSettings.FollowCodex);
            WpfMessageBox.Show(this, Localization.Text("FollowCodexRegistrationFailed"), Localization.Text("Settings"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            SavedSettings = null;
            return;
        }
        try
        {
            if(System.Windows.Application.Current is App app)SavedSettings=await app.SaveSettingsAsync(SavedSettings);
            else await _store.SaveAsync(SavedSettings);
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException)
        {
            StartupRegistration.TryApply(_initialSettings.StartWithWindows);
            FollowCodexRegistration.TryApply(_initialSettings.FollowCodex);
            SavedSettings=null;
            WpfMessageBox.Show(this,Localization.Pick("设置无法保存，请检查文件是否被占用或目录是否可写。修改仍保留在窗口中。","Settings could not be saved. Check the directory permissions or file lock. Your edits remain in this window."),Localization.Text("Settings"),MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        (System.Windows.Application.Current as App)?.SetReceiptBatchMuted(PauseReceiptBatch.IsChecked==true);
        _previewCommitted = true;
        Close();
    }

    private void StartupMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (ReferenceEquals(sender, StartWithWindows) && StartWithWindows.IsChecked == true)
            FollowCodex.IsChecked = false;
        else if (ReferenceEquals(sender, FollowCodex) && FollowCodex.IsChecked == true)
            StartWithWindows.IsChecked = false;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_previewCommitted)
        {
            SavedSettings=null;
        }
        Dispose();
        base.OnClosing(e);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private GuardianSettings BuildSettings()
    {
        var selected = (ComboBoxItem)RefreshInterval.SelectedItem;
        var refreshSeconds = int.Parse(selected.Tag!.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
        var culture=System.Globalization.CultureInfo.InvariantCulture;
        static string Tag(System.Windows.Controls.ComboBox input)=>((ComboBoxItem)input.SelectedItem).Tag!.ToString()!;
        return _trayPreferences.Settings with
        {
            RefreshSeconds=refreshSeconds, StartWithWindows=StartWithWindows.IsChecked==true,
            FollowCodex=FollowCodex.IsChecked==true, DoNotDisturb=DoNotDisturb.IsChecked==true,
            ReduceMotion=ReduceMotion.IsChecked==true, EnablePersonalizedAnalysis=EnablePersonalizedAnalysis.IsChecked==true,
            HistoryRetentionDays=int.Parse(Tag(HistoryRetention),culture),
            LowQuotaThreshold=int.Parse(Tag(LowQuotaThreshold),culture),
            RapidBurnPercentPerHour=double.Parse(Tag(RapidBurnThreshold),culture),
            HighResponseTokenThreshold=long.Parse(Tag(HighTokenThreshold),culture),
            NumberGroupingMode=Tag(NumberGroupingMode),NumberDisplayMode=Tag(NumberDisplayMode),ValueCurrency=Tag(ValueCurrency)
        };
    }

    private async void ExportHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Localization.Text("ExportDialogTitle"),
            FileName = $"codex-guardian-history-{DateTime.Now:yyyyMMdd}.json",
            DefaultExt = ".json",
            Filter = Localization.Text("JsonFilter"),
        };
        if (dialog.ShowDialog(this) != true) return;

        using var history = new JsonlQuotaHistoryStore();
        await history.ExportSanitizedAsync(dialog.FileName);
        WpfMessageBox.Show(this, Localization.Text("ExportCompleteMessage"),
            Localization.Text("ExportCompleteTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void ClearHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var first = WpfMessageBox.Show(this,
            Localization.Text("ClearFirstMessage"),
            Localization.Text("ClearFirstTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (first != MessageBoxResult.Yes) return;

        var second = WpfMessageBox.Show(this,
            Localization.Text("ClearConfirmMessage"),
            Localization.Text("ClearConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (second != MessageBoxResult.Yes) return;

        using var history = new JsonlQuotaHistoryStore();
        await history.ClearAsync();
        await new TokenUsageVisibilityStore().ClearBeforeAsync(DateTimeOffset.UtcNow);
        WpfMessageBox.Show(this, Localization.Text("HistoryClearedMessage"), Localization.Text("HistoryClearedTitle"),
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static void SelectByTag(System.Windows.Controls.ComboBox comboBox, string tag)
    {
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (!string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase)) continue;
            comboBox.SelectedItem = item;
            break;
        }
        comboBox.SelectedIndex = Math.Max(0, comboBox.SelectedIndex);
    }
}
