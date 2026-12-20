namespace CodexGuardian.Core;

public enum ResetLeverState { Ready, Counting, Submitting, Completed, Failed }
public sealed class ResetLeverCountdown
{
    public ResetLeverState State {get;private set;}
    public DateTimeOffset? Deadline {get;private set;}
    public void PullDown(DateTimeOffset now)
    {if(State is ResetLeverState.Ready or ResetLeverState.Failed){State=ResetLeverState.Counting;Deadline=now.AddSeconds(10);}}
    public void PullUp()
    {if(State==ResetLeverState.Counting){State=ResetLeverState.Ready;Deadline=null;}}
    public int SecondsRemaining(DateTimeOffset now)=>Deadline is {} at ? Math.Max(0,(int)Math.Ceiling((at-now).TotalSeconds)) : 0;
    public bool TryBeginSubmission(DateTimeOffset now)
    {if(State!=ResetLeverState.Counting || Deadline is not {} at || now<at)return false;State=ResetLeverState.Submitting;return true;}
    public void Finish(bool success){State=success ? ResetLeverState.Completed : ResetLeverState.Failed;Deadline=null;}
}
