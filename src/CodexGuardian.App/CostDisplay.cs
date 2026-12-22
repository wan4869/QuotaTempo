using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using CodexGuardian.Core;
using CodexGuardian.Storage;
namespace CodexGuardian.App;

public static class CostDisplay
{
    private static readonly HttpClient Client=new(){Timeout=TimeSpan.FromSeconds(12)};
    private static DateOnly _lastRefreshAttempt;
    private static ExchangeRates _rates=Load();
    private static bool _refreshFailed;
    public static string Projected(long? tokens,IEnumerable<TokenUsageRow> reference)
    {
        if(tokens is null)return Localization.Pick("尚无 Token 估算","No token estimate");
        if(tokens==0)return Format(new(0,0,0));
        var cost=ApiEquivalentCost.Calculate(reference);
        if(!cost.Complete || cost.PricedTokens==0)return Localization.Pick("缺少该模型的调用组成或价格","Model usage breakdown or price unavailable");
        return Format(new ApiValue(cost.Usd*tokens.Value/cost.PricedTokens,tokens.Value,0))+Localization.Pick("（按历史调用组成估算）"," (based on past usage mix)");
    }
    public static string RateDate=>_rates.Date;
    public static bool RefreshDue=>_lastRefreshAttempt!=BeijingUsage.Date(DateTimeOffset.UtcNow);
    public static string RateStatus=>_refreshFailed
        ? Localization.Pick($"自动更新失败 · 沿用 {_rates.Date} 汇率",$"Automatic update failed · using {_rates.Date} rates")
        : Localization.Pick($"每日自动更新 · 汇率日期 {_rates.Date}",$"Updates daily · rate date {_rates.Date}");
    public static string FromRows(IEnumerable<TokenUsageRow> rows,TokenCostPart part=TokenCostPart.All,string? currency=null)=>Format(ApiEquivalentCost.Calculate(rows,part),currency);
    public static string Format(ApiValue? value,string? currency=null)
    {
        if(value is null)return Localization.Pick("缺少计价明细","Pricing details unavailable");
        if(value.PricedTokens==0 && !value.Complete)return Localization.Pick("模型价格或明细未提供","Model price or details unavailable");
        var selected=currency??(System.Windows.Application.Current as App)?.Settings.ValueCurrency??"CNY";
        if(!_rates.Rates.TryGetValue(selected,out var rate))return Localization.Pick($"{selected} 汇率未提供",$"{selected} exchange rate unavailable");
        var amount=value.Usd*rate;
        var symbol=selected switch {"USD"=>"$","CNY"=>"¥","EUR"=>"€","GBP"=>"£","JPY"=>"JP¥",_=>"HK$"};
        var number=amount.ToString(amount is >0 and <.01m ? "0.0000" : "N2",CultureInfo.InvariantCulture);
        var text=amount is >0 and <.0001m ? $"< {symbol}0.0001" : $"≈ {symbol}{number}";
        return value.Complete ? text : text+Localization.Pick("（部分计价）"," (partial)");
    }
    public static string Basis=>Localization.Pick($"按公开 API 单价估算，汇率日期 {RateDate}。{ModelPriceSync.Status}。输入含缓存，输出已含推理。写入按 30 分钟档估算。缺少价格或明细的记录不计入金额，未记录速度档时按标准价。不含工具费和税费，实际费用请看账单。",$"Estimated API value, FX {RateDate}. Unknown rates or incomplete usage are excluded. Not a bill.");
    private static ExchangeRates Load()
    {
        var path=GuardianDataPaths.GetFilePath("exchange-rates.json");
        try
        {
            if(System.IO.File.Exists(path) && JsonSerializer.Deserialize<ExchangeRates>(System.IO.File.ReadAllText(path)) is {Rates:not null} cached)
            {
                _lastRefreshAttempt=BeijingUsage.Date(System.IO.File.GetLastWriteTimeUtc(path));
                return cached;
            }
        }
        catch(Exception e) when(e is System.IO.IOException or JsonException or UnauthorizedAccessException) { }
        return new("2026-09-11",new(){{"CNY",6.7082m},{"EUR",.86266m},{"GBP",.7403m},{"JPY",154.04m},{"HKD",7.842m},{"USD",1}});
    }
    public static async Task RefreshRatesAsync()
    {
        var json=await Client.GetStringAsync("https://api.frankfurter.dev/v1/latest?base=USD&symbols=CNY,EUR,GBP,JPY,HKD");
        using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
        var rates=root.GetProperty("rates").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetDecimal());rates["USD"]=1;
        var result=new ExchangeRates(root.GetProperty("date").GetString()!,rates);
        var path=GuardianDataPaths.GetFilePath("exchange-rates.json");System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        await System.IO.File.WriteAllTextAsync(path,JsonSerializer.Serialize(result));_rates=result;
    }
    public static async Task<bool> RefreshDailyAsync()
    {
        if(!RefreshDue)return false;
        _lastRefreshAttempt=BeijingUsage.Date(DateTimeOffset.UtcNow);
        try{await RefreshRatesAsync();_refreshFailed=false;return true;}
        catch(Exception error) when(error is HttpRequestException or TaskCanceledException or System.IO.IOException or JsonException or UnauthorizedAccessException or InvalidOperationException or FormatException or KeyNotFoundException)
        {_refreshFailed=true;return false;}
    }
    private sealed record ExchangeRates(string Date,Dictionary<string,decimal> Rates);
}
