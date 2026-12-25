using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexGuardian.Providers;

internal static partial class CodexStateThreadTitleProvider
{
    private static readonly Dictionary<string,ThreadHistoryBase?> HistoryBases=new(StringComparer.Ordinal);
    private const int SqliteOk = 0;
    private const int SqliteRow = 100;
    private const int SqliteOpenReadOnly = 1;

    public static IReadOnlyDictionary<string, string> Read()
        => ReadThreads().ToDictionary(thread => thread.Id, thread => thread.Name, StringComparer.Ordinal);

    public static IReadOnlyList<CodexThreadInfo> ReadThreads()
    {
        var threads = new List<CodexThreadInfo>();
        var databasePath = Path.Combine(ResolveCodexHome(), "state_5.sqlite");
        if (!File.Exists(databasePath)) { CatalogCache.Close();return threads; }
        if(CatalogCache.TryRead(databasePath) is {} cached)return cached;

        nint database = 0;
        nint statement = 0;
        try
        {
            if (SqliteOpen(databasePath, out database, SqliteOpenReadOnly, 0) != SqliteOk || database == 0)
                return threads;
            const string query = "SELECT t.id, COALESCE(NULLIF(t.name, ''), NULLIF(t.title, '')), t.updated_at, t.source, t.archived, t.project_id, p.name, t.cwd, COALESCE(t.recency_at, t.updated_at), t.is_pinned, t.thread_source, t.rollout_path, t.name FROM threads t LEFT JOIN projects p ON p.id = t.project_id";
            if (SqlitePrepare(database, query, -1, out statement, 0) != SqliteOk || statement == 0)
                return threads;

            while (SqliteStep(statement) == SqliteRow)
            {
                var id = Marshal.PtrToStringUTF8(SqliteColumnText(statement, 0));
                var title = ThreadDisplayName.Resolve(Marshal.PtrToStringUTF8(SqliteColumnText(statement, 12)), Marshal.PtrToStringUTF8(SqliteColumnText(statement, 1)), Marshal.PtrToStringUTF8(SqliteColumnText(statement, 7)));
                var updatedAt = DateTimeOffset.FromUnixTimeSeconds(SqliteColumnInt64(statement, 2));
                var source = Marshal.PtrToStringUTF8(SqliteColumnText(statement, 3));
                var archived = SqliteColumnInt(statement, 4) != 0;
                var isSubagent=source?.StartsWith("{\"subagent\"", StringComparison.Ordinal)==true;
                // Unnamed child threads still carry usage that belongs to their parent.
                if (!string.IsNullOrWhiteSpace(id) && (!string.IsNullOrWhiteSpace(title) || isSubagent))
                    threads.Add(new(id, title??string.Empty, updatedAt, ReadParentThreadId(source), archived, isSubagent,
                        Marshal.PtrToStringUTF8(SqliteColumnText(statement, 5)),
                        Marshal.PtrToStringUTF8(SqliteColumnText(statement, 6)),
                        Marshal.PtrToStringUTF8(SqliteColumnText(statement, 7)),
                        DateTimeOffset.FromUnixTimeSeconds(SqliteColumnInt64(statement, 8)), SqliteColumnInt(statement, 9) != 0)
                    {HistoryBase=Marshal.PtrToStringUTF8(SqliteColumnText(statement,10))=="agent_forked_thread"
                        ? ReadHistoryBase(Marshal.PtrToStringUTF8(SqliteColumnText(statement,11))!) : null});
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            return threads;
        }
        finally
        {
            if (statement != 0)
            {
                var finalizeResult = SqliteFinalize(statement);
                GC.KeepAlive(finalizeResult);
            }
            if (database != 0)
            {
                var closeResult = SqliteClose(database);
                GC.KeepAlive(closeResult);
            }
        }
        return threads;
    }

    internal static IReadOnlyList<CodexThreadInfo> ReadPauseCandidates()
    {
        var path=Path.Combine(ResolveCodexHome(),"state_5.sqlite");
        if(!File.Exists(path))return [];
        nint database=0,statement=0;var result=new List<CodexThreadInfo>();
        try
        {
            if(SqliteOpen(path,out database,SqliteOpenReadOnly,0)!=SqliteOk)throw new IOException("Cannot read the local Codex task index.");
            const string sql="SELECT id, COALESCE(NULLIF(name,''),NULLIF(title,''),'Codex task') FROM threads ORDER BY updated_at DESC";
            if(SqlitePrepare(database,sql,-1,out statement,0)!=SqliteOk)throw new IOException("Cannot query the local Codex task index.");
            while(SqliteStep(statement)==SqliteRow)
                result.Add(new(Marshal.PtrToStringUTF8(SqliteColumnText(statement,0))!,Marshal.PtrToStringUTF8(SqliteColumnText(statement,1))!));
            return result;
        }
        finally
        {
            if(statement!=0){var code=SqliteFinalize(statement);GC.KeepAlive(code);}
            if(database!=0){var code=SqliteClose(database);GC.KeepAlive(code);}
        }
    }

    private static ThreadHistoryBase? ReadHistoryBase(string path)
    {
        lock(HistoryBases)
        {
            if(HistoryBases.TryGetValue(path,out var known))return known;
            // A fork can be moved to the archive while we read its first
            // line. Retry this one later, without losing the whole sidebar.
            try
            {
                var actual=File.Exists(path) ? path : path+".zst";
                if(!File.Exists(actual))return null;
                using var stream=new FileStream(actual,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var decompressed=actual.EndsWith(".zst",StringComparison.OrdinalIgnoreCase) ? new ZstdSharp.DecompressionStream(stream,leaveOpen:true) : null;
                using var reader=new StreamReader(decompressed is null ? stream : decompressed);
                if(reader.ReadLine() is not {Length:>0} line)return null;
                var result=ParseHistoryBase(line);
                HistoryBases[path]=result;
                return result;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
                or InvalidOperationException or KeyNotFoundException or FormatException or ZstdSharp.ZstdException){return null;}
        }
    }
    internal static ThreadHistoryBase? ParseHistoryBase(string line)
    {
        using var document=JsonDocument.Parse(line);
        if(!document.RootElement.GetProperty("payload").TryGetProperty("history_base",out var history))return null;
        return new(history.GetProperty("thread_id").GetString()!,history.GetProperty("end_ordinal_exclusive").GetInt64());
    }

    private static string? ReadParentThreadId(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || source[0] != '{') return null;
        try
        {
            using var document = JsonDocument.Parse(source);
            if (!document.RootElement.TryGetProperty("subagent", out var subagent) ||
                !subagent.TryGetProperty("thread_spawn", out var spawn) ||
                !spawn.TryGetProperty("parent_thread_id", out var parent) ||
                parent.ValueKind != JsonValueKind.String)
                return null;
            return parent.GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string ResolveCodexHome()
    {
        var configured = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured.Split(',')[0].Trim());
        var userProfile = Environment.GetEnvironmentVariable("USERPROFILE") ??
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, ".codex");
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_open_v2", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern int SqliteOpen(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        out nint database,
        int flags,
        nint virtualFileSystem);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_prepare_v2", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern int SqlitePrepare(
        nint database,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        int byteCount,
        out nint statement,
        nint tail);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_step")]
    private static extern int SqliteStep(nint statement);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_text")]
    private static extern nint SqliteColumnText(nint statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_int64")]
    private static extern long SqliteColumnInt64(nint statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_int")]
    private static extern int SqliteColumnInt(nint statement, int column);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_finalize")]
    private static extern int SqliteFinalize(nint statement);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_close")]
    private static extern int SqliteClose(nint database);
}
