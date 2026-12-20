using CodexGuardian.Core;
namespace CodexGuardian.Tests;
public sealed class TaskShutdownDecisionTests
{
    private static readonly DateTimeOffset Now=new(2026,11,4,12,0,0,TimeSpan.Zero);
    private static CodexWorkSession Task(string id,int start=0,bool complete=false,string outcome="task_complete")=>new(id,Now.AddSeconds(start),complete?Now.AddSeconds(start+2):null,id,outcome);
    [Fact] public void EmptyAndHistoricalTasksDoNotStartCountdown(){var d=new TaskShutdownDecision();d.Arm([],Now);d.Observe([Task("old",-60,true)]);d.ConfirmIdle(Now);Assert.Null(d.ShutdownAt);}
    [Fact] public void AllTasksMustSuccessfullyEnd(){var a=Task("a");var b=Task("b");var d=new TaskShutdownDecision();d.Arm([a,b],Now);d.Observe([a with{EndedAt=Now.AddSeconds(2)},b]);d.ConfirmIdle(Now);Assert.Null(d.ShutdownAt);d.Observe([a with{EndedAt=Now.AddSeconds(2)},b with{EndedAt=Now.AddSeconds(3)}]);d.ConfirmIdle(Now);Assert.Equal(Now.AddSeconds(30),d.ShutdownAt);}
    [Fact] public void FailedOrAbortedTasksDoNotCountAsSuccess(){foreach(var outcome in new[]{"task_failed","turn_aborted"}){var d=new TaskShutdownDecision();d.Arm([Task("a")],Now);d.Observe([Task("a",complete:true,outcome:outcome)]);d.ConfirmIdle(Now);Assert.Null(d.ShutdownAt);}}
    [Fact] public void NewTaskWithdrawsCountdown(){var d=new TaskShutdownDecision();d.Arm([Task("a")],Now);d.Observe([Task("a",complete:true)]);d.ConfirmIdle(Now);d.Observe([Task("b",10)]);Assert.Null(d.ShutdownAt);}
    [Fact] public void MissingTaskIsNotTreatedAsFinished(){var d=new TaskShutdownDecision();d.Arm([Task("a")],Now);d.Observe([]);d.ConfirmIdle(Now);Assert.Null(d.ShutdownAt);}
    [Fact] public void CancelDisarms(){var d=new TaskShutdownDecision();d.Arm([Task("a")],Now);d.Cancel();d.Observe([Task("a",complete:true)]);d.ConfirmIdle(Now);Assert.False(d.Enabled);Assert.Null(d.ShutdownAt);}
}
