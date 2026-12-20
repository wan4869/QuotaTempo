using System.Buffers;
using System.Text;
using System.Text.Json;

namespace CodexGuardian.Providers;

internal sealed class TokenUsageJsonlReader(Stream stream) : IDisposable
{
    private const int BlockSize=32*1024;
    private readonly byte[] _buffer=ArrayPool<byte>.Shared.Rent(256*1024);
    private readonly byte[] _prefix=ArrayPool<byte>.Shared.Rent(BlockSize);
    private int _position;
    private int _available;
    private long _consumed=stream.CanSeek ? stream.Position : 0;
    private bool _skipLineFeed;
    internal long CompletedOffset { get; private set; } = stream.CanSeek ? stream.Position : 0;
    internal bool LineTerminated { get; private set; }

    public void Dispose()
    {
        ArrayPool<byte>.Shared.Return(_buffer);
        ArrayPool<byte>.Shared.Return(_prefix);
    }

    internal async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        var line = await ReadLineBytesAsync(cancellationToken).ConfigureAwait(false);
        return line is { } bytes ? Encoding.UTF8.GetString(bytes.Span) : null;
    }

    // The returned memory is borrowed until the next read. Consume and dispose any
    // JsonDocument synchronously before advancing the stream or returning the buffers.
    internal async ValueTask<ReadOnlyMemory<byte>?> ReadLineBytesAsync(CancellationToken cancellationToken)
    {
        if(_skipLineFeed)
        {
            if(await FillAsync(cancellationToken).ConfigureAwait(false) && _buffer[_position]=='\n')
            {_position++;_consumed++;CompletedOffset=_consumed;}
            _skipLineFeed=false;
        }
        byte[]? retained=null;
        var start=_consumed;long length=0;var prefixCount=0;var ended=false;
        byte[]? envelope=null;LineSyntax? syntax=null;var full=false;
        while(await FillAsync(cancellationToken).ConfigureAwait(false))
        {
            var end=FindLineEnd(_buffer,_position,_available-_position);
            var count=end<0 ? _available-_position : end;
            if(!stream.CanSeek && length+count>BlockSize)
            {
                var required=checked((int)length+count);
                if(retained is null)
                {
                    retained=new byte[required];
                    _prefix.AsSpan(0,prefixCount).CopyTo(retained);
                }
                else if(retained.Length<required)
                    Array.Resize(ref retained,(int)Math.Max(required,Math.Min(2L*retained.Length,Array.MaxLength)));
                _buffer.AsSpan(_position,count).CopyTo(retained.AsSpan((int)length));
            }
            Append(_buffer.AsSpan(_position,count),start,ref prefixCount,ref envelope,ref syntax,ref full);
            _position+=count;_consumed+=count;length+=count;
            if(end>=0)
            {
                _skipLineFeed=_buffer[_position]=='\r';
                _position++;_consumed++;ended=true;break;
            }
        }
        if(length==0 && !ended)return null;
        LineTerminated=ended;
        if(ended)CompletedOffset=_consumed;
        if(length<=BlockSize)return WithoutBom(_prefix,prefixCount,start);
        if(!full)
        {
            var complete=syntax!.Complete();
            if(!syntax.RequiresFullRead)return complete ? envelope! : ReadOnlyMemory<byte>.Empty;
        }
        return retained is not null ? WithoutBom(retained,checked((int)length),start) : await ReadRangeAsync(start,length,cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        if(_position<_available)return true;
        _available=await stream.ReadAsync(_buffer,cancellationToken).ConfigureAwait(false);
        _position=0;return _available>0;
    }

    private static int FindLineEnd(byte[] bytes,int start,int count)=>bytes.AsSpan(start,count).IndexOfAny((byte)'\r',(byte)'\n');

    private void Append(ReadOnlySpan<byte> bytes,long start,ref int prefixCount,ref byte[]? envelope,ref LineSyntax? syntax,ref bool full)
    {
        var copy=Math.Min(BlockSize-prefixCount,bytes.Length);
        bytes[..copy].CopyTo(_prefix.AsSpan(prefixCount));prefixCount+=copy;bytes=bytes[copy..];
        if(bytes.IsEmpty || full)return;
        if(syntax is null)
        {
            var bom=BomLength(_prefix,prefixCount,start);
            var prefix=_prefix.AsSpan(bom,prefixCount-bom);
            envelope=ReadEnvelope(prefix);
            if(envelope is null){full=true;return;}
            syntax=new();syntax.Append(prefix);
        }
        syntax.Append(bytes);
    }

    private async Task<ReadOnlyMemory<byte>> ReadRangeAsync(long start,long length,CancellationToken cancellationToken)
    {
        var resume=stream.Position;
        try
        {
            stream.Position=start;
            var bytes=new byte[checked((int)length)];
            await stream.ReadExactlyAsync(bytes,cancellationToken).ConfigureAwait(false);
            return WithoutBom(bytes,bytes.Length,start);
        }
        finally{stream.Position=resume;}
    }

    private static int BomLength(byte[] bytes,int count,long start)=>start==0 && count>=3 && bytes[0]==0xef && bytes[1]==0xbb && bytes[2]==0xbf ? 3 : 0;
    private static ReadOnlyMemory<byte> WithoutBom(byte[] bytes,int count,long start)
    {
        var bom=BomLength(bytes,count,start);return bytes.AsMemory(bom,count-bom);
    }

    private static byte[]? ReadEnvelope(ReadOnlySpan<byte> prefix)
    {
        try
        {
            var reader=new Utf8JsonReader(prefix,false,default);
            string? type=null,eventType=null,call=null;DateTimeOffset? at=null;var payload=false;var sawPayload=false;
            while(reader.Read())
            {
                if(reader.TokenType==JsonTokenType.EndObject && reader.CurrentDepth==1)payload=false;
                if(reader.TokenType!=JsonTokenType.PropertyName)continue;
                var depth=reader.CurrentDepth;
                if(depth==1 && reader.ValueTextEquals("payload"))
                {if(!reader.Read())break;payload=reader.TokenType==JsonTokenType.StartObject;sawPayload|=payload;continue;}
                if(depth==1 && reader.ValueTextEquals("type"))
                {if(!reader.Read())break;if(reader.TokenType==JsonTokenType.String)type=reader.GetString();continue;}
                if(depth==1 && reader.ValueTextEquals("timestamp"))
                {if(!reader.Read())break;if(reader.TokenType==JsonTokenType.String && reader.TryGetDateTimeOffset(out var date))at=date;continue;}
                if(payload && depth==2 && (reader.ValueTextEquals("type") || reader.ValueTextEquals("call_id")))
                {
                    var isType=reader.ValueTextEquals("type");if(!reader.Read())break;
                    if(reader.TokenType==JsonTokenType.String){if(isType)eventType=reader.GetString();else call=reader.GetString();}
                }
            }
            if(!sawPayload || at is null)return null;
            var supported=type=="compacted"
                || type=="event_msg" && eventType is "user_message" or "agent_message" or "item_completed"
                || type=="response_item" && (eventType is "message" or "reasoning"
                    || call is not null && eventType is "function_call" or "custom_tool_call" or "function_call_output" or "custom_tool_call_output");
            return supported ? JsonSerializer.SerializeToUtf8Bytes(new {timestamp=at,type,payload=new {type=eventType,call_id=call}}) : null;
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException){return null;}
    }

    // Remove only string contents; Utf8JsonReader still validates every structural token and the real line ending.
    private sealed class LineSyntax
    {
        private static readonly SearchValues<byte> StringSpecials=SearchValues.Create(new byte[]
            {0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,(byte)'"',(byte)'\\'});
        private readonly byte[] _syntax=new byte[8192];
        private readonly byte[] _literal=new byte[128];
        
        private JsonReaderState _state;
        private int _count,_literalCount,_unicodeDigits;
        private int _rootTypes,_timestamps,_payloads,_eventTypes,_calls;
        private bool _inString,_escaped,_longString,_invalid,_rootComplete;
        internal bool RequiresFullRead {get;private set;}

        internal void Append(ReadOnlySpan<byte> bytes)
        {
            if(_invalid || RequiresFullRead)return;

            while(!bytes.IsEmpty && !_invalid && !RequiresFullRead)
            {
                if(!_inString)
                {
                    var quote=bytes.IndexOf((byte)'"');
                    var count=quote<0 ? bytes.Length : quote;
                    Write(bytes[..count]);bytes=bytes[count..];
                    if(bytes.IsEmpty)break;
                    _inString=true;_literalCount=1;_literal[0]=(byte)'"';_longString=false;
                    bytes=bytes[1..];continue;
                }
                if(!_escaped && _unicodeDigits==0)
                {
                    var special=bytes.IndexOfAny(StringSpecials);
                    var count=special<0 ? bytes.Length : special;
                    Remember(bytes[..count]);bytes=bytes[count..];
                    if(bytes.IsEmpty)break;
                }
                var value=bytes[0];bytes=bytes[1..];Remember([value]);
                if(_unicodeDigits>0)
                {
                    if(!IsHex(value)){_invalid=true;break;}
                    _unicodeDigits--;continue;
                }
                if(_escaped)
                {
                    _escaped=false;
                    if(value=='u')_unicodeDigits=4;
                    else if(value is not ((byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t'))_invalid=true;
                    continue;
                }
                if(value=='\\'){_escaped=true;continue;}
                if(value=='"')
                {
                    _inString=false;
                    Write(_longString ? "\"\""u8 : _literal.AsSpan(0,_literalCount));
                }
                else if(value<0x20)_invalid=true;
            }
        }

        private void Remember(ReadOnlySpan<byte> bytes)
        {
            if(_longString)return;
            if(bytes.Length>_literal.Length-_literalCount){_longString=true;return;}
            bytes.CopyTo(_literal.AsSpan(_literalCount));_literalCount+=bytes.Length;
        }

        private void Write(ReadOnlySpan<byte> bytes)
        {
            while(!bytes.IsEmpty && !_invalid && !RequiresFullRead)
            {
                if(_count==_syntax.Length)
                {
                    Parse(false);
                    if(_count==_syntax.Length){RequiresFullRead=true;return;}
                }
                var count=Math.Min(bytes.Length,_syntax.Length-_count);
                bytes[..count].CopyTo(_syntax.AsSpan(_count));_count+=count;bytes=bytes[count..];
            }
        }

        private void Parse(bool final)
        {
            try
            {
                var reader=new Utf8JsonReader(_syntax.AsSpan(0,_count),final,_state);
                while(reader.Read())
                {
                    if(reader.TokenType==JsonTokenType.EndObject && reader.CurrentDepth==0)_rootComplete=true;
                    if(reader.TokenType!=JsonTokenType.PropertyName)continue;
                    if(reader.ValueTextEquals("rate_limits") || reader.ValueTextEquals("response"))RequiresFullRead=true;
                    if(reader.CurrentDepth==1)
                    {
                        if(reader.ValueTextEquals("type") && ++_rootTypes>1)RequiresFullRead=true;
                        if(reader.ValueTextEquals("timestamp") && ++_timestamps>1)RequiresFullRead=true;
                        if(reader.ValueTextEquals("payload") && ++_payloads>1)RequiresFullRead=true;
                    }
                    else if(reader.CurrentDepth==2)
                    {
                        if(reader.ValueTextEquals("type") && ++_eventTypes>1)RequiresFullRead=true;
                        if(reader.ValueTextEquals("call_id") && ++_calls>1)RequiresFullRead=true;
                        if(reader.ValueTextEquals("object"))RequiresFullRead=true;
                    }
                }
                var consumed=(int)reader.BytesConsumed;_state=reader.CurrentState;
                _syntax.AsSpan(consumed,_count-consumed).CopyTo(_syntax);_count-=consumed;
            }
            catch(JsonException){_invalid=true;}
        }

        internal bool Complete()
        {
            if(_invalid || _inString || _escaped || _unicodeDigits>0)return false;
            Parse(true);return !_invalid && _rootComplete && _count==0;
        }

        private static bool IsHex(byte value)=>value is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';
    }
}


