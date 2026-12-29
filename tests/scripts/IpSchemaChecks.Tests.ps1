# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/IpSchemaChecks.Tests.ps1
# spaarke-ip-module-r1: the checks the IP schema scripts share (scripts/common/IpSchemaChecks.ps1), and the scripts that use them. A check
# passes only on a proof: "no plugin step registered" needs a list that was returned, a duplicate is refused only with HTTP 412 or
# 0x80060892, a missing required value only with HTTP 400. A printed failure names the step or table and the HTTP status only.
# The shared functions run here against a test double of Invoke-Dv. The whole scripts run in a runspace of their own with the Azure CLI,
# the Web API and the waits replaced (no environment, no network). Set-IpPartySchema.ps1 and Set-IpRenewalSchema.ps1 have their -Verify
# tests of the plug-in read in their own suites.
# ADR-038 class: MAINTAIN.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Scripts = Join-Path $script:RepoRoot 'scripts'
    $script:Shared = Join-Path $script:Scripts 'common' 'IpSchemaChecks.ps1'

    # Made-up values that the message and the body of a failed call hold.
    $script:Secrets = @('5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f', 'some.person@contoso.example', 'other.person@contoso.example', '203.0.113.77', '000000000412')

    $script:Harness = {
        param([string]$Path, [hashtable]$Arguments, $World)
        Import-Module Microsoft.PowerShell.Utility
        $global:IpWorld = $World
        function global:Start-Sleep { }
        function global:az { $global:LASTEXITCODE = 0; 'test-token' }
        function global:Invoke-RestMethod {
            param($Uri, $Headers, $Method, $Body, $ContentType)
            $w = $global:IpWorld
            $call = "$("$Method".ToUpper()) $([uri]::UnescapeDataString([string]$Uri) -replace '^https://[^/]+/api/data/v9\.2/', '')"
            # A write of a test row is told apart by the row's name.
            if ("$Body" -match '"sprk_name":"([^"]*)"') { $call = "$call name=$($Matches[1])" }
            $w.Calls.Add($call)
            $status = $null; $text = ''
            foreach ($f in $w.Fail) {
                if ($call -notmatch $f.Match) { continue }
                $status = [int]$f.Status; $text = "$($f.Text)"; break
            }
            if ($null -eq $status) {
                foreach ($a in $w.Answers) {
                    if ($call -notmatch $a.Match) { continue }
                    if ($null -eq $a.Body) { $status = 404; break }
                    return ($a.Body | ConvertTo-Json -Depth 10 | ConvertFrom-Json)
                }
                if ($null -eq $status) { throw "Test: unexpected call $call" }
            }
            $message = "id 5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f, account some.person@contoso.example $text"
            $exception = if ($status) { [Microsoft.PowerShell.Commands.HttpResponseException]::new($message, [System.Net.Http.HttpResponseMessage]::new($status)) }
            else { [System.Net.Http.HttpRequestException]::new($message) }
            $record = [System.Management.Automation.ErrorRecord]::new($exception, 'CallFailed', 'InvalidOperation', $null)
            if ($status) { $record.ErrorDetails = [System.Management.Automation.ErrorDetails]::new("{`"error`":{`"code`":`"0x80040220`",`"message`":`"account other.person@contoso.example, address 203.0.113.77 $text`"}}") }
            throw $record
        }
        try {
            & $Path @Arguments *>&1 | ForEach-Object { $World.Lines.Add(($_ | Out-String -Width 4000)) }
            $World.ExitCode = $LASTEXITCODE
        } catch { $World.Lines.Add("UNCAUGHT $($_.Exception.Message)"); $World.ExitCode = -1 }
    }

    function New-Answer([string]$Match, $Body) { @{ Match = $Match; Body = $Body } }
    function New-Fail([string]$Match, [int]$Status, [string]$Text = '') { @{ Match = $Match; Status = $Status; Text = $Text } }
    function Invoke-IpScript([string]$Script, [hashtable]$Arguments = @{}, [object[]]$Answers = @(), [object[]]$Fail = @()) {
        $world = @{ Answers = $Answers; Fail = $Fail; Calls = [System.Collections.Generic.List[string]]::new(); Lines = [System.Collections.Generic.List[string]]::new(); ExitCode = $null }
        $Arguments.EnvironmentUrl = 'https://example.crm.dynamics.com'
        $path = if ([System.IO.Path]::IsPathRooted($Script)) { $Script } else { Join-Path $script:Scripts $Script }
        $shell = [powershell]::Create()
        try {
            $null = $shell.AddScript($script:Harness.ToString()).AddArgument($path).AddArgument($Arguments).AddArgument($world).Invoke()
            $result = [pscustomobject]@{ ExitCode = $world.ExitCode; Output = ($world.Lines -join ''); Calls = @($world.Calls) }
        } finally { $shell.Dispose() }
        foreach ($s in $script:Secrets) { $result.Output | Should -Not -Match ([regex]::Escape($s)) }
        $result
    }
}

Describe 'IpSchemaChecks: the plug-in steps of a table' {
    BeforeAll {
        . $script:Shared
        function Report([string]$Kind, [string]$What) { $script:Reports.Add("$Kind $What") }
        function Start-Sleep([int]$Seconds) { $script:Waits.Add($Seconds) }
        # Each read takes the next entry: a number is a failure with that status (0: no answer), a text is the answer's JSON.
        function Invoke-Dv([string]$Path) {
            $script:Reads.Add($Path)
            $next = $script:Script[[Math]::Min($script:Reads.Count, $script:Script.Count) - 1]
            if ($next -is [int]) {
                $failure = [System.Exception]::new("API error (GET $Path) HTTP ${next}: account some.person@contoso.example")
                $failure.Data['Status'] = $next
                throw $failure
            }
            if ($next) { $next | ConvertFrom-Json }
        }
        function Invoke-Check([object[]]$Answers) {
            $script:Script = $Answers
            $script:Reports = [System.Collections.Generic.List[string]]::new()
            $script:Reads = [System.Collections.Generic.List[string]]::new()
            $script:Waits = [System.Collections.Generic.List[int]]::new()
            Test-IpPluginSteps 'sprk_x'
        }
    }

    It 'a read that fails twice with <Says> is a FAIL that names the table and the status only' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 404; Says = 'HTTP 404' }
        @{ Status = 503; Says = 'HTTP 503' }
        @{ Status = 0; Says = 'no HTTP status' }
    ) {
        Invoke-Check @($Status)
        $script:Reports | Should -Be @("FAIL checking the plugin steps of sprk_x failed: $Says")
        $script:Reads.Count | Should -Be 2
        $script:Waits | Should -Be @(3)
        $script:Reads[0] | Should -Match "sdkmessagefilterid/primaryobjecttypecode eq 'sprk_x'"
    }

    It 'an answer that is <Case> is a FAIL' -ForEach @(
        @{ Case = 'without a list'; Answer = '{}' }
        @{ Case = 'a null list'; Answer = '{"value":null}' }
        @{ Case = 'nothing at all'; Answer = '' }
    ) {
        Invoke-Check @($Answer)
        $script:Reports | Should -Be @('FAIL sprk_x: the plugin-step query returned no list')
    }

    It 'a returned empty list is OK, read once' {
        Invoke-Check @('{"value":[]}')
        $script:Reports | Should -Be @('OK sprk_x: no plugin step registered')
        $script:Reads.Count | Should -Be 1
    }

    It 'a list with platform steps only is OK' {
        Invoke-Check @('{"value":[{"plugintypeid":{"assemblyname":"Microsoft.Crm.ObjectModel"}}]}')
        $script:Reports | Should -Be @('OK sprk_x: no plugin step registered (only the 1 platform steps)')
    }

    It 'a list with a step of another assembly is a FAIL' {
        Invoke-Check @('{"value":[{"plugintypeid":{"assemblyname":"Microsoft.Crm.ObjectModel"}},{"plugintypeid":{"assemblyname":"Contoso.Steps"}}]}')
        $script:Reports | Should -Be @('FAIL sprk_x has 1 non-platform plugin step(s) registered (ADR-002)')
    }

    It 'a failed read followed by a returned list is judged on the list' {
        Invoke-Check @(503, '{"value":[]}')
        $script:Reports | Should -Be @('OK sprk_x: no plugin step registered')
        $script:Reads.Count | Should -Be 2
        $script:Waits | Should -Be @(3)
    }
}

Describe 'IpSchemaChecks: a duplicate is refused only by the key' {
    BeforeAll { . $script:Shared }

    It 'status <Status> with "<Message>" is <Refused>' -ForEach @(
        @{ Status = 412; Message = 'refused'; Refused = $true }
        @{ Status = 400; Message = 'code 0x80060892'; Refused = $true }
        @{ Status = 403; Message = 'refused'; Refused = $false }
        @{ Status = 503; Message = 'refused'; Refused = $false }
        @{ Status = 0; Message = 'no answer'; Refused = $false }
        @{ Status = $null; Message = 'no answer'; Refused = $false }
        @{ Status = 403; Message = 'row 9c0d1a2b-4120-4b7c-9e11-000000000412'; Refused = $false }
        @{ Status = 400; Message = 'row 9c0d1a2b-4120-4b7c-9e11-000000000412'; Refused = $false }
        @{ Status = 403; Message = 'duplicate'; Refused = $false }
        @{ Status = 412; Message = ''; Refused = $false }
    ) {
        Test-IpKeyRefusal $Status $Message | Should -Be $Refused
    }

    It 'prints the status <Status> as "<Says>"' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 0; Says = 'no HTTP status' }
        @{ Status = $null; Says = 'no HTTP status' }
    ) {
        Get-IpStatusText $Status | Should -Be $Says
    }
}

Describe 'The IP schema scripts use the shared checks' {
    It '<Script> holds no copy of either check' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1' }
        @{ Script = 'Set-IpLinkSchema.ps1' }
        @{ Script = 'Set-IpPartySchema.ps1' }
        @{ Script = 'Set-IpRecordSchema.ps1' }
        @{ Script = 'Set-IpRenewalSchema.ps1' }
        @{ Script = 'Set-IpWizardRunSchema.ps1' }
    ) {
        $text = Get-Content -Raw (Join-Path $script:Scripts $Script)
        $text | Should -Match "\. \(Join-Path \`$PSScriptRoot 'common/IpSchemaChecks\.ps1'\)"
        $text | Should -Match 'Test-IpPluginSteps \$'
        $text | Should -Not -Match 'sdkmessageprocessingsteps\?'
        $text | Should -Not -Match '0x80060892'
    }

    It '<Script> stops at once when the shared file is missing' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1' }
        @{ Script = 'Set-IpLinkSchema.ps1' }
        @{ Script = 'Set-IpPartySchema.ps1' }
        @{ Script = 'Set-IpRecordSchema.ps1' }
        @{ Script = 'Set-IpRenewalSchema.ps1' }
        @{ Script = 'Set-IpWizardRunSchema.ps1' }
    ) {
        $copy = Join-Path $TestDrive ([guid]::NewGuid()) 'scripts'
        New-Item -ItemType Directory -Force (Join-Path $copy 'ebilling'), (Join-Path $copy 'common') | Out-Null
        Copy-Item (Join-Path $script:Scripts $Script) $copy
        Copy-Item (Join-Path $script:Scripts 'ebilling' 'EbillingSchema.psm1') (Join-Path $copy 'ebilling')
        Get-ChildItem (Join-Path $script:Scripts 'common') -File | Where-Object { $_.Name -ne 'IpSchemaChecks.ps1' } | Copy-Item -Destination (Join-Path $copy 'common')
        $r = Invoke-IpScript (Join-Path $copy $Script) @{ Verify = $true }
        $r.ExitCode | Should -Be -1
        $r.Output | Should -Match 'UNCAUGHT .*IpSchemaChecks\.ps1'
        $r.Calls | Should -BeNullOrEmpty
    }
}

Describe 'The IP schema scripts: -Verify and a failed plug-in read' {
    BeforeAll {
        # Every table is there; no column, key or relationship is, so each run ends with gaps of its own.
        $script:VerifyAnswers = @(
            New-Answer "^GET EntityDefinitions\(LogicalName='sprk_importbatch'\)" $null
            New-Answer '/(ManyToOne|OneToMany)Relationships|/Keys\?|/Attributes\?' @{ value = @() }
            New-Answer '/Attributes\(LogicalName=' $null
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)\?" @{ LogicalName = 't'; EntitySetName = 'rows'; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name'; MetadataId = 'm'; IsAuditEnabled = @{ Value = $true } }
            # A read that does not go through the module has no method in the call text. No solution is returned.
            New-Answer '^(GET)? ' @{ value = @() }
        )
        function Get-GapCount($Result) {
            if ($Result.Output -notmatch 'FAIL \((\d+)(\)| gap)') { throw "No count of gaps in: $($Result.Output)" }
            [int]$Matches[1]
        }
    }

    It '<Script>: each failed read is a FAIL that counts, with exit code 1' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Tables = @('sprk_iptrademarkclass', 'sprk_ipdesignitem') }
        @{ Script = 'Set-IpLinkSchema.ps1'; Tables = @('sprk_iplinktype_ref', 'sprk_iprightlink') }
        @{ Script = 'Set-IpRecordSchema.ps1'; Tables = @('sprk_ipfamily', 'sprk_ipright') }
        @{ Script = 'Set-IpWizardRunSchema.ps1'; Tables = @('sprk_ipwizardrun') }
    ) {
        $read = Invoke-IpScript $Script @{ Verify = $true } (@(New-Answer '^GET sdkmessageprocessingsteps' @{ value = @() }) + $script:VerifyAnswers)
        $failed = Invoke-IpScript $Script @{ Verify = $true } $script:VerifyAnswers @(New-Fail '^GET sdkmessageprocessingsteps' 403)
        foreach ($t in $Tables) {
            $read.Output | Should -Match "OK\s+${t}: no plugin step registered"
            $failed.Output | Should -Match "FAIL\s+checking the plugin steps of $t failed: HTTP 403"
            $failed.Output | Should -Not -Match "${t}: no plugin step registered"
        }
        (Get-GapCount $failed) | Should -Be ((Get-GapCount $read) + $Tables.Count)
        $failed.ExitCode | Should -Be 1
    }
}

Describe 'The IP schema scripts: -Probe counts only the platform''s refusal' {
    BeforeAll {
        $ids = @{}
        foreach ($t in 'sprk_ipfamily', 'sprk_ipright', 'sprk_iptrademarkclass', 'sprk_ipdesignitem', 'sprk_iplinktype_ref', 'sprk_iprightlink', 'sprk_iprenewal') { $ids["${t}id"] = 'row-1' }
        $script:ProbeAnswers = @(
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)\?" @{ EntitySetName = 'rows' }
            New-Answer '^GET GlobalOptionSetDefinitions' @{ Options = @(
                    @{ Value = 1; Label = @{ UserLocalizedLabel = @{ Label = 'Patent' } } }
                    @{ Value = 2; Label = @{ UserLocalizedLabel = @{ Label = 'Trademark' } } }
                    @{ Value = 3; Label = @{ UserLocalizedLabel = @{ Label = 'Design' } } }) }
            New-Answer '\$count=true' @{ '@odata.count' = 0 }
            New-Answer 'sprk_st3code' @{ value = @(@{ sprk_countryregion_refid = 'office-1' }) }
            # A deleted test row reads as gone.
            New-Answer '^GET rows\(row-1\)\?\$select=createdon$' $null
            New-Answer '^GET ' @{ value = @() }
            New-Answer '^POST ' $ids
            New-Answer '^DELETE ' @{}
        )
        $script:ProbeScripts = @{
            'Set-IpClassDesignSchema.ps1' = @{
                Duplicate = 'name=IP050 PROBE (class 9 again|design 1 again|source 11)$'
                Missing   = 'name=IP050 PROBE (no right|no class)$'
                NotDup    = 'a duplicate right \+ class number was not refused', 'a duplicate right \+ item number was not refused',
                'sprk_iptrademarkclass: a duplicate source key was not refused', 'sprk_ipdesignitem: a duplicate source key was not refused'
                NotShown  = 'a class row with no right', 'a class row with no class number', 'a design item with no right'
                Refused   = 'a second class row with the same right and class number was refused', 'a second design item with the same right and item number was refused',
                'sprk_iptrademarkclass: a second row with the same source system and id was refused', 'sprk_ipdesignitem: a second row with the same source system and id was refused'
            }
            'Set-IpLinkSchema.ps1' = @{
                Duplicate = 'name=IP013 PROBE (dup|source 2)$'
                Missing   = 'name=IP013 PROBE no (from|type)$'
                NotDup    = 'a duplicate link type code was not refused', 'a duplicate source key was not refused'
                NotShown  = 'a link with no from right', 'a link with no link type'
                Refused   = 'a second link type with the same code was refused', 'a second link with the same source system and id was refused'
            }
            'Set-IpRecordSchema.ps1' = @{
                Duplicate = 'name=IP012 PROBE dup$'
                Missing   = $null
                NotDup    = @('a duplicate BASE identity was not refused')
                NotShown  = @()
                Refused   = @('third right with discriminator BASE again refused \(HTTP 412\)')
            }
            'Set-IpRenewalSchema.ps1' = @{
                Duplicate = 'name=IP060 PROBE source 2$'
                Missing   = 'name=IP060 PROBE no (right|period)$'
                NotDup    = @('a duplicate source key was not refused')
                NotShown  = 'a renewal row with no right', 'a renewal row with no period number'
                Refused   = @('a second row with the same source system and id was refused')
            }
        }
    }

    It '<Script>: a duplicate write that fails with HTTP 403 is no refusal, also with "412" in the text' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1' }
        @{ Script = 'Set-IpLinkSchema.ps1' }
        @{ Script = 'Set-IpRecordSchema.ps1' }
        @{ Script = 'Set-IpRenewalSchema.ps1' }
    ) {
        $p = $script:ProbeScripts[$Script]
        $fail = New-Fail "^POST .*$($p.Duplicate)" 403 'row 9c0d1a2b-4120-4b7c-9e11-000000000412'
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers @($fail)
        foreach ($line in $p.NotDup) { $r.Output | Should -Match "FAIL  $line \(message: HTTP 403\)" }
        foreach ($line in $p.Refused) { $r.Output | Should -Not -Match "PASS  $line" }
        $r.Output | Should -Match 'PROBE FAIL'
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: a write without a required value that fails with <Says> is not refused' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Status = 403; Says = 'HTTP 403' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Status = 503; Says = 'HTTP 503' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Status = 0; Says = 'no HTTP status' }
    ) {
        $p = $script:ProbeScripts[$Script]
        $fail = New-Fail "^POST .*$($p.Missing)" $Status
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers @($fail)
        foreach ($line in $p.NotShown) {
            $r.Output | Should -Match "FAIL  $line was not shown to be refused \(message: $Says\)"
            $r.Output | Should -Not -Match "PASS  $line was refused"
        }
        $r.Output | Should -Match 'PROBE FAIL'
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: HTTP 412 refuses a duplicate and HTTP 400 a missing value' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1' }
        @{ Script = 'Set-IpLinkSchema.ps1' }
        @{ Script = 'Set-IpRecordSchema.ps1' }
        @{ Script = 'Set-IpRenewalSchema.ps1' }
    ) {
        $p = $script:ProbeScripts[$Script]
        $fail = @(New-Fail "^POST .*$($p.Duplicate)" 412)
        if ($p.Missing) { $fail += New-Fail "^POST .*$($p.Missing)" 400 }
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers $fail
        foreach ($line in $p.Refused) { $r.Output | Should -Match "PASS  $line" }
        foreach ($line in $p.NotShown) { $r.Output | Should -Match "PASS  $line was refused" }
        foreach ($line in $p.NotDup) { $r.Output | Should -Not -Match "FAIL  $line" }
    }

    It '<Script>: a value out of range counts as refused only with HTTP 400 (<Status>)' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Row = 'IP050 PROBE class 46'; What = 'class number 46'; Status = 400 }
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Row = 'IP050 PROBE class 46'; What = 'class number 46'; Status = 403 }
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Row = 'IP050 PROBE class 46'; What = 'class number 46'; Status = 503 }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Row = 'IP060 PROBE period 0'; What = 'period number 0'; Status = 400 }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Row = 'IP060 PROBE period 0'; What = 'period number 0'; Status = 403 }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Row = 'IP060 PROBE period 0'; What = 'period number 0'; Status = 503 }
    ) {
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers @(New-Fail "^POST .*name=$Row$" $Status)
        if ($Status -eq 400) { $r.Output | Should -Match "PASS  $What .*was refused" }
        else {
            $r.Output | Should -Match "FAIL  $What was not shown to be refused \(message: HTTP $Status\)"
            $r.Output | Should -Not -Match "PASS  $What"
            $r.ExitCode | Should -Be 1
        }
    }

    It '<Script>: a test row reads as gone only with HTTP 404 (<Says>)' -ForEach @(
        foreach ($s in 'Set-IpClassDesignSchema.ps1', 'Set-IpLinkSchema.ps1', 'Set-IpRenewalSchema.ps1') {
            foreach ($c in @(404, 'HTTP 404'), @(403, 'HTTP 403'), @(503, 'HTTP 503'), @(0, 'no HTTP status')) { @{ Script = $s; Status = $c[0]; Says = $c[1] } }
        }
    ) {
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers @(New-Fail '^GET rows\(row-1\)\?\$select=createdon$' $Status)
        if ($Status -eq 404) { $r.Output | Should -Match 'PASS  every test row this probe wrote \(\d+\) was deleted and reads as gone' }
        else {
            $r.Output | Should -Match 'FAIL  \d+ test row\(s\) are not shown to be gone after cleanup'
            $r.Output | Should -Not -Match 'reads as gone'
            $r.ExitCode | Should -Be 1
        }
    }
}
