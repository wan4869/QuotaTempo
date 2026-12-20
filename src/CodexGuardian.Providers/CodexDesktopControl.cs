using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;

namespace CodexGuardian.Providers;

public enum DesktopPauseState { Unowned, Inactive, Paused, Unconfirmed }
public sealed record DesktopTaskPauseResult(string ThreadId,DesktopPauseState State,string? Error=null);
public sealed record DesktopPauseResult(int Paused,int Failed,int Inspected)
{
    public IReadOnlyList<DesktopTaskPauseResult> Tasks {get;init;}=[];
    public static DesktopPauseResult From(IEnumerable<DesktopTaskPauseResult> tasks)
    {
        var all=tasks.ToArray();
        return new(all.Count(t=>t.State==DesktopPauseState.Paused),all.Count(t=>t.State==DesktopPauseState.Unconfirmed),
            all.Count(t=>t.State!=DesktopPauseState.Unowned)){Tasks=all};
    }
}

// Uses the desktop's local window-coordination protocol. No separate app-server is spawned.
public sealed class CodexDesktopControl : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private string _clientId="initializing-client";
    private readonly Dictionary<string,string> _owners=new(StringComparer.Ordinal);
    public CodexDesktopControl(string pipeName="codex-ipc")=>_pipe=new(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
    public async Task ConnectAsync(CancellationToken token=default)
    {
        await _pipe.ConnectAsync(1500,token).ConfigureAwait(false);
        var reply=await RequestAsync("initialize",new {clientType="codex-quota-desk"},0,null,token).ConfigureAwait(false);
        RequireSuccess(reply);
        _clientId=reply.GetProperty("result").GetProperty("clientId").GetString()!;
    }
    public static IReadOnlyList<CodexThreadInfo> Candidates()=>CodexStateThreadTitleProvider.ReadPauseCandidates();

    public async Task<DesktopPauseResult> PauseAsync(IEnumerable<CodexThreadInfo> threads,CancellationToken token=default)
    {
        var results=new List<DesktopTaskPauseResult>();
        foreach(var thread in threads.DistinctBy(thread=>thread.Id))
            results.Add(await PauseThreadAsync(thread,token).ConfigureAwait(false));
        return DesktopPauseResult.From(results);
    }
    // Each task owns its connection: a slow/broken stream cannot abort or corrupt
    // the next task's request. Four in-flight controls keep the batch bounded.
    public static async Task<DesktopPauseResult> PauseAllAsync(IEnumerable<CodexThreadInfo> threads,
        string pipeName="codex-ipc",CancellationToken token=default)
    {
        var results=new ConcurrentDictionary<string,DesktopTaskPauseResult>(StringComparer.Ordinal);
        await Parallel.ForEachAsync(threads.DistinctBy(thread=>thread.Id),
            new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=token},async(thread,cancel)=>
        {
            try
            {
                using var client=new CodexDesktopControl(pipeName);
                await client.ConnectAsync(cancel).ConfigureAwait(false);
                results[thread.Id]=await client.PauseThreadAsync(thread,cancel).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(cancel.IsCancellationRequested){throw;}
            catch(Exception error) when(error is IOException or TimeoutException or OperationCanceledException or
                JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
            {results[thread.Id]=new(thread.Id,DesktopPauseState.Unconfirmed,error.Message);}
        }).ConfigureAwait(false);
        return DesktopPauseResult.From(results.Values);
    }
    // A refill gets exactly one delayed sweep. Refresh candidates to include tasks
    // registered during the first sweep; state inspection avoids stopping idle tasks again.
    public static async Task<DesktopPauseResult> PauseWithFollowUpAsync(
        Func<CancellationToken,Task<IReadOnlyList<CodexThreadInfo>>> readCandidates,
        string pipeName="codex-ipc",CancellationToken token=default)
    {
        var initial=await readCandidates(token).ConfigureAwait(false);
        var first=await PauseAllAsync(initial,pipeName,token).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(650),token).ConfigureAwait(false);
        var refreshed=await readCandidates(token).ConfigureAwait(false);
        var second=await PauseAllAsync(refreshed.Concat(initial),pipeName,token).ConfigureAwait(false);
        var results=first.Tasks.ToDictionary(task=>task.ThreadId,StringComparer.Ordinal);
        foreach(var task in second.Tasks)
        {
            if(results.TryGetValue(task.ThreadId,out var previous) &&
                ((task.State==DesktopPauseState.Inactive && previous.State==DesktopPauseState.Paused) ||
                 (task.State==DesktopPauseState.Unowned && previous.State is DesktopPauseState.Paused or DesktopPauseState.Unconfirmed)))continue;
            results[task.ThreadId]=task;
        }
        return DesktopPauseResult.From(results.Values);
    }
    private async Task<DesktopTaskPauseResult> PauseThreadAsync(CodexThreadInfo thread,CancellationToken token)
    {
        var state=await ReadStateAsync(thread.Id,token).ConfigureAwait(false);
        if(state is null)return thread.ExpectedActive
            ? new(thread.Id,DesktopPauseState.Unconfirmed,"No desktop owner for a locally active task.")
            : new(thread.Id,DesktopPauseState.Unowned);
        if(!IsActiveCodex(state.Value))return new(thread.Id,DesktopPauseState.Inactive);
        // No expectedTurnId: Codex must run its full Stop action, including goal pause.
        // Route to the owner whose state was inspected, not an arbitrary window.
        var reply=await RequestAsync("thread-follower-interrupt-turn",new {conversationId=thread.Id,mode="user-stop"},3,_owners[thread.Id],token).ConfigureAwait(false);
        if(Text(reply,"resultType")!="success" || !reply.TryGetProperty("result",out var result) ||
            !result.TryGetProperty("ok",out var ok) || ok.ValueKind!=JsonValueKind.True)
            return new(thread.Id,DesktopPauseState.Unconfirmed,Text(reply,"error")??"Stop request was not accepted.");
        if(result.TryGetProperty("goalPauseError",out var goalError) && goalError.ValueKind!=JsonValueKind.Null)
            return new(thread.Id,DesktopPauseState.Unconfirmed,"Goal pause failed: "+goalError);
        var after=await ReadStateAsync(thread.Id,token).ConfigureAwait(false);
        return after is {} stopped && !IsActiveCodex(stopped)
            ? new(thread.Id,DesktopPauseState.Paused)
            : new(thread.Id,DesktopPauseState.Unconfirmed,after is null ? "Stopped state unavailable." : "Turn or resumable goal is still active.");
    }
    public async Task<JsonElement?> ReadStateAsync(string threadId,CancellationToken token=default)
    {
        var owner=await RequestAsync("thread-owner-discovery",new {hostId="local",conversationId=threadId},1,null,token).ConfigureAwait(false);
        if(Text(owner,"resultType")=="error" && Text(owner,"error")=="no-client-found")return null;
        RequireSuccess(owner);
        var ownerId=owner.GetProperty("handledByClientId").GetString()!;_owners[threadId]=ownerId;
        await FollowAsync(threadId,ownerId,true,token).ConfigureAwait(false);
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while(true)
            {
                var message=await ReadAsync(deadline.Token).ConfigureAwait(false);
                if(Text(message,"type")!="broadcast" || Text(message,"method")!="thread-stream-state-changed")continue;
                var parameters=message.GetProperty("params");
                if(Text(parameters,"conversationId")!=threadId || Text(parameters,"hostId")!="local")continue;
                var change=parameters.GetProperty("change");
                if(Text(change,"type")=="snapshot")return change.GetProperty("conversationState").Clone();
            }
        }
        finally{await FollowAsync(threadId,ownerId,false,token).ConfigureAwait(false);}
    }
    public static bool IsActiveCodex(JsonElement state)
    {
        if(Text(state,"threadStartKind")=="aeon" || Text(state,"threadSource")=="aeon")return false;
        if(state.TryGetProperty("threadGoal",out var goal) && Text(goal,"status") is "active" or "blocked" or "usageLimited" or "budgetLimited")return true;
        if(state.TryGetProperty("unconfirmedTurnSubmissions",out var pending) && pending.ValueKind==JsonValueKind.Array &&
            pending.EnumerateArray().Any(item=>!item.TryGetProperty("terminal",out var terminal) || terminal.ValueKind!=JsonValueKind.True))return true;
        // Current runtime state outranks stale inProgress entries in older turn history.
        if(state.TryGetProperty("threadRuntimeStatus",out var runtime) && Text(runtime,"type") is {} runtimeType)
            return runtimeType=="active";
        if(Text(state,"resumeState")=="needs_resume")return false;
        if(state.TryGetProperty("turns",out var turns) && turns.ValueKind==JsonValueKind.Array &&
            turns.EnumerateArray().LastOrDefault() is var last && last.ValueKind==JsonValueKind.Object && Text(last,"status")=="inProgress")return true;
        if(state.TryGetProperty("turnHistory",out var history) && Text(history,"kind")=="canonical" &&
            history.TryGetProperty("history",out var canonical) && canonical.TryGetProperty("entities",out var entities) &&
            entities.TryGetProperty("turns",out var canonicalTurns))
            return canonicalTurns.EnumerateObject().Any(turn=>Text(turn.Value,"status")=="inProgress");
        return false;
    }
    private Task FollowAsync(string threadId,string owner,bool following,CancellationToken token)=>WriteAsync(new
    {
        type="broadcast",method="thread-stream-following-changed",version=1,sourceClientId=_clientId,targetClientIds=new[]{owner},
        @params=new {conversationId=threadId,hostId="local",following}
    },token);
    private async Task<JsonElement> RequestAsync(string method,object parameters,int version,string? owner,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var id=Guid.NewGuid().ToString("N");
        await WriteAsync(new {type="request",requestId=id,sourceClientId=_clientId,method,version,@params=parameters,targetClientId=owner,timeoutMs=10000},deadline.Token).ConfigureAwait(false);
        while(true)
        {
            var message=await ReadAsync(deadline.Token).ConfigureAwait(false);
            if(Text(message,"type")=="response" && Text(message,"requestId")==id)return message;
        }
    }
    private async Task<JsonElement> ReadAsync(CancellationToken token)
    {
        while(true)
        {
            var header=new byte[4];await _pipe.ReadExactlyAsync(header,token).ConfigureAwait(false);
            var length=BinaryPrimitives.ReadInt32LittleEndian(header);
            if(length<=0 || length>268435456)throw new IOException("Invalid Codex IPC frame length.");
            var bytes=new byte[length];await _pipe.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
            using var json=JsonDocument.Parse(bytes);var message=json.RootElement.Clone();
            if(Text(message,"type")!="client-discovery-request")return message;
            await WriteAsync(new {type="client-discovery-response",requestId=message.GetProperty("requestId").GetString(),response=new {canHandle=false}},token).ConfigureAwait(false);
        }
    }
    private async Task WriteAsync(object message,CancellationToken token)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(message);var header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,bytes.Length);
        await _pipe.WriteAsync(header,token).ConfigureAwait(false);await _pipe.WriteAsync(bytes,token).ConfigureAwait(false);
    }
    private static string? Text(JsonElement value,string name)=>value.ValueKind==JsonValueKind.Object && value.TryGetProperty(name,out var field) && field.ValueKind==JsonValueKind.String ? field.GetString() : null;
    private static void RequireSuccess(JsonElement reply)
    {if(Text(reply,"resultType")!="success")throw new IOException("Codex desktop: "+Text(reply,"error"));}
    public void Dispose(){_pipe.Dispose();GC.SuppressFinalize(this);}
}
