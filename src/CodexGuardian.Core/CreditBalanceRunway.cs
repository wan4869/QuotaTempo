namespace CodexGuardian.Core;

public sealed record CreditModelRunway(string Model,long? Tokens,double? CreditsPerMillionTokens,int Samples);
public sealed record CreditBalanceRunway(decimal? Balance,bool Unlimited,double? ActiveDaysRemaining,int SampleDays,
    IReadOnlyList<CreditModelRunway> Models)
{
    public static CreditBalanceRunway Calculate(TokenUsageReport report,QuotaCreditBalance? balance,DateTimeOffset now)
    {
        if(balance is null)return new(null,false,null,0,[]);
        if(balance.Unlimited)return new(balance.Balance,true,null,0,[]);
        var start=new DateTimeOffset(BeijingUsage.Date(now).AddDays(-29).ToDateTime(TimeOnly.MinValue),BeijingUsage.Offset);
        var rows=report.Rows.Where(row=>row.Timestamp>=start && row.Timestamp<=now && row.Usage.TotalTokens>0 &&
            ModelIdentity.IsUserFacing(row.Model) && !row.Model.Contains("spark",StringComparison.OrdinalIgnoreCase))
            .Select(row=>(Row:row,Credits:CreditTokenProjection.Credits(row))).ToArray();
        var models=rows.GroupBy(item=>item.Row.Model).Select(group=>
        {
            var tokens=group.Sum(item=>item.Row.Usage.TotalTokens);
            double? rate=group.Any(item=>item.Credits is null) ? null : group.Sum(item=>item.Credits!.Value)/tokens;
            return new CreditModelRunway(group.Key,balance.Balance is {} available && rate is >0
                ? (long)Math.Min(long.MaxValue,Math.Floor((double)available/rate.Value)) : null,rate*1_000_000,group.Count());
        }).OrderBy(model=>model.Model,StringComparer.Ordinal).ToArray();
        var days=rows.GroupBy(item=>BeijingUsage.Date(item.Row.Timestamp)).OrderByDescending(group=>group.Key).Take(7).ToArray();
        double? mean=days.Length==0 || days.Any(day=>day.Any(item=>item.Credits is null)) ? null : days.Average(day=>day.Sum(item=>item.Credits!.Value));
        return new(balance.Balance,false,balance.Balance is {} value && mean is >0 ? (double)value/mean : null,days.Length,models);
    }
}
