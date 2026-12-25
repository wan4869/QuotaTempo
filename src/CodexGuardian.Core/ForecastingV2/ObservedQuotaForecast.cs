namespace CodexGuardian.Core.ForecastingV2;

// Official balances determine consumption intensity. Local activity is a habit hint,
// not proof of account-wide coverage or of when the user sleeps.
public static class ObservedQuotaForecast
{
    private sealed record Hour(DateOnly Date,int ClockSlot,double Exposure,double Drop,double Weight);

    public static ForecastOutput Calculate(EvidenceView view)
    {
        var input=view.Input;var now=input.Now;var epoch=view.Epoch!;var latest=epoch.Latest;
        var historical = view.Quotas.ToArray();
        // Apply the chart's isolated-stale-rebound rule only to observations known now.
        for (var i = 1; i + 1 < historical.Length; i++)
        {
            var previous = historical[i - 1];
            var point = historical[i];
            var next = historical[i + 1];
            if (!point.ExplicitRestore && !next.ExplicitRestore && point.Remaining < 100 &&
                point.Remaining > previous.Remaining && next.Remaining <= previous.Remaining &&
                point.ResetsAt > point.ObservedAt && previous.ResetsAt > previous.ObservedAt &&
                Math.Abs((point.ResetsAt - previous.ResetsAt).TotalMinutes) <= 30 &&
                Math.Abs((next.ResetsAt - point.ResetsAt).TotalMinutes) <= 30)
                historical[i] = point with { Remaining = previous.Remaining };
        }
        view = view with { Quotas = historical };

        var today=BeijingClock.Date(now);
        var cutoff=BeijingClock.Midnight(now).AddDays(-input.Options.HistoryDays);
        var cells=new Dictionary<(DateOnly Date,int Hour),(double Exposure,double Drop)>();
        var intervals=0;
        for(var i=1;i<view.Quotas.Count;i++)
        {
            var a=view.Quotas[i-1];var b=view.Quotas[i];
            var hours=(b.ObservedAt-a.ObservedAt).TotalHours;
            if(hours<=0 || (hours>1.5 && a.Remaining!=b.Remaining) || !SameCycle(a,b) ||
                a.Remaining<=0 || b.ObservedAt>a.ResetsAt || b.ObservedAt<=cutoff || b.ExplicitRestore)continue;
            var drop=a.Remaining-b.Remaining;intervals++;
            var cursor=a.ObservedAt>cutoff ? a.ObservedAt : cutoff;
            while(cursor<b.ObservedAt)
            {
                var local=cursor.ToOffset(BeijingClock.Offset);
                var next=new DateTimeOffset(local.Year,local.Month,local.Day,local.Hour,local.Minute/15*15,0,BeijingClock.Offset).AddMinutes(15);
                var end=next<b.ObservedAt ? next : b.ObservedAt;
                var exposure=(end-cursor).TotalHours;
                var key=(BeijingClock.Date(cursor),local.Hour*4+local.Minute/15);var previous=cells.GetValueOrDefault(key);
                cells[key]=(previous.Exposure+exposure,previous.Drop+drop*exposure/hours);
                cursor=end;
            }
        }
        var samples=cells.Select(p=>new Hour(p.Key.Date,p.Key.Hour,p.Value.Exposure,p.Value.Drop,
            Math.Pow(.5,(today.DayNumber-p.Key.Date.DayNumber)/Math.Min(3,input.Options.HalfLifeDays)))).ToArray();
        var observedHours=samples.Sum(p=>p.Exposure);
        var days=samples.Select(p=>p.Date).Distinct().Count();
        if(observedHours<6 || days<2)
            return new(ForecastStatus.InsufficientEvidence,RiskGrade.Unknown,
                "连续额度记录不足：需要至少两个观测日、累计六小时；未记录时段不记为零。",epoch,null,[],[],null,null,null,null,days,intervals,0,
                ["按账号的真实余额观测推演，本机活动只作为使用习惯线索。"]){Basis="quota-observation"};

        // Same-clock observed periods train occurrence and amount separately.
        // Observed zero drops remain in exposure; missing observations are excluded.
        var full=samples.Where(s=>s.Date<today).ToArray();
        var global=full.Length>0 ? full.Sum(s=>s.Drop*s.Weight)/full.Sum(s=>s.Exposure*s.Weight) : 0;
        var bySlot=full.GroupBy(s=>s.ClockSlot).ToDictionary(g=>g.Key,g=>g.ToArray());
        var rates=new double[7,96];var probabilities=new double[7,96];
        for(var week=0;week<7;week++)for(var slot=0;slot<96;slot++)
        {
            double observed=0,positive=0,amount=0;
            foreach(var sample in bySlot.GetValueOrDefault(slot,[]))
            {
                var weight=sample.Weight*(sample.Date.DayOfWeek==(DayOfWeek)week ? 2 :
                    Weekend(sample.Date.DayOfWeek)==Weekend((DayOfWeek)week) ? 1 : .5);
                observed+=sample.Exposure*weight;
                if(sample.Drop>0){positive+=sample.Exposure*weight;amount+=sample.Drop*weight;}
            }
            var probability=observed>0 ? positive/observed : 0;
            var intensity=positive>0 ? amount/positive : 0;
            probabilities[week,slot]=probability;
            rates[week,slot]=probability*intensity;
        }
        double Rate(DateTimeOffset when){var local=when.ToOffset(BeijingClock.Offset);return rates[(int)local.DayOfWeek,local.Hour*4+local.Minute/15];}
        double ActivityProbability(DateTimeOffset when){var local=when.ToOffset(BeijingClock.Offset);return probabilities[(int)local.DayOfWeek,local.Hour*4+local.Minute/15];}
        var daily=full.GroupBy(s=>s.Date).Where(g=>g.Sum(s=>s.Exposure)>=12)
            .Select(g=>g.Sum(s=>s.Drop)/g.Sum(s=>s.Exposure)).Order().ToArray();
        var stress=global>0 && daily.Length>=3 ? Math.Max(1,Bands.Quantile(daily,.75)/global) : 1;
        var balance=Math.Max(0,latest.Remaining);
        double PressureRate(DateTimeOffset when)=>Rate(when)*stress;
        var lower=Math.Max(0,latest.Remaining-latest.RoundingHalfWidth);
        var upper=Math.Min(100,latest.Remaining+latest.RoundingHalfWidth);
        var current=new AmountBand(lower,balance,upper);
        var points=new List<ForecastPoint>{new(now,current)};
        double centralSpent=0,stressSpent=0,lightSpent=0;
        DateTimeOffset? exhausted=balance<=0 ? now : null,pressure=lower<=0 ? now : null;
        var observations=view.Quotas.Where(q=>q.ObservedAt<=now && q.AvailableAt<=now).OrderBy(q=>q.ObservedAt).ToArray();
        int AtOrBefore(DateTimeOffset target)
        {
            int left=0,right=observations.Length;
            while(left<right){var middle=left+(right-left)/2;if(observations[middle].ObservedAt<=target)left=middle+1;else right=middle;}
            return left-1;
        }
        var resetChanges=new int[observations.Length];
        for(var i=1;i<observations.Length;i++)resetChanges[i]=resetChanges[i-1]+(observations[i].ExplicitRestore ||
            !SameCycle(observations[i-1],observations[i]) ? 1 : 0);
        // A short bracket estimates its interior balance. Equal observations can also
        // identify a flat interval in the same quota cycle. Long horizons can use a wider bracket.
        (int Index, double Balance)? Locate(DateTimeOffset target, bool longWindow = false, int interpolationMinutes = 40, bool includeLongQuiet = false)
        {
            var index = AtOrBefore(target);
            if (index < 0) return null;
            var point = observations[index];
            if (point.ObservedAt == target) return (index, point.Remaining);
            if (index + 1 < observations.Length && resetChanges[index + 1] == resetChanges[index])
            {
                var next = observations[index + 1];
                var gap = next.ObservedAt - point.ObservedAt;
                if (point.Remaining == next.Remaining && (includeLongQuiet || gap <= TimeSpan.FromHours(longWindow ? 12 : 3)))
                    return (index, point.Remaining);
                if (gap <= TimeSpan.FromMinutes(interpolationMinutes))
                    return (index, point.Remaining + (next.Remaining - point.Remaining) *
                        ((target - point.ObservedAt) / gap));
            }
            return target - point.ObservedAt <= TimeSpan.FromMinutes(20) ? (index, point.Remaining) : null;
        }

        var rows = input.LocalModels.Where(row => row.At >= cutoff.AddHours(-3) && row.At <= now)
            .OrderBy(row => row.At).ToArray();
        int AfterRow(DateTimeOffset target)
        {
            int left = 0, right = rows.Length;
            while (left < right)
            {
                var middle = left + (right - left) / 2;
                if (rows[middle].At <= target) left = middle + 1;
                else right = middle;
            }
            return left;
        }

        var recentCount = rows.Length - AfterRow(now.AddHours(-3));
        var model = input.SelectedMode?.Model ?? (recentCount > 0 ? rows[^1].Model : null);
        // Use a common Token mix only to compare model cost classes. The measured
        // historical balance change is kept intact, including any non-local usage.
        var comparisonShape = new TokenUsageCounters(10000, 5000, 0, 1000, 0, 11000);
        var selectedRate = model is null ? null : CreditTokenProjection.IncludedWeight(model, comparisonShape, null);
        var rated = new int[rows.Length + 1];
        var totalRate = new double[rows.Length + 1];
        for (var i = 0; i < rows.Length; i++)
        {
            var rate = CreditTokenProjection.IncludedWeight(rows[i].Model, comparisonShape, null);
            rated[i + 1] = rated[i] + (rate is > 0 ? 1 : 0);
            totalRate[i + 1] = totalRate[i] + (rate ?? 0);
        }

        var currentBefore = Locate(now.AddHours(-3));
        var currentDrop = currentBefore is {} currentStart && resetChanges[currentStart.Index] == resetChanges[^1]
            ? Math.Max(0, currentStart.Balance - latest.Remaining) : (double?)null;
        var analogStarts = new List<(int Index, DateTimeOffset At, double Weight, double Balance, int RowIndex, bool LongOnly)>();
        for(var date=BeijingClock.Date(cutoff);date<today;date=date.AddDays(1))
        {
            var target=new DateTimeOffset(date.ToDateTime(TimeOnly.FromDateTime(now.ToOffset(BeijingClock.Offset).DateTime)),BeijingClock.Offset);
            var shortStart = Locate(target);
            var resolved = shortStart ?? Locate(target, longWindow: true);
            if (resolved is not {} start || start.Balance <= 0) continue;
            var weekWeight=date.DayOfWeek==now.ToOffset(BeijingClock.Offset).DayOfWeek ? 2 : Weekend(date.DayOfWeek)==Weekend(now.ToOffset(BeijingClock.Offset).DayOfWeek) ? 1 : .5;
            var weight = weekWeight * Math.Pow(.5, (today.DayNumber - date.DayNumber) / input.Options.HalfLifeDays);
            var previous = Locate(target.AddHours(-3));
            if (currentDrop is {} recent && previous is {} past && resetChanges[past.Index] == resetChanges[start.Index])
            {
                var priorDrop = Math.Max(0, past.Balance - start.Balance);
                weight /= 1 + .5 * Math.Abs(Math.Log(1 + recent) - Math.Log(1 + priorDrop));
            }
            var rowIndex = AfterRow(target);
            var priorCount = rowIndex - AfterRow(target.AddHours(-3));
            weight /= 1 + .25 * Math.Abs(Math.Log(1 + recentCount) - Math.Log(1 + priorCount));
            analogStarts.Add((start.Index, target, weight, start.Balance, rowIndex, shortStart is null));
        }
        double TypicalCumulative(double hours,double prior)
        {
            var values=new List<(double Value,double Weight)>();
            foreach(var start in analogStarts)
            {
                var target=start.At.AddHours(hours);if(target>now)continue;
                var longWindow = hours >= 12;
                if (start.LongOnly && !longWindow) continue;
                if (Locate(target, longWindow) is not {} endpoint || resetChanges[endpoint.Index] != resetChanges[start.Index] ||
                    target > observations[start.Index].ResetsAt) continue;
                var weight = start.Weight;
                var modelEnd = AfterRow(start.At.AddHours(Math.Min(hours, 3)));
                var pricedModels = rated[modelEnd] - rated[start.RowIndex];
                if (selectedRate is > 0 && modelEnd - start.RowIndex >= 3 && pricedModels > 0)
                {
                    var historicalRate = (totalRate[modelEnd] - totalRate[start.RowIndex]) / pricedModels;
                    var distance = Math.Abs(Math.Log(selectedRate.Value / historicalRate));
                    weight /= 1 + Math.Min(3, distance) * Math.Min(1, 6 / hours);
                }
                values.Add((Math.Max(0, start.Balance - endpoint.Balance), weight));
            }
            if(values.Count<3)return prior;
            var total=values.Sum(p=>p.Weight);double cumulative=0;
            foreach(var value in values.OrderBy(p=>p.Value)){cumulative+=value.Weight;if(cumulative>=total*.5)return value.Value;}
            return prior;
        }
        var targets = new List<(DateTimeOffset End, double Amount)>();
        double rawCumulative = 0;
        for (var start = now; start < epoch.Deadline;)
        {
            var end = BeijingClock.Floor(start).AddMinutes(15);
            if (end > epoch.Deadline) end = epoch.Deadline;
            rawCumulative += Rate(start.AddTicks((end - start).Ticks / 2)) * (end - start).TotalHours;
            targets.Add((end, TypicalCumulative((end - now).TotalHours, rawCumulative)));
            start = end;
        }
        var typicalAmounts = targets.Select(target => target.Amount).ToArray();
        ReconcileCumulative(typicalAmounts);
        var demand = new DemandStep[targets.Count];
        var at = now;
        double priorSpent = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var end = targets[i].End;
            var middle = at.AddTicks((end - at).Ticks / 2);
            var use = Math.Max(0, typicalAmounts[i] - priorSpent);
            var high = Math.Max(use, PressureRate(middle) * (end - at).TotalHours);
            demand[i] = new(at, end, Bands.Unknown, new(use / stress, use, high), ActivityProbability(middle));
            priorSpent += use;
            at = end;
        }

        ObservedQuotaBlocks.Apply(demand, observations, resetChanges,
            time => Locate(time, longWindow: true, interpolationMinutes: 60, includeLongQuiet: true),
            now, cutoff, input.Options.HalfLifeDays, stress);

        foreach (var step in demand)
        {
            var use = step.QuotaDemand.Center!.Value;
            var high = step.QuotaDemand.Upper!.Value;
            var duration = step.To - step.From;
            if (exhausted is null && use > 0 && centralSpent + use >= balance)
                exhausted = step.From.AddTicks((long)(duration.Ticks * Math.Clamp((balance - centralSpent) / use, 0, 1)));
            if (pressure is null && high > 0 && stressSpent + high >= lower)
                pressure = step.From.AddTicks((long)(duration.Ticks * Math.Clamp((lower - stressSpent) / high, 0, 1)));
            centralSpent += use;
            stressSpent += high;
            lightSpent += step.QuotaDemand.Lower;
            points.Add(new(step.To, new(Math.Max(0, lower - stressSpent),
                Math.Max(0, balance - centralSpent), Math.Max(0, upper - lightSpent))));
        }
        var newQuota = demand.Select(step => step.QuotaDemand).ToArray();
        var calibration=new CalibrationResult(new Dictionary<string,CostFactor>(),[],[],0,0);
        var budget=!view.Input.Options.CalculateDailyBudget ? null : BudgetPolicy.Calculate(view,calibration,current,demand,newQuota,
            Enumerable.Repeat(Bands.Zero,demand.Length).ToArray(),[]);
        var risk=exhausted.HasValue ? RiskGrade.High : pressure.HasValue ? RiskGrade.Watch : RiskGrade.Low;
        var notes=new[]{
            $"使用 {days} 个观测日、{observedHours:0.#} 小时的官方额度记录，按星期和 15 分钟时段建模。",
            "比较相近时刻的历史整段额度变化，按最近三小时的活动、周额度变化和已知模型调整样本权重；预测越远，模型的影响越小。",
            "近程比较相似历史时段；12 小时后的异常高估按实测整段校正，24 小时后用同钟点的 12 小时历史总量估计。",
            "整段总量按历史各小时的活动分布，不逐格叠加高耗时段；整段样本不足时使用实测额度下降除以对应的观测跨度。",
            "当前突发高消耗不延伸到后续所有清醒时间，未硬设睡眠时长；整段样本少于三段时使用原有的十五分钟历史时段估计。",
            "缺失观测不记作零。短间隔可估计区间内余额；同周期且前后余额相同的长间隔计入已观测平段，重置时间小幅抖动沿用现有周期规则。区间内分配是估计。",
            "远期曲线和耗尽时刻是历史使用情景，越远越依赖整段样本；压力走势反映历史较高消耗。Token 余额按模型和调用组成换算。"};
        return new(ForecastStatus.LimitedEvidence,risk,exhausted.HasValue ? "按历史活跃时段预计会在重置前用完。" : "按历史活跃时段预计可维持至重置。",
            epoch,current,points,demand,exhausted,pressure,!exhausted.HasValue,budget,days,intervals,0,notes){Basis="quota-observation"};
    }
    // Pool adjacent estimates if they would make cumulative consumption decrease.
    // Reconcile one day at a time so distant forecasts do not revise the first day.
    private static void ReconcileCumulative(double[] amounts)
    {
        const int stepsPerDay = 96;
        for (var first = 0; first < amounts.Length; first += stepsPerDay)
        {
            var limit = Math.Min(first + stepsPerDay, amounts.Length);
            var blocks = new List<(int From, int To, double Total)>();
            for (var i = first; i < limit; i++)
            {
                blocks.Add((i, i + 1, amounts[i]));
                while (blocks.Count >= 2)
                {
                    var left = blocks[^2];
                    var right = blocks[^1];
                    if (left.Total / (left.To - left.From) <= right.Total / (right.To - right.From)) break;
                    blocks.RemoveAt(blocks.Count - 1);
                    blocks[^1] = (left.From, right.To, left.Total + right.Total);
                }
            }
            foreach (var block in blocks)
                Array.Fill(amounts, block.Total / (block.To - block.From), block.From, block.To - block.From);
        }
    }

    private static bool SameCycle(QuotaSample a, QuotaSample b) =>
        !b.ExplicitRestore && b.Remaining <= a.Remaining &&
        Math.Abs((b.ResetsAt - a.ResetsAt).TotalMinutes) <= 30;

    private static bool Weekend(DayOfWeek day)=>day is DayOfWeek.Saturday or DayOfWeek.Sunday;
}






