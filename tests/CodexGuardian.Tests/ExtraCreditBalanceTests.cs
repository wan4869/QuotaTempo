using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public sealed class ExtraCreditBalanceTests
{
    [Theory]
    [InlineData("\"1794.4003130000\"",false,"1794.400313")]
    [InlineData("12.5",false,"12.5")]
    [InlineData("\"0\"",false,"0")]
    [InlineData("null",true,null)]
    public void ReadsOfficialExtraCreditsSeparatelyFromResetCards(string balance,bool unlimited,string? expected)
    {
        var now=DateTimeOffset.UtcNow;
        var response="""{"result":{"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":24,"windowDurationMins":10080,"resetsAt":1790657251},"credits":{"hasCredits":true,"unlimited":UNLIMITED,"balance":BALANCE}}},"rateLimitResetCredits":{"availableCount":1}}} """
            .Replace("UNLIMITED",unlimited.ToString().ToLowerInvariant(),StringComparison.Ordinal).Replace("BALANCE",balance,StringComparison.Ordinal);
        Assert.True(AppServerRateLimitParser.TryParseResponse(response,now,out var snapshot));
        Assert.Equal(expected is null ? null : decimal.Parse(expected,System.Globalization.CultureInfo.InvariantCulture),snapshot!.ExtraCredits!.Balance);
        Assert.Equal(unlimited,snapshot.ExtraCredits.Unlimited);Assert.Equal(now,snapshot.ExtraCreditsObservedAt);
        Assert.Equal(1,snapshot.ResetCreditsAvailable);Assert.Equal(76,snapshot.Weekly!.RemainingPercent);
        var local=snapshot with{CapturedAt=now.AddSeconds(1),ExtraCredits=null,ExtraCreditsObservedAt=null};
        Assert.Equal(snapshot.ExtraCredits,CodexSessionQuotaProvider.Merge(snapshot,local,now)!.ExtraCredits);
        Assert.Null(CodexSessionQuotaProvider.Merge(snapshot,local with{AccountScope="different"},now)!.ExtraCredits);
    }
    [Fact]
    public void MissingBalanceIsUnknownNotZero()
    {
        Assert.True(AppServerRateLimitParser.TryParseResponse("""{"result":{"rateLimits":{"primary":{"usedPercent":24,"windowDurationMins":10080,"resetsAt":1790657251}}}}""",DateTimeOffset.UtcNow,out var snapshot));
        Assert.Null(snapshot!.ExtraCredits);
    }
}
