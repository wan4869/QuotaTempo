# Ask only this installation's resident window to remove its tray icon and quit.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference='Stop'
if (!('QuotaTempo.WindowOwner' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
namespace QuotaTempo {
    public static class WindowOwner {
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        public static bool Close(int expected) {
            var h=FindWindow("QuotaTempo.Widget",null);
            int pid;
            return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out pid)!=0 && pid==expected &&
                PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
        }
    }
}
"@
}
$path=[IO.Path]::GetFullPath($Executable)
$name=[IO.Path]::GetFileNameWithoutExtension($path)
foreach ($candidate in @(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object Path -eq $path)) {
    try {
        if ([QuotaTempo.WindowOwner]::Close($candidate.Id) -and !$candidate.WaitForExit(8000)) {
            throw 'QuotaTempo is busy. Close its open dialogs before retrying the update.'
        }
    } finally { $candidate.Dispose() }
}

