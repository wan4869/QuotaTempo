namespace CodexGuardian.Core;

public sealed class TaskShutdownDecision
{
    private readonly Dictionary<(string Id,DateTimeOffset Start),CodexWorkSession> _tasks=[];
    private DateTimeOffset _armedAt;
    public bool Enabled {get;private set;}
    public DateTimeOffset? ShutdownAt {get;private set;}
    public IReadOnlyList<string> ThreadIds=>_tasks.Keys.Select(key=>key.Id).Distinct().ToArray();
    public bool Completed=>_tasks.Count>0 && _tasks.Values.All(task=>task.EndedAt is not null && task.Outcome=="task_complete");
    public void Arm(IReadOnlyList<CodexWorkSession> sessions,DateTimeOffset now)
    {
        _tasks.Clear();_armedAt=now;ShutdownAt=null;Enabled=true;
        foreach(var task in sessions.Where(task=>task.EndedAt is null))_tasks[(task.SessionId,task.StartedAt)]=task;
    }
    public void Observe(IReadOnlyList<CodexWorkSession> sessions)
    {
        if(!Enabled)return;
        foreach(var task in sessions)
            if(task.StartedAt>=_armedAt || _tasks.ContainsKey((task.SessionId,task.StartedAt)))_tasks[(task.SessionId,task.StartedAt)]=task;
        if(!Completed)ShutdownAt=null;
    }
    public void WaitForTasks()=>ShutdownAt=null;
    public void ConfirmIdle(DateTimeOffset now){if(Enabled && Completed)ShutdownAt??=now.AddSeconds(30);}
    public void Cancel(){Enabled=false;ShutdownAt=null;_tasks.Clear();}
}
