using CodexGuardian.Core.ForecastingV2;
namespace CodexGuardian.Tests;
public sealed class IntermittentQuotaForecastTests
{
    private static readonly DateTimeOffset Now=new(2026,11,8,9,0,0,TimeSpan.FromHours(8));
    private static EvidenceView Input(bool burst=false)
    {
        var scope=new ScopeKey("test","codex");var samples=new List<QuotaSample>();
        for(var d=21;d>=1;d--){var start=Now.AddDays(-d);var value=100d;for(var slot=0;slot<=52;slot++){if(slot==5)value-=2;var at=start.AddMinutes(slot*15);samples.Add(new(scope,at,at,start.AddDays(7),value));}}
        if(burst)samples.Add(new(scope,Now.AddMinutes(-15),Now.AddMinutes(-15),Now.AddDays(2),99));
        samples.Add(new(scope,Now,Now,Now.AddDays(2),90));
        var input=new ForecastInput(scope,Now,[],samples,[],[]){Options=new(){UseQuotaObservationModel=true}};
        return new(input,[],samples,[],[],new("test",null,Now.AddDays(2),samples[^1],false));
    }
    [Fact] public void WeeklyCurveDoesNotRequireDailyTokenBudget()
    {
        var view=Input();
        var expected=ObservedQuotaForecast.Calculate(view);
        var actual=ObservedQuotaForecast.Calculate(view with
            {Input=view.Input with {Options=view.Input.Options with {CalculateDailyBudget=false}}});
        Assert.Null(actual.Budget);
        Assert.Equal(expected.Points.ToArray(),actual.Points.ToArray());
        Assert.NotEmpty(actual.Points);
    }
    [Fact] public void OneQuarterHourOfWorkDoesNotFillTheOtherThreeQuarters()
    {
        var output=ObservedQuotaForecast.Calculate(Input());
        var afterWork=output.Points.Single(p=>p.At==Now.AddMinutes(75)).Remaining.Center;
        var afterPause=output.Points.Single(p=>p.At==Now.AddHours(4)).Remaining.Center;
        Assert.Equal(88,afterWork!.Value,6);Assert.Equal(afterWork,afterPause);
    }
    [Fact] public void CurrentBurstCannotBecomeTheNextDaysPermanentSpeed()
    {
        var normal=ObservedQuotaForecast.Calculate(Input());var burst=ObservedQuotaForecast.Calculate(Input(true));
        Assert.Equal(normal.Points,burst.Points);
    }
    [Fact] public void OneHistoricalSurgeDoesNotBecomeTypicalDayDemand()
    {
        var view=Input();var surgeDay=DateOnly.FromDateTime(Now.AddDays(-1).DateTime);
        var quotas=view.Quotas.Select(q=>DateOnly.FromDateTime(q.ObservedAt.ToOffset(TimeSpan.FromHours(8)).DateTime)==surgeDay && q.Remaining<100 ? q with{Remaining=40} : q).ToArray();
        var ordinary=ObservedQuotaForecast.Calculate(view);var surge=ObservedQuotaForecast.Calculate(view with{Quotas=quotas,Input=view.Input with{Quotas=quotas}});
        Assert.Equal(ordinary.Points.Single(p=>p.At==Now.AddHours(4)).Remaining.Center,surge.Points.Single(p=>p.At==Now.AddHours(4)).Remaining.Center);
    }
    [Fact] public void RecentModelSelectionFavorsComparableObservedConsumption()
    {
        const string heavy = "gpt-6-astra", light = "gpt-6-luna";
        var scope = new ScopeKey("test", "codex");
        var samples = new List<QuotaSample>();
        var models = new List<LocalModelHint>();
        for (var day = 20; day >= 1; day--)
        {
            var start = Now.AddDays(-day);
            var model = day % 2 == 0 ? heavy : light;
            var drop = model == heavy ? 20 : 2;
            for (var slot = -12; slot <= 24; slot++)
            {
                var at = start.AddMinutes(slot * 15);
                samples.Add(new(scope, at, at, start.AddDays(7), slot >= 8 ? 90 - drop : 90));
            }
            for (var i = 1; i <= 3; i++) models.Add(new(start.AddMinutes(i * 10), model));
        }
        samples.Add(new(scope, Now, Now, Now.AddDays(2), 90));
        var input = new ForecastInput(scope, Now, [], samples, [], [])
        {
            LocalModels = models,
            Options = new() { UseQuotaObservationModel = true }
        };
        double Balance(string model) => ForecastEngine.Calculate(input with { SelectedMode = new(model, "unknown", "standard") })
            .Points.Single(point => point.At == Now.AddHours(4)).Remaining.Center!.Value;
        Assert.Equal(88, Balance(light), 6);
        Assert.InRange(Balance(heavy), 70, 82);
    }
    [Fact] public void SmallDeadlineJitterDoesNotSplitHistoricalCycles()
    {
        var original = Input();
        var jittered = original.Quotas.Select((point, index) =>
            point.ObservedAt < Now ? point with { ResetsAt = point.ResetsAt.AddSeconds(index % 3) } : point).ToArray();
        var expected = ObservedQuotaForecast.Calculate(original);
        var actual = ObservedQuotaForecast.Calculate(original with { Quotas = jittered });
        Assert.Equal(expected.Points, actual.Points);
    }

    [Fact] public void LongObservedFlatPeriodsRetainTheirQuietHours()
    {
        var scope = new ScopeKey("test", "codex");
        var samples = new[] { Now.AddHours(-60), Now.AddHours(-30), Now }
            .Select(at => new QuotaSample(scope, at, at, Now.AddDays(3), 64)).ToArray();
        var input = new ForecastInput(scope, Now, [], samples, [], [])
        { Options = new() { UseQuotaObservationModel = true } };
        var result = ForecastEngine.Calculate(input);
        Assert.NotEmpty(result.Points);
        Assert.All(result.Points, point => Assert.Equal(64, point.Remaining.Center!.Value, 6));
        Assert.Null(result.CentralExhaustionAt);
    }
    [Fact] public void PressureUsesTheSameCalendarExposureAsTypicalDemand()
    {
        var scope = new ScopeKey("test", "codex");
        var quotas = new List<QuotaSample>();
        for (var day = 14; day >= 1; day--)
        {
            var start = BeijingClock.Midnight(Now).AddDays(-day);
            for (var hour = 0; hour < 24; hour++)
            {
                var value = hour < 10 ? 100 : hour < 11 ? 98 : 96;
                var at = start.AddHours(hour);
                quotas.Add(new(scope, at, at, start.AddDays(7), value));
            }
        }
        quotas.Add(new(scope, Now, Now, Now.AddDays(3), 64));
        var input = new ForecastInput(scope, Now, [], quotas, [], [])
        { Options = new() { UseQuotaObservationModel = true } };
        var result = ForecastEngine.Calculate(input);
        var tomorrow = result.Points.Single(point => point.At == Now.AddDays(1));
        Assert.InRange(tomorrow.Remaining.Center!.Value - tomorrow.Remaining.Lower, 0, 3);
        Assert.Null(result.StressExhaustionAt);
    }
    [Fact] public void ForecastRemainsMonotoneAndAllBandsAreOrdered()
    {
        var output=ObservedQuotaForecast.Calculate(Input());
        for(var i=1;i<output.Points.Count;i++)Assert.True(output.Points[i].Remaining.Center<=output.Points[i-1].Remaining.Center);
        Assert.All(output.Points,p=>{Assert.True(p.Remaining.Lower<=p.Remaining.Center);Assert.True(p.Remaining.Center<=p.Remaining.Upper);});
        Assert.All(output.Demand,p=>{Assert.True(p.QuotaDemand.Lower<=p.QuotaDemand.Center);Assert.True(p.QuotaDemand.Center<=p.QuotaDemand.Upper);});
    }
}
