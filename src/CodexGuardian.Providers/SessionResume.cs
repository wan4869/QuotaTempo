using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexGuardian.Providers;

public sealed partial class CodexTokenUsageReader
{
    // The ordinary v10 cache contains reconciled rows. Resuming from those alone
    // would double-count legacy mirrors and lose pending tools and turn metadata.
    // Save the parser only at a complete line boundary in a large active log.
    private static readonly JsonSerializerOptions ResumeOptions=new()
    {
        IncludeFields=true, // ValueTuple fields for turns and legacy rows
        IgnoreReadOnlyProperties=true,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
    };

    private const int ResumeHeader=64;
    private static async Task<byte[]> StampAsync(FileStream file,long length,CancellationToken token)
    {
        // Probe both ends and the interior with positional reads. No text from
        // messages or tool outputs is stored as a boundary marker.
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(file.Name));
        var buffer=new byte[4096];
        for(int i=0;i<=16;i++)
        {
            var offset=(length-buffer.Length)/16*i;
            if(i==16)offset=length-buffer.Length;
            int read=0;
            while(read<buffer.Length)
            {
                var n=await RandomAccess.ReadAsync(file.SafeFileHandle,buffer.AsMemory(read),offset+read,token).ConfigureAwait(false);
                if(n==0)throw new EndOfStreamException();
                read+=n;
            }
            hash.AppendData(buffer);
        }
        return hash.GetHashAndReset();
    }

    private static async Task<SessionParser?> TryResumeAsync(string path,FileStream file,FileInfo info,
        DateTimeOffset since,CancellationToken token)
    {
        file.Position=0;
        try
        {
            if(!File.Exists(path))return null;
            await using var source=File.OpenRead(path);
            var header=new byte[ResumeHeader];
            await source.ReadExactlyAsync(header,token).ConfigureAwait(false);
            if(!header.AsSpan(0,8).SequenceEqual("CQDRES01"u8))return null;
            var offset=BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(8));
            var created=BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(16));
            var modified=BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(24));
            if(offset<4096 || offset>file.Length || created!=info.CreationTimeUtc.Ticks ||
                modified>info.LastWriteTimeUtc.Ticks || offset==file.Length && modified!=info.LastWriteTimeUtc.Ticks)return null;
            var stamp=await StampAsync(file,offset,token).ConfigureAwait(false);
            if(!header.AsSpan(32).SequenceEqual(stamp))return null;
            await using var gzip=new GZipStream(source,CompressionMode.Decompress);
            var parser=await JsonSerializer.DeserializeAsync<SessionParser>(gzip,ResumeOptions,token).ConfigureAwait(false);
            if(parser is null || parser.Since>since)return null;
            file.Position=offset;
            return parser;
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {file.Position=0;return null;}
    }

    private static async Task<bool> SaveResumeAsync(string path,FileStream file,FileInfo info,SessionParser parser,
        long offset,CancellationToken token)
    {
        if(offset!=info.Length || file.Length!=offset || offset<4096)return false;
        var temp=path+".tmp";
        try
        {
            var stamp=await StampAsync(file,offset,token).ConfigureAwait(false);
            var header=new byte[ResumeHeader];
            "CQDRES01"u8.CopyTo(header);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8),offset);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16),info.CreationTimeUtc.Ticks);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24),info.LastWriteTimeUtc.Ticks);
            stamp.CopyTo(header,32);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using(var dest=File.Create(temp))
            {
                await dest.WriteAsync(header,token).ConfigureAwait(false);
                await using var gzip=new GZipStream(dest,CompressionLevel.Fastest);
                await JsonSerializer.SerializeAsync(gzip,parser,ResumeOptions,token).ConfigureAwait(false);
            }
            File.Move(temp,path,overwrite:true);
            return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return false;}
        finally
        {
            try{File.Delete(temp);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        }
    }
}

