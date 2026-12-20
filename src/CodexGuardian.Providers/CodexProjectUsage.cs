using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed record CodexTaskUsage(CodexThreadInfo Thread, string ProjectKey, string ProjectName, string ProjectPath,
    DateTimeOffset? LastActive, int CallCount, TokenUsageCounters Total, IReadOnlyList<TokenUsageModelSummary> Models) {public IReadOnlyList<TokenUsageRow> Rows {get;init;}=[]; public IReadOnlyList<TokenUsageRow> InheritedRows {get;init;}=[];}

public sealed record CodexProjectUsage(string Key, string Name, string Path, IReadOnlyList<CodexTaskUsage> Tasks,
    TokenUsageCounters Total, IReadOnlyList<TokenUsageModelSummary> Models)
{
    public int CallCount => Tasks.Sum(task => task.CallCount);
}

public sealed record CodexUsageIndex(IReadOnlyList<CodexTaskUsage> Tasks, IReadOnlyList<CodexProjectUsage> Projects)
{
    public static CodexUsageIndex Build(TokenUsageReport report, IReadOnlyList<CodexThreadInfo> threads, CodexSidebarCatalog catalog)
    {
        var byId = threads.ToDictionary(thread => thread.Id, StringComparer.Ordinal);
        // Resolve each session once. Keep archived root rows only for inherited fork history.
        var roots = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Root(string id)
        {
            HashSet<string>? visited = null;
            while (byId.TryGetValue(id, out var thread))
            {
                if (!thread.IsSubagent) return id;
                visited ??= new(StringComparer.Ordinal);
                if (!visited.Add(id) || string.IsNullOrEmpty(thread.ParentThreadId)) return null;
                id = thread.ParentThreadId;
            }
            return null;
        }

        var forks = threads.Any(thread => thread.HistoryBase is not null);
        var grouped = new Dictionary<string, List<TokenUsageRow>>(StringComparer.Ordinal);
        foreach (var row in report.Rows)
        {
            if (!roots.TryGetValue(row.SessionId, out var id))
                roots[row.SessionId] = id = Root(row.SessionId);
            if (id is null || (!forks && byId[id].IsArchived)) continue;
            if (!grouped.TryGetValue(id, out var members)) grouped[id] = members = [];
            members.Add(row);
        }
        var tasks = new List<CodexTaskUsage>();
        foreach (var thread in threads.Where(thread => !thread.IsSubagent && !thread.IsArchived))
        {
            grouped.Remove(thread.Id, out var rows);
            tasks.Add(CreateTask(thread, rows?.ToArray() ?? [], catalog.ProjectFor(thread)));
        }
        var pinnedOrder=catalog.PinnedThreadIds.Select((id,index)=>(id,index)).ToDictionary(item=>item.id,item=>item.index,StringComparer.Ordinal);
        var ordered = tasks.OrderByDescending(task => task.Thread.IsPinned)
            .ThenBy(task => pinnedOrder.GetValueOrDefault(task.Thread.Id,int.MaxValue))
            .ThenByDescending(task => task.Thread.RecencyAt ?? task.Thread.UpdatedAt).ToArray();
        var projects = catalog.Projects.Select(project =>
        {
            var members = ordered.Where(task => task.ProjectKey == project.Id).ToArray();
            return new CodexProjectUsage(project.Id, project.Name, string.Join(" · ", project.RootPaths), members,
                members.Aggregate(TokenUsageCounters.Empty, (sum, task) => sum + task.Total), MergeModels(members.SelectMany(task => task.Models)));
        }).ToArray();
        if (!forks) return new(ordered, projects);
        var ownTasks=ordered.ToDictionary(task=>task.Thread.Id,StringComparer.Ordinal);
        TokenUsageRow[] Inherited(CodexThreadInfo thread,HashSet<string> seen)
        {
            if(!seen.Add(thread.Id) || thread.HistoryBase is not {} history || !byId.TryGetValue(history.ThreadId,out var parent))return [];
            var parentRows=ownTasks.GetValueOrDefault(parent.Id)?.Rows ?? grouped.GetValueOrDefault(parent.Id) ?? [];
            // The fork references an ordinal prefix, not the parent's later calls.
            var prefix=parentRows.Where(row=>row.SessionId==parent.Id && row.RecordOrdinal is {} ordinal && ordinal<history.EndOrdinalExclusive).ToArray();
            var cutoff=prefix.Length==0 ? DateTimeOffset.MinValue : prefix.Max(row=>row.Timestamp);
            return Inherited(parent,seen).Concat(prefix).Concat(parentRows.Where(row=>row.SessionId!=parent.Id && row.Timestamp<=cutoff)).DistinctBy(row=>row.ResponseId).ToArray();
        }
        var displayTasks=ordered.Select(task=>task.Thread.HistoryBase is null ? task : task with
            {InheritedRows=Inherited(task.Thread,new(StringComparer.Ordinal)).ExceptBy(task.Rows.Select(row=>row.ResponseId),row=>row.ResponseId).ToArray()}).ToArray();
        // Inherited history is shown in the fork's details; aggregate totals retain only actual calls.
        var displayById=displayTasks.ToDictionary(task=>task.Thread.Id,StringComparer.Ordinal);
        return new(displayTasks,projects.Select(project=>project with {Tasks=project.Tasks.Select(task=>displayById[task.Thread.Id]).ToArray()}).ToArray());
    }

    public static IReadOnlyList<TokenUsageModelSummary> MergeModels(IEnumerable<TokenUsageModelSummary> models) => models.Where(model=>ModelIdentity.IsUserFacing(model.Model))
        .GroupBy(model => model.Model, StringComparer.Ordinal)
        .Select(group => new TokenUsageModelSummary(group.Key,
            string.Join(", ", group.SelectMany(model => model.Efforts.Split(", ", StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal)),
            group.Aggregate(TokenUsageCounters.Empty, (sum, model) => sum + model.Total)))
        .OrderByDescending(model => model.Total.TotalTokens).ToArray();

    private static CodexTaskUsage CreateTask(CodexThreadInfo thread, TokenUsageRow[] rows, CodexSavedProject? project)
    {
        var total = TokenUsageReport.Sum(rows);
        var models = rows.GroupBy(row => row.Model, StringComparer.Ordinal).Select(group => new TokenUsageModelSummary(group.Key,
            string.Join(", ", group.Select(row => row.Effort).Distinct(StringComparer.Ordinal)),
            TokenUsageReport.Sum(group))).OrderByDescending(model => model.Total.TotalTokens).ToArray();
        return new(thread, project?.Id ?? "", project?.Name ?? "", thread.WorkingDirectory ?? "", rows.Length > 0 ? rows[0].Timestamp : thread.UpdatedAt, rows.Length, total, models){Rows=rows};
    }
}
