using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexGuardian.Providers;

internal static partial class CodexStateThreadTitleProvider
{
    internal static class CatalogCache
    {
        private static readonly bool Available=OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
            File.Exists(Path.Combine(AppContext.BaseDirectory,"quota_engine.dll"));
        private static readonly object Gate=new();
        private static IReadOnlyList<CodexThreadInfo>? _previous;
        private static string? _path;

        [DllImport("quota_engine", ExactSpelling=true,CharSet=CharSet.Ansi,BestFitMapping=false,ThrowOnUnmappableChar=true)]
        private static extern unsafe int quota_threads([MarshalAs(UnmanagedType.LPUTF8Str)]string path,int cached,out byte* bytes,out nuint size);
        [DllImport("quota_engine", ExactSpelling=true)]
        private static extern unsafe void quota_free(byte* data,nuint size);
        [DllImport("quota_engine", ExactSpelling=true)]
        private static extern void quota_close_threads();

        internal static void Close()
        {
            if(!Available)return;
            lock(Gate)
            {
                _previous=null;
                _path=null;
                quota_close_threads();
            }
        }

        internal static unsafe IReadOnlyList<CodexThreadInfo>? TryRead(string path)
        {
            if(!Available)return null;
            lock(Gate)
            {
                var reuse=_path==path && _previous is not null;
                var status=quota_threads(path,reuse?1:0,out var bytes,out var size);
                if(status==1)return _previous;
                _previous=null;
                if(status!=2)return null;
                try
                {
                    var reader=new CatalogReader(new ReadOnlySpan<byte>(bytes,checked((int)size)));
                    var result=new List<CodexThreadInfo>();
                    while(reader.More)
                    {
                        var id=reader.Text();
                        var raw=reader.Text();
                        var updatedAt=DateTimeOffset.FromUnixTimeSeconds(reader.Number());
                        var source=reader.Text();
                        var archived=reader.Number()!=0;
                        var projectId=reader.Text();
                        var projectName=reader.Text();
                        var directory=reader.Text();
                        var recency=DateTimeOffset.FromUnixTimeSeconds(reader.Number());
                        var pinned=reader.Number()!=0;
                        var kind=reader.Text();
                        var rollout=reader.Text();
                        var title=ThreadDisplayName.Resolve(reader.Text(),raw,directory);
                        var child=source?.StartsWith("{\"subagent\"",StringComparison.Ordinal)==true;
                        if(!string.IsNullOrWhiteSpace(id) && (!string.IsNullOrWhiteSpace(title)||child))
                            result.Add(new(id,title??string.Empty,updatedAt,ReadParentThreadId(source),archived,child,
                                projectId,projectName,directory,recency,pinned)
                            {HistoryBase=kind=="agent_forked_thread" && rollout is not null ? ReadHistoryBase(rollout) : null});
                    }
                    _path=path;
                    return _previous=result;
                }
                finally {quota_free(bytes,size);}
            }
        }

        private ref struct CatalogReader(ReadOnlySpan<byte> input)
        {
            private ReadOnlySpan<byte> _data=input;
            internal readonly bool More=>!_data.IsEmpty;
            internal long Number()
            {
                var n=BinaryPrimitives.ReadInt64LittleEndian(_data);
                _data=_data[8..];
                return n;
            }
            internal string? Text()
            {
                var len=BinaryPrimitives.ReadInt32LittleEndian(_data);
                _data=_data[4..];
                if(len<0)return null;
                var value=Encoding.UTF8.GetString(_data[..len]);
                _data=_data[len..];
                return value;
            }
        }
    }
}

