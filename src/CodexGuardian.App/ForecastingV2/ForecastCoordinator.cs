using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodexGuardian.Core.ForecastingV2;

namespace CodexGuardian.App;

public enum ForecastUpdateStatus { Published, Superseded, Cancelled, Failed }
public sealed record ForecastPublication(ScopeKey Scope, ForecastRevision Revision,
    ForecastOutput Output, ForecastPanelState Panel, BudgetAnchor? FrozenAnchor);
public sealed record ForecastFailure(ScopeKey Scope, Exception Error);
public sealed record ForecastUpdateResult(ForecastUpdateStatus Status,
    ForecastPublication? Publication = null, Exception? Error = null);

// Obtain this BEFORE starting an asynchronous load. A later request supersedes an earlier
// loader even when both loaders eventually return the same account and official window.
public sealed class ForecastRefreshTicket
{
    internal ForecastRefreshTicket(Guid owner, long generation, ScopeKey scope, CancellationToken token)
    { Owner = owner; Generation = generation; Scope = scope; CancellationToken = token; }
    internal Guid Owner { get; }
    internal long Generation { get; }
    internal bool Submitted { get; set; }
    public ScopeKey Scope { get; }
    public CancellationToken CancellationToken { get; }
}

/// <summary>
/// One live coordinator per application forecast panel. The host owns loading and data-version
/// counters; it passes immutable snapshots. UI callbacks only assign view-model properties.
/// No loading, network access, real-data collection, or automatic refresh timer is started here.
/// Historical replay calls the pure Core engine with as-of anchors instead of this live store.
/// </summary>
public sealed class ForecastCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Lazy<JsonBudgetAnchorStore> _anchors;
    private readonly ForecastCache _cache = new();
    private readonly SynchronizationContext _ui;
    private readonly Action<ForecastPublication?> _publish;
    private readonly Action<ForecastFailure> _onError;
    private CancellationTokenSource? _refresh;
    private ScopeKey? _activeScope;
    private long _generation;
    private long _publishedGeneration;
    private ForecastPublication? _publication;
    private bool _disposed;
    private SelectionIdentity? _selection;
    private SettingsIdentity? _settings;
    private BudgetIdentity? _budget;
    private long _selectionVersion, _settingsVersion, _budgetVersion;

    public ForecastCoordinator(JsonBudgetAnchorStore anchors, SynchronizationContext ui,
        Action<ForecastPublication?> publish, Action<ForecastFailure> onError)
        : this(new Lazy<JsonBudgetAnchorStore>(anchors ?? throw new ArgumentNullException(nameof(anchors))),ui,publish,onError) { }

    internal ForecastCoordinator(Lazy<JsonBudgetAnchorStore> anchors, SynchronizationContext ui,
        Action<ForecastPublication?> publish, Action<ForecastFailure> onError)
    {
        _anchors = anchors;
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _publish = publish ?? throw new ArgumentNullException(nameof(publish));
        _onError = onError ?? throw new ArgumentNullException(nameof(onError));
    }

    // Call synchronously when the account/bucket changes, BEFORE starting its data load.
    // An old loader must never call this on its own after it returns.
    public void ActivateScope(ScopeKey? scope)
    {
        if (scope is not null) ValidateScope(scope);
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_activeScope == scope) return;
            _activeScope = scope;
            generation = NextGeneration();
            _cache.Invalidate();
        }
        PostClear(generation, scope);
    }

    // Data, selection/service, options, budget, explicit refresh, local midnight, and official
    // deadline events call this. Mouse moves, paint passes and one-second countdowns do not.
    public ForecastRefreshTicket BeginRefresh(ScopeKey scope)
    {
        ValidateScope(scope);
        ForecastRefreshTicket ticket;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_activeScope != scope) throw new InvalidOperationException("先切换当前账号/额度桶，再申请刷新票据。");
            var generation = NextGeneration();
            _refresh = new CancellationTokenSource();
            ticket = new(_owner, generation, scope, _refresh.Token);
        }
        PostClear(ticket.Generation, scope);
        return ticket;
    }

    public async Task<ForecastUpdateResult> RefreshAsync(ForecastRefreshTicket ticket,
        ForecastInput loadedInput, ForecastRevision hostRevision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(loadedInput);
        ArgumentNullException.ThrowIfNull(hostRevision);
        lock (_gate)
        {
            if (!Current(ticket)) return new(ForecastUpdateStatus.Superseded);
            if (ticket.Submitted) throw new InvalidOperationException("同一刷新票据只能提交一次输入。");
            ValidateInput(ticket, loadedInput, hostRevision);
            ticket.Submitted = true;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ticket.CancellationToken, cancellationToken);
        var token = linked.Token;
        try
        {
            var prepared = await Task.Run(() => Prepare(ticket, loadedInput, token), token).ConfigureAwait(false);
            var input = prepared.Input;
            var resolution = prepared.Resolution;
            var computation = await CalculateAsync(ticket, input, hostRevision, prepared.Epoch,
                resolution, token).ConfigureAwait(false);
            BudgetAnchor? stored = resolution.Anchor;

            // This gate makes checking the current ticket and the short local write one
            // linearizable operation. An old task cannot pass the check after a scope switch.
            lock (_gate)
            {
                RequireCurrent(ticket, token);
                if (prepared.Epoch is { } epoch && !resolution.Blocked)
                {
                    var candidate = resolution.RequiresWrite ? resolution.Anchor : computation.Output.Budget?.ProposedAnchor;
                    if (candidate is not null)
                    {
                        ValidateCommit(candidate, input, epoch);
                        stored = _anchors.Value.RememberFirst(candidate);
                        ValidateCommit(stored, input, epoch);
                    }
                }
            }

            // A new baseline (or another first writer's valid baseline) changes the cache
            // identity. Recalculate with the actual stored value before publishing it.
            if (!resolution.Blocked && stored != input.Anchor)
            {
                input = input with { Anchor = stored };
                resolution = resolution with { Anchor = stored, RequiresWrite = false, IsNewBaseline = false,
                    Note = resolution.IsNewBaseline ? "本次有效提交已建立冻结预算基准。" : resolution.Note };
                computation = await CalculateAsync(ticket, input, hostRevision, prepared.Epoch,
                    resolution, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            var output = computation.Output;
            if (resolution.Blocked) output = output with { Budget = null };
            if (!string.IsNullOrWhiteSpace(resolution.Note))
                output = output with { Notes = output.Notes.Append(resolution.Note!).Distinct().ToArray() };
            var publication = new ForecastPublication(input.Scope, computation.Revision, output,
                ForecastPresenter.Present(output, prepared.RecordedTodayTokens, resolution.Blocked), stored);
            return await PublishAsync(ticket, publication, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_gate) return new(Current(ticket) ? ForecastUpdateStatus.Cancelled : ForecastUpdateStatus.Superseded);
        }
        catch (Exception error)
        {
            lock (_gate) if (!Current(ticket)) return new(ForecastUpdateStatus.Superseded);
            PostFailure(ticket, error);
            return new(ForecastUpdateStatus.Failed, Error: error);
        }
    }

    // O(1) render lookup; never binds a naked ForecastCache.Latest from another scope.
    public ForecastPublication? CachedFor(ScopeKey scope)
    {
        lock (_gate)
            return !_disposed && _activeScope == scope && _publishedGeneration == _generation &&
                _publication is { } p && p.Scope == scope && _cache.CachedFor(p.Revision) is not null ? p : null;
    }

    // Loading belongs to the host. Route its failure through the same ticket guard so a
    // delayed loader cannot replace the error state of a newer account or refresh.
    public void ReportLoadFailure(ForecastRefreshTicket ticket, Exception error)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(error);
        PostFailure(ticket, error);
    }

    private Prepared Prepare(ForecastRefreshTicket ticket, ForecastInput loaded, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The caller must not mutate loaded lists while they are being captured here.
        var frozen = loaded with { Anchor = null,
            Calls = loaded.Calls.Select(c => c with { MeterSlices = c.MeterSlices.ToArray() }).ToArray(),
            Quotas = loaded.Quotas.ToArray(), Coverage = loaded.Coverage.ToArray(), Rates = loaded.Rates.ToArray() };
        // Deserializing years of anchors must not hold the UI ticket gate.
        if(!frozen.Options.CalculateDailyBudget)
        {
            var view=EvidenceBuilder.Build(frozen);
            return new(frozen,view.Epoch,0,new(null,false,false,false,null));
        }
        var anchors = _anchors.Value;
        token.ThrowIfCancellationRequested();
        var evidence = EvidenceBuilder.Build(frozen);
        BudgetAnchorResolution resolution;
        lock (_gate)
        {
            RequireCurrent(ticket, token);
            resolution = evidence.Epoch is { } epoch
                ? anchors.Resolve(frozen.Scope, epoch, BeijingClock.Date(frozen.Now), frozen.Now)
                : new(null, false, false, false, null);
        }
        return new(frozen with { Anchor = resolution.Anchor }, evidence.Epoch,
            BudgetPolicy.RecordedTodayTokens(evidence), resolution);
    }

    private async Task<Computation> CalculateAsync(ForecastRefreshTicket ticket, ForecastInput input,
        ForecastRevision host, EpochInfo? epoch, BudgetAnchorResolution resolution, CancellationToken token)
    {
        ForecastRevision revision;
        Task<ForecastOutput> task;
        lock (_gate)
        {
            RequireCurrent(ticket, token);
            revision = EffectiveRevision(input, host, epoch, resolution);
            var lineage = $"{input.Revision}|calls={revision.Calls};quota={revision.Quotas};coverage={revision.Coverage};" +
                $"rates={revision.Rates};selection={revision.Selection};budget={revision.Budget};settings={revision.Settings};" +
                $"origin={revision.DecisionAt:O}";
            var cached = _cache.CachedFor(revision);
            task = cached is not null ? Task.FromResult(cached) :
                _cache.GetAsync(input with { Revision = lineage }, revision, token);
        }
        return new(await task.ConfigureAwait(false), revision);
    }

    // Host data counters must cover every actual data change. Small immutable identities also
    // include actual mode/service/options/anchor values, without scanning historical rows.
    private ForecastRevision EffectiveRevision(ForecastInput input, ForecastRevision host,
        EpochInfo? epoch, BudgetAnchorResolution resolution)
    {
        var selection = new SelectionIdentity(input.Scope, host.Selection, input.SelectedMode, input.Scenario);
        if (_selection != selection) { _selection = selection; _selectionVersion = checked(_selectionVersion + 1); }
        var settings = new SettingsIdentity(input.Scope, host.Settings, input.Options, input.Revision);
        if (_settings != settings) { _settings = settings; _settingsVersion = checked(_settingsVersion + 1); }
        var budget = new BudgetIdentity(input.Scope, host.Budget, epoch?.Key, BeijingClock.Date(input.Now),
            input.Anchor, resolution.Blocked, resolution.Note);
        if (_budget != budget) { _budget = budget; _budgetVersion = checked(_budgetVersion + 1); }
        return host with { Selection = _selectionVersion, Settings = _settingsVersion, Budget = _budgetVersion };
    }

    private async Task<ForecastUpdateResult> PublishAsync(ForecastRefreshTicket ticket,
        ForecastPublication publication, CancellationToken token)
    {
        var completion = new TaskCompletionSource<ForecastUpdateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => completion.TrySetCanceled(token));
        _ui.Post(_ =>
        {
            try
            {
                lock (_gate)
                {
                    if (!Current(ticket) || token.IsCancellationRequested || _cache.CachedFor(publication.Revision) is null)
                    { completion.TrySetResult(new(ForecastUpdateStatus.Superseded)); return; }
                    _publication = publication;
                    _publishedGeneration = ticket.Generation;
                    try { _publish(publication); }
                    catch { _publication = null; throw; }
                    completion.TrySetResult(new(ForecastUpdateStatus.Published, publication));
                }
            }
            catch (Exception error) { completion.TrySetException(error); }
        }, null);
        return await completion.Task.ConfigureAwait(false);
    }

    private void PostClear(long generation, ScopeKey? scope) => _ui.Post(_ =>
    {
        lock (_gate)
            if (!_disposed && _generation == generation && _activeScope == scope && _publication is null)
                _publish(null);
    }, null);

    private void PostFailure(ForecastRefreshTicket ticket, Exception error) => _ui.Post(_ =>
    {
        lock (_gate) if (Current(ticket)) _onError(new(ticket.Scope, error));
    }, null);

    private long NextGeneration()
    {
        _refresh?.Cancel(); _refresh?.Dispose(); _refresh = null;
        _publication = null; _publishedGeneration = 0;
        return _generation = checked(_generation + 1);
    }
    private bool Current(ForecastRefreshTicket ticket) => !_disposed && ticket.Owner == _owner &&
        ticket.Generation == _generation && ticket.Scope == _activeScope;
    private void RequireCurrent(ForecastRefreshTicket ticket, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Current(ticket)) throw new OperationCanceledException("刷新已被更新的账号或数据事件取代。");
    }
    private static void ValidateScope(ScopeKey scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (string.IsNullOrWhiteSpace(scope.Account) || string.IsNullOrWhiteSpace(scope.Bucket))
            throw new ArgumentException("必须提供明确账号和额度桶。", nameof(scope));
    }
    private static void ValidateInput(ForecastRefreshTicket ticket, ForecastInput input, ForecastRevision revision)
    {
        if (input.Scope != ticket.Scope || revision.Scope != ticket.Scope || input.Now != revision.DecisionAt)
            throw new ArgumentException("输入、刷新票据、缓存版本的账号/额度桶或真实判断时刻不一致。");
        if (revision.Calls < 0 || revision.Quotas < 0 || revision.Coverage < 0 || revision.Rates < 0 ||
            revision.Selection < 0 || revision.Budget < 0 || revision.Settings < 0)
            throw new ArgumentException("数据版本必须是非负、随数据变更递增的计数器。");
    }
    private static void ValidateCommit(BudgetAnchor anchor, ForecastInput input, EpochInfo epoch)
    {
        if (anchor.Scope != input.Scope || anchor.Epoch != epoch.Key || anchor.LocalDate != BeijingClock.Date(input.Now) ||
            anchor.CreatedAt > input.Now || anchor.IdentityKnownAt > input.Now || anchor.OfficialDeadline != epoch.Deadline)
            throw new InvalidOperationException("不能提交另一账号、周期、日期或未来才可见的预算基准。");
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true; NextGeneration(); _cache.Dispose();
        }
    }
    private sealed record Prepared(ForecastInput Input, EpochInfo? Epoch, long RecordedTodayTokens,
        BudgetAnchorResolution Resolution);
    private sealed record Computation(ForecastOutput Output, ForecastRevision Revision);
    private sealed record SelectionIdentity(ScopeKey Scope, long Host, ModeKey? Mode, ScenarioMode Scenario);
    private sealed record SettingsIdentity(ScopeKey Scope, long Host, ForecastOptions Options, string InputRevision);
    private sealed record BudgetIdentity(ScopeKey Scope, long Host, string? Epoch, DateOnly Date,
        BudgetAnchor? Anchor, bool Blocked, string? Note);
}
