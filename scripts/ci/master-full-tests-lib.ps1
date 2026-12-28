# Shared by master-full-tests.ps1 (the hourly and manual full unit test runs on master) and master-ci-verdict.ps1
# (their alerts); dot-sourced. ci-self-hosting-r1, cut 3.
#
# The evidence that a commit passed every unit test shard is the commit status with this name, never the conclusion of
# a workflow run: an hourly run with nothing to test also concludes `success`. The workflows and the deploy
# procedures name it too (TestShardFilterSyncGuardTests holds them equal).
$FullTestStatusContext = 'master-full-unit-tests'
$FullTestWorkflow = 'ci-master-full-tests.yml'

# Runs gh with retries. Returns the output lines; throws after the last failed attempt.
# -AllowPattern: a failure whose output matches it is a valid answer, returned with Ok = $false.
function Invoke-Gh {
    param([string[]] $GhArgs, [string] $AllowPattern)
    $delays = @(0, 5, 15)
    $text = $null
    foreach ($d in $delays) {
        if ($d) { Start-Sleep -Seconds $d }
        $text = & gh @GhArgs 2>&1
        if ($LASTEXITCODE -eq 0) { return [pscustomobject]@{ Ok = $true; Lines = @($text) } }
        if ($AllowPattern -and (($text | Out-String) -match $AllowPattern)) {
            return [pscustomobject]@{ Ok = $false; Lines = @($text) }
        }
        Write-Verbose "gh $($GhArgs -join ' ') failed (exit $LASTEXITCODE): $($text | Out-String)"
    }
    throw "gh $($GhArgs -join ' ') failed after $($delays.Count) attempts: $($text | Out-String)"
}

function Invoke-GhJson([string[]] $GhArgs) {
    return ((Invoke-Gh -GhArgs $GhArgs).Lines | Where-Object { $_ -is [string] } | Out-String | ConvertFrom-Json)
}

# The first-parent commits of master from $Revision (a SHA or refs/heads/master) back to and including the last one
# with a green full run, newest first: Sha, Title, Committed, State ($null when never tested, else the status state in
# capitals), Url, Description. The last entry is the green one only if its State is SUCCESS; otherwise none was found
# in $MaxPages pages of 100 commits (pull request commits count towards the page).
function Get-MasterTestHistory([string] $Repo, [string] $Revision, [int] $MaxPages = 10) {
    $query = 'query($owner:String!,$name:String!,$rev:String!,$ctx:String!,$after:String){repository(owner:$owner,name:$name){object(expression:$rev){... on Commit{oid history(first:100,after:$after){pageInfo{hasNextPage endCursor} nodes{oid committedDate message parents(first:1){nodes{oid}} status{context(name:$ctx){state targetUrl description}}}}}}}}'
    $owner, $name = $Repo -split '/', 2
    $seen = @{}; $chain = @(); $next = $null; $after = $null
    for ($page = 0; $page -lt $MaxPages; $page++) {
        $ghArgs = @('api', 'graphql', '-f', "query=$query", '-f', "owner=$owner", '-f', "name=$name", '-f', "rev=$Revision", '-f', "ctx=$FullTestStatusContext")
        if ($after) { $ghArgs += @('-f', "after=$after") }
        $commit = (Invoke-GhJson $ghArgs).data.repository.object
        if (-not $commit.oid) { throw "No commit found at $Revision." }
        if (-not $next) { $next = $commit.oid }
        foreach ($n in $commit.history.nodes) { $seen[$n.oid] = $n }
        while ($next -and $seen.ContainsKey($next)) {
            $n = $seen[$next]
            $chain += [pscustomobject]@{
                Sha = $n.oid; Title = (Get-CommitTitle $n.message); Committed = ([datetime]$n.committedDate).ToUniversalTime()
                State = $n.status.context.state; Url = $n.status.context.targetUrl; Description = $n.status.context.description
            }
            if ($n.status.context.state -eq 'SUCCESS') { return , $chain }
            $next = @($n.parents.nodes)[0].oid
        }
        if (-not $next -or -not $commit.history.pageInfo.hasNextPage) { break }
        $after = $commit.history.pageInfo.endCursor
    }
    return , $chain
}

# "#4686 the pull request's title" for a merge commit, else the first line. No backticks: callers print it as code, so
# that an @name in a title notifies nobody.
function Get-CommitTitle([string] $Message) {
    $lines = @($Message -split "`r?`n" | Where-Object { $_.Trim() })
    $title = if ($lines[0] -match '^Merge pull request (#\d+) ' -and $lines.Count -gt 1) { "$($Matches[1]) $($lines[1])" } else { $lines[0] }
    return ("$title" -replace '`', "'").Trim()
}

# The router's `dotnet_tests` path list. Only `folder/**` and plain paths can be read; anything else throws, and the
# callers then treat the tests as due.
function Get-DotnetTestPath([string] $RouterFile) {
    $lines = @(Get-Content -LiteralPath $RouterFile -ErrorAction Stop)
    $at = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^( +)dotnet_tests:\s*$') { $at = $i; $indent = $Matches[1].Length; break } }
    if ($at -lt 0) { throw "No dotnet_tests filter in $RouterFile." }
    $paths = @()
    foreach ($line in $lines[($at + 1)..($lines.Count - 1)]) {
        $text = $line.Trim()
        if (-not $text -or $text.StartsWith('#')) { continue }
        if ($line.Length - $line.TrimStart().Length -le $indent) { break }
        if ($text -notmatch "^- '(?<path>[^'*?\[\]{}()!]+?)(?<tree>/\*\*)?'\s*(#.*)?$") { throw "Unreadable dotnet_tests entry: $text" }
        $paths += [pscustomobject]@{ Path = $Matches['path']; Tree = [bool]$Matches['tree'] }
    }
    if ($paths.Count -eq 0) { throw "The dotnet_tests filter in $RouterFile is empty." }
    return , $paths
}

function Test-DotnetTestPath([string] $File, [object[]] $Paths) {
    foreach ($p in $Paths) {
        if ($File -ceq $p.Path -or ($p.Tree -and $File.StartsWith("$($p.Path)/", [StringComparison]::Ordinal))) { return $true }
    }
    return $false
}
