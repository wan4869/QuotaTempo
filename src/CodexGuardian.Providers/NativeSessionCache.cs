using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed partial class CodexTokenUsageReader
{
    // Rust owns the packed slice for the duration of Unpack. The shared weak cache
    // only accepts complete sessions, never the tray's quota-free projection.
    private static class NativeCache
    {
        [DllImport("quota_engine", ExactSpelling=true)]
        private static extern unsafe byte* quota_decode(byte* input, nuint length, int include, out nuint size);
        [DllImport("quota_engine", ExactSpelling=true)]
        private static extern unsafe void quota_free(byte* data, nuint size);

        internal static readonly bool Available = OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
            File.Exists(Path.Combine(AppContext.BaseDirectory,"quota_engine.dll"));

        internal static unsafe StoredSession? Read(byte[] buffer, bool include)
        {
            fixed (byte* input = buffer)
            {
                var data = quota_decode(input,(nuint)buffer.Length,include ? 1 : 0,out var length);
                if (data == null) return null;
                try { return new Decoder(new ReadOnlySpan<byte>(data,checked((int)length))).Unpack(); }
                finally { quota_free(data,length); }
            }
        }

        private ref struct Decoder(ReadOnlySpan<byte> bytes)
        {
            private ReadOnlySpan<byte> _bytes=bytes;
            private readonly List<string?> _symbols=[null];

            private ReadOnlySpan<byte> Take(int count)
            {
                if((uint)count>(uint)_bytes.Length) throw new InvalidDataException();
                var value=_bytes[..count];
                _bytes=_bytes[count..];
                return value;
            }
            private int Int()=>BinaryPrimitives.ReadInt32LittleEndian(Take(4));
            private long Long()=>BinaryPrimitives.ReadInt64LittleEndian(Take(8));
            private long? Optional()=>Take(1)[0]==0 ? null : Long();
            private ReadOnlySpan<byte> Blob()=>Take(Int());
            private string Text()=>Encoding.UTF8.GetString(Blob());
            private string? Symbol()
            {
                var id=Int();
                if(id<0 && -id==_symbols.Count){var item=Text();_symbols.Add(item);return item;}
                if((uint)id>=(uint)_symbols.Count)throw new InvalidDataException();
                return _symbols[id];
            }
            private DateTimeOffset Date()
            {
                var reader=new Utf8JsonReader(Blob());
                if(reader.Read() && reader.TryGetDateTimeOffset(out var value))return value;
                throw new InvalidDataException();
            }

            internal StoredSession Unpack()
            {
                if(Int()!=1) throw new InvalidDataException();
                var home=Text();
                var length=Long();
                var modified=JsonSerializer.Deserialize<DateTime>(Blob());
                var since=Date();
                var id=Text();
                var running=Int()!=0;
                var activity=Date();
                var sessions=JsonSerializer.Deserialize<CodexWorkSession[]>(Blob()) ?? throw new InvalidDataException();
                var context=JsonSerializer.Deserialize<ConversationContextSnapshot>(Blob());
                var selection=JsonSerializer.Deserialize<ModelSelection>(Blob());
                var rows=new TokenUsageRow[Int()];
                for(int i=0;i<rows.Length;i++)
                {
                    var at=Date();
                    var session=Symbol()!;
                    var label=Symbol()!;
                    var model=Symbol()!;
                    var effort=Symbol()!;
                    var response=Text();
                    var usage=new TokenUsageCounters(Long(),Long(),Long(),Long(),Long(),Long());
                    var ordinal=Optional();
                    var input=Optional();
                    var window=Optional();
                    rows[i]=new(at,session,label,model,effort,response,usage,Symbol())
                    {
                        RecordOrdinal=ordinal,InputContextTokens=input,ModelContextWindow=window,
                        RootTurnId=Symbol(),ServiceTier=Symbol(),RequestedModel=Symbol(),ReturnedModel=Symbol()
                    };
                }
                var quotas=new QuotaSnapshot[Int()];
                QuotaWindow? previous=null;
                QuotaWindow[] windows=[];
                for(int i=0;i<quotas.Length;i++)
                {
                    var at=Date();
                    var reset=Date();
                    var used=Int();
                    var minutes=Int();
                    var freshness=(DataFreshness)Int();
                    var source=Symbol()!;
                    var plan=Symbol();
                    if(previous is null || previous.UsedPercent!=used || previous.WindowMinutes!=minutes ||
                        !previous.ResetsAt.EqualsExact(reset))
                    {
                        previous=new(used,minutes,reset);
                        windows=[previous];
                    }
                    var bucket=new QuotaBucket(Symbol()!,Symbol()!,windows,Symbol(),at);
                    quotas[i]=new(at,source,null,previous,freshness,plan,null,at){Buckets=new[]{bucket}};
                }
                if(!_bytes.IsEmpty)throw new InvalidDataException();
                return new(home,new(length,modified,since,rows,id,running,activity,sessions,quotas,context,selection));
            }
        }
    }

    // A new reader may need hundreds of gzip files. Bound decoder concurrency and
    // merge in directory order so equal-timestamp response winners remain stable.
    private async Task<Dictionary<string,CachedSession>?> PreloadAsync(FileInfo[] files,string? root,
        ReadState state,DateTimeOffset since,Dictionary<string,FileRead> resumed,CancellationToken cancellationToken)
    {
        if(!NativeCache.Available || root is null || _reportFiles.Count!=0)return null;
        var results=new CachedSession?[files.Length];
        var reads=new FileRead?[files.Length];
        var pending=new List<int>();
        for(var i=0;i<files.Length;i++)
        {
            // Pin shared sessions through the merge. A GC during preload must
            // not make the next reader fall back to decoding them all again.
            var path=files[i].FullName;
            if(state.Files.TryGetValue(path,out var weak) && weak.TryGetTarget(out results[i]))continue;
            if(state.LiveCheckpoints.TryGetValue(path,out var active) && active.Parser.Since<=since)continue;
            pending.Add(i);
        }
        // Start the largest active sessions early. The independent files can
        // resume while the other workers unpack the rest of the disk cache.
        await Parallel.ForEachAsync(pending.OrderByDescending(i=>files[i].Length),new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=cancellationToken},
            async (index,token)=>
            {
                var file=files[index];
                var path=Path.Combine(root,Path.GetRelativePath(_codexHome,file.FullName)+".json.gz");
                try
                {
                    var cache=new FileInfo(path);
                    if(!cache.Exists)
                    {
                        // New logs accumulated while only the widget was running.
                        // Parse them on these same bounded workers, not one by one
                        // in the merge. Short, finished logs need no live parser.
                        if(!state.LiveCheckpoints.ContainsKey(file.FullName) && file.Length>0)
                            reads[index]=await ReadFileAsync(file,since,null,
                                file.LastWriteTimeUtc>=DateTime.UtcNow-LiveCheckpointRetention,path,token).ConfigureAwait(false);
                        return;
                    }
                    if(cache.Length>8*1024*1024)return;
                    var bytes=await File.ReadAllBytesAsync(path,token).ConfigureAwait(false);
                    var stored=NativeCache.Read(bytes,includeQuotaSnapshots);
                    if(stored is not null && string.Equals(stored.CodexHome,_codexHome,StringComparison.OrdinalIgnoreCase))
                    {
                        var cached=stored.Data;
                        results[index]=cached;
                        if(!state.LiveCheckpoints.ContainsKey(file.FullName) &&
                           (file.Length!=cached.Length || file.LastWriteTimeUtc!=cached.Modified || cached.Since>since))
                        {
                            var start=cached.Since<since ? cached.Since : since;
                            var track=file.Length>cached.Length || file.LastWriteTimeUtc>=DateTime.UtcNow-LiveCheckpointRetention;
                            reads[index]=await ReadFileAsync(file,start,null,track,path,token).ConfigureAwait(false);
                        }
                    }
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException
                    or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or FormatException) { }
            }).ConfigureAwait(false);
        var ready=new Dictionary<string,CachedSession>(StringComparer.OrdinalIgnoreCase);
        for(var index=0;index<files.Length;index++)
        {
            if(results[index] is {} data)ready[files[index].FullName]=data;
            if(reads[index] is {} read)resumed[files[index].FullName]=read;
        }
        return ready;
    }
}

