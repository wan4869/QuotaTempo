using System.Text.Json;
namespace CodexGuardian.Providers;

public static class CodexAccountScope
{
    private static readonly SemaphoreSlim Gate=new(1,1);
    public static string? Current {get;private set;}
    public static string? LegacyOwner {get;private set;}
    public static bool HasSingleAccount {get;private set;}
    public static bool Belongs(string? entryScope,string? scope)=>entryScope==scope || entryScope is null && scope==LegacyOwner;
    internal static bool ResumeSingleAccount(string? scope)
    {
        if(scope is null || !Gate.Wait(0))return false;
        try
        {
            var path=CodexGuardian.Storage.GuardianDataPaths.GetFilePath("account-profiles.json");
            var profiles=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(path));
            if(profiles?.Count!=1 || profiles.Values.First()!=scope || Current is not null && Current!=scope)return false;
            Current=LegacyOwner=scope;
            HasSingleAccount=true;
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return false;}
        finally{Gate.Release();}
    }
    public static async Task<string?> ReadAsync(CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var response=await CodexAppServerQuotaProbe.RequestAsync("account/read",new {refreshToken=false},TimeSpan.FromSeconds(8),token).ConfigureAwait(false);
            if(response is null) return Current;
            using var doc=JsonDocument.Parse(response);
            if(!doc.RootElement.GetProperty("result").TryGetProperty("account",out var account) || account.ValueKind==JsonValueKind.Null)
                return Current="signed-out";
            var type=account.GetProperty("type").GetString();
            var identity=account.TryGetProperty("email",out var email) ? type+":"+email.GetString()?.Trim().ToLowerInvariant() : type;
            var path=CodexGuardian.Storage.GuardianDataPaths.GetFilePath("account-profiles.json");
            var profiles=File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string,string>>(await File.ReadAllTextAsync(path,token).ConfigureAwait(false))! : new();
            if(!profiles.TryGetValue(identity!,out var key))
            {
                profiles[identity!]=key=Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path,JsonSerializer.Serialize(profiles),token).ConfigureAwait(false);
            }
            LegacyOwner=profiles.Values.FirstOrDefault();
            HasSingleAccount=profiles.Count==1;
            return Current=key;
        }
        finally {Gate.Release();}
    }
}
