namespace CodexGuardian.Core;

public sealed record TurnOutputSpeed(string SessionId,string? TurnId,DateTimeOffset At,long OutputTokens,double Seconds,double Rate)
{
    public bool IsPartial {get;init;}
    public string TaskLabel {get;init;}="";
    public string Model {get;init;}="";
    public string Effort {get;init;}="";
}
public sealed record DailyOutputSpeed(DateOnly Date,double Open,double High,double Low,double Close,double Average,int Turns);

public static class RecordedOutputSpeed
{
    public static double? Rate(CodexWorkSession session,IReadOnlyList<TokenUsageRow> rows,DateTimeOffset now)
        => Measure(session,rows,now)?.Rate;

    public static bool IsPrimaryOutput(CodexWorkSession session,TokenUsageRow row)
    {
        if(row.SessionId!=session.SessionId || !ModelIdentity.IsUserFacing(row.Model))return false;
        var turn=string.IsNullOrEmpty(row.TurnId) ? row.RootTurnId : row.TurnId;
        if(!string.IsNullOrEmpty(session.TurnId) && !string.IsNullOrEmpty(turn))return turn==session.TurnId;
        return row.Timestamp>=session.StartedAt && (session.EndedAt is null || row.Timestamp<=session.EndedAt);
    }

    private static TurnOutputSpeed? Measure(CodexWorkSession session,IEnumerable<TokenUsageRow> rows,DateTimeOffset now)
    {
        var primary=rows.Where(row=>row.Timestamp<=now && IsPrimaryOutput(session,row)).ToArray();
        if(primary.Length==0 || primary.Any(row=>row.Usage.InputTokens+row.Usage.OutputTokens!=row.Usage.TotalTokens))return null;
        var end=session.EndedAt is { } ended && ended<=now ? ended : primary.Max(row=>row.Timestamp);
        var elapsed=(end-session.StartedAt).TotalSeconds;
        if(session.EndedAt is not null && session.DurationMilliseconds is >0 and { } recorded)elapsed=recorded/1000;
        var start=session.StartedAt;
        if(session.TimeToFirstTokenMilliseconds is >=0 and { } first && first/1000<elapsed)
        {start=start.AddMilliseconds(first);elapsed-=first/1000;}
        elapsed-=session.ToolWaitSeconds(start,end);
        var output=primary.Sum(row=>row.Usage.OutputTokens);
        return elapsed>0 && output>0 ? new(session.SessionId,session.TurnId,primary.Max(row=>row.Timestamp),output,elapsed,output/elapsed){IsPartial=session.EndedAt is null,TaskLabel=primary[0].TaskLabel,Model=primary[0].Model,Effort=primary[0].Effort} : null;
    }

    public static IReadOnlyList<TurnOutputSpeed> Turns(IReadOnlyList<TokenUsageRow> rows,IReadOnlyList<CodexWorkSession> sessions,DateTimeOffset now)
    {
        var lookup=Enumerable.Range(0,rows.Count).ToLookup(index=>rows[index].SessionId);
        var untagged=Enumerable.Range(0,rows.Count).Where(index=>string.IsNullOrEmpty(rows[index].TurnId) && string.IsNullOrEmpty(rows[index].RootTurnId)).ToLookup(index=>rows[index].SessionId);
        var byTurn=new Dictionary<(string SessionId,string TurnId),List<int>>();
        for(var index=0;index<rows.Count;index++)
        {
            AddTurn(rows[index].TurnId,index);
            if(rows[index].RootTurnId!=rows[index].TurnId)AddTurn(rows[index].RootTurnId,index);
        }
        return sessions.Select(session=>
        {
            IEnumerable<int> selected;
            if(string.IsNullOrEmpty(session.TurnId))
                selected=lookup[session.SessionId].Where(index=>WithinSession(rows[index]));
            else
            {
                selected=byTurn.TryGetValue((session.SessionId,session.TurnId),out var matches) ? matches : [];
                var fallback=untagged[session.SessionId].Where(index=>WithinSession(rows[index]));
                if(fallback.Any())selected=selected.Concat(fallback).OrderBy(index=>index);
            }
            return Measure(session,selected.Select(index=>rows[index]),now);

            bool WithinSession(TokenUsageRow row)=>row.Timestamp>=session.StartedAt && (session.EndedAt is null || row.Timestamp<=session.EndedAt);
        }).OfType<TurnOutputSpeed>().OrderBy(turn=>turn.At).ToArray();

        void AddTurn(string? turnId,int index)
        {
            if(string.IsNullOrEmpty(turnId))return;
            var key=(rows[index].SessionId,turnId);
            if(!byTurn.TryGetValue(key,out var matches))byTurn[key]=matches=[];
            matches.Add(index);
        }
    }

    public static IReadOnlyList<DailyOutputSpeed> Daily(IReadOnlyList<TurnOutputSpeed> turns)=>turns.GroupBy(turn=>BeijingUsage.Date(turn.At))
        .OrderBy(group=>group.Key).Select(group=>
        {
            var ordered=group.OrderBy(turn=>turn.At).ToArray();
            return new DailyOutputSpeed(group.Key,ordered[0].Rate,ordered.Max(turn=>turn.Rate),ordered.Min(turn=>turn.Rate),ordered[^1].Rate,
                ordered.Sum(turn=>turn.OutputTokens)/ordered.Sum(turn=>turn.Seconds),ordered.Length);
        }).ToArray();
}
