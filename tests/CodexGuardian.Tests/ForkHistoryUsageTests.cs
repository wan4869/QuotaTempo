using CodexGuardian.Core;
using CodexGuardian.Providers;

namespace CodexGuardian.Tests;

public class ForkHistoryUsageTests
{
    [Fact]
    public void ForkIncludesReferencedPrefixWithoutDuplicatingActualProjectCharges()
    {
        var at=DateTimeOffset.UtcNow;
        TokenUsageRow Row(string session,string id,long ordinal,long tokens)=>new(at,session,session,"gpt-6-sol","high",id,new(tokens,0,0,0,0,tokens)){RecordOrdinal=ordinal};
        var report=new TokenUsageReport([Row("original","before",4,100),Row("original","after",8,300),Row("copy","new",2,50)]);
        CodexThreadInfo[] threads=[new("original","Original",ProjectId:"p"),new("copy","Copy",ProjectId:"p"){HistoryBase=new("original",7)}];
        var catalog=CodexSidebarCatalog.Parse("""{"local-projects":{"p":{"name":"Project","rootPaths":[]}}}""");
        var index=CodexUsageIndex.Build(report,threads,catalog);
        var copy=index.Tasks.Single(task=>task.Thread.Id=="copy");
        Assert.Equal("before",Assert.Single(copy.InheritedRows).ResponseId);
        Assert.Equal(50,copy.Total.TotalTokens);
        Assert.Equal(450,Assert.Single(index.Projects).Total.TotalTokens);
        Assert.Equal(450,index.Tasks.Sum(task=>task.Total.TotalTokens));
        var archived=CodexUsageIndex.Build(report,[threads[0] with {IsArchived=true},threads[1]],catalog);
        Assert.Equal("before",Assert.Single(Assert.Single(archived.Tasks).InheritedRows).ResponseId);
        Assert.Equal(50,Assert.Single(archived.Projects).Total.TotalTokens);
    }
    [Fact]
    public void ForkMetadataReadsTheActualHistoryReference()
    {
        var history=CodexStateThreadTitleProvider.ParseHistoryBase("""{"type":"session_meta","payload":{"history_base":{"thread_id":"original","end_ordinal_exclusive":8383,"end_byte_offset":85033182}}}""");
        Assert.Equal(new ThreadHistoryBase("original",8383),history);
        Assert.Null(CodexStateThreadTitleProvider.ParseHistoryBase("""{"type":"session_meta","payload":{}}"""));
    }
}
