using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.Json;
using CodexGuardian.Storage;
using Microsoft.Win32;

namespace CodexGuardian.App;

public sealed record GuardianSettings(
    int RefreshSeconds = 15,
    bool StartWithWindows = false,
    bool EnableActiveNotifications = true,
    bool DoNotDisturb = false,
    bool ReduceMotion = false,
    string StrategyMode = "Balanced",
    int HistoryRetentionDays = 90,
    string LanguageCode = "zh-CN",
    bool EnablePersonalizedAnalysis = true,
    bool FollowCodex = false,
    int LowQuotaThreshold = 30,
    double RapidBurnPercentPerHour = 10,
    long HighResponseTokenThreshold = 100_000,
    string NumberGroupingMode = "FourDigits",
    IReadOnlyList<CodexGuardian.Core.PlannedCodexUse>? UsagePlans = null,
    string TrayQuota = "auto", string TrayIconStyle = "Ring", string TrayAppearance = "System",
    string[]? HiddenTraySections = null, string[]? HiddenTrayQuotas = null, string ValueCurrency = "CNY")
{
    public CodexGuardian.Core.AutoPauseRules AutoPause {get;init;}=new();
    public DateTimeOffset? AutoPauseCompletedSchedule {get;init;}
    public string NumberDisplayMode {get;init;}="Full";
    public bool DashboardPinned {get;init;}
    public bool QuickPanelPinned {get;init;}
    public bool ReceiptEnabled {get;init;}=true;
    public int ReceiptSeconds {get;init;}=8;
    public bool ReceiptShowCost {get;init;}=true;
    public bool ReceiptSound {get;init;}
    public bool ReceiptHideWithWidget {get;init;}=true;
    public GuardianSettings Normalize() => this with
    {
        NumberDisplayMode=NumberDisplayMode is "Full" or "EnglishCompact" or "ChineseCompact" ? NumberDisplayMode : "Full",
        ReceiptSeconds=ReceiptSeconds==0 ? 0 : Math.Clamp(ReceiptSeconds,3,30),
        ValueCurrency=ValueCurrency is "USD" or "CNY" or "EUR" or "GBP" or "JPY" or "HKD" ? ValueCurrency : "CNY",
        RefreshSeconds = Math.Clamp(RefreshSeconds, 10, 300),
        StrategyMode = Enum.TryParse<CodexGuardian.Core.QuotaStrategyMode>(StrategyMode, true, out var mode)
            ? mode.ToString()
            : CodexGuardian.Core.QuotaStrategyMode.Balanced.ToString(),
        HistoryRetentionDays = Math.Clamp(HistoryRetentionDays, 30, 365),
        FollowCodex = FollowCodex && !StartWithWindows,
        LowQuotaThreshold = LowQuotaThreshold is 10 or 20 or 30 ? LowQuotaThreshold : 30,
        RapidBurnPercentPerHour = Math.Clamp(RapidBurnPercentPerHour, 1, 100),
        HighResponseTokenThreshold = Math.Clamp(HighResponseTokenThreshold, 10_000, 2_000_000),
        NumberGroupingMode = NumberGroupingMode is "FourDigits" or "ThreeDigits" ? NumberGroupingMode : "FourDigits",
        LanguageCode = "zh-CN",
    };
}

public sealed class GuardianSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path = GuardianDataPaths.GetFilePath("settings.json");

    public GuardianSettings Load()
    {
        if (!File.Exists(_path)) return new();
        try
        {
            var settings = JsonSerializer.Deserialize<GuardianSettings>(File.ReadAllText(_path)) ?? new();
            return settings.Normalize();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public async Task SaveAsync(GuardianSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp=_path+".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(settings.Normalize(), JsonOptions));
        File.Move(temp,_path,overwrite:true);
    }
}

public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CodexQuotaDesk";

    public static bool TryApply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return false;

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return true;
            }

            var executable = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executable)) return false;
            var command = $"\"{executable}\"";
            if (command.Length > 260) return false;
            key.SetValue(ValueName, command, RegistryValueKind.String);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }
}

public static class FollowCodexRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "CodexGuardianFollowCodex";

    public static bool IsWatcherAvailable
    {
        get
        {
            var directory = Path.GetDirectoryName(Environment.ProcessPath);
            return !string.IsNullOrWhiteSpace(directory) &&
                   File.Exists(Path.Combine(directory, CodexGuardian.Core.CodexFollowProtocol.WatcherFileName));
        }
    }

    public static bool TryApply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return false;

            if (!enabled)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                SignalStop();
                return true;
            }

            var directory = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrWhiteSpace(directory)) return false;
            var watcher = Path.Combine(directory, CodexGuardian.Core.CodexFollowProtocol.WatcherFileName);
            if (!File.Exists(watcher)) return false;

            var command = $"\"{watcher}\"";
            if (command.Length > 260) return false;
            key.SetValue(ValueName, command, RegistryValueKind.String);
            StartWatcher(watcher, directory);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private static void StartWatcher(string watcher, string directory)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = watcher,
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // The registry entry is still valid and Windows can retry it at the next sign-in.
        }
    }

    private static void SignalStop()
    {
        try
        {
            using var stopEvent = EventWaitHandle.OpenExisting(CodexGuardian.Core.CodexFollowProtocol.StopEventName);
            stopEvent.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // No watcher is running.
        }
        catch (UnauthorizedAccessException)
        {
            // Do not escalate privileges merely to stop an optional user process.
        }
    }
}
