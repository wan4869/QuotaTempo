namespace CodexGuardian.Core;

public sealed record RhythmPoint(DateTimeOffset At,double Median,double Lower,double Upper);
public sealed record UsageRhythmResult(IReadOnlyList<RhythmPoint> Points,double ExhaustionPercent,
    DateTimeOffset? Earliest,DateTimeOffset? MedianExhaustion,DateTimeOffset? Latest,int HistoryDays,
    int ActiveDays,int Sessions,double MedianSessionMinutes,long MedianRemainingTokens,bool UsesPlans)
{
    public int CalibrationCases { get; init; }
    public int CalibrationSamples { get; init; }
    public double RawExhaustionPercent { get; init; }
    public IReadOnlyList<int> CommonStartHours { get; init; } = [];
    public double? BacktestMeanAbsolutePoints { get; init; }
    public string ForecastMethod { get; init; } = "";
    public double ObservedQuotaCoverage { get; init; }
    public int? QuietStartMinute { get; init; }
    public int? QuietEndMinute { get; init; }
    public bool UsesObservedCalibration { get; init; }
}

public static class UsageRhythmForecast
{
    private sealed record Day(DateOnly Date,double[] Bins,double[] HistoricalBins,bool[] Active){public double Total{get;}=HistoricalBins.Sum();}
    private sealed record Method(double HalfLife,bool TypicalLoad=false);
    private static readonly Method[] Methods=[new(7),new(14),new(7,true),new(14,true)];
    private sealed record Error(double Predicted,double Actual,double TrajectoryError,double? Capacity=null,DateTimeOffset? Cycle=null);

    public static UsageRhythmResult? Calculate(TokenUsageReport report,IReadOnlyList<CodexWorkSession> sessions,
        DateTimeOffset now,DateTimeOffset deadline,double remainingPercent,double tokensPerPoint,
        DateTimeOffset cutoff,IReadOnlyList<PlannedCodexUse>? plans=null,bool calibrate=true,
        Func<TokenUsageRow,double?>? quotaCost=null,IReadOnlyList<QuotaHistoryEntry>? quotaHistory=null,
        Func<TokenUsageRow,double?>? actualQuotaCost=null)
    {
        now=now.ToOffset(BeijingUsage.Offset);deadline=deadline.ToOffset(BeijingUsage.Offset);
        if(deadline<=now || tokensPerPoint<=0)return null;
        var rows=report.Rows.Where(row=>row.Timestamp<=now && row.Timestamp>=cutoff && ModelIdentity.IsUserFacing(row.Model) && !row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(rows.Length==0 || quotaCost is not null && rows.Any(row=>quotaCost(row) is null))return null;
        var futureCosts=rows.ToDictionary(row=>row.ResponseId,row=>quotaCost is null ? row.Usage.TotalTokens/tokensPerPoint : quotaCost(row)!.Value);
        var actualCosts=actualQuotaCost is null ? null : rows.ToDictionary(row=>row.ResponseId,row=>actualQuotaCost(row));
        double Cost(TokenUsageRow row)=>futureCosts[row.ResponseId];
        string CalibrationKey(TokenUsageRow row)=>ModelIdentity.Normalize(row.Model)+"|"+row.ServiceTier;
        var today=BeijingUsage.Date(now);var first=BeijingUsage.Date(rows.Min(row=>row.Timestamp));
        // Train on complete calendar days, including idle days. Today only conditions its remaining hours.
        if(new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset)<cutoff)first=first.AddDays(1);
        var observedHistory=(quotaHistory??[]).Where(entry=>entry.WeeklyObservedAt<=now && entry.WeeklyRemainingPercent is not null).ToArray();
        var observed=observedHistory.Length>0 ? TaskQuotaUsage.Calculate(rows,observedHistory) : null;
        List<Day> Prepare(DateTimeOffset origin,TaskQuotaUsage? attribution)
        {
            var selected=rows.Where(row=>row.Timestamp<=origin).ToArray();
            var measured=attribution is null || actualCosts is null ? [] : selected.Select(row=>(Row:row,Observed:attribution.PointsFor(row.ResponseId),Estimated:actualCosts[row.ResponseId])).Where(item=>item.Observed is not null && item.Estimated is >0).ToArray();
            var factors=measured.GroupBy(item=>CalibrationKey(item.Row)).ToDictionary(group=>group.Key,group=>group.Sum(item=>item.Observed!.Value)/group.Sum(item=>item.Estimated!.Value));
            var lookup=selected.ToLookup(row=>BeijingUsage.Date(row.Timestamp));var result=new List<Day>();
            for(var date=first;date<=BeijingUsage.Date(origin);date=date.AddDays(1))
            {
                var bins=new double[96];var historical=new double[96];var active=new bool[96];
                foreach(var row in lookup[date])
                {
                    var value=Cost(row);
                    var historicalValue=actualCosts?.GetValueOrDefault(row.ResponseId)??value;
                    if(attribution?.PointsFor(row.ResponseId) is { } actual && actualCosts?.GetValueOrDefault(row.ResponseId) is >0 and { } mapped){value=actual*value/mapped;historicalValue=actual;}
                    else if(factors.TryGetValue(CalibrationKey(row),out var factor)){value*=factor;historicalValue*=factor;}
                    var local=row.Timestamp.ToOffset(BeijingUsage.Offset);var bin=(local.Hour*60+local.Minute)/15;bins[bin]+=value;historical[bin]+=historicalValue;active[bin]=true;
                }
                result.Add(new(date,bins,historical,active));
            }
            return result;
        }
        var days=Prepare(now,observed);
        if(days.Count<8)return null;
        var span=deadline-now;
        // Every tuning period ends before now; each origin trains solely on the preceding days.
        var origins=calibrate ? Enumerable.Range((int)Math.Ceiling(span.TotalDays),14).Select(lag=>now.AddDays(-lag)).Where(origin=>origin+span<=now && BeijingUsage.Date(origin).DayNumber-first.DayNumber>=7).ToArray() : [];
        var officialWindows=new List<(DateTimeOffset Origin,DateTimeOffset End,double Capacity,double Actual,DateTimeOffset? Cycle)>();
        foreach(var start in observedHistory.OrderBy(entry=>entry.WeeklyObservedAt).GroupBy(entry=>BeijingUsage.Date(entry.WeeklyObservedAt!.Value)).Select(group=>group.First()))
        {
            var origin=start.WeeklyObservedAt!.Value;
            if(origin<now.AddDays(-21) || origin+span>now || BeijingUsage.Date(origin).DayNumber-first.DayNumber<7 || start.WeeklyRemainingPercent<=0)continue;
            var finish=observedHistory.Where(entry=>entry.WeeklyObservedAt>origin && entry.WeeklyObservedAt<=origin+span && entry.AccountScope==start.AccountScope && entry.WeeklyResetsAt==start.WeeklyResetsAt).MaxBy(entry=>entry.WeeklyObservedAt);
            if(finish is null || finish.WeeklyObservedAt-origin<TimeSpan.FromHours(Math.Min(6,span.TotalHours/2)) || finish.WeeklyRemainingPercent>start.WeeklyRemainingPercent)continue;
            officialWindows.Add((origin,finish.WeeklyObservedAt!.Value,start.WeeklyRemainingPercent!.Value,start.WeeklyRemainingPercent.Value-finish.WeeklyRemainingPercent!.Value,start.WeeklyResetsAt));
        }
        var useObserved=officialWindows.Count>=4;
        var windows=useObserved ? officialWindows.TakeLast(14).ToArray() : origins.Select(origin=>(Origin:origin,End:origin+span,Capacity:double.NaN,Actual:double.NaN,Cycle:(DateTimeOffset?)null)).ToArray();
        var tuning=windows.OrderBy(window=>window.Origin).Select(window=>(Window:window,Days:(observed is null ? days : Prepare(window.Origin,TaskQuotaUsage.Calculate(rows.Where(row=>row.Timestamp<=window.Origin).ToArray(),observedHistory.Where(entry=>entry.WeeklyObservedAt<=window.Origin))))
            .Select(day=>day with{Bins=day.HistoricalBins}).ToArray())).ToArray();
        var candidates=Methods.Select(method=>(Method:method,Errors:tuning.Select((item,index)=>
        {
            var error=Evaluate(item.Days,days,item.Window.Origin,item.Window.End,method);
            return useObserved ? error with{Actual=item.Window.Actual,Capacity=item.Window.Capacity,Cycle=item.Window.Cycle,TrajectoryError=Math.Abs(Math.Min(item.Window.Capacity,error.Predicted)-item.Window.Actual)} : error;
        }).OfType<Error>().ToArray())).ToArray();
        var chosen=calibrate && origins.Length>=4 ? candidates.MinBy(candidate=>candidate.Errors.Average(error=>error.TrajectoryError)) : candidates[0];
        var relevantPlans=(plans??[]).Where(plan=>plan.Date>=today && new DateTimeOffset(plan.Date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset)<deadline).ToDictionary(plan=>plan.Date);
        var events=Predict(days,now,deadline,chosen.Method,relevantPlans);var total=events.Sum(item=>item.Cost);
        var errors=calibrate && relevantPlans.Count==0 ? chosen.Errors : [];
        // Zero balance censors demand; it is not proof that consumption would have stopped at that amount.
        double Scale(IEnumerable<Error> sample)
        {
            var uncensored=sample.Where(error=>error.Capacity is { } capacity && error.Actual<capacity && error.Predicted>0).ToArray();
            return useObserved && uncensored.Length>=4 ? (uncensored.Sum(error=>error.Actual)+1)/(uncensored.Sum(error=>error.Predicted)+1) : 1;
        }
        var factor=Scale(errors);
        var priorScales=errors.Select((_,index)=>Scale(errors.Take(index))).ToArray();
        var balanceErrors=errors.Select((error,index)=>Math.Abs(error.Actual-Math.Min(error.Capacity??double.PositiveInfinity,error.Predicted*priorScales[index]))).ToArray();
        var ticks=Enumerable.Range(0,(int)Math.Ceiling(span.TotalHours)+1).Select(hour=>now.AddHours(hour)).Concat(Enumerable.Range(1,(int)Math.Ceiling(span.TotalDays)).Select(day=>new DateTimeOffset(now.Date,BeijingUsage.Offset).AddDays(day))).Append(deadline).Where(at=>at>=now && at<=deadline).Distinct().Order().ToArray();
        var points=new List<RhythmPoint>();var consumed=0d;var position=0;DateTimeOffset? exhausted=remainingPercent<=0 ? now : null;
        foreach(var tick in ticks)
        {
            while(position<events.Length && events[position].At<=tick)
            {
                var item=events[position++];var cost=item.Cost*factor;
                if(exhausted is null && cost>0 && consumed+cost>=remainingPercent)
                {
                    var remainder=(item.At.Minute%15)+item.At.Second/60d;
                    var duration=Math.Min(remainder>0 ? remainder : 15,(item.At-now).TotalMinutes);
                    exhausted=relevantPlans.Count>0 ? item.At : item.At.AddMinutes(-duration*(1-(remainingPercent-consumed)/cost));
                }
                consumed+=cost;
            }
            var balance=Math.Max(0,remainingPercent-consumed);points.Add(new(tick,balance,balance,balance));
        }
        if(exhausted is { } crossing && !points.Any(point=>point.At==crossing)){points.Add(new(crossing,0,0,0));points.Sort((left,right)=>left.At.CompareTo(right.At));}
        // Compare predicted demand/balance with prior observed outcomes. Overlapping windows share one cycle's weight.
        var risk=exhausted is null ? 0d : 100d;
        if(useObserved && errors.Length>=4 && remainingPercent>0)
        {
            var score=total*factor/remainingPercent;var exhaustedWeight=0d;var totalWeight=0d;
            for(var i=0;i<errors.Length;i++)
            {
                var error=errors[i];var historicalScore=error.Predicted*priorScales[i]/error.Capacity!.Value;
                var cycleWindows=errors.Count(other=>other.Cycle is { } reset && error.Cycle is { } cycle && Math.Abs((reset-cycle).TotalMinutes)<=30);
                var weight=Math.Exp(-Math.Abs(Math.Log((historicalScore+.1)/(score+.1))))/cycleWindows;
                totalWeight+=weight;if(error.Actual>=error.Capacity)exhaustedWeight+=weight;
            }
            risk=100*(exhaustedWeight+.5)/(totalWeight+1);
        }
        var visible=sessions.Where(session=>session.StartedAt<=now && session.StartedAt>=now.AddDays(-28)).Select(session=>session.EndedAt>now ? session with{EndedAt=now} : session).OrderBy(session=>session.StartedAt).ToArray();
        var blocks=new List<CodexWorkSession>();
        foreach(var session in visible.Where(session=>session.EndedAt is not null))
        {
            if(blocks.Count>0 && session.StartedAt<=blocks[^1].EndedAt!.Value.AddMinutes(30)){var last=blocks[^1];blocks[^1]=last with{EndedAt=last.EndedAt>session.EndedAt ? last.EndedAt : session.EndedAt};}
            else blocks.Add(session);
        }
        var history=days.Where(day=>day.Date<today && day.Date>=today.AddDays(-28)).ToArray();
        var quiet=QuietPeriod(history,today);
        return new(points,risk,exhausted,exhausted,exhausted,history.Length,history.Count(day=>day.Total>0),blocks.Count,
            blocks.Count==0 ? 0 : Median(blocks.Select(session=>(session.EndedAt!.Value-session.StartedAt).TotalMinutes)),(long)Math.Round(points[^1].Median*tokensPerPoint),relevantPlans.Count>0)
        {
            CalibrationCases=errors.Length,CalibrationSamples=errors.Length,RawExhaustionPercent=exhausted is null ? 0 : 100,
            BacktestMeanAbsolutePoints=balanceErrors.Length>0 ? balanceErrors.Average() : null,
            ForecastMethod=$"{chosen.Method.HalfLife:0}d/conditional-activity/{(chosen.Method.TypicalLoad ? "typical" : "mean")}",
            ObservedQuotaCoverage=observed?.ForRows(rows).Coverage??0,
            QuietStartMinute=quiet?.Start,QuietEndMinute=quiet?.End,
            UsesObservedCalibration=useObserved,
            CommonStartHours=visible.GroupBy(session=>session.StartedAt.ToOffset(BeijingUsage.Offset).Hour).OrderByDescending(group=>group.Count()).Take(3).Select(group=>group.Key).Order().ToArray()
        };
    }

    private static Error Evaluate(IReadOnlyList<Day> training,IReadOnlyList<Day> days,DateTimeOffset origin,DateTimeOffset end,Method method)
    {
        var predicted=Predict(training,origin,end,method,null);
        var actual=days.Where(day=>day.Date>=BeijingUsage.Date(origin) && day.Date<=BeijingUsage.Date(end)).SelectMany(day=>day.HistoricalBins.Select((cost,index)=>(At:new DateTimeOffset(day.Date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset).AddMinutes((index+1)*15),Cost:cost))).Where(item=>item.At>origin && item.At<=end).OrderBy(item=>item.At).ToArray();
        var p=0;var a=0;var pTotal=0d;var aTotal=0d;var loss=0d;var count=0;
        for(var tick=origin.AddHours(6);tick<end.AddHours(6);tick=tick.AddHours(6))
        {
            var at=tick<end ? tick : end;while(p<predicted.Length && predicted[p].At<=at)pTotal+=predicted[p++].Cost;while(a<actual.Length && actual[a].At<=at)aTotal+=actual[a++].Cost;loss+=Math.Abs(pTotal-aTotal);count++;
        }
        return new(pTotal,aTotal,loss/count);
    }

    private static (DateTimeOffset At,double Cost)[] Predict(IReadOnlyList<Day> days,DateTimeOffset now,DateTimeOffset end,Method method,IReadOnlyDictionary<DateOnly,PlannedCodexUse>? plans)
    {
        if(plans is null || plans.Count==0)return PredictHabits(days,now,end,method);
        var today=BeijingUsage.Date(now);var history=days.Where(day=>day.Date<today && day.Date>=today.AddDays(-28)).ToArray();
        var current=days.FirstOrDefault(day=>day.Date==today);var minute=now.Hour*60+now.Minute;var events=new List<(DateTimeOffset At,double Cost)>();
        for(var date=today;new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset)<end;date=date.AddDays(1))
        {
            var matchedWeekdays=history.Count(day=>day.Date.DayOfWeek==date.DayOfWeek)>=2;
            var weights=history.Select(day=>Math.Pow(.5,(today.DayNumber-day.Date.DayNumber)/method.HalfLife)*(matchedWeekdays ? day.Date.DayOfWeek==date.DayOfWeek ? 1 : 0 : Weekend(day.Date)==Weekend(date) ? 1 : 0)).ToArray();
            var weight=weights.Sum();if(weight<=0)continue;
            var start=new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset);
            var bins=Enumerable.Range(0,96).Select(index=>history.Select((day,i)=>(start.AddMinutes((index+1)*15)<=now.AddHours(1) ? day.Bins[index] : day.HistoricalBins[index])*weights[i]).Sum()/weight).ToArray();
            if(date==today && current is not null)
            {
                var before=Math.Clamp(minute/15,0,96);var expected=bins.Take(before).Sum();var observed=current.Bins.Take(before).Sum();
                // Today's intensity changes only today's remaining activity, not the whole week.
                if(expected>0 && observed>0){var scale=Math.Clamp(Math.Sqrt((observed+expected)/(2*expected)),.5,2);for(var index=before;index<96;index++)bins[index]*=scale;}
            }
            var plan=plans?.GetValueOrDefault(date);
            if(plan is{DurationMinutes:0})continue;
            if(plan is{DurationMinutes:>0})
            {
                var activeMinutes=history.Where(day=>day.Total>0).Select(day=>day.Bins.Count(cost=>cost>0)*15d).DefaultIfEmpty(15).Average();var cost=bins.Sum()*plan.DurationMinutes/activeMinutes;var pieces=Math.Max(1,(int)Math.Ceiling(plan.DurationMinutes/15d));
                for(var index=1;index<=pieces;index++){var at=start.AddMinutes(plan.StartMinute+plan.DurationMinutes*index/(double)pieces);if(at>now && at<=end)events.Add((at,cost/pieces));}
            }
            else for(var index=0;index<96;index++){var at=start.AddMinutes((index+1)*15);if(at>now && at<=end && bins[index]>0)events.Add((at,bins[index]));}
        }
        return events.OrderBy(item=>item.At).ToArray();
    }
    private static (DateTimeOffset At,double Cost)[] PredictHabits(IReadOnlyList<Day> days,DateTimeOffset now,DateTimeOffset end,Method method)
    {
        var today=BeijingUsage.Date(now);
        var history=days.Where(day=>day.Date<today && day.Date>=today.AddDays(-28)).ToArray();
        var byDate=days.ToDictionary(day=>day.Date);
        var currentBin=(now.Hour*60+now.Minute)/15;
        double Recent(DateOnly date,bool active)
        {
            var total=0d;
            for(var offset=-16;offset<0;offset++)
            {
                var bin=currentBin+offset;var d=bin<0 ? date.AddDays(-1) : date;
                if(byDate.TryGetValue(d,out var day))total+=active ? day.Active[(bin+96)%96] ? 1 : 0 : day.HistoricalBins[(bin+96)%96];
            }
            return total;
        }
        var recent=Recent(today,false);var recentActivity=Recent(today,true);
        var recentScale=history.Select(day=>Recent(day.Date,false)).Where(value=>value>0).DefaultIfEmpty(1).Average();
        var distances=history.Select(day=>Math.Abs(Recent(day.Date,true)-recentActivity)/4+
            Math.Abs(Math.Log((Recent(day.Date,false)+recentScale)/(recent+recentScale)))).ToArray();
        var activeCounts=history.Select(day=>day.Active.Count(value=>value)).ToArray();
        var scenarioTotals=history.Select(day=>day.Bins.Sum()).ToArray();
        var activeTransitions=0d;var continuedTransitions=0d;
        foreach(var day in history)
        for(var bin=0;bin<95;bin++)if(day.Active[bin]){activeTransitions++;if(day.Active[bin+1])continuedTransitions++;}
        var continuation=(continuedTransitions+1)/(activeTransitions+2);
        var lastActive=-1;var recentCost=0d;var recentBins=0;
        for(var offset=1;offset<=4;offset++)
        {
            var bin=currentBin-offset;var date=bin<0 ? today.AddDays(-1) : today;
            if(!byDate.TryGetValue(date,out var day) || !day.Active[(bin+96)%96])continue;
            if(lastActive<0)lastActive=offset;
            recentCost+=day.Bins[(bin+96)%96];recentBins++;
        }
        var events=new List<(DateTimeOffset At,double Cost)>();
        for(var date=today;new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset)<end;date=date.AddDays(1))
        {
            var knownDayType=history.Count(day=>Weekend(day.Date)==Weekend(date))>=4;
            var weights=history.Select(day=>Math.Pow(.5,(today.DayNumber-day.Date.DayNumber)/method.HalfLife)*
                (day.Date.DayOfWeek==date.DayOfWeek ? 2 : Weekend(day.Date)==Weekend(date) ? 1 : knownDayType ? 0 : .5)).ToArray();
            var loadScale=1d;
            if(method.TypicalLoad && weights.Sum()>0)
            {
                var values=history.Select((day,i)=>(day.Total,Weight:weights[i])).OrderBy(item=>item.Total).ToArray();
                var seen=0d;var typical=0d;
                foreach(var value in values){seen+=value.Weight;typical=value.Total;if(seen>=weights.Sum()/2)break;}
                var mean=history.Select((day,i)=>day.Total*weights[i]).Sum()/weights.Sum();
                if(mean>0)loadScale=typical/mean;
            }
            var start=new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset);
            for(var bin=0;bin<96;bin++)
            {
                var binStart=start.AddMinutes(bin*15);var binEnd=binStart.AddMinutes(15);
                if(binEnd<=now || binStart>=end)continue;
                var at=binEnd<end ? binEnd : end;var from=binStart>now ? binStart : now;
                // Condition the next working block on the last four observed hours, fading back to the calendar rhythm.
                var influence=Math.Exp(-(at-now).TotalHours/6);
                var sum=0d;var weight=0d;var activeWeight=0d;var activeTotal=0d;var costTotal=0d;
                for(var i=0;i<history.Length;i++)
                {
                    var day=history[i];
                    var w=weights[i]*Math.Exp(-influence*distances[i]);
                    var scenario=at<=now.AddHours(1);
                    sum+=w*(scenario ? day.Bins[bin] : day.HistoricalBins[bin]);weight+=w;
                    if(day.Active[bin])activeWeight+=w;
                    activeTotal+=w*activeCounts[i];costTotal+=w*(scenario ? scenarioTotals[i] : day.Total);
                }
                // Sparse clock slots borrow the typical active-slot intensity, not another day's expensive outlier.
                var prior=4*weight/history.Length;
                var expected=activeWeight>0 && activeTotal>0 && weight>0 ? (sum+prior*costTotal/activeTotal)/(activeWeight+prior)*activeWeight/weight*loadScale : 0;
                // Actual late-night activity can override the quiet clock profile, but cannot imply all-night work.
                if(lastActive>0 && at<=now.AddHours(1))
                {
                    var persistence=Math.Pow(continuation,lastActive-1+(at-now).TotalMinutes/15);
                    expected=expected*(1-persistence)+recentCost/recentBins*persistence;
                }
                if(expected>0)events.Add((at,expected*(at-from).TotalMinutes/15));
            }
        }
        return events.ToArray();
    }
    private static (int Start,int End)? QuietPeriod(IReadOnlyList<Day> history,DateOnly today)
    {
        if(history.Count(day=>day.Active.Any(value=>value))<7)return null;
        var weights=history.Select(day=>Math.Pow(.5,(today.DayNumber-day.Date.DayNumber)/7d)).ToArray();
        var low=Enumerable.Range(0,24).Select(hour=>history.Select((day,i)=>day.Active.Skip(hour*4).Take(4).Any(value=>value) ? weights[i] : 0).Sum()/weights.Sum()<=.2).ToArray();
        var longest=0;var start=0;
        for(var hour=0;hour<24;hour++)
        {
            if(!low[hour] || low[(hour+23)%24])continue;
            var length=0;while(length<24 && low[(hour+length)%24])length++;
            if(length>longest){longest=length;start=hour;}
        }
        // Broad inactivity from sparse logging is not evidence of a sleep window.
        return longest is >=4 and <=12 ? (start*60,(start+longest)%24*60) : null;
    }
    private static bool Weekend(DateOnly date)=>date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
    private static double Median(IEnumerable<double> source){var values=source.Order().ToArray();return values.Length%2==0 ? (values[values.Length/2-1]+values[values.Length/2])/2 : values[values.Length/2];}
}
