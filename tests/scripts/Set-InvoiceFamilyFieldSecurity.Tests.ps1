# Pester 5.7.1 (6.x does not load the containers here). Run: Invoke-Pester tests/scripts/Set-InvoiceFamilyFieldSecurity.Tests.ps1
# #2799 (unified-access-control-r2): scripts/Set-InvoiceFamilyFieldSecurity.ps1 -> scripts/Set-DocumentPointerFieldSecurity.ps1
# -Target InvoiceFamilyLinks over a mocked Dataverse. Pins: the 24 columns come from scripts/common/InvoiceFamilyLockedColumns.psd1;
# a deployed web resource that writes a locked column ON A FAMILY TABLE makes -Apply refuse with nothing written (fail closed),
# and a dry run reports the same finding without refusing; the same column written on sprk_event does not block; -Apply
# needs -BffWritesInvoiceFamilyLinksAsApp; on a clean environment -Apply secures every column, grants both profiles and
# publishes the six tables; -Verify fails on an unsecured column and on a business unit default team without the reader.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:EntryPoint = Join-Path $script:RepoRoot 'scripts' 'Set-InvoiceFamilyFieldSecurity.ps1'
    $script:Url = 'https://example.crm.dynamics.com'
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }

    $list = Import-PowerShellDataFile -LiteralPath (Join-Path $script:RepoRoot 'scripts' 'common' 'InvoiceFamilyLockedColumns.psd1')
    $script:Pairs = @($list.Keys | Sort-Object | ForEach-Object { $t = $_; $list[$t].Columns | ForEach-Object { "$t.$_" } })
    $script:Tables = @($list.Keys | Sort-Object)
    $script:BffAppId = 'aaaaaaaa-0000-4000-8000-000000000001'

    $script:StaleBundle = 'await t.updateRecord("sprk_invoice",o,{"sprk_Matter@odata.bind":`/sprk_matters(${i})`})'
    $script:EventWrite = 'await t.updateRecord("sprk_event",o,{"sprk_Matter@odata.bind":`/sprk_matters(${i})`})'

    function Reset-World([ValidateSet('Before', 'Locked')][string]$State, [string[]]$WebResources = @()) {
        $ids = @{
            Root = '00000000-0000-4000-8000-000000000001'; Unit1 = '00000000-0000-4000-8000-000000000002'
            RootTeam = '00000000-0000-4000-8000-000000000011'; Unit1Team = '00000000-0000-4000-8000-000000000012'
            BffUser = '00000000-0000-4000-8000-000000000021'; Reader = '00000000-0000-4000-8000-000000000031'
            Writer = '00000000-0000-4000-8000-000000000032'; Solution = '00000000-0000-4000-8000-000000000041'
        }
        $locked = $State -eq 'Locked'
        $world = @{
            Ids = $ids; Pairs = $script:Pairs; BffAppId = $script:BffAppId
            ReaderTeams = [System.Collections.Generic.List[string]]@($ids.RootTeam, $ids.Unit1Team)
            Secured = @{}; Perms = @{}
            AllowWrites = $false
            Writes = [System.Collections.Generic.List[string]]::new()
            PublishXml = $null
            WebResources = @($WebResources)
            # Review 2: a column's navigation property name when it is not the column's own ('table.column' -> name).
            NavNames = @{}
            # A metadata cache that has not caught up: a read WITHOUT 'Consistency: Strong' sees IsSecured = false.
            StaleMetadata = $false
            # Review 2: the System Administrator role's holders (enabled users, application users, teams).
            SysAdminUsers = @(
                [pscustomobject]@{ fullname = 'Alice Admin'; applicationid = $null; isdisabled = $false }
                [pscustomobject]@{ fullname = 'Bob Admin'; applicationid = $null; isdisabled = $false }
                [pscustomobject]@{ fullname = 'Retired Admin'; applicationid = $null; isdisabled = $true }
                [pscustomobject]@{ fullname = 'Spaarke BFF App'; applicationid = $script:BffAppId; isdisabled = $false }
            )
            SysAdminTeams = @([pscustomobject]@{ name = 'Platform Ops Team' })
        }
        foreach ($p in $script:Pairs) {
            $world.Secured[$p] = $locked
            if ($locked) {
                $world.Perms["$($ids.Reader)|$p"] = @{ canread = 4; cancreate = 0; canupdate = 0 }
                $world.Perms["$($ids.Writer)|$p"] = @{ canread = 4; cancreate = 4; canupdate = 4 }
            }
        }
        $global:InvoiceFamilyLockTestWorld = $world
    }

    function Invoke-Script([hashtable]$Extra = @{}) {
        $arguments = @{ EnvironmentUrl = $script:Url; BffApplicationIds = @($script:BffAppId) }
        foreach ($k in $Extra.Keys) { $arguments[$k] = $Extra[$k] }
        $global:LASTEXITCODE = 0
        try {
            $output = & $script:EntryPoint @arguments 6>&1 2>&1 | Out-String
            [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output; Error = $null }
        } catch {
            [pscustomobject]@{ ExitCode = -1; Output = ''; Error = $_.Exception.Message }
        }
    }
}

AfterAll {
    Remove-Variable -Scope Global -Name 'InvoiceFamilyLockTestWorld' -ErrorAction SilentlyContinue
}

Describe 'Set-InvoiceFamilyFieldSecurity.ps1 (mocked Dataverse)' {
    BeforeEach {
        Reset-World 'Before'
        Mock az { 'test-token' }
        Mock Invoke-RestMethod {
            $w = $global:InvoiceFamilyLockTestWorld
            $ids = $w.Ids
            $u = [uri]::UnescapeDataString([string]$Uri)
            $teamRow = {
                param($id)
                $name = switch ($id) { $ids.RootTeam { 'Spaarke' } $ids.Unit1Team { 'Unit 1' } }
                [pscustomobject]@{ teamid = $id; name = $name; isdefault = $true }
            }

            if ($Method -ne 'Get') {
                if (-not $w.AllowWrites) { throw "Test: the script wrote ($Method $u)." }
                $path = $u -replace '^https://[^/]+/api/data/v9\.2/', ''
                $w.Writes.Add("$Method $path")
                $b = if ($Body) { $Body | ConvertFrom-Json -AsHashtable } else { @{} }
                if ($Method -eq 'Put' -and $path -match "EntityDefinitions\(LogicalName='([^']+)'\)/Attributes\(LogicalName='([^']+)'\)") {
                    $w.Secured["$($Matches[1]).$($Matches[2])"] = [bool]$b.IsSecured; return
                }
                if ($path -eq 'fieldpermissions') {
                    $profileId = $b['fieldsecurityprofileid@odata.bind'] -replace '.*\(([^)]+)\)$', '$1'
                    $w.Perms["$profileId|$($b.entityname).$($b.attributelogicalname)"] = @{ canread = $b.canread; cancreate = $b.cancreate; canupdate = $b.canupdate }
                    return
                }
                if ($path -eq 'PublishXml') { $w.PublishXml = $b.ParameterXml; return }
                throw "Test: unexpected write ($Method $path)."
            }

            if ($u -match '/organizations\?') { return @{ value = @([pscustomobject]@{ name = 'test' }) } }
            if ($u -match "/fieldsecurityprofiles\?.*name eq '([^']+)'") {
                $name = $Matches[1]
                if ($name -eq 'Spaarke BFF-Managed Field Readers') {
                    return @{ value = @([pscustomobject]@{ fieldsecurityprofileid = $ids.Reader; name = $name
                                teamprofiles_association = @($w.ReaderTeams | ForEach-Object { & $teamRow $_ }); systemuserprofiles_association = @() }) }
                }
                if ($name -eq 'Spaarke BFF-Managed Field Writers') {
                    return @{ value = @([pscustomobject]@{ fieldsecurityprofileid = $ids.Writer; name = $name; teamprofiles_association = @()
                                systemuserprofiles_association = @([pscustomobject]@{ systemuserid = $ids.BffUser; fullname = 'BFF'; applicationid = $w.BffAppId }) }) }
                }
                return @{ value = @() }
            }
            if ($u -match '/solutions\?') { return @{ value = @([pscustomobject]@{ solutionid = $ids.Solution }) } }
            if ($u -match '/solutioncomponents\?') {
                $rows = @(
                    [pscustomobject]@{ objectid = $ids.Reader; componenttype = 70; rootcomponentbehavior = $null }
                    [pscustomobject]@{ objectid = $ids.Writer; componenttype = 70; rootcomponentbehavior = $null }
                )
                foreach ($t in @($w.Pairs | ForEach-Object { ($_ -split '\.')[0] } | Select-Object -Unique)) { $rows += [pscustomobject]@{ objectid = "meta-$t"; componenttype = 1; rootcomponentbehavior = 0 } }
                return @{ value = $rows }
            }
            if ($u -match '/teams\?') {
                return @{ value = @(
                        [pscustomobject]@{ teamid = $ids.RootTeam; name = 'Spaarke'; _businessunitid_value = $ids.Root; businessunitid = [pscustomobject]@{ name = 'Spaarke' } }
                        [pscustomobject]@{ teamid = $ids.Unit1Team; name = 'Unit 1'; _businessunitid_value = $ids.Unit1; businessunitid = [pscustomobject]@{ name = 'Unit 1' } }
                    ) }
            }
            if ($u -match '/businessunits\?') { return @{ value = @() } }
            if ($u -match '/systemusers\?.*applicationid eq ([0-9a-f-]+)') {
                if ($Matches[1] -eq $w.BffAppId) { return @{ value = @([pscustomobject]@{ systemuserid = $ids.BffUser; fullname = 'BFF' }) } }
                return @{ value = @() }
            }
            # System Administrator by its template id under another name, and a role that only has the name.
            if ($u -match '/roles\?\$select=roleid,_parentrootroleid_value,_roletemplateid_value$') {
                return @{ value = @(
                        [pscustomobject]@{ roleid = 'sysadmin-role'; name = 'Systemadministrator'; _parentrootroleid_value = 'sysadmin-role'; _roletemplateid_value = '627090ff-40a3-4053-8790-584edc5be201' }
                        [pscustomobject]@{ roleid = 'named-role'; name = 'System Administrator'; _parentrootroleid_value = 'named-role'; _roletemplateid_value = $null }) }
            }
            if ($u -match '/roles\(named-role\)/systemuserroles_association\?') { return @{ value = @([pscustomobject]@{ fullname = 'Nora Named'; applicationid = $null; isdisabled = $false }) } }
            if ($u -match '/roles\(named-role\)/teamroles_association\?') { return @{ value = @() } }
            if ($u -match '/roles\(sysadmin-role\)/systemuserroles_association\?') { return @{ value = @($w.SysAdminUsers) } }
            if ($u -match '/roles\(sysadmin-role\)/teamroles_association\?') { return @{ value = @($w.SysAdminTeams) } }
            if ($u -match '/roles\?') { return @{ value = @() } }
            if ($u -match "/EntityDefinitions\(LogicalName='([^']+)'\)/ManyToOneRelationships\?") {
                $t = $Matches[1]
                return @{ value = @($w.Pairs | Where-Object { $_ -like "$t.*" } | ForEach-Object {
                            $c = ($_ -split '\.')[1]
                            $nav = if ($w.NavNames.ContainsKey($_)) { $w.NavNames[$_] } else { $c }
                            [pscustomobject]@{ ReferencingAttribute = $c; ReferencingEntityNavigationPropertyName = $nav } }) }
            }
            if ($u -match "/EntityDefinitions\(LogicalName='([^']+)'\)/Attributes\(LogicalName='([^']+)'\)(\?\`$select=(\w+))?$") {
                $key = "$($Matches[1]).$($Matches[2])"
                if ($key -notin $w.Pairs) { throw "Test: no such column $key" }
                $strong = $Headers -and $Headers['Consistency'] -eq 'Strong'
                if ($Matches[4] -eq 'IsSecured') { return [pscustomobject]@{ IsSecured = ($w.Secured[$key] -and ($strong -or -not $w.StaleMetadata)) } }
                if ($Matches[4] -eq 'LogicalName') { return [pscustomobject]@{ LogicalName = $Matches[2] } }
                return [pscustomobject]@{ '@odata.type' = '#Microsoft.Dynamics.CRM.LookupAttributeMetadata'; LogicalName = $Matches[2]; IsSecured = $w.Secured[$key] }
            }
            if ($u -match "/EntityDefinitions\(LogicalName='([^']+)'\)\?\`$select=MetadataId") { return [pscustomobject]@{ MetadataId = "meta-$($Matches[1])" } }
            if ($u -match '/webresourceset\?') {
                $i = 0
                return @{ value = @($w.WebResources | ForEach-Object {
                            $i++; [pscustomobject]@{ name = "sprk_wr$i"; webresourcetype = 3; content = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_)) } }) }
            }
            if ($u -match "/fieldpermissions\?.*\`$expand=fieldsecurityprofileid.*entityname eq '([^']+)' and attributelogicalname eq '([^']+)'") { return @{ value = @() } }
            if ($u -match "/fieldpermissions\?.*_fieldsecurityprofileid_value eq ([0-9a-f-]+) and entityname eq '([^']+)' and attributelogicalname eq '([^']+)'") {
                $perm = $w.Perms["$($Matches[1])|$($Matches[2]).$($Matches[3])"]
                return @{ value = @(if ($perm) { [pscustomobject]@{ fieldpermissionid = 'x'; canread = $perm.canread; cancreate = $perm.cancreate; canupdate = $perm.canupdate } }) }
            }
            # The configuration tables (p5) that every target but the invoice family's reads by column name.
            if ($u -match "/EntityDefinitions\(LogicalName='(sprk_fieldmappingrule|sprk_aitopicregistry|sprk_emailupdatefield)'\)\?\`$select=EntitySetName") {
                return [pscustomobject]@{ EntitySetName = "config_$($Matches[1])" }
            }
            if ($u -match '/config_sprk_\w+\?') { return @{ value = @() } }
            throw "Test: unexpected read $u"
        }
    }

    It 'locks exactly the 24 columns of the one list' {
        $script:Pairs.Count | Should -Be 24
        $script:Tables.Count | Should -Be 6
    }

    Context 'dry run (default)' {
        It 'reports a deployed family-table write as a FAIL without refusing, and writes nothing' {
            Reset-World 'Before' -WebResources @($script:StaleBundle, 'var x = 1;')
            $r = Invoke-Script
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'Target\s+: InvoiceFamilyLinks'
            $r.Output | Should -Match "FAIL\s+\(p4a\) web resource 'sprk_wr1' WRITES sprk_invoice \(updateRecord: sets"
            $r.Output | Should -Not -Match "web resource 'sprk_wr2'"
            foreach ($p in $script:Pairs) { $r.Output | Should -Match ('WOULD\s+secure ' + [regex]::Escape($p) + ',') }
            $r.Output | Should -Match 'DRY RUN complete'
            $global:InvoiceFamilyLockTestWorld.Writes.Count | Should -Be 0
        }
    }

    Context '-Apply' {
        It 'REFUSES, writing nothing, while a deployed web resource writes a locked column on a family table (must fire)' {
            Reset-World 'Before' -WebResources @('var x = 1;', $script:StaleBundle)
            $global:InvoiceFamilyLockTestWorld.AllowWrites = $true
            $r = Invoke-Script @{ Apply = $true; BffWritesInvoiceFamilyLinksAsApp = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'REFUSED: -Apply needs every precondition to pass'
            $r.Output | Should -Match "\(p4a\) web resource 'sprk_wr2' WRITES sprk_invoice"
            $global:InvoiceFamilyLockTestWorld.Writes.Count | Should -Be 0
        }

        It 'REFUSES without -BffWritesInvoiceFamilyLinksAsApp' {
            Reset-World 'Before' -WebResources @('var x = 1;')
            $global:InvoiceFamilyLockTestWorld.AllowWrites = $true
            $r = Invoke-Script @{ Apply = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p4b\) -BffWritesInvoiceFamilyLinksAsApp not passed'
            $global:InvoiceFamilyLockTestWorld.Writes.Count | Should -Be 0
        }

        It 'secures every column, grants both profiles and publishes the six tables when the only client write is on sprk_event (must not fire)' {
            Reset-World 'Before' -WebResources @($script:EventWrite)
            $global:InvoiceFamilyLockTestWorld.AllowWrites = $true
            $r = Invoke-Script @{ Apply = $true; BffWritesInvoiceFamilyLinksAsApp = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'OK\s+\(p4a\) none of the 1 deployed JavaScript / HTML web resources writes a locked invoice-family column'
            $w = $global:InvoiceFamilyLockTestWorld
            foreach ($p in $script:Pairs) {
                $w.Secured[$p] | Should -BeTrue
                $w.Perms["$($w.Ids.Reader)|$p"].canread | Should -Be 4
                $w.Perms["$($w.Ids.Reader)|$p"].canupdate | Should -Be 0
                $w.Perms["$($w.Ids.Writer)|$p"].canupdate | Should -Be 4
            }
            foreach ($t in $script:Tables) { $w.PublishXml | Should -Match "<entity>$t</entity>" }
            $r.Output | Should -Match 'PASS: '
        }
    }

    Context '-Verify' {
        It 'fails on an environment where nothing is locked yet' {
            Reset-World 'Before'
            $r = Invoke-Script @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'MISSING\s+sprk_invoice\.sprk_matter is NOT field-secured'
        }

        It 'passes on a fully locked environment with no client write' {
            Reset-World 'Locked' -WebResources @($script:EventWrite)
            $r = Invoke-Script @{ Verify = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.Output | Should -Match 'PASS: '
            $r.ExitCode | Should -Be 0
        }

        It 'passes on a locked environment whose metadata cache is stale, because every read asks for strong consistency' {
            Reset-World 'Locked' -WebResources @($script:EventWrite)
            $global:InvoiceFamilyLockTestWorld.StaleMetadata = $true
            $r = Invoke-Script @{ Verify = $true }
            $r.Output | Should -Not -Match 'NOT field-secured'
            $r.ExitCode | Should -Be 0
        }

        It 'still fails on a stale cache when a column really is unsecured' {
            Reset-World 'Locked'
            $global:InvoiceFamilyLockTestWorld.StaleMetadata = $true
            $global:InvoiceFamilyLockTestWorld.Secured['sprk_invoice.sprk_matter'] = $false
            $r = Invoke-Script @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'MISSING\s+sprk_invoice\.sprk_matter is NOT field-secured'
        }

        It 'fails when a business unit default team does not hold the reader profile' {
            Reset-World 'Locked'
            [void]$global:InvoiceFamilyLockTestWorld.ReaderTeams.Remove($global:InvoiceFamilyLockTestWorld.Ids.Unit1Team)
            $r = Invoke-Script @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+\(p2\) default team 'Unit 1' \(BU 'Unit 1'\) is NOT on the reader profile"
        }
    }

    Context '(p4a) navigation names (review 2, R2-2)' {
        It 'FAILS, and -Apply refuses with nothing written, when a locked lookup binds under a name that is not its column (must fire)' {
            Reset-World 'Before' -WebResources @('var x = 1;')
            $global:InvoiceFamilyLockTestWorld.NavNames['sprk_invoice.sprk_matter'] = 'sprk_MatterRecord'
            $global:InvoiceFamilyLockTestWorld.AllowWrites = $true
            $r = Invoke-Script @{ Apply = $true; BffWritesInvoiceFamilyLinksAsApp = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+\(p4a\) sprk_invoice\.sprk_matter binds as 'sprk_MatterRecord', not 'sprk_matter@odata\.bind'"
            $r.Output | Should -Match 'REFUSED: -Apply needs every precondition to pass'
            $global:InvoiceFamilyLockTestWorld.Writes.Count | Should -Be 0
        }

        It 'FAILS -Verify on the same environment' {
            Reset-World 'Locked' -WebResources @('var x = 1;')
            $global:InvoiceFamilyLockTestWorld.NavNames['sprk_billingevent.sprk_invoice'] = 'sprk_InvoiceLink'
            $r = Invoke-Script @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+\(p4a\) sprk_billingevent\.sprk_invoice binds as 'sprk_InvoiceLink'"
        }

        It 'does not fire when the navigation name is the column name in another case (the BFF reads binds without regard to case)' {
            Reset-World 'Locked' -WebResources @('var x = 1;')
            foreach ($p in $script:Pairs) {
                $column = ($p -split '\.')[1]
                $global:InvoiceFamilyLockTestWorld.NavNames[$p] = 'sprk_' + (Get-Culture).TextInfo.ToTitleCase($column.Substring(5))
            }
            $r = Invoke-Script @{ Verify = $true }
            $r.Output | Should -Not -Match '\(p4a\) \S+ binds as'
            $r.Output | Should -Match 'PASS: '
            $r.ExitCode | Should -Be 0
        }
    }

    # ebilling-r1 #4482: another target of the same engine, over the same mock.
    Context 'Set-EbillingProcedurePeopleFieldSecurity.ps1' {
        BeforeEach {
            $script:FamilyPairs = $script:Pairs; $script:FamilyEntryPoint = $script:EntryPoint
            $script:EntryPoint = Join-Path $script:RepoRoot 'scripts' 'ebilling' 'Set-EbillingProcedurePeopleFieldSecurity.ps1'
            $script:Pairs = @('publishedby', 'publishedon', 'dateschangedby', 'dateschangedon', 'retiredby', 'retiredon' | ForEach-Object { "sprk_procedureversion.sprk_$_" }) +
                @('sprk_procedure.sprk_retiredby', 'sprk_procedure.sprk_retiredon', 'sprk_ratecard.sprk_publishedby', 'sprk_ratecard.sprk_publishedon')
        }
        AfterEach { $script:Pairs = $script:FamilyPairs; $script:EntryPoint = $script:FamilyEntryPoint }

        It 'dry run: names the ten columns and writes nothing' {
            Reset-World 'Before' -WebResources @('var x = "sprk_publishedby";')
            $r = Invoke-Script
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            foreach ($p in $script:Pairs) { $r.Output | Should -Match ('WOULD\s+secure ' + [regex]::Escape($p) + ',') }
            $global:InvoiceFamilyLockTestWorld.Writes.Count | Should -Be 0
        }

        It '-Apply: everyone reads, only the application writes, and nothing but the ten columns is touched' {
            Reset-World 'Before' -WebResources @('var x = "?$select=sprk_publishedby,sprk_retiredon";')
            $w = $global:InvoiceFamilyLockTestWorld; $w.AllowWrites = $true
            $r = Invoke-Script @{ Apply = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            foreach ($p in $script:Pairs) {
                $w.Secured[$p] | Should -BeTrue
                $w.Perms["$($w.Ids.Reader)|$p"].canread | Should -Be 4
                $w.Perms["$($w.Ids.Reader)|$p"].canupdate | Should -Be 0
                $w.Perms["$($w.Ids.Writer)|$p"].canupdate | Should -Be 4
            }
            $w.Perms.Count | Should -Be 20
        }

        It '-Apply refuses with nothing written while a deployed web resource writes a column: <text>' -ForEach @(
            @{ text = 'u({"sprk_PublishedBy@odata.bind":"/systemusers(1)"})' }
            @{ text = 'u({sprk_retiredon:n})' }
            @{ text = 'getAttribute("sprk_dateschangedon").setValue(n)' }
        ) {
            Reset-World 'Before' -WebResources @($text)
            $global:InvoiceFamilyLockTestWorld.AllowWrites = $true
            $r = Invoke-Script @{ Apply = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+\(p4\) web resource 'sprk_wr1' WRITES one of the columns"
            $global:InvoiceFamilyLockTestWorld.Writes.Count | Should -Be 0
        }

        It '-Verify passes when all are locked and fails when one is not' {
            Reset-World 'Locked' -WebResources @('var x = 1;')
            (Invoke-Script @{ Verify = $true }).ExitCode | Should -Be 0
            $global:InvoiceFamilyLockTestWorld.Secured['sprk_ratecard.sprk_publishedby'] = $false
            $r = Invoke-Script @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'MISSING\s+sprk_ratecard\.sprk_publishedby is NOT field-secured'
        }
    }

    Context 'System Administrator holders (review 2, R2-3)' {
        It 'prints only their counts by default, never a name' {
            Reset-World 'Locked' -WebResources @('var x = 1;')
            $r = Invoke-Script @{ Verify = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+3 enabled user\(s\) \(1 application user\(s\)\) and 1 team\(s\) hold System Administrator — names not printed; pass -ListSystemAdministrators to list them'
            foreach ($name in 'Alice Admin', 'Bob Admin', 'Retired Admin', 'Spaarke BFF App', 'Platform Ops Team') {
                $r.Output | Should -Not -Match ([regex]::Escape($name))
            }
        }

        It 'prints the enabled holders by name with -ListSystemAdministrators (through the named entry point)' {
            Reset-World 'Locked' -WebResources @('var x = 1;')
            $r = Invoke-Script @{ Verify = $true; ListSystemAdministrators = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match "INFO\s+user 'Alice Admin'"
            $r.Output | Should -Not -Match 'Nora Named' -Because 'the role is known by its template id, not by its name'
            $r.Output | Should -Match "INFO\s+user 'Spaarke BFF App' \(application user\)"
            $r.Output | Should -Match "INFO\s+TEAM 'Platform Ops Team' — every member"
            $r.Output | Should -Not -Match 'Retired Admin'
            $r.Output | Should -Not -Match 'names not printed'
        }
    }
}
