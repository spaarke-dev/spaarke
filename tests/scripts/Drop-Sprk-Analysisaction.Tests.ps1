# tests/scripts/Drop-Sprk-Analysisaction.Tests.ps1
# ---------------------------------------------------------------------------
# scripts/dataverse/Drop-Sprk-Analysisaction-Actiontypeid.ps1 and -Executoractiontype.ps1 against a fake Dataverse: az,
# Invoke-WebRequest and Invoke-RestMethod are replaced in this session, no network. A call the fake does not know is recorded and
# throws. They prove: a dry run unless -Apply (no switch and -DryRun write nothing and say so); -Apply deletes and publishes;
# -Apply with -DryRun is refused (exit 2) and an unknown switch stops the script, both before any call.
#
# Pester 3.4 under pwsh 7:  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Drop-Sprk-Analysisaction.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptFolder = Join-Path $repoRoot 'scripts/dataverse'

function Invoke-DropAgainstFake([string]$Name, [hashtable]$With = @{}, [switch]$Absent) {
    $global:DropCalls = [System.Collections.Generic.List[string]]::new()
    $global:DropUnknown = [System.Collections.Generic.List[string]]::new()
    $global:DropGone = [bool]$Absent

    function global:az { $global:DropCalls.Add('az'); $global:LASTEXITCODE = 0; '{"accessToken":"fake-token"}' }
    function global:Invoke-WebRequest {
        param($Uri, $Headers, $Method = 'GET', $Body, [switch]$UseBasicParsing)
        $p = "$Uri" -replace '^https://fake\.invalid/api/data/v9\.2/', ''
        $call = "$("$Method".ToUpperInvariant()) $p"
        $global:DropCalls.Add($call)
        if ($call -match "^GET EntityDefinitions\(LogicalName='sprk_analysisaction'\)/Attributes\(LogicalName='sprk_\w+'\)$") {
            if ($global:DropGone) {
                $ex = [System.Exception]::new('Not Found')
                $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = [pscustomobject]@{ Value__ = 404 } })
                throw $ex
            }
            return [pscustomobject]@{ StatusCode = 200; Content = '{"AttributeType":"Lookup","MetadataId":"meta-attr"}' }
        }
        if ($call -match "^DELETE (RelationshipDefinitions\(meta-rel\)|EntityDefinitions\(LogicalName='sprk_analysisaction'\)/Attributes\(LogicalName='sprk_executoractiontype'\))$") { $global:DropGone = $true; return }
        if ($call -eq 'POST PublishXml') { return }
        $global:DropUnknown.Add($call); throw "FAKE: unknown call $call"
    }
    function global:Invoke-RestMethod {
        param($Uri, $Headers, $Method = 'GET', $Body)
        $p = "$Uri" -replace '^https://fake\.invalid/api/data/v9\.2/', ''
        $call = "$("$Method".ToUpperInvariant()) $p"
        $global:DropCalls.Add($call)
        if ($call -match "^GET EntityDefinitions\(LogicalName='sprk_analysisaction'\)/ManyToOneRelationships\?") {
            return [pscustomobject]@{ value = @([pscustomobject]@{ SchemaName = 'rel'; ReferencedEntity = 'sprk_analysisactiontype'; MetadataId = 'meta-rel' }) }
        }
        $global:DropUnknown.Add($call); throw "FAKE: unknown call $call"
    }

    $lines = [System.Collections.Generic.List[string]]::new()
    $global:LASTEXITCODE = 0
    try {
        & (Join-Path $script:ScriptFolder "Drop-Sprk-Analysisaction-$Name.ps1") -DataverseUrl 'https://fake.invalid' @With *>&1 | ForEach-Object { $lines.Add("$_") }
        $exit = $LASTEXITCODE
    }
    catch { $lines.Add("$_"); $exit = 'threw' }
    finally { Remove-Item function:az, function:Invoke-WebRequest, function:Invoke-RestMethod }

    return [pscustomobject]@{
        Exit    = $exit
        Text    = $lines -join "`n"
        Last    = @($lines | Where-Object { $_.Trim() })[-1]
        Calls   = @($global:DropCalls)
        Writes  = @($global:DropCalls | Where-Object { $_ -match '^(POST|PUT|PATCH|DELETE) ' })
        Unknown = @($global:DropUnknown)
    }
}

foreach ($name in 'Actiontypeid', 'Executoractiontype') {
    Describe "Drop-Sprk-Analysisaction-${name}: a dry run unless -Apply" {
        foreach ($case in @(@{ Title = 'no mode switch'; With = @{} }, @{ Title = '-DryRun'; With = @{ DryRun = $true } }, @{ Title = '-DryRun:$false without -Apply'; With = @{ DryRun = $false } })) {
            It "$($case.Title) writes nothing, plans with WOULD and says so first and last" {
                $r = Invoke-DropAgainstFake $name $case.With
                $r.Exit | Should Be 0
                $r.Writes.Count | Should Be 0
                $r.Unknown.Count | Should Be 0
                (($r.Text -split "`n" | Where-Object { $_.Trim() })[0..4] -join "`n") | Should Match 'Mode +: DRY RUN \(the default'
                $r.Text | Should Match 'WOULD DELETE https://fake\.invalid/'
                $r.Last | Should Match '^DRY RUN: nothing was written\.'
            }
        }
        It 'a dry run on an attribute that is already gone still ends as a dry run' {
            $r = Invoke-DropAgainstFake $name -Absent
            $r.Exit | Should Be 0
            $r.Writes.Count | Should Be 0
            $r.Last | Should Match '^DRY RUN: nothing was written\.'
        }
        It '-Apply deletes, publishes and does not call itself a dry run' {
            $r = Invoke-DropAgainstFake $name @{ Apply = $true }
            $r.Exit | Should Be 0
            $r.Unknown.Count | Should Be 0
            $r.Writes.Count | Should Be 2
            $r.Writes[0] | Should Match '^DELETE '
            $r.Writes[1] | Should Be 'POST PublishXml'
            $r.Text | Should Match 'Mode +: APPLY \(deletes\)'
            $r.Text | Should Not Match 'DRY RUN|WOULD'
        }
        It '-Apply with -DryRun is refused before any call (exit 2)' {
            $r = Invoke-DropAgainstFake $name @{ Apply = $true; DryRun = $true }
            $r.Exit | Should Be 2
            $r.Calls.Count | Should Be 0
            $r.Text | Should Match 'REFUSED - nothing was read or deleted'
        }
        foreach ($unknown in 'Verify', 'DryRnu') {
            It "-Apply with the unknown switch -$unknown stops before any call" {
                $r = Invoke-DropAgainstFake $name @{ Apply = $true; $unknown = $true }
                $r.Exit | Should Be 'threw'
                $r.Calls.Count | Should Be 0
            }
        }
    }
}
