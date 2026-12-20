using CodexGuardian.Providers;
using System.Windows.Threading;

namespace CodexGuardian.App;

internal static class HistoryMemory
{
    // The last full report and its large indexes are gone. Schedule at most one
    // compaction for simultaneous releases, never on the monitor's refresh loop.
    private static bool _scheduled;

    internal static async Task ReleaseAsync(CodexTokenUsageReader reader, bool hadHistory)
    {
        await reader.ReleaseCachedDataAsync();
        if (!hadHistory || _scheduled || System.Windows.Application.Current is not App {IsShuttingDown:false} app)
            return;
        _scheduled = true;
        await app.Dispatcher.InvokeAsync(static () => { },DispatcherPriority.ApplicationIdle);
        try
        {
            if(!app.IsShuttingDown)
                await Task.Run(static () =>
                {
                    // Full-history indexes exceed the large-object threshold.
                    // Compact their freed segments only at this idle boundary.
                    System.Runtime.GCSettings.LargeObjectHeapCompactionMode=System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,blocking:true,compacting:true);
                });
        }
        finally { _scheduled = false; }
    }
}
