namespace CodexGuardian.Core;

public sealed class ForecastRankCalibration(IReadOnlyList<double> ranks)
{
    public int Count=>ranks.Count>=7 && Math.Abs(ranks.Average()-.5)>1.645*Math.Sqrt(1d/(12*ranks.Count)) ? ranks.Count : 0;
    public double Risk(double rawRisk)=>Count==0 ? rawRisk : 1-Cdf(1-rawRisk);
    public double RemainingQuantile(double probability)
    {
        if(Count==0) return probability;
        var target=1-probability;
        var low=0d;var high=1d;
        for(var i=0;i<40;i++)
        {
            var middle=(low+high)/2;
            if(Cdf(middle)<target) low=middle; else high=middle;
        }
        return 1-high;
    }
    private double Cdf(double probability)=>probability<=0 ? 0 : probability>=1 ? 1 :
        (10*probability+ranks.Count(rank=>rank<=probability))/(10+ranks.Count);
}
