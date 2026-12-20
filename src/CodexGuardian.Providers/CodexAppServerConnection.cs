using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

namespace CodexGuardian.Providers;

public sealed class CodexAppServerConnection : IDisposable
{
    public static CodexAppServerConnection Shared { get; } = new();
    private readonly SemaphoreSlim _gate = new(1,1);
    private readonly SemaphoreSlim _writes = new(1,1);
    private readonly ConcurrentDictionary<int,TaskCompletionSource<string?>> _pending = new();
    private Process? _process;
    private int _id;
    private bool _initialized;
    public long Revision { get; private set; }
    public event Action? Updated;

    public async Task<string?> RequestAsync(string method,object? parameters,TimeSpan timeout,CancellationToken cancellationToken=default)
    {
        Process active;
        using var source=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(timeout);
        try
        {
            await _gate.WaitAsync(source.Token).ConfigureAwait(false);
            try
            {
                if(_process is null || _process.HasExited || !_initialized)
                {
                    DisposeProcess();
                    var executable=CodexAppServerQuotaProbe.FindRunningCodexExecutable();
                    if(executable is null) return null;
                    var process=new Process { StartInfo=new() { FileName=executable,
                        WorkingDirectory=Path.GetDirectoryName(executable)!,UseShellExecute=false,CreateNoWindow=true,
                        RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true } };
                    process.StartInfo.ArgumentList.Add("app-server");process.StartInfo.ArgumentList.Add("--stdio");
                    if(!process.Start()) {process.Dispose();return null;}
                    _process=process;
                    _=ReadMessagesAsync(process);
                    _=DrainErrorsAsync(process);
                    var initialized=await SendRequestAsync(process,"initialize",new {
                        clientInfo=new {name="codex-quota-desk",version="1.0.0"},capabilities=new {experimentalApi=true}},source.Token).ConfigureAwait(false);
                    if(initialized is null) {DisposeProcess();return null;}
                    await WriteAsync(process,JsonSerializer.Serialize(new {method="initialized"}),source.Token).ConfigureAwait(false);
                    _initialized=true;
                }
                active=_process!;
            }
            finally {_gate.Release();}
            return await SendRequestAsync(active,method,parameters,source.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested) {return null;}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) {return null;}
    }
    private async Task<string?> SendRequestAsync(Process process,string method,object? parameters,CancellationToken token)
    {
        var id=Interlocked.Increment(ref _id);
        var completion=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id]=completion;
        try
        {
            await WriteAsync(process,JsonSerializer.Serialize(new {id,method,@params=parameters}),token).ConfigureAwait(false);
            return await completion.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally {_pending.TryRemove(id,out _);}
    }
    private async Task WriteAsync(Process process,string line,CancellationToken token)
    {
        await _writes.WaitAsync(token).ConfigureAwait(false);
        try {await process.StandardInput.WriteLineAsync(line.AsMemory(),token).ConfigureAwait(false);await process.StandardInput.FlushAsync(token).ConfigureAwait(false);}
        finally {_writes.Release();}
    }
    private async Task ReadMessagesAsync(Process process)
    {
        try
        {
            while(await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                using var document=JsonDocument.Parse(line);var root=document.RootElement;
                if(root.TryGetProperty("id",out var id) && id.TryGetInt32(out var number) && _pending.TryGetValue(number,out var completion))
                    completion.TrySetResult(root.TryGetProperty("error",out _) ? null : line);
                else if(root.TryGetProperty("method",out var method) && method.GetString() is "account/updated" or "account/rateLimits/updated")
                {Revision++;Updated?.Invoke();}
            }
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or JsonException) { }
        finally {if(ReferenceEquals(_process,process)) { _initialized=false; foreach(var entry in _pending.Values) entry.TrySetResult(null); }}
    }
    private static async Task DrainErrorsAsync(Process process)
    {
        try {var buffer=new char[4096];while(await process.StandardError.ReadAsync(buffer).ConfigureAwait(false)>0) { }}
        catch(Exception ex) when(ex is IOException or InvalidOperationException) { }
    }
    private void DisposeProcess()
    {
        if(_process is not { } process) return;
        _process=null;_initialized=false;
        try {if(!process.HasExited) process.Kill(entireProcessTree:true);}
        catch(InvalidOperationException) { }
        process.Dispose();
    }
    public void Dispose()=>DisposeProcess();
}
