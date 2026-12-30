# Pester 5. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-EbillingDateOnlyColumns.Tests.ps1
# ebilling-r1 #3859. The script makes a ONE-WAY change, so these tests never run the file: they load its functions and constants from the syntax tree and drive them against a fake
# Dataverse that behaves as the documented one does: a Date Only column answers yyyy-MM-dd (the UTC date of what was stored) and refuses a
# timestamp. No environment, no network. The conversion itself is Microsoft's; the fake records that it was started. The client library is
# faked by small classes with Microsoft's names, so the script's own code calls them.

BeforeAll {
    $root = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    . (Join-Path $root 'scripts' 'lib' 'Publish-SolutionComponents.ps1')
    $script:Ast = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $root 'scripts' 'ebilling' 'Deploy-EbillingDateOnlyColumns.ps1'), [ref]$null, [ref]$null)
    $parts = @($script:Ast.EndBlock.Statements | Where-Object {
            $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] -or
            ($_ -is [System.Management.Automation.Language.AssignmentStatementAst] -and "$($_.Left)" -ne '$EnvironmentUrl') } | ForEach-Object { $_.Extent.Text })
    . ([scriptblock]::Create("using module '$(Join-Path $root 'scripts' 'ebilling' 'EbillingSchema.psm1')'`n$($parts -join "`n")"))
    if (-not ('Microsoft.Xrm.Sdk.OrganizationRequest' -as [type])) {
        Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Threading.Tasks;
public static class EbillingFixedToken { public static Func<string, Task<string>> For(string token) { return _ => Task.FromResult(token); } }
namespace Microsoft.Xrm.Sdk {
    public class OrganizationRequest { public string RequestName; public OrganizationRequest(string name) { RequestName = name; } }
    public class OrganizationResponse { public Dictionary<string, object> Results = new Dictionary<string, object>(); public Guid JobId; }
}
namespace Microsoft.PowerPlatform.Dataverse.Client {
    public class ServiceClient : IDisposable {
        public static string Fail = ""; public static List<string> Calls = new List<string>();
        public bool IsReady = true; public string LastError = "";   // as the real one: ready without a connection
        public ServiceClient(Uri url, Func<string, Task<string>> token, bool unique, object logger) { if (Fail == "create") throw new System.IO.FileNotFoundException("fake: Microsoft.Extensions.Logging.Abstractions"); }
        public Microsoft.Xrm.Sdk.OrganizationResponse Execute(Microsoft.Xrm.Sdk.OrganizationRequest r) {
            Calls.Add(r.RequestName);
            if (Fail == "call") throw new InvalidOperationException("fake: no connection");
            var answer = new Microsoft.Xrm.Sdk.OrganizationResponse();
            if (r.RequestName == "WhoAmI") answer.Results["UserId"] = new Guid("99999999-0000-0000-0000-000000000009");
            return answer;
        }
        public void Dispose() { }
    }
}
'@
    }
    $script:Env1 = 'https://example.crm.dynamics.com'
    $script:Inv = 'aaaaaaaa-0000-0000-0000-00000000000'      # + one digit
    $script:Evt = 'bbbbbbbb-0000-0000-0000-00000000000'
    $script:Users = @{   # systemuserid -> zone code
        '11111111-0000-0000-0000-000000000001' = 35    # Eastern
        '11111111-0000-0000-0000-000000000002' = 110   # Berlin, east of UTC
        '11111111-0000-0000-0000-000000000003' = 92    # UTC (the server's own user)
    }
    $script:East = '11111111-0000-0000-0000-000000000001'; $script:Berlin = '11111111-0000-0000-0000-000000000002'; $script:Server = '11111111-0000-0000-0000-000000000003'
    $script:ZoneNames = @{ 35 = 'Eastern Standard Time'; 110 = 'W. Europe Standard Time'; 92 = 'Coordinated Universal Time' }

    function New-Row([string]$Raw, [string]$By = $script:Server) { @{ Raw = $Raw; By = $By } }
    function New-FakeColumn([hashtable]$Rows) { @{ Behavior = 'UserLocal'; Format = 'DateOnly'; Rows = $Rows } }

    # The answer to a data request, with timestamps as DateTime, as Invoke-RestMethod gives them.
    function Get-FakeRow($Table, $Id) {
        $col = $script:Dv[$Table]; $row = $col.Rows[$Id]
        $value = if ($col.Behavior -eq 'DateOnly') { $row.Raw.Substring(0, 10) } else { [datetime]::Parse($row.Raw, [cultureinfo]::InvariantCulture, 'AdjustToUniversal') }
        $names = if ($Table -eq 'sprk_invoice') { 'sprk_invoiceid', 'sprk_invoicedate' } else { 'sprk_billingeventid', 'sprk_eventdate' }
        [pscustomobject]@{ $names[0] = $Id; $names[1] = $value; _createdby_value = $row.By; _modifiedby_value = $script:Server; _ownerid_value = 'cccccccc-0000-0000-0000-000000000001' }
    }

    function Invoke-FakeDv([string]$Path, [string]$Method, $Body, [hashtable]$ExtraHeaders) {
        if ($Method -ne 'GET') { $script:Writes.Add("$Method $Path") }
        switch -Regex ($Path) {
            "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes" {
                $table = $Matches[1]; $col = $script:Dv[$table]
                if ($Method -eq 'PUT') {
                    if ($script:Fail -eq 'put') { throw 'fake: the PUT failed' }
                    $ExtraHeaders['MSCRM.MergeLabels'] | Should -Be 'true'
                    $Body.Description | Should -Be 'keep me'   # the whole retrieved definition goes back
                    & $script:During.put
                    $col.Behavior = $Body.DateTimeBehavior.Value
                    return
                }
                return [pscustomobject]@{ Format = $col.Format; Description = 'keep me'; DateTimeBehavior = [pscustomobject]@{ Value = $col.Behavior }; CanChangeDateTimeBehavior = [pscustomobject]@{ Value = $true } }
            }
            '^sprk_(invoice|billingevent)s\?' {
                $table = "sprk_$($Matches[1])"
                $ids = @($script:Dv[$table].Rows.Keys | Sort-Object)
                if ($script:NoList -eq $table) { return [pscustomobject]@{ error = 'fake: not a list' } }
                # Two pages, so a run that does not follow the link misses rows.
                if ($Path -notlike '*page2' -and $ids.Count -gt 1) { return [pscustomobject]@{ value = @(Get-FakeRow $table $ids[0]); '@odata.nextLink' = "${table}s?page2" } }
                $rest = if ($Path -like '*page2') { @($ids | Select-Object -Skip 1) } else { $ids }
                return [pscustomobject]@{ value = @($rest | ForEach-Object { Get-FakeRow $table $_ }) }
            }
            '^sprk_(invoice|billingevent)s\((.+)\)$' {
                $table = "sprk_$($Matches[1])"; $id = $Matches[2]
                $Method | Should -Be 'PATCH'
                $ExtraHeaders['If-Match'] | Should -Be '*'
                $day = @($Body.Values)[0]
                if ($day -notmatch '^\d{4}-\d{2}-\d{2}$') { throw 'fake: HTTP 400, a Date Only column takes yyyy-MM-dd' }
                $script:Dv[$table].Rows[$id].Raw = "${day}T00:00:00Z"
                return
            }
            '^usersettingscollection\((.+)\)' { return $(if ($script:Users.ContainsKey($Matches[1])) { [pscustomobject]@{ timezonecode = $script:Users[$Matches[1]] } }) }
            'timezonecode eq (\d+)$' { return [pscustomobject]@{ value = @([pscustomobject]@{ standardname = $script:ZoneNames[[int]$Matches[1]]; userinterfacename = '' }) } }
            '^asyncoperations' {
                if (-not $script:Job) { $e = [Exception]::new('fake: HTTP 404'); $e.Data['Status'] = 404; throw $e }
                return $script:Job
            }
            '^solutions\?.*SpaarkeMaster.*ismanaged eq true$' { return [pscustomobject]@{ value = @(if ($script:Managed) { [pscustomobject]@{ uniquename = 'SpaarkeMaster' } }) } }
            '^systemusers\(99999999-0000-0000-0000-000000000009\)/systemuserroles_association' { return [pscustomobject]@{ value = @($script:Roles) } }
            '^EntityDefinitions\(LogicalName=''sprk_fieldmappingrule''\)' { return [pscustomobject]@{ EntitySetName = 'sprk_fieldmappingrules' } }
            '^EntityDefinitions' { return $null }
            '^sprk_fieldmappingrules\?' { return [pscustomobject]@{ value = @($script:Mappings) } }
        }
        throw "fake Dataverse: unexpected call $Method $Path"
    }

    function Invoke-Run([switch]$Write, [switch]$Check, [string]$Corrections, [bool]$AllowPending = $false) {
        $script:Zones = @{}
        $script:Log = @()
        return Invoke-DateOnlyScript -Environment $script:Env1 -Path $script:File -Corrections $Corrections -ClientFolder 'client' -Write ([bool]$Write) -Check ([bool]$Check) -AllowPending $AllowPending
    }
    function Get-Saved([string]$Table) { (Get-Content -LiteralPath $script:File -Raw | ConvertFrom-Json -AsHashtable).tables[$Table] }
    function New-CorrectionsFile([string[]]$Lines) { $f = Join-Path $TestDrive 'fix.csv'; @('table,id,date') + $Lines | Set-Content -LiteralPath $f; return $f }
}

Describe 'Deploy-EbillingDateOnlyColumns' {
    BeforeEach {
        $script:File = Join-Path $TestDrive 'values.json'
        Remove-Item -LiteralPath $script:File -ErrorAction SilentlyContinue
        $script:Writes = [System.Collections.Generic.List[string]]::new()
        $script:Converted = [System.Collections.Generic.List[string]]::new()
        $script:During = @{ client = { }; put = { }; convert = { } }   # what somebody else does meanwhile
        $script:NoList = ''; $script:Managed = $false
        $script:Roles = @([pscustomobject]@{ name = 'Systemadministrator'; _roletemplateid_value = '627090ff-40a3-4053-8790-584edc5be201' })
        [Microsoft.PowerPlatform.Dataverse.Client.ServiceClient]::Fail = ''
        [Microsoft.PowerPlatform.Dataverse.Client.ServiceClient]::Calls.Clear()
        $script:Fail = ''; $script:Mappings = @(); $script:Pending = @(); $script:Gap = $null
        $script:Job = [pscustomobject]@{ statecode = 3; statuscode = 30; message = 'Rows converted: 1. Rows not converted: 0' }
        # As dev: server-written midnights, and one invoice typed on a form by an Eastern user.
        $script:Dv = @{
            sprk_invoice = New-FakeColumn @{ "${Inv}1" = (New-Row '2026-10-01T00:00:00Z'); "${Inv}2" = (New-Row '2026-10-31T00:00:00Z'); "${Inv}3" = (New-Row '2026-12-01T05:00:00Z' $East) }
            sprk_billingevent = New-FakeColumn @{ "${Evt}1" = (New-Row '2026-10-01T00:00:00Z'); "${Evt}2" = (New-Row '2026-09-30T00:00:00Z') }
        }
        Mock Invoke-Dv { Invoke-FakeDv $Path $(if ($Method) { $Method } else { 'GET' }) $Body $ExtraHeaders }
        Mock Get-DvOrNull { try { Invoke-FakeDv $Path 'GET' $null @{} } catch { if ($_.Exception.Data['Status'] -ne 404) { throw } } }
        Mock Get-DataverseToken { 'token' }
        Mock Get-ReadAllRowsGap { $script:Gap }
        Mock Get-DataverseApiContext { @{} }
        Mock Get-EntityPublishCollateral { $script:Pending }
        Mock Invoke-PublishXml { $script:Writes.Add("PUBLISH $ParameterXml") }
        Mock Import-DataverseClient { if ($script:Fail -eq 'client') { throw [EscalationException]::new('fake: no client library') }; & $script:During.client }
        Mock Start-DateConversion { & $script:During.convert; $script:Converted.Add("$Table.$Column"); "job$($script:Converted.Count)" }
        Mock Start-Sleep { }
        Mock Write-Host { $script:Log += "$Object" }
    }

    Context 'dry run' {
        It 'saves every value with its class and writes nothing to Dataverse' {
            Invoke-Run | Should -Be 0
            $script:Writes | Should -BeNullOrEmpty
            $script:Converted | Should -BeNullOrEmpty
            $saved = Get-Saved 'sprk_invoice'
            $saved.state | Should -Be 'read'
            $saved.rows.Count | Should -Be 3
            $form = $saved.rows | Where-Object { $_.id -eq "${Inv}3" }
            $form.population | Should -Be 'FormEntry'
            $form.zone | Should -Be 'Eastern Standard Time'
            $form.picked | Should -Be '2026-12-01'
            (Get-Saved 'sprk_billingevent').rows.population | Should -Be @('UtcMidnight', 'UtcMidnight')
        }

        It 'stops on <why>, names the row, and still saves the values' -ForEach @(
            @{ why = 'a value that fits no way of writing it'; raw = '2026-10-07T01:05:39Z'; who = 1; words = '*fits no known way*' }
            @{ why = 'a date typed east of UTC (its UTC date is the day before)'; raw = '2026-09-30T22:00:00Z'; who = 2; words = '*picked as 2026-10-01*keep 2026-09-30*' }
        ) {
            $script:Dv.sprk_billingevent.Rows["${Evt}2"] = New-Row $raw $(if ($who -eq 1) { $East } else { $Berlin })
            Invoke-Run | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
            ($script:Log -join "`n") | Should -BeLike $words
            ($script:Log -join "`n") | Should -BeLike "*${Evt}2*"
            (Get-Saved 'sprk_billingevent').rows.Count | Should -Be 2
        }

        It 'stops when the caller may not see every row' {
            $script:Gap = 'cannot confirm every row can be read'
            Invoke-Run | Should -Be 2
        }

        It 'fails on an answer without a value list, and does not take it for an empty table' {
            $script:NoList = 'sprk_billingevent'
            Invoke-Run | Should -Be 1
            ($script:Log -join "`n") | Should -BeLike '*without a value list*sprk_billingevents*'
            Test-Path -LiteralPath $script:File | Should -BeFalse
        }

        It 'names a mapping rule that writes one of the columns' {
            $script:Mappings = @([pscustomobject]@{ sprk_fieldmappingruleid = 'rule-7' })
            Invoke-Run | Should -Be 0
            ($script:Log -join "`n") | Should -BeLike '*sprk_fieldmappingrule rule-7 writes sprk_invoicedate*'
        }
    }

    Context 'apply' {
        It 'changes, publishes and compares each table, and converts only the one that has a time of day' {
            Invoke-Run -Write | Should -Be 0
            $script:Dv.sprk_invoice.Behavior | Should -Be 'DateOnly'
            $script:Dv.sprk_billingevent.Behavior | Should -Be 'DateOnly'
            $script:Converted | Should -Be @('sprk_invoice.sprk_invoicedate')
            @($script:Writes | Where-Object { $_ -like 'PUBLISH*' }) | Should -Be @(
                'PUBLISH <importexportxml><entities><entity>sprk_invoice</entity></entities></importexportxml>',
                'PUBLISH <importexportxml><entities><entity>sprk_billingevent</entity></entities></importexportxml>')
            @($script:Writes | Where-Object { $_ -like 'PATCH*' }) | Should -BeNullOrEmpty
            $saved = Get-Saved 'sprk_invoice'
            $saved.state | Should -Be 'done'
            $saved.jobId | Should -Be 'job1'
            ($saved.rows | Where-Object { $_.id -eq "${Inv}3" }).after | Should -Be '2026-12-01'
        }

        It 'changes nothing on a second run' {
            Invoke-Run -Write | Should -Be 0
            $before = Get-Content -LiteralPath $script:File -Raw
            $script:Writes.Clear(); $script:Converted.Clear()
            Invoke-Run -Write | Should -Be 0
            $script:Writes | Should -BeNullOrEmpty
            $script:Converted | Should -BeNullOrEmpty
            Get-Content -LiteralPath $script:File -Raw | Should -Be $before
        }

        It 'writes nothing to either table while the second one has a value to decide' {
            $script:Dv.sprk_billingevent.Rows["${Evt}2"] = New-Row '2026-09-30T22:00:00Z' $Berlin
            Invoke-Run -Write | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'writes the day of the corrections list, only to that row' {
            $script:Dv.sprk_billingevent.Rows["${Evt}2"] = New-Row '2026-09-30T22:00:00Z' $Berlin
            Invoke-Run -Write -Corrections (New-CorrectionsFile "sprk_billingevent,${Evt}2,2026-10-01") | Should -Be 0
            @($script:Writes | Where-Object { $_ -like 'PATCH*' }) | Should -Be @("PATCH sprk_billingevents(${Evt}2)")
            $script:Dv.sprk_billingevent.Rows["${Evt}2"].Raw | Should -Be '2026-10-01T00:00:00Z'
            Invoke-Run -Check | Should -Be 0
        }

        It 'stops before any write on <why>' -ForEach @(
            @{ why = 'a correction for an unknown row'; line = 'sprk_invoice,dddddddd-0000-0000-0000-000000000001,2026-10-01' }
            @{ why = 'a correction that is not a date'; line = 'sprk_invoice,aaaaaaaa-0000-0000-0000-000000000001,10/1/2026' }
            @{ why = 'a correction for another table'; line = 'sprk_matter,aaaaaaaa-0000-0000-0000-000000000001,2026-10-01' }
        ) {
            Invoke-Run -Write -Corrections (New-CorrectionsFile $line) | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'stops before any write when the client library is missing or no file is given' {
            $script:Fail = 'client'
            Invoke-Run -Write | Should -Be 2
            $script:Fail = ''
            $script:File = ''
            Invoke-Run -Write | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'stops on a pending form or view of the table, unless told to go on' {
            $script:Pending = @('savedqueries: Somebody''s view (1)')
            Invoke-Run -Write | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
            Invoke-Run -Write -AllowPending $true | Should -Be 0
        }

        It 'continues a run that stopped after the change, with the values read before it' {
            $script:Job = [pscustomobject]@{ statecode = 3; statuscode = 31; message = 'failed' }
            Invoke-Run -Write | Should -Be 1
            $script:Dv.sprk_invoice.Behavior | Should -Be 'DateOnly'
            $script:Dv.sprk_billingevent.Behavior | Should -Be 'UserLocal'
            (Get-Saved 'sprk_invoice').state | Should -Be 'applying'
            $script:Job = [pscustomobject]@{ statecode = 3; statuscode = 30; message = 'Rows not converted: 0' }
            Invoke-Run -Write | Should -Be 0
            $script:Converted.Count | Should -Be 2
            $saved = Get-Saved 'sprk_invoice'
            $saved.state | Should -Be 'done'
            ($saved.rows | Where-Object { $_.id -eq "${Inv}3" }).raw.ToUniversalTime().Hour | Should -Be 5   # still the before-state
            $script:Dv.sprk_billingevent.Behavior | Should -Be 'DateOnly'
        }

        It 'stops before any write when <why>' -ForEach @(
            @{ why = 'the client cannot be created (a file is missing from the folder)'; fail = 'create'; role = $true; words = '*Microsoft.Extensions.Logging.Abstractions*' }
            @{ why = 'the client cannot call Dataverse, although it says it is ready'; fail = 'call'; role = $true; words = '*fake: no connection*' }
            @{ why = 'the caller is not a System Administrator'; fail = ''; role = $false; words = '*does not hold the System Administrator role*' }
        ) {
            [Microsoft.PowerPlatform.Dataverse.Client.ServiceClient]::Fail = $fail
            if (-not $role) { $script:Roles = @([pscustomobject]@{ name = 'System Administrator'; _roletemplateid_value = $null }) }   # a copy with the same name
            Invoke-Run -Write | Should -Be 2
            ($script:Log -join "`n") | Should -BeLike $words
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'proves the client with a WhoAmI before the first write, also when no value needs the conversion' {
            $script:Dv.sprk_invoice.Rows.Remove("${Inv}3")
            $script:During.put = { [Microsoft.PowerPlatform.Dataverse.Client.ServiceClient]::Calls | Should -Be @('WhoAmI') }
            Invoke-Run -Write | Should -Be 0
            $script:Converted | Should -BeNullOrEmpty
        }

        It 'reads a table again right before its change: converts what was typed meanwhile, and saves it' {
            $script:During.convert = { $script:Dv.sprk_billingevent.Rows["${Evt}5"] = New-Row '2026-11-02T05:00:00Z' $East }   # during the invoice step
            Invoke-Run -Write | Should -Be 0
            $script:Converted | Should -Be @('sprk_invoice.sprk_invoicedate', 'sprk_billingevent.sprk_eventdate')
            ((Get-Saved 'sprk_billingevent').rows | Where-Object { $_.id -eq "${Evt}5" }).population | Should -Be 'FormEntry'
        }

        It 'stops at a new value to decide: exit 2 at the first table, 1 at the second, and that table is not changed' {
            $script:During.client = { $script:Dv.sprk_invoice.Rows["${Inv}5"] = New-Row '2026-10-07T01:05:39Z' }
            Invoke-Run -Write | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
            ($script:Log -join "`n") | Should -BeLike "*${Inv}5: 2026-10-07T01:05:39Z fits no known way*"
            (Get-Saved 'sprk_invoice').rows.Count | Should -Be 4
            $script:Dv.sprk_invoice.Rows.Remove("${Inv}5"); $script:During.client = { }
            $script:During.convert = { $script:Dv.sprk_billingevent.Rows["${Evt}5"] = New-Row '2026-09-30T22:00:00Z' $Berlin }
            Invoke-Run -Write | Should -Be 1
            $script:Dv.sprk_invoice.Behavior | Should -Be 'DateOnly'
            $script:Dv.sprk_billingevent.Behavior | Should -Be 'UserLocal'
            ($script:Log -join "`n") | Should -BeLike "*sprk_billingevent was not changed*${Evt}5*picked as 2026-10-01*"
        }

        It 'stops when a row with a correction was edited while it ran' {
            $script:Dv.sprk_invoice.Rows["${Inv}2"] = New-Row '2026-09-30T22:00:00Z' $Berlin
            $script:During.client = { $script:Dv.sprk_invoice.Rows["${Inv}2"] = New-Row '2026-11-15T00:00:00Z' }
            Invoke-Run -Write -Corrections (New-CorrectionsFile "sprk_invoice,${Inv}2,2026-10-01") | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
            ($script:Log -join "`n") | Should -BeLike "*${Inv}2: changed from 2026-09-30T22:00:00Z to 2026-11-15T00:00:00Z*check its correction*"
        }

        It 'stops once when a row with a correction was edited since the dry run; the next run takes the correction as checked' {
            $script:Dv.sprk_invoice.Rows["${Inv}2"] = New-Row '2026-09-30T22:00:00Z' $Berlin
            $csv = New-CorrectionsFile "sprk_invoice,${Inv}2,2026-10-01"
            Invoke-Run | Should -Be 2   # the first dry run, without the corrections it asks for
            $script:Dv.sprk_invoice.Rows["${Inv}2"] = New-Row '2026-11-15T00:00:00Z'
            Invoke-Run -Write -Corrections $csv | Should -Be 2
            $script:Writes | Should -BeNullOrEmpty
            ($script:Log -join "`n") | Should -BeLike "*${Inv}2: changed from 2026-09-30T22:00:00Z to 2026-11-15T00:00:00Z*check its correction*"
            Invoke-Run -Write -Corrections $csv | Should -Be 0
        }

        It 'prints the id of a row added after the last read' {
            $script:During.put = { if (-not $script:Dv.sprk_invoice.Rows.ContainsKey("${Inv}7")) { $script:Dv.sprk_invoice.Rows["${Inv}7"] = New-Row '2026-11-02T05:00:00Z' $East } }
            Invoke-Run -Write | Should -Be 0
            ($script:Log -join "`n") | Should -BeLike "*LOOK AT 1 row(s)*${Inv}7*"
        }

        It 'does not pass over a column that is already Date Only while its old values were never saved' {
            $script:Dv.sprk_invoice.Behavior = 'DateOnly'; $script:Dv.sprk_billingevent.Behavior = 'DateOnly'
            Invoke-Run -Write | Should -Be 2
            ($script:Log -join "`n") | Should -BeLike '*sprk_invoicedate is already Date Only*no values of it*sprk_eventdate is already Date Only*'
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'starts a new conversion on the next run when the saved job no longer exists' {
            $script:Job = $null
            Invoke-Run -Write | Should -Be 1
            ($script:Log -join "`n") | Should -BeLike '*job1 no longer exists*'
            (Get-Saved 'sprk_invoice').jobId | Should -BeNullOrEmpty
            $script:Job = [pscustomobject]@{ statecode = 3; statuscode = 30; message = 'Rows not converted: 0' }
            Invoke-Run -Write | Should -Be 0
            (Get-Saved 'sprk_invoice').jobId | Should -Be 'job2'
        }

        It 'fails when a job says that rows were not converted' {
            $script:Job.message = 'Rows converted: 0. Rows not converted: 1'
            Invoke-Run -Write | Should -Be 1
        }

        It 'fails and names the row when a stored day is not the expected one' {
            Mock Start-DateConversion { $script:Dv.sprk_invoice.Rows["${Inv}3"].Raw = '2026-11-30T00:00:00Z'; 'job1' }
            Invoke-Run -Write | Should -Be 1
            ($script:Log -join "`n") | Should -BeLike "*${Inv}3 is 2026-11-30, expected 2026-12-01*"
            (Get-Saved 'sprk_invoice').state | Should -Be 'applying'
        }

        It 'refuses the values file of another environment' {
            Invoke-Run | Should -Be 0
            $script:Env1 = 'https://other.crm.dynamics.com'
            try { Invoke-Run -Write | Should -Be 2 } finally { $script:Env1 = 'https://example.crm.dynamics.com' }
            $script:Writes | Should -BeNullOrEmpty
        }
    }

    Context 'managed SpaarkeMaster' {
        BeforeEach { $script:Managed = $true }

        It 'never changes the column: the dry run and the refusal say what comes next' {
            Invoke-Run | Should -Be 0
            ($script:Log -join "`n") | Should -BeLike '*NEXT: SpaarkeMaster is installed managed here*same -ValuesFile*'
            Invoke-Run -Write | Should -Be 2
            ($script:Log -join "`n") | Should -BeLike '*sprk_invoice and sprk_billingevent must not be changed by this script*'
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'dry run, import, -Apply with the same file: no PUT, and the values read before the import are converted and compared' {
            Invoke-Run | Should -Be 0
            $script:Dv.sprk_invoice.Behavior = 'DateOnly'; $script:Dv.sprk_billingevent.Behavior = 'DateOnly'   # the import
            Invoke-Run -Write | Should -Be 0
            @($script:Writes | Where-Object { $_ -like 'PUT*' }) | Should -BeNullOrEmpty
            $script:Converted | Should -Be @('sprk_invoice.sprk_invoicedate')
            ((Get-Saved 'sprk_invoice').rows | Where-Object { $_.id -eq "${Inv}3" }).raw.ToUniversalTime().Hour | Should -Be 5   # still the before-state
            Invoke-Run -Check | Should -Be 0
        }
    }

    Context 'verify' {
        It 'exits 1 before the change and 0 after it, and never writes' {
            Invoke-Run -Check | Should -Be 1
            Invoke-Run -Write | Should -Be 0
            $script:Writes.Clear()
            Invoke-Run -Check | Should -Be 0
            $script:Writes | Should -BeNullOrEmpty
        }

        It 'exits 1 when the named values file is missing or lacks a table' {
            Invoke-Run -Write | Should -Be 0
            $f = Get-Content -LiteralPath $script:File -Raw | ConvertFrom-Json -AsHashtable
            $f.tables.Remove('sprk_billingevent')
            $f | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $script:File
            Invoke-Run -Check | Should -Be 1
            ($script:Log -join "`n") | Should -BeLike '*has no values of sprk_billingevent*'
            Remove-Item -LiteralPath $script:File
            Invoke-Run -Check | Should -Be 1
            ($script:Log -join "`n") | Should -BeLike '*values.json does not exist*'
        }

        It 'says that it compared no values when no file is named' {
            Invoke-Run -Write | Should -Be 0
            $script:File = ''
            Invoke-Run -Check | Should -Be 0
            ($script:Log -join "`n") | Should -BeLike '*behaviour only, values not compared*'
        }

        It 'exits 1 when a value is not the day in the values file' {
            Invoke-Run -Write | Should -Be 0
            $script:Dv.sprk_invoice.Rows["${Inv}1"].Raw = '2026-09-30T00:00:00Z'
            Invoke-Run -Check | Should -Be 1
            ($script:Log -join "`n") | Should -BeLike "*${Inv}1 is 2026-09-30, the values file says 2026-10-01*"
        }
    }
}

Describe 'the parameters' {
    It 'the environment must be named: no default' {
        $p = $script:Ast.ParamBlock.Parameters | Where-Object { "$($_.Name)" -eq '$EnvironmentUrl' }
        $p.DefaultValue | Should -BeNullOrEmpty
        "$($p.Attributes)" | Should -BeLike '*Parameter(Mandatory)*'
    }
}
