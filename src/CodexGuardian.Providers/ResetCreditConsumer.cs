using System.Text.Json;
namespace CodexGuardian.Providers;

public static class ResetCreditConsumer
{
    public static async Task<string?> ConsumeAsync(string creditId,string requestId,CancellationToken token=default)
    {
        var response=await CodexAppServerConnection.Shared.RequestAsync("account/rateLimitResetCredit/consume",
            new {creditId,idempotencyKey=requestId},TimeSpan.FromSeconds(20),token).ConfigureAwait(false);
        if(response is null)return null;
        using var doc=JsonDocument.Parse(response);
        return doc.RootElement.GetProperty("result").GetProperty("outcome").GetString();
    }
}
