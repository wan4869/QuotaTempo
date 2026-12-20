using System.Text.Json;
using CodexGuardian.Core;
namespace CodexGuardian.Providers;
public sealed record AccountDailyUsage(IReadOnlyList<DailyTokenUsage> Days, DateTimeOffset ReadAt);
public static class CodexAccountUsageProvider
{
    public static async Task<AccountDailyUsage?> ReadCachedAsync(string scope,CancellationToken cancellationToken=default)
    {
        var path=CodexGuardian.Storage.GuardianDataPaths.GetFilePath($"account-token-{scope}.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<AccountDailyUsage>(await File.ReadAllTextAsync(path,cancellationToken).ConfigureAwait(false)) : null;
    }
    public static async Task<AccountDailyUsage?> ReadAsync(CancellationToken cancellationToken=default)
    {
        var response=await CodexAppServerQuotaProbe.RequestAsync("account/usage/read",null,TimeSpan.FromSeconds(10),cancellationToken).ConfigureAwait(false);
        var usage=response is null ? null : Parse(response);
        if(usage is null || CodexAccountScope.Current is not { } scope) return usage;
        var path=CodexGuardian.Storage.GuardianDataPaths.GetFilePath($"account-token-{scope}.json");
        var previous=File.Exists(path) ? JsonSerializer.Deserialize<AccountDailyUsage>(await File.ReadAllTextAsync(path,cancellationToken).ConfigureAwait(false)) : null;
        var merged=(previous?.Days??[]).Concat(usage.Days).GroupBy(d=>d.Date).Select(g=>g.Last()).OrderBy(d=>d.Date).ToArray();
        var result=new AccountDailyUsage(merged,usage.ReadAt);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(result),cancellationToken).ConfigureAwait(false);
        return result;
    }
    public static AccountDailyUsage? Parse(string response)
    {
        using var document=JsonDocument.Parse(response);
        if(!document.RootElement.TryGetProperty("result",out var result) || !result.TryGetProperty("dailyUsageBuckets",out var buckets) || buckets.ValueKind!=JsonValueKind.Array) return null;
        var days=buckets.EnumerateArray().Select(bucket=>new DailyTokenUsage(DateOnly.ParseExact(bucket.GetProperty("startDate").GetString()!,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture),bucket.GetProperty("tokens").GetInt64())).OrderBy(day=>day.Date).ToArray();
        return new(days,DateTimeOffset.UtcNow);
    }
}
