#Requires -Version 7.0
<#
.SYNOPSIS
    Opens a time-limited production deploy window: grants one deploy identity one role, holds it while one
    GitHub Actions run deploys, then removes it.

.DESCRIPTION
    The production deploy identities hold no Azure role. A workflow that signs in as one of them is refused by
    Azure unless this script has granted the role. The owner runs this script for each production deploy. It
    replaces GitHub's required-reviewer approval, which is not available for a private repository on a personal
    account (projects/ci-self-hosting-r1/design.md section 4.2, option A).

    Order of work:
      1. Refuses to start in a Claude Code session unless -AllowAgent is passed, or without a console.
      2. Checks the identity: its only federated credential must be this repository's -GitHubEnvironment subject,
         and neither the app registration nor its service principal may have a client secret or a certificate.
      3. Shows the workflow run, or the workflow and commit, that is to be deployed. For deploy-promote.yml, which
         ships a stored build, the commit shown is the one the build was made from.
      4. Refuses while another window may be open: an existing assignment younger than the longest possible window.
      5. Asks for a typed confirmation, removes what a crashed window left behind, then waits -DelayMinutes (at
         least 5 for a production scope).
      6. Grants -Role on every -Scope, unless the planned moment is more than 2 minutes past (the machine slept).
      7. Holds until the watched run completes or -MaxMinutes passes. Ctrl+C ends the hold; the removal then runs to
         its end, however often Ctrl+C is pressed.
      8. Removes the role, reads back that no assignment is left, and appends one line to -LogPath. If Azure did not
         confirm the grant, or confirmed it only seconds ago, the removal is repeated for at least 30 seconds.

    What the window does not do:
      - It opens a time, not a run. While it is open, any job on this repository that uses the same GitHub
        environment can sign in as the identity. Start no other production run while a window is open.
      - Azure role assignments have no expiry of their own. If the machine loses power, the terminal is closed or
        the process is killed while the window is open, the role STAYS until this script runs again. Run it with
        -CloseOnly at once in that case. While the machine sleeps the role stays too; the window closes when it wakes.
      - Azure can take up to about 10 minutes to apply a change, both ways: the first job after a grant may be
        refused, and access can work for a few minutes after the removal.

.PARAMETER GitHubEnvironment
    The GitHub environment the identity trusts: production, external-spa-prod, or prod-window-proof for the proof.

.PARAMETER ClientId
    Application (client) id of the deploy identity for that environment.

.PARAMETER Scope
    One or more Azure resource ids to grant on: a resource group, or a resource inside one. A subscription or a
    management group is refused. Every scope counts as production, except a resource group named
    rg-spaarke-window-proof* used with -GitHubEnvironment prod-window-proof*.

.PARAMETER Role
    The built-in role. 'Website Contributor' covers an App Service deploy and slot swap. 'Key Vault Secrets User' is
    accepted only on one secret (.../vaults/<vault>/secrets/<name>).

.PARAMETER RunId
    Watch this workflow run, already dispatched and not finished. The window closes when that run completes, so a
    run whose production job was already refused needs a new window with -Workflow and -Commit, and then a re-run.

.PARAMETER Workflow
    With -Commit: the workflow file name (deploy-promote.yml). Dispatch it after the script says the window is open.
    Use this form for a workflow that reaches its production job in less than -DelayMinutes.

.PARAMETER Commit
    With -Workflow: the full SHA of the commit to be deployed. For a production scope it must be on master. For
    deploy-promote.yml it is the commit of the stored build (the workflow's artifact_sha input), which can be older
    than the commit the workflow is dispatched on: that is how an earlier build is put back.

.PARAMETER DelayMinutes
    Wait before the grant. Default 5. Below 5 is refused for a production scope.

.PARAMETER MaxMinutes
    Longest time the role is held after the grant. Default 60, maximum 120.

.PARAMETER LogPath
    The coordinator's deploy log (projects/release-coordinator/notes/deploy-log.md). One line is appended when the
    window closes. Required to open a window.

.PARAMETER CloseOnly
    Grants nothing: removes every role assignment the identity holds in the subscriptions of -Scope, whatever its
    age. It also ends a window that another terminal holds open.

.PARAMETER AllowAgent
    Allows a run inside a Claude Code session, without a console. The permission prompt (.claude/settings.json,
    permissions.ask) is then the owner's confirmation. Prefer your own terminal: a stopped agent task is a killed
    process, and leaves the role in place.

.PARAMETER Repository
    owner/name of the GitHub repository.

.EXAMPLE
    .\scripts\deploy\Open-ProdDeployWindow.ps1 -GitHubEnvironment production -ClientId <id> `
        -Scope /subscriptions/<sub>/resourceGroups/<rg> -Role 'Website Contributor' -RunId 123456789 `
        -LogPath projects\release-coordinator\notes\deploy-log.md

.EXAMPLE
    .\scripts\deploy\Open-ProdDeployWindow.ps1 -GitHubEnvironment production -ClientId <id> `
        -Scope /subscriptions/<sub>/resourceGroups/<rg> -CloseOnly
    # After a crash or power loss: remove what was left.

.OUTPUTS
    Exit 0  the watched run succeeded and no role is left (or -CloseOnly / -WhatIf succeeded).
    Exit 1  refused or failed before anything was granted.
    Exit 2  the window was open and is closed again, but the run did not succeed (failure, timeout, Ctrl+C, error).
    Exit 3  the removal could NOT be confirmed: the role may still be in place. Act on it at once. An expired Azure
            sign-in is a common cause, and it stops -CloseOnly too: run az login first.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$GitHubEnvironment,
    [string]$ClientId,
    [string[]]$Scope = @(),
    [ValidateSet('Website Contributor', 'Key Vault Secrets User')]
    [string]$Role = 'Website Contributor',
    [long]$RunId,
    [string]$Workflow,
    [string]$Commit,
    [int]$DelayMinutes = 5,
    [int]$MaxMinutes = 60,
    [string]$LogPath,
    [switch]$CloseOnly,
    [switch]$AllowAgent,
    [string]$Repository = 'spaarke-dev/spaarke'
)

$ErrorActionPreference = 'Stop'

$script:PollSeconds = 15
$script:LateGrantMinutes = 2
$script:ToolTimeoutSeconds = 60
$script:LongestWindowMinutes = 120
$script:WindowMarginMinutes = 15
# A grant that Azure did not confirm, or confirmed more recently than this, can still take effect after a first delete.
$script:SettleSeconds = 30
# This workflow deploys a stored build, so the commit it is dispatched on is not the commit it ships. Its run title
# (run-name in the workflow) carries the target and the build's commit, and the workflow refuses any other build.
$script:PromoteWorkflow = 'deploy-promote.yml'
$script:PromoteTitlePattern = '^Promote to production: artifact ([0-9a-f]{40})$'
# The workflows that also deploy to other targets: the title (run-name) of a run to production.
$script:ProductionTitles = @{ $script:PromoteWorkflow = 'Promote to production:*'; 'deploy-external-spa.yml' = 'Deploy external SPA to prod' }
$script:GuidPattern = '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}'
$script:ConsoleGuardActive = $false

# ---------------------------------------------------------------------------
# Small helpers
# ---------------------------------------------------------------------------

# While a window can be open, lines go to a thread of their own: a text selection in a console holds back everything that
# writes to it, and must not hold back the removal.
function Write-Line([string]$Message, $Color) {
    if ($script:ConsoleGuardActive) { [ProdDeployWindowConsole]::Post($Message, $Color) }
    elseif ($null -ne $Color) { Write-Host $Message -ForegroundColor $Color }
    else { Write-Host $Message }
}

function Write-Info([string]$Message) { Write-Line "  $Message" }
function Write-Good([string]$Message) { Write-Line "  OK    $Message" Green }
function Write-Note([string]$Message) { Write-Line "  NOTE  $Message" Yellow }
function Write-Bad([string]$Message) { Write-Line "  ERROR $Message" Red }

function Get-UtcNow { [DateTime]::UtcNow }

function Test-InteractiveConsole {
    [Environment]::UserInteractive -and -not [Console]::IsInputRedirected
}

# From Enable to Disable, Ctrl+C and Ctrl+Break only set a flag, which the hold reads: neither can stop PowerShell, so
# neither can interrupt the removal. It is a handler for the console's own signal, not a console input mode, because any
# child process can reset that mode.
function Enable-CancelKey {
    if (-not ('ProdDeployWindowConsole' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.Threading;

public static class ProdDeployWindowConsole
{
    static volatile bool cancelRequested;
    static BlockingCollection<Tuple<string, ConsoleColor?>> lines;
    static Thread printer;
    static readonly ConsoleCancelEventHandler Handler = (sender, e) => { e.Cancel = true; cancelRequested = true; };

    public static bool CancelRequested { get { return cancelRequested; } }

    public static void Start()
    {
        cancelRequested = false;
        // Read as input, Ctrl+C would raise no signal. Without a console there is nothing to set.
        try { Console.TreatControlCAsInput = false; } catch (Exception) { }
        Console.CancelKeyPress += Handler;
        var queue = new BlockingCollection<Tuple<string, ConsoleColor?>>();
        lines = queue;
        printer = new Thread(() => Print(queue)) { IsBackground = true };
        printer.Start();
    }

    public static void Post(string text, ConsoleColor? color) { lines.Add(Tuple.Create(text, color)); }

    // Returns when every line is on the screen.
    public static void Stop()
    {
        lines.CompleteAdding();
        printer.Join();
        Console.CancelKeyPress -= Handler;
    }

    static void Print(BlockingCollection<Tuple<string, ConsoleColor?>> queue)
    {
        foreach (var line in queue.GetConsumingEnumerable())
        {
            try
            {
                if (line.Item2.HasValue) { Console.ForegroundColor = line.Item2.Value; }
                Console.WriteLine(line.Item1);
                if (line.Item2.HasValue) { Console.ResetColor(); }
            }
            catch (Exception) { }   // no console left: the removal goes on
        }
    }
}
'@
    }
    [ProdDeployWindowConsole]::Start()
    $script:ConsoleGuardActive = $true
}

function Disable-CancelKey {
    if ($script:ConsoleGuardActive) {
        $script:ConsoleGuardActive = $false
        [ProdDeployWindowConsole]::Stop()
    }
}

function Test-CancelRequested { $script:ConsoleGuardActive -and [ProdDeployWindowConsole]::CancelRequested }

function Wait-Until([DateTime]$Until) {
    while ((Get-UtcNow) -lt $Until) {
        if (Test-CancelRequested) { throw 'Cancelled with Ctrl+C.' }
        Start-Sleep -Seconds 1
    }
}

# Runs az or gh. Never throws on a non-zero exit: the caller decides.
# The child gets no part of this console: Ctrl+C does not reach it, it cannot change the console, and it cannot wait for
# an answer nobody sees. One that hangs is ended after ToolTimeoutSeconds by the wall clock, so also after a sleep.
function Invoke-Tool([string]$Name, [string[]]$Arguments) {
    $file = Get-Command -Name $Name -CommandType Application -All -ErrorAction Stop |
        Where-Object { -not $IsWindows -or $_.Extension -in '.exe', '.cmd', '.bat' } | Select-Object -First 1 -ExpandProperty Source
    if (-not $file) { throw "$Name was not found on PATH." }

    $start = [System.Diagnostics.ProcessStartInfo]::new()
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    if ($file -match '\.(cmd|bat)$') {
        # A batch file is run by cmd.exe, which reads its command line its own way: every argument is quoted, and the two
        # characters that quotes do not make safe are refused.
        foreach ($a in $Arguments) { if ($a -match '["%\r\n]') { throw "An argument for $Name has a character that cannot be passed on safely." } }
        $start.FileName = $env:ComSpec
        $start.Arguments = '/d /s /c "{0}"' -f (@(@($file) + $Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    }
    else {
        $start.FileName = $file
        foreach ($a in $Arguments) { $start.ArgumentList.Add($a) }
    }

    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $process.StandardInput.Close()
        $out = $process.StandardOutput.ReadToEndAsync()
        $err = $process.StandardError.ReadToEndAsync()
        $limit = [DateTime]::UtcNow.AddSeconds($script:ToolTimeoutSeconds)
        while (-not $process.WaitForExit(200)) {
            if ([DateTime]::UtcNow -ge $limit) {
                return [pscustomobject]@{ Code = -1; Out = ''; Err = "$Name did not answer within $script:ToolTimeoutSeconds seconds and was ended." }
            }
        }
        # Bounded as well: a process that $Name left behind can keep the pipes open.
        if (-not [System.Threading.Tasks.Task]::WaitAll(@($out, $err), 5000)) {
            return [pscustomobject]@{ Code = -1; Out = ''; Err = "$Name ended, but its output did not." }
        }
        return [pscustomobject]@{ Code = $process.ExitCode; Out = $out.Result.Trim(); Err = $err.Result.Trim() }
    }
    finally {
        if (-not $process.HasExited) { try { $process.Kill($true) } catch { Write-Verbose "Already ended: $_" } }
        $process.Dispose()
    }
}

function Get-ToolJson([string]$Name, [string[]]$Arguments, [string]$What) {
    $r = Invoke-Tool $Name $Arguments
    if ($r.Code -ne 0) { throw "$What failed: $($r.Err)" }
    if ([string]::IsNullOrWhiteSpace($r.Out)) { return $null }
    return ($r.Out | ConvertFrom-Json)
}

# ---------------------------------------------------------------------------
# Scopes and identity
# ---------------------------------------------------------------------------

# Everything is production unless both names say it is the proof, so a mistyped scope is treated as production.
function Test-ProductionScope([string]$ScopeId, [string]$Environment) {
    $isProof = $Environment -match '^prod-window-proof(-[a-z0-9-]+)?$' -and
        $ScopeId -match '^/subscriptions/[^/]+/resourceGroups/rg-spaarke-window-proof(-[a-z0-9-]+)?(/|$)'
    return -not $isProof
}

function Get-ScopeError([string]$ScopeId, [string]$RoleName) {
    if ($ScopeId -notmatch "^/subscriptions/$script:GuidPattern/resourceGroups/[A-Za-z0-9._()-]+(/providers/[A-Za-z0-9./_-]+)?$") {
        return "Scope '$ScopeId' is not a resource group or a resource inside one. A subscription or management group is refused."
    }
    if ($RoleName -eq 'Key Vault Secrets User' -and $ScopeId -notmatch '/providers/Microsoft\.KeyVault/vaults/[^/]+/secrets/[^/]+$') {
        return "'Key Vault Secrets User' is granted on one secret only (.../vaults/<vault>/secrets/<name>), not on '$ScopeId'."
    }
    return $null
}

function Get-DeployIdentity([string]$AppId, [string]$Repo, [string]$Environment, [switch]$ForClose) {
    $app = Get-ToolJson 'az' @('ad', 'app', 'show', '--id', $AppId, '-o', 'json') 'Reading the app registration'
    $credentials = @(Get-ToolJson 'az' @('ad', 'app', 'federated-credential', 'list', '--id', $AppId, '-o', 'json') 'Reading its federated credentials')

    # This check also keeps the removal step away from any other application if -ClientId is wrong: a shared identity
    # trusts more than one subject.
    $expected = "repo:${Repo}:environment:$Environment"
    $issuer = 'https://token.actions.githubusercontent.com'
    if ($credentials.Count -ne 1 -or $credentials[0].subject -cne $expected -or $credentials[0].issuer -cne $issuer) {
        throw ("'$($app.displayName)' is not the deploy identity for '$Environment': it must trust exactly one subject, " +
            "'$expected'. It trusts: $(@($credentials | ForEach-Object { $_.subject }) -join ', ').")
    }
    # A service principal can carry credentials of its own, which the app registration does not show.
    $principal = Get-ToolJson 'az' @('ad', 'sp', 'show', '--id', $AppId, '-o', 'json') 'Reading the service principal'
    foreach ($holder in @{ Name = 'app registration'; Object = $app }, @{ Name = 'service principal'; Object = $principal }) {
        $stored = @($holder.Object.passwordCredentials | Where-Object { $_ }).Count + @($holder.Object.keyCredentials | Where-Object { $_ }).Count
        if ($stored -gt 0) {
            $message = "The $($holder.Name) of '$($app.displayName)' has $stored client secret(s) or certificate(s). A deploy identity has none: remove them."
            if ($ForClose) { Write-Note $message } else { throw $message }
        }
    }
    [pscustomobject]@{ Name = $app.displayName; ObjectId = $principal.id }
}

# ---------------------------------------------------------------------------
# Role assignments
# ---------------------------------------------------------------------------

function Get-IdentityAssignments([string]$ObjectId, [string[]]$SubscriptionIds) {
    foreach ($sub in $SubscriptionIds) {
        Get-ToolJson 'az' @('role', 'assignment', 'list', '--all', '--assignee-object-id', $ObjectId,
            '--fill-principal-name', 'false', '--subscription', $sub, '-o', 'json') 'Listing role assignments' |
            Where-Object { $_ }
    }
}

# An assignment without a readable creation time counts as recent: refusing is the safe answer.
function Test-RecentAssignment($Assignment) {
    if (-not $Assignment.createdOn) { return $true }
    $created = ([DateTime]$Assignment.createdOn).ToUniversalTime()
    return $created -gt (Get-UtcNow).AddMinutes(-($script:LongestWindowMinutes + $script:WindowMarginMinutes))
}

# Removes everything the identity holds and reads back that nothing is left. KnownIds are deleted first and by id: a
# list taken seconds after a grant may not show them yet, and a list that fails or hangs must not hold back the removal.
# UnsettledIds are the KnownIds whose grant may still have to take effect. Deleting what is not there yet succeeds too, so
# these stay pending until a delete, and the list after it, at least SettleSeconds after the first delete.
function Remove-IdentityAssignments([string]$ObjectId, [string[]]$SubscriptionIds, [string[]]$KnownIds = @(), [string[]]$UnsettledIds = @()) {
    $pending = @($KnownIds | Where-Object { $_ })
    $firstDeletedAt = $null
    $explained = $false
    # The pauses add up to far more than SettleSeconds. Ctrl+C does not shorten them: nothing here reads its flag.
    foreach ($pause in 0, 0, 5, 10, 20, 30, 30) {
        if ($pause) { Start-Sleep -Seconds $pause }
        try {
            $settled = $firstDeletedAt -and (Get-UtcNow) -ge $firstDeletedAt.AddSeconds($script:SettleSeconds)
            $again = @()
            foreach ($id in $pending) {
                $r = Invoke-Tool 'az' @('role', 'assignment', 'delete', '--ids', $id)
                if ($r.Code -ne 0) { $again += $id; Write-Note "Removal refused, will retry: $($r.Err)" }
                elseif (-not $settled -and $UnsettledIds -contains $id) { $again += $id }
            }
            if (-not $firstDeletedAt) { $firstDeletedAt = Get-UtcNow }
            $pending = $again
            if (-not $settled -and -not $explained -and @($UnsettledIds | Where-Object { $_ }).Count -gt 0) {
                $explained = $true
                Write-Note "Azure may still be applying the grant, so the role could appear after this first removal. The removal is repeated for at least $script:SettleSeconds seconds."
                Write-Note 'Ctrl+C does not shorten this. Keep this terminal open until it says CLOSED.'
            }
            $left = @(Get-IdentityAssignments $ObjectId $SubscriptionIds | ForEach-Object { $_.id })
            if ($pending.Count -eq 0 -and $left.Count -eq 0) { return $true }
            $pending = @(@($pending) + $left | Select-Object -Unique)
        }
        catch { Write-Note "Removal not confirmed yet, will retry: $($_.Exception.Message)" }
    }
    return $false
}

function Write-RemovalFailure([string]$Identity, [string[]]$SubscriptionIds, [string]$RetryCommand) {
    Write-Bad '*** THE DEPLOY ROLE MAY STILL BE IN PLACE. The removal could not be confirmed. ***'
    Write-Bad 'First run: az login   (an expired Azure sign-in is a common cause, and it stops the next command too)'
    Write-Bad "Then run : $RetryCommand"
    foreach ($sub in $SubscriptionIds) {
        Write-Bad "Or check by hand: az role assignment list --all --assignee $Identity --subscription $sub -o table"
    }
}

# ---------------------------------------------------------------------------
# The GitHub run
# ---------------------------------------------------------------------------

function Get-WorkflowRun([string]$Repo, [long]$Id) {
    Get-ToolJson 'gh' @('api', "repos/$Repo/actions/runs/$Id") "Reading workflow run $Id"
}

# The commit a run ships.
function Get-ShippedCommit($Run) {
    if ($Run.path -notmatch "/$([regex]::Escape($script:PromoteWorkflow))(@|$)") {
        $title = $script:ProductionTitles[($Run.path -replace '^.*/' -replace '@.*$')]
        if ($title -and $Run.display_title -cnotlike $title) { throw "Run $($Run.id) is not a deployment to production ('$($Run.display_title)')." }
        return $Run.head_sha
    }
    if ($Run.display_title -cmatch $script:PromoteTitlePattern) { return $Matches[1] }
    throw "Run $($Run.id) of $script:PromoteWorkflow is not a promotion to production that names its build ('$($Run.display_title)')."
}

function Find-WorkflowRun([string]$Repo, [string]$File, [string]$Sha, [DateTime]$Since) {
    # A promotion is found by its target, not by its commit, so that one that ships another build is seen too.
    $promote = $File -eq $script:PromoteWorkflow
    $title = $script:ProductionTitles[$File]
    $filter = if ($promote) { 'event=workflow_dispatch' } else { "head_sha=$Sha" }
    $found = Get-ToolJson 'gh' @('api', "repos/$Repo/actions/workflows/$File/runs?$filter&per_page=20") 'Looking for the workflow run'
    @($found.workflow_runs) |
        Where-Object { $_ -and ([DateTime]$_.run_started_at).ToUniversalTime() -ge $Since } |
        Where-Object { -not $title -or $_.display_title -clike $title } |
        Sort-Object { [DateTime]$_.run_started_at } -Descending | Select-Object -First 1
}

# ---------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------

function Invoke-ProdDeployWindow {
    [CmdletBinding(SupportsShouldProcess)]
    param([Parameter(Mandatory)][hashtable]$Options)

    $o = $Options

    # --- Refusals that need no Azure or GitHub call -------------------------------------------------------------
    if ($env:CLAUDECODE -and -not $o.AllowAgent) {
        Write-Bad 'This is a Claude Code session. Only the owner opens a production deploy window. Run the script in your own terminal.'
        return 1
    }
    $problems = @()
    if ($o.GitHubEnvironment -notmatch '^[a-z0-9-]+$') { $problems += '-GitHubEnvironment is required.' }
    if ($o.ClientId -notmatch "^$script:GuidPattern$") { $problems += '-ClientId must be the application (client) id of the deploy identity.' }
    if ($o.Repository -notmatch '^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$') { $problems += '-Repository must be owner/name.' }
    $scopes = @($o.Scope | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('/') } | Select-Object -Unique)
    if ($scopes.Count -eq 0) { $problems += '-Scope is required.' }
    foreach ($s in $scopes) {
        $scopeRole = if ($o.CloseOnly) { '' } else { $o.Role }
        $scopeError = Get-ScopeError $s $scopeRole
        if ($scopeError) { $problems += $scopeError }
    }
    $isProduction = @($scopes | Where-Object { Test-ProductionScope $_ $o.GitHubEnvironment }).Count -gt 0
    $byRun = $o.RunId -gt 0
    if (-not $o.CloseOnly) {
        if ($o.DelayMinutes -lt 0 -or ($isProduction -and $o.DelayMinutes -lt 5)) {
            $problems += '-DelayMinutes must be at least 5 for a production scope.'
        }
        if ($o.MaxMinutes -lt 1 -or $o.MaxMinutes -gt $script:LongestWindowMinutes) { $problems += "-MaxMinutes must be between 1 and $script:LongestWindowMinutes." }
        if ($byRun -eq [bool]($o.Workflow -or $o.Commit)) { $problems += 'Pass either -RunId, or -Workflow with -Commit.' }
        elseif (-not $byRun) {
            if ($o.Workflow -notmatch '^[A-Za-z0-9._-]+\.ya?ml$') { $problems += '-Workflow must be a workflow file name.' }
            if ($o.Commit -notmatch '^[0-9a-f]{40}$') { $problems += '-Commit must be a full 40-character SHA.' }
        }
        if (-not $o.LogPath) { $problems += '-LogPath is required: the coordinator''s deploy log.' }
        if (-not $o.AllowAgent -and -not $WhatIfPreference -and -not (Test-InteractiveConsole)) {
            $problems += 'No interactive console. Run the script in your own terminal.'
        }
    }
    if ($problems.Count -gt 0) {
        foreach ($p in $problems) { Write-Bad $p }
        return 1
    }

    $subscriptions = @($scopes | ForEach-Object { ($_ -split '/')[2].ToLowerInvariant() } | Select-Object -Unique)
    $scopeNames = @($scopes | ForEach-Object { ($_ -split '/', 5)[4] }) -join ', '
    $retry = "./scripts/deploy/Open-ProdDeployWindow.ps1 -CloseOnly -GitHubEnvironment $($o.GitHubEnvironment) -ClientId $($o.ClientId) -Scope $(@($scopes | ForEach-Object { "'$_'" }) -join ',')"

    # --- Read, show, and refuse on what is read ------------------------------------------------------------------
    $openedAt = $null
    $runHead = $null
    try {
        $identity = Get-DeployIdentity $o.ClientId $o.Repository $o.GitHubEnvironment -ForClose:$o.CloseOnly
        $left = @(Get-IdentityAssignments $identity.ObjectId $subscriptions)

        if (-not $o.CloseOnly) {
            $sha = $o.Commit
            $what = $o.Workflow
            if ($byRun) {
                $run = Get-WorkflowRun $o.Repository $o.RunId
                if ($run.status -eq 'completed') { throw "Run $($o.RunId) is already completed ($($run.conclusion)). Nothing to open a window for." }
                $runHead = $run.head_sha
                $sha = Get-ShippedCommit $run
                $what = "$($run.path) run $($run.id)"
            }
            if ($isProduction) {
                foreach ($c in @($sha, $runHead) | Where-Object { $_ } | Select-Object -Unique) {
                    $compare = Get-ToolJson 'gh' @('api', "repos/$($o.Repository)/compare/$c...refs/heads/master") 'Checking that the commit is on master'
                    if ($compare.status -notin 'ahead', 'identical') { throw "Commit $c is not on master. A production deploy uses a commit that is on master." }
                }
            }
            $commitInfo = Get-ToolJson 'gh' @('api', "repos/$($o.Repository)/commits/$sha") 'Reading the commit'

            # Checked now, so that a wrong path is not found after the window has closed. Creates nothing.
            $logFull = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($o.LogPath)
            if (-not (Test-Path -LiteralPath (Split-Path -Parent $logFull) -PathType Container)) { throw "The folder of -LogPath does not exist: $logFull" }

            $recent = @($left | Where-Object { Test-RecentAssignment $_ })
            if ($recent.Count -gt 0) {
                foreach ($a in $recent) { Write-Note "Role in place: $($a.roleDefinitionName) on $($a.scope), created $($a.createdOn)" }
                throw ("Another window may be open for this identity, so nothing was changed. If no other window is open (a crash, a closed terminal), " +
                    "remove the role first: $retry")
            }

            Write-Host ''
            Write-Host 'PRODUCTION DEPLOY WINDOW' -ForegroundColor Cyan
            Write-Info "Deploys     : $what"
            if ($byRun) { Write-Info "Run         : $($run.html_url) (started by $($run.actor.login), ref $($run.head_branch))" }
            Write-Info "Ships commit: $sha$(if ($runHead -and $runHead -cne $sha) { " (a stored build; the workflow runs from $runHead)" })"
            Write-Info "              $(($commitInfo.commit.message -split "`n")[0]) ($($commitInfo.commit.author.name), $($commitInfo.commit.author.date))"
            Write-Info "Identity    : $($identity.Name), GitHub environment '$($o.GitHubEnvironment)'"
            Write-Info "Role        : $($o.Role)"
            foreach ($s in $scopes) { Write-Info "On          : $s$(if (Test-ProductionScope $s $o.GitHubEnvironment) { '  [PRODUCTION]' } else { '  [proof]' })" }
            foreach ($a in $left) { Write-Info "Leftover    : $($a.roleDefinitionName) on $($a.scope) from $($a.createdOn) is removed first" }
            Write-Info "Timing      : wait $($o.DelayMinutes) min, then open for at most $($o.MaxMinutes) min"
            Write-Host ''
        }
    }
    catch {
        Write-Bad $_.Exception.Message
        # Nothing was removed, and nobody asks for -CloseOnly unless a role may be in place.
        if ($o.CloseOnly) { Write-RemovalFailure $o.ClientId $subscriptions $retry; return 3 }
        return 1
    }

    if (-not $o.CloseOnly -and -not $o.AllowAgent -and -not $WhatIfPreference) {
        $answer = Read-Host "Type the first 7 characters of the commit ($($sha.Substring(0, 7))) to start the $($o.DelayMinutes)-minute wait"
        if ("$answer".Trim() -cne $sha.Substring(0, 7)) { Write-Bad 'Not confirmed. Nothing was changed.'; return 1 }
    }

    # --- Leftovers from a crashed window -------------------------------------------------------------------------
    if ($left.Count -gt 0) {
        foreach ($a in $left) { Write-Note "Role left in place: $($a.roleDefinitionName) on $($a.scope)" }
        if ($PSCmdlet.ShouldProcess("$($left.Count) role assignment(s) of $($identity.Name)", 'Remove')) {
            # -CloseOnly is the way out of a bad state, so it goes on without this protection if it must.
            try { Enable-CancelKey } catch { Write-Note "Ctrl+C is not held back during the removal: $($_.Exception.Message)" }
            try {
                $cleared = Remove-IdentityAssignments $identity.ObjectId $subscriptions
                $cancelled = Test-CancelRequested
                if ($cleared) { Write-Good 'The leftover role assignments are removed.' }
                else { Write-RemovalFailure $o.ClientId $subscriptions $retry }
            }
            finally { Disable-CancelKey }
            if (-not $cleared) { return 3 }
            if ($cancelled -and -not $o.CloseOnly) { Write-Bad 'Cancelled with Ctrl+C. Nothing was granted.'; return 1 }
        }
    }
    if ($o.CloseOnly) {
        if ($left.Count -eq 0) { Write-Good "No window is open: $($identity.Name) holds no role in the subscription(s) of -Scope." }
        return 0
    }
    if (-not $PSCmdlet.ShouldProcess($scopeNames, "Grant '$($o.Role)' to $($identity.Name) for at most $($o.MaxMinutes) minutes")) { return 0 }

    # --- Wait, grant, hold, remove -------------------------------------------------------------------------------
    $known = [System.Collections.Generic.List[string]]::new()
    $confirmedAt = @{}   # id -> when Azure confirmed the grant
    $outcome = 'interrupted'
    $removed = $true
    $stoppedBy = $null
    $startedAt = Get-UtcNow
    $watched = if ($byRun) { [long]$o.RunId } else { 0 }
    $plannedAt = $startedAt.AddMinutes($o.DelayMinutes)
    Enable-CancelKey
    try {
        Write-Info "Waiting until $($plannedAt.ToLocalTime().ToString('HH:mm:ss')). Ctrl+C cancels; nothing is granted yet."
        Wait-Until $plannedAt

        if ($byRun) {
            $run = Get-WorkflowRun $o.Repository $watched
            if ($run.status -eq 'completed') { throw "Run $watched completed during the wait ($($run.conclusion)). Nothing was granted." }
            if ($run.head_sha -cne $runHead) { throw "Run $watched is no longer on commit $runHead. Nothing was granted." }
        }
        # A window opened by another terminal during the wait: its closing would also remove this one's role.
        if (@(Get-IdentityAssignments $identity.ObjectId $subscriptions).Count -gt 0) {
            throw 'Another window was opened for this identity during the wait. Nothing was granted.'
        }

        foreach ($s in $scopes) {
            # Read just before the grant, so that a sleep at any moment since the confirmation is seen.
            $grantAt = Get-UtcNow
            if ($grantAt -gt $plannedAt.AddMinutes($script:LateGrantMinutes)) {
                throw "It is more than $script:LateGrantMinutes minutes past the planned moment (the machine may have slept). No further role was granted: start again."
            }
            if (Test-CancelRequested) { throw 'Cancelled with Ctrl+C.' }
            $name = [guid]::NewGuid().ToString()
            $assignmentId = "$s/providers/Microsoft.Authorization/roleAssignments/$name"
            # Recorded before the call: if the call is interrupted, the removal still knows the id.
            $known.Add($assignmentId)
            $r = Invoke-Tool 'az' @('role', 'assignment', 'create', '--name', $name, '--assignee-object-id', $identity.ObjectId,
                '--assignee-principal-type', 'ServicePrincipal', '--role', $o.Role, '--scope', $s, '-o', 'none')
            if ($r.Code -ne 0) {
                # A refusal by Azure proves nothing was created. Any other error does not, so the id stays on the list.
                if ($r.Err -match 'AuthorizationFailed|does not have authorization') { [void]$known.Remove($assignmentId) }
                throw "Azure did not grant the role on ${s}: $($r.Err)"
            }
            $confirmedAt[$assignmentId] = Get-UtcNow
            if (-not $openedAt) { $openedAt = $grantAt }   # the limit counts from before the call
        }

        $deadline = $openedAt.AddMinutes($o.MaxMinutes)
        Write-Good "The window is OPEN until $($deadline.ToLocalTime().ToString('HH:mm:ss')) at the latest. Keep this terminal open. Ctrl+C closes the window."
        if ($watched) {
            Write-Info 'Azure can take a few minutes to apply the role. If the production job is refused, the run ends and this window closes with it:'
            Write-Info 'open a new window with -Workflow and -Commit instead of -RunId, and re-run the failed jobs while that one is open.'
        }
        elseif ($o.Workflow -eq $script:PromoteWorkflow) {
            Write-Info "Wait about 2 minutes, then: gh workflow run $($o.Workflow) --ref master -f target_environment=production -f artifact_sha=$sha"
        }
        else { Write-Info "Wait about 2 minutes, then dispatch $($o.Workflow) on commit $sha, or re-run its failed jobs." }
        Write-Info 'Closing takes up to a minute, or two right after the grant. Wait for CLOSED before you close this terminal.'

        while ((Get-UtcNow) -lt $deadline) {
            $wrongBuild = $null
            try {
                if (-not $watched) {
                    $run = Find-WorkflowRun $o.Repository $o.Workflow $sha $startedAt
                    if ($run -and $o.Workflow -eq $script:PromoteWorkflow -and $run.display_title -cne "Promote to production: artifact $sha") {
                        $wrongBuild = "Run $($run.id) does not ship commit $sha ('$($run.display_title)'). It may have deployed already: check production."
                    }
                    elseif ($run) { $watched = [long]$run.id; Write-Info "Watching run $watched : $($run.html_url)" }
                }
                # Not after the limit: a machine that slept through it closes first and asks nothing more.
                if ($watched -and (Get-UtcNow) -lt $deadline) {
                    $run = Get-WorkflowRun $o.Repository $watched
                    if ($run.status -eq 'completed') { $outcome = "$($run.conclusion)"; break }
                }
            }
            catch { Write-Note "GitHub did not answer, will ask again: $($_.Exception.Message)" }
            if ($wrongBuild) { throw $wrongBuild }
            $next = (Get-UtcNow).AddSeconds($script:PollSeconds)
            Wait-Until $(if ($next -lt $deadline) { $next } else { $deadline })
        }
        if ($outcome -eq 'interrupted') { $outcome = 'timeout' }
    }
    catch {
        $outcome = if ($_.Exception.Message -like 'Cancelled*') { 'cancelled' } else { 'error' }
        $stoppedBy = $_.Exception.Message   # shown after the removal
    }
    finally {
        # Runs on every way out: end, error, timeout, Ctrl+C. Everything that must happen is in here, because
        # nothing after a finally block runs when PowerShell itself is stopping. The removal comes first.
        if ($known.Count -gt 0) {
            $settledBefore = (Get-UtcNow).AddSeconds(-$script:SettleSeconds)
            $unsettled = @($known | Where-Object { -not $confirmedAt[$_] -or $confirmedAt[$_] -gt $settledBefore })
            $removed = Remove-IdentityAssignments $identity.ObjectId $subscriptions $known.ToArray() $unsettled
            $closedAt = Get-UtcNow
            if ($stoppedBy) { Write-Bad $stoppedBy }
            if ($removed) { Write-Good 'The window is CLOSED: the identity holds no role assignment. Azure can take a few minutes to apply it everywhere.' }
            else { Write-RemovalFailure $o.ClientId $subscriptions $retry }

            $state = if ($removed) { 'role removed' } else { 'ROLE REMOVAL NOT CONFIRMED' }
            $opened = if ($openedAt) { $openedAt.ToString('yyyy-MM-ddTHH:mm:ssZ') } else { 'not confirmed' }
            $line = "- Production window ($($o.GitHubEnvironment)): opened $opened, closed $($closedAt.ToString('yyyy-MM-ddTHH:mm:ssZ')); " +
                "$what, commit $($sha.Substring(0, 10))$(if (-not $byRun) { ", run $(if ($watched) { $watched } else { 'none seen' })" }); " +
                "'$($o.Role)' on $scopeNames; result: $outcome; $state"
            try { Add-Content -LiteralPath $logFull -Value $line -Encoding utf8 }
            catch { Write-Bad "The deploy log could not be written. Add this line by hand: $line" }
        }
        elseif ($stoppedBy) { Write-Bad $stoppedBy }
        Disable-CancelKey
    }

    if (-not $removed) { return 3 }
    if ($known.Count -eq 0) { return 1 }
    if ($outcome -eq 'success') { Write-Good "Run $watched succeeded."; return 0 }
    Write-Bad "The run did not succeed: $outcome."
    return 2
}

# Dot-sourced by the tests: define the functions, run nothing.
if ($MyInvocation.InvocationName -eq '.') { return }

$result = Invoke-ProdDeployWindow -Options @{
    GitHubEnvironment = $GitHubEnvironment
    ClientId          = $ClientId
    Scope             = $Scope
    Role              = $Role
    RunId             = $RunId
    Workflow          = $Workflow
    Commit            = $Commit
    DelayMinutes      = $DelayMinutes
    MaxMinutes        = $MaxMinutes
    LogPath           = $LogPath
    CloseOnly         = [bool]$CloseOnly
    AllowAgent        = [bool]$AllowAgent
    Repository        = $Repository
}
exit $result
