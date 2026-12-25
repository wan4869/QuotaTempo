using System.Text.Json;

namespace CodexGuardian.Providers;

public sealed record CodexSavedProject(string Id, string Name, IReadOnlyList<string> RootPaths);
public sealed record PinnedChatGptConversation(string Id,string Title,DateTimeOffset? UpdatedAt);

public sealed class CodexSidebarCatalog
{
    private static readonly object ReadLock = new();
    private static CatalogRead? _lastRead;
    private static readonly CodexSidebarCatalog EmptySettings=new();
    private sealed record CatalogRead(string Path, string? AccountId, DateTime ModifiedAt, long Length, CodexSidebarCatalog Catalog);
    private sealed record ProjectLabel(string Id,string Name);
    private static (string Home,CodexSavedProject[] Projects)? _latest;
    private bool _migrated;
    private bool _modern;
    public bool UsingSavedProjects {get;private set;}
    public IReadOnlyList<CodexSavedProject> Projects { get; private set; } = [];
    public DateTime ModifiedAt { get; private init; }
    public IReadOnlyList<string> PinnedThreadIds { get; private init; } = [];
    public bool HasPinnedState { get; private init; }
    public IReadOnlyList<PinnedChatGptConversation> ChatGptPinned { get; private init; } = [];
    private Dictionary<string, string> _assignments = new(StringComparer.Ordinal);
    private Dictionary<string, string> _rootHints = new(StringComparer.Ordinal);
    private Dictionary<string, string> _projectAliases = new(StringComparer.Ordinal);
    private HashSet<string> _projectless = new(StringComparer.Ordinal);

    public static CodexSidebarCatalog Read()
    {
        var home=CodexStateThreadTitleProvider.ResolveCodexHome();
        return Read(home,PanelCache.FileFor(home,"project-list"));
    }

    internal static CodexSidebarCatalog Read(string home,string? cachePath=null)
    {
        lock(ReadLock)
        {
            var legacy=ReadSettings(home);
            var projects=CodexStateThreadTitleProvider.ReadProjects(home);
            var previous=_latest is {} last && last.Home==home ? last.Projects : null;
            // Before migration a legacy workspace may have an unused empty
            // projects table. Once migrated, even zero rows supersede JSON.
            if(projects is not null && (projects.Length>0 || legacy._migrated || previous is not null ||
                legacy.Projects.Count==0 || File.Exists(cachePath)))
            {
                if(previous is null || !SameProjects(previous,projects))
                {
                    _latest=(home,projects);
                    if(cachePath is not null)
                        PanelCache.Write(cachePath,projects.Select(x=>new ProjectLabel(x.Id,x.Name)).ToArray());
                }
                return legacy.WithProjects(projects,false);
            }
            if(previous is not null)return legacy.WithProjects(previous,true);
            if(cachePath is not null && PanelCache.Read<ProjectLabel[]>(cachePath) is {} labels &&
               labels.Select(x=>x?.Id).Distinct(StringComparer.Ordinal).Count()==labels.Length &&
               labels.All(x=>x is not null && !string.IsNullOrWhiteSpace(x.Id) && !string.IsNullOrWhiteSpace(x.Name)))
                return legacy.WithProjects(labels.Select(x=>new CodexSavedProject(x.Id,x.Name,[])).ToArray(),true);
            return legacy._migrated ? legacy.WithProjects([],true) : legacy;
        }
    }

    private CodexSidebarCatalog WithProjects(CodexSavedProject[] projects,bool cached)
    {
        // Settings dictionaries are immutable after parsing. Never mutate
        // the previously published catalog when SQLite changes by itself.
        var result=(CodexSidebarCatalog)MemberwiseClone();
        result.Projects=projects;
        result._modern=true;
        result.UsingSavedProjects=cached || UsingSavedProjects;
        return result;
    }

    private static bool SameProjects(IReadOnlyList<CodexSavedProject> left,IReadOnlyList<CodexSavedProject> right) =>
        left.Count==right.Count && left.Zip(right).All(pair=>pair.First.Id==pair.Second.Id &&
            pair.First.Name==pair.Second.Name && pair.First.RootPaths.SequenceEqual(pair.Second.RootPaths));

    public bool Matches(CodexSidebarCatalog other) =>
        ReferenceEquals(this,other) || (_modern==other._modern && UsingSavedProjects==other.UsingSavedProjects &&
        SameProjects(Projects,other.Projects) && (ReferenceEquals(_assignments,other._assignments) ||
        (PinnedThreadIds.SequenceEqual(other.PinnedThreadIds) && ChatGptPinned.SequenceEqual(other.ChatGptPinned) &&
         _projectless.SetEquals(other._projectless) && SameMap(_assignments,other._assignments) &&
         SameMap(_projectAliases,other._projectAliases) && SameMap(_rootHints,other._rootHints))));

    private static bool SameMap(Dictionary<string,string> a,Dictionary<string,string> b)=>
        a.Count==b.Count && a.All(x=>b.TryGetValue(x.Key,out var value) && value==x.Value);

    private sealed record Membership(string Path,CodexSidebarCatalog Legacy,Dictionary<string,string> Values,CodexSidebarCatalog Catalog);
    private static Membership? _membership;

    internal static CodexSidebarCatalog ReadSettings(string home)
    {
        lock(ReadLock)
        {
            var legacy=ReadLegacySettings(home);
            var path=Path.Combine(home,".codex-global-state.sqlite");
            if(!File.Exists(path))return legacy;
            var previous=_membership is {} last && last.Path==path && ReferenceEquals(last.Legacy,legacy)
                ? last : null;
            var values=CodexStateThreadTitleProvider.ReadProjectSettings(path);
            if(values is not null)
            {
                if(!values.ContainsKey("thread-project-assignments") &&
                   !values.ContainsKey("app-server-project-id-by-legacy-project-id-by-host"))return legacy;
                if(previous is {} saved && SameMap(values,saved.Values))return saved.Catalog;
                try
                {
                    var json=JsonSerializer.Serialize(values.ToDictionary(p=>p.Key,p=>JsonSerializer.Deserialize<JsonElement>(p.Value)));
                    var latest=Parse(json,legacy.ModifiedAt);
                    var result=new CodexSidebarCatalog
                    {
                        Projects=legacy.Projects,ModifiedAt=legacy.ModifiedAt,_migrated=legacy._migrated,
                        ChatGptPinned=legacy.ChatGptPinned,HasPinnedState=latest.HasPinnedState || legacy.HasPinnedState,
                        PinnedThreadIds=latest.HasPinnedState ? latest.PinnedThreadIds : legacy.PinnedThreadIds,
                        _assignments=latest._assignments,_projectAliases=latest._projectAliases,
                        _rootHints=values.ContainsKey("thread-workspace-root-hints") ? latest._rootHints : legacy._rootHints,
                        _projectless=latest._projectless
                    };
                    _membership=new(path,legacy,values,result);
                    return result;
                }
                catch(Exception e) when(e is JsonException or InvalidOperationException or KeyNotFoundException) { }
            }
            var fallback=(CodexSidebarCatalog)(previous?.Catalog ?? legacy).MemberwiseClone();
            fallback.UsingSavedProjects=true;
            return fallback;
        }
    }

    private static CodexSidebarCatalog ReadLegacySettings(string home)
    {
        lock(ReadLock)
        {
            var file=new FileInfo(Path.Combine(home,".codex-global-state.json"));
            var previous=_lastRead is {} cached && cached.Path==file.FullName ? cached : null;
            try
            {
                var authPath=Path.Combine(home,"auth.json");
                string? accountId=null;
                if(File.Exists(authPath))
                {
                    using var auth=JsonDocument.Parse(ReadSharedText(authPath));
                    if(auth.RootElement.TryGetProperty("tokens",out var tokens) && tokens.ValueKind==JsonValueKind.Object &&
                        tokens.TryGetProperty("account_id",out var id) && id.ValueKind==JsonValueKind.String)accountId=id.GetString();
                }
                if(previous?.AccountId!=accountId)previous=null;
                if(!file.Exists)return previous?.Catalog ?? EmptySettings;
                if(previous is not null && previous.ModifiedAt==file.LastWriteTimeUtc && previous.Length==file.Length)
                    return previous.Catalog;
                var catalog=Parse(ReadSharedText(file.FullName),file.LastWriteTimeUtc,accountId);
                _lastRead=new(file.FullName,accountId,file.LastWriteTimeUtc,file.Length,catalog);
                return catalog;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                return previous?.Catalog ?? EmptySettings;
            }
        }
    }

    public IReadOnlyList<CodexThreadInfo> ReadLocalThreads() =>
        ApplyPinnedState(CodexStateThreadTitleProvider.ReadThreads());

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
        catalog._migrated=root.EnumerateObject().Any(prop=>
            prop.Name.StartsWith("electron-owner-value:app-server-projects-migration-by-host:",StringComparison.Ordinal) &&
            prop.Value.ValueKind==JsonValueKind.Object && prop.Value.EnumerateObject().Any(host=>
                host.Name.StartsWith("local:",StringComparison.Ordinal) && host.Value.ValueKind==JsonValueKind.Object &&
                host.Value.TryGetProperty("projectsMigrated",out var done) && done.ValueKind==JsonValueKind.True));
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
                foreach (var item in host.Value.EnumerateObject()) if(item.Value.ValueKind==JsonValueKind.String)
                {
                    var modern=item.Value.GetString()!;
                    catalog._projectAliases[modern]=item.Name;
                    catalog._projectAliases[item.Name]=modern;
                }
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
        CodexSavedProject? Find(string key)=>Projects.FirstOrDefault(project=>project.Id==key) ??
            (_projectAliases.TryGetValue(key,out var alias) ? Projects.FirstOrDefault(project=>project.Id==alias) : null);
        if(_modern && !string.IsNullOrEmpty(thread.ProjectId))return Find(thread.ProjectId);
        if (_assignments.TryGetValue(thread.Id, out var assigned)) return Find(assigned);
        if (_projectless.Contains(thread.Id)) return null;
        if(thread.ProjectId is {} id && Find(id) is {} project)return project;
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
