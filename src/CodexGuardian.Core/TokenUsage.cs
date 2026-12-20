namespace CodexGuardian.Core;

public sealed record TokenUsageCounters(
    long InputTokens,
    long CachedInputTokens,
    long CacheWriteInputTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    long TotalTokens)
{
    public static TokenUsageCounters Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public static TokenUsageCounters operator +(TokenUsageCounters left, TokenUsageCounters right) => new(
        left.InputTokens + right.InputTokens,
        left.CachedInputTokens + right.CachedInputTokens,
        left.CacheWriteInputTokens + right.CacheWriteInputTokens,
        left.OutputTokens + right.OutputTokens,
        left.ReasoningOutputTokens + right.ReasoningOutputTokens,
        left.TotalTokens + right.TotalTokens);
}

public sealed record TokenUsageRow(
    DateTimeOffset Timestamp,
    string SessionId,
    string TaskLabel,
    string Model,
    string Effort,
    string ResponseId,
    TokenUsageCounters Usage,
    string? TurnId = null)
{
    public long? RecordOrdinal {get;init;}
    public long? InputContextTokens {get;init;}
    public long? ModelContextWindow {get;init;}
    public string? RootTurnId {get;init;}
    public string? ServiceTier {get;init;}
    public string? RequestedModel {get;init;}
    public string? ReturnedModel {get;init;}
}

public sealed record ModelSelection(string SessionId,string Model,string Effort,DateTimeOffset At)
{
    public string? ServiceTier {get;init;}
}

public sealed record TokenUsageSessionSummary(
    string SessionId,
    string TaskLabel,
    DateTimeOffset LastActive,
    IReadOnlyList<TokenUsageRow> Responses,
    TokenUsageCounters Total,
    string Models,
    string Efforts);

public sealed record TokenUsageModelSummary(
    string Model,
    string Efforts,
    TokenUsageCounters Total);

public sealed record TokenUsageTaskSummary(
    string Name,
    DateTimeOffset LastActive,
    int CallCount,
    TokenUsageCounters Total,
    IReadOnlyList<TokenUsageModelSummary> Models);

public sealed class TokenUsageReport
{
    private readonly IReadOnlyDictionary<string,string>? _displayNames;
    public TokenUsageReport(IReadOnlyList<TokenUsageRow> rows) : this(rows,null,null) { }

    // A dashboard is a named view of the exact same records. Resolve labels at
    // the few display/export sites, without cloning and sorting every response.
    public TokenUsageReport WithDisplayNames(IReadOnlyDictionary<string,string> names) =>
        new(RecordedRows,this,names);

    public string LabelFor(TokenUsageRow row)=>_displayNames?.GetValueOrDefault(row.SessionId)??row.TaskLabel;
    public string LabelFor(string session,string fallback)=>_displayNames?.GetValueOrDefault(session)??fallback;

    private TokenUsageReport(IReadOnlyList<TokenUsageRow> rows,TokenUsageReport? ordered,IReadOnlyDictionary<string,string>? names)
    {
        _displayNames=names;
        RecordedRows=rows;
        Rows = ordered?.Rows ?? NativeLedger.Order(rows) ?? rows.Select(row=>
        {
            var model=ModelIdentity.Normalize(row.Model);
            return model==row.Model ? row : row with {Model=model};
        }).Where(row=>ModelIdentity.IsUserFacing(row.Model)).OrderByDescending(row => row.Timestamp).ToArray();
        Total = ordered?.Total ?? Sum(Rows);
        _sessions = new(() => Rows
            .GroupBy(row => row.SessionId, StringComparer.Ordinal)
            .Select(group =>
            {
                var responses = group.ToArray(); // Rows already have stable, newest-first ordering.
                return new TokenUsageSessionSummary(
                    group.Key,
                    LabelFor(responses[0]),
                    responses[0].Timestamp,
                    responses,
                    Sum(responses),
                    string.Join(", ", responses.Select(row => row.Model).Distinct(StringComparer.Ordinal)),
                    string.Join(", ", responses.Select(row => row.Effort).Distinct(StringComparer.Ordinal)));
            })
            .ToArray());
        _tasks = new(() => Rows
            .GroupBy(row => LabelFor(row), StringComparer.Ordinal)
            .Select(group =>
            {
                var materialized = group.ToArray();
                var models = materialized
                    .GroupBy(row => row.Model, StringComparer.Ordinal)
                    .Select(modelRows => new TokenUsageModelSummary(
                        modelRows.Key,
                        string.Join(", ", modelRows.Select(row => row.Effort).Distinct(StringComparer.Ordinal)),
                        Sum(modelRows)))
                    .OrderByDescending(model => model.Total.TotalTokens)
                    .ToArray();
                return new TokenUsageTaskSummary(
                    group.Key,
                    materialized[0].Timestamp,
                    materialized.Length,
                    Sum(materialized),
                    models);
            })
            .OrderByDescending(task => task.Total.TotalTokens)
            .ToArray());
    }

    public IReadOnlyList<TokenUsageRow> RecordedRows { get; }
    public IReadOnlyList<TokenUsageRow> Rows { get; }
    public TokenUsageCounters Total { get; }
    private readonly Lazy<IReadOnlyList<TokenUsageSessionSummary>> _sessions;
    public IReadOnlyList<TokenUsageSessionSummary> Sessions => _sessions.Value;
    private readonly Lazy<IReadOnlyList<TokenUsageTaskSummary>> _tasks;
    public IReadOnlyList<TokenUsageTaskSummary> Tasks => _tasks.Value;
    public double CacheHitPercent => Total.InputTokens == 0
        ? 0
        : Total.CachedInputTokens * 100d / Total.InputTokens;

    public static TokenUsageCounters Sum(IEnumerable<TokenUsageRow> rows)
    {
        long input=0,cached=0,written=0,output=0,reasoning=0,total=0;
        foreach(var row in rows)
        {
            var usage=row.Usage;
            input+=usage.InputTokens;cached+=usage.CachedInputTokens;written+=usage.CacheWriteInputTokens;
            output+=usage.OutputTokens;reasoning+=usage.ReasoningOutputTokens;total+=usage.TotalTokens;
        }
        return new(input,cached,written,output,reasoning,total);
    }

    public TokenUsageCounters ForLocalDate(DateOnly date) => Sum(Rows
        .Where(row => DateOnly.FromDateTime(row.Timestamp.LocalDateTime) == date));

    public TokenUsageReport WithThreadNames(IReadOnlyDictionary<string, string> names) => new(
        Rows.Select(row => names.TryGetValue(row.SessionId, out var name) && !string.IsNullOrWhiteSpace(name)
                ? row with { TaskLabel = name }
                : row)
            .ToArray());
}
