# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/IpSchemaChecks.Tests.ps1
# spaarke-ip-module-r1: the checks the IP schema scripts share (scripts/common/IpSchemaChecks.ps1), and the scripts that use them. A check
# passes only on a proof: "no plugin step registered" and every other "there is no ..." need a list that was returned, a duplicate is
# refused only with HTTP 412 or 0x80060892, a missing required value only with HTTP 400, and a test row is gone only with HTTP 404. A
# printed failure names the step or table and the HTTP status only.
# The shared functions run here against a test double of Invoke-Dv. The whole scripts run in a runspace of their own with the Azure CLI,
# the Web API and the waits replaced (no environment, no network). Set-IpPartySchema.ps1 and Set-IpRenewalSchema.ps1 have their -Verify
# tests of the plug-in read in their own suites.
# ADR-038 class: MAINTAIN.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:Scripts = Join-Path $script:RepoRoot 'scripts'
    $script:Shared = Join-Path $script:Scripts 'common' 'IpSchemaChecks.ps1'

    # Made-up values that the message and the body of a failed call hold.
    $script:Marker = 'MARKER-OF-AN-ERROR-TEXT'
    $script:Secrets = @($script:Marker, '5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f', 'some.person@contoso.example', 'other.person@contoso.example', '203.0.113.77', '000000000412')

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

Describe 'IpSchemaChecks: the list a "there is no ..." check is made on' {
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
        function Read-List([object[]]$Answers) {
            $script:Script = $Answers
            $script:Reports = [System.Collections.Generic.List[string]]::new()
            $script:Reads = [System.Collections.Generic.List[string]]::new()
            $script:Waits = [System.Collections.Generic.List[int]]::new()
            Get-IpList 'things?$select=name' 'the things of sprk_x'
        }
    }

    It 'a read that fails twice with <Says> is a FAIL that names what was read and the status only, and gives no list' -ForEach @(
        @{ Status = 403; Says = 'HTTP 403' }
        @{ Status = 404; Says = 'HTTP 404' }
        @{ Status = 503; Says = 'HTTP 503' }
        @{ Status = 0; Says = 'no HTTP status' }
    ) {
        Read-List @($Status) | Should -BeNullOrEmpty
        $script:Reports | Should -Be @("FAIL reading the things of sprk_x failed: $Says")
        $script:Reads.Count | Should -Be 2
        $script:Waits | Should -Be @(3)
    }

    It 'an answer that is <Case> is a FAIL and gives no list' -ForEach @(
        @{ Case = 'without a list'; Answer = '{}' }
        @{ Case = 'a null list'; Answer = '{"value":null}' }
        @{ Case = 'nothing at all'; Answer = '' }
    ) {
        Read-List @($Answer) | Should -BeNullOrEmpty
        $script:Reports | Should -Be @('FAIL reading the things of sprk_x returned no list')
    }

    It 'a returned empty list is a list with no rows, and no FAIL' {
        $list = Read-List @('{"value":[]}')
        [bool]$list | Should -BeTrue
        @($list.Rows).Count | Should -Be 0
        $script:Reports | Should -BeNullOrEmpty
        $script:Reads.Count | Should -Be 1
    }

    It 'every page is read' {
        $list = Read-List @('{"value":[{"name":"a"}],"@odata.nextLink":"https://example.invalid/page2"}', '{"value":[{"name":"b"},{"name":"c"}]}')
        $list.Rows.name | Should -Be @('a', 'b', 'c')
        $script:Reads | Should -Be @('things?$select=name', 'https://example.invalid/page2')
        $script:Reports | Should -BeNullOrEmpty
    }

    It 'a later page that <Case> is a FAIL and gives no list' -ForEach @(
        @{ Case = 'fails'; Answer = 403; Says = 'failed: HTTP 403' }
        @{ Case = 'has no list'; Answer = '{}'; Says = 'returned no list' }
    ) {
        Read-List @('{"value":[{"name":"a"}],"@odata.nextLink":"https://example.invalid/page2"}', $Answer) | Should -BeNullOrEmpty
        $script:Reports | Should -Be @("FAIL reading the things of sprk_x $Says")
    }
}

Describe 'IpSchemaChecks: the list the caller cannot go on without' {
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
        function Set-Answer([object[]]$Answers) {
            $script:Script = $Answers
            $script:Reports = [System.Collections.Generic.List[string]]::new()
            $script:Reads = [System.Collections.Generic.List[string]]::new()
            $script:Waits = [System.Collections.Generic.List[int]]::new()
        }
        function Get-Stop([object[]]$Answers) {
            Set-Answer $Answers
            try { Get-IpListOrStop 'things?$select=name' 'the things of sprk_x' | Out-Null } catch { return $_ }
        }
    }

    It 'a list that is not returned (<Case>) is an error that names what was read and the status only, and is marked' -ForEach @(
        @{ Case = 'HTTP 403 twice'; Answer = 403; Says = 'failed: HTTP 403' }
        @{ Case = 'HTTP 503 twice'; Answer = 503; Says = 'failed: HTTP 503' }
        @{ Case = 'no answer twice'; Answer = 0; Says = 'failed: no HTTP status' }
        @{ Case = 'no list'; Answer = '{}'; Says = 'returned no list' }
        @{ Case = 'nothing at all'; Answer = ''; Says = 'returned no list' }
    ) {
        $stop = Get-Stop @($Answer)
        $stop.Exception.Message | Should -Be "reading the things of sprk_x $Says"
        $stop.Exception.Data['IpList'] | Should -BeTrue
        Get-DvFailure $stop 'another step' | Should -Be "reading the things of sprk_x $Says"
        $script:Reports | Should -BeNullOrEmpty
    }

    It 'gives the rows of every page' {
        Set-Answer @('{"value":[{"name":"a"}],"@odata.nextLink":"https://example.invalid/page2"}', '{"value":[{"name":"b"},{"name":"c"}]}')
        @(Get-IpListOrStop 'things?$select=name' 'the things of sprk_x').name | Should -Be @('a', 'b', 'c')
        $script:Reads | Should -Be @('things?$select=name', 'https://example.invalid/page2')
    }

    It 'a later page that <Case> is an error' -ForEach @(
        @{ Case = 'fails'; Answer = 403; Says = 'failed: HTTP 403' }
        @{ Case = 'has no list'; Answer = '{}'; Says = 'returned no list' }
    ) {
        $stop = Get-Stop @('{"value":[{"name":"a"}],"@odata.nextLink":"https://example.invalid/page2"}', $Answer)
        $stop.Exception.Message | Should -Be "reading the things of sprk_x $Says"
    }

    It 'a returned empty list gives no rows and no error' {
        Set-Answer @('{"value":[]}')
        @(Get-IpListOrStop 'things?$select=name' 'the things of sprk_x').Count | Should -Be 0
        $script:Reads.Count | Should -Be 1
    }

    It 'reads the list of another name with -Property' {
        Set-Answer @('{"RolePrivileges":[{"name":"a"}]}')
        @(Get-IpListOrStop 'thing()' 'the things' -Property 'RolePrivileges').name | Should -Be @('a')
    }

    It 'Invoke-IpCheck: a list that is not returned is a FAIL of the check, and the next one runs' {
        Set-Answer @('{}')
        Invoke-IpCheck { Get-IpListOrStop 'things?$select=name' 'the things of sprk_x'; Report 'OK' 'judged' }
        Invoke-IpCheck { Report 'OK' 'the next check' }
        $script:Reports | Should -Be @('FAIL reading the things of sprk_x returned no list', 'OK the next check')
    }

    It 'Invoke-IpCheck: gives what the check gives' {
        Set-Answer @('{"value":[{"name":"a"}]}')
        @(Invoke-IpCheck { Get-IpListOrStop 'things?$select=name' 'the things of sprk_x' }).name | Should -Be @('a')
        $script:Reports | Should -BeNullOrEmpty
    }

    It 'Invoke-IpCheck: any other error goes on (must not fire)' {
        Set-Answer @('{"value":[]}')
        { Invoke-IpCheck { throw 'another error' } } | Should -Throw 'another error'
        $script:Reports | Should -BeNullOrEmpty
    }
}

Describe 'IpSchemaChecks: what is printed of a failure' {
    BeforeAll { . $script:Shared }

    It 'a failed call gives its step and status: <Says>' -ForEach @(
        @{ Status = 403; Says = 'reading x failed: HTTP 403' }
        @{ Status = 0; Says = 'reading x failed: no HTTP status' }
    ) {
        $failure = [System.Exception]::new($script:Marker); $failure.Data['Status'] = $Status
        try { throw $failure } catch { Get-DvFailure $_ 'reading x' | Should -Be $Says }
    }

    It 'a call that does not go through the module gives its step and status' {
        $failure = [Microsoft.PowerShell.Commands.HttpResponseException]::new($script:Marker, [System.Net.Http.HttpResponseMessage]::new([System.Net.HttpStatusCode]::Forbidden))
        try { throw $failure } catch { Get-DvFailure $_ 'reading x' | Should -Be 'reading x failed: HTTP 403' }
    }

    It 'an error of PowerShell itself gives its step only' {
        try { [int]::Parse($script:Marker) } catch { Get-DvFailure $_ 'reading x' | Should -Be 'reading x failed: no HTTP status' }
    }

    It 'a text that a script throws is kept whole (must not fire)' {
        try { throw 'sprk_x does not exist yet; run -Apply first.' } catch { Get-DvFailure $_ 'reading x' | Should -Be 'sprk_x does not exist yet; run -Apply first.' }
    }

    It 'the shared module''s text about the token loses the text of the Azure CLI' {
        try { throw "Could not get a Dataverse token from Azure CLI ($($script:Marker)). Run 'az login'." } catch { Get-DvFailure $_ | Should -Be "Could not get a Dataverse token from Azure CLI. Run 'az login'." }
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

    # Every "there is no ..." check: the query, what it reads, and the line that says so.
    Context '<Script>: a "there is no ..." check passes only on a list that was returned' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Checks = @(
                @{ Table = 'sprk_iptrademarkclass'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_iptrademarkclass'; Ok = 'sprk_iptrademarkclass has no hierarchical relationship' }
                @{ Table = 'sprk_ipdesignitem'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_ipdesignitem'; Ok = 'sprk_ipdesignitem has no hierarchical relationship' }
                @{ Table = 'sprk_ipright'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_ipright'; Ok = 'sprk_ipright still has exactly one hierarchical self-relationship' }
                @{ Table = 'sprk_iptrademarkclass'; List = 'Attributes'; What = 'the columns of sprk_iptrademarkclass'; Ok = 'sprk_iptrademarkclass: no renewal, fee or rule column' }
                @{ Table = 'sprk_ipdesignitem'; List = 'Attributes'; What = 'the columns of sprk_ipdesignitem'; Ok = 'sprk_ipdesignitem: no renewal, fee or rule column' }) }
        @{ Script = 'Set-IpLinkSchema.ps1'; Checks = @(
                @{ Table = 'sprk_iprightlink'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_iprightlink'; Ok = 'sprk_iprightlink has no hierarchical relationship' }
                @{ Table = 'sprk_iplinktype_ref'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_iplinktype_ref'; Ok = 'sprk_iplinktype_ref has no hierarchical relationship' }
                @{ Table = 'sprk_ipright'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_ipright'; Ok = 'sprk_ipright still has exactly one hierarchical self-relationship' }
                @{ Table = 'sprk_iprightlink'; List = 'Attributes'; What = 'the columns of sprk_iprightlink'; Ok = 'sprk_iprightlink: no renewal or annuity rule column' }
                @{ Table = 'sprk_iplinktype_ref'; List = 'Attributes'; What = 'the columns of sprk_iplinktype_ref'; Ok = 'sprk_iplinktype_ref: no renewal or annuity rule column' }) }
        @{ Script = 'Set-IpRecordSchema.ps1'; Checks = @(
                @{ Table = 'sprk_ipfamily'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_ipfamily'; Ok = $null }
                @{ Table = 'sprk_ipright'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_ipright'; Ok = 'sprk_ipright has exactly one hierarchical self-relationship' }
                @{ Table = 'sprk_ipfamily'; List = 'Attributes'; What = 'the columns of sprk_ipfamily'; Ok = 'sprk_ipfamily: no renewal or annuity rule column' }
                @{ Table = 'sprk_ipright'; List = 'Attributes'; What = 'the columns of sprk_ipright'; Ok = 'sprk_ipright: no renewal or annuity rule column' }) }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Checks = @(
                @{ Table = 'sprk_iprenewal'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_iprenewal'; Ok = 'sprk_iprenewal has no hierarchical relationship' }
                @{ Table = 'sprk_iprenewal'; List = 'Keys'; What = 'the alternate keys of sprk_iprenewal'; Ok = 'key sprk_iprenewal_rightperiod is absent' }
                @{ Table = 'sprk_iprenewal'; List = 'Attributes'; What = 'the columns of sprk_iprenewal'; Ok = 'sprk_iprenewal: no (rule, schedule or future-period|custom) column' }
                @{ Table = 'sprk_ipright'; List = 'Attributes'; What = 'the columns of sprk_ipright'; Ok = 'sprk_ipright: no renewal rule, annuity or future-period column' }
                @{ Table = 'sprk_ipfamily'; List = 'Attributes'; What = 'the columns of sprk_ipfamily'; Ok = 'sprk_ipfamily: no renewal rule, annuity or future-period column' }
                @{ Table = 'sprk_countryregion_ref'; List = 'Attributes'; What = 'the columns of sprk_countryregion_ref'; Ok = 'sprk_countryregion_ref: no renewal rule, annuity or future-period column' }
                @{ Table = $null; List = 'Tables'; What = 'the list of tables'; Ok = 'no annuity, renewal-rule, schedule or fee-table table exists' }) }
        @{ Script = 'Set-IpWizardRunSchema.ps1'; Checks = @(
                @{ Table = 'sprk_ipwizardrun'; List = 'OneToManyRelationships'; What = 'the hierarchical relationships of sprk_ipwizardrun'; Ok = 'sprk_ipwizardrun has no hierarchical relationship' }
                @{ Table = 'sprk_ipwizardrun'; List = 'Attributes'; What = 'the columns of sprk_ipwizardrun'; Ok = 'sprk_ipwizardrun: no (free-text column|custom column outside the specification)' }) }
    ) {
        BeforeAll {
            $script:Good = @(New-Answer "^GET EntityDefinitions\(LogicalName='sprk_ipright'\)/OneToManyRelationships" @{ value = @(@{ SchemaName = 'sprk_ipright_parentright'; ReferencingAttribute = 'sprk_parentrightid'; ReferencedEntity = 'sprk_ipright'; ReferencingEntity = 'sprk_ipright' }) }) + $script:VerifyAnswers
            $script:Queries = @($Checks | ForEach-Object { if ($_.Table) { "^GET EntityDefinitions\(LogicalName='$($_.Table)'\)/$($_.List)\?" } else { '^GET EntityDefinitions\?' } })
            $script:GoodRun = Invoke-IpScript $Script @{ Verify = $true } $script:Good
        }

        It 'a returned list says OK (must not fire)' {
            foreach ($c in $Checks) {
                if ($c.Ok) { $script:GoodRun.Output | Should -Match "OK\s+$($c.Ok)" }
                $script:GoodRun.Output | Should -Not -Match "reading $($c.What)"
            }
        }

        It '<Case> is a FAIL of each check, counts, and ends with exit code 1' -ForEach @(
            @{ Case = 'HTTP 403'; Status = 403; Says = 'failed: HTTP 403' }
            @{ Case = 'HTTP 503'; Status = 503; Says = 'failed: HTTP 503' }
            @{ Case = 'no answer'; Status = 0; Says = 'failed: no HTTP status' }
            @{ Case = 'HTTP 404'; Status = 404; Says = 'failed: HTTP 404' }
            @{ Case = 'an answer without a list'; Status = $null; Says = 'returned no list' }
        ) {
            $answers = $script:Good; $fail = @()
            if ($null -eq $Status) { $answers = @($script:Queries | ForEach-Object { New-Answer $_ @{} }) + $script:Good }
            else { $fail = @($script:Queries | ForEach-Object { New-Fail $_ $Status }) }
            $r = Invoke-IpScript $Script @{ Verify = $true } $answers $fail
            foreach ($c in $Checks) {
                $r.Output | Should -Match "FAIL\s+reading $($c.What) $Says"
                if ($c.Ok) { $r.Output | Should -Not -Match "OK\s+$($c.Ok)" }
            }
            (Get-GapCount $r) | Should -Be ((Get-GapCount $script:GoodRun) + $Checks.Count)
            $r.ExitCode | Should -Be 1
        }
    }

    It '<Script>: a delete behaviour that is not returned is a FAIL, and nothing says that they match' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Column = 'sprk_iptrademarkclass\.sprk_rightid' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Column = 'sprk_iprightlink\.sprk_fromrightid' }
        @{ Script = 'Set-IpRecordSchema.ps1'; Column = 'sprk_ipright\.sprk_familyid' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Column = 'sprk_iprenewal\.sprk_rightid' }
    ) {
        $r = Invoke-IpScript $Script @{ Verify = $true } $script:VerifyAnswers
        $r.Output | Should -Match "FAIL\s+$Column delete behaviour could not be read, expected Restrict"
        $r.Output | Should -Not -Match 'relationship delete behaviours match'
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: delete behaviours that are returned as specified are no FAIL (must not fire)' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Remove = 'sprk_representationdocumentid|sprk_createdbyperson' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Remove = 'sprk_createdbyperson' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Remove = 'sprk_decidedbyid|sprk_invoiceid|sprk_createdbyperson' }
    ) {
        $answers = @(
            New-Answer "/ManyToOneRelationships\?.*ReferencingAttribute eq '($Remove)'" @{ value = @(@{ SchemaName = 'r'; CascadeConfiguration = @{ Delete = 'RemoveLink' } }) }
            New-Answer '/ManyToOneRelationships\?' @{ value = @(@{ SchemaName = 'r'; CascadeConfiguration = @{ Delete = 'Restrict' } }) }
        ) + $script:VerifyAnswers
        $r = Invoke-IpScript $Script @{ Verify = $true } $answers
        $r.Output | Should -Not -Match 'delete behaviour (could not be read|is )'
        $r.Output | Should -Match 'INFO\s+relationship delete behaviours match'
    }

    It 'Set-IpWizardRunSchema.ps1: a lookup is OK only with its delete behaviour (<Case>)' -ForEach @(
        @{ Case = 'not returned'; Relationships = @(); Ok = $false }
        @{ Case = 'as specified'; Relationships = @(@{ SchemaName = 'r'; CascadeConfiguration = @{ Delete = 'RemoveLink' } }); Ok = $true }
    ) {
        $answers = @(
            New-Answer "/Attributes\(LogicalName='sprk_completedbyid'\)/" @{ Targets = @('systemuser') }
            New-Answer "/Attributes\(LogicalName='sprk_completedbyid'\)\?" @{ LogicalName = 'sprk_completedbyid'; AttributeType = 'Lookup'; MetadataId = 'c'; RequiredLevel = @{ Value = 'None' } }
            New-Answer '/ManyToOneRelationships\?' @{ value = $Relationships }
        ) + $script:VerifyAnswers
        $r = Invoke-IpScript 'Set-IpWizardRunSchema.ps1' @{ Verify = $true } $answers
        if ($Ok) { $r.Output | Should -Match 'OK\s+sprk_ipwizardrun\.sprk_completedbyid \(Lookup\)' }
        else {
            $r.Output | Should -Match 'FAIL\s+sprk_ipwizardrun\.sprk_completedbyid delete behaviour could not be read, expected RemoveLink'
            $r.Output | Should -Not -Match 'OK\s+sprk_ipwizardrun\.sprk_completedbyid'
        }
    }
}

# Invoke-IpScript refuses an output that holds $Marker, which is in the message and the body of every failed call here.
Describe 'The IP schema scripts: the text of an error never reaches the output' {
    It '<Script>: -Verify names the step and the status' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Table = 'sprk_iptrademarkclass' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Table = 'sprk_iplinktype_ref' }
        @{ Script = 'Set-IpPartySchema.ps1'; Table = 'sprk_ipinventor' }
        @{ Script = 'Set-IpRecordSchema.ps1'; Table = 'sprk_ipfamily' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Table = 'sprk_iprenewal' }
        @{ Script = 'Set-IpWizardRunSchema.ps1'; Table = 'sprk_ipwizardrun' }
    ) {
        $answers = @(New-Answer '^GET GlobalOptionSetDefinitions' @{ MetadataId = 'g'; Options = @() })
        $r = Invoke-IpScript $Script @{ Verify = $true } $answers @(New-Fail '^GET EntityDefinitions' 403 $script:Marker)
        $r.Output | Should -Match "ERROR: checking table $Table failed: HTTP 403"
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: a run without a mode names the step and the status' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Says = 'reading table sprk_ipright' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Says = 'reading table sprk_ipright' }
        @{ Script = 'Set-IpPartySchema.ps1'; Says = 'table sprk_ipinventor' }
        @{ Script = 'Set-IpRecordSchema.ps1'; Says = 'global choice \w+' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Says = 'reading table sprk_ipright' }
        @{ Script = 'Set-IpWizardRunSchema.ps1'; Says = 'reading table sprk_ipfamily' }
    ) {
        $r = Invoke-IpScript $Script @{} @() @(New-Fail '^GET ' 403 $script:Marker)
        $r.Output | Should -Match "ERROR: $Says failed: HTTP 403"
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: -Apply names the table whose audit could not be enabled, and the column that could not be created' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Table = 'sprk_iptrademarkclass' }
        @{ Script = 'Set-IpRecordSchema.ps1'; Table = 'sprk_ipfamily' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Table = 'sprk_iprenewal' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Table = 'sprk_iprightlink' }
    ) {
        # Every table and choice is there, its primary name is as wanted, audit is off and no other column exists.
        $labels = Get-Content -Raw (Join-Path $script:Scripts $Script) | Select-String "Labels = @\(([^)]*)\)" -AllMatches | ForEach-Object { $_.Matches } | ForEach-Object { [regex]::Matches($_.Groups[1].Value, "'([^']*)'") } | ForEach-Object { $_.Groups[1].Value }
        $answers = @(
            New-Answer '^GET GlobalOptionSetDefinitions' @{ MetadataId = 'g'; Options = @($labels | ForEach-Object { @{ Value = 1; Label = @{ UserLocalizedLabel = @{ Label = $_ } } } }) }
            New-Answer "^GET .*'sprk_iplinktype_ref'\)/Attributes\(LogicalName='sprk_name'\)" @{ MaxLength = 200; RequiredLevel = @{ Value = 'SystemRequired' } }
            New-Answer "^GET .*Attributes\(LogicalName='sprk_name'\)" @{ MaxLength = 400; RequiredLevel = @{ Value = 'SystemRequired' } }
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)\?" @{ LogicalName = 't'; OwnershipType = 'UserOwned'; PrimaryNameAttribute = 'sprk_name'; EntitySetName = 'rows' }
            New-Answer "^GET EntityDefinitions\(LogicalName='\w+'\)$" @{ IsAuditEnabled = @{ Value = $false } }
            New-Answer '^GET .*Attributes\(LogicalName=' $null
            New-Answer '^GET ' @{ value = @(); '@odata.count' = 0 }
            New-Answer '^PUT .*Attributes' @{}
        )
        $r = Invoke-IpScript $Script @{ Apply = $true } $answers @((New-Fail "^PUT EntityDefinitions\(LogicalName='\w+'\)$" 403 $script:Marker), (New-Fail '^POST ' 400 $script:Marker))
        $r.Output | Should -Match "WARNING: could not enable audit on $Table \(HTTP 403\); reported as deferred"
        $r.Output | Should -Match 'ERROR: column \w+\.\w+ failed: HTTP 400'
        $r.ExitCode | Should -Be 1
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
        foreach ($s in 'Set-IpClassDesignSchema.ps1', 'Set-IpLinkSchema.ps1', 'Set-IpRecordSchema.ps1', 'Set-IpRenewalSchema.ps1') {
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

    It '<Script>: a stopped probe names the step and the status' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Says = 'writing a test row in sprk_ipfamily' }
        @{ Script = 'Set-IpLinkSchema.ps1'; Says = 'writing a test row in sprk_iplinktype_ref' }
        @{ Script = 'Set-IpRecordSchema.ps1'; Says = 'writing a test row in rows' }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Says = 'writing a test row in sprk_ipfamily' }
    ) {
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers @(New-Fail '^POST ' 403 $script:Marker)
        $r.Output | Should -Match "FAIL  probe stopped: -Probe: $Says failed: HTTP 403"
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: a test row that cannot be deleted, a write on another right and a retrieve by key are reported with the status' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1'; Lines = @('class 9 on another right was refused \(message: HTTP 403\)', 'retrieve by the right \+ class key failed: HTTP 403', 'retrieve by the right \+ item key failed: HTTP 403',
                'sprk_iptrademarkclass: retrieve by the source key failed: HTTP 403', 'sprk_ipdesignitem: retrieve by the source key failed: HTTP 403') }
        @{ Script = 'Set-IpLinkSchema.ps1'; Lines = @('retrieve by the source key failed: HTTP 403') }
        @{ Script = 'Set-IpRecordSchema.ps1'; Lines = @('retrieve by the identity key did not work\. Tried: \[sprk_officeid=<office id>,[^\]]*\] HTTP 403 \| \[_sprk_officeid_value=<office id>,[^\]]*\] HTTP 403 \| \[sprk_OfficeId=<office id>,[^\]]*\] HTTP 403') }
        @{ Script = 'Set-IpRenewalSchema.ps1'; Lines = @('period 4 on another right was refused \(message: HTTP 403\)', 'retrieve by the source key failed: HTTP 403') }
    ) {
        $fail = @((New-Fail '^DELETE ' 409 $script:Marker), (New-Fail '^POST .*on another right$' 403 $script:Marker), (New-Fail '^GET rows\(\w+=' 403 $script:Marker))
        $r = Invoke-IpScript $Script @{ Probe = $true } $script:ProbeAnswers $fail
        $r.Output | Should -Match 'FAIL  could not delete test row rows\(row-1\) : HTTP 409'
        foreach ($line in $Lines) { $r.Output | Should -Match "FAIL  $line" }
        $r.ExitCode | Should -Be 1
    }

    It '<Script>: a write that returns no id is not reported as written' -ForEach @(
        @{ Script = 'Set-IpClassDesignSchema.ps1' }
        @{ Script = 'Set-IpLinkSchema.ps1' }
        @{ Script = 'Set-IpRecordSchema.ps1' }
        @{ Script = 'Set-IpRenewalSchema.ps1' }
    ) {
        $r = Invoke-IpScript $Script @{ Probe = $true } (@(New-Answer '^POST ' @{}) + $script:ProbeAnswers)
        $r.Output | Should -Match 'FAIL  probe stopped: the write of a test row in \w+ returned no id'
        $r.Output | Should -Not -Match 'PASS .*written'
        $r.ExitCode | Should -Be 1
    }

    It 'Set-IpRecordSchema.ps1: a retrieve by the printed number that <Case> is <Kind>' -ForEach @(
        @{ Case = 'fails with HTTP 400'; Status = 400; Kind = 'INFO'; Says = 'is not possible \(no key exists on it\), as designed' }
        @{ Case = 'fails with HTTP 404'; Status = 404; Kind = 'INFO'; Says = 'is not possible \(no key exists on it\), as designed' }
        @{ Case = 'fails with HTTP 403'; Status = 403; Kind = 'FAIL'; Says = 'was not shown to be refused \(message: HTTP 403\)' }
        @{ Case = 'fails with HTTP 503'; Status = 503; Kind = 'FAIL'; Says = 'was not shown to be refused \(message: HTTP 503\)' }
        @{ Case = 'gets no answer'; Status = 0; Kind = 'FAIL'; Says = 'was not shown to be refused \(message: no HTTP status\)' }
        @{ Case = 'is answered'; Status = $null; Kind = 'FAIL'; Says = 'was answered; no key may exist on it' }
    ) {
        $fail = if ($null -ne $Status) { @(New-Fail '^GET rows\(sprk_applicationnumber=' $Status $script:Marker) } else { @() }
        $r = Invoke-IpScript 'Set-IpRecordSchema.ps1' @{ Probe = $true } $script:ProbeAnswers $fail
        $r.Output | Should -Match "$Kind  a retrieve by the PRINTED number as a key $Says"
        if ($Kind -eq 'FAIL') {
            $r.Output | Should -Not -Match 'as designed'
            $r.ExitCode | Should -Be 1
        } else { $r.Output | Should -Not -Match 'FAIL  a retrieve by the PRINTED number' }
    }

    It 'Set-IpRecordSchema.ps1: passes when every check is shown (must not fire)' {
        $answers = @(New-Answer '^GET rows\(sprk_officeid=' @{ sprk_applicationnumber = 'US 17/123,456' }) + $script:ProbeAnswers
        $r = Invoke-IpScript 'Set-IpRecordSchema.ps1' @{ Probe = $true } $answers @((New-Fail '^POST .*name=IP012 PROBE dup$' 412), (New-Fail '^GET rows\(sprk_applicationnumber=' 400))
        $r.Output | Should -Not -Match 'FAIL'
        $r.Output | Should -Match 'PASS  rows is empty again'
        $r.Output | Should -Match 'PROBE PASS'
        $r.ExitCode | Should -Be 0
    }

    It 'Set-IpRecordSchema.ps1: nothing is written when the number of rows is not returned' {
        $r = Invoke-IpScript 'Set-IpRecordSchema.ps1' @{ Probe = $true } (@(New-Answer '\$count=true' @{ value = @() }) + $script:ProbeAnswers)
        $r.Output | Should -Match 'ERROR: the number of rows of rows was not returned; -Probe only runs on a table that is shown to be empty\.'
        @($r.Calls | Where-Object { $_ -like 'POST *' }) | Should -BeNullOrEmpty
        $r.ExitCode | Should -Be 1
    }
}
