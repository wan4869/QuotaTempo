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

    private static CodexSidebarCatalog Catalog() => CodexSidebarCatalog.Parse("""
    {"local-projects":{"p":{"name":"Saved project","rootPaths":["C:/work/app"]}}}
    """);

    private static TokenUsageReport Report(params (string Id,long Tokens)[] rows) => new(rows.Select((row,i)=>
        new TokenUsageRow(Now,row.Id,row.Id,i%2==0 ? "model-a" : "model-b","high","r"+i,new(0,0,0,0,0,row.Tokens))).ToArray());
}
