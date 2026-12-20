namespace CodexGuardian.Core;

public sealed record ModelMismatchNotice(string ResponseId,string Title,string Requested,string Returned,DateTimeOffset At);

public static class ModelVerification
{
    public static bool IsMismatch(TokenUsageRow row)=>row.RequestedModel is {Length:>0} requested && row.ReturnedModel is {Length:>0} returned &&
        ModelIdentity.IsUserFacing(requested) && ModelIdentity.IsUserFacing(returned) &&
        ModelIdentity.Normalize(requested) is not ("unknown" or "auto" or "codex-auto") && ModelIdentity.Normalize(returned)!="unknown" && ModelIdentity.Normalize(requested)!=ModelIdentity.Normalize(returned);
}
