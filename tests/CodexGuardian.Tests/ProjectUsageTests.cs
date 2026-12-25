using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class ProjectUsageTests
{
    private static readonly DateTimeOffset Now = new(2026,9,12,8,0,0,TimeSpan.Zero);

    [Fact]
    public void ArchivedTaskAndItsChildrenAreExcludedFromProjects()
    {
        CodexThreadInfo[] threads = [
            new("active","Active",WorkingDirectory:@"C:\work\app"),
            new("archived","Archived",IsArchived:true,WorkingDirectory:@"C:\work\app"),
            new("child","Agent",ParentThreadId:"archived",IsSubagent:true)
        ];
        var index=CodexUsageIndex.Build(Report(("active",100),("archived",500),("child",700)),threads, Catalog());
        Assert.Equal("active",Assert.Single(index.Tasks).Thread.Id);
        Assert.Equal(100,Assert.Single(index.Projects).Total.TotalTokens);
    }

    [Fact]
    public void ParentAndChildMergeByIdButSameNamedTasksRemainSeparate()
    {
        CodexThreadInfo[] threads = [
            new("a","Same name",WorkingDirectory:@"C:\work\app"),
            new("b","Same name",WorkingDirectory:@"C:\work\app"),
            new("child","Agent",ParentThreadId:"a",IsArchived:true,IsSubagent:true)
        ];
        var index=CodexUsageIndex.Build(Report(("a",100),("child",50),("b",200)),threads, Catalog());
        Assert.Equal(2,index.Tasks.Count);
        Assert.Equal(150,index.Tasks.Single(t=>t.Thread.Id=="a").Total.TotalTokens);
        var project=Assert.Single(index.Projects);
        Assert.Equal(350,project.Total.TotalTokens);
        Assert.Equal(3,project.CallCount);
        Assert.Equal(project.Total.TotalTokens,project.Tasks.Sum(t=>t.Total.TotalTokens));
        Assert.Equal(project.Total.TotalTokens,project.Models.Sum(m=>m.Total.TotalTokens));
    }

    [Fact]
    public void ExtendedAndRegularWindowsPathsGroupTogether()
    {
        CodexThreadInfo[] threads = [
            new("a","A",WorkingDirectory:@"\\?\C:\work\app\"),
            new("b","B",WorkingDirectory:@"c:/WORK/app"),
            new("c","C",WorkingDirectory:@"D:\different\app")
        ];
        var index=CodexUsageIndex.Build(Report(("a",10),("b",20),("c",30)),threads, Catalog());
        Assert.Single(index.Projects);
        Assert.Equal("", index.Tasks.Single(task=>task.Thread.Id=="c").ProjectKey);
        Assert.Contains(index.Projects,p=>p.Tasks.Count==2 && p.Total.TotalTokens==30);
    }

    [Fact]
    public void ExplicitProjectIdOverridesDifferentWorktreesAndUsesProjectName()
    {
        CodexThreadInfo[] threads = [
            new("a","A",ProjectId:"p",ProjectName:"Saved project",WorkingDirectory:@"C:\app"),
            new("b","B",ProjectId:"p",ProjectName:"Saved project",WorkingDirectory:@"C:\worktrees\test")
        ];
        var project=Assert.Single(CodexUsageIndex.Build(Report(("a",10),("b",20)),threads, Catalog()).Projects);
        Assert.Equal("Saved project",project.Name);
        Assert.Equal(30,project.Total.TotalTokens);
    }

    [Fact]
    public void ActiveTaskWithoutUsageIsStillVisibleWhileAllArchivedIsEmpty()
    {
        var index=CodexUsageIndex.Build(new([]),[new("a","A",WorkingDirectory:@"C:\app"),new("b","B",IsArchived:true)], Catalog());
        Assert.Equal(0,Assert.Single(index.Tasks).Total.TotalTokens);
        Assert.Empty(Assert.Single(CodexUsageIndex.Build(Report(("b",100)),[new("b","B",IsArchived:true)], Catalog()).Projects).Tasks);
    }

    [Fact]
    public void OnlySavedProjectsAndExistingRootTasksAreShownInSidebarOrder()
    {
        var catalog=CodexSidebarCatalog.Parse("""
        {"local-projects":{"a":{"name":"Project A","rootPaths":["C:/a"]},"b":{"name":"Project B","rootPaths":["C:/b"]}},
         "project-order":["b","a"],"projectless-thread-ids":["standalone"],
         "thread-project-assignments":{"assigned":{"projectKind":"local","projectId":"b"}},
         "thread-workspace-root-hints":{"legacy":"C:/a"}}
        """);
        CodexThreadInfo[] threads=[new("standalone","Standalone",Now,WorkingDirectory:@"C:\a"),
            new("assigned","Assigned",Now.AddDays(-1),WorkingDirectory:@"D:\worktree"),
            new("legacy","Legacy",Now.AddDays(-2)),new("deleted-child","Child",ParentThreadId:"missing",IsSubagent:true)];
        var index=CodexUsageIndex.Build(Report(("standalone",100),("assigned",20),("missing",999),("deleted-child",500)),threads,catalog);
        Assert.Equal("b,a", string.Join(",",index.Projects.Select(project=>project.Key)));
        Assert.Equal("standalone,assigned,legacy",string.Join(",",index.Tasks.Select(task=>task.Thread.Id)));
        Assert.Equal("",index.Tasks[0].ProjectKey);
        Assert.Equal("assigned",Assert.Single(index.Projects[0].Tasks).Thread.Id);
        Assert.Equal("legacy",Assert.Single(index.Projects[1].Tasks).Thread.Id);
        Assert.Equal(120,index.Tasks.Sum(task=>task.Total.TotalTokens));
    }

    [Fact]
    public void GlobalDatabaseMovesExistingThreadsBetweenProjectsWithoutChangingTheirWorkingDirectory()
    {
        var home=Directory.CreateDirectory(Path.Combine(TestPaths.Root,"membership",Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(home,".codex-global-state.json"),"""
            {"local-projects":{"earlier":{"name":"Earlier","rootPaths":["D:/before"]}},
             "thread-project-assignments":{"t":{"projectKind":"local","projectId":"earlier"}}}
            """);
        object? Invoke(string name,params object?[] args)=>typeof(CodexStateThreadTitleProvider)
            .GetMethod(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.Invoke(null,args);
        object?[] open=[Path.Combine(home,"state_5.sqlite"),nint.Zero,6,nint.Zero];
        Assert.Equal(0,(int)Invoke("SqliteOpen",open)!);
        var handle=(nint)open[1]!;
        void Sql(string command)
        {
            object?[] args=[handle,command,-1,nint.Zero,nint.Zero];
            Assert.Equal(0,(int)Invoke("SqlitePrepare",args)!);
            var stmt=(nint)args[3]!;
            try{Assert.Equal(101,(int)Invoke("SqliteStep",stmt)!);}
            finally{Invoke("SqliteFinalize",stmt);}
        }
        try
        {
            Sql("CREATE TABLE projects(id TEXT,name TEXT,position INTEGER)");
            Sql("CREATE TABLE project_roots(project_id TEXT,position INTEGER,path TEXT)");
            Sql("INSERT INTO projects VALUES('earlier','Earlier',1),('now','New',0)");
            Sql($"ATTACH DATABASE '{Path.Combine(home,".codex-global-state.sqlite").Replace("'","''")}' AS prefs");
            Sql("CREATE TABLE prefs.settings(scope TEXT,key TEXT,value TEXT)");
            Sql("""
                INSERT INTO prefs.settings VALUES
                ('global','app-server-project-id-by-legacy-project-id-by-host','{"local:host":{"legacy":"now"}}'),
                ('global','thread-project-assignments','{"t":{"projectKind":"local","projectId":"legacy"},"u":{"projectKind":"local","projectId":"legacy"}}'),
                ('other','thread-project-assignments','{}')
                """);
            CodexThreadInfo[] threads=[new("t","One",WorkingDirectory:"C:/other"),new("u","Two",WorkingDirectory:"E:/elsewhere")];
            var first=CodexSidebarCatalog.Read(home);
            var index=CodexUsageIndex.Build(new([]),threads,first);
            Assert.Equal(2,index.Projects.Single(x=>x.Key=="now").Tasks.Count);
            Sql("BEGIN EXCLUSIVE");
            var cached=CodexSidebarCatalog.Read(home);
            Assert.True(cached.UsingSavedProjects);
            Assert.Equal("now",cached.ProjectFor(threads[0])?.Id);
            Sql("ROLLBACK");
            Sql("""UPDATE prefs.settings SET value='{"u":{"projectKind":"local","projectId":"earlier"}}' WHERE key='thread-project-assignments' AND scope='global'""");
            var second=CodexSidebarCatalog.Read(home);
            Assert.False(first.Matches(second));
            Assert.Null(second.ProjectFor(threads[0]));
            Assert.Equal("earlier",second.ProjectFor(threads[1])?.Id);
            Assert.Equal("now",first.ProjectFor(threads[1])?.Id);
        }
        finally{Invoke("SqliteClose",handle);}
    }

    [Fact]
    public void MigratedProjectListTracksSqliteOnlyChangesIncludingEmptyAndOffline()
    {
        var home=Directory.CreateDirectory(Path.Combine(TestPaths.Root,"projects",Guid.NewGuid().ToString("N"))).FullName;
        var state=Path.Combine(home,".codex-global-state.json");
        var database=Path.Combine(home,"state_5.sqlite");
        var cache=Path.Combine(home,"cached.json");
        File.WriteAllText(state,"""
            {"local-projects":{"old":{"name":"Old","rootPaths":[]},"gone":{"name":"Removed","rootPaths":[]}},
             "app-server-project-id-by-legacy-project-id-by-host":{"local:test":{"old":"db1","gone":"deleted"}},
             "electron-owner-value:app-server-projects-migration-by-host:test":{"local:test":{"projectsMigrated":true}},
             "thread-project-assignments":{"t":{"projectKind":"local","projectId":"old"},"u":{"projectKind":"local","projectId":"gone"}}}
            """);
        object? Invoke(string name,params object?[] args)=>typeof(CodexStateThreadTitleProvider)
            .GetMethod(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.Invoke(null,args);
        object?[] open=[database,nint.Zero,6,nint.Zero];
        Assert.Equal(0,(int)Invoke("SqliteOpen",open)!);
        var handle=(nint)open[1]!;
        void Sql(string command)
        {
            object?[] args=[handle,command,-1,nint.Zero,nint.Zero];
            Assert.Equal(0,(int)Invoke("SqlitePrepare",args)!);
            var stmt=(nint)args[3]!;
            try{Assert.Equal(101,(int)Invoke("SqliteStep",stmt)!);}
            finally{Invoke("SqliteFinalize",stmt);}
        }
        try
        {
            Sql("CREATE TABLE projects(id TEXT,name TEXT,position INTEGER)");
            Sql("CREATE TABLE project_roots(project_id TEXT,position INTEGER,path TEXT)");
            Sql("INSERT INTO projects VALUES('db1','现有',1),('db2','新建',0)");
            Sql("INSERT INTO project_roots VALUES('db1',1,'D:/secondary'),('db1',0,'C:/primary')");
            var first=CodexSidebarCatalog.Read(home,cache);
            Assert.Equal(["新建","现有"],first.Projects.Select(x=>x.Name));
            Assert.Empty(first.Projects[0].RootPaths);
            Assert.Equal(["C:/primary","D:/secondary"],first.Projects[1].RootPaths);
            Assert.Equal("db1",first.ProjectFor(new("t","task"))?.Id);
            Assert.Equal("db2",first.ProjectFor(new("t","task",ProjectId:"db2"))?.Id);
            Assert.Null(first.ProjectFor(new("u","task",WorkingDirectory:"C:/primary")));
            Assert.DoesNotContain("primary",File.ReadAllText(cache),StringComparison.Ordinal);
            Assert.True(first.Matches(CodexSidebarCatalog.Read(home,cache)));
            Sql("DELETE FROM projects WHERE id='db1'");
            Sql("UPDATE projects SET name='改名' WHERE id='db2'");
            var updated=CodexSidebarCatalog.Read(home,cache);
            Assert.False(first.Matches(updated));
            Assert.Equal("改名",Assert.Single(updated.Projects).Name);
            Assert.Null(updated.ProjectFor(new("t","task")));
            Sql("BEGIN EXCLUSIVE");
            var offline=CodexSidebarCatalog.Read(home,cache);
            Assert.True(offline.UsingSavedProjects);
            Assert.Equal("改名",Assert.Single(offline.Projects).Name);
            Sql("ROLLBACK");
            Sql("DELETE FROM projects");
            var empty=CodexSidebarCatalog.Read(home,cache);
            Assert.Empty(empty.Projects);
            Assert.False(empty.UsingSavedProjects);
            Assert.Equal("[]",File.ReadAllText(cache));
        }
        finally{Invoke("SqliteClose",handle);}
    }

    [Fact]
    public void OfflineCatalogSurvivesRestartWithoutRestoringDeletedLegacyProjects()
    {
        var home=Directory.CreateDirectory(Path.Combine(TestPaths.Root,"offline",Guid.NewGuid().ToString("N"))).FullName;
        File.WriteAllText(Path.Combine(home,".codex-global-state.json"),"""
            {"local-projects":{"stale":{"name":"Archived","rootPaths":[]}},
             "electron-owner-value:app-server-projects-migration-by-host:test":{"local:test":{"projectsMigrated":true}}}
            """);
        var cache=Path.Combine(home,"snapshot.json");
        File.WriteAllText(cache,"""[{"Id":"live","Name":"New"}]""");
        var saved=CodexSidebarCatalog.Read(home,cache);
        Assert.True(saved.UsingSavedProjects);
        Assert.Equal("New",Assert.Single(saved.Projects).Name);
        File.WriteAllText(cache,"[");
        Assert.Empty(CodexSidebarCatalog.Read(home,cache).Projects);
        File.WriteAllText(cache,"[]");
        Assert.Empty(CodexSidebarCatalog.Read(home,cache).Projects);
    }

    [Fact]
    public void PreviewRespectsBeijingMidnightAndClearedHistory()
    {
        var home=Directory.CreateDirectory(Path.Combine(TestPaths.Root,"preview",Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(home,"preview.json");
        var at=Now.Date.AddHours(15).AddMinutes(59);
        var saved=new DailyUsagePreview(new DateTimeOffset(at,TimeSpan.Zero),DateTimeOffset.MinValue,1234);
        PanelCache.Write(path,saved);
        Assert.Equal(saved,DailyUsagePreview.Load(path,saved.At.AddSeconds(30),saved.Cutoff));
        Assert.Null(DailyUsagePreview.Load(path,saved.At.AddMinutes(1),saved.Cutoff));
        Assert.Null(DailyUsagePreview.Load(path,saved.At,saved.At.AddDays(-1)));
        Assert.Null(DailyUsagePreview.Load(path,saved.At.AddSeconds(-1),saved.Cutoff));
        File.WriteAllText(path,"{");
        Assert.Null(DailyUsagePreview.Load(path,saved.At,saved.Cutoff));
    }

    private static CodexSidebarCatalog Catalog() => CodexSidebarCatalog.Parse("""
    {"local-projects":{"p":{"name":"Saved project","rootPaths":["C:/work/app"]}}}
    """);

    private static TokenUsageReport Report(params (string Id,long Tokens)[] rows) => new(rows.Select((row,i)=>
        new TokenUsageRow(Now,row.Id,row.Id,i%2==0 ? "model-a" : "model-b","high","r"+i,new(0,0,0,0,0,row.Tokens))).ToArray());
}
