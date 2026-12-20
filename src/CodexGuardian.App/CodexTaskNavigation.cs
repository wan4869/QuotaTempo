namespace CodexGuardian.App;

internal sealed record CodexThreadLink(string ThreadId);
internal static class CodexTaskNavigation
{
    internal static Uri ThreadUri(string threadId)=>new("codex://threads/"+Uri.EscapeDataString(threadId));
    internal static bool Open(string threadId)
    {
        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ThreadUri(threadId).AbsoluteUri){UseShellExecute=true});return true;}
        catch(System.ComponentModel.Win32Exception){return false;}
    }
}
