# tests/scripts/Clean-DevMachine.Tests.ps1
# ---------------------------------------------------------------------------
# Must-remove / must-keep controls for scripts/worktree/Clean-DevMachine.ps1 (2026-12-10: C: down to 22 GB; finished
# worktrees and publish-size scratch folders removed by hand).
#
# Technique: a real temp git repo with a bare origin and one worktree per rule, plus a fake "C:\tmp" and a fake "C:\".
# EVERY call passes -RepoRoot, -ScratchRoot, -DriveRoot, -SessionRoot and -TranscriptRoot into the fixture: the defaults are the real machine.
# `gh` is a stand-in gh.ps1 first on PATH. Pester 5 (5.7.1 in CI).
# Run: Invoke-Pester tests/scripts/Clean-DevMachine.Tests.ps1
# ---------------------------------------------------------------------------

BeforeAll {
    $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Script = Join-Path $repoRoot 'scripts/worktree/Clean-DevMachine.ps1'
    $script:Pwsh = (Get-Process -Id $PID).Path

    function Invoke-Git { param([string]$Dir, [string[]]$GitArgs)
        $out = & git -C $Dir -c user.name=t -c user.email=t@example.com @GitArgs 2>&1
        if ($LASTEXITCODE -ne 0) { throw "git $GitArgs failed: $out" }
        return $out
    }

    function Add-File([string]$Path, [string]$Value = 'x') {
        New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
        Set-Content -LiteralPath $Path -Value $Value
    }

    function New-Worktree { param($f, [string]$Name, [switch]$OwnCommit, [switch]$Aged, [string]$Under, [switch]$NoOwner)
        $p = Join-Path ($Under ? $Under : $f.Wts) $Name
        try {
            if ($Aged) { $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE = '2020-01-01T00:00:00Z' }
            Invoke-Git $f.Main @('worktree', 'add', '-q', '-b', "task/$Name", $p) | Out-Null
            if ($OwnCommit) {
                Add-File (Join-Path $p "$Name.txt")
                Invoke-Git $p @('add', '-A') | Out-Null
                Invoke-Git $p @('commit', '-q', '-m', "work $Name") | Out-Null
            }
        }
        finally { Remove-Item Env:GIT_COMMITTER_DATE, Env:GIT_AUTHOR_DATE -ErrorAction SilentlyContinue }
        if (-not $NoOwner) { Add-Owner $f $p }
        return $p
    }

    function Add-Owner { param($f, [string[]]$Path, [hashtable]$Change = @{}, [int]$DaysAgo = 0)
        # an archived session that had these folders: without one, no temporary folder may be removed
        $id = 'owner-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
        $record = @{ sessionId = "local_$id"; cwd = $Path[0]; isArchived = $true; shellFolders = $Path
            lastActivityAt = [DateTimeOffset]::UtcNow.AddDays(-$DaysAgo).ToUnixTimeMilliseconds() }
        foreach ($k in $Change.Keys) { $record[$k] = $Change[$k] }
        Add-Session $f $id $record
    }

    function Start-Sleeper([string]$Cwd, [string]$Mention) {
        $command = "Start-Sleep -Seconds 600 # $Mention"
        $p = Start-Process -FilePath $script:Pwsh -ArgumentList '-NoProfile', '-NonInteractive', '-Command', "`"$command`"" `
            -WorkingDirectory $Cwd -PassThru -WindowStyle Hidden
        return $p
    }

    function Add-Session { param($f, [string]$Name, [hashtable]$Record)
        Add-File "$($f.Sessions)\account\org\local_$Name.json" ($Record | ConvertTo-Json)
    }

    function Publish-File { param($f, [string]$Relative, [string[]]$Value)
        # commits a file to master and pushes it, so origin/master has it
        Add-File (Join-Path $f.Main $Relative) ($Value -join "`n")
        Invoke-Git $f.Main @('add', '-A') | Out-Null
        Invoke-Git $f.Main @('commit', '-q', '-m', "publish $Relative") | Out-Null
        Invoke-Git $f.Main @('push', '-q', 'origin', 'master') | Out-Null
    }

    function New-Project { param($f, [string]$Name, [string]$Folder = "spaarke-wt-$Name", [string]$Branch = "work/$Name")
        $p = Join-Path $f.Wts $Folder
        Invoke-Git $f.Main @('worktree', 'add', '-q', '-b', $Branch, $p) | Out-Null
        return $p
    }

    function Get-Marker { param([string]$Path, [string]$Branch, [string]$Status = 'Completed',
            [string]$Remark = '(PRESERVED - not removed by this skill; clean up separately if desired)',
            [string]$Date = [DateTime]::UtcNow.ToString('yyyy-MM-dd'))
        @("Archived: $Date", "Final status: $Status", "Worktree: $($Path -replace '\\', '/') $Remark".TrimEnd(), "Remote branch: $Branch (still on origin)")
    }

    function New-Fixture {
        $temp = $env:RUNNER_TEMP ? $env:RUNNER_TEMP : [IO.Path]::GetTempPath()
        $root = Join-Path $temp ('cdm-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
        $f = @{ Root = $root; Main = "$root\main"; Wts = "$root\wts"; Tmp = "$root\tmp"; Drive = "$root\drive"
                Sessions = "$root\sessions"; Victim = "$root\victim"; FakeGh = "$root\fakegh"; Sleepers = @() }
        New-Item -ItemType Directory -Path $f.Main, $f.Wts, $f.Tmp, $f.Drive, $f.Victim, $f.FakeGh, $f.Sessions | Out-Null
        Add-Session $f 'main' @{ cwd = $f.Main; originCwd = $f.Main; isArchived = $false; shellFolders = @($f.Main) }
        Set-Content -LiteralPath "$($f.Victim)\precious.txt" -Value 'keep me'
        Invoke-Git $f.Main @('init', '-q', '-b', 'master') | Out-Null
        Set-Content -LiteralPath "$($f.Main)\.gitignore" -Value @(
            'node_modules/', 'bin/', 'dist/', 'deploy/', '*.log', '.env', '.vscode/', 'shots/', '.claude/settings.local.json')
        Add-File "$($f.Main)\projects\INDEX.md" "| Project | Branch | Worktree Path |`n|---|---|---|`n| ``open-r1`` | ``work/open-r1`` | ``C:/none/spaarke-wt-open-r1`` |"
        Add-File "$($f.Main)\projects\open-r1\README.md"
        New-Item -ItemType Directory -Path "$root\transcripts" | Out-Null
        Invoke-Git $f.Main @('add', '-A') | Out-Null
        Invoke-Git $f.Main @('commit', '-q', '-m', 'init') | Out-Null
        Invoke-Git $f.Root @('init', '-q', '--bare', "$root\origin.git") | Out-Null
        Invoke-Git $f.Main @('remote', 'add', 'origin', "$root\origin.git") | Out-Null
        Invoke-Git $f.Main @('push', '-q', 'origin', 'master') | Out-Null
        Add-File "$($f.Main)\.claude\settings.local.json" '{"a":1}'
        # the stand-in answers `gh api repos/{owner}/{repo}/commits/<sha>/pulls`
        Set-Content -LiteralPath "$($f.FakeGh)\gh.ps1" -Value @'
$sha = ($args[1] -split '/')[-2]
if ($env:FAKE_GH_MERGED -eq $sha) { '[{"merged_at":"2026-01-01T00:00:00Z"}]'; exit 0 }
if ($env:FAKE_GH_OPEN -eq $sha) { '[{"merged_at":null}]'; exit 0 }
exit 1
'@
        return $f
    }

    function Invoke-Clean { param($f, [int]$MinIdleDays = 0, [int]$ScratchMinIdleDays = 0, [switch]$WhatIf, [string[]]$More = @())
        $a = @('-NoProfile', '-NonInteractive', '-File', $script:Script, '-RepoRoot', $f.Main, '-ScratchRoot', $f.Tmp,
               '-DriveRoot', $f.Drive, '-MinIdleDays', "$MinIdleDays", '-ScratchMinIdleDays', "$ScratchMinIdleDays")
        if ('-ProjectMinIdleDays' -notin $More) { $a += '-ProjectMinIdleDays', "$MinIdleDays" }
        if ('-SessionRoot' -notin $More) { $a += '-SessionRoot', $f.Sessions }
        if ('-TranscriptRoot' -notin $More) { $a += '-TranscriptRoot', "$($f.Root)\transcripts" }
        $a += $More
        if ($WhatIf) { $a += '-WhatIf' }
        $path = $env:PATH
        try {
            $env:PATH = "$($f.FakeGh);$path"
            $out = & $script:Pwsh @a 2>&1 | Out-String -Width 4096
            return @{ Code = $LASTEXITCODE; Out = $out }
        }
        finally { $env:PATH = $path }
    }

    function Test-Reported($r, [string]$Path, [string]$Reason) {
        $r.Out | Should -Match ('kept: \w+ ' + [regex]::Escape($Path) + ' : ' + $Reason)
        Test-Path -LiteralPath $Path | Should -BeTrue
    }

    function Remove-Fixture($f) {
        foreach ($s in $f.Sleepers) { if (-not $s.HasExited) { $s.Kill(); $s.WaitForExit() } }
        $env:FAKE_GH_MERGED = $env:FAKE_GH_OPEN = $null
        # unlink every junction before the recursive cleanup
        Get-ChildItem -LiteralPath $f.Root -Recurse -Force -Attributes ReparsePoint -ErrorAction SilentlyContinue |
            ForEach-Object { [IO.Directory]::Delete($_.FullName, $false) }
        Remove-Item -LiteralPath $f.Root -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Describe 'Clean-DevMachine.ps1 worktrees' {
    BeforeAll {
        $f = $script:F = New-Fixture

        # must remove: on origin/master, holding only build output
        $script:Done = New-Worktree $f 'done'
        New-Item -ItemType Junction -Path "$($script:Done)\node_modules" -Target $f.Victim | Out-Null
        Add-File "$($script:Done)\src\bin\x.dll"
        Add-File "$($script:Done)\dist\logo.png"
        Add-File "$($script:Done)\deploy\api-publish\x.dll"
        Add-File "$($script:Done)\deploy\api-publish.zip"
        Add-File "$($script:Done)\build.log"
        Add-File "$($script:Done)\.claude\settings.local.json" '{"a":1}'
        # must remove: not on master, but in a merged pull request
        $script:Squashed = New-Worktree $f 'squashed' -OwnCommit
        $env:FAKE_GH_MERGED = (Invoke-Git $script:Squashed @('rev-parse', 'HEAD')) | Select-Object -Last 1

        $script:Unpushed = New-Worktree $f 'unpushed' -OwnCommit
        $script:OpenPr = New-Worktree $f 'openpr' -OwnCommit
        $env:FAKE_GH_OPEN = (Invoke-Git $script:OpenPr @('rev-parse', 'HEAD')) | Select-Object -Last 1
        $script:Locked = New-Worktree $f 'locked'
        Invoke-Git $f.Main @('worktree', 'lock', $script:Locked) | Out-Null
        $script:Dirty = New-Worktree $f 'dirty'
        Add-File "$($script:Dirty)\wip.txt"
        $script:Local = @{}
        foreach ($case in @(
                @{ Name = 'env'; File = '.env' }
                @{ Name = 'envindist'; File = 'dist\.env.production' }
                @{ Name = 'media'; File = 'shots\screen.png' }
                @{ Name = 'vscode'; File = '.vscode\settings.json' }
                @{ Name = 'rollbackdir'; File = 'deploy\rollback\api.zip' }
                @{ Name = 'otherlocal'; File = 'deploy\notes.txt' }
                @{ Name = 'settings'; File = '.claude\settings.local.json' })) {
            $p = New-Worktree $f $case.Name
            Add-File (Join-Path $p $case.File) '{"changed":true}'
            $script:Local[$case.Name] = $p
        }
        $p = New-Worktree $f 'rollbackzip'
        Add-File "$p\deploy\api-publish-rollback.zip"
        $script:Local['rollbackzip'] = $p
        # detached, with a commit left behind that only this worktree's reflog holds
        $script:Stranded = New-Worktree $f 'stranded'
        Invoke-Git $script:Stranded @('checkout', '-q', '--detach') | Out-Null
        Invoke-Git $script:Stranded @('commit', '-q', '--allow-empty', '-m', 'left behind') | Out-Null
        Invoke-Git $script:Stranded @('checkout', '-q', '--detach', 'origin/master') | Out-Null
        # must remove: detached on master, nothing left behind
        $script:Detached = New-Worktree $f 'detached'
        Invoke-Git $script:Detached @('checkout', '-q', '--detach') | Out-Null
        # another worktree inside it
        $script:Parent = New-Worktree $f 'parent'
        New-Worktree $f 'child' -OwnCommit -Under "$($script:Parent)\dist" | Out-Null
        $script:Busy = New-Worktree $f 'busy'
        Add-File "$($script:Busy)\bin\tool.txt"
        $f.Sleepers += Start-Sleeper -Cwd "$($script:Busy)\bin" -Mention 'cwd inside'

        $script:Preview = Invoke-Clean $f -WhatIf
        $script:DoneAfterPreview = Test-Path -LiteralPath "$($script:Done)\deploy\api-publish.zip"
        $script:LinkAfterPreview = (Get-Item -LiteralPath "$($script:Done)\node_modules" -Force).LinkType
        $script:R = Invoke-Clean $f
    }
    AfterAll { Remove-Fixture $script:F }

    It '-WhatIf names the finished worktrees and changes nothing' {
        $script:Preview.Code | Should -Be 0 -Because $script:Preview.Out
        $script:Preview.Out | Should -Match ('would remove worktree: ' + [regex]::Escape($script:Done))
        $script:Preview.Out | Should -Match ('would remove worktree: ' + [regex]::Escape($script:Squashed))
        $script:Preview.Out | Should -Match 'would free '
        $script:DoneAfterPreview | Should -BeTrue
        $script:LinkAfterPreview | Should -Be 'Junction'
    }

    It 'removes a worktree that is on origin/master and holds only build output' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Done | Should -BeFalse -Because $script:R.Out
    }

    It 'removes a worktree whose commit is in a merged pull request, and keeps its branch' {
        Test-Path -LiteralPath $script:Squashed | Should -BeFalse -Because $script:R.Out
        { Invoke-Git $script:F.Main @('rev-parse', '--verify', 'refs/heads/task/squashed') } | Should -Not -Throw
    }

    It 'keeps a detached worktree holding a commit no branch has, and removes one that does not' {
        Test-Reported $script:R $script:Stranded 'detached, with 1 commit'
        Test-Path -LiteralPath $script:Detached | Should -BeFalse -Because $script:R.Out
    }

    It 'keeps a worktree with another worktree inside it' {
        Test-Reported $script:R $script:Parent 'another worktree is inside it'
    }

    It 'does not delete through the junction of a removed worktree' {
        Test-Path -LiteralPath "$($script:F.Victim)\precious.txt" | Should -BeTrue
    }

    It 'keeps unmerged work: unpushed commit, and open pull request' {
        Test-Reported $script:R $script:Unpushed 'not on origin/master; GitHub knows no pull request'
        Test-Reported $script:R $script:OpenPr 'not on origin/master and in no merged pull request'
    }

    It 'keeps a locked worktree and a dirty one' {
        Test-Reported $script:R $script:Locked 'locked'
        Test-Reported $script:R $script:Dirty 'uncommitted changes'
    }

    It 'keeps and lists the ignored local file: <name>' -ForEach @(
        @{ name = 'env'; listed = '\.env' }
        @{ name = 'envindist'; listed = 'dist/\.env\.production' }
        @{ name = 'media'; listed = 'shots/screen\.png' }
        @{ name = 'vscode'; listed = '\.vscode/settings\.json' }
        @{ name = 'rollbackdir'; listed = 'deploy/rollback/api\.zip' }
        @{ name = 'otherlocal'; listed = 'deploy/notes\.txt' }
        @{ name = 'settings'; listed = '\.claude/settings\.local\.json' }
        @{ name = 'rollbackzip'; listed = 'deploy/api-publish-rollback\.zip' }) {
        Test-Reported $script:R $script:Local[$name] "local ignored files \(1\): $listed"
    }

    It 'keeps a worktree a process is running in' {
        Test-Reported $script:R $script:Busy 'in use by pwsh'
    }

    It 'never removes the main checkout' {
        Test-Path -LiteralPath "$($script:F.Main)\.gitignore" | Should -BeTrue
    }
}

Describe 'Clean-DevMachine.ps1 worktree idle window' {
    BeforeAll {
        $script:F = New-Fixture
        $script:Old = New-Worktree $script:F 'old' -Aged
        # the base commit is new, so only the aged copy of an aged commit counts as idle
        $script:Fresh = New-Worktree $script:F 'fresh'
        Invoke-Git $script:Old @('commit', '--allow-empty', '-q', '-m', 'noop') | Out-Null
        try {
            $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE = '2020-01-02T00:00:00Z'
            Invoke-Git $script:Old @('commit', '--amend', '--allow-empty', '-q', '-m', 'old noop') | Out-Null
        }
        finally { Remove-Item Env:GIT_COMMITTER_DATE, Env:GIT_AUTHOR_DATE -ErrorAction SilentlyContinue }
        Invoke-Git $script:F.Main @('push', '-q', 'origin', 'task/old:master') | Out-Null
        $script:R = Invoke-Clean $script:F -MinIdleDays 14
    }
    AfterAll { Remove-Fixture $script:F }

    It 'removes a worktree idle past 14 days and keeps one used today' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Old | Should -BeFalse -Because $script:R.Out
        Test-Reported $script:R $script:Fresh 'active 0 day'
    }
}

Describe 'Clean-DevMachine.ps1 recent activity on an old commit' {
    BeforeAll {
        $script:F = New-Fixture
        try {
            $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE = '2020-01-02T00:00:00Z'
            Invoke-Git $script:F.Main @('commit', '--amend', '--allow-empty', '-q', '-m', 'old init') | Out-Null
        }
        finally { Remove-Item Env:GIT_COMMITTER_DATE, Env:GIT_AUTHOR_DATE -ErrorAction SilentlyContinue }
        Invoke-Git $script:F.Main @('push', '-q', '--force', 'origin', 'master') | Out-Null
        # created today on a 2020 commit: only the reflog entry says it is in use
        $script:Fresh = New-Worktree $script:F 'checkedout-today'
        $script:R = Invoke-Clean $script:F -MinIdleDays 14
    }
    AfterAll { Remove-Fixture $script:F }

    It 'keeps it' { Test-Reported $script:R $script:Fresh 'active 0 day' }

    It 'keeps it when it has no reflog, because it was added today' {
        Remove-Item -LiteralPath "$($script:F.Main)\.git\worktrees\checkedout-today\logs\HEAD"
        Test-Reported (Invoke-Clean $script:F -MinIdleDays 14) $script:Fresh 'active 0 day'
    }

    It 'waits 3 days by default and 14 for a project worktree, or longer when -MinIdleDays is longer' {
        $ast = [Management.Automation.Language.Parser]::ParseFile($script:Script, [ref]$null, [ref]$null)
        $default = @{}
        foreach ($p in $ast.ParamBlock.Parameters) { $default[$p.Name.VariablePath.UserPath] = "$($p.DefaultValue)" }
        $default.MinIdleDays | Should -Be '3'
        $default.ProjectMinIdleDays | Should -Be '14'
        $project = New-Project $script:F 'x'
        Publish-File $script:F 'projects/x/.archived' (Get-Marker $project 'work/x')
        Test-Reported (Invoke-Clean $script:F -MinIdleDays 60 -More '-ProjectMinIdleDays', '0') $project 'active 0 day\(s\) ago \(< 60\)'
    }
}

Describe 'Clean-DevMachine.ps1 finished project worktrees wait longer' {
    BeforeAll {
        $script:F = New-Fixture
        # created today: temporary worktrees wait 0 days here, a finished project's 14
        $script:Temporary = New-Worktree $script:F 'temporary'
        $script:Finished = New-Project $script:F 'finished-r1'
        Publish-File $script:F 'projects/finished-r1/.archived' (Get-Marker $script:Finished 'work/finished-r1')
        $script:R = Invoke-Clean $script:F -More '-ProjectMinIdleDays', '14'
    }
    AfterAll { Remove-Fixture $script:F }

    It 'removes the temporary worktree and reports its size' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Temporary | Should -BeFalse -Because $script:R.Out
        $script:R.Out | Should -Match ('removed worktree: ' + [regex]::Escape($script:Temporary) + ' \(\d')
    }

    It 'keeps the worktree of a finished project that was used today' {
        Test-Reported $script:R $script:Finished 'active 0 day\(s\) ago \(< 14\)'
    }
}

Describe 'Clean-DevMachine.ps1 open and finished projects' {
    BeforeAll {
        $f = $script:F = New-Fixture
        # every commit and reflog entry here is 60 days old: only the project rules can keep these worktrees
        $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE = [DateTime]::UtcNow.AddDays(-60).ToString('yyyy-MM-ddTHH:mm:ssZ')
        try {
            Invoke-Git $f.Main @('commit', '--amend', '-q', '-m', 'old init') | Out-Null
            Invoke-Git $f.Main @('push', '-q', '--force', 'origin', 'master') | Out-Null
            $script:P = @{}
            function Add-Archived([string]$Name, [hashtable]$Change = @{}) {
                $script:P[$Name] = New-Project $f $Name
                $marker = @{ Path = $script:P[$Name]; Branch = "work/$Name" }
                foreach ($k in $Change.Keys) { $marker[$k] = $Change[$k] }
                Publish-File $f "projects/$Name/.archived" (Get-Marker @marker)
            }
            # must remove
            Add-Archived 'done-r1'
            Add-Archived 'cancelled-r1' @{ Status = 'Cancelled'; Remark = "(PRESERVED $([char]0x2014) not removed by this skill; clean up separately if desired)" }
            $script:P['finished-oddfolder'] = New-Project $f 'odd-r1' -Folder 'odd-folder'
            Publish-File $f 'projects/odd-r1/.archived' (Get-Marker $script:P['finished-oddfolder'] 'work/odd-r1')
            # must keep
            $script:P['quiet-r1'] = New-Project $f 'quiet-r1'
            $script:P['branch-only'] = New-Project $f 'sidework' -Folder 'side'
            Add-Archived 'other-r1' @{ Path = 'C:\none\spaarke-wt-other-r1' }
            Add-Archived 'unrecorded-r1' @{ Status = 'not recorded' }
            Add-Archived 'halfway-r1' @{ Status = 'Completed except task 9' }
            Add-Archived 'wanted-r1' @{ Remark = '(PRESERVED - intentionally kept open per owner instruction; clean up separately if desired)' }
            Add-Archived 'asked-r1' @{ Remark = "(PRESERVED $([char]0x2014) kept open per operator request; not removed by this skill; clean up separately if desired)" }
            Add-Archived 'bare-r1' @{ Remark = '' }
            Add-Archived 'revived-r1' @{ Date = [DateTime]::UtcNow.AddDays(-70).ToString('yyyy-MM-dd') }
            Add-Archived 'undated-r1' @{ Date = 'last spring' }
            Add-Archived 'twodates-r1'
            Publish-File $f 'projects/twodates-r1/.archived' (@(Get-Marker $script:P['twodates-r1'] 'work/twodates-r1') + 'Archived: 2020-01-01')
            Add-Archived 'suffix-r1' @{ Branch = 'work/suffix-r1-wrapup' }
            Add-Archived 'shared-r1'
            Add-Archived 'reused-r1'
            Invoke-Git $script:P['reused-r1'] @('checkout', '-q', '-b', 'work/reused-r2') | Out-Null
            Add-Archived 'detached-r1'
            Invoke-Git $script:P['detached-r1'] @('checkout', '-q', '--detach') | Out-Null
            $script:P['garbage-r1'] = New-Project $f 'garbage-r1'
            Publish-File $f 'projects/garbage-r1/.archived' 'done, I think'
            Add-Archived 'twice-r1'
            Publish-File $f 'projects/twice-copy/.archived' (Get-Marker $script:P['twice-r1'] 'work/twice-r1')
            Add-Archived 'contradicts-r1'
            Publish-File $f 'projects/contradicts-r1/.archived' (@(Get-Marker $script:P['contradicts-r1'] 'work/contradicts-r1') + 'Final status: Cancelled')
            Add-Archived 'listed-r1'
            # an INDEX-listed folder and branch that look like nobody's project, and an archived project still listed
            $script:P['friendly-nash'] = New-Project $f 'x' -Folder 'friendly-nash' -Branch 'claude/hosting'
            $script:P['plain'] = New-Project $f 'y' -Folder 'plain' -Branch 'claude/by-branch'
            $script:P['unlisted'] = New-Project $f 'z' -Folder 'unlisted' -Branch 'claude/unlisted'
            Add-Owner $f $script:P['unlisted']
            Publish-File $f 'projects/INDEX.md' @('| Project | Branch | Worktree Path |', '|---|---|---|',
                "| ``hosting-r1`` | ``claude/renamed`` | ``$($script:P['friendly-nash'] -replace '\\', '/')`` |",
                "| ``shared-r2`` | ``work/shared-r2`` | ``$($script:P['shared-r1'].ToUpperInvariant())`` |",
                '| `by-branch-r1` | `claude/by-branch` | `C:/elsewhere/by-branch` |', '| `listed-r1` | `work/old` | `C:/elsewhere/listed` |')
            # an open project whose own branch says it is finished: only origin/master counts
            Add-File "$($script:P['quiet-r1'])\projects\quiet-r1\.archived" ((Get-Marker $script:P['quiet-r1'] 'work/quiet-r1') -join "`n")
            # and one marked finished in the main checkout only, in a commit that was not pushed
            $script:P['local-r1'] = New-Project $f 'local-r1'
            Add-File "$($f.Main)\projects\local-r1\.archived" ((Get-Marker $script:P['local-r1'] 'work/local-r1') -join "`n")
            Invoke-Git $f.Main @('add', '-A') | Out-Null
            Invoke-Git $f.Main @('commit', '-q', '-m', 'not pushed') | Out-Null
        }
        finally { Remove-Item Env:GIT_COMMITTER_DATE, Env:GIT_AUTHOR_DATE -ErrorAction SilentlyContinue }
        $script:R = Invoke-Clean $f -MinIdleDays 3 -More '-ProjectMinIdleDays', '14'
    }
    AfterAll { Remove-Fixture $script:F }

    It 'removes it: <name>' -ForEach @(@{ name = 'done-r1' }, @{ name = 'cancelled-r1' }, @{ name = 'finished-oddfolder' }, @{ name = 'unlisted' }) {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:P[$name] | Should -BeFalse -Because $script:R.Out
    }

    It 'keeps it after 60 quiet days: <name>' -ForEach @(
        @{ name = 'quiet-r1'; why = 'no archived project names this folder' }
        @{ name = 'local-r1'; why = 'no archived project names this folder' }
        @{ name = 'revived-r1'; why = 'revived-r1 was archived on [\d-]+, but this folder was used after that' }
        @{ name = 'undated-r1'; why = 'undated-r1/.archived gives no single archive date' }
        @{ name = 'twodates-r1'; why = 'twodates-r1/.archived gives no single archive date' }
        @{ name = 'suffix-r1'; why = 'suffix-r1 is archived, but this folder is on another branch' }
        @{ name = 'shared-r1'; why = 'projects/INDEX.md lists this folder' }
        @{ name = 'branch-only'; why = 'no archived project names this folder' }
        @{ name = 'other-r1'; why = 'no archived project names this folder' }
        @{ name = 'garbage-r1'; why = 'no archived project names this folder' }
        @{ name = 'unrecorded-r1'; why = 'unrecorded-r1/.archived does not say Completed or Cancelled' }
        @{ name = 'halfway-r1'; why = 'halfway-r1/.archived does not say Completed or Cancelled' }
        @{ name = 'contradicts-r1'; why = 'contradicts-r1/.archived does not say Completed or Cancelled' }
        @{ name = 'wanted-r1'; why = 'wanted-r1/.archived has its own instruction for the worktree' }
        @{ name = 'asked-r1'; why = 'asked-r1/.archived has its own instruction for the worktree' }
        @{ name = 'bare-r1'; why = 'bare-r1/.archived has its own instruction for the worktree' }
        @{ name = 'reused-r1'; why = 'reused-r1 is archived, but this folder is on another branch' }
        @{ name = 'detached-r1'; why = 'detached-r1 is archived, but this folder is on another branch' }
        @{ name = 'twice-r1'; why = 'more than one archived project names this folder \(twice-copy, twice-r1\)' }
        @{ name = 'listed-r1'; why = 'listed-r1 is archived but projects/INDEX.md still lists it' }
        @{ name = 'friendly-nash'; why = 'projects/INDEX.md lists this folder' }
        @{ name = 'plain'; why = 'projects/INDEX.md lists its branch claude/by-branch' }) {
        Test-Reported $script:R $script:P[$name] "project worktree, not marked finished: $why"
    }
}

Describe 'Clean-DevMachine.ps1 owners of temporary folders' {
    BeforeAll {
        # 2026-12-26/27: 26 merged, idle C:\wt\ip* worktrees of an open project were removed because nothing claimed them
        $f = $script:F = New-Fixture
        $script:T = @{}
        $script:S = @{}
        $env:GIT_COMMITTER_DATE = $env:GIT_AUTHOR_DATE = [DateTime]::UtcNow.AddDays(-60).ToString('yyyy-MM-ddTHH:mm:ssZ')
        try {
            Invoke-Git $f.Main @('commit', '--amend', '-q', '-m', 'old init') | Out-Null
            Invoke-Git $f.Main @('push', '-q', '--force', 'origin', 'master') | Out-Null
            Publish-File $f 'projects/INDEX.md' @('| Project | Branch | Worktree Path |', '|---|---|---|',
                '| `spaarke-ip-module-r1` | `work/spaarke-ip-module-r1` | `C:/none/spaarke-wt-spaarke-ip-module-r1` |',
                '| `ebilling-r1` | `work/ebilling-r1` | `C:/none/spaarke-wt-ebilling-r1` |')
            function Add-Temp([string]$Name, [string]$Branch = "fix/$Name") { $script:T[$Name] = New-Project $f $Name -Folder $Name -Branch $Branch }
            function Add-Note([string]$Name, [string]$Text) { [IO.File]::WriteAllText("$($f.Main)\.git\worktrees\$Name\spaarke-session.json", $Text) }

            Add-Session $f 'open' @{ sessionId = 'local_open'; cliSessionId = 'cli-open'; cwd = $f.Main; isArchived = $false; shellFolders = @($f.Main) }
            Add-Session $f 'root' @{ sessionId = 'local_root'; cwd = $f.Main; isArchived = $true }
            Add-Session $f 'middle' @{ sessionId = 'local_middle'; cwd = $f.Main; isArchived = $true; spawnedFrom = @{ sessionId = 'local_open' } }

            # must remove
            Add-Temp 'gone'
            Add-Owner $f $script:T.gone @{ spawnedFrom = @{ sessionId = 'local_root' }; startChain = @{ firstSessionId = 'local_root'; depth = 1 } } 50
            Add-Temp 'wrote'
            Add-Owner $f $f.Main @{ writtenBranches = @("$($script:T.wrote)$([char]0)fix/wrote") } 50
            Add-Temp 'added'
            Add-Owner $f $f.Main @{ cliSessionId = 'cli-archived' } 50
            Add-Note 'added' '{"session": "cli-archived", "path": "x", "claimedAt": 1}'

            # must keep
            Add-Temp 'iponto' 'ip-r1/onto'
            Add-Temp 'ipowned' 'ip-r1/owned'
            Add-Owner $f $script:T.ipowned @{} 50
            Add-Temp 'menu' 'feat/ebilling-menu'
            Add-Owner $f $script:T.menu @{} 50
            Add-Temp 'wt-ebilling-2' 'fix/something'
            Add-Owner $f $script:T['wt-ebilling-2'] @{} 50
            Publish-File $f 'projects/quiet-entry-log-r2/README.md' 'dormant: not in INDEX.md, not archived'
            Publish-File $f 'projects/net.js-host-r1/README.md' 'a project name with a dot'
            Publish-File $f 'projects/made-up-test-tool-r1/README.md' 'holds the word test, which is no project prefix'
            Publish-File $f 'projects/paused-report-r1/.archived' (Get-Marker 'C:/none/y' 'work/paused-report-r1' -Status 'Paused')
            Publish-File $f 'projects/old-wizard-r1/.archived' (Get-Marker 'C:/none/x' 'work/old-wizard-r1')
            foreach ($case in @('midname', 'feat/ip-r1-x'), @('ip-r1-leaf', 'fix/leaf'), @('initials', 'fix/qel-2152-check'), @('oneword', 'module/task-5'), @('dotted', 'feat/net.js-host'), @('fullprefix', 'spaarke-ip/x'), @('ebilling.old', 'fix/y'), @('halted', 'fix/paused-report-x'), @('wt-quiet-entry-log', 'fix/z')) {
                Add-Temp $case[0] $case[1]
                Add-Owner $f $script:T[$case[0]] @{} 50
            }
            Add-Temp 'titled'
            Add-Owner $f $script:T.titled @{ title = 'Reminders for the IP module.' } 50
            Add-Session $f 'coordinator' @{ sessionId = 'local_coordinator'; cwd = $f.Main; isArchived = $true; shellFolders = @('C:/none/spaarke-wt-ebilling-r1') }
            Add-Temp 'coordinated'
            Add-Owner $f $script:T.coordinated @{ spawnedFrom = @{ sessionId = 'local_coordinator' } } 50
            Add-Temp 'oddfolders'
            Add-Owner $f $script:T.oddfolders @{ shellFolders = @(@{ path = 'C:/x' }) } 50
            Add-Temp 'oddbranches'
            Add-Owner $f $script:T.oddbranches @{ writtenBranches = @(@{ branch = 'x' }) } 50
            # must remove: named after a project that is marked finished
            Add-Temp 'finishedname' 'fix/old-wizard-r1-x'
            Add-Owner $f $script:T.finishedname @{} 50
            Add-Temp 'plainkind' 'test/plain'
            Add-Owner $f $script:T.plainkind @{} 50
            Add-Temp 'nobody'
            Add-Temp 'visited'
            Add-Owner $f $f.Main @{ shellFolders = @($script:T.visited) } 50
            Add-Temp 'byopen'
            Add-Owner $f $script:T.byopen @{} 50
            Add-Note 'byopen' '{"session": "cli-open"}'
            Add-Temp 'bystranger'
            Add-Owner $f $script:T.bystranger @{} 50
            Add-Note 'bystranger' '{"session": "cli-unheard-of"}'
            Add-Temp 'brokennote'
            Add-Owner $f $script:T.brokennote @{} 50
            Add-Note 'brokennote' '{"session": '
            Add-Temp 'child'
            Add-Owner $f $script:T.child @{ spawnedFrom = @{ sessionId = 'local_open' } } 50
            Add-Temp 'grandchild'
            Add-Owner $f $script:T.grandchild @{ spawnedFrom = @{ sessionId = 'local_middle' } } 50
            Add-Temp 'chained'
            Add-Owner $f $script:T.chained @{ startChain = @{ firstSessionId = 'local_open'; depth = 2 } } 50
            Add-Temp 'orphan'
            Add-Owner $f $script:T.orphan @{ spawnedFrom = @{ sessionId = 'local_deleted' } } 50
            Add-Temp 'oddlink'
            Add-Owner $f $script:T.oddlink @{ spawnedFrom = 'local_root' } 50
            Add-Temp 'sharedfolder'
            Add-Owner $f $script:T.sharedfolder @{ shellFolders = @('C:/none/spaarke-wt-ebilling-r1/src') } 50
            Add-Temp 'sharedbranch'
            Add-Owner $f $script:T.sharedbranch @{ writtenBranches = @("C:/none/elsewhere$([char]0)ip-r1/other") } 50
            Add-Temp 'sharedgit'
            Add-Owner $f $script:T.sharedgit @{ gitAnchors = @(@{ gitRoot = 'C:/none/spaarke-wt-ebilling-r1' }) } 50
            Add-Temp 'usedlater'
            Add-Owner $f $script:T.usedlater @{} 70
            Add-Temp 'undated'
            Add-Owner $f $script:T.undated @{ lastActivityAt = $null } 50
            Add-Temp 'twoowners'
            Add-Owner $f $script:T.twoowners @{} 50
            Add-Owner $f $script:T.twoowners @{ spawnedFrom = @{ sessionId = 'local_open' } } 50
        }
        finally { Remove-Item Env:GIT_COMMITTER_DATE, Env:GIT_AUTHOR_DATE -ErrorAction SilentlyContinue }

        foreach ($n in 'measure', 'unclaimed', 'inuse', 'later', 'ebilling-pub', 'ofchild', 'terminal') { $script:S[$n] = "$($f.Tmp)\$n"; Add-File "$($script:S[$n])\sub\a.txt" }
        Add-Owner $f $f.Main @{ shellFolders = @("$($script:S.measure)\sub") }
        Add-Owner $f $script:S.inuse
        Add-Session $f 'using' @{ cwd = $f.Main; isArchived = $false; shellFolders = @("$($script:S.inuse)\sub") }
        Add-Owner $f $script:S.later @{} 10
        Add-Owner $f $script:S['ebilling-pub']
        Add-Owner $f $script:S.ofchild @{ spawnedFrom = @{ sessionId = 'local_open' } }
        Add-Owner $f $script:S.terminal
        Add-File "$($f.Root)\transcripts\$($script:S.terminal -replace '[^A-Za-z0-9]', '-')\s.jsonl" '{}'
        $script:R = Invoke-Clean $f -MinIdleDays 3 -More '-ProjectMinIdleDays', '14'
    }
    AfterAll { Remove-Fixture $script:F }

    It 'removes a worktree that only archived sessions owned: <name>' -ForEach @(@{ name = 'gone' }, @{ name = 'wrote' }, @{ name = 'added' }, @{ name = 'finishedname' }, @{ name = 'plainkind' }) {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:T[$name] | Should -BeFalse -Because $script:R.Out
    }

    It 'keeps a merged worktree after 60 quiet days: <name>' -ForEach @(
        @{ name = 'iponto'; why = 'belongs to an open project: named after spaarke-ip-module-r1' }
        @{ name = 'ipowned'; why = 'belongs to an open project: named after spaarke-ip-module-r1' }
        @{ name = 'menu'; why = 'belongs to an open project: named after ebilling-r1' }
        @{ name = 'wt-ebilling-2'; why = 'belongs to an open project: named after ebilling-r1' }
        @{ name = 'midname'; why = 'belongs to an open project: named after spaarke-ip-module-r1' }
        @{ name = 'ip-r1-leaf'; why = 'belongs to an open project: named after spaarke-ip-module-r1' }
        @{ name = 'initials'; why = 'belongs to an open project: named after quiet-entry-log-r2' }
        @{ name = 'oneword'; why = 'belongs to an open project: named after spaarke-ip-module-r1' }
        @{ name = 'dotted'; why = 'belongs to an open project: named after net.js-host-r1' }
        @{ name = 'fullprefix'; why = 'belongs to an open project: named after spaarke-ip-module-r1' }
        @{ name = 'ebilling.old'; why = 'belongs to an open project: named after ebilling-r1' }
        @{ name = 'halted'; why = 'belongs to an open project: named after paused-report-r1' }
        @{ name = 'wt-quiet-entry-log'; why = 'belongs to an open project: named after quiet-entry-log-r2' }
        @{ name = 'titled'; why = 'belongs to an open project: its archived session \S+ also worked on spaarke-ip-module-r1' }
        @{ name = 'coordinated'; why = 'belongs to an open project: its archived session \S+, or the session that started it \(local_coordinator\), also worked on C:\\none\\spaarke-wt-ebilling-r1' }
        @{ name = 'oddfolders'; why = 'belongs to archived session \S+, but cannot tell whether the session that started it is still open \(\?\)' }
        @{ name = 'oddbranches'; why = 'belongs to archived session \S+, but cannot tell whether the session that started it is still open \(\?\)' }
        @{ name = 'nobody'; why = 'cannot tell who it belongs to: no archived session or finished project names it' }
        @{ name = 'visited'; why = 'cannot tell who it belongs to: no archived session or finished project names it' }
        @{ name = 'byopen'; why = 'belongs to an open session: local_open added it' }
        @{ name = 'bystranger'; why = 'cannot tell who it belongs to: no record of the session that added it' }
        @{ name = 'brokennote'; why = 'cannot tell who it belongs to: no record of the session that added it' }
        @{ name = 'child'; why = 'belongs to archived session \S+, but the session that started it is still open \(local_open\)' }
        @{ name = 'grandchild'; why = 'belongs to archived session \S+, but the session that started it is still open \(local_open\)' }
        @{ name = 'chained'; why = 'belongs to archived session \S+, but the session that started it is still open \(local_open\)' }
        @{ name = 'orphan'; why = 'belongs to archived session \S+, but cannot tell whether the session that started it is still open' }
        @{ name = 'oddlink'; why = 'belongs to archived session \S+, but cannot tell whether the session that started it is still open' }
        @{ name = 'sharedfolder'; why = 'belongs to an open project: its archived session \S+ also worked on C:\\none\\spaarke-wt-ebilling-r1' }
        @{ name = 'sharedgit'; why = 'belongs to an open project: its archived session \S+ also worked on C:\\none\\spaarke-wt-ebilling-r1' }
        @{ name = 'sharedbranch'; why = 'belongs to an open project: its archived session \S+ also worked on spaarke-ip-module-r1' }
        @{ name = 'usedlater'; why = 'cannot tell who it belongs to: used after the last activity of its archived session' }
        @{ name = 'undated'; why = 'cannot tell who it belongs to: used after the last activity of its archived session' }
        @{ name = 'twoowners'; why = 'belongs to archived session \S+, but the session that started it is still open' }) {
        Test-Reported $script:R $script:T[$name] $why
    }

    It 'removes a scratch folder only an archived session worked in' {
        Test-Path -LiteralPath $script:S.measure | Should -BeFalse -Because $script:R.Out
    }

    It 'keeps the scratch folder: <name>' -ForEach @(
        @{ name = 'unclaimed'; why = 'cannot tell who it belongs to' }
        @{ name = 'inuse'; why = 'a Claude session that is not archived has worked in it' }
        @{ name = 'later'; why = 'written in the last 0 day\(s\), or after the last activity of its archived session' }
        @{ name = 'ebilling-pub'; why = 'belongs to an open project: named after ebilling-r1' }
        @{ name = 'ofchild'; why = 'belongs to archived session \S+, but the session that started it is still open' }
        @{ name = 'terminal'; why = 'a Claude session ran in it 0 day\(s\) ago' }) {
        Test-Reported $script:R $script:S[$name] $why
    }
}

Describe 'Clean-DevMachine.ps1 unreadable project register' {
    BeforeAll {
        $script:F = New-Fixture
        $script:Temporary = New-Worktree $script:F 'temporary'
    }
    AfterAll { Remove-Fixture $script:F }

    It 'keeps every worktree and exits 1 when INDEX.md lists no project' {
        Publish-File $script:F 'projects/INDEX.md' '# moved elsewhere'
        $r = Invoke-Clean $script:F
        $r.Code | Should -Be 1 -Because $r.Out
        Test-Reported $r $script:Temporary 'cannot tell which projects are open: projects/INDEX.md lists no project'
    }

    It 'keeps every worktree and exits 1 when there is no project folder at all' {
        Invoke-Git $script:F.Main @('rm', '-q', '-r', 'projects/open-r1') | Out-Null
        Publish-File $script:F 'projects/INDEX.md' '| `open-r1` | `work/open-r1` | `C:/none/spaarke-wt-open-r1` |'
        $r = Invoke-Clean $script:F
        $r.Code | Should -Be 1 -Because $r.Out
        Test-Reported $r $script:Temporary 'cannot tell which projects are open: cannot list projects/'
    }

    It 'keeps every worktree and exits 1 when INDEX.md is gone' {
        Invoke-Git $script:F.Main @('rm', '-q', 'projects/INDEX.md') | Out-Null
        Publish-File $script:F 'note.txt' 'x'
        $r = Invoke-Clean $script:F
        $r.Code | Should -Be 1 -Because $r.Out
        Test-Reported $r $script:Temporary 'cannot tell which projects are open: cannot read projects/INDEX.md'
    }

    It 'keeps every worktree and exits 1 when origin cannot be fetched' {
        Invoke-Git $script:F.Main @('remote', 'set-url', 'origin', "$($script:F.Root)\nowhere.git") | Out-Null
        $r = Invoke-Clean $script:F
        $r.Code | Should -Be 1 -Because $r.Out
        Test-Reported $r $script:Temporary 'cannot tell which projects are open: cannot fetch origin/master'
    }
}

Describe 'Clean-DevMachine.ps1 folders a session used' {
    BeforeAll {
        $f = $script:F = New-Fixture
        $script:Used = @{}
        foreach ($n in 'shell', 'moved', 'anchor', 'wrote', 'bash', 'wsl', 'long', 'archived') { $script:Used[$n] = New-Worktree $f "used-$n" }
        Add-Session $f 'u' @{ cwd = $f.Main; isArchived = $false; shellFolders = @("$($script:Used.shell)\src", ($script:Used.bash -replace '^(\w):', '/$1' -replace '\\', '/'), ($script:Used.wsl -replace '^(\w):', '/mnt/$1' -replace '\\', '/'), "\\?\$($script:Used.long)", '/home/me', '\\server\share')
            cwdMoves = @(@{ at = 1; directory = $script:Used.moved }); gitAnchors = @(@{ gitRoot = $script:Used.anchor })
            writtenBranches = @("$($script:Used.wrote)$([char]0)task/used-wrote") }
        Add-Session $f 'v' @{ cwd = $f.Main; isArchived = $true; shellFolders = @($script:Used.archived) }

        # a terminal session leaves only a transcript folder, named after the folder it was started in
        function Add-Transcript([string]$Folder, [int]$DaysAgo) {
            $file = "$($f.Root)\transcripts\$($Folder -replace '[^A-Za-z0-9]', '-')\s.jsonl"
            Add-File $file '{}'
            (Get-Item -LiteralPath $file).LastWriteTimeUtc = [DateTime]::UtcNow.AddDays(-$DaysAgo)
        }
        $script:Terminal = New-Worktree $f 'terminal.one'
        Add-Transcript $script:Terminal 10
        $script:TerminalSub = New-Worktree $f 'terminal-sub'
        Add-Transcript "$($script:TerminalSub)\src" 10
        $script:TerminalOld = New-Worktree $f 'past'
        Add-Transcript $script:TerminalOld 20
        $script:R = Invoke-Clean $f -More '-ProjectMinIdleDays', '14'
    }
    AfterAll { Remove-Fixture $script:F }

    It 'keeps a worktree a session that is not archived has worked in: <name>' -ForEach @(
        @{ name = 'shell' }, @{ name = 'moved' }, @{ name = 'anchor' }, @{ name = 'wrote' }, @{ name = 'bash' }, @{ name = 'wsl' }, @{ name = 'long' }) {
        Test-Reported $script:R $script:Used[$name] 'a Claude session that is not archived has worked in it'
    }

    It 'keeps a worktree a terminal session was started in 10 days ago' {
        Test-Reported $script:R $script:Terminal 'a Claude session ran in it 10 day\(s\) ago \(< 14\)'
        Test-Reported $script:R $script:TerminalSub 'a Claude session ran in it 10 day\(s\) ago \(< 14\)'
    }

    It 'removes one only an archived session used, and one whose last transcript is 20 days old' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Used.archived | Should -BeFalse -Because $script:R.Out
        Test-Path -LiteralPath $script:TerminalOld | Should -BeFalse -Because $script:R.Out
    }
}

Describe 'Clean-DevMachine.ps1 scratch folder that denies access' {
    BeforeAll {
        $script:F = New-Fixture
        $script:Denied = "$($script:F.Tmp)\denied"
        Add-File "$($script:Denied)\a.txt"
        $script:Me = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $script:Rule = [Security.AccessControl.FileSystemAccessRule]::new($script:Me, 'ListDirectory', 'Deny')
        $acl = Get-Acl -LiteralPath $script:Denied
        $acl.AddAccessRule($script:Rule)
        Set-Acl -LiteralPath $script:Denied -AclObject $acl
        $script:R = Invoke-Clean $script:F
    }
    AfterAll {
        $acl = Get-Acl -LiteralPath $script:Denied
        $acl.RemoveAccessRuleSpecific($script:Rule)
        Set-Acl -LiteralPath $script:Denied -AclObject $acl
        Remove-Fixture $script:F
    }

    It 'is kept with the reason, and is not a failure' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Reported $script:R $script:Denied 'cannot read it \(access denied\)'
    }
}

Describe 'Clean-DevMachine.ps1 worktree that changes during the run' {
    BeforeAll {
        $f = $script:F = New-Fixture
        $script:Late = New-Worktree $f 'late'
        $script:Other = New-Worktree $f 'other'
        # git stand-in: passes everything on, and writes a file into "late" right after its first (clean) status
        $real = (Get-Command git -CommandType Application | Select-Object -First 1).Source
        Set-Content -LiteralPath "$($f.FakeGh)\git.ps1" -Value @"
`$out = if (`$MyInvocation.ExpectingInput) { `$input | & '$real' @args } else { & '$real' @args }
`$code = `$LASTEXITCODE
if (`$args -contains 'status' -and `$args -contains '$($script:Late)') { Set-Content -LiteralPath '$($script:Late)\new.txt' -Value 'new work' }
`$out
exit `$code
"@
        $script:R = Invoke-Clean $f
    }
    AfterAll { Remove-Fixture $script:F }

    It 'is checked again right before removal, and kept' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Reported $script:R $script:Late 'uncommitted changes \(1\)'
        Test-Path -LiteralPath $script:Other | Should -BeFalse -Because $script:R.Out
    }
}

Describe 'Clean-DevMachine.ps1 size of a removed worktree' {
    BeforeAll {
        $script:F = New-Fixture
        $p = New-Worktree $script:F 'big'
        New-Item -ItemType Directory -Path "$p\bin" | Out-Null
        [IO.File]::WriteAllBytes("$p\bin\a.dll", [byte[]]::new(30MB))
        $script:R = Invoke-Clean $script:F -WhatIf
    }
    AfterAll { Remove-Fixture $script:F }

    It 'comes from the scan Remove-WorktreeSafe.ps1 makes' {
        $script:R.Out | Should -Match 'would free 0[.,]03 GB \(worktrees 0[.,]03 GB'
    }
}

Describe 'Clean-DevMachine.ps1 home folders of Claude sessions' {
    BeforeAll {
        $f = $script:F = New-Fixture
        $script:Home1 = New-Worktree $f 'home-cwd'
        Add-Session $f 'a' @{ cwd = $script:Home1; originCwd = $f.Main; isArchived = $false }
        $script:Home2 = New-Worktree $f 'home-moved'
        Add-Session $f 'b' @{ cwd = $f.Main; originCwd = "$($script:Home2)\src" -replace '\\', '/'; isArchived = $false }
        $script:Home3 = New-Worktree $f 'home-noflag'
        Add-Session $f 'c' @{ worktreePath = $script:Home3 }
        # must remove: the session is archived; and a folder that only shares a home folder's prefix
        $script:Archived = New-Worktree $f 'home-archived'
        Add-Session $f 'd' @{ cwd = $script:Archived; isArchived = $true }
        $script:Sibling = New-Worktree $f 'home-cwd2'
        $script:R = Invoke-Clean $f
    }
    AfterAll { Remove-Fixture $script:F }

    It 'keeps the folder of a session that is not archived' {
        foreach ($p in $script:Home1, $script:Home2, $script:Home3) {
            Test-Reported $script:R $p 'home folder of a Claude session that is not archived'
        }
    }

    It 'removes the folder of an archived session, and one that is nobody''s home' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Archived | Should -BeFalse -Because $script:R.Out
        Test-Path -LiteralPath $script:Sibling | Should -BeFalse -Because $script:R.Out
    }
}

Describe 'Clean-DevMachine.ps1 unreadable session records' {
    BeforeAll {
        $script:F = New-Fixture
        $script:Done = New-Worktree $script:F 'done'
        $script:Record = "$($script:F.Sessions)\account\org\local_main.json"
        # a healthy record beside the bad one: the bad one alone must stop the run
        Add-Session $script:F 'healthy' @{ cwd = $script:F.Main; isArchived = $false; shellFolders = @($script:F.Main) }
        # app files that are not sessions carry no isArchived and must not stop it
        Add-File "$($script:F.Sessions)\waiting-input\local_x.json" '{"v":1,"entries":[]}'
        $script:Good = Get-Content -LiteralPath $script:Record -Raw
    }
    AfterAll { Remove-Fixture $script:F }

    It 'keeps every worktree and exits 1: <name>' -ForEach @(
        @{ name = 'broken file'; text = '{"cwd": '; why = 'cannot read local_main' }
        @{ name = 'renamed folder field'; text = '{"folder":"C:/x","isArchived":false}'; why = 'no folder in local_main' }
        @{ name = 'not a record'; text = '[]'; why = 'unexpected content in local_main' }
        @{ name = 'worked-in folders as objects'; text = '{"cwd":"C:/x","isArchived":false,"shellFolders":[{"path":"C:/x"}]}'; why = 'unexpected folder entry in local_main' }
        @{ name = 'path without a drive'; text = '{"cwd":"C:/x","isArchived":false,"shellFolders":["\\x\\y"]}'; why = 'unexpected folder entry in local_main' }
        @{ name = 'anchors keyed by folder'; text = '{"cwd":"C:/x","isArchived":false,"gitAnchors":{"C:/x":{}}}'; why = 'unexpected folder entry in local_main' }
        @{ name = 'moves as plain text'; text = '{"cwd":"C:/x","isArchived":false,"cwdMoves":["C:/x"]}'; why = 'unexpected folder entry in local_main' }) {
        Set-Content -LiteralPath $script:Record -Value $text
        $r = Invoke-Clean $script:F
        $r.Code | Should -Be 1 -Because $r.Out
        $r.Out | Should -Match "WORKTREES SKIPPED: cannot tell which folders a Claude session uses: $why"
        Test-Reported $r $script:Done 'cannot tell which folders a Claude session uses'
    }

    It 'keeps every worktree and exits 1 when there are no records at all' {
        New-Item -ItemType Directory -Path "$($script:F.Root)\empty" | Out-Null
        $r = Invoke-Clean $script:F -More '-SessionRoot', "$($script:F.Root)\empty"
        $r.Code | Should -Be 1 -Because $r.Out
        Test-Reported $r $script:Done 'cannot tell which folders a Claude session uses: no session records found'
        Add-File "$($script:F.Tmp)\idle\a.txt"
        Add-Owner $script:F "$($script:F.Tmp)\idle"
        Test-Reported (Invoke-Clean $script:F -More '-SessionRoot', "$($script:F.Root)\empty") "$($script:F.Tmp)\idle" 'cannot tell which folders a Claude session uses'
    }

    It 'keeps every worktree and exits 1 when no record names a folder a session worked in' {
        New-Item -ItemType Directory -Path "$($script:F.Root)\homesonly" | Out-Null
        Set-Content -LiteralPath "$($script:F.Root)\homesonly\local_a.json" -Value '{"cwd":"C:/x","isArchived":false}'
        $r = Invoke-Clean $script:F -More '-SessionRoot', "$($script:F.Root)\homesonly"
        $r.Code | Should -Be 1 -Because $r.Out
        Test-Reported $r $script:Done 'cannot tell which folders a Claude session uses: no session record names a folder it worked in'
    }

    It 'removes it once the records are readable again' {
        Set-Content -LiteralPath $script:Record -Value $script:Good
        (Invoke-Clean $script:F).Code | Should -Be 0
        Test-Path -LiteralPath $script:Done | Should -BeFalse
    }
}

Describe 'Clean-DevMachine.ps1 without the desktop app' {
    BeforeAll {
        $script:F = New-Fixture
        $script:Done = New-Worktree $script:F 'done'
        $script:R = Invoke-Clean $script:F -More '-SessionRoot', ''
    }
    AfterAll { Remove-Fixture $script:F }

    It 'an empty -SessionRoot is not an error, and keeps temporary folders because no owner is known' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Reported $script:R $script:Done 'cannot tell who it belongs to'
    }
}

Describe 'Clean-DevMachine.ps1 failed removal' {
    BeforeAll {
        $script:F = New-Fixture
        $script:Stuck = New-Worktree $script:F 'stuck'
        $script:Denied = "$($script:Stuck)\node_modules\blocked"
        New-Item -ItemType Directory -Path $script:Denied | Out-Null
        $script:Sid = '*' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        & icacls $script:Denied /deny "$($script:Sid):(RD)" | Out-Null
        $script:R = Invoke-Clean $script:F
    }
    AfterAll {
        & icacls $script:Denied /remove:d $script:Sid | Out-Null
        Remove-Fixture $script:F
    }

    It 'exits 1 with a FAILED line carrying the refusal, and keeps the worktree' {
        $script:R.Code | Should -Be 1 -Because $script:R.Out
        $script:R.Out | Should -Match 'FAILED: worktree .*stuck : .*cannot enumerate'
        Test-Path -LiteralPath $script:Stuck | Should -BeTrue
    }

    It 'never passes -Force to Remove-WorktreeSafe.ps1' {
        Get-Content -LiteralPath $script:Script -Raw | Should -Not -Match "['`"]-Force"
    }
}

Describe 'Clean-DevMachine.ps1 scratch folders' {
    BeforeAll {
        $f = $script:F = New-Fixture

        # must remove
        $script:Plain = "$($f.Tmp)\measure"
        Add-File "$($script:Plain)\deep\er\file.dll"
        (Get-Item -LiteralPath "$($script:Plain)\deep\er\file.dll").IsReadOnly = $true
        New-Item -ItemType Junction -Path "$($script:Plain)\deep\link" -Target $f.Victim | Out-Null
        $script:RootGone = foreach ($n in 'p097cb', 'w5m', 't239p', 'wt3933b-pub', 'wtrev-4019') {
            Add-File "$($f.Drive)\$n\a.dll"; "$($f.Drive)\$n"
        }

        # must keep: names at the drive root that are not scratch names
        $script:RootStays = foreach ($n in 'data-from-helios', 'temp', 'tests', 'Python313', 'local_storage', 'tmp_rv') {
            Add-File "$($f.Drive)\$n\a.txt"; "$($f.Drive)\$n"
        }
        Add-File "$($f.Tmp)\loose.patch"
        Add-File "$($f.Drive)\p1.txt"
        # must keep: git data at depth
        Add-File "$($f.Tmp)\haswt\inner\.git" 'gitdir: C:/elsewhere'
        New-Item -ItemType Directory -Path "$($f.Tmp)\clone" | Out-Null
        Invoke-Git "$($f.Tmp)\clone" @('init', '-q') | Out-Null
        New-Item -ItemType Directory -Path "$($f.Tmp)\bare" | Out-Null
        Invoke-Git "$($f.Tmp)\bare" @('init', '-q', '--bare', 'repo.git') | Out-Null
        $script:Registered = New-Worktree $f 'inscratch' -OwnCommit -Under $f.Tmp
        # must keep: backup / rollback names
        $script:Named = foreach ($n in 'bff-dev-rollback', '118bak', 'ip-ribbons-backup-2026') {
            Add-File "$($f.Tmp)\$n\a.txt"; "$($f.Tmp)\$n"
        }
        Add-File "$($f.Tmp)\release\rollback\api.zip"
        Add-File "$($f.Tmp)\edit\bak\Service.cs"
        # must keep: a tool install whose name looks like a scratch name
        Add-File "$($f.Drive)\w64devkit\a.txt"
        # must keep: a candidate that is itself a link
        New-Item -ItemType Junction -Path "$($f.Tmp)\linked" -Target $f.Victim | Out-Null
        # must keep: in use (current folder; command line)
        Add-File "$($f.Tmp)\cwd\sub\a.txt"
        Add-File "$($f.Tmp)\mentioned\a.txt"
        $f.Sleepers += Start-Sleeper -Cwd "$($f.Tmp)\cwd\sub" -Mention 'cwd inside'
        $f.Sleepers += Start-Sleeper -Cwd $f.Root -Mention "$($f.Tmp)\mentioned\a.txt"

        Add-Owner $f (@($script:Plain) + $script:RootGone + @('haswt', 'clone', 'bare', 'cwd', 'mentioned' | ForEach-Object { "$($f.Tmp)\$_" }))

        $script:Preview = Invoke-Clean $f -WhatIf
        $script:PlainAfterPreview = Test-Path -LiteralPath "$($script:Plain)\deep\er\file.dll"
        $script:R = Invoke-Clean $f
    }
    AfterAll { Remove-Fixture $script:F }

    It '-WhatIf names the idle folders and changes nothing' {
        $script:Preview.Code | Should -Be 0 -Because $script:Preview.Out
        $script:Preview.Out | Should -Match ('would remove scratch: ' + [regex]::Escape($script:Plain))
        $script:PlainAfterPreview | Should -BeTrue
    }

    It 'deletes an idle scratch folder, read-only files included' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Plain | Should -BeFalse -Because $script:R.Out
    }

    It 'never follows a link out of a deleted folder' {
        Get-Content -LiteralPath "$($script:F.Victim)\precious.txt" | Should -Be 'keep me'
    }

    It 'deletes scratch-named folders at the drive root' {
        foreach ($p in $script:RootGone) { Test-Path -LiteralPath $p | Should -BeFalse -Because "$p`n$($script:R.Out)" }
    }

    It 'never considers other drive-root folders or loose files' {
        foreach ($p in $script:RootStays) { Test-Path -LiteralPath "$p\a.txt" | Should -BeTrue -Because $p }
        Test-Path -LiteralPath "$($script:F.Tmp)\loose.patch" | Should -BeTrue
        Test-Path -LiteralPath "$($script:F.Drive)\p1.txt" | Should -BeTrue
    }

    It 'keeps a folder holding git data: <name>' -ForEach @(@{ name = 'haswt' }, @{ name = 'clone' }, @{ name = 'bare' }) {
        Test-Reported $script:R "$($script:F.Tmp)\$name" 'holds a git repository'
    }

    It 'keeps a registered worktree that lives in the scratch folder' {
        Test-Reported $script:R $script:Registered 'holds a registered git worktree'
    }

    It 'keeps folders named like, or holding, a backup or rollback' {
        foreach ($p in $script:Named) { Test-Reported $script:R $p 'named like a backup or rollback' }
        Test-Reported $script:R "$($script:F.Tmp)\release" 'holds a backup or rollback folder'
        Test-Reported $script:R "$($script:F.Tmp)\edit" 'holds a backup or rollback folder'
        Test-Path -LiteralPath "$($script:F.Drive)\w64devkit\a.txt" | Should -BeTrue
    }

    It 'keeps a candidate that is a link' {
        Test-Reported $script:R "$($script:F.Tmp)\linked" 'is a link'
    }

    It 'keeps folders a process is using' {
        Test-Reported $script:R "$($script:F.Tmp)\cwd" 'in use by pwsh'
        Test-Reported $script:R "$($script:F.Tmp)\mentioned" 'in use by pwsh'
    }
}

Describe 'Clean-DevMachine.ps1 scratch idle window' {
    BeforeAll {
        $script:F = New-Fixture
        $old = "$($script:F.Tmp)\old"
        $script:Touched = "$($script:F.Tmp)\touched"
        Add-File "$old\sub\a.txt"
        Add-File "$($script:Touched)\sub\a.txt"
        $then = [DateTime]::UtcNow.AddDays(-30)
        foreach ($root in $old, $script:Touched) {
            foreach ($i in @(Get-ChildItem -LiteralPath $root -Recurse -Force) + (Get-Item -LiteralPath $root)) {
                $i.CreationTimeUtc = $then
                $i.LastWriteTimeUtc = $then
            }
        }
        # written long ago but created today (copied or extracted today)
        $script:Copied = "$($script:F.Tmp)\copied"
        Add-File "$($script:Copied)\a.txt"
        (Get-Item -LiteralPath "$($script:Copied)\a.txt").LastWriteTimeUtc = $then
        $dir = Get-Item -LiteralPath $script:Copied
        $dir.CreationTimeUtc = $then
        $dir.LastWriteTimeUtc = $then
        # one old folder with one file written today, deep inside
        (Get-Item -LiteralPath "$($script:Touched)\sub\a.txt").LastWriteTimeUtc = [DateTime]::UtcNow
        $script:Old = $old
        Add-Owner $script:F $old, $script:Touched, $script:Copied
        $script:R = Invoke-Clean $script:F -ScratchMinIdleDays 7
    }
    AfterAll { Remove-Fixture $script:F }

    It 'deletes a folder idle past 7 days and keeps one with a recent file anywhere inside' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        Test-Path -LiteralPath $script:Old | Should -BeFalse -Because $script:R.Out
        Test-Reported $script:R $script:Touched 'written in the last 7 day'
        Test-Reported $script:R $script:Copied 'written in the last 7 day'
    }
}

Describe 'Clean-DevMachine.ps1 folder that vanishes during the run' {
    BeforeAll {
        $script:F = New-Fixture
        Add-File "$($script:F.Drive)\p123\a.dll"
        Add-Owner $script:F "$($script:F.Drive)\p123"
        # both roots on one folder lists p123 twice: it is gone when its second turn comes, as when another session
        # removes a folder while the run is in progress
        $script:F.Tmp = $script:F.Drive
        $script:R = Invoke-Clean $script:F
    }
    AfterAll { Remove-Fixture $script:F }

    It 'reports it as already gone, not as a failure' {
        $script:R.Code | Should -Be 0 -Because $script:R.Out
        $script:R.Out | Should -Match 'kept: scratch .*p123 : already gone'
        $script:R.Out | Should -Not -Match 'FAILED:'
    }
}
