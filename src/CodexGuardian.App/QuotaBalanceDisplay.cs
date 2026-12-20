using System.Globalization;
using CodexGuardian.Core;

namespace CodexGuardian.App;

public static class QuotaBalanceDisplay
{
    public static string Format(QuotaSnapshot? snapshot)
    {
        var value=snapshot?.ExtraCredits is not {} credit ? "—" : credit.Unlimited ? Localization.Pick("不限量","Unlimited") :
            credit.Balance is {} balance ? balance.ToString("0.##",CultureInfo.InvariantCulture)+" credits" :
            !credit.HasCredits ? Localization.Pick("无可用 credits","No credits") : "—";
        var stale=snapshot?.ExtraCredits is not null && (snapshot.RefreshFailed || snapshot.ExtraCreditsObservedAt is not {} at || QuotaSnapshot.GetFreshness(at,DateTimeOffset.UtcNow)!=DataFreshness.Fresh);
        return Localization.Pick("额外余额 ","Extra balance ")+value+(stale ? Localization.Pick(" · 旧"," · stale") : "");
    }

    public static string Details(QuotaSnapshot? snapshot)=>Localization.Pick("官方账号额外 credits 余额；不代表人民币或美元。","Official extra account credits; not a currency amount.")+"\n"+
        (snapshot?.ExtraCreditsObservedAt is {} at
            ? Localization.Pick($"更新于 {at.ToOffset(BeijingUsage.Offset):MM-dd HH:mm:ss}",$"Updated {at.ToOffset(BeijingUsage.Offset):MM-dd HH:mm:ss}")
            : Localization.Pick("接口尚未提供余额","Balance not provided"));
}
