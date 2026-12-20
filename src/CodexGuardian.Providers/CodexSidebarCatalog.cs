using System.Text.Json;

namespace CodexGuardian.Providers;

public sealed record CodexSavedProject(string Id, string Name, IReadOnlyList<string> RootPaths);
public sealed record PinnedChatGptConversation(string Id,string Title,DateTimeOffset? UpdatedAt);

public sealed class CodexSidebarCatalog
{
    private static readonly object ReadLock = new();
    private static CatalogRead? _lastRead;
    private sealed record CatalogRead(string Path, string? AccountId, DateTime ModifiedAt, long Length, CodexSidebarCatalog Catalog);
    private const int SharingViolation = unchecked((int)0x80070020);

    public IReadOnlyList<CodexSavedProject> Projects { get; private init; } = [];
    public DateTime ModifiedAt { get; private init; }
    public IReadOnlyList<string> PinnedThreadIds { get; private init; } = [];
    public bool HasPinnedState { get; private init; }
    public IReadOnlyList<PinnedChatGptConversation> ChatGptPinned { get; private init; } = [];
    private readonly Dictionary<string, string> _assignments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _rootHints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _projectAliases = new(StringComparer.Ordinal);
    private readonly HashSet<string> _projectless = new(StringComparer.Ordinal);

    public static CodexSidebarCatalog Read() => Read(CodexStateThreadTitleProvider.ResolveCodexHome());

    internal static CodexSidebarCatalog Read(string home)
    {
        var file = new FileInfo(Path.Combine(home, ".codex-global-state.json"));
        if (!file.Exists) return new();
        var authPath=Path.Combine(home,"auth.json");
        string? accountId=null;
        if(File.Exists(authPath))
        {
            using var auth=JsonDocument.Parse(ReadSharedText(authPath));
            if(auth.RootElement.TryGetProperty("tokens",out var tokens) && tokens.ValueKind==JsonValueKind.Object &&
                tokens.TryGetProperty("account_id",out var id) && id.ValueKind==JsonValueKind.String)accountId=id.GetString();
        }
        lock (ReadLock)
        {
            var previous = _lastRead is { } cached && cached.Path == file.FullName && cached.AccountId == accountId
                ? cached : null;
            if (previous is not null && previous.ModifiedAt == file.LastWriteTimeUtc && previous.Length == file.Length)
                return previous.Catalog;
            try
            {
                var catalog = Parse(ReadSharedText(file.FullName), file.LastWriteTimeUtc, accountId);
                _lastRead = new(file.FullName, accountId, file.LastWriteTimeUtc, file.Length, catalog);
                return catalog;
            }
            catch (IOException error) when (error.HResult == SharingViolation || error is FileNotFoundException)
            {
                return previous?.Catalog ?? new();
            }
            catch (JsonException)
            {
                // The Codex writer can leave an incomplete snapshot while it is replacing the file.
                return previous?.Catalog ?? new();
            }
        }
    }

    private static string ReadSharedText(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return reader.ReadToEnd();
    }

    public static CodexSidebarCatalog Parse(string json, DateTime modifiedAt = default,string? chatGptAccountId=null)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var order = Strings(root, "project-order");
        var projects = new List<CodexSavedProject>();
        if (root.TryGetProperty("local-projects", out var saved))
            foreach (var item in saved.EnumerateObject())
                projects.Add(new(item.Name, item.Value.GetProperty("name").GetString()!, Strings(item.Value, "rootPaths")));
        // Codex places newly saved projects ahead of the explicitly ordered projects.
        var catalog = new CodexSidebarCatalog
        {
            Projects = projects.OrderBy(project => Array.IndexOf(order, project.Id)).ToArray(),
            ModifiedAt = modifiedAt,
            PinnedThreadIds = Strings(root, "pinned-thread-ids"),
            HasPinnedState = root.TryGetProperty("pinned-thread-ids", out _),
            ChatGptPinned = ReadChatGptPinned(root,chatGptAccountId),
        };
        foreach (var id in Strings(root, "projectless-thread-ids")) catalog._projectless.Add(id);
        if (root.TryGetProperty("thread-project-assignments", out var assignments))
            foreach (var item in assignments.EnumerateObject())
                if (item.Value.TryGetProperty("projectKind", out var kind) && kind.GetString() == "local")
                    catalog._assignments[item.Name] = item.Value.GetProperty("projectId").GetString()!;
        if (root.TryGetProperty("thread-workspace-root-hints", out var hints))
            foreach (var item in hints.EnumerateObject())
                if (item.Value.ValueKind == JsonValueKind.String) catalog._rootHints[item.Name] = item.Value.GetString()!;
        if (root.TryGetProperty("app-server-project-id-by-legacy-project-id-by-host", out var aliases))
            foreach (var host in aliases.EnumerateObject().Where(host => host.Name.StartsWith("local:", StringComparison.Ordinal)))
                foreach (var item in host.Value.EnumerateObject()) catalog._projectAliases[item.Value.GetString()!] = item.Name;
        return catalog;
    }

    public IReadOnlyList<CodexThreadInfo> ApplyPinnedState(IReadOnlyList<CodexThreadInfo> threads)
    {
        if (!HasPinnedState) return threads;
        var pinned = PinnedThreadIds.ToHashSet(StringComparer.Ordinal);
        return threads.Select(thread => thread.IsPinned == pinned.Contains(thread.Id)
            ? thread : thread with { IsPinned = pinned.Contains(thread.Id) }).ToArray();
    }
    private static PinnedChatGptConversation[] ReadChatGptPinned(JsonElement root,string? accountId)
    {
        if(accountId is null || !root.TryGetProperty("electron-persisted-atom-state",out var atoms) ||
            !atoms.TryGetProperty("chatgpt-sidebar-state-v2",out var accounts) || !accounts.TryGetProperty(accountId,out var account) ||
            !account.TryGetProperty("pinnedConversations",out var pinned))return [];
        return pinned.EnumerateArray().Select(item=>item.GetProperty("conversation"))
            .Select(item=>new PinnedChatGptConversation(item.GetProperty("id").GetString()!,item.GetProperty("title").GetString()!,
                item.TryGetProperty("updatedAt",out var at) && at.TryGetDateTimeOffset(out var time) ? time : null)).ToArray();
    }

    public CodexSavedProject? ProjectFor(CodexThreadInfo thread)
    {
        if (_assignments.TryGetValue(thread.Id, out var assigned)) return Projects.FirstOrDefault(project => project.Id == assigned);
        if (_projectless.Contains(thread.Id)) return null;
        if (thread.ProjectId is { } id)
        {
            var canonical = _projectAliases.GetValueOrDefault(id, id);
            if (Projects.FirstOrDefault(project => project.Id == canonical) is { } project) return project;
        }
        var path = NormalizePath(_rootHints.GetValueOrDefault(thread.Id, thread.WorkingDirectory ?? ""));
        return Projects.SelectMany(project => project.RootPaths.Select(root => (Project: project, Path: NormalizePath(root))))
            .Where(item => path.Equals(item.Path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.Path.Length).Select(item => item.Project).FirstOrDefault();
    }

    private static string[] Strings(JsonElement root, string property) => root.TryGetProperty(property, out var values)
        ? values.EnumerateArray().Select(value => value.GetString()!).ToArray() : [];

    private static string NormalizePath(string path)
    {
        path = path.Replace('/', '\\').TrimEnd('\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }
}
