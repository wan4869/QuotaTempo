using System.Text.Json;

namespace CodexGuardian.Providers;

public sealed record CodexThreadInfo(
    string Id,
    string Name,
    DateTimeOffset? UpdatedAt = null,
    string? ParentThreadId = null,
    bool IsArchived = false,
    bool IsSubagent = false,
    string? ProjectId = null,
    string? ProjectName = null,
    string? WorkingDirectory = null,
    DateTimeOffset? RecencyAt = null,
    bool IsPinned = false)
{
    public ThreadHistoryBase? HistoryBase {get;init;}
    public bool ExpectedActive {get;init;}
}

public sealed record ThreadHistoryBase(string ThreadId,long EndOrdinalExclusive);

public sealed class CodexThreadTitleProvider
{
    public static void CloseIndex()=>CodexStateThreadTitleProvider.CatalogCache.Close();
    private static readonly string[] SourceKinds =
    [
        "cli", "vscode", "exec", "appServer", "subAgent", "subAgentReview", "subAgentCompact",
        "subAgentThreadSpawn", "subAgentOther", "unknown",
    ];
    private IReadOnlyList<CodexThreadInfo> _cache = [];
    private DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(CancellationToken cancellationToken = default)
        => (await ReadThreadsAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(thread => thread.Id, thread => thread.Name, StringComparer.Ordinal);

    public async Task<IReadOnlyList<CodexThreadInfo>> ReadThreadsAsync(CancellationToken cancellationToken = default)
    {
        var catalog = CodexSidebarCatalog.ReadSettings(CodexStateThreadTitleProvider.ResolveCodexHome());
        var localThreads = catalog.ApplyPinnedState(CodexStateThreadTitleProvider.ReadThreads());
        if (localThreads.Count > 0)
        {
            if(!localThreads.SequenceEqual(_cache)) _cache = localThreads;
            _cachedAt = DateTimeOffset.UtcNow;
            return _cache;
        }
        if (DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromMinutes(2)) return _cache;
        var activePage = await ReadPageAsync(false, cancellationToken).ConfigureAwait(false);
        var archivedPage = await ReadPageAsync(true, cancellationToken).ConfigureAwait(false);
        var names = new Dictionary<string, CodexThreadInfo>(StringComparer.Ordinal);
        foreach (var pair in archivedPage) names[pair.Key] = new(pair.Key, pair.Value, IsArchived: true);
        foreach (var pair in activePage) names[pair.Key] = new(pair.Key, pair.Value);
        if (names.Count == 0) return _cache;
        _cache = catalog.ApplyPinnedState(names.Values.ToArray());
        _cachedAt = DateTimeOffset.UtcNow;
        return _cache;
    }

    private static async Task<IReadOnlyDictionary<string, string>> ReadPageAsync(
        bool archived,
        CancellationToken cancellationToken)
    {
        var response = await CodexAppServerQuotaProbe.RequestAsync(
            "thread/list",
            new
            {
                limit = 1000,
                sortKey = "updated_at",
                sortDirection = "desc",
                archived,
                useStateDbOnly = true,
                sourceKinds = SourceKinds,
            },
            TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);
        return response is null
            ? new Dictionary<string, string>()
            : AppServerThreadTitleParser.Parse(response);
    }
}

public static class AppServerThreadTitleParser
{
    public static IReadOnlyDictionary<string, string> Parse(string response)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(response);
            var root = document.RootElement;
            if (!root.TryGetProperty("result", out var result) ||
                !result.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array)
                return names;

            var threads = data.EnumerateArray()
                .Select(thread => new ThreadNameRecord(
                    ReadString(thread, "id"),
                    ReadString(thread, "sessionId"),
                    ReadString(thread, "name")))
                .Where(thread => !string.IsNullOrWhiteSpace(thread.Id))
                .ToArray();
            foreach (var thread in threads.Where(thread => !string.IsNullOrWhiteSpace(thread.Name)))
            {
                names[thread.Id!] = ThreadDisplayName.SingleLine(thread.Name!);
                if (string.Equals(thread.Id, thread.SessionId, StringComparison.Ordinal))
                    names[thread.SessionId!] = names[thread.Id!];
            }
            foreach (var thread in threads.Where(thread => !names.ContainsKey(thread.Id!)))
            {
                if (thread.SessionId is not null && names.TryGetValue(thread.SessionId, out var rootName))
                    names[thread.Id!] = rootName;
            }
        }
        catch (JsonException)
        {
            return names;
        }
        return names;
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private sealed record ThreadNameRecord(string? Id, string? SessionId, string? Name);
}

