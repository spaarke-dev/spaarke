<#
.SYNOPSIS
    Register (or remove) the scheduled runaway-process scan for the current user.

.DESCRIPTION
    Runs `runaway-processes.py notify` every -IntervalMinutes while you are signed in. Each run scans for processes that
    Claude Code sessions left running and shows a Windows notification once for each new spinning tree (safe-to-stop,
    likely-leaked, check). It never stops anything: stopping stays a `kill` on the user's yes. The same scan refreshes
    the report the SessionStart banner shows, and scans at least 15 minutes apart let it catch processes that are hot
    now but have a low lifetime average (.claude/FAILURE-MODES.md G-26).

    The task runs pythonw.exe (no console window) as you, only while you are signed in, at most one run at a time,
    each limited to 5 minutes. By default it runs the scanner from the repository's main checkout (the first
    `git worktree list` entry), so removing a worktree never breaks it; that checkout needs the script (master).

    It also installs the Start-menu shortcut "Spaarke runaway processes". Windows shows a desktop program's
    notifications only for an app ID a Start-menu shortcut carries, so without it every notification is dropped
    silently; with it they appear as "Spaarke runaway processes" and can be switched on or off in
    Settings > System > Notifications. Opening the shortcut shows the current report.

.PARAMETER IntervalMinutes
    Minutes between scans (5-120, default 15).

.PARAMETER ScriptPath
    The runaway-processes.py to run. Default: scripts\quality\runaway-processes.py in the main checkout.

.PARAMETER Unregister
    Remove the task and the shortcut.

.EXAMPLE
    .\scripts\quality\Register-RunawayScan.ps1
.EXAMPLE
    .\scripts\quality\Register-RunawayScan.ps1 -Unregister
#>
[CmdletBinding()]
param(
    [ValidateRange(5, 120)] [int] $IntervalMinutes = 15,
    [string] $ScriptPath,
    [switch] $Unregister
)

$ErrorActionPreference = 'Stop'
$TaskPath = '\Spaarke\'
$TaskName = 'RunawayProcessScan'
$AppId = 'Spaarke.RunawayProcesses'          # must match TOAST_APP in runaway-processes.py
$Shortcut = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Spaarke runaway processes.lnk'

if ($Unregister) {
    if (Get-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Confirm:$false
        Write-Output "Removed scheduled task $TaskPath$TaskName."
    } else {
        Write-Output "Scheduled task $TaskPath$TaskName is not registered."
    }
    if (Test-Path -LiteralPath $Shortcut) {
        Remove-Item -LiteralPath $Shortcut
        Write-Output "Removed the Start-menu shortcut $Shortcut."
    }
    return
}

if (-not $ScriptPath) {
    $main = (git -C $PSScriptRoot worktree list --porcelain | Select-Object -First 1) -replace '^worktree\s+', ''
    if (-not $main) { throw "Could not find the main checkout with 'git worktree list'; pass -ScriptPath." }
    $ScriptPath = Join-Path $main 'scripts\quality\runaway-processes.py'
}
$ScriptPath = [IO.Path]::GetFullPath($ScriptPath)
if (-not (Test-Path -LiteralPath $ScriptPath)) {
    throw "$ScriptPath does not exist. Update that checkout to master first, or pass -ScriptPath."
}
if (-not (Select-String -LiteralPath $ScriptPath -Pattern 'def cmd_notify' -Quiet)) {
    throw "$ScriptPath has no 'notify' command (an older version). Update that checkout to master first, or pass -ScriptPath."
}
$RepoRoot = Split-Path (Split-Path (Split-Path $ScriptPath))

# The real interpreter's pythonw.exe, not the Microsoft Store alias in WindowsApps (that stub can hang; G-26).
$python = Get-Command python -CommandType Application -ErrorAction SilentlyContinue |
    Where-Object { $_.Source -notmatch '\\WindowsApps\\' } | Select-Object -First 1
if (-not $python) { throw 'No python.exe found on PATH outside WindowsApps.' }
$pythonw = & $python.Source -c "import os, sys; print(os.path.join(os.path.dirname(sys.executable), 'pythonw.exe'))"
if (-not (Test-Path -LiteralPath $pythonw)) { throw "pythonw.exe not found next to $($python.Source)." }

# The shortcut carries the app ID (System.AppUserModel.ID), which only the shell property store can set.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
namespace SpaarkeRunawayScan {
  [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IShellLinkW {
    void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder f, int c, IntPtr fd, uint fl);
    void GetIDList(out IntPtr p); void SetIDList(IntPtr p);
    void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder n, int c);
    void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string n);
    void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder d, int c);
    void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string d);
    void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder a, int c);
    void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string a);
    void GetHotkey(out short h); void SetHotkey(short h);
    void GetShowCmd(out int s); void SetShowCmd(int s);
    void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder p, int c, out int i);
    void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string p, int i);
    void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string p, uint r);
    void Resolve(IntPtr h, uint f);
    void SetPath([MarshalAs(UnmanagedType.LPWStr)] string f);
  }
  [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IPropertyStore {
    void GetCount(out uint c); void GetAt(uint i, out PropertyKey k);
    void GetValue(ref PropertyKey k, out PropVariant v); void SetValue(ref PropertyKey k, ref PropVariant v); void Commit();
  }
  [StructLayout(LayoutKind.Sequential, Pack = 4)] struct PropertyKey { public Guid fmtid; public uint pid; }
  [StructLayout(LayoutKind.Explicit, Size = 24)] struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }
  [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class CShellLink {}
  public static class Shortcut {
    public static void Create(string lnk, string target, string args, string workdir, string appId, string description) {
      var link = (IShellLinkW)new CShellLink();
      link.SetPath(target); link.SetArguments(args); link.SetWorkingDirectory(workdir); link.SetDescription(description);
      var store = (IPropertyStore)link;
      var key = new PropertyKey { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };  // System.AppUserModel.ID
      var pv = new PropVariant { vt = 31, p = Marshal.StringToCoTaskMemUni(appId) };                 // VT_LPWSTR
      try { store.SetValue(ref key, ref pv); store.Commit(); } finally { Marshal.FreeCoTaskMem(pv.p); }
      ((IPersistFile)link).Save(lnk, true);
    }
  }
}
'@
$console = (Get-Command powershell.exe -CommandType Application).Source
[SpaarkeRunawayScan.Shortcut]::Create($Shortcut, $console,
    "-NoExit -NoProfile -Command `"& '$($python.Source)' '$ScriptPath'`"", $RepoRoot, $AppId,
    'Show the processes Claude Code sessions left running')

$action = New-ScheduledTaskAction -Execute $pythonw -Argument "`"$ScriptPath`" notify" -WorkingDirectory $RepoRoot
$trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) `
    -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 5) `
    -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -Hidden
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited

Register-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Action $action -Trigger $trigger -Settings $settings `
    -Principal $principal -Description 'Scans for processes Claude Code sessions left running and notifies once per new spinning tree. Never stops anything. Source: scripts/quality/Register-RunawayScan.ps1' `
    -Force | Out-Null

Write-Output "Registered $TaskPath$TaskName every $IntervalMinutes min (first run in about 1 min)."
Write-Output "  runs: $pythonw `"$ScriptPath`" notify"
Write-Output "  notifications appear as 'Spaarke runaway processes' (shortcut: $Shortcut)"
Write-Output "  remove: .\scripts\quality\Register-RunawayScan.ps1 -Unregister"
