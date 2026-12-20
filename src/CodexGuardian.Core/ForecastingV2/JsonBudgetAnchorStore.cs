using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CodexGuardian.Core.ForecastingV2;

// Instantiate once per application process. The caller supplies an explicitly authorized path.
// Associations are appended, including metadata/epoch aliases; an old as-of association remains
// available. This is a local single-process store, not a multi-process transaction service.
public sealed class JsonBudgetAnchorStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _path;
    private readonly List<BudgetAnchor> _anchors = new();

    public JsonBudgetAnchorStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        if (!File.Exists(_path)) return;
        using var stream = File.OpenRead(_path);
        var data = JsonSerializer.Deserialize<BudgetAnchor[]>(stream)
            ?? throw new InvalidDataException("预算基准文件为空或损坏；不能静默重建基准清除历史超额。");
        var seen = new HashSet<BudgetAnchor>();
        foreach (var anchor in data)
        {
            if (!Valid(anchor)) throw new InvalidDataException("预算基准包含无效身份、额度、日期或可见时间。");
            if (seen.Add(anchor)) _anchors.Add(anchor);
        }
    }

    // Compatibility lookup of an exact identity only. Live integrations should call Resolve.
    public BudgetAnchor? Find(ScopeKey scope, string epoch, DateOnly date) =>
        Find(scope, epoch, date, DateTimeOffset.MaxValue);

    public BudgetAnchor? Find(ScopeKey scope, string epoch, DateOnly date, DateTimeOffset decisionAt)
    {
        lock (_gate)
        {
            var found = _anchors.Where(a => a.Scope == scope && a.Epoch == epoch &&
                a.LocalDate == date && Visible(a, decisionAt)).ToArray();
            return ExactFirst(found);
        }
    }

    // Read-only; only RememberFirst writes, so the host can guard that write with its latest
    // account/refresh ticket. A returned alias preserves the entire financial baseline.
    public BudgetAnchorResolution Resolve(ScopeKey scope, EpochInfo epoch, DateOnly localDate,
        DateTimeOffset decisionAt)
    {
        lock (_gate) return ResolveCandidates(_anchors, scope, epoch, localDate, decisionAt);
    }

    /// <summary>
    /// Pure, as-of identity resolution; usable by Core and validation without any file I/O.
    /// A newly observed boundary at/before the old baseline can be a late re-identification.
    /// A confirmed later boundary excludes earlier baselines from the current segment.
    /// Different official deadlines are different windows. Missing/conflicting association
    /// evidence blocks a replacement; it never silently erases a financial baseline.
    /// </summary>
    public static BudgetAnchorResolution ResolveCandidates(IEnumerable<BudgetAnchor> candidates,
        ScopeKey scope, EpochInfo epoch, DateOnly localDate, DateTimeOffset decisionAt)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(epoch);
        if (string.IsNullOrWhiteSpace(scope.Account) || string.IsNullOrWhiteSpace(scope.Bucket) ||
            string.IsNullOrWhiteSpace(epoch.Key) || epoch.Latest.Scope != scope ||
            epoch.Latest.ResetsAt != epoch.Deadline || epoch.Latest.ObservedAt > decisionAt ||
            epoch.Latest.AvailableAt > decisionAt || epoch.StartedAt > epoch.Latest.ObservedAt ||
            localDate != BeijingClock.Date(decisionAt))
            return Block("预算身份所需的账号、官方窗口、已知边界或北京时间日期不一致。");

        // Filter availability BEFORE examining content. A future alias/conflict cannot
        // change a past decision. Legacy null means the exact identity known at CreatedAt.
        var visible = candidates.Where(a => a is not null && a.Scope == scope &&
            a.LocalDate == localDate && Visible(a, decisionAt)).ToArray();
        if (visible.Length == 0) return New("该账号、额度桶与北京时间日期尚无可见冻结基准。");
        if (visible.Any(a => !Valid(a))) return Block("已有预算基准字段无效；需修复记录，不能自动清空或重建。");

        var families = visible.GroupBy(FinancialKey).Select(g => new AnchorFamily(g.ToArray())).ToArray();
        var boundary = epoch.StartedAt;
        // EvidenceBuilder emits a new key for a real new segment. Reusing an exact key
        // on both sides would let RememberFirst and the new segment disagree forever.
        if (boundary is { } after && visible.Any(a => a.Epoch == epoch.Key && a.CreatedAt < after))
            return Block("同一预算键同时位于新恢复边界之前；周期身份冲突，不能用同一键重建额度。");

        var relevant = families.Where(f =>
                (f.Versions.Any(a => a.Epoch == epoch.Key) || f.Deadlines.Count == 0 ||
                    f.Deadlines.Contains(epoch.Deadline)) &&
                (boundary is null || f.CreatedAt >= boundary.Value)).ToArray();
        if (relevant.Length == 0)
            return New("官方窗口已改变，或当前已确认恢复边界晚于旧基准；可以为新段建立基准。");
        if (relevant.Any(f => f.Deadlines.Count > 1))
            return Block("同一财务基准存在冲突的官方重置时刻；不能推定其属于当前段。");
        if (relevant.Any(f => f.Deadlines.Count == 1 && f.Deadlines[0] != epoch.Deadline))
            return Block("同一预算键的官方重置时刻与当前段不符。");
        if (relevant.Any(f => f.Deadlines.Count == 0 && !f.Versions.Any(a => a.Epoch == epoch.Key)))
            return Block("旧基准缺少官方重置时刻且周期键已改变；无法证明只是晚到记录，暂不重建。");
        if (relevant.Length > 1)
            return Block("当前已知段内存在多份不同金额或创建时点的冻结基准；需保留并核对，不能自动择新。");

        var family = relevant[0];
        var exact = family.Versions.Where(a => a.Epoch == epoch.Key).ToArray();
        if (exact.Length == 0 && boundary is null)
            return Block("周期键改变但恢复边界未知；不能把旧基准映射到未经确认的新段。");
        var source = (exact.Length > 0 ? exact : family.Versions)
            .OrderByDescending(KnownAt).ThenByDescending(a => a.OfficialDeadline.HasValue).First();
        if (source.OfficialDeadline == epoch.Deadline && source.Epoch == epoch.Key)
            return new(source, false, false, false, null);

        var alias = source with { Epoch = epoch.Key, OfficialDeadline = epoch.Deadline,
            IdentityKnownAt = decisionAt };
        return new(alias, true, false, false, exact.Length == 0
            ? "晚到观测修正周期归属；沿用原预算金额和创建时点，新的归属仅从本次可见时起生效。"
            : "为原冻结基准补记已确认的官方窗口；原金额和创建时点保持不变，旧版本仍保留。");
    }

    // First financial baseline wins. Metadata-only versions append instead of overwriting.
    // The caller must hold its current account/refresh gate during this short local write.
    public BudgetAnchor RememberFirst(BudgetAnchor candidate)
    {
        if (!Valid(candidate)) throw new ArgumentException("无效预算基准。", nameof(candidate));
        lock (_gate)
        {
            var key = BudgetAnchorIdentity.Key(candidate);
            var previous = _anchors.Where(a => BudgetAnchorIdentity.Key(a) == key).ToArray();
            var first = ExactFirst(previous);
            if (first is not null)
            {
                if (FinancialKey(first) != FinancialKey(candidate)) return first;
                if (first.OfficialDeadline is { } deadline && candidate.OfficialDeadline is { } proposed && deadline != proposed)
                    throw new InvalidDataException("不能更改已有预算身份的官方重置时刻。");
                if (first.OfficialDeadline is not null || candidate.OfficialDeadline is null) return first;
                if (KnownAt(candidate) < KnownAt(first))
                    throw new InvalidDataException("新的预算身份元数据不能倒写到原记录的可见时间之前。");
                candidate = first with { OfficialDeadline = candidate.OfficialDeadline,
                    IdentityKnownAt = KnownAt(candidate) };
            }
            var directory = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(directory);
            var pending = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, _anchors.Append(candidate), WriteOptions);
                File.Move(pending, _path, true);
                _anchors.Add(candidate);
            }
            finally { if (File.Exists(pending)) File.Delete(pending); }
            return candidate;
        }
    }

    private static BudgetAnchor? ExactFirst(IReadOnlyList<BudgetAnchor> versions)
    {
        if (versions.Count == 0) return null;
        if (versions.Select(FinancialKey).Distinct().Count() > 1 ||
            versions.Where(a => a.OfficialDeadline is not null).Select(a => a.OfficialDeadline).Distinct().Count() > 1)
            throw new InvalidDataException("同一预算键存在冲突基准；不能静默覆盖已有金额。");
        return versions.OrderByDescending(KnownAt).ThenByDescending(a => a.OfficialDeadline.HasValue).First();
    }

    private static (DateTimeOffset CreatedAt, double AllowancePoints, string ForecastRevision) FinancialKey(BudgetAnchor a) =>
        (a.CreatedAt, a.AllowancePoints, a.ForecastRevision);
    private static DateTimeOffset KnownAt(BudgetAnchor a) => a.IdentityKnownAt ?? a.CreatedAt;
    private static bool Visible(BudgetAnchor a, DateTimeOffset at) => a.CreatedAt <= at && KnownAt(a) <= at;
    private static bool Valid(BudgetAnchor? a) => a is not null && a.Scope is not null &&
        !string.IsNullOrWhiteSpace(a.Scope.Account) && !string.IsNullOrWhiteSpace(a.Scope.Bucket) &&
        !string.IsNullOrWhiteSpace(a.Epoch) && a.ForecastRevision is not null &&
        double.IsFinite(a.AllowancePoints) && a.AllowancePoints >= 0 &&
        BeijingClock.Date(a.CreatedAt) == a.LocalDate && KnownAt(a) >= a.CreatedAt &&
        (a.OfficialDeadline is null || a.OfficialDeadline > a.CreatedAt);
    private static BudgetAnchorResolution Block(string note) => new(null, false, false, true, note);
    private static BudgetAnchorResolution New(string note) => new(null, false, true, false, note);

    private sealed class AnchorFamily
    {
        public AnchorFamily(BudgetAnchor[] versions)
        {
            Versions = versions;
            CreatedAt = versions[0].CreatedAt;
            Deadlines = versions.Where(a => a.OfficialDeadline is not null)
                .Select(a => a.OfficialDeadline!.Value).Distinct().ToArray();
        }
        public BudgetAnchor[] Versions { get; }
        public DateTimeOffset CreatedAt { get; }
        public IReadOnlyList<DateTimeOffset> Deadlines { get; }
    }
}
