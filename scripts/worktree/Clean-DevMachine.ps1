#Requires -Version 7.0
<#
.SYNOPSIS
    Periodic cleanup of a Windows dev machine: finished git worktrees anywhere, and idle scratch folders.

.DESCRIPTION
    On 2026-12-10 C: was down to 22 GB free; 208 finished worktrees (346 GB) were removed by hand and about 400 scratch
    folders left by publish-size measurements remained. Clean-AgentWorktrees.ps1 only looks under .claude\worktrees.

    WORKTREES (every registered worktree of the repository, wherever it is). Removed only when ALL hold:
      1. not the main checkout, not locked, not holding the folder this script runs from, no other worktree inside it;
      2. no Claude desktop session that is not archived has it as its home or has worked in it (read from the app's
         session records; when those cannot be read, every worktree is kept and the run exits 1), and no Claude session
         of any kind, terminal ones included, wrote a transcript for it in the last -ProjectMinIdleDays;
      3. not the worktree of an open project. A project worktree (folder spaarke-wt-*, branch work/*, or a folder or
         branch named in projects/INDEX.md) is NEVER removed for being idle: its project must be marked finished, by a
         projects/<name>/.archived on origin/master (written by /devops-project-archive) that
           - says "Final status: Completed" or "Cancelled",
           - names this very folder and the branch checked out in it,
           - carries the skill's own "PRESERVED" remark, not an instruction to keep the worktree,
           - gives an archive date, and the worktree was not used more than three days after it,
         and INDEX.md must no longer list it. Anything missing, different or unreadable keeps it. When INDEX.md or
         origin/master cannot be read, every worktree is kept and the run exits 1;
      4. for every other worktree: its owner is known and finished. A folder is NEVER removed because nobody claims it
         (owner, 2026-12-27, after 26 merged worktrees of an open project were removed). Its owner is the session that
         ran `git worktree add` (noted by scripts/quality/session-worktrees.py), or else the session that had it as its
         home or wrote a branch in it. That session, and every session that started it, must be archived and must not
         have worked on an open project (its folder, its branch, or a branch or title named after it), and the folder
         must not have been used more than a day after its last activity. A branch or folder named after an open
         project (ip-r1/x for spaarke-ip-module-r1) also keeps it. Open here: in INDEX.md, or a folder projects/<name>
         on origin/master without an .archived that says Completed or Cancelled. No known owner: kept, and the log says so;
      5. idle at least -MinIdleDays, or -ProjectMinIdleDays for a project worktree: newest of the HEAD commit and the
         newest reflog entry;
      6. HEAD is on origin/master, or GitHub shows a MERGED pull request that contains it (`gh api`). A detached
         worktree also keeps when its HEAD history holds a commit that no branch or tag has;
      7. `git status` succeeds without warnings and shows no uncommitted or untracked files;
      8. every git-ignored file in it is build output. Anything else (.env*, media, .vscode, rollback or backup
         folders, local config, data) keeps the worktree and is listed. One exception: a .claude\settings.local.json
         identical to the main checkout's copy, which Claude Code creates in each worktree;
      9. no process has its current folder, executable or command line inside it.
    Removal goes ONLY through Remove-WorktreeSafe.ps1 (never -Force). The branch is kept.

    SCRATCH FOLDERS: every folder directly under -ScratchRoot, and the folders directly under -DriveRoot whose name
    looks like a session scratch folder (p<digits>*, w<digits>*, t<digits>*, wt<digits>*, wtrv*, wtrev*, ...).
    Deleted only when ALL hold:
      1. the folder is not a link or on PATH, and neither it nor a folder directly inside it is named like a backup or
         rollback;
      2. it holds no git repository or worktree at any depth;
      3. nothing in it was created or written for -ScratchMinIdleDays;
      4. no process is using it;
      5. an archived session worked in it, and rule 4 for worktrees holds for that session and the folder's name. A
         folder that a session which is not archived worked in is kept, and so is one no session record names.
    Links inside are removed as links; their targets are never entered. Deletion is file by file and folder by folder
    (no recursive delete). Loose files directly under -ScratchRoot or -DriveRoot are never touched.

    Anything the script cannot read or decide is kept.

    Known limits:
      - ignored files under node_modules, bin, obj, __pycache__ and .vs are never inspected, and media under a build
        output folder (dist, out, build, ...) counts as build output;
      - a scratch folder's age is its files' created and written times: a folder MOVED into -ScratchRoot keeps its old
        times and gets no grace period; backup folders deeper than one level and loose *.bak files go with the folder;
      - a branch worktree's commits that were amended or rebased away stay only in its reflog and go with it;
      - processes of other users or elevated processes cannot be inspected; a process that only holds an open file
        (current folder and command line elsewhere) is not seen, so its delete fails and is reported;
      - files hidden with `git update-index --assume-unchanged / --skip-worktree` are not seen;
      - session folders come from files of the Claude desktop app whose format is not documented. A folder
        entry of an unknown shape, or no worked-in folder in any record of a session that is not archived, keeps every worktree;
      - a session started in a terminal has no record that says whether it is still wanted. Its folder is protected
        while its process runs and for -ProjectMinIdleDays after its last transcript entry; a temporary worktree it
        only worked in, without starting there, has the process, idle and merge rules alone;
      - a temporary worktree on a work/* branch counts as a project worktree, and no marker names it: it stays until
        the session that made it removes it;
      - most folders under -ScratchRoot are written by commands that never made them the current folder, so no session
        record names them: they stay until someone deletes them. The same goes for a temporary worktree whose session
        was deleted, or that was added by a script file before or without the hook above;
      - an open project behind an abbreviation nobody can derive ("rre" for rules-engine) is recognised only by the
        folders, branches and titles of the archived session and the sessions that started it;
      - an open session that added a worktree from a script file and only used it through `git -C` has left no trace in
        it: when an archived session is on record there too, the merged, clean and idle rules alone protect it;
      - an open project in a folder and on a branch with other names is known only by its row in projects/INDEX.md;
      - -WhatIf does not fetch origin/master, so a real run can remove a few more worktrees than the preview listed.

.PARAMETER RepoRoot
    Any folder inside the repository whose worktrees are cleaned. Default: the repository this script is in.

.PARAMETER ScratchRoot
    Folder whose subfolders are scratch. Default C:\tmp. Pass '' to skip.

.PARAMETER DriveRoot
    Folder whose scratch-NAMED subfolders are scratch. Default C:\. Pass '' to skip.

.PARAMETER MinIdleDays
    Minimum idle days for a temporary worktree (every worktree that is not a project worktree). Default 3.

.PARAMETER ProjectMinIdleDays
    Minimum idle days for the worktree of a FINISHED project (an open project's is never removed), and for a folder a
    Claude session was started in. Default 14. A larger -MinIdleDays applies to them too.

.PARAMETER SessionRoot
    Folder holding the Claude desktop app's session records (local_*.json, at any depth). Default: the app's own data
    folders. Pass '' on a machine without the desktop app: no owner is known then, so only finished projects' worktrees
    can be removed.

.PARAMETER TranscriptRoot
    Folder holding Claude Code's transcripts, one subfolder per folder a session was started in. Default: "projects" in
    Claude Code's own folder. Only names and times are read. Pass '' to skip.

.PARAMETER ScratchMinIdleDays
    Minimum idle days for a scratch folder. Default 7.

.EXAMPLE
    pwsh scripts/worktree/Clean-DevMachine.ps1 -WhatIf     # report only: nothing is changed
.EXAMPLE
    pwsh scripts/worktree/Clean-DevMachine.ps1             # remove
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$RepoRoot = $PSScriptRoot,
    [AllowEmptyString()][string]$ScratchRoot = 'C:\tmp',
    [AllowEmptyString()][string]$DriveRoot = 'C:\',
    [ValidateRange(0, 3650)][int]$MinIdleDays = 3,
    [ValidateRange(0, 3650)][int]$ProjectMinIdleDays = 14,
    [AllowEmptyString()][string]$SessionRoot = 'auto',
    [AllowEmptyString()][string]$TranscriptRoot = (Join-Path ($env:CLAUDE_CONFIG_DIR ? $env:CLAUDE_CONFIG_DIR : "$HOME\.claude") 'projects'),
    [ValidateRange(0, 3650)][int]$ScratchMinIdleDays = 7
)

$ErrorActionPreference = 'Stop'

# Folder names at the drive root that sessions use for throw-away work. Anything else at the root is never considered.
$RootScratchName = '^(?:(?:p|t|w|ps|pubf?|wb|wt|wvf|wvs|wtcp|wtdep|wtpg|wtss)\d|wtre?v)'
$BackupName = 'bak|bkp|\dbk|backup|roll[-_ ]?back|revert|restore|snapshot|keep|hold|save|orig|quarantine'
# Tool installs whose names look like scratch names (w64devkit, t32, p4).
$ToolName = '^(?:w64|w32)|^(?:p4|t32)$'
# Ignored folders that only ever hold dependencies or compiler output: their contents are not inspected.
$OpaqueOutput = @('node_modules', 'bin', 'obj', '__pycache__', '.vs')
# Ignored folders that hold build output. They are still searched for .env*, .vscode and rollback/backup folders.
$OutputDir = '^(?:dist|dist-ribbon|out|build|publish|publish-.*|generated|\.generated|TestResults|coverage|jscpd-report|\.vite|\.turbo)$'
$OutputPath = @(
    '^\.husky/_/'                                                                   # generated by `husky install`
    '^deploy/[^/]*publish[^/]*(?:\.zip$|/)'                                         # publish folders and their zips
    '\.(?:log|tsbuildinfo|trx)$'
    '^src/(?:solutions|client/shared)/[^/]+/src/.*\.(?:js|d\.ts|js\.map|d\.ts\.map)$'  # tsc output beside sources
)

function ConvertTo-NormalPath([string]$p) {
    $full = [IO.Path]::GetFullPath(($p -replace '/', '\'))
    if ($full.Length -gt [IO.Path]::GetPathRoot($full).Length) { $full = $full.TrimEnd('\') }
    return $full
}
function Test-AtOrUnder([string]$child, [string]$root) {
    $child -ieq $root -or $child.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}
function Format-GB([long]$bytes) { '{0:N2} GB' -f ($bytes / 1GB) }

# --- processes -------------------------------------------------------------------------------------------------------
# Windows does not report a process's current folder through WMI; it is read from the process's own parameter block.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class SprkProcessFolder {
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, IntPtr size, out IntPtr read);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr[] info, int length, out int returned);
    static byte[] Read(IntPtr process, IntPtr address, int count) {
        var buffer = new byte[count]; IntPtr read;
        return ReadProcessMemory(process, address, buffer, (IntPtr)count, out read) ? buffer : null;
    }
    // 64-bit layout: PEB.ProcessParameters at 0x20, RTL_USER_PROCESS_PARAMETERS.CurrentDirectory at 0x38.
    public static string Get(int pid) {
        IntPtr process = OpenProcess(0x0410, false, pid);
        if (process == IntPtr.Zero) return null;
        try {
            var info = new IntPtr[6]; int returned;
            if (NtQueryInformationProcess(process, 0, info, 6 * IntPtr.Size, out returned) != 0) return null;
            var pointer = Read(process, info[1] + 0x20, 8);
            if (pointer == null) return null;
            var text = Read(process, (IntPtr)BitConverter.ToInt64(pointer, 0) + 0x38, 16);
            if (text == null) return null;
            var path = Read(process, (IntPtr)BitConverter.ToInt64(text, 8), BitConverter.ToUInt16(text, 0));
            return path == null ? null : Encoding.Unicode.GetString(path);
        }
        finally { CloseHandle(process); }
    }
}
'@

# Without current folders, "no process is using it" cannot be known: stop rather than guess.
if (-not [SprkProcessFolder]::Get($PID)) { Write-Output 'Cannot read process current folders - nothing touched.'; exit 2 }

$script:Processes = $null
$script:ProcessesRead = [DateTime]::MinValue
function Get-UsingProcess([string]$folder) {
    # Name (and pid) of a process using $folder, or $null. The snapshot is refreshed when older than 30 s.
    if (([DateTime]::UtcNow - $script:ProcessesRead).TotalSeconds -gt 30) {
        $script:Processes = @(Get-CimInstance Win32_Process -Property ProcessId, Name, CommandLine, ExecutablePath |
            Where-Object { $_.ProcessId -ne $PID } | ForEach-Object {
                [pscustomobject]@{
                    Label = "$($_.Name) $($_.ProcessId)"
                    Cwd   = "$([SprkProcessFolder]::Get([int]$_.ProcessId))".TrimEnd('\')
                    Exe   = "$($_.ExecutablePath)"
                    Cmd   = "$($_.CommandLine)" -replace '/', '\'
                }
            })
        $script:ProcessesRead = [DateTime]::UtcNow
    }
    $inCmd = [regex]::Escape($folder) + '(?=$|[\\"''\s;,)=])'
    foreach ($p in $script:Processes) {
        if (($p.Cwd -and (Test-AtOrUnder $p.Cwd $folder)) -or ($p.Exe -and (Test-AtOrUnder $p.Exe $folder)) -or
            ($p.Cmd -match $inCmd)) { return $p.Label }
    }
    return $null
}

# --- folder walk (never follows a link) ------------------------------------------------------------------------------
function Get-Tree([string]$Root, [Nullable[DateTime]]$IdleBefore, [switch]$RefuseGit) {
    # Everything inside $Root, links listed but never entered. Stops early with .Keep set to the reason when the folder
    # cannot be read, holds git data (-RefuseGit) or was touched after $IdleBefore.
    $t = @{ Keep = $null; Bytes = [long]0; Files = [Collections.Generic.List[IO.FileSystemInfo]]::new()
            Dirs = [Collections.Generic.List[IO.DirectoryInfo]]::new(); Links = [Collections.Generic.List[IO.FileSystemInfo]]::new() }
    $top = [IO.DirectoryInfo]::new($Root)
    if ($IdleBefore -and ($top.LastWriteTimeUtc -gt $IdleBefore -or $top.CreationTimeUtc -gt $IdleBefore)) { $t.Keep = 'recent'; return $t }
    $stack = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $stack.Push($top)
    while ($stack.Count) {
        $dir = $stack.Pop()
        try { $entries = @($dir.EnumerateFileSystemInfos()) }
        catch { $t.Keep = "cannot read $($dir.FullName)"; return $t }
        $hasHead = $false; $hasObjects = $false
        foreach ($e in $entries) {
            $isDir = [bool]($e.Attributes -band [IO.FileAttributes]::Directory)
            if ($RefuseGit) {
                if ($e.Name -ieq '.git') { $t.Keep = "holds a git repository or worktree ($($dir.FullName))"; return $t }
                if ($e.Name -ieq 'HEAD' -and -not $isDir) { $hasHead = $true }
                if ($e.Name -ieq 'objects' -and $isDir) { $hasObjects = $true }
            }
            if ($IdleBefore -and ($e.LastWriteTimeUtc -gt $IdleBefore -or $e.CreationTimeUtc -gt $IdleBefore)) { $t.Keep = 'recent'; return $t }
            if (($e.Attributes -band [IO.FileAttributes]::ReparsePoint) -and ($isDir -or $e.LinkTarget)) { $t.Links.Add($e) }
            elseif ($isDir) { $t.Dirs.Add($e); $stack.Push($e) }
            else { $t.Files.Add($e); $t.Bytes += $e.Length }
        }
        if ($hasHead -and $hasObjects) { $t.Keep = "holds a git repository ($($dir.FullName))"; return $t }
    }
    return $t
}

function Remove-Tree([string]$Root, $Tree) {
    # Deletes exactly what Get-Tree listed: links (the link only), files, then folders deepest first, none recursively.
    # Anything that appeared since the walk makes its folder's delete fail, which is reported.
    foreach ($l in $Tree.Links) {
        if ($l.Attributes -band [IO.FileAttributes]::Directory) { [IO.Directory]::Delete($l.FullName, $false) }
        else { [IO.File]::Delete($l.FullName) }
    }
    foreach ($f in $Tree.Files) {
        if ($f.Attributes -band [IO.FileAttributes]::ReadOnly) { $f.Attributes = [IO.FileAttributes]::Normal }
        [IO.File]::Delete($f.FullName)
    }
    for ($i = $Tree.Dirs.Count - 1; $i -ge 0; $i--) { [IO.Directory]::Delete($Tree.Dirs[$i].FullName, $false) }
    [IO.Directory]::Delete($Root, $false)
}

# --- git-ignored files that are not build output ---------------------------------------------------------------------
function Test-LocalFile([string]$relative) {
    # $true when the ignored file at $relative (forward slashes) must keep its worktree.
    $segments = $relative -split '/'
    $leaf = $segments[-1]
    $folders = @($segments | Select-Object -SkipLast 1)
    if ($leaf -like '.env*') { return $true }
    if ($leaf -match '(?:roll[-_ ]?back|backup).*\.(?:zip|7z|tar|gz|bak)$') { return $true }   # a hand-made copy
    if ($folders | Where-Object { $_ -ieq '.vscode' -or $_ -match 'roll[-_ ]?back|backup' }) { return $true }
    if ($folders | Where-Object { $_ -match $OutputDir }) { return $false }
    foreach ($pattern in $OutputPath) { if ($relative -match $pattern) { return $false } }
    return $true
}

function Test-SettingsCopy([string]$worktree, [string]$main, [string]$relative) {
    # Claude Code copies this file into each worktree; an unchanged copy holds nothing of its own.
    if ($relative -ne '.claude/settings.local.json') { return $false }
    $original = Join-Path $main $relative
    return (Test-Path -LiteralPath $original) -and
        (Get-FileHash -LiteralPath (Join-Path $worktree $relative)).Hash -eq (Get-FileHash -LiteralPath $original).Hash
}

function Get-LocalIgnored([string]$worktree, [string]$main) {
    # Relative paths of ignored files that are not build output. Throws when git or the disk cannot answer.
    $entries = & git -C $worktree -c core.quotepath=off ls-files --others --ignored --exclude-standard --directory 2>$null
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files failed' }
    foreach ($entry in $entries) {
        $isDir = $entry.EndsWith('/')
        $rel = $entry.TrimEnd('/')
        if (($rel -split '/') | Where-Object { $_ -in $OpaqueOutput }) { continue }
        $full = Join-Path $worktree $rel
        $item = Get-Item -LiteralPath $full -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint -and $item.LinkTarget) { continue }
        if (-not $isDir) {
            if ((Test-LocalFile $rel) -and -not (Test-SettingsCopy $worktree $main $rel)) { $rel }
            continue
        }
        $stack = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
        $stack.Push([IO.DirectoryInfo]$full)
        while ($stack.Count) {
            foreach ($e in $stack.Pop().EnumerateFileSystemInfos()) {
                $r = $e.FullName.Substring($worktree.Length + 1) -replace '\\', '/'
                if ($e.Name -ieq '.git') { $r; continue }                          # a clone inside: never delete it
                if ($e.Attributes -band [IO.FileAttributes]::ReparsePoint -and $e.LinkTarget) { continue }
                if ($e.Attributes -band [IO.FileAttributes]::Directory) {
                    if ($e.Name -notin $OpaqueOutput) { $stack.Push($e) }
                }
                elseif ((Test-LocalFile $r) -and -not (Test-SettingsCopy $worktree $main $r)) { $r }
            }
        }
    }
}

# --- folders of Claude sessions --------------------------------------------------------------------------------------
function Get-SessionFolder([string]$root) {
    # @{ Path; Home; Session } for every folder of every session: its home, and the folders it worked in. Session is the
    # entry in $sessions: whether it is archived, who started it, its last activity and the branches it wrote.
    # Throws when the records cannot be found or read: a folder we cannot see is one we could delete.
    $roots = if ($root -ne 'auto') { @($root) } else {
        $data = "$env:LOCALAPPDATA\Claude-Data"
        $parents = @("$env:APPDATA\Claude") + @(if (Test-Path -LiteralPath $data) { [IO.Directory]::EnumerateDirectories($data) })
        @($parents | ForEach-Object { Join-Path $_ 'claude-code-sessions' })
    }
    $records = @($roots | Where-Object { Test-Path -LiteralPath $_ } |
        ForEach-Object { [IO.Directory]::EnumerateFiles($_, 'local_*.json', [IO.SearchOption]::AllDirectories) })
    if (-not $records) { throw 'no session records found' }
    $homes = 0
    $workedSeen = 0
    foreach ($file in $records) {
        $session = $null
        foreach ($attempt in 1..3) {                                                # the app may be rewriting the file
            try { $session = [IO.File]::ReadAllText($file) | ConvertFrom-Json -AsHashtable; break }
            catch { if ($attempt -eq 3) { throw "cannot read $(Split-Path -Leaf $file)" }; Start-Sleep -Milliseconds 200 }
        }
        if ($session -isnot [Collections.IDictionary]) { throw "unexpected content in $(Split-Path -Leaf $file)" }
        $folders = @($session['cwd'], $session['originCwd'], $session['worktreePath'], $session['gitAnchorsFolderRealpath'],
            $(if ($session['folderPlace'] -is [Collections.IDictionary]) { $session['folderPlace']['cwd'], $session['folderPlace']['realPath'] }) |
            Where-Object { $_ -is [string] -and $_ })
        $homes += $folders.Count
        $id = "$($session['sessionId'] ? $session['sessionId'] : [IO.Path]::GetFileNameWithoutExtension($file))"
        $archived = $session['isArchived'] -is [bool] -and $session['isArchived']
        $entry = @{ Id = $id; Archived = $archived; Starters = @(); Branches = @(); Last = [long]0; Title = "$($session['title'])"; Folders = [Collections.Generic.List[string]]::new() }
        if ($session.ContainsKey('isArchived') -or $folders) {
            $sessions[$id] = $entry
            foreach ($key in 'cliSessionId', 'lastAssistantCliSessionId') { if ($session[$key]) { $sessionByCli["$($session[$key])"] = $entry } }
        }
        if ($archived) {
            # Evidence for a removal, and against one. A starter link, folder or branch entry in a shape not known here
            # becomes a starter nobody knows ("?"), which keeps the session's folders.
            if ($session['lastActivityAt'] -is [long]) { $entry.Last = [long][Math]::Floor($session['lastActivityAt'] / 1000) }
            $entry.Starters = @(
                if ($session['spawnedFrom']) { $session['spawnedFrom'] -is [Collections.IDictionary] ? "$($session['spawnedFrom']['sessionId'])" : '?' }
                if ($session['startChain']) { $session['startChain'] -is [Collections.IDictionary] ? "$($session['startChain']['firstSessionId'])" : '?' }
            )
            $wrote = @(foreach ($e in $session['writtenBranches']) { if ($e -is [string] -and $e.Contains([char]0)) { $e } else { $entry.Starters += '?' } })
            $entry.Branches = @($wrote | ForEach-Object { $_.Split([char]0)[1] })
            $worked = @(
                foreach ($e in $session['shellFolders']) { , $e }
                foreach ($e in $session['cwdMoves']) { , ($e -is [Collections.IDictionary] ? $e['directory'] : $null) }
                foreach ($e in $session['gitAnchors']) { , ($e -is [Collections.IDictionary] ? $e['gitRoot'] : $null) }
            )
            foreach ($list in @{ Kind = 'home'; Of = $folders }, @{ Kind = 'wrote'; Of = @($wrote | ForEach-Object { $_.Split([char]0)[0] }) }, @{ Kind = 'worked'; Of = $worked }) {
                foreach ($folder in $list.Of) {
                    if ($folder -isnot [string]) { $entry.Starters += '?'; continue }
                    $folder = $folder -replace '^\\\\\?\\(?=[A-Za-z]:)' -replace '^/(?:mnt/)?([A-Za-z])(?=/|$)', '$1:/'
                    if ($folder -notmatch '^[A-Za-z]:[\\/]') { continue }
                    $entry.Folders.Add((ConvertTo-NormalPath $folder))
                    @{ Path = $entry.Folders[-1]; Kind = $list.Kind; Session = $entry }
                }
            }
            continue
        }
        # a session record without a folder: its home would go unprotected (other files here have no isArchived)
        if (-not $folders -and $session.ContainsKey('isArchived')) { throw "no folder in $(Split-Path -Leaf $file) (has the format changed?)" }
        foreach ($folder in $folders) { @{ Path = ConvertTo-NormalPath $folder; Kind = 'home'; Session = $entry } }
        # Folders it worked in. An entry in a shape not known here stops the run, like an unreadable record.
        $worked = @(
            foreach ($e in $session['shellFolders']) { , $e }
            foreach ($e in $session['cwdMoves']) { , ($e -is [Collections.IDictionary] ? $e['directory'] : $null) }
            foreach ($e in $session['gitAnchors']) { , ($e -is [Collections.IDictionary] ? $e['gitRoot'] : $null) }
            foreach ($e in $session['writtenBranches']) { , ($e -is [string] ? $e.Split([char]0)[0] : $null) }        # "<folder>\0<branch>"
        )
        foreach ($folder in $worked) {
            # \\?\C:\x, /c/x and /mnt/c/x are drive paths too; other /x and \\server\x paths are not on this PC's drives
            if ($folder -is [string]) { $folder = $folder -replace '^\\\\\?\\(?=[A-Za-z]:)' -replace '^/(?:mnt/)?([A-Za-z])(?=/|$)', '$1:/' }
            if ($folder -isnot [string] -or $folder -notmatch '^(?:[A-Za-z]:[\\/]|/[^/]|\\\\[^\\?.])') { throw "unexpected folder entry in $(Split-Path -Leaf $file) (has the format changed?)" }
            $workedSeen++
            if ($folder -match '^[A-Za-z]:') { @{ Path = ConvertTo-NormalPath $folder; Kind = 'worked'; Session = $entry } }
        }
    }
    if (-not $workedSeen) { throw 'no session record names a folder it worked in (has the format changed?)' }
    if (-not $homes) { throw 'no session record names a folder (has the format changed?)' }
}

function Get-TranscriptFolder([string]$root) {
    # Newest transcript time per transcript folder. The folder is named after the folder the session was started in, with
    # every character that is not a letter or digit written as "-".
    $times = @{}
    if (-not (Test-Path -LiteralPath $root)) { return $times }                      # Claude Code never ran here
    foreach ($dir in [IO.DirectoryInfo]::new($root).EnumerateDirectories()) {
        $newest = $dir.EnumerateFiles('*.jsonl') | Sort-Object LastWriteTimeUtc | Select-Object -Last 1
        if ($newest) { $times[$dir.Name] = [DateTimeOffset]::new($newest.LastWriteTimeUtc).ToUnixTimeSeconds() }
    }
    return $times
}

# --- projects --------------------------------------------------------------------------------------------------------
function Get-ProjectRegister([string]$main) {
    # What origin/master says about projects: the folders, branches and project names in projects/INDEX.md, and every
    # projects/<name>/.archived. Throws when it cannot be read: a project we cannot see is one we could delete.
    $index = @(& git -C $main show refs/remotes/origin/master:projects/INDEX.md 2>$null)
    if ($LASTEXITCODE -ne 0) { throw 'cannot read projects/INDEX.md on origin/master' }
    $new = { , [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase) }
    $register = @{ Folders = & $new; Branches = & $new; Names = & $new; Open = & $new; Markers = @{} }
    foreach ($line in $index) {
        if ($line -match '^\|\s*`([^`]+)`') { [void]$register.Names.Add($Matches[1]) }
        foreach ($m in [regex]::Matches($line, '[A-Za-z]:[\\/][^`|<>"*?\s]+')) { [void]$register.Folders.Add((ConvertTo-NormalPath $m.Value.TrimEnd('.', ',', ';', ')'))) }
        foreach ($m in [regex]::Matches($line, '`([^`\s]+/[^`\s]+)`')) { [void]$register.Branches.Add($m.Groups[1].Value) }
    }
    if (-not $register.Names.Count -or -not $register.Folders.Count) { throw 'projects/INDEX.md lists no project with a folder (has the format changed?)' }

    $lines = @(& git -C $main grep -iE '^(Archived|Final status|Worktree|Remote branch):' refs/remotes/origin/master -- 'projects/*/.archived' 2>$null)
    if ($LASTEXITCODE -gt 1) { throw 'cannot read the projects/*/.archived files on origin/master' }           # 1: none
    foreach ($line in $lines) {
        if ($line -notmatch '^refs/remotes/origin/master:projects/([^/]+)/\.archived:([^:]+):\s*(.*?)\s*$') { continue }
        $name, $field, $value = $Matches[1], $Matches[2], $Matches[3]
        if (-not $register.Markers.ContainsKey($name)) { $register.Markers[$name] = @{} }
        # a field given twice contradicts itself: joined, it matches nothing below
        $register.Markers[$name][$field] = @(@($register.Markers[$name][$field], $value) | Where-Object { $_ }) -join ' | '
    }
    # open: every project in INDEX.md, and every project folder whose marker does not say it is finished, or that has
    # none (INDEX.md leaves dormant ones out)
    $dirs = @(& git -C $main ls-tree -d --name-only refs/remotes/origin/master projects/ 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $dirs) { throw 'cannot list projects/ on origin/master' }
    foreach ($name in $register.Names) { if ($name -notmatch '[/\s]') { [void]$register.Open.Add($name) } }
    foreach ($name in $dirs | ForEach-Object { ($_ -split '/')[1] }) { if (-not $register.Markers.ContainsKey($name) -or "$($register.Markers[$name]['Final status'])" -notmatch '^(?:Completed|Cancelled)$') { [void]$register.Open.Add($name) } }
    return $register
}

function Get-OpenProjectReason([hashtable]$wt) {
    # Why this project worktree must stay, or $null when its project is marked finished.
    $branch = $wt.Branch -replace '^refs/heads/', ''
    if ($register.Folders | Where-Object { Test-AtOrUnder $_ $wt.Path }) { return 'projects/INDEX.md lists this folder' }
    if ($branch -and $register.Branches.Contains($branch)) { return "projects/INDEX.md lists its branch $branch" }
    $found = @(foreach ($name in $register.Markers.Keys) {
            if ("$($register.Markers[$name]['Worktree'])" -match '^`?([A-Za-z]:[\\/][^\s`]+)`?\s*(.*)$' -and (ConvertTo-NormalPath $Matches[1]) -ieq $wt.Path) {
                @{ Name = $name; Remark = $Matches[2]; Marker = $register.Markers[$name] }
            }
        })
    if (-not $found) { return 'no archived project names this folder' }
    if ($found.Count -gt 1) { return "more than one archived project names this folder ($(($found.Name | Sort-Object) -join ', '))" }
    $name = $found[0].Name
    if ($register.Names.Contains($name)) { return "$name is archived but projects/INDEX.md still lists it" }
    if ("$($found[0].Marker['Final status'])" -notmatch '^(?:Completed|Cancelled)$') { return "$name/.archived does not say Completed or Cancelled" }
    # exactly the skill's sentence: real markers also say "kept open per operator request; not removed by this skill; ..."
    # (\S{1,3}: the dash, which the console may decode as up to three characters)
    if ($found[0].Remark -notmatch '^\(PRESERVED \S{1,3} not removed by (?:this skill|archive); clean up separately if desired\)$') { return "$name/.archived has its own instruction for the worktree: $($found[0].Remark)" }
    if (-not $branch -or "$($found[0].Marker['Remote branch'])" -notmatch "^``?$([regex]::Escape($branch))``?(?:\s|$)") { return "$name is archived, but this folder is on another branch than its .archived names" }
    # used again after the close-out (a follow-up project in the same folder): three days cover the close-out itself
    if ("$($found[0].Marker['Archived'])" -notmatch '^(\d{4}-\d{2}-\d{2})(?:\s[^|]*)?$') { return "$name/.archived gives no single archive date" }
    $archived = [DateTimeOffset]::ParseExact($Matches[1], 'yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture, 'AssumeUniversal')
    if ((Get-ReflogTime $wt.Path) -gt $archived.AddDays(4).ToUnixTimeSeconds()) { return "$name was archived on $($Matches[1]), but this folder was used after that" }
    return $null
}

# --- times of use -----------------------------------------------------------------------------------------------------
function Get-IdleDays([long]$unixTime) { ([DateTimeOffset]::UtcNow - [DateTimeOffset]::FromUnixTimeSeconds($unixTime)).TotalDays }

function Get-ReflogTime([string]$worktree) {
    # Unix time of the newest reflog ENTRY, read from the file's last line (no git process). Not the reflog's file time,
    # which `git gc` rewrites. Without an entry: when the worktree was added or last switched. 0 when nothing is known.
    $pointer = Join-Path $worktree '.git'
    if (-not [IO.File]::Exists($pointer) -or [IO.File]::ReadAllText($pointer) -notmatch '^gitdir:\s*(.+?)\s*$') { return 0 }
    $admin = [IO.Path]::GetFullPath($Matches[1], $worktree)
    $log = Join-Path $admin 'logs/HEAD'
    $last = if ([IO.File]::Exists($log)) { [IO.File]::ReadLines($log) | Select-Object -Last 1 }
    if ("$last" -match '> (\d+) [+-]\d{4}(?:\t|$)') { return [long]$Matches[1] }
    $newest = [long]0
    foreach ($file in 'HEAD', 'commondir') {
        $path = Join-Path $admin $file
        if ([IO.File]::Exists($path)) { $newest = [Math]::Max($newest, [DateTimeOffset]::new([IO.File]::GetLastWriteTimeUtc($path)).ToUnixTimeSeconds()) }
    }
    return $newest
}

# --- owners of temporary folders ---------------------------------------------------------------------------------------
function ConvertTo-Word([string]$text) {
    # Lower case, words joined by "-". A dot counts only between digits (r4.5). Names that are compared both go through
    # here: cleaning them up in two ways makes a project go unrecognised.
    return ($text.ToLowerInvariant() -replace '\.(?!\d)|(?<!\d)\.|[^a-z0-9.]+', '-' -replace '-+', '-').Trim('-')
}

function Get-NamedProject([string[]]$names) {
    # The project not marked finished that a branch, folder or session title is named after, or $null. A name fits when it
    # holds the project's name without "spaarke" and the release number (feat/ebilling-menu), one of its words with its
    # release (ip-r1/x, fix/messaging-r4-y), or its initials when there are three or more (uac: unified-access-control),
    # or when it starts with "<words of the project>/" (ontology/x).
    $kinds = 'fix', 'feat', 'feature', 'docs', 'chore', 'test', 'tests', 'ci', 'build', 'refactor', 'perf', 'style', 'spike', 'task', 'claude', 'release', 'deploy', 'revert', 'work'
    foreach ($name in $names) {
        if (-not $name) { continue }
        $text = "-$(ConvertTo-Word $name)-"
        $prefix = @(if ($name -match '^([^/]+)/') { (ConvertTo-Word $Matches[1]) -split '-' | Where-Object { $_ } })
        if ($prefix.Count -eq 1 -and $prefix[0] -in $kinds) { $prefix = @() }
        foreach ($project in $register.Open) {
            $full = ConvertTo-Word $project
            $core = $full -replace '^spaarke(?:ai)?-' -replace '-r\d+(?:\.\d+)?$'
            if (-not $core) { continue }
            if ($text.Contains("-$core-")) { return $project }
            $words = @($core -split '-')
            if ($prefix.Count -and -not ($prefix | Where-Object { $_ -notin ($full -split '-') -and $_ -notmatch '^(?:r\d|spaarke)' })) { return $project }
            if ($full -match '-(r\d+(?:\.\d+)?)$') {
                $release = $Matches[1]
                if ($words | Where-Object { $text.Contains("-$_-$release-") }) { return $project }
            }
            if ($words.Count -ge 3 -and $text.Contains("-$(-join ($words | ForEach-Object { $_[0] }))-")) { return $project }
        }
    }
    return $null
}

function Get-OpenProjectOf($session) {
    # The open project an archived session worked on, as far as its record shows: folder, branch or title.
    foreach ($folder in $openFolders) { if ($session.Folders | Where-Object { Test-AtOrUnder $_ $folder }) { return $folder } }
    $listed = $session.Branches | Where-Object { $register.Branches.Contains($_) } | Select-Object -First 1
    return ($listed ? $listed : (Get-NamedProject (@($session.Branches) + $session.Title)))
}

function Get-OpenReason($session) {
    # Why the folders of an archived session may still be wanted, or $null: it, or a session that started it, directly or
    # further up, is not archived, is unknown, or worked on an open project.
    $seen = @{}
    $queue = [Collections.Generic.Queue[string]]::new()
    $queue.Enqueue($session.Id)
    while ($queue.Count) {
        $id = $queue.Dequeue()
        if ($seen[$id]) { continue }
        $seen[$id] = $true
        $own = $id -eq $session.Id
        if (-not $sessions.ContainsKey($id)) { return "belongs to archived session $($session.Id), but cannot tell whether the session that started it is still open ($id)" }
        if (-not $sessions[$id].Archived) { return "belongs to archived session $($session.Id), but the session that started it is still open ($id)" }
        $project = Get-OpenProjectOf $sessions[$id]
        if ($project) { return "belongs to an open project: its archived session $($session.Id)$($own ? '' : ", or the session that started it ($id),") also worked on $project" }
        foreach ($next in $sessions[$id].Starters) { $queue.Enqueue($next) }
    }
    return $null
}

function Get-OwnerReason([string]$path, [string]$branch, [string]$created, [string[]]$kinds) {
    # Why a folder that is no project worktree must stay, or $null when it belonged to archived sessions only. $created:
    # the Claude Code session that added it, when known. Sets $script:OwnerLast to their last activity (Unix time).
    $script:OwnerLast = [long]0
    $project = Get-NamedProject $branch, (Split-Path -Leaf $path)
    if ($project) { return "belongs to an open project: named after $project, which is not marked finished" }
    $owners = @{}
    if ($created) {
        $by = $sessionByCli[$created]
        if (-not $by) { return "cannot tell who it belongs to: no record of the session that added it ($created)" }
        if (-not $by.Archived) { return "belongs to an open session: $($by.Id) added it" }
        $owners[$by.Id] = $by
    }
    foreach ($f in $archivedFolders) { if ($f.Kind -in $kinds -and (Test-AtOrUnder $f.Path $path)) { $owners[$f.Session.Id] = $f.Session } }
    if (-not $owners.Count) { return 'cannot tell who it belongs to: no archived session or finished project names it' }
    foreach ($owner in $owners.Values) {
        $open = Get-OpenReason $owner
        if ($open) { return $open }
        $script:OwnerLast = [Math]::Max($script:OwnerLast, $owner.Last)
    }
    return $null
}

function Get-CreatorSession([string]$worktree) {
    # The Claude Code session that ran `git worktree add`, from the note scripts/quality/session-worktrees.py leaves in
    # the worktree's git folder. '' without one; '?' (nobody's id, so the worktree is kept) when it cannot be read.
    $pointer = Join-Path $worktree '.git'
    if (-not [IO.File]::Exists($pointer) -or [IO.File]::ReadAllText($pointer) -notmatch '^gitdir:\s*(.+?)\s*$') { return '' }
    $note = Join-Path ([IO.Path]::GetFullPath($Matches[1], $worktree)) 'spaarke-session.json'
    if (-not [IO.File]::Exists($note)) { return '' }
    try { $id = "$(([IO.File]::ReadAllText($note) | ConvertFrom-Json -AsHashtable)['session'])" } catch { $id = '' }
    return ($id ? $id : '?')
}

function Get-TranscriptReason([string]$path) {
    # A session of any kind, terminal ones included, that was started in $path lately.
    $longest = [Math]::Max($MinIdleDays, $ProjectMinIdleDays)
    $name = $path -replace '[^A-Za-z0-9]', '-'
    $ran = $transcripts.Keys | Where-Object { $_ -ieq $name -or $_ -like "$name-*" } | ForEach-Object { $transcripts[$_] } | Sort-Object | Select-Object -Last 1
    if ($ran -and (Get-IdleDays $ran) -lt $longest) { return "a Claude session ran in it {0:N0} day(s) ago (< {1})" -f [Math]::Floor((Get-IdleDays $ran)), $longest }
    return $null
}

# Each line is printed as it happens, so a run that is cut off has still said what it removed.
$verb = if ($WhatIfPreference) { 'would remove' } else { 'removed' }
$count = @{ Worktrees = 0; Scratch = 0; Kept = 0; Failed = 0 }
function Write-Kept([string]$text) { $count.Kept++; "  kept: $text" }
function Write-Failed([string]$text) { $count.Failed++; "  FAILED: $text" }
function Write-Problem([string]$kind, [string]$path, [string]$message) {
    # Other sessions remove folders while a run is in progress: a folder that is no longer there is not a failure.
    if (Test-Path -LiteralPath $path) { Write-Failed "$kind $path : $message" } else { Write-Kept "$kind $path : already gone" }
}
$bytes = @{ Worktrees = [long]0; Scratch = [long]0 }

# --- worktrees -------------------------------------------------------------------------------------------------------
$porcelain = & git -C $RepoRoot worktree list --porcelain 2>$null
if ($LASTEXITCODE -ne 0) { Write-Output "git worktree list failed in $RepoRoot - nothing touched."; exit 2 }
$worktrees = [Collections.Generic.List[hashtable]]::new()
foreach ($line in $porcelain) {
    if ($line -like 'worktree *') { $worktrees.Add(@{ Path = ConvertTo-NormalPath $line.Substring(9); Head = $null; Locked = $false; Branch = ''; Prunable = $false }) }
    elseif ($line -like 'branch *') { $worktrees[-1].Branch = $line.Substring(7) }
    elseif ($line -like 'HEAD *') { $worktrees[-1].Head = $line.Substring(5) }
    elseif ($line -eq 'locked' -or $line -like 'locked *') { $worktrees[-1].Locked = $true }
    elseif ($line -eq 'prunable' -or $line -like 'prunable *') { $worktrees[-1].Prunable = $true }
}
$main = $worktrees[0].Path
$here = @((Get-Location).ProviderPath, $PSScriptRoot)
$safe = Join-Path $PSScriptRoot 'Remove-WorktreeSafe.ps1'
$pwsh = (Get-Process -Id $PID).Path

$problem = $null                     # set: something that could name a folder to keep is unreadable, so all are kept
$sessionHomes = @()
$sessionWorked = @()
$sessions = @{}                      # id -> archived, starters, branches, folders, title, last activity
$sessionByCli = @{}                  # the same entries by Claude Code's own session id
$archivedFolders = @()
$openFolders = @()                   # folders of open projects
$transcripts = @{}
$register = $null
$script:SessionsRead = [DateTime]::MinValue
function Update-Session {
    # Reads the session records again when they are older than 30 s: a session can be reopened during a run. When they
    # cannot be read, $problem keeps everything from then on.
    if ($script:problem -or ([DateTime]::UtcNow - $script:SessionsRead).TotalSeconds -le 30) { return }
    try {
        if ($SessionRoot) {
            $script:sessions = @{}
            $script:sessionByCli = @{}
            $folders = @(Get-SessionFolder $SessionRoot)
            $script:archivedFolders = @($folders | Where-Object { $_.Session.Archived })
            $folders = @($folders | Where-Object { -not $_.Session.Archived })
            $script:sessionHomes = @($folders | Where-Object { $_.Kind -eq 'home' } | ForEach-Object { $_.Path } | Select-Object -Unique)
            $script:sessionWorked = @($folders | Where-Object { $_.Kind -ne 'home' } | ForEach-Object { $_.Path } | Select-Object -Unique)
        }
        if ($TranscriptRoot) { $script:transcripts = Get-TranscriptFolder $TranscriptRoot }
        $script:SessionsRead = [DateTime]::UtcNow
    }
    catch { $script:problem = "cannot tell which folders a Claude session uses: $($_.Exception.Message)" }
}
Update-Session
try {
    if (-not $WhatIfPreference) {
        & git -C $main fetch -q origin master 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'cannot fetch origin/master, so a new project could be missing' }
    }
    $register = Get-ProjectRegister $main
    # a session is at home in the main checkout, and in folders above it, without working on the project listed there
    $openFolders = @(@($register.Folders | Where-Object { -not (Test-AtOrUnder $main $_) }) +
        @($worktrees | Where-Object { (Split-Path -Leaf $_.Path) -like 'spaarke-wt-*' -and (Get-OpenProjectReason $_) } | ForEach-Object { $_.Path }) | Select-Object -Unique)
}
catch { if (-not $problem) { $problem = "cannot tell which projects are open: $($_.Exception.Message)" } }

# Every commit of any worktree that origin/master lacks, from one git call instead of one per worktree. $null when git
# cannot answer (a HEAD whose commit is missing): each worktree is then asked separately.
$notOnMaster = $null
$heads = @($worktrees | ForEach-Object { $_.Head } | Where-Object { $_ -and $_ -notmatch '^0+$' } | Select-Object -Unique)
$lines = @($heads + '^refs/remotes/origin/master' | & git -C $main rev-list --stdin 2>$null)
if ($LASTEXITCODE -eq 0) { $notOnMaster = [Collections.Generic.HashSet[string]]::new([string[]]$lines) }

function Test-OnMaster([string]$head) {
    if ($null -ne $notOnMaster -and $head -in $heads) { return -not $notOnMaster.Contains($head) }
    & git -C $main merge-base --is-ancestor $head refs/remotes/origin/master 2>$null
    return $LASTEXITCODE -eq 0
}

# What a look at a worktree found. One copy, run by the parallel look below and again right before a removal.
$pullRequestLook = {
    param($main, $head)
    # $null when a merged pull request contains $head; otherwise why it does not count as merged
    if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { return 'not on origin/master (gh is not available to check pull requests)' }
    Push-Location -LiteralPath $main
    try { $json = & gh api "repos/{owner}/{repo}/commits/$head/pulls" 2>$null | Out-String; $code = $LASTEXITCODE }
    finally { Pop-Location }
    if ($code -ne 0) { return 'not on origin/master; GitHub knows no pull request for it (unpushed, or GitHub unreachable)' }
    if (@($json | ConvertFrom-Json) | Where-Object { $_.merged_at }) { return $null }
    return 'not on origin/master and in no merged pull request'
}
$statusLook = {
    param($path)
    $status = @(& git -C $path status --porcelain --untracked-files=normal 2>&1)
    if ($LASTEXITCODE -ne 0) { return 'git status failed' }
    if ($status | Where-Object { $_ -is [Management.Automation.ErrorRecord] }) { return 'git status warned' }
    if ($status) { return "uncommitted changes ($($status.Count))" }
    return $null
}

function Get-QuickKeepReason([hashtable]$wt) {
    # The checks that need at most one git call.
    if ($wt.Prunable -or -not (Test-Path -LiteralPath $wt.Path)) { return 'folder is missing (see git worktree prune)' }
    if ($wt.Locked) { return 'locked' }
    if ($here | Where-Object { Test-AtOrUnder $_ $wt.Path }) { return 'this script is running from it' }
    if ($worktrees | Where-Object { $_.Path -ine $wt.Path -and (Test-AtOrUnder $_.Path $wt.Path) }) { return 'another worktree is inside it' }
    if ((Get-Item -LiteralPath $wt.Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return 'the folder is a link' }

    if ($problem) { return $problem }
    if ($sessionHomes | Where-Object { Test-AtOrUnder $_ $wt.Path }) { return 'home folder of a Claude session that is not archived' }
    if ($sessionWorked | Where-Object { Test-AtOrUnder $_ $wt.Path }) { return 'a Claude session that is not archived has worked in it' }

    $project = (Split-Path -Leaf $wt.Path) -like 'spaarke-wt-*' -or $wt.Branch -like 'refs/heads/work/*' -or
        ($wt.Branch -and $register.Branches.Contains(($wt.Branch -replace '^refs/heads/', ''))) -or
        ($register.Folders | Where-Object { Test-AtOrUnder $_ $wt.Path })
    if ($project) {
        $open = Get-OpenProjectReason $wt
        if ($open) { return "project worktree, not marked finished: $open" }
    }
    else {
        $owner = Get-OwnerReason $wt.Path ($wt.Branch -replace '^refs/heads/', '') (Get-CreatorSession $wt.Path) 'home', 'wrote'
        if ($owner) { return $owner }
        if ((Get-ReflogTime $wt.Path) -gt $script:OwnerLast + 86400) { return 'cannot tell who it belongs to: used after the last activity of its archived session' }
    }
    $ran = Get-TranscriptReason $wt.Path
    if ($ran) { return $ran }

    $minimum = if ($project) { [Math]::Max($MinIdleDays, $ProjectMinIdleDays) } else { $MinIdleDays }
    $newest = Get-ReflogTime $wt.Path
    $idle = Get-IdleDays $newest
    if ($idle -ge $minimum) {                                # a recent reflog entry settles it without starting git
        $ct = & git -C $wt.Path log -1 --format=%ct 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $ct) { return 'cannot read its last commit' }
        $idle = Get-IdleDays ([Math]::Max($newest, [long]$ct))
    }
    if ($idle -lt $minimum) { return "active {0:N0} day(s) ago (< {1})" -f [Math]::Floor($idle), $minimum }

    return $null
}

function Get-WorktreeKeepReason([hashtable]$wt) {
    # Every check, made now: this decides a removal. Only "in a merged pull request" is remembered; it cannot change back.
    $quick = Get-QuickKeepReason $wt
    if ($quick) { return $quick }
    if (-not $wt.Merged -and -not (Test-OnMaster $wt.Head)) {
        $reason = & $pullRequestLook $main $wt.Head
        if ($reason) { return $reason }
    }

    # detached: a commit made here and then left behind is held only by this worktree's own reflog
    & git -C $wt.Path symbolic-ref -q HEAD 2>$null | Out-Null
    if ($LASTEXITCODE -ne 0) {
        $seen = @(& git -C $wt.Path reflog --format=%H 2>$null | Select-Object -Unique)
        if ($LASTEXITCODE -ne 0) { return 'cannot read its reflog' }
        if ($seen) {
            $only = @(& git -C $wt.Path rev-list @seen --not --branches --remotes --tags $wt.Head 2>$null)
            if ($LASTEXITCODE -ne 0) { return 'cannot check its reflog commits' }
            if ($only) { return "detached, with $($only.Count) commit(s) that no branch or tag holds" }
        }
    }

    $reason = & $statusLook $wt.Path
    if ($reason) { return $reason }

    try { $local = @(Get-LocalIgnored $wt.Path $main | Select-Object -Unique) } catch { return "cannot inspect its ignored files: $($_.Exception.Message)" }
    if ($local) {
        $shown = ($local | Select-Object -First 5) -join ', '
        $more = if ($local.Count -gt 5) { " and $($local.Count - 5) more" } else { '' }
        return "local ignored files ($($local.Count)): $shown$more"
    }
    $user = Get-UsingProcess $wt.Path
    if ($user) { return "in use by $user" }
    return $null
}

$worktreeCandidates = [Collections.Generic.List[hashtable]]::new()
foreach ($wt in ($worktrees | Select-Object -Skip 1)) {
    try {
        $reason = Get-QuickKeepReason $wt
        if ($reason) { Write-Kept "worktree $($wt.Path) : $reason"; continue }
        $worktreeCandidates.Add(@{ Wt = $wt; OnMaster = Test-OnMaster $wt.Head })
    }
    catch { Write-Problem worktree $wt.Path $_.Exception.Message }
}

# The slow read-only looks, four at a time: a first `git status` in a worktree took up to 13 s, and GitHub about 1 s.
# They only ever KEEP a worktree. One that passes them still goes through every check again below.
$looks = @{}
$pullRequestText = "$pullRequestLook"
$statusText = "$statusLook"
$worktreeCandidates | ForEach-Object -ThrottleLimit 4 -Parallel {
    $c = $_
    try {
        $reason = if (-not $c.OnMaster) { & ([scriptblock]::Create($using:pullRequestText)) $using:main $c.Wt.Head }
        $merged = -not $reason
        if ($merged) { $reason = & ([scriptblock]::Create($using:statusText)) $c.Wt.Path }
        @{ Path = $c.Wt.Path; Merged = $merged; Reason = $reason }
    }
    catch { Write-Verbose "look failed for $($c.Wt.Path): $_" }           # no answer: the checks below decide alone
} | ForEach-Object { $looks[$_.Path] = $_ }

foreach ($wt in ($worktreeCandidates | ForEach-Object { $_.Wt })) {
    try {
        $look = $looks[$wt.Path]
        if ($look -and $look.Reason) { Write-Kept "worktree $($wt.Path) : $($look.Reason)"; continue }
        $wt.Merged = [bool]($look -and $look.Merged)
        Update-Session
        $reason = Get-WorktreeKeepReason $wt
        if ($reason) { Write-Kept "worktree $($wt.Path) : $reason"; continue }
        $a = @('-NoProfile', '-NonInteractive', '-File', $safe, '-Path', $wt.Path)
        if ($WhatIfPreference) { $a += '-WhatIf' }
        elseif (-not $PSCmdlet.ShouldProcess($wt.Path, 'Remove finished worktree')) { Write-Kept "worktree $($wt.Path) : declined"; continue }
        $out = & $pwsh @a 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { Write-Problem worktree $wt.Path ($out.Trim() -replace '\s+', ' '); continue }
        # its scan has already added up the files: a second walk took minutes in a worktree with node_modules
        $size = if ($out -match '(?m)^.* : (\d+) bytes scanned') { [long]$Matches[1] } else { [long]0 }
        "  $verb worktree: $($wt.Path) ($(Format-GB $size))"
        $count.Worktrees++
        $bytes.Worktrees += $size
    }
    catch { Write-Problem worktree $wt.Path $_.Exception.Message }
}

# --- scratch folders -------------------------------------------------------------------------------------------------
$candidates = [Collections.Generic.List[IO.DirectoryInfo]]::new()
$scratchFull = if ($ScratchRoot) { ConvertTo-NormalPath $ScratchRoot }
if ($ScratchRoot -and (Test-Path -LiteralPath $scratchFull)) {
    foreach ($d in [IO.DirectoryInfo]::new($scratchFull).EnumerateDirectories()) { $candidates.Add($d) }
}
if ($DriveRoot -and (Test-Path -LiteralPath $DriveRoot)) {
    foreach ($d in [IO.DirectoryInfo]::new((ConvertTo-NormalPath $DriveRoot)).EnumerateDirectories()) {
        if ($d.Name -match $RootScratchName -and $d.Name -notmatch $ToolName -and $d.FullName -ine $scratchFull) { $candidates.Add($d) }
    }
}
$registered = @($worktrees | ForEach-Object { $_.Path })
$cutoff = [DateTime]::UtcNow.AddDays(-$ScratchMinIdleDays)
$onPath = @(($env:PATH, [Environment]::GetEnvironmentVariable('Path', 'User'), [Environment]::GetEnvironmentVariable('Path', 'Machine')) -split ';' |
    Where-Object { $_ -and [IO.Path]::IsPathRooted($_) } | ForEach-Object { ConvertTo-NormalPath $_ })

foreach ($d in $candidates) {
    $path = $d.FullName
    try {
        if ($d.Attributes -band [IO.FileAttributes]::ReparsePoint) { Write-Kept "scratch $path : is a link"; continue }
        if ($d.Name -match $BackupName) { Write-Kept "scratch $path : named like a backup or rollback"; continue }
        # access denied while only looking is an answer ("cannot read"), not a failed delete
        try { $inner = $d.EnumerateDirectories() | Where-Object { $_.Name -match $BackupName } | Select-Object -First 1 }
        catch { if ($_.Exception.GetBaseException() -isnot [UnauthorizedAccessException]) { throw }; Write-Kept "scratch $path : cannot read it (access denied)"; continue }
        if ($inner) { Write-Kept "scratch $path : holds a backup or rollback folder ($($inner.Name))"; continue }
        if ($onPath | Where-Object { Test-AtOrUnder $_ $path }) { Write-Kept "scratch $path : is on PATH"; continue }
        if ($registered | Where-Object { Test-AtOrUnder $_ $path }) { Write-Kept "scratch $path : holds a registered git worktree"; continue }
        if ($here | Where-Object { Test-AtOrUnder $_ $path }) { Write-Kept "scratch $path : this script is running from it"; continue }
        Update-Session
        $keep = if ($problem) { $problem }
        elseif (@($sessionHomes) + $sessionWorked | Where-Object { Test-AtOrUnder $_ $path }) { 'a Claude session that is not archived has worked in it' }
        else { Get-OwnerReason $path '' '' 'home', 'wrote', 'worked' }
        if (-not $keep) { $keep = Get-TranscriptReason $path }
        if ($keep) { Write-Kept "scratch $path : $keep"; continue }
        $ownerEnd = [DateTimeOffset]::FromUnixTimeSeconds($script:OwnerLast + 86400).UtcDateTime
        $tree = Get-Tree $path -IdleBefore ($ownerEnd -lt $cutoff ? $ownerEnd : $cutoff) -RefuseGit
        if ($tree.Keep -eq 'recent') { Write-Kept "scratch $path : written in the last $ScratchMinIdleDays day(s), or after the last activity of its archived session"; continue }
        if ($tree.Keep) { Write-Kept "scratch $path : $($tree.Keep)"; continue }
        $user = Get-UsingProcess $path
        if ($user) { Write-Kept "scratch $path : in use by $user"; continue }
        if (-not $WhatIfPreference) {
            if (-not $PSCmdlet.ShouldProcess($path, 'Delete idle scratch folder')) { Write-Kept "scratch $path : declined"; continue }
            Remove-Tree $path $tree
        }
        "  $verb scratch: $path ($(Format-GB $tree.Bytes))"
        $count.Scratch++
        $bytes.Scratch += $tree.Bytes
    }
    catch { Write-Problem scratch $path $_.Exception.Message }
}

# --- report ----------------------------------------------------------------------------------------------------------
$freed = if ($WhatIfPreference) { 'would free' } else { 'freed' }
Write-Output ("Worktrees: {0} {1} of {2}. Scratch folders: {3} {4} of {5}. Kept {6}, failed {7}." -f
    $verb, $count.Worktrees, ($worktrees.Count - 1), $verb, $count.Scratch, $candidates.Count, $count.Kept, $count.Failed)
Write-Output ("Disk: {0} {1} (worktrees {2}, scratch {3})." -f
    $freed, (Format-GB ($bytes.Worktrees + $bytes.Scratch)), (Format-GB $bytes.Worktrees), (Format-GB $bytes.Scratch))
if ($problem) { Write-Output "WORKTREES SKIPPED: $problem" }
elseif ($SessionRoot) { Write-Output "Claude session folders protected: $($sessionHomes.Count) home, $($sessionWorked.Count) worked in. Archived sessions: $(@($sessions.Values | Where-Object { $_.Archived }).Count)." }
if ($count.Failed -or $problem) { exit 1 }
exit 0
