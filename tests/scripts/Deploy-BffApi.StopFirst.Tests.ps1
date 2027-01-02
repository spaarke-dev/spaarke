# Deploy-BffApi.ps1 -StopFirst: the old and the new version never run at the same time, and a failure after the stop
# leaves the app stopped (must-fire and must-not-fire controls).
# Run: Invoke-Pester -Path tests/scripts/Deploy-BffApi.StopFirst.Tests.ps1 (Pester 5; CI pins 5.7.1).
# The script runs from a copy in TestDrive with az, the web requests and Start-Sleep replaced: no Azure, no network, no build.

BeforeAll {
    $root = Join-Path $TestDrive 'repo'
    foreach ($dir in 'scripts/common', 'config', 'deploy/api-publish', 'empty-publish') {
        New-Item -ItemType Directory -Path (Join-Path $root $dir) -Force | Out-Null
    }
    $source = Join-Path $PSScriptRoot '..' '..'
    Copy-Item (Join-Path $source 'scripts/Deploy-BffApi.ps1') (Join-Path $root 'scripts')
    Copy-Item (Join-Path $source 'scripts/common/SpeAdminOperatorMarker.ps1') (Join-Path $root 'scripts/common')
    Set-Content (Join-Path $root 'config/environments.json') '{"environments":{"dev":{"requiredCorsOrigins":[]},"production":{"requiredCorsOrigins":[]}}}'
    foreach ($f in 'Sprk.Bff.Api.dll', 'Spaarke.Core.dll', 'web.config') { Set-Content (Join-Path $root "deploy/api-publish/$f") "new $f" }
    Set-Content (Join-Path $root 'empty-publish/readme.txt') 'no api here'
    $script:Root = $root
    $script:Copy = Join-Path $root 'scripts/Deploy-BffApi.ps1'

    # The fake app: a state, a folder of files, and one log line per az call that also names the state at that moment.
    $script:Harness = Join-Path $TestDrive 'harness.ps1'
    Set-Content -Path $script:Harness -Value @'
param([string]$Script, [string]$Publish, [string]$Fault)
$global:State = if ($Fault -eq 'already-stopped') { 'Stopped' } else { 'Running' }
$global:Fault = $Fault
$global:Publish = $Publish
$global:Deployed = $false
$global:Polls = 0
# The platform's log of machine m1, as seen on dev: a restart ends the old container (aaa) AFTER the new one (bbb) has started,
# so the log of the running app ends with "stopped". One line holds a start command that must never be shown.
function global:Get-FakeLog([string]$Name) {
    $f = $global:Fault
    if ($Name -like '*_m2_*') {
        '2026-01-02T01:00:00.0Z Starting container: mm2_app.'
        if ($f -ne 'second-machine-runs' -and $global:State -eq 'Stopped') { '2026-01-02T09:00:00.0Z Stopping container: mm2_app.'; '2026-01-02T09:00:05.0Z Site: app stopped.' }
        return
    }
    if ($Name -like '2026_01_01*') { '2026-01-01T01:00:00.0Z Starting container: aaa_app.'; return }
    '2026-01-02T01:00:00.0Z docker run -e KEY=SECRET-VALUE app'
    if ($f -notlike 'old-start-gone*') { '2026-01-02T01:00:01.0Z Starting container: bbb_app.' }
    if ($f -eq 'stale-container') { '2026-01-02T01:00:01.0Z Starting container: zzz_app.' }
    '2026-01-02T01:00:20.0Z Stopping container: aaa_app.'
    '2026-01-02T01:00:25.0Z Container is terminated. Total time elapsed: 5191 ms.'
    '2026-01-02T01:00:26.0Z Site: app stopped.'
    if ($global:State -ne 'Stopped' -or $f -in 'never-ends', 'old-start-gone-no-end') { return }
    if ($f -eq 'ends-late' -and $global:Polls -lt 4) { return }
    '2026-01-02T09:00:00.0Z Stopping container: bbb_app.'
    if ($f -eq 'still-ending') { return }
    '2026-01-02T09:00:05.0Z Site: app stopped.'
    if ($f -eq 'starts-again' -or ($f -eq 'deploy-starts-container' -and $global:Deployed)) { '2026-01-02T09:01:00.0Z Starting container: ccc_app.' }
}
function global:az {
    $global:LASTEXITCODE = 0
    $line = $args -join ' '
    Write-Host "AZ[$global:State]> $line"
    switch -Regex ($line) {
        '^webapp deployment slot list' {
            switch ($global:Fault) {
                'slot-running' { '[{"name":"staging","state":"Running"},{"name":"old","state":"Stopped"}]' }
                'slot-stopped' { '[{"name":"staging","state":"Stopped"}]' }
                'slot-unread' { $global:LASTEXITCODE = 1 }
                default { '[]' }
            }
        }
        '^webapp stop' { if ($global:Fault -eq 'stop-fails') { $global:LASTEXITCODE = 1 } elseif ($global:Fault -ne 'stop-ignored') { $global:State = 'Stopped' } }
        '^webapp start' { if ($global:Fault -eq 'start-fails') { $global:LASTEXITCODE = 1 } else { $global:State = 'Running' } }
        '^webapp list-instances' { switch ($global:Fault) { 'instances-unread' { $global:LASTEXITCODE = 1 } 'second-machine' { '[{"name":"1"},{"name":"2"}]' } 'second-machine-runs' { '[{"name":"1"},{"name":"2"}]' } default { '[{"name":"1"}]' } } }
        '^webapp show' { if ($global:Fault -eq 'state-unread' -or ($global:Fault -eq 'state-unread-later' -and $global:State -eq 'Stopped')) { $global:LASTEXITCODE = 3 } else { $global:State } }
        '^webapp deploy ' {
            if ($global:Fault -eq 'deploy-fails') { $global:LASTEXITCODE = 1; 'boom' } else { $global:Deployed = $true }
            if ($global:Fault -eq 'deploy-starts') { $global:State = 'Running' }
        }
        '^account get-access-token' { if ($global:Fault -eq 'no-token' -or ($global:Fault -eq 'no-token-later' -and $global:Deployed)) { $global:LASTEXITCODE = 1 } else { 'token' } }
        'appsettings list' { '[]' }
    }
}
function global:Read-Host { param($Prompt) Write-Host "ASK $Prompt"; if ($global:Fault -eq 'answer-no') { 'N' } else { 'y' } }
function global:Start-Sleep { param([int]$Seconds) Write-Host "SLEEP $Seconds" }
function global:Invoke-WebRequest {
    param($Uri, $Headers, $OutFile, [switch]$UseBasicParsing, $Method, $InFile, $ContentType)
    if ($Method -eq 'Post') { Write-Host "KUDU-DEPLOY[$global:State]"; $global:Deployed = $true; return }
    if ("$Uri" -like '*/api/vfs/LogFiles/*') {
        $name = "$Uri".Split('/')[-1]
        if ($global:Fault -eq 'logs-unread' -or ($global:Fault -eq 'logs-unread-later' -and $global:State -eq 'Stopped')) { throw '503' }
        if ($name) { Set-Content $OutFile @(Get-FakeLog $name); return }
        Write-Host "LOGS[$global:State]"
        if ($global:State -eq 'Stopped') { $global:Polls++ }
        $files = @('2026_01_01_m1_docker.log', '2026_01_02_m1_docker.log', '2026_01_02_m1_default_docker.log', '2026_01_02_m1_default_scm_docker.log', 'kudu')
        if ($global:Fault -like 'second-machine*') { $files += '2026_01_02_m2_docker.log' }
        if ($global:Fault -eq 'no-logs') { $files = @('kudu') }
        Set-Content $OutFile (ConvertTo-Json @($files | ForEach-Object { @{ name = $_ } }))
        return
    }
    $name = "$Uri".Split('/')[-1]
    Write-Host "FETCH[$global:State] $name"
    if ($global:Fault -eq 'fetch-fails') { throw 'no answer' }
    if ($global:Deployed -and -not ($global:Fault -eq 'old-file' -and $name -eq 'Spaarke.Core.dll')) { Copy-Item (Join-Path $global:Publish $name) $OutFile -Force }
    else { Set-Content $OutFile 'old' }
}
function global:Invoke-RestMethod { param($Uri) Write-Host "HEALTH[$global:State]"; if ($global:Fault -eq 'unhealthy') { throw 'down' }; if ($global:Fault -eq 'degraded') { 'Degraded' } else { 'Healthy' } }
Invoke-Expression "& '$Script' -SkipBuild -MaxHealthCheckRetries 3 $env:STOPFIRST_TEST_ARGS"
exit $LASTEXITCODE
'@

    function Invoke-Deploy([string]$Arguments, [string]$Fault = 'none') {
        # By environment variable: pwsh -File reads an argument like "-X 'C:\path'" as a parameter with a colon value.
        $env:STOPFIRST_TEST_ARGS = $Arguments
        $out = & pwsh -NoProfile -NonInteractive -File $script:Harness -Script $script:Copy `
            -Publish (Join-Path $script:Root 'deploy/api-publish') -Fault $Fault 2>&1
        ($out -join "`n") | Should -Not -Match 'SECRET-VALUE'
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = (($out | ForEach-Object { "$_" }) -join "`n") }
    }
    $script:Stop = 'AZ\[\w+\]> webapp stop'
    $script:Start = 'AZ\[\w+\]> webapp start'
    $script:Deploy = 'AZ\[\w+\]> webapp deploy '
}

Describe 'Deploy-BffApi -StopFirst' {
    It 'stops, waits, deploys and checks while stopped, then starts and asks for health' {
        $r = Invoke-Deploy '-StopFirst'
        $r.Code | Should -Be 0 -Because $r.Output
        $r.Output | Should -Match '(?s)LOGS\[Running\].*AZ\[Running\]> webapp stop.*SLEEP 30.*LOGS\[Stopped\].*AZ\[Stopped\]> webapp deploy .*--track-status false --restart false.*LOGS\[Stopped\].*FETCH\[Stopped\] .*AZ\[Stopped\]> webapp start.*HEALTH\[Running\]'
        $r.Output | Should -Not -Match 'FETCH\[Running\]'
        [regex]::Matches($r.Output, $script:Start).Count | Should -Be 1
        [regex]::Matches($r.Output, 'FETCH').Count | Should -Be 3
        $r.Output | Should -Match 'Down for \d+ s'
    }
    It 'accepts <Fault>' -ForEach @(@{ Fault = 'already-stopped' }, @{ Fault = 'slot-stopped' }, @{ Fault = 'second-machine' }, @{ Fault = 'old-start-gone' }, @{ Fault = 'ends-late' }) {
        (Invoke-Deploy '-StopFirst' $Fault).Code | Should -Be 0
    }
    It 'takes the wait from -StopWaitSeconds' {
        (Invoke-Deploy '-StopFirst -StopWaitSeconds 77').Output | Should -Match 'SLEEP 77'
    }
    It 'asks in production before it touches anything, and names the downtime' {
        $r = Invoke-Deploy '-StopFirst -Environment production -ResourceGroupName rg-x -AppServiceName app-x'
        $r.Code | Should -Be 0 -Because $r.Output
        $r.Output | Should -Match '(?s)DOWN for the whole step.*ASK .*webapp stop'
        $r.Output | Should -Not -Match '(?s)AZ\[.*ASK '
    }
    It 'changes nothing in production when the answer is no' {
        $r = Invoke-Deploy '-StopFirst -Environment production -ResourceGroupName rg-x -AppServiceName app-x' 'answer-no'
        $r.Output | Should -Match 'cancelled'
        $r.Output | Should -Not -Match 'AZ\['
    }

    It 'runs -BeforeStop once, after every other check and right before the stop' {
        $hook = Join-Path $script:Root 'hook-yes.ps1'; Set-Content $hook "Write-Host 'HOOK'; exit 0"
        $r = Invoke-Deploy "-StopFirst -BeforeStop '$hook'"
        $r.Code | Should -Be 0 -Because $r.Output
        [regex]::Matches($r.Output, '(?m)^HOOK').Count | Should -Be 1
        $r.Output | Should -Match '(?s)LOGS\[Running\].*\nHOOK\s+Stopping [^\n]*\nAZ\[Running\]> webapp stop'
    }
    It 'runs a -BeforeStop given by its bare file name' {
        Set-Content (Join-Path $script:Root 'hook-bare.ps1') "Write-Host 'HOOK'; exit 0"
        Push-Location $script:Root
        try { $r = Invoke-Deploy '-StopFirst -BeforeStop hook-bare.ps1' } finally { Pop-Location }
        $r.Code | Should -Be 0 -Because $r.Output
        [regex]::Matches($r.Output, '(?m)^HOOK').Count | Should -Be 1
    }
    It 'neither stops nor deploys when -BeforeStop <Why>' -ForEach @(
        @{ Why = 'says no'; Body = 'exit 3'; Message = 'said no \(exit 3\)' }
        @{ Why = 'throws'; Body = "throw 'busy'"; Message = '-BeforeStop failed: busy' }
        @{ Why = 'is no file'; Body = $null; Message = 'needs -StopFirst and the path' }
    ) {
        $hook = Join-Path $script:Root "hook-$($Why -replace ' ', '-').ps1"; if ($Body) { Set-Content $hook $Body }
        $r = Invoke-Deploy "-StopFirst -BeforeStop '$hook'"
        $r.Code | Should -Not -Be 0
        ($r.Output -replace '\s+', ' ') | Should -Match $Message
        $r.Output | Should -Not -Match $script:Stop
        $r.Output | Should -Not -Match $script:Deploy
    }
    It 'refuses -BeforeStop without -StopFirst' {
        $hook = Join-Path $script:Root 'hook-alone.ps1'; Set-Content $hook 'exit 0'
        $r = Invoke-Deploy "-BeforeStop '$hook'"
        $r.Code | Should -Be 2
        $r.Output | Should -Not -Match 'AZ\['
    }

    It 'refuses before it stops anything: <Why>' -ForEach @(
        @{ Why = 'another slot runs'; Arguments = '-StopFirst'; Fault = 'slot-running'; Message = 'not stopped on .*: staging\.' }
        @{ Why = 'the slots cannot be read'; Arguments = '-StopFirst'; Fault = 'slot-unread'; Message = 'Could not read the slots' }
        @{ Why = 'the container logs cannot be read'; Arguments = '-StopFirst'; Fault = 'logs-unread'; Message = 'logs cannot be read \(503\)' }
        @{ Why = 'there is no access token'; Arguments = '-StopFirst'; Fault = 'no-token'; Message = 'no access token' }
        @{ Why = 'the state cannot be read'; Arguments = '-StopFirst'; Fault = 'state-unread'; Message = 'the state of .* cannot be read' }
        @{ Why = 'the instances cannot be read'; Arguments = '-StopFirst'; Fault = 'instances-unread'; Message = 'instances of .* cannot be read' }
        @{ Why = 'the logs show more containers than instances'; Arguments = '-StopFirst'; Fault = 'stale-container'; Message = '2 running container\(s\) for 1 instance' }
        @{ Why = 'the package has no API'; Arguments = '-StopFirst -PublishPath EMPTY'; Fault = 'none'; Message = 'holds no Sprk.Bff.Api.dll' }
        @{ Why = 'a slot deploy is asked for too'; Arguments = '-StopFirst -UseSlotDeploy'; Fault = 'none'; Message = 'exclude each other' }
    ) {
        $r = Invoke-Deploy ($Arguments -replace 'EMPTY', "'$(Join-Path $script:Root 'empty-publish')'") $Fault
        $r.Code | Should -Not -Be 0
        ($r.Output -replace '\s+', ' ') | Should -Match $Message
        $r.Output | Should -Not -Match $script:Stop
        $r.Output | Should -Not -Match $script:Deploy
        $r.Output | Should -Not -Match 'appsettings'   # nothing at all was changed, the operator marker included
    }

    It 'does not deploy, and leaves the app stopped, when the logs do not prove its end: <Fault>' -ForEach @(
        @{ Fault = 'never-ends' }, @{ Fault = 'still-ending' }, @{ Fault = 'starts-again' }, @{ Fault = 'second-machine-runs' }
        @{ Fault = 'old-start-gone-no-end' }, @{ Fault = 'logs-unread-later' }
    ) {
        $r = Invoke-Deploy '-StopFirst' $Fault
        $r.Code | Should -Be 1
        $r.Output | Should -Match 'do not prove that the app has ended'
        $r.Output | Should -Match 'is STOPPED and was left that way'
        [regex]::Matches($r.Output, 'SLEEP 10').Count | Should -Be 18   # asked again for 3 minutes
        $r.Output | Should -Not -Match $script:Deploy
        $r.Output | Should -Not -Match $script:Start
    }
    It 'does not start the app when a container came up during the deploy' {
        $r = Invoke-Deploy '-StopFirst' 'deploy-starts-container'
        $r.Code | Should -Be 1
        $r.Output | Should -Match $script:Deploy
        $r.Output | Should -Match 'do not prove that the app has ended'
        $r.Output | Should -Not -Match 'FETCH'
        $r.Output | Should -Not -Match $script:Start
    }
    It 'does not deploy when there are no container logs at all' {
        # Running app: no log yet is no reason to refuse before the stop, but it is no proof after it either.
        $r = Invoke-Deploy '-StopFirst' 'no-logs'
        $r.Code | Should -Be 1
        $r.Output | Should -Match 'no log says that the app.s container has ended'
        $r.Output | Should -Not -Match $script:Deploy
    }

    It 'leaves the app stopped and says so: <Fault>' -ForEach @(
        @{ Fault = 'deploy-fails' }, @{ Fault = 'old-file' }, @{ Fault = 'fetch-fails' }, @{ Fault = 'no-token-later' }
    ) {
        $r = Invoke-Deploy '-StopFirst' $Fault
        $r.Code | Should -Be 1
        $r.Output | Should -Match 'is STOPPED and was left that way'
        $r.Output | Should -Not -Match $script:Start
        $r.Output | Should -Not -Match 'KUDU-DEPLOY'
    }
    It 'does not deploy when the app does not read Stopped, and does not claim that it is: <Fault>' -ForEach @(
        @{ Fault = 'stop-fails' }, @{ Fault = 'stop-ignored' }, @{ Fault = 'state-unread-later' }
    ) {
        $r = Invoke-Deploy '-StopFirst' $Fault
        $r.Code | Should -Be 1
        $r.Output | Should -Not -Match $script:Deploy
        $r.Output | Should -Match 'NOT stopped'
        $r.Output | Should -Not -Match 'left that way'
    }
    It 'fails when the deploy itself started the app' {
        $r = Invoke-Deploy '-StopFirst' 'deploy-starts'
        $r.Code | Should -Be 1
        $r.Output | Should -Match "'Running' after the deploy"
        $r.Output | Should -Match 'NOT stopped'
    }
    It 'fails on a start that fails' {
        $r = Invoke-Deploy '-StopFirst' 'start-fails'
        $r.Code | Should -Be 1
        $r.Output | Should -Match 'START FAILED'
    }
    It 'fails, after the given tries, on an app that is <Fault>' -ForEach @(@{ Fault = 'unhealthy' }, @{ Fault = 'degraded' }) {
        $r = Invoke-Deploy '-StopFirst' $Fault
        $r.Code | Should -Be 1
        [regex]::Matches($r.Output, 'HEALTH').Count | Should -Be 3
        $r.Output | Should -Match 'nothing was rolled back'
    }
}

Describe 'Deploy-BffApi without -StopFirst is unchanged' {
    It 'deploys the running app and neither stops nor starts it' {
        $r = Invoke-Deploy ''
        $r.Code | Should -Be 0 -Because $r.Output
        $r.Output | Should -Match 'AZ\[Running\]> webapp deploy '
        $r.Output | Should -Not -Match '--track-status|--restart'
        $r.Output | Should -Not -Match 'LOGS'
        $r.Output | Should -Not -Match $script:Stop
        $r.Output | Should -Not -Match 'slot list'
    }
    It 'still recovers by itself when the deploy fails' {
        $r = Invoke-Deploy '' 'deploy-fails'
        $r.Output | Should -Match '(?s)webapp stop.*KUDU-DEPLOY\[Stopped\].*webapp start'
    }
}
