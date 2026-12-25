using System.Runtime.InteropServices;

namespace CodexGuardian.Providers;

internal static partial class CodexStateThreadTitleProvider
{
    // Read the project list independently of threads. An empty project has
    // no row in the thread join, and an empty result is a valid deletion.
    internal static CodexSavedProject[]? ReadProjects(string home)
    {
        var path=Path.Combine(home,"state_5.sqlite");
        if(!File.Exists(path))return null;
        nint db=0,statement=0;
        try
        {
            if(SqliteOpen(path,out db,SqliteOpenReadOnly,0)!=SqliteOk || db==0)return null;
            const string sql="""
                SELECT p.id,p.name,r.path FROM projects p
                LEFT JOIN project_roots r ON r.project_id=p.id
                ORDER BY p.position,p.id,r.position
                """;
            if(SqlitePrepare(db,sql,-1,out statement,0)!=SqliteOk || statement==0)return null;
            var projects=new List<CodexSavedProject>();
            var roots=new List<string>();
            int status;
            while((status=SqliteStep(statement))==SqliteRow)
            {
                var id=Marshal.PtrToStringUTF8(SqliteColumnText(statement,0));
                var name=Marshal.PtrToStringUTF8(SqliteColumnText(statement,1));
                if(string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))return null;
                if(projects.Count==0 || projects[^1].Id!=id)
                {
                    roots=[];
                    projects.Add(new(id,name,roots));
                }
                var pathValue=Marshal.PtrToStringUTF8(SqliteColumnText(statement,2));
                if(!string.IsNullOrWhiteSpace(pathValue))roots.Add(pathValue);
            }
            return status==101 ? projects.ToArray() : null;
        }
        catch(Exception error) when(error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return null; }
        finally
        {
            if(statement!=0)_=SqliteFinalize(statement);
            if(db!=0)_=SqliteClose(db);
        }
    }
    // Newer Codex versions still keep project membership in settings, even
    // when threads.project_id is null and the working directory is unrelated.
    internal static Dictionary<string,string>? ReadProjectSettings(string path)
    {
        nint db=0,statement=0;
        try
        {
            if(SqliteOpen(path,out db,SqliteOpenReadOnly,0)!=SqliteOk || db==0)return null;
            const string sql="""
                SELECT key,value FROM settings WHERE scope='global' AND key IN
                ('thread-project-assignments','app-server-project-id-by-legacy-project-id-by-host',
                 'projectless-thread-ids','thread-workspace-root-hints','pinned-thread-ids')
                """;
            if(SqlitePrepare(db,sql,-1,out statement,0)!=SqliteOk || statement==0)return null;
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            int status;
            while((status=SqliteStep(statement))==SqliteRow)
            {
                var key=Marshal.PtrToStringUTF8(SqliteColumnText(statement,0));
                var value=Marshal.PtrToStringUTF8(SqliteColumnText(statement,1));
                if(key is null || value is null)return null;
                result[key]=value;
            }
            return status==101 ? result : null;
        }
        catch(Exception error) when(error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return null; }
        finally
        {
            if(statement!=0)_=SqliteFinalize(statement);
            if(db!=0)_=SqliteClose(db);
        }
    }
}
