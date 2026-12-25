using CodexGuardian.Core;
using CodexGuardian.Storage;

namespace CodexGuardian.Providers;

// A preview is never supplied to accounting, forecasting or receipt logic.
public sealed record DailyUsagePreview(DateTimeOffset At,DateTimeOffset Cutoff,long Tokens)
{
    private static string CachePath=>PanelCache.FileFor(CodexStateThreadTitleProvider.ResolveCodexHome(),"today-display");
    public static DailyUsagePreview? Load() =>
        Load(CachePath,DateTimeOffset.UtcNow,new TokenUsageVisibilityStore().ReadCutoff());

    internal static DailyUsagePreview? Load(string path,DateTimeOffset now,DateTimeOffset cutoff) =>
        PanelCache.Read<DailyUsagePreview>(path) is {Tokens:>=0} saved && saved.At<=now &&
        saved.Cutoff==cutoff && saved.At>=cutoff && BeijingUsage.Date(saved.At)==BeijingUsage.Date(now) ? saved : null;

    internal static void Save(TokenUsageReport report,DateTimeOffset now,DateTimeOffset cutoff)
    {
        var total=BeijingUsage.OnDate(report,BeijingUsage.Date(now),now);
        PanelCache.Write(CachePath,new DailyUsagePreview(now,cutoff,total.TotalTokens));
    }
}
