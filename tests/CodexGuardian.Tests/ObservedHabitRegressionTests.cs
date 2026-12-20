using CodexGuardian.Core;
using CodexGuardian.Core.ForecastingV2;
namespace CodexGuardian.Tests;
public sealed class ObservedHabitRegressionTests
{
    private static readonly DateTimeOffset Now=new(2026,11,2,13,0,0,TimeSpan.FromHours(8));
    private static EvidenceView Fixture(bool spans,bool gaps=false)
    {
        var scope=new ScopeKey("test","codex");var quotas=new List<QuotaSample>();var hints=new List<LocalActivityHint>();
        for(var d=21;d>=1;d--)
        {
            var day=BeijingClock.Midnight(Now).AddDays(-d);var balance=100d;
            for(var hour=0;hour<=20;hour++)
            {if(hour is 11 or 20)balance-=2;quotas.Add(new(scope,day.AddHours(hour),day.AddHours(hour),day.AddDays(7),balance));}
            if(gaps)quotas.Add(new(scope,day.AddHours(23),day.AddHours(23),day.AddDays(7),balance-20));
            if(spans)hints.Add(new(day.AddHours(10),day.AddHours(20)));
            else{hints.Add(new(day.AddHours(10),day.AddHours(10)));hints.Add(new(day.AddHours(20),day.AddHours(20)));}
        }
        quotas.Add(new(scope,Now,Now,Now.AddDays(3),90));
        var input=new ForecastInput(scope,Now,[],quotas,[],[]){LocalActivity=hints,Options=new(){UseQuotaObservationModel=true}};
        return new(input,[],quotas,[],[],new("test",null,Now.AddDays(3),quotas[^1],false));
    }
    [Fact] public void SessionDurationDoesNotFillIdleHours()
    {
        var a=ObservedQuotaForecast.Calculate(Fixture(true));var b=ObservedQuotaForecast.Calculate(Fixture(false));
        Assert.Equal(b.Points,a.Points);
        var quiet=a.Demand.Where(d=>d.From>=Now.AddHours(1)&&d.To<=Now.AddHours(4)).ToArray();
        Assert.NotEmpty(quiet);Assert.All(quiet,d=>Assert.Equal(0,d.ActiveProbability));
    }
    [Fact] public void LongUnobservedDropDoesNotAmplifyKnownWorkHours()
    {
        var a=ObservedQuotaForecast.Calculate(Fixture(false));var b=ObservedQuotaForecast.Calculate(Fixture(false,true));
        // The gap's endpoint gives a real aggregate drop, but must not inflate known earlier hours.
        Assert.Equal(a.Points.Where(p=>p.At<=Now.AddHours(6)),b.Points.Where(p=>p.At<=Now.AddHours(6)));
    }
}
