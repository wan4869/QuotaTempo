using System.Runtime.InteropServices;

namespace CodexGuardian.Core;

// Only primitive buffers cross the ABI. No string pointers or managed handles
// survive the call. Scratch space is freed immediately, including on exceptions.
internal static unsafe class NativeLedger
{
    private static readonly bool Available = OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
        File.Exists(Path.Combine(AppContext.BaseDirectory,"quota_engine.dll"));

    [StructLayout(LayoutKind.Sequential)]
    private struct Timestamp { public long Ticks; public int Index, Visible; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Balance { public long At, Reset; public int Remaining, Account; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Call { public long At; public double Weight; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Share { public long From, To; public double Points; }
    [DllImport("quota_engine", ExactSpelling=true)]
    private static extern int quota_order(Timestamp* rows,nuint count);
    [DllImport("quota_engine", ExactSpelling=true)]
    private static extern int quota_attribute(Call* calls,nuint count,Balance* history,nuint length,Share* shares);

    internal static TokenUsageRow[]? Order(IReadOnlyList<TokenUsageRow> rows)
    {
        if(!Available || rows.Count==0)return null;
        var length=rows.Count;
        var data=(Timestamp*)NativeMemory.Alloc((nuint)length,(nuint)sizeof(Timestamp));
        try
        {
            var count=0;
            for(int i=0;i<length;i++)
            {
                var row=rows[i];
                var visible=ModelIdentity.IsUserFacing(row.Model) ? 1 : 0;
                data[i]=new(){Ticks=row.Timestamp.UtcTicks,Index=i,Visible=visible};
                count+=visible;
            }
            if(quota_order(data,(nuint)length)==0)return null;
            var result=new TokenUsageRow[count];
            for(int i=0;i<count;i++)
            {
                var row=rows[data[i].Index];
                var model=ModelIdentity.Normalize(row.Model);
                result[i]=row.Model==model ? row : row with {Model=model};
            }
            return result;
        }
        finally {NativeMemory.Free(data);}
    }

    internal static bool TryAttribute(IReadOnlyList<TokenUsageRow> rows, IEnumerable<QuotaHistoryEntry> history,
        Dictionary<string,(double Points,DateTimeOffset From,DateTimeOffset To)> output)
    {
        if(!Available)return false;
        if(rows.Count==0)return true;
        var source=history as IReadOnlyList<QuotaHistoryEntry> ?? history.ToArray();
        if(source.Count==0)return true;
        var accounts=new Dictionary<string,int>(StringComparer.Ordinal);
        var count=rows.Count;
        var capacity=source.Count;
        var n=(nuint)count;
        var size=checked(n*(nuint)(sizeof(Call)+sizeof(Share))+(nuint)capacity*(nuint)sizeof(Balance));
        var calls=(Call*)NativeMemory.Alloc(size);
        try
        {
            var shares=(Share*)(calls+n);
            var balances=(Balance*)(shares+n);
            int length=0;
            for(int j=0;j<capacity;j++)
            {
                var p=source[j];
                if(p.WeeklyObservedAt is not {} at || p.WeeklyResetsAt is not {} reset)continue;
                int account=0;
                if(p.AccountScope is {} scope && !accounts.TryGetValue(scope,out account))
                    accounts[scope]=account=accounts.Count+1;
                balances[length++]=new(){At=at.UtcTicks,Reset=reset.UtcTicks,Account=account,Remaining=p.WeeklyRemainingPercent!.Value};
            }
            if(length<2)return true;
            for(int i=0;i<count;i++)
            {
                var r=rows[i];
                var weight=r.Model.Contains("spark",StringComparison.OrdinalIgnoreCase) ? -1 :
                    Math.Max(0,CreditTokenProjection.IncludedWeight(r) ?? 0);
                calls[i]=new(){At=r.Timestamp.UtcTicks,Weight=weight};
            }
            if(quota_attribute(calls,n,balances,(nuint)length,shares)==0)return false;
            var matched=0;
            for(int i=0;i<count;i++)if(shares[i].To!=0) matched++;
            output.EnsureCapacity(matched);
            for(int i=0;i<count;i++)
            {
                var s=shares[i];
                if(s.To==0)continue;
                var id=rows[i].ResponseId;
                if(!output.TryGetValue(id,out var prior) || prior.To.UtcTicks<=s.To)
                    output[id]=(s.Points,new(s.From,TimeSpan.Zero),new(s.To,TimeSpan.Zero));
            }
            return true;
        }
        finally {NativeMemory.Free(calls);}
    }
}

