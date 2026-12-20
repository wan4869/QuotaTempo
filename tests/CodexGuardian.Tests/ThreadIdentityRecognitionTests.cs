using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class ThreadIdentityRecognitionTests
{
    private static readonly DateTimeOffset Now=new(2026,10,26,16,0,0,BeijingUsage.Offset);
    private static string Line(string type,object payload,DateTimeOffset at)=>JsonSerializer.Serialize(new{timestamp=at,type,payload});
    private static string Usage(string response,string turn,DateTimeOffset at)=>Line("token_usage_record",new{response_id=response,turn_id=turn,usage=new{input_tokens=100,output_tokens=20,total_tokens=120}},at);
    private static string Home()
    {
        var home=Path.Combine(TestPaths.Root,"thread-identity",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(home,"sessions"));return home;
    }

    [Fact] public async Task ChildSessionMetadataCannotOverwriteItsParentIdentityOrRunningState()
    {
        var home=Home();
        await File.WriteAllLinesAsync(Path.Combine(home,"sessions","root.jsonl"),[
            Line("session_meta",new{id="root",session_id="root"},Now.AddMinutes(-10)),
            Line("event_msg",new{type="task_started",turn_id="root-turn"},Now.AddMinutes(-10)),
            Line("turn_context",new{turn_id="root-turn",model="gpt-6.1-sol",effort="medium"},Now.AddMinutes(-10)),
            Usage("root-response","root-turn",Now.AddSeconds(-5))]);
        await File.WriteAllLinesAsync(Path.Combine(home,"sessions","child.jsonl"),[
            Line("session_meta",new{id="child",session_id="root",source=new{subagent=new{thread_spawn=new{parent_thread_id="root"}}}},Now.AddMinutes(-20)),
            // A fork can include its parent's session header after its own header.
            Line("session_meta",new{id="root",session_id="root",source="vscode"},Now.AddMinutes(-20)),
            Line("event_msg",new{type="task_started",turn_id="child-turn"},Now.AddMinutes(-20)),
            Line("turn_context",new{turn_id="child-turn",root_turn_id="root-turn",model="gpt-6-luna",effort="medium"},Now.AddMinutes(-20)),
            Usage("child-response","child-turn",Now.AddMinutes(-15))]);
        var reader=new CodexTokenUsageReader(home);var report=await reader.ReadAsync(Now.AddDays(-1));
        Assert.Equal("root",report.Rows.Single(row=>row.ResponseId=="root-response").SessionId);
        Assert.Equal("child",report.Rows.Single(row=>row.ResponseId=="child-response").SessionId);
        Assert.Equal(Now.AddSeconds(-5),reader.RunningSessions["root"]);
        Assert.Equal(Now.AddMinutes(-15),reader.RunningSessions["child"]);
        Assert.Single(reader.WorkSessions,session=>session.SessionId=="root");
        var conversations=ConversationUsage.Calculate(report,reader.WorkSessions,[new("root","主对话"),new("child","",ParentThreadId:"root",IsSubagent:true)],Now);
        var active=Assert.Single(conversations);Assert.Equal("主对话",active.Title);Assert.Equal(240,active.Tokens);
    }

    [Fact] public async Task LegacyMetadataWithOnlySessionIdStillWorks()
    {
        var home=Home();await File.WriteAllLinesAsync(Path.Combine(home,"sessions","legacy.jsonl"),[
            Line("session_meta",new{session_id="legacy"},Now.AddMinutes(-1)),Usage("response","turn",Now)]);
        var report=await new CodexTokenUsageReader(home).ReadAsync(Now.AddDays(-1));
        Assert.Equal("legacy",Assert.Single(report.Rows).SessionId);
    }

    [Fact] public async Task ToolProgressKeepsAModernTaskFreshAndCompletionStillEndsIt()
    {
        var home=Home();var file=Path.Combine(home,"sessions","tools.jsonl");
        await File.WriteAllLinesAsync(file,[Line("session_meta",new{id="thread",session_id="owner"},Now.AddMinutes(-10)),
            Line("event_msg",new{type="task_started",turn_id="turn"},Now.AddMinutes(-10)),
            Line("response_item",new{type="function_call",call_id="call"},Now.AddSeconds(-30)),
            Line("response_item",new{type="function_call_output",call_id="call"},Now.AddSeconds(-5))]);
        var reader=new CodexTokenUsageReader(home);await reader.ReadAsync(Now.AddDays(-1));
        Assert.Equal(Now.AddSeconds(-5),reader.RunningSessions["thread"]);
        await File.AppendAllTextAsync(file,Line("event_msg",new{type="task_complete",turn_id="turn"},Now)+Environment.NewLine);
        await reader.ReadAsync(Now.AddDays(-1));Assert.Empty(reader.RunningSessions);
        Assert.Equal(Now,Assert.Single(reader.WorkSessions).EndedAt);
    }

    [Fact] public void UntitledChildrenRemainAvailableForParentUsageAttribution()
    {
        var home=Home();var databasePath=Path.Combine(home,"state_5.sqlite");
        var provider=typeof(CodexStateThreadTitleProvider);
        object? Invoke(string name,params object?[] arguments)=>provider.GetMethod(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!.Invoke(null,arguments);
        object?[] open=[databasePath,nint.Zero,6,nint.Zero];Assert.Equal(0,(int)Invoke("SqliteOpen",open)!);var database=(nint)open[1]!;
        var previous=Environment.GetEnvironmentVariable("CODEX_HOME");
        try
        {
            foreach(var sql in new[]{
                "CREATE TABLE projects(id TEXT,name TEXT)",
                "CREATE TABLE threads(id TEXT,name TEXT,title TEXT,updated_at INTEGER,source TEXT,archived INTEGER,project_id TEXT,cwd TEXT,recency_at INTEGER,is_pinned INTEGER,thread_source TEXT,rollout_path TEXT)",
                "INSERT INTO threads(id,name,title,source) VALUES ('root','主对话','主对话','vscode')",
                "INSERT INTO threads(id,name,title,source) VALUES ('child','','','{\"subagent\":{\"thread_spawn\":{\"parent_thread_id\":\"root\"}}}')"})
            {
                object?[] prepare=[database,sql,-1,nint.Zero,nint.Zero];Assert.Equal(0,(int)Invoke("SqlitePrepare",prepare)!);
                var statement=(nint)prepare[3]!;
                try{Assert.Equal(101,(int)Invoke("SqliteStep",statement)!);}finally{Invoke("SqliteFinalize",statement);}
            }
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            var threads=CodexStateThreadTitleProvider.ReadThreads();
            var child=Assert.Single(threads,thread=>thread.Id=="child");
            Assert.True(child.IsSubagent);Assert.Equal("root",child.ParentThreadId);Assert.Equal("",child.Name);
        }
        finally{Environment.SetEnvironmentVariable("CODEX_HOME",previous);Invoke("SqliteClose",database);}
    }

    [Fact]
    public void SidebarReadKeepsLastCompleteStateWhileCodexHasTheFileOpen()
    {
        var home = Home();
        var path = Path.Combine(home, ".codex-global-state.json");
        File.WriteAllText(path, """{"pinned-thread-ids":["first"]}""");
        var original = CodexSidebarCatalog.Read(home);
        Assert.Equal("first", Assert.Single(original.PinnedThreadIds));

        using (var locked = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Same(original, CodexSidebarCatalog.Read(home));
        }

        File.WriteAllText(path, """{"pinned-thread-ids":["second"]}""");
        Assert.Equal("second", Assert.Single(CodexSidebarCatalog.Read(home).PinnedThreadIds));
    }
}
