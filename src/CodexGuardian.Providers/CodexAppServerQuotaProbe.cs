using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using CodexGuardian.Core;

namespace CodexGuardian.Providers;

internal interface ICodexQuotaProbe
{
    Task<QuotaSnapshot?> ReadAsync(CancellationToken cancellationToken = default);
    string? AccountScope => null;
}

public sealed class CodexHybridQuotaProvider : IQuotaProvider
{
    private const int MaximumStartupAttempts = 3;
    private static readonly TimeSpan StartupRetryDelay = TimeSpan.FromSeconds(10);
    private readonly CodexSessionQuotaProvider _sessionProvider;
    private readonly ICodexQuotaProbe _activeProbe;
    private readonly TimeProvider _timeProvider;
    private QuotaSnapshot? _lastActiveSnapshot;
    private DateTimeOffset _nextStartupAttemptAt = DateTimeOffset.MinValue;
    private int _startupAttempts;
    private bool _startupProbeComplete;
    private bool _forceActiveRead;
    private DateTimeOffset _lastProbeAt;
    private long _lastRevision=-1;
    private string? _accountScope;
    private bool _refreshFailed;
    private readonly string? _historyPath;

    public CodexHybridQuotaProvider()
        : this(new CodexSessionQuotaProvider(), new CodexAppServerQuotaProbe(), TimeProvider.System)
    {
    }

    internal CodexHybridQuotaProvider(
        CodexSessionQuotaProvider sessionProvider,
        ICodexQuotaProbe activeProbe,
        TimeProvider timeProvider,string? historyPath=null)
    {
        _historyPath=historyPath;
        _sessionProvider = sessionProvider;
        _activeProbe = activeProbe;
        _timeProvider = timeProvider;
    }

    public string Name => "Codex app-server with local session fallback";

    public void RequestActiveRefresh() => _forceActiveRead = true;

    // A click on the freshly verified widget should not start a second server.
    // Keep the original timestamp so handoffs cannot extend the refresh period.
    public void ResumeVerifiedObservation(QuotaSnapshot snapshot)
    {
        var age=_timeProvider.GetUtcNow()-snapshot.CapturedAt;
        if(snapshot.RefreshFailed || age<TimeSpan.Zero ||
           snapshot.GetWeeklyFreshness(_timeProvider.GetUtcNow())!=DataFreshness.Fresh ||
           !CodexAccountScope.ResumeSingleAccount(snapshot.AccountScope))return;
        // The widget may be midway through the next probe. A verified single
        // profile can show the existing reading, but must still refresh on time.
        if(age>=TimeSpan.FromSeconds(60))return;
        _accountScope=snapshot.AccountScope;
        _lastActiveSnapshot=snapshot;
        _lastProbeAt=snapshot.CapturedAt;
        _lastRevision=CodexAppServerConnection.Shared.Revision;
        _startupProbeComplete=true;
    }

    public async Task<QuotaReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        // Scoped accounts never mix raw local balances with official balances.
        // Local tails are only needed to decide a startup retry or as fallback.
        var unconditional=_forceActiveRead || now-_lastProbeAt>=TimeSpan.FromSeconds(60) ||
            _lastRevision!=CodexAppServerConnection.Shared.Revision;
        QuotaReadResult? localResult=null;
        if(!unconditional && !_startupProbeComplete && _startupAttempts<MaximumStartupAttempts && now>=_nextStartupAttemptAt)
            localResult=await _sessionProvider.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (ShouldRunActiveProbe(localResult?.Snapshot, now))
        {
            _forceActiveRead = false;
            _lastProbeAt=now;
            _lastRevision=CodexAppServerConnection.Shared.Revision;
            var activeSnapshot = await _activeProbe.ReadAsync(cancellationToken).ConfigureAwait(false);
            var scope=_activeProbe.AccountScope;
            if(scope!=_accountScope) {_lastActiveSnapshot=null;_accountScope=scope;}
            if (activeSnapshot is not null)
            {
                _lastActiveSnapshot = activeSnapshot with {AccountScope=_accountScope};
                _refreshFailed=false;
                _startupProbeComplete = true;
            }
            else
            {
                _refreshFailed=true;
                _startupAttempts++;
                _nextStartupAttemptAt = now + StartupRetryDelay;
            }
        }

        if(_lastActiveSnapshot is null && _accountScope is not null and not "signed-out")
        {
            using var history=new CodexGuardian.Storage.JsonlQuotaHistoryStore(_historyPath);
            var saved=(await history.ReadSinceAsync(now.AddDays(-90),cancellationToken).ConfigureAwait(false))
                .LastOrDefault(entry=>CodexAccountScope.Belongs(entry.AccountScope,_accountScope));
            if(saved is not null)
            {
                _lastActiveSnapshot=new(saved.CapturedAt,"Saved quota history",
                    saved.FiveHourRemainingPercent is { } five && saved.FiveHourResetsAt is { } fiveReset ? new(100-five,300,fiveReset) : null,
                    saved.WeeklyRemainingPercent is { } week && saved.WeeklyResetsAt is { } weekReset ? new(100-week,10080,weekReset) : null,
                    QuotaSnapshot.GetFreshness(saved.CapturedAt,now),saved.Buckets?.FirstOrDefault(b=>b.Id=="codex")?.PlanType,
                    saved.FiveHourObservedAt,saved.WeeklyObservedAt)
                    {AccountScope=_accountScope,Buckets=saved.Buckets??[],ResetCreditsAvailable=saved.ResetCreditsAvailable};
                _refreshFailed=true;
            }
        }

        if(_accountScope is null)
            localResult??=await _sessionProvider.ReadAsync(cancellationToken).ConfigureAwait(false);
        now=_timeProvider.GetUtcNow();
        var merged = _accountScope is null ? CodexSessionQuotaProvider.Merge(localResult!.Snapshot, _lastActiveSnapshot, now)
            : _lastActiveSnapshot;
        if(merged is not null) merged=merged with {RefreshFailed=_refreshFailed,Freshness=QuotaSnapshot.GetFreshness(merged.CapturedAt,now)};
        if(_accountScope is not null && merged is null) return QuotaReadResult.Failure("account_quota_unavailable","Current account quota is unavailable.");
        return merged is null ? localResult! : QuotaReadResult.Success(merged);
    }

    private bool ShouldRunActiveProbe(QuotaSnapshot? localSnapshot, DateTimeOffset now)
    {
        if (_forceActiveRead || now-_lastProbeAt>=TimeSpan.FromSeconds(60) || _lastRevision!=CodexAppServerConnection.Shared.Revision) return true;
        if (_startupProbeComplete || _startupAttempts >= MaximumStartupAttempts || now < _nextStartupAttemptAt)
            return false;
        if (localSnapshot is null) return true;

        var hasCurrentWindows = localSnapshot.GetFiveHourFreshness(now) == DataFreshness.Fresh &&
            localSnapshot.GetWeeklyFreshness(now) == DataFreshness.Fresh;
        if (hasCurrentWindows)
        {
            _startupProbeComplete = true;
            return false;
        }
        return true;
    }
}

internal sealed class CodexAppServerQuotaProbe(TimeSpan? timeout = null) : ICodexQuotaProbe
{
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(8);
    public string? AccountScope=>CodexAccountScope.Current;

    private static readonly object RequestLock=new();
    private static Task<QuotaSnapshot?>? _inFlight;
    private static long _revision;
    private static TimeSpan _requestTimeout;

    public Task<QuotaSnapshot?> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock(RequestLock)
        {
            var revision=CodexAppServerConnection.Shared.Revision;
            if(_inFlight is not {IsCompleted:false} || _revision!=revision || _requestTimeout!=_timeout)
            {
                _revision=revision;
                _requestTimeout=_timeout;
                _inFlight=ProbeAsync();
            }
            return _inFlight.WaitAsync(cancellationToken);
        }
    }

    private async Task<QuotaSnapshot?> ProbeAsync()
    {
        // One dashboard closing must not cancel the monitor's shared request.
        var cancellationToken=CancellationToken.None;
        var account=await CodexAccountScope.ReadAsync(cancellationToken).ConfigureAwait(false);
        var response = await RequestAsync("account/rateLimits/read", null, _timeout, cancellationToken).ConfigureAwait(false);
        return account==CodexAccountScope.Current && response is not null && AppServerRateLimitParser.TryParseResponse(response, DateTimeOffset.UtcNow, out var snapshot)
            ? snapshot
            : null;
    }

    internal static async Task<string?> RequestAsync(
        string method,
        object? parameters,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        return await CodexAppServerConnection.Shared.RequestAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
    }

    internal static string? FindRunningCodexExecutable()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Process[] processes;
        try { processes = Process.GetProcessesByName("codex"); }
        catch (InvalidOperationException) { return FindInstalledCodexExecutable(localAppData); }

        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var path = process.MainModule?.FileName;
                    if (path is null) continue;
                    var fullPath = Path.GetFullPath(path);
                    if (IsTrustedCodexExecutablePath(fullPath, localAppData))
                        return fullPath;
                }
                catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    // Ignore inaccessible or exiting processes; never fall back to an untrusted path.
                }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        return FindInstalledCodexExecutable(localAppData);
    }

    private static string? FindInstalledCodexExecutable(string localAppData)
    {
        var trustedRoot = Path.Combine(localAppData, "OpenAI", "Codex", "bin");
        if (!Directory.Exists(trustedRoot)) return null;
        try
        {
            return Directory.EnumerateFiles(trustedRoot, "codex.exe", SearchOption.AllDirectories)
                .Where(path => IsTrustedCodexExecutablePath(path, localAppData))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool IsTrustedCodexExecutablePath(string? executablePath, string localAppData)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || string.IsNullOrWhiteSpace(localAppData)) return false;
        try
        {
            var trustedRoot = Path.GetFullPath(Path.Combine(localAppData, "OpenAI", "Codex", "bin")) + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(executablePath);
            return fullPath.StartsWith(trustedRoot, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileName(fullPath), "codex.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

public static class AppServerRateLimitParser
{
    public static bool TryParseResponse(string response, DateTimeOffset now, out QuotaSnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                return false;

            var buckets = new List<QuotaBucket>();
            if (result.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in byId.EnumerateObject())
                {
                    if (TryReadBucket(property.Name, property.Value, out var bucket))
                        buckets.Add(bucket!);
                }
            }
            else if (result.TryGetProperty("rateLimits", out var legacyLimits) &&
                     TryReadBucket("codex", legacyLimits, out var legacyBucket))
            {
                buckets.Add(legacyBucket!);
            }
            if (buckets.Count == 0) return false;

            var primaryBucket = buckets.FirstOrDefault(bucket =>
                string.Equals(bucket.Id, "codex", StringComparison.OrdinalIgnoreCase)) ?? buckets[0];
            var fiveHour = primaryBucket.Windows.FirstOrDefault(window => window.WindowMinutes == 300);
            var weekly = primaryBucket.Windows.FirstOrDefault(window => window.WindowMinutes == 10080);
            int? resetCredits = null;
            var creditDetails = new List<QuotaResetCredit>();
            if (result.TryGetProperty("rateLimitResetCredits", out var resetCreditElement) &&
                resetCreditElement.ValueKind == JsonValueKind.Object &&
                resetCreditElement.TryGetProperty("availableCount", out var availableCount))
                {
                if(availableCount.TryGetInt32(out var count)) resetCredits=Math.Max(0,count);
                if(resetCreditElement.TryGetProperty("credits",out var credits) && credits.ValueKind==JsonValueKind.Array)
                    foreach(var credit in credits.EnumerateArray())
                    {
                        var expires=credit.TryGetProperty("expiresAt",out var expiry) && expiry.ValueKind==JsonValueKind.Number
                            ? DateTimeOffset.FromUnixTimeSeconds(expiry.GetInt64()) : (DateTimeOffset?)null;
                        creditDetails.Add(new(credit.GetProperty("id").GetString()!,
                            credit.TryGetProperty("title",out var title) ? title.GetString() : null,
                            DateTimeOffset.FromUnixTimeSeconds(credit.GetProperty("grantedAt").GetInt64()),expires,
                            credit.GetProperty("status").GetString() ?? "unknown"));
                    }
            }
            snapshot = new(
                now,
                "Codex app-server rate limits",
                fiveHour,
                weekly,
                DataFreshness.Fresh,
                primaryBucket.PlanType,
                fiveHour is null ? null : now,
                weekly is null ? null : now)
            {
                Buckets = buckets.Select(bucket => bucket with { ObservedAt = now }).ToArray(),
                ResetCreditsAvailable = resetCredits,
                ResetCredits = creditDetails,
                ExtraCredits=primaryBucket.Credits,
                ExtraCreditsObservedAt=primaryBucket.Credits is null ? null : now,
            };
            return true;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    private static bool TryReadBucket(string fallbackId, JsonElement element, out QuotaBucket? bucket)
    {
        bucket = null;
        if (element.ValueKind != JsonValueKind.Object) return false;

        var id = element.TryGetProperty("limitId", out var idElement) && idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString()
            : fallbackId;
        if (string.IsNullOrWhiteSpace(id)) id = fallbackId;
        var name = element.TryGetProperty("limitName", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(name)) name = string.Equals(id, "codex", StringComparison.OrdinalIgnoreCase)
            ? "Codex 主额度"
            : id;
        var planType = element.TryGetProperty("planType", out var plan) && plan.ValueKind == JsonValueKind.String
            ? plan.GetString()
            : null;
        var windows = new List<QuotaWindow>(2);
        foreach (var propertyName in new[] { "primary", "secondary" })
        {
            if (element.TryGetProperty(propertyName, out var windowElement) &&
                TryReadWindow(windowElement, out var window))
                windows.Add(window!);
        }
        if (windows.Count == 0) return false;
        QuotaCreditBalance? extra=null;
        if(element.TryGetProperty("credits",out var credit) && credit.ValueKind==JsonValueKind.Object)
        {
            decimal? balance=null;
            if(credit.TryGetProperty("balance",out var value))
            {
                if(value.ValueKind==JsonValueKind.Number && value.TryGetDecimal(out var numeric))balance=numeric;
                else if(value.ValueKind==JsonValueKind.String && decimal.TryParse(value.GetString(),System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out var parsed))balance=parsed;
            }
            extra=new(balance,credit.TryGetProperty("unlimited",out var unlimited) && unlimited.ValueKind==JsonValueKind.True,
                credit.TryGetProperty("hasCredits",out var hasCredits) && hasCredits.ValueKind==JsonValueKind.True);
        }
        bucket = new(id!, name!, windows, planType){Credits=extra};
        return true;
    }

    private static bool TryReadWindow(JsonElement element, out QuotaWindow? window)
    {
        window = null;
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("usedPercent", out var usedElement) ||
            !element.TryGetProperty("windowDurationMins", out var minutesElement) ||
            !element.TryGetProperty("resetsAt", out var resetElement) ||
            !minutesElement.TryGetInt32(out var minutes) ||
            !resetElement.TryGetInt64(out var resetUnix) ||
            !usedElement.TryGetDouble(out var usedValue) ||
            usedValue is < 0 or > 100 ||
            minutes <= 0)
            return false;

        var used = (int)Math.Round(usedValue, MidpointRounding.AwayFromZero);
        window = new(used, minutes, DateTimeOffset.FromUnixTimeSeconds(resetUnix));
        return true;
    }
}
