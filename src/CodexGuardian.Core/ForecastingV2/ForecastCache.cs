using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CodexGuardian.Core.ForecastingV2;

// Increment a revision when any content changes, including an in-place correction, late record,
// model/service selection, meter slice, coverage, quota sample, rate or persisted budget anchor.
public sealed record ForecastRevision(ScopeKey Scope, long Calls, long Quotas, long Coverage,
    long Rates, long Selection, long Budget, long Settings, DateTimeOffset DecisionAt);

public sealed class ForecastCache : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _computeGate = new(1, 1);
    private ForecastRevision? _key;
    private Task<ForecastOutput>? _task;
    private CancellationTokenSource? _source;
    private long _generation;
    private bool _disposed;
    public ForecastOutput? Latest { get; private set; }
    public ForecastRevision? LatestRevision { get; private set; }

    // Call on data events or an explicit refresh interval, not on mouse/animation/timer rendering.
    // DecisionAt is an exact as-of time: returned points must not pretend an old calculation ran now.
    public Task<ForecastOutput> GetAsync(ForecastInput input, ForecastRevision revision,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (input.Scope != revision.Scope || input.Now != revision.DecisionAt)
                throw new ArgumentException("预测身份或判断时刻与缓存版本不一致。");
            if (_key == revision && _task is { IsCanceled: false, IsFaulted: false })
                return _task.WaitAsync(cancellationToken);
            _source?.Cancel();
            _source?.Dispose();
            _source = new CancellationTokenSource();
            var token = _source.Token;
            var generation = ++_generation;
            _key = revision;
            if (LatestRevision?.Scope != revision.Scope)
            { Latest = null; LatestRevision = null; }
            // Immutable copies are captured once at the data-event boundary. No SequenceEqual
            // scans of mutable history lists are performed by the render path.
            var frozen = input with
            {
                Calls = input.Calls.Select(c => c with { MeterSlices = c.MeterSlices.ToArray() }).ToArray(),
                Quotas = input.Quotas.ToArray(), Coverage = input.Coverage.ToArray(), Rates = input.Rates.ToArray()
            };
            _task = Task.Run(async () =>
            {
                await _computeGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var value = ForecastEngine.Calculate(frozen);
                    token.ThrowIfCancellationRequested();
                    lock (_gate)
                    {
                        if (!_disposed && generation == _generation && _key == revision)
                        { Latest = value; LatestRevision = revision; }
                    }
                    return value;
                }
                finally { _computeGate.Release(); }
            }, token);
            return _task.WaitAsync(cancellationToken);
        }
    }

    public ForecastOutput? CachedFor(ForecastRevision revision)
    {
        lock (_gate) return !_disposed && LatestRevision == revision ? Latest : null;
    }
    public void Invalidate()
    {
        lock (_gate)
        {
            _generation++; _source?.Cancel(); _key = null; _task = null;
            Latest = null; LatestRevision = null;
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; _generation++; _source?.Cancel(); _source?.Dispose();
            _source = null; _task = null; Latest = null; LatestRevision = null;
        }
    }
}

// This store is deliberately independent from ForecastRevision and SelectedMode. The host should
// persist Anchor objects in its existing settings/data store, retaining old daily/epoch entries.
public static class BudgetAnchorIdentity
{
    public static string Key(BudgetAnchor anchor) =>
        $"{anchor.Scope.Account.Length}:{anchor.Scope.Account}|{anchor.Scope.Bucket.Length}:{anchor.Scope.Bucket}|{anchor.Epoch}|{anchor.LocalDate:yyyy-MM-dd}";
}
