using CodexGuardian.Core;
using CodexGuardian.Storage;
using System.IO;
using System.Net.Http;
using System.Text;

namespace CodexGuardian.App;

// No account, model, usage or local path is included in the request.
internal static class ModelPriceSync
{
    private static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(8),MaxResponseContentBufferSize=524288};
    private static readonly string Catalog=GuardianDataPaths.GetFilePath("api-prices-v1.md");
    private static readonly string Attempt=GuardianDataPaths.GetFilePath("api-prices-last-check");
    private static DateTimeOffset _lastCheck;
    private static bool _busy;
    private static bool _failed;
    private static bool _cacheFailed;
    public static string Status=>_busy ? "正在核对模型价格" :
        _cacheFailed ? "价格已更新，未能保存到本机" :
        (_failed ? "价格更新失败，沿用" : "")+(ApiEquivalentCost.Revision>0 ? "官网价目表 " : "内置价格表 ")+ApiEquivalentCost.PriceDate;

    internal static void Load()
    {
        try
        {
            if(File.Exists(Attempt))_lastCheck=File.GetLastWriteTimeUtc(Attempt);
            if(File.Exists(Catalog)&&new FileInfo(Catalog).Length<=524288)
            {
                var date=File.GetLastWriteTimeUtc(Catalog);
                if(!ApiEquivalentCost.TryApplyOfficialPrices(File.ReadAllText(Catalog),date))_failed=true;
                else _failed=_lastCheck>date.AddSeconds(30);
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){_failed=true;}
    }

    internal static bool Due(string? model)
    {
        if(_busy)return false;
        var now=DateTimeOffset.UtcNow;
        var age=now-_lastCheck;
        if(age<TimeSpan.Zero)return true;
        if(age<TimeSpan.FromHours(1))return false;
        return _failed || ApiEquivalentCost.Revision==0 ||
            BeijingUsage.Date(now)!=BeijingUsage.Date(_lastCheck) ||
            !string.IsNullOrWhiteSpace(model) && model!="unknown" && !ApiEquivalentCost.HasModel(model);
    }

    internal static async Task<bool> RefreshAsync(string? model)
    {
        if(!Due(model))return false;
        _busy=true;
        _lastCheck=DateTimeOffset.UtcNow;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Catalog)!);
            await File.WriteAllTextAsync(Attempt,"");
            var content=await Client.GetStringAsync("https://developers.openai.com/api/docs/pricing.md");
            if(!ApiEquivalentCost.TryApplyOfficialPrices(content,_lastCheck)){_failed=true;return false;}
            _failed=false;
            try
            {
                var temp=Catalog+".tmp";
                await File.WriteAllTextAsync(temp,content,Encoding.UTF8);
                File.Move(temp,Catalog,true);
                _cacheFailed=false;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){_cacheFailed=true;}
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
        {_failed=true;return false;}
        finally{_busy=false;}
    }
}
