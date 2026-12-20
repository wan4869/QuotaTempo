namespace CodexGuardian.Core;

public sealed record RecordedTokenComparison(long VisibleTokens,long HiddenTokens,long RecordedTokens,long? OfficialTokens)
{
    public long? Difference=>OfficialTokens is {} official ? official-RecordedTokens : null;
}

public static class TokenUsageReconciliation
{
    public static RecordedTokenComparison Compare(IEnumerable<TokenUsageRow> recorded,long? officialTokens)
    {
        long visible=0,hidden=0;
        foreach(var row in recorded)
        {
            if(ModelIdentity.IsUserFacing(row.Model))visible+=row.Usage.TotalTokens;
            else hidden+=row.Usage.TotalTokens;
        }
        return new(visible,hidden,visible+hidden,officialTokens);
    }
}
