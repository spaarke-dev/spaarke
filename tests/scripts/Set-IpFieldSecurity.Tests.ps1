# Pester 5.7.1 (6.x does not load the containers here). Run: Invoke-Pester tests/scripts/Set-IpFieldSecurity.Tests.ps1
# spaarke-ip-module-r1 DEF-40: scripts/Set-IpFieldSecurity.ps1 -> scripts/Set-DocumentPointerFieldSecurity.ps1 -Target Ip... over a mocked
# Dataverse, and the pure text checks of scripts/common/Find-IpColumnWriter.ps1. Every refusal has a must-fire case and the clean
# environment beside it as the must-not-fire case; the output names no person, team or business unit.

BeforeDiscovery {
    $script:TargetCases = @(
        # Columns: the exact list, written out here so that a column moved from one target to another fails.
        @{ Name = 'IpRenewalRow'; Switch = 'BffWritesRenewalRowAsApp'; Writer = $false; Columns = @(
                'sprk_iprenewal.sprk_decidedbyid', 'sprk_iprenewal.sprk_decidedon', 'sprk_iprenewal.sprk_decision', 'sprk_iprenewal.sprk_decisionactor'
                'sprk_iprenewal.sprk_decisionreason', 'sprk_iprenewal.sprk_designitemid', 'sprk_iprenewal.sprk_duedate', 'sprk_iprenewal.sprk_graceperiodend'
                'sprk_iprenewal.sprk_officetimezone', 'sprk_iprenewal.sprk_outcome', 'sprk_iprenewal.sprk_paidon', 'sprk_iprenewal.sprk_periodnumber'
                'sprk_iprenewal.sprk_periodscovered', 'sprk_iprenewal.sprk_pipeline', 'sprk_iprenewal.sprk_rightid', 'sprk_ipright.sprk_nextrenewaldate') }
        @{ Name = 'IpRenewalInstruction'; Switch = 'BffRefusesGenericInstructionWrites'; Writer = $false; Columns = @(
                'sprk_ipfamily.sprk_renewalinstruction', 'sprk_ipfamily.sprk_renewalinstructionfromperiod', 'sprk_ipfamily.sprk_renewalinstructionsetby'
                'sprk_ipfamily.sprk_renewalinstructionseton', 'sprk_ipfamily.sprk_renewalscope', 'sprk_ipfamily.sprk_renewalservicestartdate'
                'sprk_ipright.sprk_renewalinstruction', 'sprk_ipright.sprk_renewalinstructionfromperiod', 'sprk_ipright.sprk_renewalinstructionsetby'
                'sprk_ipright.sprk_renewalinstructionseton', 'sprk_ipright.sprk_renewalscope', 'sprk_ipright.sprk_renewalservicestartdate') }
        @{ Name = 'IpRightStatus'; Switch = 'BffStageChangeWritesAsApp'; Writer = $true; Columns = @('sprk_ipright.sprk_closedreasonid', 'sprk_ipright.sprk_lifecycle', 'sprk_ipright.sprk_stageid') }
        @{ Name = 'IpRightBaseDates'; Switch = 'BffWritesBaseDatesAsApp'; Writer = $false; Columns = @('sprk_ipright.sprk_filingdate', 'sprk_ipright.sprk_nationalphaseentrydate') }
        @{ Name = 'IpRightTypeAndParent'; Switch = 'BffWritesTypeAndParentAsApp'; Writer = $false; Columns = @('sprk_ipright.sprk_filingtypeid', 'sprk_ipright.sprk_parentrightid') }
        @{ Name = 'IpRightFamily'; Switch = 'BffWritesFamilyAsApp'; Writer = $false; Columns = @('sprk_ipright.sprk_familyid', 'sprk_ipright.sprk_regardingipfamily') }
        @{ Name = 'IpRightLastChangedBy'; Switch = 'BffWritesKeyChangePersonAsApp'; Writer = $true; Columns = @('sprk_ipright.sprk_keychangebyid') }
    )
}

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:EntryPoint = Join-Path $script:RepoRoot 'scripts' 'Set-IpFieldSecurity.ps1'
    if (-not (Get-Command az -ErrorAction SilentlyContinue)) { function global:az { throw 'Test: az is never called unmocked.' } }
    $script:List = Import-PowerShellDataFile -LiteralPath (Join-Path $script:RepoRoot 'scripts' 'common' 'IpRenewalExpectedSecuredColumns.psd1')
    $script:Switches = @{ IpRenewalRow = 'BffWritesRenewalRowAsApp'; IpRenewalInstruction = 'BffRefusesGenericInstructionWrites'; IpRightStatus = 'BffStageChangeWritesAsApp'; IpRightBaseDates = 'BffWritesBaseDatesAsApp'; IpRightTypeAndParent = 'BffWritesTypeAndParentAsApp'; IpRightFamily = 'BffWritesFamilyAsApp'; IpRightLastChangedBy = 'BffWritesKeyChangePersonAsApp' }
    $script:BffAppId = 'aaaaaaaa-0000-4000-8000-000000000001'
    $script:OntologyAppId = 'aaaaaaaa-0000-4000-8000-000000000002'
    $script:OntologyProfileId = '7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f'
    $script:OntologyProfile = 'Spaarke Ontology Writer IP Right Writers'
    $script:TypePrivilegeId = @{ Create = '99999999-0000-4000-8000-000000000001'; Read = '99999999-0000-4000-8000-000000000002'; Write = '99999999-0000-4000-8000-000000000003'; Delete = '99999999-0000-4000-8000-000000000004' }
    $script:ReadRightId = '99999999-0000-4000-8000-000000000005'
    $script:OntologyPairs = @('sprk_ipright.sprk_closedreasonid', 'sprk_ipright.sprk_keychangebyid', 'sprk_ipright.sprk_lifecycle', 'sprk_ipright.sprk_stageid')
    # Every person, team, unit and identity of the mocked environment. None may appear in any output.
    $script:Identities = @('Olga Ontology', 'Team Reserved', 'Unit Reserved', 'Alice Admin', 'Uma User', 'Ada Administrator', 'Bea Backend', 'Ontology App', 'Mallory', 'Team Root', 'Team One', 'Unit Root', 'Unit One', 'Ops Team', 'Maker Name', $script:BffAppId, $script:OntologyAppId)

    # A failed call as Invoke-RestMethod raises it: the message and the body hold a made-up id, account and address.
    # Global, because the mocked calls run inside the script under test.
    $script:Secrets = @('5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f', 'some.person@contoso.example', '203.0.113.77')
    function global:New-CallFailure([int]$Status) {
        $text = 'id 5ec2e7d1-9b1a-4f0e-8c33-0a1b2c3d4e5f, account some.person@contoso.example, address 203.0.113.77'
        $exception = if ($Status) { [Microsoft.PowerShell.Commands.HttpResponseException]::new($text, [System.Net.Http.HttpResponseMessage]::new($Status)) } else { [System.Net.Http.HttpRequestException]::new($text) }
        $record = [System.Management.Automation.ErrorRecord]::new($exception, 'CallFailed', 'InvalidOperation', $null)
        $record.ErrorDetails = [System.Management.Automation.ErrorDetails]::new("{`"error`":`"$text`"}")
        $record
    }

    function script:Get-Pair([string]$Target) { $b = $script:List[$Target]; @($b.Keys | Sort-Object | ForEach-Object { $t = $_; $b[$t] | ForEach-Object { "$t.$_" } }) }

    function script:Reset-World([string]$Target, [ValidateSet('Before', 'Locked')][string]$State) {
        $id = { param($n) '00000000-0000-4000-8000-{0:d12}' -f $n }
        $w = @{
            Target = $Target; Pairs = @(Get-Pair $Target); BffAppId = $script:BffAppId; OntologyAppId = $script:OntologyAppId
            RootTeam = & $id 11; UnitTeam = & $id 12; Bff = & $id 21; Ontology = & $id 22; User = & $id 23; Admin = & $id 24; IpAdmin = & $id 25; Stranger = & $id 26
            Reader = & $id 31; Writer = & $id 32
            Secured = @{}; Perms = @{}; OtherGrants = @{}; Masked = @{}
            AllowWrites = $false; FailGrant = $null; FailGrantTo = $null; Writes = [System.Collections.Generic.List[string]]::new(); PublishXml = @()
            Keys = @('sprk_iprenewal_source'); RowCheck = @{ Exit = 0; Out = 'Renewal rows: 7. With another id than the computed one: 0.' }
            Config = @{}; WebResources = @(@{ name = 'sprk_clean.js'; text = 'var x = 1;' }); FormXml = @{}; FormType = 2; EditableGrid = $false; Processes = @()
            IpUsers = $null
            # Preconditions: how many profiles have the name, what is outside the solution, the reserved unit's team, columns that are not there.
            ProfileCount = @{ Reader = 1; Writer = 1; Ontology = 1 }; NoSolution = $false; OutsideSolution = @(); TableBehavior = @{}; Missing = @(); NoForms = $false
            ReservedTeam = & $id 13; OntologyProfileId = $script:OntologyProfileId; OntologyProfile = $script:OntologyProfile; OntologyUsers = @(); OntologyTeams = @()
            # The BFF's System Administrator role: 'Direct', 'Team' or ''.
            BffAdmin = $(if ($State -eq 'Before') { 'Direct' } else { '' })
            # Collections answered in two pages (a pattern of the path); the last row is on the second.
            Paged = $null
            # A write: 'column|True' (secure) or 'column|False' (unsecure) -> LostAnswer (applied, then a fault), Refused, or Ignored (accepted, not applied).
            Put = @{}; PublishFails = $false; DeleteFails = $false; RowsGoWithTheSecurity = $false
            # Calls ('<method> <path>' patterns) that fail with this HTTP status, 0 for none; a Put entry that is a number does the same.
            HttpFail = @{}
            # Reads of IsSecured: Unreadable faults; Empty answers without a value; EmptyAfterWrite does so once the column was written.
            Unreadable = @(); Empty = @(); EmptyAfterWrite = @()
            # TeamType: the type of a team that has an IP role, 0 (owner team) without an entry. Unlisted: roles that the list of all roles does not name.
            IpAdminTeams = @('ops'); IpUserTeams = @(); RolesMissing = @(); TeamType = @{}; Unlisted = @()
            # Enabled users with a role that only has the name System Administrator, or the copy of the real one; the teams that have the real one.
            NamedAdmins = @(); CopyAdmins = @(); AdminTeams = @()
            # Reads (patterns of the path) that fault, and that answer without a list. Asked: whose rights the script asked the platform for.
            FailRead = $null; NoList = $null; Asked = [System.Collections.Generic.List[string]]::new()
            # The Read privilege as the table's metadata names it, and what the platform answers for a user who has it.
            Privileges = @(@{ Name = 'prvCreatesprk_IPRight'; PrivilegeType = 'Create' }, @{ Name = 'prvReadsprk_IPRight'; PrivilegeType = 'Read'; PrivilegeId = $script:ReadRightId }); Held = @(@{ PrivilegeName = 'prvReadsprk_IPRight'; Depth = 'Basic' })
            ExternalUnit = $false
            # The right's lookups, with the table each one names; what the script sent for a column, whole; the filing types and the rights.
            Lookups = @{ 'sprk_ipright.sprk_filingtypeid' = 'sprk_ipfilingtype_ref'; 'sprk_ipright.sprk_parentrightid' = 'sprk_ipright'; 'sprk_ipright.sprk_familyid' = 'sprk_ipfamily'; 'sprk_ipright.sprk_regardingipfamily' = 'sprk_ipfamily' }; Bodies = @{}
            FilingTypes = @(
                @{ sprk_ipfilingtype_refid = 'type-pct'; sprk_code = 'WO-PAT-PCT'; sprk_route = 659490003 }, @{ sprk_ipfilingtype_refid = 'type-national'; sprk_code = 'XX-PAT-NAT'; sprk_route = 659490002 }
                @{ sprk_ipfilingtype_refid = 'type-ep'; sprk_code = 'EP-PAT-APP'; sprk_route = 659490001 }, @{ sprk_ipfilingtype_refid = 'type-validation'; sprk_code = 'XX-PAT-VAL'; sprk_route = 659490006 })
            Rights = [System.Collections.Generic.List[object]]::new()
            # The rights as the family count reads them: Family and Stamp, empty without one. Without: a column that the row does not have.
            FamilyRows = [System.Collections.Generic.List[object]]@(@{ Id = 'r-1'; Family = 'family-1'; Stamp = 'family-1' }, @{ Id = 'r-2'; Family = 'family-2'; Stamp = 'family-2' })
            # One more application user's id; the users that hold the reader profile themselves.
            OtherApp = & $id 28; ReaderUsers = @()
            # The filing types' own privileges as the metadata names them; what the platform answers for a user who holds one of them.
            TypePrivileges = @('Create', 'Read', 'Write', 'Delete' | ForEach-Object { @{ Name = "prv$($_)sprk_ipfilingtype_ref"; PrivilegeType = $_; PrivilegeId = $script:TypePrivilegeId[$_] } }); TypeHeld = $null
            # The rows the platform answers for one of those privileges, by kind, as role ids; without an entry, every role that gives it, copies too.
            # Calls: every path read.
            RoleAnswer = @{}; Calls = [System.Collections.Generic.List[string]]::new()
            # The account that runs the script; it is none of the users below.
            Operator = @{ Id = & $id 27; Roles = @('sysadmin'); TeamRoles = @() }
            # The root roles by id, with what each gives on the filing types, and Right for Read on a right. A person's Roles and TeamRoles name them; 'copy:<id>' is the copy of a business unit.
            RootRoles = @{
                writer = @{ name = 'Service Writer'; ismanaged = $true; Gives = @('Create', 'Write') }; deleter = @{ name = 'Service Deleter'; ismanaged = $true; Gives = @('Delete') }
                customizer = @{ name = 'System Customizer'; ismanaged = $true; _roletemplateid_value = '119f245c-3cc8-4b62-b31c-d1a046ced15d'; Gives = @('Create', 'Read', 'Write', 'Delete') }
                plain = @{ name = 'Role Without'; ismanaged = $false; Gives = @('Read') }; other = @{ name = 'Role With'; ismanaged = $false; Gives = @('Write') }
                # System Administrator by its template id under another name; an unmanaged role that only has the name.
                sysadmin = @{ name = 'Systemadministrator'; ismanaged = $true; _roletemplateid_value = '627090ff-40a3-4053-8790-584edc5be201'; Gives = @('Create', 'Read', 'Write', 'Delete'); Right = $true }
                reader = @{ name = 'Role Read'; ismanaged = $false; Gives = @(); Right = $true }
                namedadmin = @{ name = 'System Administrator'; ismanaged = $false; Gives = @('Write') }
            }
            # The Entra group teams: Id 'group-<n>', Type, Unit ('unit-one' without one), Roles (ids as above) and the members that Dataverse lists.
            GroupTeams = [System.Collections.Generic.List[object]]::new()
            # Expanded lists that the platform cuts: '<profile>|<list>' -> the rows behind the list's own next link.
            Cut = @{}
            # Default teams beyond the three.
            MoreTeams = @()
        }
        # Every user of the environment: the unit, whether disabled, whether any role gives Read on the right, and what the platform answers for the
        # filing types (Types). Without Roles or TeamRoles, the roles give a user exactly its Types, by an own role. Mode: the access mode, 0 without
        # one. App and EntraId: the application id (none without one) and the Entra object id (a made-up one without the key). NoApplicationAnswer,
        # NoEntraAnswer and NoModeAnswer: the row does not have that property.
        $w.People = [System.Collections.Generic.List[object]]@(
            @{ Id = $w.Bff; Unit = 'unit-root'; Read = $true; App = 'x'; Types = @('Write') }, @{ Id = $w.Ontology; Unit = 'unit-reserved'; Read = $true }, @{ Id = $w.User; Unit = 'unit-one'; Read = $true }
            @{ Id = $w.Admin; Unit = 'unit-root'; Read = $true; Types = @('Create', 'Write', 'Delete'); Roles = @('sysadmin') }, @{ Id = $w.IpAdmin; Unit = 'unit-one'; Read = $true }, @{ Id = $w.Stranger; Unit = 'unit-one'; Read = $false })
        $w.OntologyUsers = @($w.Ontology)
        # The application users that answer to the Ontology writer's application id.
        $w.OntologyAccounts = @(@{ systemuserid = $w.Ontology; fullname = 'Ontology App'; isdisabled = $false })
        $w.ReaderTeams = [System.Collections.Generic.List[string]]@($w.RootTeam, $w.UnitTeam)
        $w.WriterUsers = [System.Collections.Generic.List[string]]@($w.Bff)
        $w.WriterTeams = @()
        $w.IpUsers = @(@{ systemuserid = $w.User; fullname = 'Uma User'; isdisabled = $false }, @{ systemuserid = $w.Admin; fullname = 'Alice Admin'; isdisabled = $false })
        foreach ($p in $w.Pairs) {
            $w.Secured[$p] = $State -eq 'Locked'
            if ($State -eq 'Locked') {
                $w.Perms["$($w.Reader)|$p"] = @{ canread = 4; cancreate = 0; canupdate = 0 }
                $w.Perms["$($w.Writer)|$p"] = @{ canread = 4; cancreate = 4; canupdate = 4 }
                if ($p -in $script:OntologyPairs) { $w.Perms["$($script:OntologyProfileId)|$p"] = @{ canread = 4; cancreate = 0; canupdate = 4 } }
            }
        }
        $global:IpFieldSecurityTestWorld = $w
        $w
    }

    # A made-up token without a signature. -Minutes: how long it still lives; $null leaves the claim out.
    function script:New-TestToken($Minutes, $Expiry) {
        $claims = @{ aud = 'claim-content' }
        if ($null -ne $Expiry) { $claims.exp = $Expiry } elseif ($null -ne $Minutes) { $claims.exp = [DateTimeOffset]::UtcNow.AddMinutes($Minutes).ToUnixTimeSeconds() }
        "test-token.$([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($claims | ConvertTo-Json -Compress))).TrimEnd('=').Replace('+', '-').Replace('/', '_')).none"
    }
    function script:Invoke-Script([string]$Target, [hashtable]$Extra = @{}, [switch]$NoOntologyWriter) {
        $arguments = @{ EnvironmentUrl = 'https://example.crm.dynamics.com'; BffApplicationIds = @($script:BffAppId); Target = $Target }
        if ($Target -in 'IpRightStatus', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily', 'IpRightLastChangedBy' -and -not $NoOntologyWriter) { $arguments.OntologyWriterApplicationId = $script:OntologyAppId }
        foreach ($k in $Extra.Keys) { $arguments[$k] = $Extra[$k] }
        $global:LASTEXITCODE = 0
        $stream = [System.Collections.Generic.List[object]]::new()
        $failure = $null
        try { & $script:EntryPoint @arguments 6>&1 2>&1 | ForEach-Object { $stream.Add($_) }; $code = $LASTEXITCODE } catch { $failure = $_.Exception.Message; $code = -1 }
        $output = $stream | Out-String -Width 4000
        $output | Should -Not -Match 'test-token|claim-content' -Because 'the output holds nothing of the token'
        foreach ($name in $script:Identities) { $output | Should -Not -Match ([regex]::Escape($name)) -Because 'the output holds counts, never identities' }
        [pscustomobject]@{ ExitCode = $code; Output = $output; Error = $failure }
    }
    function script:Invoke-Apply([string]$Target) { $global:IpFieldSecurityTestWorld.AllowWrites = $true; Invoke-Script $Target @{ Apply = $true; $script:Switches[$Target] = $true } }
    function script:Assert-Refused($Result, [string]$Pattern) {
        $Result.Output | Should -Match $Pattern
        $Result.Output | Should -Match 'REFUSED: -Apply needs every precondition to pass'
        $Result.ExitCode | Should -Be 1
        $global:IpFieldSecurityTestWorld.Writes.Count | Should -Be 0
    }
}

AfterAll {
    Remove-Variable -Scope Global -Name IpFieldSecurityTestWorld -ErrorAction SilentlyContinue
    Remove-Item function:New-CallFailure -ErrorAction SilentlyContinue
}

Describe 'Set-IpFieldSecurity.ps1 (mocked Dataverse)' {
    BeforeEach {
        Mock az { New-TestToken 60 }
        Mock pwsh { $c = $global:IpFieldSecurityTestWorld.RowCheck; $global:LASTEXITCODE = $c.Exit; $c.Out }
        Mock Start-Sleep { }
        Mock Invoke-RestMethod {
            $w = $global:IpFieldSecurityTestWorld
            $u = [uri]::UnescapeDataString([string]$Uri)
            $path = $u -replace '^https://[^/]+/api/data/v9\.2/', ''
            $row = { param($h) [pscustomobject]$h }
            foreach ($pattern in @($w.HttpFail.Keys)) { if ("$Method $path" -match $pattern) { throw (New-CallFailure $w.HttpFail[$pattern]) } }

            if ($Method -ne 'Get') {
                if (-not $w.AllowWrites) { throw "Test: the script wrote ($Method $u)." }
                $w.Writes.Add("$Method $path")
                if ($Method -eq 'Delete' -and $path -match '^fieldpermissions\((.+)\)$') {
                    if ($w.DeleteFails) { throw 'delete refused' }
                    if (-not $w.Perms.ContainsKey($Matches[1])) { throw '404 not found' }
                    $w.Perms.Remove($Matches[1]); return
                }
                $b = $Body | ConvertFrom-Json -AsHashtable
                if ($Method -eq 'Put' -and $path -match "EntityDefinitions\(LogicalName='([^']+)'\)/Attributes\(LogicalName='([^']+)'\)") {
                    $key = "$($Matches[1]).$($Matches[2])"; $mode = $w.Put["$key|$([bool]$b.IsSecured)"]
                    if ($mode -is [int]) { throw (New-CallFailure $mode) }
                    if ($mode -eq 'Refused') { throw 'write refused' }
                    if ($mode -eq 'Ignored') { return }
                    $w.Secured[$key] = [bool]$b.IsSecured; $w.Bodies[$key] = $b
                    if (-not $b.IsSecured -and $w.RowsGoWithTheSecurity) { foreach ($k in @($w.Perms.Keys | Where-Object { $_ -like "*|$key" })) { $w.Perms.Remove($k) } }
                    if ($mode -eq 'LostAnswer') { throw 'the answer was lost' }
                    return
                }
                if ($path -eq 'fieldpermissions') {
                    $key = "$($b.entityname).$($b.attributelogicalname)"
                    $profileId = $b['fieldsecurityprofileid@odata.bind'] -replace '.*\(([^)]+)\)$', '$1'
                    if ($w.FailGrant -eq $key -or $w.FailGrantTo -eq $profileId) { throw 'grant refused' }
                    $w.Perms["$profileId|$key"] = @{ canread = $b.canread; cancreate = $b.cancreate; canupdate = $b.canupdate }; return
                }
                if ($path -eq 'PublishXml') { if ($w.PublishFails) { throw 'publish refused' }; $w.PublishXml += $b.ParameterXml; return }
                throw "Test: unexpected write ($Method $path)."
            }

            $w.Calls.Add($path)
            if ($w.FailRead -and $path -match $w.FailRead) { throw "read refused: $path" }
            if ($w.NoList -and $path -match $w.NoList) { return 'a page that is no list' }
            $answerOf = { param($path)
                $userName = { param($id) switch ($id) { $w.Bff { 'Bea Backend' } $w.Ontology { 'Ontology App' } default { 'Mallory' } } }
                # The BFF's System Administrator role comes with BffAdmin, beside its other roles.
                $bff = $w.People | Where-Object { $_.Id -eq $w.Bff }
                if ($bff -and $w.BffAdmin -eq 'Team') { $bff.TeamRoles = @('sysadmin') }
                $rolesOf = { param($p) if ($p.Id -eq $w.Bff -and $w.BffAdmin -eq 'Direct') { 'sysadmin' }; if ($p.ContainsKey('Roles') -or $p.TeamRoles) { $p.Roles | Where-Object { $_ } } elseif ($p.Types) { "own:$($p.Types -join '+')" } }
                $rootOf = { param($id) if ($id -like 'own:*') { @{ name = 'Own role'; ismanaged = $false; Gives = $id.Substring(4) -split '\+' } } else { $w.RootRoles[$id] } }
                $roleRow = { param($id) & $row @{ roleid = $id; _parentrootroleid_value = $(if ($id -ne 'rootless') { $id -replace '^copy:', '' }) } }
                $templateOf = { param($id) if ($id -notlike 'copy:*' -and $id -ne 'rootless') { (& $rootOf $id)._roletemplateid_value } }
                $allRoles = { @(@($w.RootRoles.Keys) + @($w.People | ForEach-Object { & $rolesOf $_; $_.TeamRoles }) + @($w.GroupTeams | ForEach-Object { $_.Roles }) | Where-Object { $_ } | Select-Object -Unique) }
                switch -Regex ($path) {
                    '^organizations\?' { return @{ value = @(& $row @{ name = 'test' }) } }
                    "^fieldsecurityprofiles\?.*name eq '([^']+)'" {
                        $name = $Matches[1]
                        $kind = switch ($name) { 'Spaarke BFF-Managed Field Readers' { 'Reader' } 'Spaarke BFF-Managed Field Writers' { 'Writer' } $w.OntologyProfile { 'Ontology' } default { throw "Test: no such profile $name" } }
                        $profileId = switch ($kind) { 'Reader' { $w.Reader } 'Writer' { $w.Writer } 'Ontology' { $w.OntologyProfileId } }
                        $teams = switch ($kind) { 'Reader' { @($w.ReaderTeams) } 'Writer' { @($w.WriterTeams) } 'Ontology' { @($w.OntologyTeams) } }
                        $users = switch ($kind) { 'Reader' { @($w.ReaderUsers) } 'Writer' { @($w.WriterUsers) } 'Ontology' { @($w.OntologyUsers) } }
                        return @{ value = @(foreach ($n in @(1..3 | Select-Object -First $w.ProfileCount[$kind])) {
                                    $found = @{ fieldsecurityprofileid = $profileId; name = $name
                                        teamprofiles_association = @($teams | ForEach-Object { & $row @{ teamid = $_; name = 'Team One'; isdefault = $true } })
                                        systemuserprofiles_association = @($users | ForEach-Object { & $row @{ systemuserid = $_; fullname = (& $userName $_); applicationid = 'x' } }) }
                                    foreach ($list in 'teamprofiles_association', 'systemuserprofiles_association') { if ($w.Cut["$kind|$list"]) { $found["$list@odata.nextLink"] = "https://example.crm.dynamics.com/api/data/v9.2/cut/$kind/$list" } }
                                    & $row $found }) }
                    }
                    '^cut/(\w+)/(\w+)$' { return @{ value = @($w.Cut["$($Matches[1])|$($Matches[2])"] | ForEach-Object { & $row $_ }) } }
                    '^solutions\?' { return @{ value = @(if (-not $w.NoSolution) { & $row @{ solutionid = '00000000-0000-4000-8000-000000000041' } }) } }
                    '^solutioncomponents\?' {
                        return @{ value = @($w.Reader, $w.Writer | Where-Object { $_ -notin $w.OutsideSolution } | ForEach-Object { & $row @{ objectid = $_; componenttype = 70; rootcomponentbehavior = $null } }) +
                            @('sprk_iprenewal', 'sprk_ipright', 'sprk_ipfamily' | Where-Object { $_ -notin $w.OutsideSolution } | ForEach-Object { & $row @{ objectid = "meta-$_"; componenttype = 1; rootcomponentbehavior = [int]$w.TableBehavior[$_] } }) }
                    }
                    '^teams\?\$select=teamid,_businessunitid_value&\$filter=(teamtype eq \d(?: or teamtype eq \d)*)$' {
                        $kinds = @([regex]::Matches($Matches[1], '\d') | ForEach-Object { [int]$_.Value })
                        return @{ value = @($w.GroupTeams | Where-Object { $_.Type -in $kinds } | ForEach-Object { & $row @{ teamid = $_.Id; name = 'Ops Team'; _businessunitid_value = $(if ($_.ContainsKey('Unit')) { $_.Unit } else { 'unit-one' }) } }) }
                    }
                    '^teams\((group-\d+)\)/teamroles_association\?\$select=roleid,_parentrootroleid_value$' {
                        $team = $Matches[1]
                        return @{ value = @(($w.GroupTeams | Where-Object { $_.Id -eq $team }).Roles | Where-Object { $_ } | ForEach-Object { & $roleRow $_ }) }
                    }
                    '^teams\((group-\d+)\)/teammembership_association\?\$select=systemuserid$' {
                        $team = $Matches[1]
                        return @{ value = @(($w.GroupTeams | Where-Object { $_.Id -eq $team }).Members | Where-Object { $_ } | ForEach-Object { & $row @{ systemuserid = $_ } }) }
                    }
                    '^teams\?' {
                        return @{ value = @(
                                & $row @{ teamid = $w.RootTeam; name = 'Team Root'; _businessunitid_value = 'unit-root'; businessunitid = (& $row @{ name = 'Unit Root' }) }
                                & $row @{ teamid = $w.UnitTeam; name = 'Team One'; _businessunitid_value = 'unit-one'; businessunitid = (& $row @{ name = 'Unit One' }) }
                                & $row @{ teamid = $w.ReservedTeam; name = 'Team Reserved'; _businessunitid_value = 'unit-reserved'; businessunitid = (& $row @{ name = 'Unit Reserved' }) }
                                $w.MoreTeams | ForEach-Object { & $row @{ teamid = $_; name = 'Team One'; _businessunitid_value = 'unit-two'; businessunitid = (& $row @{ name = 'Unit One' }) } }) }
                    }
                    "^businessunits\?.*name eq 'Spaarke Ontology Writer'" { return @{ value = @(& $row @{ businessunitid = 'unit-reserved'; name = 'Unit Reserved' }) } }
                    "^businessunits\?.*name eq 'External Collaborators'" { return @{ value = @(if ($w.ExternalUnit) { & $row @{ businessunitid = 'unit-external'; name = 'Unit Reserved' } }) } }
                    '^businessunits\?' { return @{ value = @() } }
                    '^systemusers\?.*applicationid eq ([0-9a-f-]+)' {
                        if ($Matches[1] -eq $w.OntologyAppId) { return @{ value = @($w.OntologyAccounts | ForEach-Object { & $row $_ }) } }
                        $found = switch ($Matches[1]) { $w.BffAppId { $w.Bff } }
                        return @{ value = @(if ($found) { & $row @{ systemuserid = $found; fullname = (& $userName $found) } }) }
                    }
                    '^systemusers\?.*filter=isdisabled eq false$' { return @{ value = @($w.People | Where-Object { -not $_.Disabled } | ForEach-Object {
                                    $user = @{ systemuserid = $_.Id; applicationid = $_.App; accessmode = $(if ($_.ContainsKey('Mode')) { $_.Mode } else { 0 }); _businessunitid_value = $_.Unit
                                        azureactivedirectoryobjectid = $(if ($_.ContainsKey('EntraId')) { $_.EntraId } else { 'eeeeeeee-0000-4000-8000-000000000001' }) }
                                    if ($_.NoApplicationAnswer) { $user.Remove('applicationid') }
                                    # As the platform, which answers no column that was not asked for.
                                    if ($_.NoEntraAnswer -or $path -notmatch '\$select=[^&]*\bazureactivedirectoryobjectid\b') { $user.Remove('azureactivedirectoryobjectid') }
                                    if ($_.NoModeAnswer) { $user.Remove('accessmode') }
                                    & $row $user }) } }
                    '^systemusers\(([0-9a-f-]+)\)/Microsoft\.Dynamics\.CRM\.RetrieveUserSetOfPrivilegesByNames\(PrivilegeNames=@p1\)\?@p1=\["prvReadsprk_IPRight"\]$' {
                        $who = $Matches[1]
                        return & $row @{ RolePrivileges = @(if (@($w.People | Where-Object { $_.Id -eq $who }).Read) { $w.Held | ForEach-Object { & $row $_ } }) }
                    }
                    '^systemusers\(([0-9a-f-]+)\)/Microsoft\.Dynamics\.CRM\.RetrieveUserSetOfPrivilegesByNames\(PrivilegeNames=@p1\)\?@p1=\["prvCreatesprk_ipfilingtype_ref","prvWritesprk_ipfilingtype_ref","prvDeletesprk_ipfilingtype_ref"\]$' {
                        $who = $Matches[1]; $types = @(($w.People | Where-Object { $_.Id -eq $who }).Types | Where-Object { $_ })
                        return & $row @{ RolePrivileges = @(if ($types -and $w.TypeHeld) { $w.TypeHeld | ForEach-Object { & $row $_ } } else { $types | ForEach-Object { & $row @{ PrivilegeName = "prv$($_)sprk_ipfilingtype_ref"; Depth = 'Global' } } }) }
                    }
                    "^EntityDefinitions\(LogicalName='sprk_ipfilingtype_ref'\)\?.*Privileges" { return & $row @{ LogicalName = 'sprk_ipfilingtype_ref'; Privileges = @($w.TypePrivileges | ForEach-Object { & $row $_ }) } }
                    "^EntityDefinitions\(LogicalName='sprk_ipright'\)\?.*Privileges" { return & $row @{ LogicalName = 'sprk_ipright'; Privileges = @($w.Privileges | ForEach-Object { & $row $_ }) } }
                    "^roles\?.*name eq '([^']+)'" { return @{ value = @(if ($Matches[1] -notin $w.RolesMissing) { & $row @{ roleid = $(if ($Matches[1] -eq 'System Administrator') { 'namedadmin' } else { $Matches[1] }) } }) } }
                    '^roles\(sysadmin\)/systemuserroles_association\?\$select=.*isdisabled' {
                        return @{ value = @(& $row @{ systemuserid = $w.Admin; fullname = 'Alice Admin'; applicationid = $null; isdisabled = $false }
                                if ($w.BffAdmin) { & $row @{ systemuserid = $w.Bff; fullname = 'Bea Backend'; applicationid = 'x'; isdisabled = $false } }) }
                    }
                    '^roles\((namedadmin|copy:sysadmin)\)/systemuserroles_association\?\$select=.*isdisabled' {
                        return @{ value = @($(if ($Matches[1] -eq 'namedadmin') { $w.NamedAdmins } else { $w.CopyAdmins }) | ForEach-Object { & $row @{ systemuserid = $_; fullname = 'Mallory'; applicationid = $null; isdisabled = $false } }) }
                    }
                    '^roles\(sysadmin\)/teamroles_association\?\$select=(teamid,teamtype|name)$' { return @{ value = @($w.AdminTeams | ForEach-Object { & $row @{ teamid = $_; teamtype = 2; name = 'Ops Team' } }) } }
                    '^WhoAmI$' { return & $row @{ UserId = $w.Operator.Id } }
                    '^roleprivilegescollection\?\$filter=privilegeid eq ([0-9a-f-]+)&\$select=roleid,privilegedepthmask$' {
                        $asked = $Matches[1]
                        $kind = if ($asked -in $w.Privileges.PrivilegeId) { 'Right' } else { "$(($w.TypePrivileges | Where-Object { $_.PrivilegeId -eq $asked }).PrivilegeType)" }
                        $ids = if ($w.RoleAnswer.ContainsKey($kind)) { @($w.RoleAnswer[$kind]) } elseif ($kind -eq 'Right') { @(& $allRoles | Where-Object { (& $rootOf ($_ -replace '^copy:', '')).Right }) } else { @(& $allRoles | Where-Object { (& $rootOf ($_ -replace '^copy:', '')).Gives -contains $kind }) }
                        return @{ value = @($ids | ForEach-Object { & $row @{ roleid = $_; privilegedepthmask = 8 } }) }
                    }
                    '^systemusers\(([0-9a-f-]+)\)/systemuserroles_association\?\$select=roleid(,_parentrootroleid_value)?$' {
                        $who = $Matches[1]
                        return @{ value = @(@($w.People) + $w.Operator | Where-Object { $_.Id -eq $who } | ForEach-Object { & $rolesOf $_ } | ForEach-Object { & $roleRow $_ }) }
                    }
                    '^systemusers\(([0-9a-f-]+)\)/teammembership_association\?\$select=teamid$' {
                        $who = $Matches[1]
                        return @{ value = @((@($w.People) + $w.Operator | Where-Object { $_.Id -eq $who }).TeamRoles | Where-Object { $_ } | ForEach-Object { & $row @{ teamid = "with-$_" } }) +
                            @($w.People | Where-Object { $_.Id -eq $who -and $_.InReaderTeam } | ForEach-Object { & $row @{ teamid = $w.UnitTeam } }) }
                    }
                    "^teams\($($w.UnitTeam)\)/teamroles_association" { return @{ value = @() } }
                    '^teams\(with-([^)]+)\)/teamroles_association\?\$select=roleid(?:,_parentrootroleid_value)?$' { return @{ value = @(& $row @{ roleid = $Matches[1]; _parentrootroleid_value = $Matches[1] -replace '^copy:', '' }) } }
                    '^roles\(([^)]+)\)\?\$select=roleid,name,ismanaged,_roletemplateid_value,_parentrootroleid_value$' {
                        $role = & $rootOf $Matches[1]
                        return & $row @{ roleid = $Matches[1]; name = $role.name; ismanaged = $role.ismanaged; _roletemplateid_value = $role._roletemplateid_value; _parentrootroleid_value = $(if ($role.ContainsKey('Root')) { $role.Root } else { $Matches[1] }) }
                    }
                    '^roles\(Spaarke IP User\)/systemuserroles_association' { return @{ value = @($w.IpUsers | ForEach-Object { & $row $_ }) } }
                    '^roles\(Spaarke IP User\)/teamroles_association' { return @{ value = @($w.IpUserTeams | ForEach-Object { & $row @{ teamid = $_; teamtype = $(if ($w.TeamType.ContainsKey($_)) { $w.TeamType[$_] } else { 0 }); name = 'Ops Team' } }) } }
                    '^roles\(Spaarke IP Administrator\)/systemuserroles_association' { return @{ value = @() } }
                    '^roles\(Spaarke IP Administrator\)/teamroles_association' { return @{ value = @($w.IpAdminTeams | ForEach-Object { & $row @{ teamid = $_; teamtype = $(if ($w.TeamType.ContainsKey($_)) { $w.TeamType[$_] } else { 0 }); name = 'Ops Team' } }) } }   # held through a team
                    '^roles\?\$select=roleid,_parentrootroleid_value$' {
                        return @{ value = @(& $allRoles | Where-Object { $_ -notin $w.Unlisted } | ForEach-Object { & $roleRow $_ }) }
                    }
                    # The template id is on the root role; a copy is answered without one.
                    '^roles\?\$select=roleid,_parentrootroleid_value,_roletemplateid_value$' {
                        return @{ value = @(& $allRoles | Where-Object { $_ -notin $w.Unlisted } | ForEach-Object { $role = & $roleRow $_; $role | Add-Member _roletemplateid_value (& $templateOf $_); $role }) }
                    }
                    '^roles\(([^)]+)\)/systemuserroles_association\?\$select=systemuserid$' {
                        $role = $Matches[1]
                        return @{ value = @($w.People | Where-Object { $role -in @(& $rolesOf $_) } | ForEach-Object { & $row @{ systemuserid = $_.Id } }) }
                    }
                    '^roles\(([^)]+)\)/teamroles_association\?\$select=teamid$' {
                        $role = $Matches[1]
                        return @{ value = @(if (@($w.People | Where-Object { $role -in @($_.TeamRoles) }).Count -gt 0) { & $row @{ teamid = "with-$role" } }
                                $w.GroupTeams | Where-Object { $role -in @($_.Roles) } | ForEach-Object { & $row @{ teamid = $_.Id } }) }
                    }
                    '^teams\(with-([^)]+)\)/teammembership_association\?\$select=systemuserid$' {
                        $role = $Matches[1]
                        return @{ value = @($w.People | Where-Object { $role -in @($_.TeamRoles) } | ForEach-Object { & $row @{ systemuserid = $_.Id } }) }
                    }
                    '^roles\(.*/teamroles_association' { return @{ value = @() } }
                    '^teams\(empty\)/teammembership_association' { return @{ value = @() } }
                '^teams\(ops\)/teammembership_association' { return @{ value = @(& $row @{ systemuserid = $w.IpAdmin; fullname = 'Ada Administrator'; isdisabled = $false }) } }
                    '^systemusers\(([0-9a-f-]+)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipalAttributePrivileges\(\)' {
                        $who = $Matches[1]
                        $w.Asked.Add($who)
                        return & $row @{ AttributePrivileges = @($w.Pairs | ForEach-Object { & $row @{ AttributeId = "id-$_"; CanRead = $(if ($w.Masked[$who] -eq $_) { 0 } else { 4 }) } }) }
                    }
                    '^sprk_ipfilingtype_refs\?\$select=sprk_ipfilingtype_refid,sprk_code,sprk_route$' { return @{ value = @($w.FilingTypes | ForEach-Object { & $row $_ }) } }
                    '^sprk_iprights\?\$select=sprk_iprightid,sprk_filingdate,_sprk_filingtypeid_value,_sprk_parentrightid_value$' {
                        return @{ value = @($w.Rights | ForEach-Object { & $row @{ sprk_iprightid = $_.Id; _sprk_filingtypeid_value = $_.Type; _sprk_parentrightid_value = $_.Parent; sprk_filingdate = $_.Date } }) }
                    }
                    '^sprk_iprights\?\$select=sprk_iprightid,_sprk_familyid_value,_sprk_regardingipfamily_value$' {
                        return @{ value = @($w.FamilyRows | ForEach-Object { $right = @{ sprk_iprightid = $_.Id; _sprk_familyid_value = $_.Family; _sprk_regardingipfamily_value = $_.Stamp }; if ($_.Without) { $right.Remove($_.Without) }; & $row $right }) }
                    }
                    '^sprk_recordtype_refs\?' { return @{ value = @('sprk_iprenewal', 'sprk_ipright', 'sprk_ipfamily', 'sprk_event' | ForEach-Object { & $row @{ sprk_recordtype_refid = "type-$_"; sprk_recordlogicalname = $_ } }) } }
                    '^sprk_fieldmappingprofiles\?' { return @{ value = @('sprk_iprenewal', 'sprk_ipright', 'sprk_ipfamily', 'sprk_event' | ForEach-Object { & $row @{ sprk_fieldmappingprofileid = "profile-$_"; _sprk_targetrecordtype_value = "type-$_" } }) } }
                    "^(sprk_fieldmappingrules|sprk_emailupdatefields|sprk_aitopicregistries)\?.*eq '([^']+)'" { return @{ value = @($w.Config["$($Matches[1])|$($Matches[2])"] | Where-Object { $_ } | ForEach-Object { & $row $_ }) } }
                    "^EntityDefinitions\(LogicalName='([^']+)'\)/ManyToOneRelationships" {
                        $t = $Matches[1]
                        return @{ value = @($w.Pairs | Where-Object { $_ -like "$t.*id" -or ($_ -like "$t.*" -and $w.Lookups[$_]) } | ForEach-Object { & $row @{ ReferencingAttribute = ($_ -split '\.')[1]; ReferencingEntityNavigationPropertyName = ($_ -split '\.')[1] } }) }
                    }
                    "^EntityDefinitions\(LogicalName='sprk_iprenewal'\)/Keys" { return @{ value = @($w.Keys | ForEach-Object { & $row @{ SchemaName = $_ } }) } }
                    "^EntityDefinitions\(LogicalName='([^']+)'\)/Attributes\(LogicalName='([^']+)'\)" {
                        $key = "$($Matches[1]).$($Matches[2])"
                        $column = $Matches[2]
                        if ($key -in $w.Missing) { throw (New-CallFailure 404) }
                        $answer = @{ '@odata.type' = '#Microsoft.Dynamics.CRM.PicklistAttributeMetadata'; LogicalName = $Matches[2]; MetadataId = "id-$key"; IsSecured = [bool]$w.Secured[$key] }
                        if ($w.Lookups[$key]) { $answer['@odata.type'] = '#Microsoft.Dynamics.CRM.LookupAttributeMetadata'; $answer.Targets = @($w.Lookups[$key]); $answer.Format = 'None' }
                        if ($path -match 'select=.*IsSecured') {
                            if ($key -in $w.Unreadable) { throw 'read refused' }
                            if ($key -in $w.Empty -or ($key -in $w.EmptyAfterWrite -and @($w.Writes | Where-Object { $_ -like "Put *'$column')" }).Count -gt 0)) { $answer.Remove('IsSecured') }
                        }
                        return & $row $answer
                    }
                    "^EntityDefinitions\(LogicalName='([^']+)'\)\?" { return & $row @{ MetadataId = "meta-$($Matches[1])"; EntitySetName = @{ sprk_iprenewal = 'sprk_iprenewals'; sprk_ipright = 'sprk_iprights'; sprk_ipfamily = 'sprk_ipfamilies' }[$Matches[1]] } }
                    "^systemforms\?.*objecttypecode eq '([^']+)'" { if ($w.NoForms) { return @{ value = @() } }; return @{ value = @(& $row @{ formid = "form-$($Matches[1])"; type = $w.FormType; name = 'Maker Name'; formxml = $(if ($w.FormXml[$Matches[1]]) { $w.FormXml[$Matches[1]] } else { '<form/>' }) }) } }
                    "^savedqueries\?.*returnedtypecode eq '([^']+)'" {
                        $t = $Matches[1]
                        $cells = @($w.Pairs | Where-Object { $_ -like "$t.*" } | ForEach-Object { '<cell name="' + ($_ -split '\.')[1] + '"/>' }) -join ''
                        return @{ value = @(& $row @{ savedqueryid = "view-$t"; layoutxml = "<grid><row>$cells</row></grid>" }) }
                    }
                    '^customcontroldefaultconfigs\?' { return @{ value = @(if ($w.EditableGrid) { & $row @{ controldescriptionxml = '<x><EnableEditing static="true" type="Enum">yes</EnableEditing></x>' } }) } }
                    '^webresourceset\?' { return @{ value = @($w.WebResources | ForEach-Object { & $row @{ name = $_.name; webresourcetype = 3; ismanaged = [bool]$_.managed; content = $(if ($null -ne $_.text) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($_.text)) }) } }) } }
                    '^workflows\?' { return @{ value = @($w.Processes | ForEach-Object { & $row $_ }) } }
                    "^fieldpermissions\?.*expand=fieldsecurityprofileid.*entityname eq '([^']+)' and attributelogicalname eq '([^']+)'" {
                        # Every profile that may create or update the column, the accepted writers included.
                        $pair = "$($Matches[1]).$($Matches[2])"; $name = $w.OtherGrants[$pair]
                        $names = @{ $w.Reader = 'Spaarke BFF-Managed Field Readers'; $w.Writer = 'Spaarke BFF-Managed Field Writers'; $w.OntologyProfileId = $w.OntologyProfile }
                        return @{ value = @(
                                foreach ($k in @($w.Perms.Keys | Where-Object { $_ -like "*|$pair" -and ($w.Perms[$_].canupdate -eq 4 -or $w.Perms[$_].cancreate -eq 4) })) {
                                    & $row @{ canupdate = $w.Perms[$k].canupdate; cancreate = $w.Perms[$k].cancreate; fieldsecurityprofileid = (& $row @{ name = $names[($k -split '\|')[0]] }) }
                                }
                                if ($name) { & $row @{ canupdate = 4; cancreate = 0; fieldsecurityprofileid = (& $row @{ name = $name }) } }) }
                    }
                    "^fieldpermissions\?.*_fieldsecurityprofileid_value eq ([0-9a-f-]+)$" {
                        return @{ value = @(foreach ($k in @($w.Perms.Keys | Where-Object { $_ -like "$($Matches[1])|*" })) {
                                    $table, $column = ($k -split '\|')[1] -split '\.'
                                    & $row (@{ entityname = $table; attributelogicalname = $column } + $w.Perms[$k])
                                }) }
                    }
                    "^fieldpermissions\?.*_fieldsecurityprofileid_value eq ([0-9a-f-]+) and entityname eq '([^']+)' and attributelogicalname eq '([^']+)'" {
                        $key = "$($Matches[1])|$($Matches[2]).$($Matches[3])"; $perm = $w.Perms[$key]
                        return @{ value = @(if ($perm) { & $row (@{ fieldpermissionid = $key } + $perm) }) }
                    }
                }
                throw "Test: unexpected read $u"
            }
            $second = $path.EndsWith('&page=2')
            $answer = & $answerOf ($path -replace '&page=2$', '')
            if ($w.Paged -and $path -match $w.Paged) {
                $rows = @($answer.value)
                if ($second) { return @{ value = @($rows | Select-Object -Last 1) } }
                return @{ value = @($rows | Select-Object -SkipLast 1); '@odata.nextLink' = "https://example.crm.dynamics.com/api/data/v9.2/$path&page=2" }
            }
            $answer
        }
    }

    Context '<Name>' -ForEach $script:TargetCases {
        It 'secures exactly the columns written out in this file, no more and no fewer' {
            $w = Reset-World $Name 'Before'
            @($w.Pairs | Sort-Object) | Should -Be @($Columns | Sort-Object)
        }
        It 'the dry run names every column, asks for its confirmation switch, and writes nothing' {
            $w = Reset-World $Name 'Before'
            $r = Invoke-Script $Name
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'DRY RUN complete'
            $r.Output | Should -Not -Match '(?m)^\s+(FAIL|MISSING)\s'
            foreach ($p in $w.Pairs) { $r.Output | Should -Match ('WOULD\s+secure ' + [regex]::Escape($p) + ',') }
            $r.Output | Should -Match "INFO\s+\(p4\) -$Switch is required for -Apply"
            $w.Writes.Count | Should -Be 0
        }
        It '-Apply refuses without its confirmation switch and writes nothing (must fire)' {
            $w = Reset-World $Name 'Before'; $w.AllowWrites = $true
            Assert-Refused (Invoke-Script $Name @{ Apply = $true }) "FAIL\s+\(p4\) -$Switch not passed"
        }
        It 'refuses the confirmation switch of another target' {
            [void](Reset-World $Name 'Before')
            $other = @($script:Switches.Keys | Where-Object { $_ -ne $Name } | Sort-Object)[0]
            (Invoke-Script $Name @{ $script:Switches[$other] = $true }).Error | Should -Match "-$($script:Switches[$other]) applies to -Target $other only"
        }
        It '-Apply secures exactly its columns, grants both profiles and publishes (must not fire)' {
            $w = Reset-World $Name 'Before'
            $r = Invoke-Apply $Name
            $r.Error | Should -BeNullOrEmpty
            $r.Output | Should -Match 'PASS: '
            $r.ExitCode | Should -Be 0
            @($w.Writes | Where-Object { $_ -like 'Put *' }).Count | Should -Be $Columns.Count
            # The Ontology writer's own profile: Read and Update, no Create, on this target's columns; nothing for the other two targets.
            @($w.Perms.Keys | Where-Object { $_ -like "$($script:OntologyProfileId)|*" } | ForEach-Object { ($_ -split '\|')[1] } | Sort-Object) | Should -Be @($(if ($Writer) { $Columns | Sort-Object }))
            foreach ($p in $w.Pairs) {
                if ($Writer) { $o = $w.Perms["$($script:OntologyProfileId)|$p"]; "$($o.canread) $($o.cancreate) $($o.canupdate)" | Should -Be '4 0 4' }
                $w.Secured[$p] | Should -BeTrue
                $w.Perms["$($w.Reader)|$p"].canread | Should -Be 4
                $w.Perms["$($w.Reader)|$p"].canupdate | Should -Be 0
                $w.Perms["$($w.Writer)|$p"].cancreate | Should -Be 4
                $w.Perms["$($w.Writer)|$p"].canupdate | Should -Be 4
            }
            foreach ($t in @($script:List[$Name].Keys)) { "$($w.PublishXml)" | Should -Match "<entity>$t</entity>" }
        }
        It '-Verify passes on a conforming environment and fails while one column is unsecured' {
            $w = Reset-World $Name 'Locked'
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.Output | Should -Match 'PASS: '
            $r.ExitCode | Should -Be 0
            $w.Secured[$w.Pairs[0]] = $false
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match ('MISSING\s+' + [regex]::Escape($w.Pairs[0]) + ' is NOT field-secured')
            $w.Writes.Count | Should -Be 0
        }
        It '-Verify ends with 3, not 0 and not 1, while nobody holds either IP role' {
            $w = Reset-World $Name 'Locked'; $w.IpUsers = @(); $w.IpAdminTeams = @()
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Not -MatchExactly 'PASS'
            $w.Writes.Count | Should -Be 0
        }
        It 'where an import already did the work, the dry run has nothing to do, -Apply writes no column and no row, and -Verify passes' {
            $w = Reset-World $Name 'Locked'; $w.BffAdmin = 'Direct'
            $rows = @($w.Perms.Keys | Sort-Object)
            $r = Invoke-Script $Name
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'DRY RUN complete'
            $r.Output | Should -Not -Match '(?m)^\s+(WOULD|DONE|FAIL|MISSING)\s'
            foreach ($p in $w.Pairs) { $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' is field-secured') }
            $w.Writes.Count | Should -Be 0
            $r = Invoke-Apply $Name
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'PASS: '
            $r.Output | Should -Not -Match '(?m)^\s+(WOULD|DONE|FAIL|MISSING)\s'
            @($w.Writes) | Should -Be @('Post PublishXml')
            $w.Writes.Clear()
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'PASS: '
            $w.Writes.Count | Should -Be 0
            @($w.Perms.Keys | Sort-Object) | Should -Be $rows
            foreach ($p in $w.Pairs) { $w.Secured[$p] | Should -BeTrue }

            # Must fire: one row short, the dry run has that one row to do.
            $w.Perms.Remove("$($w.Reader)|$($w.Pairs[0])")
            $r = Invoke-Script $Name
            [regex]::Matches($r.Output, '(?m)^\s+WOULD\s').Count | Should -Be 1
            $r.Output | Should -Match ('WOULD\s+grant Spaarke BFF-Managed Field Readers on ' + [regex]::Escape($w.Pairs[0]))
        }
        It '-Revert says that the next SpaarkeMaster import secures the columns again, for a target that the package holds and for no other' {
            foreach ($state in 'Locked', 'Before') {
                $w = Reset-World $Name $state
                (Invoke-Script $Name @{ Revert = $true }).Output -match 'INFO\s+the SpaarkeMaster package holds this target: its next import can secure these columns again: run -Verify after the import, and -Apply if it fails' |
                    Should -Be ($Name -eq 'IpRightStatus')
            }
        }
        It '-Revert is a dry run; -Revert -Apply takes back exactly this target and publishes' {
            $w = Reset-World $Name 'Locked'
            $w.Secured['sprk_matter.sprk_accesspermission'] = $true
            $r = Invoke-Script $Name @{ Revert = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'DRY RUN complete'
            $w.Writes.Count | Should -Be 0
            $w.AllowWrites = $true
            $r = Invoke-Script $Name @{ Revert = $true; Apply = $true }
            $r.ExitCode | Should -Be 0
            foreach ($p in $w.Pairs) { $w.Secured[$p] | Should -BeFalse }
            $w.Secured['sprk_matter.sprk_accesspermission'] | Should -BeTrue
            @($w.Writes | Where-Object { $_ -like 'Put *' }).Count | Should -Be $Columns.Count
            @($w.Writes | Where-Object { $_ -notlike 'Put *' -and $_ -notlike 'Delete *' }) | Should -Be @('Post PublishXml')
            # The two BFF profiles keep their rows; the Ontology writer's profile ends without rows for the reverted columns.
            foreach ($p in $w.Pairs) { $w.Perms.ContainsKey("$($w.Reader)|$p") | Should -BeTrue; $w.Perms.ContainsKey("$($w.Writer)|$p") | Should -BeTrue }
            @($w.Writes | Where-Object { $_ -like 'Delete *' }).Count | Should -Be $(if ($Writer) { $Columns.Count } else { 0 })
            @($w.Perms.Keys | Where-Object { $_ -like "$($script:OntologyProfileId)|*" }).Count | Should -Be 0
        }
        It '-Verify names the two cases an import can leave, each with what it means and the command: not secured, and secured without a profile''s rows' {
            $w = Reset-World $Name 'Locked'
            (Invoke-Script $Name @{ Verify = $true }).Output | Should -Not -Match 'SpaarkeMaster import|NOT SECURED|SECURED WITHOUT'
            $w.Secured[$w.Pairs[0]] = $false
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.Output | Should -Match ('NOT SECURED: ' + [regex]::Escape($w.Pairs[0]) + '\.')
            $r.Output | Should -Match 'a SpaarkeMaster import can have removed the security'
            $who = if ($Writer -or $Name -in 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily') { ' -OntologyWriterApplicationId <id>' } else { '' }
            $command = [regex]::Escape("Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target $Name -BffApplicationIds <ids>$who -$Switch -Apply")
            $r.Output | Should -Match $command
            $r.Output | Should -Not -Match 'SECURED WITHOUT PERMISSIONS'

            # Each profile's row alone, on the last column: still secured, so this is the second case and not the first.
            $profiles = @(@{ Id = $w.Reader; Name = 'Spaarke BFF-Managed Field Readers' }, @{ Id = $w.Writer; Name = 'Spaarke BFF-Managed Field Writers' })
            if ($Writer) { $profiles += @{ Id = $script:OntologyProfileId; Name = $script:OntologyProfile } }
            foreach ($p in $profiles) {
                $w = Reset-World $Name 'Locked'; $column = $w.Pairs[-1]; $w.Perms.Remove("$($p.Id)|$column")
                $r = Invoke-Script $Name @{ Verify = $true }
                $r.ExitCode | Should -Be 1
                $r.Output | Should -Match ([regex]::Escape("SECURED WITHOUT PERMISSIONS: $column ($($p.Name))."))
                $r.Output | Should -Match 'users read them EMPTY; without a writer''s, the application''s writes can fail'
                $r.Output | Should -Match $command
                $r.Output | Should -Not -Match 'NOT SECURED: '
            }

            # Both at once: both are named. An unsecured column is only in the first list, though it has no rows either.
            $w = Reset-World $Name 'Locked'; $w.Secured[$w.Pairs[0]] = $false
            foreach ($k in @($w.Perms.Keys)) { $w.Perms.Remove($k) }
            $r = Invoke-Script $Name @{ Verify = $true }
            $r.Output | Should -Match ('NOT SECURED: ' + [regex]::Escape($w.Pairs[0]) + '\.')
            if ($w.Pairs.Count -gt 1) { $r.Output | Should -Match ('SECURED WITHOUT PERMISSIONS: ' + [regex]::Escape($w.Pairs[1])) }
            $r.Output | Should -Not -Match ('SECURED WITHOUT PERMISSIONS: [^\r\n]*' + [regex]::Escape("$($w.Pairs[0]) ("))
        }
    }

    Context 'the renewal row''s own preconditions' {
        It '-Apply refuses while the retired key exists; -Verify fails on it (must fire)' {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.Keys = @('sprk_iprenewal_source', 'sprk_iprenewal_rightperiod')
            Assert-Refused (Invoke-Apply 'IpRenewalRow') 'FAIL\s+\(p8\) the retired alternate key sprk_iprenewal_rightperiod exists'
            $w = Reset-World 'IpRenewalRow' 'Locked'; $w.Keys = @('sprk_iprenewal_rightperiod')
            (Invoke-Script 'IpRenewalRow' @{ Verify = $true }).ExitCode | Should -Be 1
        }
        It '-Apply refuses unless the row-id check answers 0: <Case> (must fire)' -ForEach @(
            @{ Case = 'two rows with another id'; Exit = 1; Out = 'Renewal rows: 7. With another id than the computed one: 2.'; Pattern = 'FAIL\s+\(p9\) 2 of 7 renewal rows' }
            @{ Case = 'the check failed'; Exit = 1; Out = 'no answer'; Pattern = 'FAIL\s+\(p9\) the renewal row ids could not be checked' }
            @{ Case = 'counts of 0 with a failing exit code'; Exit = 1; Out = 'Renewal rows: 7. With another id than the computed one: 0.'; Pattern = 'FAIL\s+\(p9\) 0 of 7 renewal rows' }
        ) {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.RowCheck = @{ Exit = $Exit; Out = $Out }
            Assert-Refused (Invoke-Apply 'IpRenewalRow') $Pattern
        }
        It 'asks for the key and the row ids for the renewal row only' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Keys = @('sprk_iprenewal_rightperiod'); $w.RowCheck = @{ Exit = 1; Out = '' }
            (Invoke-Script 'IpRightStatus').Output | Should -Not -Match '\(p8\)|\(p9\)'
            Should -Invoke pwsh -Times 0 -Exactly
        }
    }

    It 'the instruction target says that nobody can set a renewal instruction until 064c ships; no other target says it' {
        [void](Reset-World 'IpRenewalInstruction' 'Before')
        (Invoke-Script 'IpRenewalInstruction').Output | Should -Match 'nobody can set a renewal instruction in this environment until the typed instruction path \(task 064c\) ships'
        [void](Reset-World 'IpRightStatus' 'Before')
        (Invoke-Script 'IpRightStatus').Output | Should -Not -Match 'nobody can set'
    }

    Context 'writers and readers' {
        It '-Apply refuses, before anything is secured, while another profile grants update (must fire); -Verify fails on it' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.OtherGrants['sprk_ipright.sprk_lifecycle'] = 'Another profile'
            Assert-Refused (Invoke-Apply 'IpRightStatus') "FAIL\s+\(p11\) profile 'Another profile' already grants create or update on sprk_ipright\.sprk_lifecycle"
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.OtherGrants['sprk_ipright.sprk_lifecycle'] = 'Another profile'
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+profile 'Another profile' can also write sprk_ipright\.sprk_lifecycle"
        }
        It '-Verify fails on a missing writer grant, a writer without update, and a reader with update (must fire)' {
            $w = Reset-World 'IpRenewalRow' 'Locked'
            $w.Perms.Remove("$($w.Writer)|sprk_iprenewal.sprk_outcome")
            $w.Perms["$($w.Writer)|sprk_iprenewal.sprk_paidon"].canupdate = 0
            $w.Perms["$($w.Reader)|sprk_iprenewal.sprk_pipeline"].canupdate = 4
            $r = Invoke-Script 'IpRenewalRow' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'MISSING\s+Spaarke BFF-Managed Field Writers on sprk_iprenewal\.sprk_outcome'
            $r.Output | Should -Match 'FAIL\s+Spaarke BFF-Managed Field Writers on sprk_iprenewal\.sprk_paidon is read=4 create=4 update=0'
            $r.Output | Should -Match 'FAIL\s+Spaarke BFF-Managed Field Readers on sprk_iprenewal\.sprk_pipeline is read=4 create=0 update=4'
        }
        It 'needs the Ontology writer named where it writes the columns: <_> (must fire)' -ForEach 'IpRightStatus', 'IpRightLastChangedBy' {
            [void](Reset-World $_ 'Locked')
            $r = Invoke-Script $_ @{ Verify = $true } -NoOntologyWriter
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required'
            $w = Reset-World $_ 'Before'; $w.AllowWrites = $true
            Assert-Refused (Invoke-Script $_ @{ Apply = $true; $script:Switches[$_] = $true } -NoOntologyWriter) 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required'
        }
        It 'refuses one identity named as both the BFF and the Ontology writer, and an Ontology writer for a target it does not write' {
            [void](Reset-World 'IpRightStatus' 'Before')
            (Invoke-Script 'IpRightStatus' @{ OntologyWriterApplicationId = "{$($script:BffAppId.ToUpperInvariant())}" }).Error | Should -Match 'also one of the -BffApplicationIds'
            foreach ($t in 'IpRenewalRow', 'IpRenewalInstruction') { (Invoke-Script $t @{ OntologyWriterApplicationId = $script:OntologyAppId }).Error | Should -Match 'applies to -Target IpRightStatus, IpRightBaseDates, IpRightTypeAndParent, IpRightFamily and IpRightLastChangedBy only' }
        }
        It 'the BFF''s writer profile refuses <Case>, in -Apply and in -Verify (must fire)' -ForEach @(
            @{ Case = 'another user or an unknown application user'; Change = { param($w) $w.WriterUsers.Add($w.Stranger) }; Pattern = 'FAIL\s+\(p3\) 1 other user\(s\) and 0 team\(s\) hold the writer profile' }
            @{ Case = 'a team'; Change = { param($w) $w.WriterTeams = @($w.UnitTeam) }; Pattern = 'FAIL\s+\(p3\) 0 other user\(s\) and 1 team\(s\) hold the writer profile' }
            @{ Case = 'the Ontology writer'; Change = { param($w) $w.WriterUsers.Add($w.Ontology) }; Pattern = 'FAIL\s+\(p3\) the Ontology writer holds ''Spaarke BFF-Managed Field Writers''' }
            @{ Case = 'a missing BFF user'; Change = { param($w) $w.WriterUsers.Clear() }; Pattern = 'FAIL\s+\(p3\) 0 of 1 BFF application user\(s\) hold the writer profile' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; & $Change $w
            Assert-Refused (Invoke-Apply 'IpRightStatus') $Pattern
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
        }
        It 'the Ontology writer on the BFF''s writer profile is refused for the renewal row too, where it is not named' {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.WriterUsers.Add($w.Ontology)
            Assert-Refused (Invoke-Apply 'IpRenewalRow') 'FAIL\s+\(p3\) 1 other user\(s\) and 0 team\(s\) hold the writer profile'
        }
        It 'an application id without an application user is refused (must fire)' {
            $w = Reset-World 'IpRenewalRow' 'Before'; $w.BffAppId = 'aaaaaaaa-0000-4000-8000-000000000009'
            Assert-Refused (Invoke-Apply 'IpRenewalRow') 'FAIL\s+\(p3\) no application user for one of the -BffApplicationIds'
            $w = Reset-World 'IpRightStatus' 'Before'; $w.OntologyAppId = 'aaaaaaaa-0000-4000-8000-000000000009'
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p3\) no application user for -OntologyWriterApplicationId'
        }
        It 'fails while a business unit''s default team is not on the reader profile (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; [void]$w.ReaderTeams.Remove($w.UnitTeam)
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p2\) the reader profile is on 1 of 2 business units'' default teams'
        }
        It 'fails while a reserved unit''s default team holds the reader profile (must fire); the unit itself is not asked for' {
            $w = Reset-World 'IpRightStatus' 'Before'
            (Invoke-Script 'IpRightStatus').Output | Should -Match 'OK\s+\(p2\) the reader profile is on 2 of 2 business units'' default teams'
            $w.ReaderTeams.Add($w.ReservedTeam)
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p2\) 1 reserved unit\(s\) hold the reader profile'
        }
        It '-Verify proves Read for the application, IP User and IP Administrator, and fails for a masked reader (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            foreach ($p in $w.Pairs) {
                $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 2 of 2 writer application users: yes')
                $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 1 of 1 Spaarke IP User holders without System Administrator: yes')
                $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 1 of 1 Spaarke IP Administrator holders without System Administrator: yes')
            }
            foreach ($case in @{ Who = $w.User; Group = 'Spaarke IP User holders' }, @{ Who = $w.IpAdmin; Group = 'Spaarke IP Administrator holders' }, @{ Who = $w.Bff; Group = 'writer application users' }) {
                $w.Masked = @{ $case.Who = 'sprk_ipright.sprk_stageid' }
                $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
                $r.ExitCode | Should -Be 1
                $r.Output | Should -Match "FAIL\s+sprk_ipright\.sprk_stageid read by \d of \d $($case.Group)[^\r\n]*: no"
                $r.Output | Should -Not -Match 'FAIL\s+sprk_ipright\.sprk_lifecycle'
            }
        }
        It '-Verify ends with 3 and names each IP role it could not check: <Case>' -ForEach @(
            @{ Case = 'nobody holds either role'; Unheld = @('Spaarke IP User', 'Spaarke IP Administrator'); Change = { param($w) $w.IpUsers = @(); $w.IpAdminTeams = @() } }
            @{ Case = 'only a System Administrator holds IP User'; Unheld = @('Spaarke IP User'); Change = { param($w) $w.IpUsers = @($w.IpUsers[1]) } }
            @{ Case = 'only a disabled user holds IP User'; Unheld = @('Spaarke IP User'); Change = { param($w) $w.IpUsers = @(@{ systemuserid = $w.User; fullname = 'Uma User'; isdisabled = $true }) } }
            @{ Case = 'nobody holds IP Administrator'; Unheld = @('Spaarke IP Administrator'); Change = { param($w) $w.IpAdminTeams = @() } }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w
            # Whoever lost the IP role here has no other role that gives Read on a right, so the question about every enabled user does not ask that person.
            $without = @(if ('Spaarke IP User' -in $Unheld) { $w.User }; if ('Spaarke IP Administrator' -in $Unheld) { $w.IpAdmin })
            foreach ($person in $w.People | Where-Object { $_.Id -in $without }) { $person.Read = $false }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Not -MatchExactly 'PASS'
            $r.Output | Should -Not -Match '(?m)^\s+(FAIL|MISSING)\s'
            foreach ($role in @{ Name = 'Spaarke IP User'; Holder = $w.User }, @{ Name = 'Spaarke IP Administrator'; Holder = $w.IpAdmin }) {
                $isUnheld = $role.Name -in $Unheld
                $r.Output -match "NOT CHECKED: no holder of $($role.Name) [^\r\n]*Read was not asked for this role" | Should -Be $isUnheld
                $r.Output -match "OK\s+\S+ read by 1 of 1 $($role.Name) holders" | Should -Be (-not $isUnheld)
                $w.Asked.Contains($role.Holder) | Should -Be (-not $isUnheld)
            }
            $w.Asked.Contains($w.Admin) | Should -BeFalse
            $r.Output | Should -Match "(?m)^NOT COMPLETE \(exit code 3\): part 1 passed\. Not checked, because the role has no holder to ask: $($Unheld -join ', ')\."
            $r.Output | Should -Match 'before the first IP role is given in this environment'
            $r.Output | Should -Match 'assign the first holders of both IP roles together, then the full -Verify with exit code 0, before either of them works with the role\. If it fails, both roles are taken back'
        }
        It 'a role that only teams without a visible holder have says how many teams, and still ends with 3' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.IpUsers = @(); $w.IpUserTeams = @('empty', 'empty'); $w.IpAdminTeams = @()
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Match 'NOT CHECKED: no holder of Spaarke IP User [^\r\n]*2 team\(s\) have the role, so that nobody holds it is not proved'
            $r.Output | Should -Match 'NOT CHECKED: no holder of Spaarke IP Administrator [^\r\n]*'
            $r.Output | Should -Not -Match 'IP Administrator [^\r\n]*team\(s\)'
            $r.Output | Should -Match 'Given to a team: Spaarke IP User\. After an IP role has been given, a release run does not accept this result\.'
        }
        It '-Verify asks a holder who has the role only through a team, and ends with 0' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.IpUsers = @(); $w.IpUserTeams = @('ops')
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'PASS: '
            $r.Output | Should -Not -Match 'NOT CHECKED'
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { $r.Output | Should -Match "OK\s+sprk_ipright\.sprk_stageid read by 1 of 1 $role holders" }
            $w.Asked.Contains($w.IpAdmin) | Should -BeTrue
        }
        It 'an IP role that an Entra group team has is not fully checked and ends with 3: <Case> (must fire)' -ForEach @(
            @{ Case = 'a security group'; Type = 2 }, @{ Case = 'an Office group'; Type = 3 }, @{ Case = 'a team whose type was not answered'; Type = $null }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.TeamType = @{ ops = $Type }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Match 'NOT FULLY CHECKED: 1 Entra group team\(s\) have Spaarke IP Administrator; members of a group team who never signed in to this environment were not asked'
            $r.Output | Should -Match '(?m)^NOT COMPLETE \(exit code 3\): no FAIL, and both IP roles have a holder who was asked\.'
            $r.Output | Should -Match 'Not fully checked, because an Entra group team has the role: Spaarke IP Administrator\. Members of a group team who never signed in to this environment were not asked\.'
            $r.Output | Should -Match 'OK\s+sprk_ipright\.sprk_stageid read by 1 of 1 Spaarke IP Administrator holders' -Because 'the listed holders are asked'
            $r.Output | Should -Not -MatchExactly 'PASS|NOT CHECKED'
            $r.Output | Should -Not -Match '(?m)^\s+(FAIL|MISSING)\s'
        }
        It 'both IP roles are named when a group team has each of them' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.IpUserTeams = @('ops', 'empty'); $w.TeamType = @{ ops = 2; empty = 3 }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Match 'NOT FULLY CHECKED: 2 Entra group team\(s\) have Spaarke IP User;'
            $r.Output | Should -Match 'has the role: Spaarke IP User, Spaarke IP Administrator\.'
        }
        It 'a role with a group team and without a listed holder says both, and ends with 3' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.IpAdminTeams = @('empty'); $w.TeamType = @{ empty = 2 }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Match 'NOT FULLY CHECKED: 1 Entra group team\(s\) have Spaarke IP Administrator;'
            $r.Output | Should -Match 'NOT COMPLETE \(exit code 3\): part 1 passed\. Not checked, because the role has no holder to ask: Spaarke IP Administrator\.'
            $r.Output | Should -Match 'Not fully checked, because an Entra group team has the role: Spaarke IP Administrator\.'
        }
        It 'an IP role held by a group team and a FAIL end with 1 (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.TeamType = @{ ops = 2 }; $w.Masked = @{ $w.User = 'sprk_ipright.sprk_stageid' }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'NOT FULLY CHECKED: 1 Entra group team'
            $r.Output | Should -Match 'FAIL \(2\):' -Because 'the same person fails as a holder of the role and as one of the enabled users'
            $r.Output | Should -Not -Match 'NOT COMPLETE'
        }
        It 'no Entra group team has an IP role: exit code 0 (must not fire): <Case>' -ForEach @(
            @{ Case = 'an owner team has one'; Change = { param($w) $w.TeamType = @{ ops = 0 } } }
            @{ Case = 'an access team has one'; Change = { param($w) $w.TeamType = @{ ops = 1 } } }
            @{ Case = 'a group team has System Administrator'; Change = { param($w) $w.AdminTeams = @('empty') } }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'PASS: '
            # The question about the reserved units has its own line on group teams, an OK.
            ($r.Output -replace 'OK\s+0 Entra group team\(s\) of the 1 reserved business unit\(s\) hold a role that gives Read on sprk_ipright', '') | Should -Not -Match 'FULLY CHECKED|group team'
        }
        It 'a holder with a role that only has the name System Administrator is asked, and is not counted as one (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.RootRoles.namedadmin._roletemplateid_value = '236750cd-45ae-4939-ab12-b24b920ced93'
            $w.IpUsers += @{ systemuserid = $w.Stranger; fullname = 'Mallory'; isdisabled = $false }; $w.NamedAdmins = @($w.Stranger); $w.Masked = @{ $w.Stranger = 'sprk_ipright.sprk_stageid' }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_stageid read by 1 of 2 Spaarke IP User holders without System Administrator: no'
            $r.Output | Should -Match 'INFO\s+1 enabled user\(s\) \(0 application user\(s\)\) and 0 team\(s\) hold System Administrator'
        }
        It 'a holder with the copy of System Administrator in a business unit is one, and is counted (must not fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.People[2].Roles = @('copy:sysadmin'); $w.CopyAdmins = @($w.User)
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 3
            $r.Output | Should -Match 'NOT CHECKED: no holder of Spaarke IP User is enabled in this environment but System Administrators'
            $r.Output | Should -Match 'INFO\s+2 enabled user\(s\) \(0 application user\(s\)\) and 0 team\(s\) hold System Administrator'
        }
        It 'without the root role of System Administrator its copy is not one, and Read is not proved (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.People[2].Roles = @('copy:sysadmin'); $w.CopyAdmins = @($w.User); $w.Unlisted = @('sysadmin')
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+System Administrator: the role is not in this environment, so Read is not proved'
            $r.Output | Should -Match 'INFO\s+0 enabled user\(s\) \(0 application user\(s\)\) and 0 team\(s\) hold System Administrator'
        }
        It 'a gap ends with 1, also while a role was not checked: <Case> (must fire)' -ForEach @(
            # Gaps: this person fails as a holder of the role and as one of the enabled users.
            @{ Case = 'the holder of the other role cannot read'; Gaps = 2; Change = { param($w) $w.IpAdminTeams = @(); $w.Masked = @{ $w.User = 'sprk_ipright.sprk_stageid' } }; Pattern = 'FAIL\s+sprk_ipright\.sprk_stageid read by 0 of 1 Spaarke IP User holders without System Administrator: no'; Unheld = 'Spaarke IP Administrator' }
            @{ Case = 'a column is not secured'; Change = { param($w) $w.IpUsers = @(); $w.Secured['sprk_ipright.sprk_stageid'] = $false }; Pattern = 'MISSING\s+sprk_ipright\.sprk_stageid is NOT field-secured'; Unheld = 'Spaarke IP User' }
            @{ Case = 'the other role is not there'; Change = { param($w) $w.IpUsers = @(); $w.RolesMissing = @('Spaarke IP Administrator') }; Pattern = 'FAIL\s+Spaarke IP Administrator: the role is not in this environment'; Unheld = 'Spaarke IP User' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
            $r.Output | Should -Match "NOT CHECKED: no holder of $Unheld "
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"
            $r.Output | Should -Not -Match 'NOT COMPLETE'
        }
        It 'a role that is not there, or a read that fails, is a FAIL and never "not checked": <Case> (must fire)' -ForEach @(
            @{ Case = 'IP User is not there'; Change = { param($w) $w.RolesMissing = @('Spaarke IP User') }; Pattern = 'FAIL\s+Spaarke IP User: the role is not in this environment' }
            @{ Case = 'IP Administrator is not there'; Change = { param($w) $w.RolesMissing = @('Spaarke IP Administrator') }; Pattern = 'FAIL\s+Spaarke IP Administrator: the role is not in this environment' }
            @{ Case = 'the look for the role'; Change = { param($w) $w.FailRead = "^roles\?.*'Spaarke IP User'" }; Pattern = 'FAIL\s+Spaarke IP User: its holders could not be counted' }
            @{ Case = 'the role''s users'; Change = { param($w) $w.IpUsers = @(); $w.FailRead = '^roles\(Spaarke IP User\)/systemuserroles_association' }; Pattern = 'FAIL\s+Spaarke IP User: its holders could not be counted' }
            @{ Case = 'the role''s teams'; Change = { param($w) $w.FailRead = '^roles\(Spaarke IP User\)/teamroles_association' }; Pattern = 'FAIL\s+Spaarke IP User: its holders could not be counted' }
            @{ Case = 'a team''s members'; Change = { param($w) $w.FailRead = '^teams\(ops\)/teammembership_association' }; Pattern = 'FAIL\s+Spaarke IP Administrator: its holders could not be counted' }
            @{ Case = 'the second page of the role''s users'; Change = { param($w) $w.IpUsers = @($w.IpUsers[1], $w.IpUsers[0]); $w.Paged = '^roles\(Spaarke IP User\)/systemuserroles_association'; $w.FailRead = '^roles\(Spaarke IP User\)/systemuserroles_association.*&page=2$' }; Pattern = 'FAIL\s+Spaarke IP User: its holders could not be counted' }
            @{ Case = 'an answer without a list'; Change = { param($w) $w.NoList = '^roles\(Spaarke IP User\)/systemuserroles_association' }; Pattern = 'FAIL\s+Spaarke IP User: its holders could not be counted' }
            @{ Case = 'the System Administrators'; Change = { param($w) $w.FailRead = '^roles\(sysadmin\)/systemuserroles_association\?\$select=systemuserid' }; Pattern = 'FAIL\s+System Administrator: its holders could not be counted' }
            # Gaps: the question about every enabled user reads this person's answer, too.
            @{ Case = 'the platform''s answer for a holder'; Gaps = 2; Change = { param($w) $w.FailRead = "^systemusers\($($w.User)\)/Microsoft" }; Pattern = 'FAIL\s+Spaarke IP User holders without System Administrator: the platform''s answer could not be read' }
            @{ Case = 'the platform''s answer for a writer'; Gaps = 2; Change = { param($w) $w.FailRead = "^systemusers\($($w.Bff)\)/Microsoft" }; Pattern = 'FAIL\s+writer application users: the platform''s answer could not be read' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"
            $r.Output | Should -Not -Match 'NOT CHECKED|NOT COMPLETE'
            foreach ($id in $w.User, $w.Admin, $w.IpAdmin, $w.Bff) { $r.Output | Should -Not -Match $id -Because 'a failed read is reported without the id it asked for' }
        }
        It '-Verify does not ask a disabled holder' {
            $w = Reset-World 'IpRightStatus' 'Locked'
            $w.IpUsers += @{ systemuserid = $w.Stranger; fullname = 'Mallory'; isdisabled = $true }; $w.Masked = @{ $w.Stranger = 'sprk_ipright.sprk_stageid' }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.Output | Should -Match 'sprk_ipright\.sprk_stageid read by 1 of 1 Spaarke IP User holders'
            $r.ExitCode | Should -Be 0
        }
        It '-Verify asks the holders on every page: <Path> (must fire)' -ForEach @(
            @{ Path = 'the role''s users'; Paged = '^roles\(Spaarke IP User\)/systemuserroles_association'; Who = 'Stranger' }
            @{ Path = 'the role''s teams'; Paged = '^roles\(Spaarke IP Administrator\)/teamroles_association'; Who = 'IpAdmin' }
            @{ Path = 'a team''s members'; Paged = '^teams\(ops\)/teammembership_association'; Who = 'IpAdmin' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.Paged = $Paged
            $w.IpUsers += @{ systemuserid = $w.Stranger; fullname = 'Mallory'; isdisabled = $false }
            (Invoke-Script 'IpRightStatus' @{ Verify = $true }).ExitCode | Should -Be 0
            $w.Masked = @{ $w[$Who] = 'sprk_ipright.sprk_stageid' }
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_stageid read by \d of \d Spaarke IP \w+ holders without System Administrator: no'
        }
        It '-Verify names a secured column that is compared on the caller''s own read: <_> (must fire)' -ForEach @(
            'sprk_st27state', 'sprk_st27stage', 'sprk_approvedbyuserid', 'sprk_approvedbycontactid', 'sprk_approvedtofileon') {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.Secured["sprk_ipright.$_"] = $true
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+sprk_ipright\.$_ is field-secured"
            $r.Output | Should -Match 'FAIL \(1\):'
        }
        It '-Verify fails on a compared column whose security cannot be read: <_> (must fire)' -ForEach 'Unreadable', 'Empty' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w[$_] = @('sprk_ipright.sprk_st27state')
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_st27state could not be read'
            $r.Output | Should -Match 'FAIL \(1\):'
        }
    }

    Context '<T>: -Verify asks about every enabled user' -ForEach @(
        @{ T = 'IpRightBaseDates'; A = 'sprk_filingdate'; B = 'sprk_nationalphaseentrydate' }
        # More: this target asks a third question about every enabled user, and the same unread answer fails it, too.
        @{ T = 'IpRightTypeAndParent'; More = 1; A = 'sprk_filingtypeid'; B = 'sprk_parentrightid' }
        # Counted: this target counts rights too, and only as a System Administrator.
        @{ T = 'IpRightFamily'; Counted = 1; A = 'sprk_familyid'; B = 'sprk_regardingipfamily' }
    ) {
        BeforeAll {
            $script:Asked = "sprk_ipright.$A", "sprk_ipright.$B"; $script:AskedTarget = $T
            $script:ReadersLine = { param($pair, $result, $of, $answer) "$result\s+$([regex]::Escape($pair)) read by \d+ of $of enabled user\(s\) with Read on sprk_ipright by any role: $answer" }
            $script:ReservedLine = { param($result, $count, $units = 1) "$result\s+$count enabled user\(s\) of the $units reserved business unit\(s\) in this environment have Read on sprk_ipright" }
            function script:Invoke-Verify {
                $r = Invoke-Script $script:AskedTarget @{ Verify = $true }
                $r.Error | Should -BeNullOrEmpty
                $r.Output | Should -Not -Match '00000000-0000-4000-8000-0000000000(2|1)\d|prvRead' -Because 'the output holds counts, never the id of a person or a team'
                $global:IpFieldSecurityTestWorld.Writes.Count | Should -Be 0
                $r
            }
            function script:Assert-Fails($Result, [string]$Pattern, [int]$Gaps = 1) {
                $Result.Output | Should -Match $Pattern
                $Result.Output | Should -Match "FAIL \($Gaps\):"
                $Result.Output | Should -Not -Match 'PASS: '
                $Result.ExitCode | Should -Be 1
            }
        }
        It 'passes when everyone with Read on the right reads both columns and nobody of a reserved unit has it (must not fire)' {
            $w = Reset-World $T 'Locked'
            $r = Invoke-Verify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'PASS: .* only the BFF \(and System Administrator\) can write them'
            # Four: the BFF, two people and the System Administrator. Not the user without Read, and not the Ontology writer.
            foreach ($p in $script:Asked) { $r.Output | Should -Match (& $script:ReadersLine $p 'OK' 4 'yes') }
            $r.Output | Should -Match (& $script:ReservedLine 'OK' 0)
            foreach ($p in $script:Asked) { $r.Output | Should -Match ('OK\s+' + [regex]::Escape($p) + ' read by 1 of 1 writer application users: yes') }
            foreach ($id in $w.Stranger, $w.Ontology, $w.Admin) { $w.Asked.Contains($id) | Should -BeFalse }
            # One account is left out, and the output says so and why, without a name.
            $r.Output | Should -Match "INFO\s+1 account was left out of both questions: the Ontology writer, named by -OntologyWriterApplicationId\. It does not use sprk_ipright\.$A or sprk_ipright\.$($B): $(if ($Counted) { 'its own connection reads no right and writes neither' } else { 'its code neither reads nor writes them' })"
        }
        It 'the Ontology writer''s id must name one enabled application user: <Case> (must fire)' -ForEach @(
            @{ Case = 'none'; Change = { param($w) $w.OntologyAccounts = @() }; Pattern = 'no application user for -OntologyWriterApplicationId' }
            @{ Case = 'two'; Change = { param($w) $w.OntologyAccounts += @{ systemuserid = $w.Stranger; fullname = 'Mallory'; isdisabled = $false } }; Pattern = '2 application users for -OntologyWriterApplicationId in this environment; exactly one is required' }
            @{ Case = 'two, one of them disabled'; Change = { param($w) $w.OntologyAccounts += @{ systemuserid = $w.Stranger; fullname = 'Mallory'; isdisabled = $true } }; Pattern = '2 application users for -OntologyWriterApplicationId' }
            @{ Case = 'a disabled one'; Change = { param($w) $w.OntologyAccounts[0].isdisabled = $true }; Pattern = 'the application user for -OntologyWriterApplicationId is disabled' }
            @{ Case = 'one that does not say whether it is enabled'; Change = { param($w) $w.OntologyAccounts[0].Remove('isdisabled') }; Pattern = 'whether the application user for -OntologyWriterApplicationId is enabled could not be read' }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w
            $r = Invoke-Verify
            # Nobody is left out then: the account in the reserved unit counts.
            Assert-Fails $r "FAIL\s+\(p3\) $Pattern" 2
            $r.Output | Should -Match (& $script:ReservedLine 'FAIL' 1)
            $r.Output | Should -Not -Match 'left out of both questions'
        }
        It 'the Ontology writer''s id is none of the BFF''s: refused before anything is read (must fire)' {
            [void](Reset-World $T 'Locked')
            $r = Invoke-Script $T @{ Verify = $true; OntologyWriterApplicationId = $script:BffAppId }
            $r.Error | Should -Match 'also one of the -BffApplicationIds'
            $r.Output | Should -Not -Match 'PASS: |every user'
        }
        It 'fails when the Ontology writer is not once among the enabled users that were read: <Case> (must fire)' -ForEach @(
            @{ Case = 'missing'; Change = { param($w) $w.People.RemoveAt(1) }; Times = 0 }
            @{ Case = 'twice'; Change = { param($w) $w.People.Add($w.People[1]) }; Times = 2 }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w
            $r = Invoke-Verify
            Assert-Fails $r "FAIL\s+the Ontology writer is $Times time\(s\) among the enabled users that were read, not once"
            $r.Output | Should -Not -Match 'by any role: yes'
        }
        It 'the Ontology writer''s own profile with a write on a column fails: <Case> (must fire)' -ForEach @(
            @{ Case = 'Update on the first column'; Column = 'A'; Create = 0; Update = 4 }
            @{ Case = 'Create on the first column'; Column = 'A'; Create = 4; Update = 0 }
            @{ Case = 'Update on the second column'; Column = 'B'; Create = 0; Update = 4 }
            @{ Case = 'Create on the second column'; Column = 'B'; Create = 4; Update = 0 }
        ) {
            $w = Reset-World $T 'Locked'; $name = if ($Column -eq 'A') { $A } else { $B }; $w.Perms["$($script:OntologyProfileId)|sprk_ipright.$name"] = @{ canread = 4; cancreate = $Create; canupdate = $Update }
            Assert-Fails (Invoke-Verify) "FAIL\s+profile 'Spaarke Ontology Writer IP Right Writers' can also write sprk_ipright\.$name"
        }
        It 'the Ontology writer''s own profile with Read alone on a column is no write (must not fire)' {
            $w = Reset-World $T 'Locked'; $w.Perms["$($script:OntologyProfileId)|sprk_ipright.$A"] = @{ canread = 4; cancreate = 0; canupdate = 0 }
            (Invoke-Verify).ExitCode | Should -Be 0
        }
        It 'Read on the right counts at every depth: <_> (must fire)' -ForEach 'Basic', 'Local', 'Deep', 'Global' {
            $w = Reset-World $T 'Locked'; $w.Held = @(@{ PrivilegeName = 'prvReadsprk_IPRight'; Depth = $_ })
            $r = Invoke-Verify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match (& $script:ReadersLine "sprk_ipright.$A" 'OK' 4 'yes')
            $w.People[5].Read = $true; $w.People[5].Unit = 'unit-reserved'; $w.Masked = @{ $w.Stranger = "sprk_ipright.$A" }
            $r = Invoke-Verify
            Assert-Fails $r (& $script:ReadersLine "sprk_ipright.$A" 'FAIL' 5 'no') 2
            $r.Output | Should -Match (& $script:ReservedLine 'FAIL' 1)
        }
        It 'the platform''s answer per user decides, not a team: <Case>' -ForEach @(
            @{ Case = 'a user of a unit whose team holds the reader profile, and the platform says no (must fire)'; Unit = 'unit-one'; Reads = $false }
            @{ Case = 'a user of a unit without such a team, and the platform says yes (must not fire)'; Unit = 'unit-two'; Reads = $true }
        ) {
            $w = Reset-World $T 'Locked'; $w.People[5].Read = $true; $w.People[5].Unit = $Unit
            $w.FailRead = "^systemusers\($($w.Stranger)\)/team"   # their teams are not read
            if (-not $Reads) { $w.Masked = @{ $w.Stranger = "sprk_ipright.$A" } }
            $r = Invoke-Verify
            foreach ($id in $w.Bff, $w.User, $w.IpAdmin, $w.Stranger) { $w.Asked.Contains($id) | Should -BeTrue }
            if ($Reads) { $r.ExitCode | Should -Be 0; $r.Output | Should -Match (& $script:ReadersLine "sprk_ipright.$A" 'OK' 5 'yes') }
            else { Assert-Fails $r (& $script:ReadersLine "sprk_ipright.$A" 'FAIL' 5 'no') }
        }
        It 'fails for a user with Read by another role who cannot read one of the columns: <_> (must fire)' -ForEach 'the first', 'the second' {
            $pair = "sprk_ipright.$(if ($_ -eq 'the first') { $A } else { $B })"; $w = Reset-World $T 'Locked'; $w.People[5].Read = $true
            (Invoke-Verify).ExitCode | Should -Be 0
            $w.Masked = @{ $w.Stranger = $pair }
            $r = Invoke-Verify
            Assert-Fails $r (& $script:ReadersLine $pair 'FAIL' 5 'no')
            $r.Output | Should -Match "$([regex]::Escape($pair)) read by 4 of 5"
            $r.Output | Should -Match (& $script:ReadersLine @($script:Asked | Where-Object { $_ -ne @($w.Masked.Values)[0] })[0] 'OK' 5 'yes')
        }
        It 'the same user without Read on the right, or disabled, does not count (must not fire): <Case>' -ForEach @(
            @{ Case = 'without Read'; Change = { param($w) $w.People[5].Read = $false } }
            @{ Case = 'disabled'; Change = { param($w) $w.People[5].Read = $true; $w.People[5].Disabled = $true } }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w; $w.Masked = @{ $w.Stranger = "sprk_ipright.$A" }
            (Invoke-Verify).ExitCode | Should -Be 0
        }
        It 'fails for a user of a reserved unit with Read on the right, who can read the columns: <Case> (must fire)' -ForEach @(
            @{ Case = 'another identity beside the Ontology writer'; Change = { param($w) $w.People[5].Unit = 'unit-reserved' }; Units = 1 }
            @{ Case = 'a user of the External Collaborators unit'; Change = { param($w) $w.ExternalUnit = $true; $w.People[5].Unit = 'unit-external' }; Units = 2 }
            @{ Case = 'the unit''s id in capitals'; Change = { param($w) $w.People[5].Unit = 'UNIT-RESERVED' }; Units = 1 }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w
            $r = Invoke-Verify
            $r.ExitCode | Should -Be 0 -Because 'a user of the unit without Read on the right does not count'
            $r.Output | Should -Match (& $script:ReservedLine 'OK' 0 $Units)
            $w.People[5].Read = $true
            Assert-Fails (Invoke-Verify) (& $script:ReservedLine 'FAIL' 1 $Units)
        }
        It 'a System Administrator of a reserved unit counts for the second question, too (must fire)' {
            $w = Reset-World $T 'Locked'; $w.People[3].Unit = 'unit-reserved'
            Assert-Fails (Invoke-Verify) (& $script:ReservedLine 'FAIL' 1)
        }
        It 'an Entra group team of a reserved unit with a role that gives Read is a FAIL, listed members or not: <Case> (must fire)' -ForEach @(
            foreach ($type in 2, 3) { @{ Case = "teamtype $type"; Type = $type; Roles = @('reader') } }
            @{ Case = 'the copy of a business unit'; Type = 2; Roles = @('copy:reader') }
            @{ Case = 'System Administrator'; Type = 2; Roles = @('sysadmin') }
            @{ Case = 'the second page of its roles'; Type = 2; Roles = @('plain', 'reader'); Change = { param($w) $w.Paged = '^teams\(group-1\)/teamroles_association' } }
            @{ Case = 'the unit''s id in capitals'; Type = 2; Roles = @('reader'); Unit = 'UNIT-RESERVED' }
            @{ Case = 'the External Collaborators unit'; Type = 2; Roles = @('reader'); Unit = 'unit-external'; Change = { param($w) $w.ExternalUnit = $true }; Units = 2 }
            @{ Case = 'a team whose unit was not answered'; Type = 2; Roles = @('reader'); Unit = '' }
        ) {
            $w = Reset-World $T 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = $Type; Roles = $Roles; Unit = $(if ($null -ne $Unit) { $Unit } else { 'unit-reserved' }) })
            if ($Change) { & $Change $w }
            $r = Invoke-Verify
            Assert-Fails $r "FAIL\s+1 Entra group team\(s\) of the $(if ($Units) { $Units } else { 1 }) reserved business unit\(s\) hold a role that gives Read on sprk_ipright; none may"
            $r.Output | Should -Not -Match 'group-1|OK\s+0 Entra group team\(s\) of|other Entra group team'
        }
        It 'an Entra group team of a reserved unit whose roles cannot be read is a FAIL: <Case> (must fire)' -ForEach @(
            @{ Case = 'a call that fails'; Change = { param($w) $w.FailRead = '^teams\(group-1\)/teamroles_association' } }
            @{ Case = 'an answer without a list'; Change = { param($w) $w.NoList = '^teams\(group-1\)/teamroles_association' } }
            @{ Case = 'a role without its root role'; Shared = 2; Change = { param($w) $w.GroupTeams[0].Roles = @('rootless') } }
        ) {
            $w = Reset-World $T 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('plain'); Unit = 'unit-reserved' })
            (Invoke-Verify).ExitCode | Should -Be 0 -Because 'it passes before the change'
            & $Change $w
            $r = Invoke-Verify
            # The question about the filing types fails on the same unread answer; on a role without its root role, its look for the holders, too.
            Assert-Fails $r 'FAIL\s+1 Entra group team\(s\) of the 1 reserved business unit\(s\) have roles that could not be read, so it is not proved that no Entra group team of a reserved business unit gives Read on sprk_ipright' (1 + [int]$More * $(if ($Shared) { $Shared } else { 1 }))
            $r.Output | Should -Not -Match 'OK\s+0 Entra group team\(s\) of'
        }
        It 'a team of a reserved unit is no FAIL: <Case> (must not fire)' -ForEach @(
            @{ Case = 'a group team with a role that does not give Read on a right'; Type = 2; Roles = @('plain') }
            @{ Case = 'a group team without a role'; Type = 3; Roles = @() }
            @{ Case = 'an owner team, which is no group team'; Type = 0; Roles = @('reader') }
        ) {
            $w = Reset-World $T 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = $Type; Roles = $Roles; Unit = 'unit-reserved' })
            $r = Invoke-Verify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'OK\s+0 Entra group team\(s\) of the 1 reserved business unit\(s\) hold a role that gives Read on sprk_ipright'
            $r.Output | Should -Not -Match 'other Entra group team'
        }
        It 'the other Entra group teams with a role that gives Read are counted in one INFO line, and the exit code stays 0 (must not fire)' {
            $w = Reset-World $T 'Locked'
            $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('reader') }); $w.GroupTeams.Add(@{ Id = 'group-2'; Type = 3; Roles = @('copy:reader') }); $w.GroupTeams.Add(@{ Id = 'group-3'; Type = 2; Roles = @('plain') })
            $line = 'INFO\s+2 other Entra group team\(s\) hold a role that gives Read on sprk_ipright'
            $r = Invoke-Verify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match "$line\. Members of a group team who never signed in to this environment were not asked"
            $r.Output | Should -Match 'OK\s+0 Entra group team\(s\) of the 1 reserved business unit\(s\) hold a role that gives Read on sprk_ipright'
            @([regex]::Matches($r.Output, 'other Entra group team')).Count | Should -Be 1
            $w.Paged = '^teams\?\$select=teamid,_businessunitid_value&'; $w.GroupTeams.RemoveAt(2)
            (Invoke-Verify).Output | Should -Match $line -Because 'the second page of the teams is read'
        }
        It 'another group team whose roles cannot be read is named in the INFO line, not a FAIL of this question' {
            $w = Reset-World $T 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('reader') }); $w.FailRead = '^teams\(group-1\)/teamroles_association'
            $r = Invoke-Verify
            $r.ExitCode | Should -Be ([int]$More)
            $r.Output | Should -Match 'INFO\s+0 other Entra group team\(s\) hold a role that gives Read on sprk_ipright; the roles of 1 more could not be read\. Members of a group team'
            $r.Output | Should -Match 'OK\s+0 Entra group team\(s\) of the 1 reserved'
        }
        It 'the group teams, or the roles that give Read, that cannot be read are a FAIL: <Case> (must fire)' -ForEach @(
            # Shared: the question about the filing types reads the same answer.
            @{ Case = 'the teams'; Shared = $true; Change = { param($w) $w.FailRead = '^teams\?\$select=teamid,_businessunitid_value&' } }
            @{ Case = 'the teams without a list'; Shared = $true; Change = { param($w) $w.NoList = '^teams\?\$select=teamid,_businessunitid_value&' } }
            @{ Case = 'the roles'; Shared = $true; Change = { param($w) $w.FailRead = '^roles\?\$select=roleid,_parentrootroleid_value$' } }
            @{ Case = 'the roles that give Read'; Change = { param($w) $w.FailRead = "^roleprivilegescollection\?.*$($w.Privileges[1].PrivilegeId)" } }
            @{ Case = 'the privilege''s id'; Change = { param($w) $w.Privileges[1].PrivilegeId = $null } }
            @{ Case = 'a root role that gives Read'; Change = { param($w) $w.FailRead = '^roles\(reader\)\?' } }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w
            $r = Invoke-Verify
            Assert-Fails $r 'FAIL\s+the Entra group teams, or the roles that give Read on sprk_ipright, could not be read, so it is not proved that no Entra group team' (1 + $(if ($Shared) { [int]$More } else { 0 }))
            $r.Output | Should -Not -Match 'OK\s+0 Entra group team\(s\) of'
        }
        It 'the answer about the group teams is taken only with its control: <Case> (must fire)' -ForEach @(
            @{ Case = 'System Administrator is not named for Read'; Change = { param($w) $w.RoleAnswer.Right = @('reader') } }
            @{ Case = 'the account that runs this does not hold System Administrator'; Shared = $true; Change = { param($w) $w.Operator.Roles = @('namedadmin') } }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w
            Assert-Fails (Invoke-Verify) 'FAIL\s+the roles are judged only when the platform names the System Administrator role for Read on sprk_ipright and the account that runs this holds that role, own or through a team, so it is not proved that no Entra group team' (1 + $(if ($Shared) { [int]$More + [int]$Counted } else { 0 }))
        }
        It 'the Ontology writer is left out by its id: inside the reserved unit and outside it, whether or not it reads the columns' {
            foreach ($unit in 'unit-reserved', 'unit-one') {
                $w = Reset-World $T 'Locked'; $w.People[1].Unit = $unit; $w.Masked = @{ $w.Ontology = "sprk_ipright.$A" }
                $r = Invoke-Verify
                $r.ExitCode | Should -Be 0
                $r.Output | Should -Match (& $script:ReservedLine 'OK' 0)
                $r.Output | Should -Match (& $script:ReadersLine "sprk_ipright.$A" 'OK' 4 'yes')
            }
        }
        It 'another identity in the Ontology writer''s unit is not left out, also while the Ontology writer itself is outside it (must fire)' {
            $w = Reset-World $T 'Locked'; $w.People[1].Unit = 'unit-one'; $w.People[5].Unit = 'unit-reserved'; $w.People[5].Read = $true
            Assert-Fails (Invoke-Verify) (& $script:ReservedLine 'FAIL' 1)
        }
        It 'an answer that cannot be read is a FAIL, never a pass: <Case> (must fire)' -ForEach @(
            @{ Case = 'the table''s privileges'; Change = { param($w) $w.FailRead = "^EntityDefinitions\(LogicalName='sprk_ipright'\)\?.*Privileges" }; Pattern = 'could not be read, so neither question' }
            @{ Case = 'privileges without a list'; Change = { param($w) $w.NoList = "^EntityDefinitions\(LogicalName='sprk_ipright'\)\?.*Privileges" }; Pattern = 'could not be read, so neither question' }
            @{ Case = 'no Read privilege among them'; Change = { param($w) $w.Privileges = @($w.Privileges[0]) }; Pattern = 'could not be read, so neither question' }
            @{ Case = 'the users'; Change = { param($w) $w.FailRead = '^systemusers\?.*isdisabled eq false' }; Pattern = 'could not be read, so neither question'; Everyone = $true }
            @{ Case = 'users without a list'; Change = { param($w) $w.NoList = '^systemusers\?.*isdisabled eq false' }; Pattern = 'could not be read, so neither question'; Everyone = $true }
            @{ Case = 'no user at all'; Change = { param($w) $w.People.Clear() }; Pattern = 'could not be read, so neither question'; Everyone = $true }
            @{ Case = 'the second page of the users'; Change = { param($w) $w.Paged = '^systemusers\?.*isdisabled eq false'; $w.FailRead = '^systemusers\?.*isdisabled eq false.*&page=2$' }; Pattern = 'could not be read, so neither question'; Everyone = $true }
            @{ Case = 'a user without a business unit'; Change = { param($w) $w.People[5].Unit = $null }; Pattern = 'could not be read, so neither question'; Everyone = $true }
            @{ Case = 'one user''s privileges'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Stranger)\)/Microsoft" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read, so neither question'; Everyone = $true }
            @{ Case = 'one user''s privileges without a list'; Change = { param($w) $w.NoList = "^systemusers\($($w.Stranger)\)/Microsoft" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read'; Everyone = $true }
            @{ Case = 'a privilege without its name'; Change = { param($w) $w.Held = @(@{ Depth = 'Basic' }) }; Pattern = '4 of 6 enabled user\(s\) gave no answer that could be read'; Gaps = 2 }
            @{ Case = 'nobody has Read, not even the BFF'; Change = { param($w) $w.People | ForEach-Object { $_.Read = $false } }; Pattern = 'no enabled user has Read on sprk_ipright by any role, so neither question' }
        ) {
            $w = Reset-World $T 'Locked'; & $Change $w
            $r = Invoke-Verify
            Assert-Fails $r "FAIL\s+[^\r\n]*$Pattern" ($(if ($Gaps) { $Gaps } else { 1 }) + $(if ($Everyone) { [int]$More } else { 0 }))
            $r.Output | Should -Not -Match 'OK\s+[^\r\n]*(by any role: yes|reserved business unit\(s\) in this environment have Read)' -Because 'neither question passes while an answer is missing'
        }
        It 'one user''s column rights that cannot be read are a FAIL: <_> (must fire)' -ForEach 'FailRead', 'NoList' {
            $w = Reset-World $T 'Locked'; $w.People[5].Read = $true; $w[$_] = "^systemusers\($($w.Stranger)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipal"
            Assert-Fails (Invoke-Verify) 'FAIL\s+1 of 6 enabled user\(s\) gave no answer that could be read' 3
        }
        It 'reads every page of the users: <Case> on the second page (must fire)' -ForEach @(
            @{ Case = 'a user who cannot read a column'; Change = { param($w) $w.Masked = @{ $w.Stranger = "sprk_ipright.$A" } }; Pattern = ' read by 4 of 5 enabled user' }
            @{ Case = 'a user of a reserved unit'; Change = { param($w) $w.People[5].Unit = 'unit-reserved' }; Pattern = '1 enabled user\(s\) of the 1 reserved' }
        ) {
            $w = Reset-World $T 'Locked'; $w.People[5].Read = $true; $w.Paged = '^systemusers\?.*isdisabled eq false'
            (Invoke-Verify).Output | Should -Match (& $script:ReadersLine "sprk_ipright.$A" 'OK' 5 'yes')
            & $Change $w
            Assert-Fails (Invoke-Verify) "FAIL\s+[^\r\n]*$Pattern"
        }
        It 'counts every one of 600 users, and finds the one among them' {
            $w = Reset-World $T 'Locked'
            foreach ($n in 1000..1599) { $w.People.Add(@{ Id = '00000000-0000-4000-8000-{0:d12}' -f $n; Unit = 'unit-one'; Read = $true }) }
            (Invoke-Verify).Output | Should -Match (& $script:ReadersLine "sprk_ipright.$A" 'OK' 604 'yes')
            $w.Masked = @{ $w.People[300].Id = "sprk_ipright.$A" }
            Assert-Fails (Invoke-Verify) "FAIL\s+sprk_ipright\.$A read by 603 of 604 enabled user"
        }
    }

    Context 'IpRightStatus: -Verify asks about every enabled user, the Ontology writer included' {
        BeforeAll {
            $script:StatusColumns = 'sprk_closedreasonid', 'sprk_lifecycle', 'sprk_stageid'
            $script:EveryLine = { param($column, $result, $read, $of, $answer) "$result\s+sprk_ipright\.$column read by $read of $of enabled user\(s\) with Read on sprk_ipright by any role: $answer" }
            $script:UnitLine = { param($result, $count) "$result\s+$count enabled user\(s\) of the 1 reserved business unit\(s\) in this environment have Read on sprk_ipright; none may, except the Ontology writer" }
            function script:Invoke-StatusVerify([hashtable]$Extra = @{}) {
                $r = Invoke-Script 'IpRightStatus' (@{ Verify = $true } + $Extra)
                $r.Error | Should -BeNullOrEmpty
                $r.Output | Should -Not -Match '00000000-0000-4000-8000-0000000000(2|1)\d|prvRead' -Because 'the output holds counts, never the id of a person or a team'
                $global:IpFieldSecurityTestWorld.Writes.Count | Should -Be 0
                $r
            }
            function script:Assert-StatusFails($Result, [string]$Pattern, [int]$Gaps = 1) {
                $Result.Output | Should -Match $Pattern
                $Result.Output | Should -Match "FAIL \($Gaps\):"
                $Result.Output | Should -Not -Match 'PASS: |NOT COMPLETE'
                $Result.ExitCode | Should -Be 1
            }
        }
        It 'passes when everyone with Read on the right reads the columns and nobody of a reserved unit has it (must not fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'
            $r = Invoke-StatusVerify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'PASS: .* only the BFF and the Ontology writer \(and System Administrator\) can write them'
            # Five: the BFF, the Ontology writer, two people and the System Administrator. Not the user without Read.
            foreach ($c in $script:StatusColumns) { $r.Output | Should -Match (& $script:EveryLine $c 'OK' 5 5 'yes') }
            $r.Output | Should -Match (& $script:UnitLine 'OK' 0) -Because 'the Ontology writer sits in the reserved unit and is left out of this question'
            $w.Asked.Contains($w.Stranger) | Should -BeFalse
            $r.Output | Should -Match 'INFO\s+1 account was left out of the question about the reserved business units, and of no other: the Ontology writer, named by -OntologyWriterApplicationId\. It writes sprk_ipright\.sprk_closedreasonid, sprk_ipright\.sprk_lifecycle, sprk_ipright\.sprk_stageid, so it needs Read on them through its own profile: like every other user with Read on sprk_ipright it counts in the question about the columns'
            $r.Output | Should -Not -Match 'left out of both questions|neither reads nor writes'
        }
        It 'fails for a reader without the profile, who holds no IP role: <_> (must fire)' -ForEach 'sprk_closedreasonid', 'sprk_lifecycle', 'sprk_stageid' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.People[5].Read = $true
            (Invoke-StatusVerify).ExitCode | Should -Be 0
            $w.Masked = @{ $w.Stranger = "sprk_ipright.$_" }
            $r = Invoke-StatusVerify
            Assert-StatusFails $r (& $script:EveryLine $_ 'FAIL' 5 6 'no')
            foreach ($c in $script:StatusColumns | Where-Object { $_ -ne $w.Masked[$w.Stranger].Split('.')[1] }) { $r.Output | Should -Match (& $script:EveryLine $c 'OK' 6 6 'yes') }
            $w.People[5].Read = $false
            (Invoke-StatusVerify).ExitCode | Should -Be 0 -Because 'a user without Read on the right is not asked'
        }
        It 'fails for the Ontology writer without Read from its own profile, in its unit and outside it: <_> (must fire)' -ForEach 'unit-reserved', 'unit-one' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.People[1].Unit = $_; $w.Masked = @{ $w.Ontology = 'sprk_ipright.sprk_stageid' }
            $r = Invoke-StatusVerify
            # Two: this question, and the one of the writer application users.
            Assert-StatusFails $r (& $script:EveryLine 'sprk_stageid' 'FAIL' 4 5 'no') 2
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_stageid read by 1 of 2 writer application users: no'
            $r.Output | Should -Match (& $script:UnitLine 'OK' 0)
        }
        It 'fails for a reader in a reserved unit, who can read the columns: <Case> (must fire)' -ForEach @(
            @{ Case = 'beside the Ontology writer'; WriterUnit = 'unit-reserved' }, @{ Case = 'the Ontology writer is outside it'; WriterUnit = 'unit-one' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.People[1].Unit = $WriterUnit; $w.People[5].Unit = 'unit-reserved'
            (Invoke-StatusVerify).ExitCode | Should -Be 0 -Because 'a user of the unit without Read on the right does not count'
            $w.People[5].Read = $true
            Assert-StatusFails (Invoke-StatusVerify) (& $script:UnitLine 'FAIL' 1)
        }
        It 'an Entra group team of a reserved unit with a role that gives Read is a FAIL (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('reader'); Unit = 'unit-reserved' })
            Assert-StatusFails (Invoke-StatusVerify) 'FAIL\s+1 Entra group team\(s\) of the 1 reserved business unit\(s\) hold a role that gives Read on sprk_ipright; none may'
        }
        It 'an answer that cannot be read is a FAIL, never a pass: <Case> (must fire)' -ForEach @(
            @{ Case = 'the table''s privileges'; Change = { param($w) $w.FailRead = "^EntityDefinitions\(LogicalName='sprk_ipright'\)\?.*Privileges" }; Pattern = 'could not be read, so neither question' }
            @{ Case = 'the users'; Change = { param($w) $w.FailRead = '^systemusers\?.*isdisabled eq false' }; Pattern = 'could not be read, so neither question' }
            @{ Case = 'users without a list'; Change = { param($w) $w.NoList = '^systemusers\?.*isdisabled eq false' }; Pattern = 'could not be read, so neither question' }
            @{ Case = 'one user''s privileges'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Stranger)\)/Microsoft" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'the Ontology writer''s privileges'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Ontology)\)/Microsoft\.Dynamics\.CRM\.RetrieveUserSet" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'one user''s column rights'; Gaps = 4; Change = { param($w) $w.People[5].Read = $true; $w.FailRead = "^systemusers\($($w.Stranger)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipal" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'the Ontology writer is not among the users'; Change = { param($w) $w.People.RemoveAt(1) }; Pattern = 'the Ontology writer is 0 time\(s\) among the enabled users that were read, not once' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w
            $r = Invoke-StatusVerify
            Assert-StatusFails $r "FAIL\s+[^\r\n]*$Pattern" $(if ($Gaps) { $Gaps } else { 1 })
            $r.Output | Should -Not -Match 'OK\s+[^\r\n]*(by any role: yes|reserved business unit\(s\) in this environment have Read)' -Because 'neither question passes while an answer is missing'
        }
    }

    Context 'a FAIL about every enabled user is exit code 1, never the accepted 3: <T>' -ForEach @(
        @{ T = 'IpRightStatus'; Column = 'sprk_stageid' }, @{ T = 'IpRightBaseDates'; Column = 'sprk_filingdate' }, @{ T = 'IpRightTypeAndParent'; Column = 'sprk_parentrightid' }, @{ T = 'IpRightFamily'; Column = 'sprk_familyid' }
    ) {
        It '<Case>, while nobody holds an IP role (must fire)' -ForEach @(
            @{ Case = 'a reader without the profile'; Change = { param($w, $column) $w.Masked = @{ $w.Stranger = "sprk_ipright.$column" } }; Pattern = 'FAIL\s+sprk_ipright\.\w+ read by \d of \d enabled user\(s\) with Read on sprk_ipright by any role: no' }
            @{ Case = 'a reader in a reserved unit'; Change = { param($w) $w.People[5].Unit = 'unit-reserved' }; Pattern = 'FAIL\s+1 enabled user\(s\) of the 1 reserved business unit\(s\)' }
        ) {
            $w = Reset-World $T 'Locked'; $w.IpUsers = @(); $w.IpAdminTeams = @(); $w.People[5].Read = $true
            (Invoke-Script $T @{ Verify = $true }).ExitCode | Should -Be 3 -Because 'without the FAIL only the missing holders are left'
            & $Change $w $Column
            $r = Invoke-Script $T @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
            foreach ($role in 'Spaarke IP User', 'Spaarke IP Administrator') { $r.Output | Should -Match "NOT CHECKED: no holder of $role " }
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.Output | Should -Not -Match 'NOT COMPLETE|PASS: '
        }
    }

    Context 'the platform''s own Support User account is not asked about the columns: <T>' -ForEach @(
        # Others: who has Read on the right beside that account; IpRightStatus counts the Ontology writer among them.
        @{ T = 'IpRightStatus'; Column = 'sprk_stageid'; Others = 5 }, @{ T = 'IpRightBaseDates'; Column = 'sprk_filingdate'; Others = 4 }, @{ T = 'IpRightTypeAndParent'; Column = 'sprk_parentrightid'; Others = 4 }, @{ T = 'IpRightFamily'; Column = 'sprk_familyid'; Others = 4 }
    ) {
        BeforeAll {
            $script:SupportTarget = $T; $script:SupportColumn = "sprk_ipright.$Column"
            $script:SupportId = '00000000-0000-4000-8000-000000000028'
            $script:LeftOutLine = 'INFO\s+1 account was left out of the question about the columns, and of no other: the platform''s own Support User account \(access mode 3, no application id, no Entra object id\) is not asked about the columns'
            $script:ColumnLine = { param($result, $read, $of, $answer) "$result\s+$([regex]::Escape($script:SupportColumn)) read by $read of $of enabled user\(s\) with Read on sprk_ipright by any role: $answer" }
            $script:ReservedCount = { param($result, $count) "$result\s+$count enabled user\(s\) of the 1 reserved business unit\(s\) in this environment have Read on sprk_ipright" }
            function script:Invoke-SupportVerify {
                $r = Invoke-Script $script:SupportTarget @{ Verify = $true }
                $r.Error | Should -BeNullOrEmpty
                $r.Output | Should -Not -Match '00000000-0000-4000-8000-0000000000(2|1)\d|eeeeeeee-|prvRead' -Because 'the output holds counts, never the id of a person or a team'
                $global:IpFieldSecurityTestWorld.Writes.Count | Should -Be 0
                $r
            }
            # An account with all three facts and with Read, which cannot read the column; -Change makes it another one.
            function script:Add-SupportAccount($World, [hashtable]$Change = @{}) {
                $account = @{ Id = $script:SupportId; Unit = 'unit-root'; Read = $true; Mode = 3; EntraId = $null }
                foreach ($key in $Change.Keys) { $account[$key] = $Change[$key] }
                $World.People.Add($account)
                $World.Masked[$script:SupportId] = $script:SupportColumn
            }
        }
        It '-Verify is as without the account, which cannot read a column, but for one INFO line (must not fire)' {
            $w = Reset-World $T 'Locked'
            $without = Invoke-SupportVerify
            $without.ExitCode | Should -Be 0
            $without.Output | Should -Not -Match 'Support User'
            Add-SupportAccount $w
            $r = Invoke-SupportVerify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match (& $script:ColumnLine 'OK' $Others $Others 'yes')
            @([regex]::Matches($r.Output, $script:LeftOutLine)).Count | Should -Be 1
            @($r.Output -split '\r?\n' | Where-Object { $_ -notmatch $script:LeftOutLine }) -join "`n" | Should -BeExactly (@($without.Output -split '\r?\n') -join "`n")
            $w.Asked.Contains($script:SupportId) | Should -BeFalse -Because 'its column rights are not read'
        }
        It 'two such accounts are counted in one line' {
            $w = Reset-World $T 'Locked'; Add-SupportAccount $w; Add-SupportAccount $w @{ Id = '00000000-0000-4000-8000-000000000029' }
            $r = Invoke-SupportVerify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+2 accounts were left out of the question about the columns, and of no other: '
            @([regex]::Matches($r.Output, 'left out of the question about the columns')).Count | Should -Be 1
        }
        It 'an account that is not known to be that one is asked: <Case> (must fire)' -ForEach @(
            @{ Case = 'it has an application id'; Change = @{ App = 'x' } }
            @{ Case = 'it has an Entra object id'; Change = @{ EntraId = 'eeeeeeee-0000-4000-8000-000000000002' } }
            @{ Case = 'its application id was not read'; Change = @{ NoApplicationAnswer = $true } }
            @{ Case = 'its Entra object id was not read'; Change = @{ NoEntraAnswer = $true } }
            @{ Case = 'its access mode was not read'; Change = @{ NoModeAnswer = $true } }
            @{ Case = 'access mode 0'; Change = @{ Mode = 0 } }, @{ Case = 'access mode 1'; Change = @{ Mode = 1 } }, @{ Case = 'access mode 2'; Change = @{ Mode = 2 } }
            @{ Case = 'access mode 4'; Change = @{ Mode = 4 } }, @{ Case = 'access mode 5'; Change = @{ Mode = 5 } }
        ) {
            $w = Reset-World $T 'Locked'; Add-SupportAccount $w $Change
            $r = Invoke-SupportVerify
            $r.Output | Should -Match (& $script:ColumnLine 'FAIL' $Others ($Others + 1) 'no')
            $r.Output | Should -Not -Match 'Support User'
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.ExitCode | Should -Be 1
        }
        It 'the account in a reserved business unit still counts there (must fire)' {
            $w = Reset-World $T 'Locked'; Add-SupportAccount $w @{ Unit = 'unit-reserved' }
            $r = Invoke-SupportVerify
            $r.Output | Should -Match (& $script:ReservedCount 'FAIL' 1)
            $r.Output | Should -Match (& $script:ColumnLine 'OK' $Others $Others 'yes')
            $r.Output | Should -Match $script:LeftOutLine
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.ExitCode | Should -Be 1
        }
        It 'a person without the column beside the account still fails, counted without the account (must fire)' {
            $w = Reset-World $T 'Locked'; Add-SupportAccount $w; $w.People[5].Read = $true; $w.Masked[$w.Stranger] = $script:SupportColumn
            $r = Invoke-SupportVerify
            $r.Output | Should -Match (& $script:ColumnLine 'FAIL' $Others ($Others + 1) 'no')
            $r.Output | Should -Match $script:LeftOutLine
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.ExitCode | Should -Be 1
        }
        It 'the account without Read on the right changes nothing and has no line (must not fire)' {
            $w = Reset-World $T 'Locked'
            $without = Invoke-SupportVerify
            Add-SupportAccount $w @{ Read = $false; Unit = 'unit-reserved' }
            $r = Invoke-SupportVerify
            $r.ExitCode | Should -Be 0
            $r.Output | Should -BeExactly $without.Output
        }
        It 'fails when only such an account has Read on the right (must fire)' {
            $w = Reset-World $T 'Locked'; $w.People | ForEach-Object { $_.Read = $false }; Add-SupportAccount $w
            $r = Invoke-SupportVerify
            $r.Output | Should -Match 'FAIL\s+no enabled user has Read on sprk_ipright by any role, so neither question about every user is proved'
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.ExitCode | Should -Be 1
        }
        It 'the account''s privileges that cannot be read are a FAIL, as anybody''s (must fire)' {
            $w = Reset-World $T 'Locked'; Add-SupportAccount $w; $w.FailRead = "^systemusers\($($script:SupportId)\)/Microsoft\.Dynamics\.CRM\.RetrieveUserSetOfPrivilegesByNames\(PrivilegeNames=@p1\)\?@p1=\[`"prvReadsprk_IPRight"
            $r = Invoke-SupportVerify
            $r.Output | Should -Match 'FAIL\s+1 of 7 enabled user\(s\) gave no answer that could be read, so neither question'
            $r.ExitCode | Should -Be 1
        }
    }

    Context 'the base dates and the filing type: who is asked, and when' {
        It 'needs the Ontology writer''s id with -Verify, and not with -Apply: the base dates' {
            [void](Reset-World 'IpRightBaseDates' 'Locked')
            $r = Invoke-Script 'IpRightBaseDates' @{ Verify = $true } -NoOntologyWriter
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required for -Verify'
            $r.Output | Should -Match 'FAIL\s+1 enabled user\(s\) of the 1 reserved business unit\(s\) in this environment have Read on sprk_ipright'
            $w = Reset-World 'IpRightBaseDates' 'Before'; $w.AllowWrites = $true
            (Invoke-Script 'IpRightBaseDates' @{ Apply = $true; BffWritesBaseDatesAsApp = $true } -NoOntologyWriter).ExitCode | Should -Be 0
        }
        It 'needs the Ontology writer''s id with -Apply and with -Verify: the filing type and the parent (must fire)' {
            [void](Reset-World 'IpRightTypeAndParent' 'Locked')
            $r = Invoke-Script 'IpRightTypeAndParent' @{ Verify = $true } -NoOntologyWriter
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required for -Apply and -Verify'
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.AllowWrites = $true
            Assert-Refused (Invoke-Script 'IpRightTypeAndParent' @{ Apply = $true; BffWritesTypeAndParentAsApp = $true } -NoOntologyWriter) 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required for -Apply and -Verify'
            (Invoke-Script 'IpRightTypeAndParent' @{} -NoOntologyWriter).ExitCode | Should -Be 0
        }
        It '-Apply of the filing type and the parent refuses unless the id names one enabled application user: <Case> (must fire)' -ForEach @(
            @{ Case = 'none'; Change = { param($w) $w.OntologyAccounts = @() }; Pattern = 'no application user for' }
            @{ Case = 'two'; Change = { param($w) $w.OntologyAccounts += @{ systemuserid = $w.Stranger; fullname = 'Mallory'; isdisabled = $false } }; Pattern = '2 application users for' }
            @{ Case = 'a disabled one'; Change = { param($w) $w.OntologyAccounts[0].isdisabled = $true }; Pattern = 'the application user for' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; & $Change $w
            Assert-Refused (Invoke-Apply 'IpRightTypeAndParent') "FAIL\s+\(p3\) $Pattern -OntologyWriterApplicationId"
        }
        It 'no other target and no other mode asks about every user' {
            foreach ($case in @(
                    foreach ($t in 'IpRenewalRow', 'IpRenewalInstruction', 'IpRightLastChangedBy') { @{ T = $t; State = 'Locked'; Extra = @{ Verify = $true } } }
                    foreach ($t in 'IpRightBaseDates', 'IpRightStatus') { @{ T = $t; State = 'Before'; Extra = @{} } })) {
                $w = Reset-World $case.T $case.State; $w.FailRead = '^systemusers\?.*isdisabled eq false|SetOfPrivilegesByNames'
                $r = Invoke-Script $case.T $case.Extra
                $r.ExitCode | Should -Be 0
                $r.Output | Should -Not -Match 'every user|by any role|every BFF|\(p12\)|\(p13\)|filing dates? '
            }
        }
    }

    Context 'the filing type and the parent: before the first write' {
        BeforeAll { $script:TypePairs = 'sprk_ipright.sprk_filingtypeid', 'sprk_ipright.sprk_parentrightid' }
        It '(p12) -Apply proves per column that the BFF''s application reads it, before anything is written (must not fire): <_>' -ForEach 'Direct', 'Team' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.BffAdmin = $_
            $r = Invoke-Apply 'IpRightTypeAndParent'
            $r.ExitCode | Should -Be 0
            foreach ($p in $script:TypePairs) { $r.Output | Should -Match "OK\s+\(p12\) $([regex]::Escape($p)): each of the 1 BFF application user\(s\) reads it once it is secured" }
        }
        It '(p12) -Apply writes nothing without that proof: <Case> (must fire)' -ForEach @(
            @{ Case = 'no System Administrator, and the BFF is not stopped'; Stopped = $false; Change = { }; Why = 'the BFF is not stated to be stopped' }
            @{ Case = 'the BFF is stopped, and its user is no member of the writer profile'; Stopped = $true; Change = { param($w) $w.WriterUsers.Clear() }; Why = "one is neither a System Administrator nor a member of 'Spaarke BFF-Managed Field Writers'" }
            @{ Case = 'the BFF is stopped, and the writer profile is not there'; Stopped = $true; Change = { param($w) $w.ProfileCount.Writer = 0 }; Why = 'one is neither a System Administrator nor a member' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true; & $Change $w
            $r = Invoke-Script 'IpRightTypeAndParent' @{ Apply = $true; BffWritesTypeAndParentAsApp = $true; BffStoppedDuringApply = $Stopped }
            foreach ($p in $script:TypePairs) { Assert-Refused $r "FAIL\s+\(p12\) $([regex]::Escape($p)): it is not proved that the BFF's application reads it once it is secured \(0 of 1 application user\(s\)\): [^\r\n]*$([regex]::Escape($Why))[^\r\n]*\. -Apply writes nothing without that proof" }
            # The dry run says the same and goes on.
            $r = Invoke-Script 'IpRightTypeAndParent'
            $r.Output | Should -Match 'INFO\s+\(p12\) sprk_ipright\.sprk_filingtypeid: it is not proved'
            $r.Output | Should -Not -Match 'FAIL\s+\(p12\)'
        }
        It '(p12) one column without the proof is enough: <Case> (must fire)' -ForEach @(
            @{ Case = 'a row of the writer profile without Read'; Change = { param($w) $w.Perms["$($w.Writer)|sprk_ipright.sprk_parentrightid"] = @{ canread = 0; cancreate = 4; canupdate = 4 } }; Why = 'has a row on it without Read' }
            @{ Case = 'a row that cannot be read'; Change = { param($w) $w.FailRead = "^fieldpermissions\?.*_fieldsecurityprofileid_value eq $($w.Writer) and .*sprk_parentrightid" }; Why = 'has a row on it could not be read' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true; & $Change $w
            $r = Invoke-Script 'IpRightTypeAndParent' @{ Apply = $true; BffWritesTypeAndParentAsApp = $true; BffStoppedDuringApply = $true }
            Assert-Refused $r "FAIL\s+\(p12\) sprk_ipright\.sprk_parentrightid: it is not proved [^\r\n]*$Why"
            $r.Output | Should -Match 'OK\s+\(p12\) sprk_ipright\.sprk_filingtypeid'
            $r.Output | Should -Not -Match 'read refused'
        }
        It 'with the BFF stopped, the platform''s answer that its user reads the column comes before the next column is secured (must fire)' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true
            $stopped = @{ Apply = $true; BffWritesTypeAndParentAsApp = $true; BffStoppedDuringApply = $true }
            (Invoke-Script 'IpRightTypeAndParent' $stopped).ExitCode | Should -Be 0
            $w.Asked.Contains($w.Bff) | Should -BeTrue
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true; $w.Masked = @{ $w.Bff = 'sprk_ipright.sprk_filingtypeid' }
            $r = Invoke-Script 'IpRightTypeAndParent' $stopped
            $r.Error | Should -Match 'sprk_ipright\.sprk_filingtypeid was secured and granted, but the platform says that a BFF application user does not read it'
            foreach ($p in $script:TypePairs) { $w.Secured[$p] | Should -BeFalse }
            @($w.Writes | Where-Object { $_ -like "Put *sprk_parentrightid*" }).Count | Should -Be 0
        }
        It 'the platform''s answer is asked of already secured columns too, and a yes changes nothing (must not fire)' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.BffAdmin = ''; $w.AllowWrites = $true
            $r = Invoke-Script 'IpRightTypeAndParent' @{ Apply = $true; BffWritesTypeAndParentAsApp = $true; BffStoppedDuringApply = $true }
            $r.ExitCode | Should -Be 0
            $w.Asked.Contains($w.Bff) | Should -BeTrue
            $r.Output | Should -Not -Match 'FAIL'
        }
        It 'an already secured column without that proof stops the run before the next column and stays secured: <Case> (must fire)' -ForEach @(
            @{ Case = 'the platform says no'; Change = { param($w) $w.Masked = @{ $w.Bff = 'sprk_ipright.sprk_filingtypeid' } }; Why = 'the platform says that a BFF application user does not read it' }
            @{ Case = 'the question fails'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Bff)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipalAttributePrivileges" }; Why = 'the platform could not be asked whether the BFF application users read it' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true
            $w.Secured['sprk_ipright.sprk_filingtypeid'] = $true; & $Change $w
            $r = Invoke-Script 'IpRightTypeAndParent' @{ Apply = $true; BffWritesTypeAndParentAsApp = $true; BffStoppedDuringApply = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+sprk_ipright\.sprk_filingtypeid is field-secured and granted, but $Why\. This run did not secure it and leaves it secured"
            $r.Output | Should -Match 'STOPPED\.'
            $r.Output | Should -Not -Match ([regex]::Escape($w.Bff))
            $w.Secured['sprk_ipright.sprk_filingtypeid'] | Should -BeTrue
            $w.Secured['sprk_ipright.sprk_parentrightid'] | Should -BeFalse
            @($w.Writes | Where-Object { $_ -like 'Put *' }).Count | Should -Be 0
            @($w.Perms.Keys | Where-Object { $_ -like '*sprk_parentrightid' }).Count | Should -Be 0
        }
        It 'each column is granted to both profiles before the next one is secured' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'
            (Invoke-Apply 'IpRightTypeAndParent').ExitCode | Should -Be 0
            @($w.Writes | ForEach-Object { ($_ -split ' ')[0] }) | Should -Be @('Put', 'Post', 'Post', 'Put', 'Post', 'Post', 'Post')
        }
        It 'a lookup is sent back whole, with its type and the table it names, when it is secured and when it is taken back' {
            foreach ($case in @(@{ State = 'Before'; Extra = @{ Apply = $true; BffWritesTypeAndParentAsApp = $true }; Secured = $true }, @{ State = 'Locked'; Extra = @{ Revert = $true; Apply = $true }; Secured = $false })) {
                $w = Reset-World 'IpRightTypeAndParent' $case.State; $w.AllowWrites = $true
                (Invoke-Script 'IpRightTypeAndParent' $case.Extra).ExitCode | Should -Be 0
                foreach ($p in $script:TypePairs) {
                    $w.Bodies[$p].IsSecured | Should -Be $case.Secured
                    $w.Bodies[$p]['@odata.type'] | Should -Be '#Microsoft.Dynamics.CRM.LookupAttributeMetadata'
                    @($w.Bodies[$p].Targets) | Should -Be @($w.Lookups[$p])
                    $w.Bodies[$p].Format | Should -Be 'None'
                }
            }
        }
    }

    Context 'the family: before the first write' {
        BeforeAll {
            $script:FamilyPairs = 'sprk_ipright.sprk_familyid', 'sprk_ipright.sprk_regardingipfamily'
            $script:OtherAppId = 'aaaaaaaa-0000-4000-8000-000000000003'
            $script:FamilyApply = @{ Apply = $true; BffWritesFamilyAsApp = $true }
            # An application user beside the BFF's and the Ontology writer's, with Read on the right.
            function script:Add-Application($w, [hashtable]$More = @{}) { $w.People.Add(@{ Id = $w.OtherApp; Unit = 'unit-one'; Read = $true; App = $script:OtherAppId } + $More) }
            function script:Assert-NoId($Result) { $Result.Output | Should -Not -Match '00000000-0000-4000-8000-0000000000\d\d|aaaaaaaa-' -Because 'the output holds counts, never an id' }
        }
        It 'needs the Ontology writer''s id with -Apply and with -Verify, and not with the dry run (must fire)' {
            [void](Reset-World 'IpRightFamily' 'Locked')
            $r = Invoke-Script 'IpRightFamily' @{ Verify = $true } -NoOntologyWriter
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required for -Apply and -Verify'
            $w = Reset-World 'IpRightFamily' 'Before'; $w.AllowWrites = $true
            Assert-Refused (Invoke-Script 'IpRightFamily' $script:FamilyApply -NoOntologyWriter) 'FAIL\s+\(p3\) -OntologyWriterApplicationId is required for -Apply and -Verify'
            (Invoke-Script 'IpRightFamily' @{} -NoOntologyWriter).ExitCode | Should -Be 0
        }
        It '(p12) -Apply refuses while the BFF''s application is not proved to read each column (must fire)' {
            $w = Reset-World 'IpRightFamily' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true
            $r = Invoke-Script 'IpRightFamily' $script:FamilyApply
            foreach ($p in $script:FamilyPairs) { Assert-Refused $r "FAIL\s+\(p12\) $([regex]::Escape($p)): it is not proved that the BFF's application reads it" }
            $w = Reset-World 'IpRightFamily' 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true
            (Invoke-Script 'IpRightFamily' ($script:FamilyApply + @{ BffStoppedDuringApply = $true })).ExitCode | Should -Be 0
            $w.Asked.Contains($w.Bff) | Should -BeTrue
        }
        It '(p12) the Ontology writer is not asked, and the output says so without a name' {
            $w = Reset-World 'IpRightFamily' 'Before'; $w.People[1].App = $script:OntologyAppId
            $r = Invoke-Apply 'IpRightFamily'
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+\(p12\) 1 account was not asked: the Ontology writer, named by -OntologyWriterApplicationId\. Its own connection reads no right, and writes neither sprk_ipright\.sprk_familyid nor sprk_ipright\.sprk_regardingipfamily'
            foreach ($p in $script:FamilyPairs) { $r.Output | Should -Match "OK\s+\(p12\) $([regex]::Escape($p)): each of the 0 other application user\(s\)" }
            # Without its id it is an application like any other, and the reserved unit's team does not reach it.
            (Invoke-Script 'IpRightFamily' @{} -NoOntologyWriter).Output | Should -Match 'INFO\s+\(p12\) sprk_ipright\.sprk_familyid: it is not proved that every other application user with Read on sprk_ipright reads it once it is secured \(0 of 1\)'
        }
        It '(p12) another application user that reads the columns: <Case> (must not fire)' -ForEach @(
            @{ Case = 'a System Administrator'; More = @{ Roles = @('sysadmin') }; Of = 1; Empty = 0 }
            @{ Case = 'a System Administrator through a team'; More = @{ TeamRoles = @('sysadmin') }; Of = 1; Empty = 0 }
            @{ Case = 'through a team with the reader profile'; More = @{ InReaderTeam = $true }; Of = 1; Empty = 1 }
            @{ Case = 'with the reader profile itself'; More = @{ OnReader = $true }; Of = 1; Empty = 1 }
            @{ Case = 'without Read on a right'; More = @{ Read = $false }; Of = 0; Empty = 0 }
            @{ Case = 'a disabled one'; More = @{ Disabled = $true }; Of = 0; Empty = 0 }
        ) {
            $w = Reset-World 'IpRightFamily' 'Before'
            $person = @{ Id = $w.OtherApp; Unit = 'unit-one'; Read = $true; App = $script:OtherAppId }; foreach ($k in $More.Keys) { $person[$k] = $More[$k] }
            $w.People.Add($person); if ($More.OnReader) { $w.ReaderUsers = @($w.OtherApp) }
            $r = Invoke-Apply 'IpRightFamily'
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 0
            foreach ($p in $script:FamilyPairs) { $r.Output | Should -Match "OK\s+\(p12\) $([regex]::Escape($p)): each of the $Of other application user\(s\) with Read on sprk_ipright reads it once it is secured and granted" }
            $r.Output -match "INFO\s+\(p12\) $Empty of them read a column empty from the moment it is secured until the reader's row is made" | Should -Be ($Empty -gt 0)
            $w.Asked.Contains($w.OtherApp) | Should -Be ($Empty -gt 0) -Because 'the platform is asked about one that is no System Administrator'
            Assert-NoId $r
        }
        It '(p12) a person and the platform''s own Support User account are not asked before the first write (must not fire)' {
            $w = Reset-World 'IpRightFamily' 'Before'
            $w.People.Add(@{ Id = $w.OtherApp; Unit = 'unit-one'; Read = $true; Mode = 3; EntraId = $null })
            $w.FailRead = "^systemusers\(($($w.User)|$($w.IpAdmin)|$($w.OtherApp))\)/"
            $r = Invoke-Apply 'IpRightFamily'
            $r.Output | Should -Not -Match 'FAIL\s+\(p12\)'
            $w.Writes.Count | Should -BeGreaterThan 0
        }
        It '(p12) -Apply writes nothing while another application user is not proved to read the columns: <Case> (must fire)' -ForEach @(
            @{ Case = 'one that no profile reaches'; Change = { param($w) Add-Application $w }; Both = $true; Why = "\(0 of 1\): one is neither a System Administrator nor reached by 'Spaarke BFF-Managed Field Readers'" }
            @{ Case = 'one of two'; Change = { param($w) Add-Application $w; $w.People.Add(@{ Id = '00000000-0000-4000-8000-000000000029'; Unit = 'unit-one'; Read = $true; App = $script:OtherAppId; Roles = @('sysadmin') }) }; Both = $true; Why = '\(1 of 2\): one is neither' }
            @{ Case = 'an account that is not known to be a person or an application user'; Change = { param($w) $w.People.Add(@{ Id = $w.OtherApp; Unit = 'unit-one'; Read = $true; Mode = 4 }) }; Both = $true; Why = '\(0 of 1\): one is neither' }
            @{ Case = 'the reader profile has a row without Read'; Change = { param($w) Add-Application $w @{ InReaderTeam = $true }; $w.Perms["$($w.Reader)|sprk_ipright.sprk_regardingipfamily"] = @{ canread = 0; cancreate = 0; canupdate = 0 } }; Why = "\(0 of 1\): whether the row of 'Spaarke BFF-Managed Field Readers' on it gives Read could not be read, or it does not" }
            @{ Case = 'the reader profile''s row cannot be read'; Change = { param($w) Add-Application $w @{ InReaderTeam = $true }; $w.FailRead = "^fieldpermissions\?.*_fieldsecurityprofileid_value eq $($w.Reader) and .*sprk_regardingipfamily" }; Why = "\(0 of 1\): whether the row of 'Spaarke BFF-Managed Field Readers' on it gives Read could not be read" }
        ) {
            $w = Reset-World 'IpRightFamily' 'Before'; & $Change $w
            $r = Invoke-Apply 'IpRightFamily'
            foreach ($p in @(if ($Both) { $script:FamilyPairs } else { $script:FamilyPairs[1] })) { Assert-Refused $r "FAIL\s+\(p12\) $([regex]::Escape($p)): it is not proved that every other application user with Read on sprk_ipright reads it once it is secured $Why" }
            if (-not $Both) { $r.Output | Should -Match 'OK\s+\(p12\) sprk_ipright\.sprk_familyid: each of the 1 other application user' }
            Assert-NoId $r
            # The dry run says the same and goes on.
            $r = Invoke-Script 'IpRightFamily'
            $r.Output | Should -Match 'INFO\s+\(p12\) sprk_ipright\.sprk_regardingipfamily: it is not proved that every other application user'
            $r.Output | Should -Not -Match 'FAIL\s+\(p12\)'
        }
        It '(p12) -Apply writes nothing when an answer about the other application users cannot be read: <Case> (must fire)' -ForEach @(
            @{ Case = 'the enabled users'; Change = { param($w) $w.FailRead = '^systemusers\?.*isdisabled eq false' } }
            @{ Case = 'its privileges'; Change = { param($w) $w.FailRead = "^systemusers\($($w.OtherApp)\)/.*SetOfPrivilegesByNames" } }
            @{ Case = 'its teams'; Change = { param($w) $w.FailRead = "^systemusers\($($w.OtherApp)\)/teammembership_association" } }
            @{ Case = 'its teams, answered without a list'; Change = { param($w) $w.NoList = "^systemusers\($($w.OtherApp)\)/teammembership_association" } }
            @{ Case = 'the Read privilege'; Change = { param($w) $w.Privileges = @() } }
            @{ Case = 'nobody is answered to have Read, the BFF included'; Change = { param($w) $w.Held = @() } }
        ) {
            $w = Reset-World 'IpRightFamily' 'Before'; Add-Application $w @{ InReaderTeam = $true }; & $Change $w
            $r = Invoke-Apply 'IpRightFamily'
            Assert-Refused $r 'FAIL\s+\(p12\) the other application users with Read on sprk_ipright could not be read, so it is not proved that they read the columns once they are secured'
            Assert-NoId $r
        }
        It 'the platform''s answer that another application user reads the column comes before the next column is secured (must fire)' {
            $w = Reset-World 'IpRightFamily' 'Before'; Add-Application $w @{ InReaderTeam = $true }; $w.Masked = @{ $w.OtherApp = 'sprk_ipright.sprk_familyid' }
            $r = Invoke-Apply 'IpRightFamily'
            $r.Error | Should -Match 'sprk_ipright\.sprk_familyid was secured and granted, but the platform says that an application user does not read it'
            foreach ($p in $script:FamilyPairs) { $w.Secured[$p] | Should -BeFalse }
            @($w.Writes | Where-Object { $_ -like '*sprk_regardingipfamily*' }).Count | Should -Be 0

            # An already secured column: the run stops and leaves it secured.
            $w = Reset-World 'IpRightFamily' 'Before'; Add-Application $w @{ InReaderTeam = $true }; $w.Masked = @{ $w.OtherApp = 'sprk_ipright.sprk_familyid' }; $w.Secured['sprk_ipright.sprk_familyid'] = $true
            $r = Invoke-Apply 'IpRightFamily'
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_familyid is field-secured and granted, but the platform says that an application user does not read it\. This run did not secure it and leaves it secured'
            $w.Secured['sprk_ipright.sprk_regardingipfamily'] | Should -BeFalse
        }
        It 'the platform is asked about each of two other application users, not only the first (must fire)' {
            $second = '00000000-0000-4000-8000-000000000029'
            $w = Reset-World 'IpRightFamily' 'Before'; Add-Application $w @{ InReaderTeam = $true }
            $w.People.Add(@{ Id = $second; Unit = 'unit-one'; Read = $true; App = $script:OtherAppId; InReaderTeam = $true }); $w.Masked = @{ $second = 'sprk_ipright.sprk_familyid' }
            $r = Invoke-Apply 'IpRightFamily'
            $r.Output | Should -Match 'OK\s+\(p12\) sprk_ipright\.sprk_familyid: each of the 2 other application user\(s\)'
            $r.Error | Should -Match 'sprk_ipright\.sprk_familyid was secured and granted, but the platform says that an application user does not read it'
            foreach ($p in $script:FamilyPairs) { $w.Secured[$p] | Should -BeFalse }
            Assert-NoId $r
        }
        It '(p12) an application user on the second page of the users is asked about, too (must fire)' {
            $w = Reset-World 'IpRightFamily' 'Before'; Add-Application $w; $w.Paged = '^systemusers\?.*isdisabled eq false'
            foreach ($p in $script:FamilyPairs) { Assert-Refused (Invoke-Apply 'IpRightFamily') "FAIL\s+\(p12\) $([regex]::Escape($p)): it is not proved that every other application user with Read on sprk_ipright reads it once it is secured \(0 of 1\)" }
        }
        It 'the filing type and the parent ask no other application user before the first write (must not fire)' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; Add-Application $w
            $r = Invoke-Apply 'IpRightTypeAndParent'
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Not -Match 'other application user'
            $w.Asked.Contains($w.OtherApp) | Should -BeFalse
        }
        It '-Verify names another application user that does not read a column (must fire)' {
            $w = Reset-World 'IpRightFamily' 'Locked'; Add-Application $w; $w.Masked = @{ $w.OtherApp = 'sprk_ipright.sprk_familyid' }
            $r = Invoke-Script 'IpRightFamily' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_familyid read by 4 of 5 enabled user\(s\) with Read on sprk_ipright by any role: no'
        }
        It 'a lookup is sent back whole, with its type and the table it names' {
            $w = Reset-World 'IpRightFamily' 'Before'
            (Invoke-Apply 'IpRightFamily').ExitCode | Should -Be 0
            foreach ($p in $script:FamilyPairs) { $w.Bodies[$p]['@odata.type'] | Should -Be '#Microsoft.Dynamics.CRM.LookupAttributeMetadata'; @($w.Bodies[$p].Targets) | Should -Be @('sprk_ipfamily') }
        }
    }

    Context 'the family: the rights without one, or with another one in their stamp, are counted' {
        BeforeAll {
            $script:Modes = @{
                Apply = @{ State = 'Before'; Extra = @{ Apply = $true; BffWritesFamilyAsApp = $true }; Mark = 'FAIL'; Exit = 1 }
                Verify = @{ State = 'Locked'; Extra = @{ Verify = $true }; Mark = 'FAIL'; Exit = 1 }
                DryRun = @{ State = 'Before'; Extra = @{}; Mark = 'INFO'; Exit = 0 }
            }
            $script:NoFamily = { param($mark, $n, $of) "$mark\s+\(p13\) $n of $of right\(s\) have no family" }
            $script:OtherStamp = { param($mark, $n, $of) "$mark\s+\(p13\) $n of $of right\(s\) have a family and a stamp that is missing or names another one" }
        }
        It '<_>: 0 and 0 (must not fire)' -ForEach 'Apply', 'Verify', 'DryRun' {
            $mode = $script:Modes[$_]; $w = Reset-World 'IpRightFamily' $mode.State; $w.AllowWrites = $_ -eq 'Apply'
            $r = Invoke-Script 'IpRightFamily' $mode.Extra
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match (& $script:NoFamily 'OK' 0 2)
            $r.Output | Should -Match (& $script:OtherStamp 'OK' 0 2)
        }
        It '<Mode>: <Case> (must fire)' -ForEach @(
            foreach ($mode in 'Apply', 'Verify', 'DryRun') {
                @{ Mode = $mode; Case = 'a right without a family'; Row = @{ Id = 'r-3' }; Without = 1; Other = 0 }
                @{ Mode = $mode; Case = 'a right without a family that has a stamp'; Row = @{ Id = 'r-3'; Stamp = 'family-1' }; Without = 1; Other = 0 }
                @{ Mode = $mode; Case = 'a right without a stamp'; Row = @{ Id = 'r-3'; Family = 'family-1' }; Without = 0; Other = 1 }
                @{ Mode = $mode; Case = 'a right with another family in its stamp'; Row = @{ Id = 'r-3'; Family = 'family-1'; Stamp = 'family-2' }; Without = 0; Other = 1 }
            }
        ) {
            $m = $script:Modes[$Mode]; $w = Reset-World 'IpRightFamily' $m.State; $w.AllowWrites = $Mode -eq 'Apply'; $w.FamilyRows.Add($Row)
            $r = Invoke-Script 'IpRightFamily' $m.Extra
            $r.ExitCode | Should -Be $m.Exit
            $r.Output | Should -Match (& $script:NoFamily $(if ($Without) { $m.Mark } else { 'OK' }) $Without 3)
            $r.Output | Should -Match (& $script:OtherStamp $(if ($Other) { $m.Mark } else { 'OK' }) $Other 3)
            $r.Output | Should -Not -Match 'r-3|family-\d' -Because 'the output holds numbers, never which right'
            $w.Writes.Count | Should -Be 0
            if ($Mode -eq 'Apply') { $r.Output | Should -Match 'REFUSED: -Apply needs every precondition to pass' }
            if ($Mode -eq 'DryRun') { $r.Output | Should -Match 'not yet met: -Apply and -Verify require 0' }
        }
        It 'the last page is counted, too (must fire)' {
            $w = Reset-World 'IpRightFamily' 'Locked'; $w.FamilyRows.Add(@{ Id = 'r-3' }); $w.Paged = '^sprk_iprights\?'
            (Invoke-Script 'IpRightFamily' @{ Verify = $true }).Output | Should -Match (& $script:NoFamily 'FAIL' 1 3)
        }
        It '<Mode>: not counted is not 0: <Case> (must fire)' -ForEach @(
            foreach ($mode in 'Apply', 'Verify', 'DryRun') {
                @{ Mode = $mode; Case = 'the read fails'; Change = { param($w) $w.FailRead = '^sprk_iprights\?' } }
                @{ Mode = $mode; Case = 'an answer that is no list'; Change = { param($w) $w.NoList = '^sprk_iprights\?' } }
                @{ Mode = $mode; Case = 'a row without the family column'; Change = { param($w) $w.FamilyRows.Add(@{ Id = 'r-3'; Without = '_sprk_familyid_value' }) } }
                @{ Mode = $mode; Case = 'a row without the stamp column'; Change = { param($w) $w.FamilyRows.Add(@{ Id = 'r-3'; Family = 'family-1'; Without = '_sprk_regardingipfamily_value' }) } }
                @{ Mode = $mode; Case = 'the account that runs this is no System Administrator'; Change = { param($w) $w.Operator.Roles = @('reader') } }
                @{ Mode = $mode; Case = 'the account that runs this is not answered'; Change = { param($w) $w.Operator.Id = '' } }
            }
        ) {
            $m = $script:Modes[$Mode]; $w = Reset-World 'IpRightFamily' $m.State; $w.AllowWrites = $Mode -eq 'Apply'; & $Change $w
            $r = Invoke-Script 'IpRightFamily' $m.Extra
            $r.ExitCode | Should -Be $m.Exit
            $r.Output | Should -Match "$($m.Mark)\s+\(p13\) NOT COUNTED: [^\r\n]*That is not 0"
            $r.Output | Should -Not -Match '\(p13\) \d+ of'
            $r.Output | Should -Not -Match 'read refused|r-3'
            $w.Writes.Count | Should -Be 0
        }
        It '-Revert is not held by it, and no other target counts (must not fire)' {
            $w = Reset-World 'IpRightFamily' 'Locked'; $w.AllowWrites = $true; $w.FamilyRows.Add(@{ Id = 'r-3' })
            (Invoke-Script 'IpRightFamily' @{ Revert = $true; Apply = $true }).ExitCode | Should -Be 0
            foreach ($t in 'IpRightTypeAndParent', 'IpRightBaseDates', 'IpRightStatus') {
                $w = Reset-World $t 'Locked'; $w.FamilyRows.Add(@{ Id = 'r-3' })
                $r = Invoke-Script $t @{ Verify = $true }
                $r.ExitCode | Should -Be 0
                $r.Output | Should -Not -Match '\(p13\)'
            }
        }
    }

    Context 'the access token: -Apply needs one with at least 30 minutes left' {
        It '<Name>: -Apply refuses and reads and writes nothing: <Case> (must fire)' -ForEach @(
            foreach ($t in $script:TargetCases) {
                @{ Name = $t.Name; Case = '29 minutes left'; Minutes = 29; Pattern = 'the access token has less than 30 minutes left' }
                @{ Name = $t.Name; Case = 'no expiry in it'; Minutes = $null; Pattern = 'when the access token expires could not be read' }
            }
            @{ Name = 'IpRightStatus'; Case = 'expired'; Minutes = -5; Pattern = 'the access token has less than 30 minutes left' }
            @{ Name = 'IpRightStatus'; Case = 'an expiry that is no number'; Expiry = '2099-01-01'; Pattern = 'when the access token expires could not be read' }
            @{ Name = 'IpRightStatus'; Case = 'no JSON Web Token'; Raw = 'test-token'; Pattern = 'when the access token expires could not be read' }
            @{ Name = 'IpRightStatus'; Case = 'a part that cannot be decoded'; Raw = 'test-token.!.none'; Pattern = 'when the access token expires could not be read' }
        ) {
            $token = if ($Raw) { $Raw } else { New-TestToken $Minutes $Expiry }
            Mock az { $token }.GetNewClosure()
            $w = Reset-World $Name 'Before'
            $r = Invoke-Apply $Name
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "REFUSED: $Pattern; -Apply needs a token with at least 30 minutes left\. Nothing was written\."
            $r.Output | Should -Match "Wait until the token has expired, then run this command again"
            $w.Writes.Count | Should -Be 0
            Should -Invoke Invoke-RestMethod -Times 0 -Exactly
        }
        It '<Name>: -Apply goes on with 31 minutes left (must not fire)' -ForEach $script:TargetCases {
            Mock az { New-TestToken 31 }
            $w = Reset-World $Name 'Before'
            $r = Invoke-Apply $Name
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Not -Match 'az logout'
            $w.Writes.Count | Should -BeGreaterThan 0
        }
        It '<Case> does not ask it: 29 minutes, or a token that cannot be read (must not fire)' -ForEach @(
            @{ Case = '-Verify'; State = 'Locked'; Extra = @{ Verify = $true }; Done = 'PASS:|NOT COMPLETE' }
            @{ Case = 'the dry run'; State = 'Before'; Extra = @{}; Done = 'DRY RUN complete' }
            @{ Case = '-Revert'; State = 'Locked'; Extra = @{ Revert = $true }; Done = 'DRY RUN complete' }
            @{ Case = '-Revert -Apply'; State = 'Locked'; Extra = @{ Revert = $true; Apply = $true }; Done = 'REVERTED:' }
        ) {
            foreach ($t in 'IpRightStatus', 'IpRightTypeAndParent') {
                foreach ($token in (New-TestToken 29), 'test-token') {
                    Mock az { $token }.GetNewClosure()
                    $w = Reset-World $t $State; $w.AllowWrites = [bool]$Extra.Apply
                    $r = Invoke-Script $t $Extra
                    $r.ExitCode | Should -Be 0
                    $r.Output | Should -Match $Done
                    $r.Output | Should -Not -Match 'az logout'
                }
            }
        }
    }

    Context 'the checks that count profile holders, teams and administrators read every list to its end' {
        It 'a cut expanded list of a profile is followed: <Case> (must fire)' -ForEach @(
            @{ Case = 'a reserved unit on the reader profile'; List = 'Reader|teamprofiles_association'; Member = { param($w) @{ teamid = $w.ReservedTeam } }; Pattern = 'FAIL\s+\(p2\) 1 reserved unit\(s\) hold the reader profile' }
            @{ Case = 'another user on the writer profile'; List = 'Writer|systemuserprofiles_association'; Member = { param($w) @{ systemuserid = $w.Stranger } }; Pattern = 'FAIL\s+\(p3\) 1 other user\(s\) and 0 team\(s\) hold the writer profile' }
            @{ Case = 'a team on the writer profile'; List = 'Writer|teamprofiles_association'; Member = { param($w) @{ teamid = 'group-1' } }; Pattern = 'FAIL\s+\(p3\) 0 other user\(s\) and 1 team\(s\) hold the writer profile' }
            @{ Case = 'another user on the Ontology writer''s profile'; List = 'Ontology|systemuserprofiles_association'; Member = { param($w) @{ systemuserid = $w.Stranger } }; Pattern = 'FAIL\s+\(p3\) 1 other user\(s\) and 0 team\(s\) hold ''Spaarke Ontology Writer' }
            @{ Case = 'a team on the Ontology writer''s profile'; List = 'Ontology|teamprofiles_association'; Member = { param($w) @{ teamid = 'group-1' } }; Pattern = 'FAIL\s+\(p3\) 0 other user\(s\) and 1 team\(s\) hold ''Spaarke Ontology Writer' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.Cut[$List] = @(& $Member $w)
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
        }
        It 'a default team on the second page is required on the reader profile (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.MoreTeams = @('00000000-0000-4000-8000-000000000014'); $w.Paged = '^teams\?\$select=teamid,name'
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+\(p2\) the reader profile is on 2 of 3 business units'' default teams'
        }
        It 'another profile that writes a column, on the second page, is found (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.OtherGrants['sprk_ipright.sprk_stageid'] = 'Another Profile'; $w.Paged = '^fieldpermissions\?.*canupdate eq 4'
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+profile ''Another Profile'' can also write sprk_ipright\.sprk_stageid'
        }
        It 'the System Administrators are counted over every page' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Paged = '^roles\(sysadmin\)/systemuserroles_association'
            (Invoke-Script 'IpRightStatus').Output | Should -Match 'INFO\s+2 enabled user\(s\) \(1 application user\(s\)\) and 0 team\(s\) hold System Administrator'
        }
    }

    Context 'the filing types: only System Administrators and the named application users create, change or delete one' {
        BeforeAll {
            function script:Invoke-TypeRun([hashtable]$Extra = @{ Verify = $true }) {
                $r = Invoke-Script 'IpRightTypeAndParent' $Extra
                $r.Error | Should -BeNullOrEmpty
                $r.Output | Should -Not -Match '00000000-0000-4000-8000-0000000000(2|1)\d|prv(Create|Write|Delete)' -Because 'the output holds counts, never the id of a person or a team'
                $global:IpFieldSecurityTestWorld.Writes.Count | Should -Be 0
                $r
            }
            $script:OtherAppId = '00000000-0000-4000-8000-000000000051'
            $script:TypeOk = 'OK\s+0 enabled users hold Create, Write or Delete on sprk_ipfilingtype_ref, except System Administrators, the application users that this run names(\r|\n|$)'
        }
        It '-Verify passes while only a System Administrator and the BFF hold one (must not fire); the Ontology writer is named, too' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match $script:TypeOk
            $w.People[1].Types = @('Write')
            (Invoke-TypeRun).ExitCode | Should -Be 0
        }
        It '-Verify fails on <Case> (must fire)' -ForEach @(
            @{ Case = 'a person with Create'; Change = { param($w) $w.People[2].Types = @('Create') }; People = 1; Apps = 0 }
            @{ Case = 'a person with Write'; Change = { param($w) $w.People[2].Types = @('Write') }; People = 1; Apps = 0 }
            @{ Case = 'a person with Delete'; Change = { param($w) $w.People[2].Types = @('Delete') }; People = 1; Apps = 0 }
            @{ Case = 'a person without Read on a right'; Change = { param($w) $w.People[5].Types = @('Write') }; People = 1; Apps = 0 }
            @{ Case = 'an application user that the run does not name'; Change = { param($w) $w.People[5].Types = @('Write'); $w.People[5].App = '00000000-0000-4000-8000-000000000051'; $w.People[5].Roles = @('other') }; People = 1; Apps = 1 }
            @{ Case = 'two people and an unnamed application user'; Change = { param($w) foreach ($i in 2, 4, 5) { $w.People[$i].Types = @('Write', 'Delete') }; $w.People[5].App = '00000000-0000-4000-8000-000000000051'; $w.People[5].Roles = @('other') }; People = 3; Apps = 1 }
            @{ Case = 'the last user, on the second page'; Change = { param($w) $w.People[5].Types = @('Write'); $w.Paged = '^systemusers\?.*isdisabled eq false' }; People = 1; Apps = 0 }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+$People enabled user\(s\), $Apps of them application user\(s\), hold Create, Write or Delete on sprk_ipfilingtype_ref; only System Administrators, the application users that this run names, and an application user by Service Writer, Service Deleter or System Customizer alone may"
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.Output | Should -Not -Match $script:TypeOk
        }
        It 'the same person disabled does not count (must not fire)' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].Types = @('Write'); $w.People[5].Disabled = $true
            (Invoke-TypeRun).ExitCode | Should -Be 0
        }
        It 'an answer that cannot be read is a FAIL of -Verify, never a pass: <Case> (must fire)' -ForEach @(
            @{ Case = 'the table''s privileges'; Change = { param($w) $w.FailRead = "^EntityDefinitions\(LogicalName='sprk_ipfilingtype_ref'\)\?.*Privileges" }; Pattern = 'could not be read' }
            @{ Case = 'privileges without a list'; Change = { param($w) $w.NoList = "^EntityDefinitions\(LogicalName='sprk_ipfilingtype_ref'\)\?.*Privileges" }; Pattern = 'could not be read' }
            @{ Case = 'no Delete among the privileges'; Change = { param($w) $w.TypePrivileges = @($w.TypePrivileges | Where-Object { $_.PrivilegeType -ne 'Delete' }) }; Pattern = 'could not be read' }
            @{ Case = 'one user''s privileges'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Stranger)\)/.*ipfilingtype" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'one user''s privileges without a list'; Change = { param($w) $w.NoList = "^systemusers\($($w.Stranger)\)/.*ipfilingtype" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'a privilege without its name'; Change = { param($w) $w.TypeHeld = @(@{ Depth = 'Global' }) }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'whether a holder is a System Administrator'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Admin)\)/systemuserroles" }; Pattern = '1 of 6 enabled user\(s\) gave no answer that could be read' }
            @{ Case = 'nobody holds one, not even a System Administrator'; Change = { param($w) $w.People[3].Types = @() }; Pattern = 'not even a System Administrator was answered to hold' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+[^\r\n]*$Pattern[^\r\n]*, so it is not proved who can create, change or delete a row of sprk_ipfilingtype_ref"
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.Output | Should -Not -Match $script:TypeOk
        }
        It 'the dry run shows it as not yet met and goes on: <Case>' -ForEach @(
            @{ Case = 'a person with Write'; Change = { param($w) $w.People[2].Types = @('Write') }; Pattern = '1 enabled user\(s\), 0 of them application user\(s\), hold' }
            @{ Case = 'an answer that cannot be read'; Change = { param($w) $w.FailRead = "^systemusers\($($w.Stranger)\)/.*ipfilingtype" }; Pattern = '1 of 6 enabled user\(s\) gave no answer' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; & $Change $w
            $r = Invoke-TypeRun @{}
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match "INFO\s+$Pattern[^\r\n]*\(not yet met: -Verify requires it\)"
            $r.Output | Should -Match 'DRY RUN complete'
            $r.Output | Should -Not -Match '(?m)^\s+FAIL\s'
        }
        It 'an application user passes by the platform''s own roles alone and is counted per role: <Case> (must not fire)' -ForEach @(
            @{ Case = 'Service Writer'; Types = @('Create', 'Write'); Roles = @('writer'); Count = 'Service Writer 1, Service Deleter 0, System Customizer 0' }
            @{ Case = 'Service Deleter'; Types = @('Delete'); Roles = @('deleter'); Count = 'Service Writer 0, Service Deleter 1, System Customizer 0' }
            @{ Case = 'System Customizer'; Types = @('Create', 'Write', 'Delete'); Roles = @('customizer'); Count = 'Service Writer 0, Service Deleter 0, System Customizer 1' }
            @{ Case = 'two of them, and a role that gives only Read'; Types = @('Create', 'Write', 'Delete'); Roles = @('writer', 'deleter', 'plain'); Count = 'Service Writer 1, Service Deleter 1, System Customizer 0' }
            @{ Case = 'through a team'; Types = @('Create', 'Write'); TeamRoles = @('writer'); Count = 'Service Writer 1, Service Deleter 0, System Customizer 0' }
            @{ Case = 'the copy of a business unit, own and through a team'; Types = @('Create', 'Write'); Roles = @('copy:writer'); TeamRoles = @('copy:writer'); Count = 'Service Writer 1, Service Deleter 0, System Customizer 0' }
            @{ Case = 'System Customizer under another name, by its template id'; Types = @('Write'); Roles = @('customizer'); Change = { param($w) $w.RootRoles.customizer.name = 'Anpassung'; $w.RootRoles.customizer.ismanaged = $false }; Count = 'Service Writer 0, Service Deleter 0, System Customizer 1' }
            @{ Case = 'the non-interactive access mode of an application user'; Types = @('Create', 'Write'); Roles = @('writer'); Change = { param($w) $w.People[5].Mode = 4 }; Count = 'Service Writer 1, Service Deleter 0, System Customizer 0' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].App = $script:OtherAppId; $w.People[5].Types = $Types; $w.People[5].Roles = $Roles; $w.People[5].TeamRoles = $TeamRoles
            if ($Change) { & $Change $w }
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match "INFO\s+1 application user\(s\) hold Create, Write or Delete on sprk_ipfilingtype_ref by the platform's own roles only: $Count\."
            $r.Output | Should -Match 'OK\s+0 enabled users hold Create, Write or Delete on sprk_ipfilingtype_ref, except System Administrators, the application users that this run names, and those that hold them by the platform''s own roles only'
        }
        It 'the count is one line for all of them, and stays beside a FAIL' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            foreach ($i in 4, 5) { $w.People[$i].App = $script:OtherAppId; $w.People[$i].Types = @('Create', 'Write'); $w.People[$i].Roles = @('writer') }
            $w.People[5].Types = @('Create', 'Write', 'Delete'); $w.People[5].Roles = @('writer', 'customizer'); $w.People[2].Types = @('Write')
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'INFO\s+2 application user\(s\) hold [^\r\n]*: Service Writer 2, Service Deleter 0, System Customizer 1\.'
            @([regex]::Matches($r.Output, 'platform''s own roles only')).Count | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 enabled user\(s\), 0 of them application user\(s\), hold'
        }
        It 'an application user with another role that gives one of the rights is a FAIL: <Case> (must fire)' -ForEach @(
            @{ Case = 'another role'; Roles = @('other') }
            @{ Case = 'Service Writer and another role that gives the same right'; Roles = @('writer', 'other') }
            @{ Case = 'Service Writer, and another role through a team'; Roles = @('writer'); TeamRoles = @('other') }
            @{ Case = 'a role with the name Service Writer that is not managed'; Roles = @('writer'); Change = { param($w) $w.RootRoles.writer.ismanaged = $false } }
            @{ Case = 'a role with the name Service Writer whose managed state was not answered'; Roles = @('writer'); Change = { param($w) $w.RootRoles.writer.ismanaged = $null } }
            @{ Case = 'the copy of an unmanaged role with the name Service Writer'; Roles = @('copy:writer'); Change = { param($w) $w.RootRoles.writer.ismanaged = $false } }
            @{ Case = 'a managed role with the name in another case'; Roles = @('writer'); Change = { param($w) $w.RootRoles.writer.name = 'service writer' } }
            @{ Case = 'a role with the name Service Deleter that is not managed'; Roles = @('deleter'); Types = @('Delete'); Change = { param($w) $w.RootRoles.deleter.ismanaged = $false } }
            @{ Case = 'a managed role with the name System Customizer without the template id'; Roles = @('customizer'); Change = { param($w) $w.RootRoles.customizer._roletemplateid_value = $null } }
            @{ Case = 'a managed role with the name System Customizer and another template id'; Roles = @('customizer'); Change = { param($w) $w.RootRoles.customizer._roletemplateid_value = '236750cd-45ae-4939-ab12-b24b920ced93' } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].App = $script:OtherAppId; $w.People[5].Types = $(if ($Types) { $Types } else { @('Write') }); $w.People[5].Roles = $Roles; $w.People[5].TeamRoles = $TeamRoles
            if ($Change) { & $Change $w }
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 enabled user\(s\), 1 of them application user\(s\), hold Create, Write or Delete on sprk_ipfilingtype_ref;'
            $r.Output | Should -Not -Match 'platform''s own roles only|OK\s+0 enabled users hold Create, Write or Delete'
        }
        It 'an application user whose roles, or the origin of a right, cannot be read or told is a FAIL: <Case> (must fire)' -ForEach @(
            @{ Case = 'its own roles'; Gaps = 1; Change = { param($w) $w.FailRead = "^systemusers\($($w.Stranger)\)/systemuserroles_association\?\`$select=roleid" } }
            @{ Case = 'its own roles without a list'; Gaps = 1; Change = { param($w) $w.NoList = "^systemusers\($($w.Stranger)\)/systemuserroles_association\?\`$select=roleid" } }
            @{ Case = 'its teams'; Gaps = 1; Change = { param($w) $w.FailRead = "^systemusers\($($w.Stranger)\)/teammembership_association\?\`$select=teamid`$" } }
            @{ Case = 'the roles of a team'; Gaps = 1; Change = { param($w) $w.FailRead = '^teams\(with-plain\)/teamroles_association' } }
            @{ Case = 'the roles of a team without a list'; Gaps = 1; Change = { param($w) $w.NoList = '^teams\(with-plain\)/teamroles_association' } }
            @{ Case = 'a role without its root role'; Gaps = 2; Change = { param($w) $w.People[5].Roles += 'rootless' } }
            @{ Case = 'a right that none of its roles gives'; Gaps = 1; Change = { param($w) $w.People[5].Types = @('Create', 'Write', 'Delete') } }
            @{ Case = 'no role at all'; Gaps = 2; Change = { param($w) $w.People[5].Roles = @(); $w.People[5].TeamRoles = @() } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].App = $script:OtherAppId; $w.People[5].Types = @('Create', 'Write'); $w.People[5].Roles = @('writer'); $w.People[5].TeamRoles = @('plain')
            (Invoke-TypeRun).ExitCode | Should -Be 0 -Because 'it passes before the change'
            & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 application user\(s\) hold Create, Write or Delete on sprk_ipfilingtype_ref by roles that could not be read or told, so it is not proved who can'
            $r.Output | Should -Match "FAIL \($Gaps\):"
            $r.Output | Should -Not -Match 'platform''s own roles only|OK\s+0 enabled users hold Create, Write or Delete'
        }
        It 'the only other role on the second page is read: own and through a team (must fire)' {
            foreach ($case in @(@{ Roles = @('writer', 'other') }, @{ Roles = @('writer'); TeamRoles = @('plain', 'other') })) {
                $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].App = $script:OtherAppId; $w.People[5].Types = @('Write'); $w.People[5].Roles = $case.Roles; $w.People[5].TeamRoles = $case.TeamRoles
                $w.Paged = "^systemusers\($($w.Stranger)\)/(systemuserroles_association\?.select=roleid|teammembership_association\?.select=teamid(&|$))"
                (Invoke-TypeRun).Output | Should -Match 'FAIL\s+1 enabled user\(s\), 1 of them application user\(s\), hold'
            }
        }
        It 'a person with one of the platform''s own roles is a FAIL, own or through a team (must fire)' {
            foreach ($how in 'Roles', 'TeamRoles') {
                $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].Types = @('Create', 'Write'); $w.People[5][$how] = @('writer')
                $r = Invoke-TypeRun
                $r.ExitCode | Should -Be 1
                $r.Output | Should -Match 'FAIL\s+1 enabled user\(s\), 0 of them application user\(s\), hold'
            }
        }
        It 'an account that is not known to be a person or an application user is a FAIL, whatever its role: <Case> (must fire)' -ForEach @(
            @{ Case = 'the access mode of a support user'; User = @{ Mode = 3 } }
            @{ Case = 'non-interactive without an application id'; User = @{ Mode = 4 } }
            @{ Case = 'no access mode in the answer'; User = @{ Mode = $null } }
            @{ Case = 'an application id that is no id'; User = @{ App = 'x' } }
            @{ Case = 'an empty application id'; User = @{ App = '00000000-0000-0000-0000-000000000000' } }
            @{ Case = 'no application id in the answer'; User = @{ NoApplicationAnswer = $true } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].Types = @('Create', 'Write'); $w.People[5].Roles = @('writer')
            foreach ($k in $User.Keys) { $w.People[5][$k] = $User[$k] }
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 enabled user\(s\), 0 of them application user\(s\) and 1 not known to be a person or an application user, hold'
        }
        It 'the dry run gives the same counts and goes on' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'
            foreach ($i in 4, 5) { $w.People[$i].App = $script:OtherAppId; $w.People[$i].Types = @('Create', 'Write'); $w.People[$i].Roles = @('writer') }
            $w.People[4].Types = @('Delete')
            $r = Invoke-TypeRun @{}
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+1 application user\(s\) hold [^\r\n]*: Service Writer 1, Service Deleter 0, System Customizer 0\.'
            $r.Output | Should -Match 'INFO\s+1 application user\(s\) hold [^\r\n]* by roles that could not be read or told[^\r\n]*\(not yet met: -Verify requires it\)'
            $r.Output | Should -Not -Match '(?m)^\s+FAIL\s'
        }
        It 'an Entra group team that holds a role with one of the rights is a FAIL, listed members or not: <Case> (must fire)' -ForEach @(
            foreach ($type in 2, 3) { @{ Case = "teamtype $type, a custom role, no listed member"; Type = $type; Roles = @('other') } }
            @{ Case = 'Service Writer'; Type = 2; Roles = @('writer') }
            @{ Case = 'Service Deleter'; Type = 3; Roles = @('deleter') }
            @{ Case = 'System Customizer'; Type = 2; Roles = @('customizer') }
            @{ Case = 'the copy of a business unit'; Type = 2; Roles = @('copy:other') }
            @{ Case = 'a role with the name System Administrator without the template id'; Type = 2; Roles = @('namedadmin') }
            @{ Case = 'System Administrator and another role that gives one'; Type = 2; Roles = @('sysadmin', 'other') }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = $Type; Roles = $Roles })
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 Entra group team\(s\) hold a role other than System Administrator that gives Create, Write or Delete on sprk_ipfilingtype_ref; none may'
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.Output | Should -Not -Match 'group-1|OK\s+0 (enabled users|Entra group teams)'
        }
        It 'an Entra group team is no FAIL: <Case> (must not fire)' -ForEach @(
            @{ Case = 'System Administrator by its template id'; Type = 2; Roles = @('sysadmin') }
            @{ Case = 'the copy of System Administrator'; Type = 3; Roles = @('copy:sysadmin') }
            @{ Case = 'a role that gives none of the rights'; Type = 2; Roles = @('plain') }
            @{ Case = 'no role'; Type = 3; Roles = @() }
            @{ Case = 'an ordinary owner team, which is no group team'; Type = 0; Roles = @('other') }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = $Type; Roles = $Roles })
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'OK\s+0 Entra group teams hold a role other than System Administrator that gives Create, Write or Delete on sprk_ipfilingtype_ref'
            $r.Output | Should -Match $script:TypeOk
        }
        It 'reads every page of <Case> (must fire)' -ForEach @(
            @{ Case = 'the group teams'; Paged = '^teams\?\$select=teamid,_businessunitid_value&'; Roles = @('other') }
            @{ Case = 'a group team''s roles'; Paged = '^teams\(group-2\)/teamroles_association'; Roles = @('plain', 'other') }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('plain') }); $w.GroupTeams.Add(@{ Id = 'group-2'; Type = 3; Roles = $Roles }); $w.Paged = $Paged
            (Invoke-TypeRun).Output | Should -Match 'FAIL\s+1 Entra group team\(s\) hold a role'
        }
        It 'group teams that cannot be read are a FAIL: <Case> (must fire)' -ForEach @(
            @{ Case = 'the teams'; Gaps = 2; Change = { param($w) $w.FailRead = '^teams\?\$select=teamid,_businessunitid_value&' }; Pattern = 'the Entra group teams could not be read' }
            @{ Case = 'the teams without a list'; Gaps = 2; Change = { param($w) $w.NoList = '^teams\?\$select=teamid,_businessunitid_value&' }; Pattern = 'the Entra group teams could not be read' }
            @{ Case = 'the second page of the teams'; Gaps = 2; Change = { param($w) $w.GroupTeams.Add(@{ Id = 'group-2'; Type = 2; Roles = @('plain') }); $w.Paged = '^teams\?\$select=teamid,_businessunitid_value&'; $w.FailRead = '^teams\?.*&page=2$' }; Pattern = 'the Entra group teams could not be read' }
            @{ Case = 'a team''s roles'; Change = { param($w) $w.FailRead = '^teams\(group-1\)/teamroles_association' }; Pattern = '1 Entra group team\(s\) have roles that could not be read or told' }
            @{ Case = 'a team''s roles without a list'; Change = { param($w) $w.NoList = '^teams\(group-1\)/teamroles_association' }; Pattern = '1 Entra group team\(s\) have roles that could not be read or told' }
            @{ Case = 'a team without its id'; Change = { param($w) $w.GroupTeams[0].Id = $null }; Pattern = '1 Entra group team\(s\) have roles that could not be read or told' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('plain') })
            (Invoke-TypeRun).ExitCode | Should -Be 0 -Because 'it passes before the change'
            & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+$Pattern, so it is not proved who can create, change or delete a row of sprk_ipfilingtype_ref"
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"   # more than one: the question about Read on a right fails on the same answer
            $r.Output | Should -Not -Match 'group-\d|OK\s+0 (enabled users|Entra group teams)'
        }
        It 'the dry run shows a group team as not yet met and goes on' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('writer') })
            $r = Invoke-TypeRun @{}
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+1 Entra group team\(s\) hold a role[^\r\n]*\(not yet met: -Verify requires it\)'
        }
        It 'a person with a role that only has the name System Administrator is a FAIL: <Case> (must fire)' -ForEach @(
            @{ Case = 'own'; How = 'Roles' }, @{ Case = 'through a team'; How = 'TeamRoles' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].Types = @('Write'); $w.People[5][$How] = @('namedadmin')
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 enabled user\(s\), 0 of them application user\(s\), hold'
        }
        It 'a System Administrator by its template id is left out: <Case> (must not fire)' -ForEach @(
            @{ Case = 'own'; Roles = @('sysadmin') }
            @{ Case = 'the copy of a business unit'; Roles = @('copy:sysadmin') }
            @{ Case = 'through a team'; TeamRoles = @('sysadmin') }
            @{ Case = 'on the second page of the own roles'; Roles = @('plain', 'sysadmin'); Paged = '^systemusers\([0-9a-f-]+\)/systemuserroles_association\?' }
            @{ Case = 'on the second page of a team''s roles'; TeamRoles = @('plain', 'sysadmin'); Paged = '^teams\(with-' }
            @{ Case = 'without the platform answering a right'; Roles = @('sysadmin'); Types = @() }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.People[5].Types = $(if ($null -ne $Types) { $Types } else { @('Create', 'Write', 'Delete') }); $w.People[5].Roles = $Roles; $w.People[5].TeamRoles = $TeamRoles
            if ($Paged) { $w.Paged = $Paged }
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match $script:TypeOk
        }
        It 'the roles and the platform''s answer differ: <Case> (must fire)' -ForEach @(
            @{ Case = 'only the roles: an own role'; Change = { param($w) $w.People[5].Roles = @('other') }; Differ = 1; Answer = 0; ByRole = 1 }
            @{ Case = 'only the roles: the copy of a business unit'; Change = { param($w) $w.People[5].Roles = @('copy:other') }; Differ = 1; Answer = 0; ByRole = 1 }
            @{ Case = 'only the roles: through a team'; Change = { param($w) $w.People[5].TeamRoles = @('other') }; Differ = 1; Answer = 0; ByRole = 1 }
            @{ Case = 'only the roles: a listed member of a group team'; Change = { param($w) $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('other'); Members = @($w.Stranger) }) }; Differ = 1; Answer = 0; ByRole = 1; Gaps = 2 }
            @{ Case = 'only the roles: an application user'; Change = { param($w) $w.People[5].App = '00000000-0000-4000-8000-000000000051'; $w.People[5].Roles = @('writer') }; Differ = 1; Answer = 0; ByRole = 1 }
            @{ Case = 'only the roles: the second page of the roles'; Change = { param($w) $w.People[5].Roles = @('own:Write+Create'); $w.Paged = '^roles\?\$select=roleid,_parentrootroleid_value(&|$)' }; Differ = 1; Answer = 0; ByRole = 1 }
            @{ Case = 'only the roles: the second page of a role''s users'; Change = { param($w) foreach ($i in 2, 5) { $w.People[$i].Roles = @('other') }; $w.Paged = '^roles\(other\)/systemuserroles_association' }; Differ = 2; Answer = 0; ByRole = 2 }
            @{ Case = 'only the roles: the second page of a role''s teams'; Change = { param($w) $w.People[5].TeamRoles = @('other'); $w.People[5].Roles = @(); $w.Paged = '^roles\(other\)/teamroles_association' }; Differ = 1; Answer = 0; ByRole = 1 }
            @{ Case = 'only the roles: the second page of a team''s members'; Change = { param($w) foreach ($i in 2, 5) { $w.People[$i].TeamRoles = @('other') }; $w.Paged = '^teams\(with-other\)/teammembership_association' }; Differ = 2; Answer = 0; ByRole = 2 }
            @{ Case = 'only the platform''s answer'; Change = { param($w) $w.People[5].Types = @('Write'); $w.People[5].Roles = @('plain') }; Differ = 1; Answer = 1; ByRole = 0; Gaps = 2 }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+the platform's answer and the roles differ for $Differ enabled user\(s\): of those that are neither System Administrators nor named by this run, $Answer hold Create, Write or Delete on sprk_ipfilingtype_ref by the platform's answer and $ByRole by the roles and their holders"
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"
            $r.Output | Should -Not -Match 'OK\s+0 enabled users'
        }
        It 'the two are not compared for <Case> (must not fire)' -ForEach @(
            @{ Case = 'a disabled user'; Change = { param($w) $w.People[5].Roles = @('other'); $w.People[5].Disabled = $true } }
            @{ Case = 'a named application user'; Change = { param($w) $w.People[0].Types = @(); $w.People[0].Roles = @('other') } }
            @{ Case = 'a System Administrator'; Change = { param($w) $w.People[5].Roles = @('sysadmin') } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match $script:TypeOk
        }
        It 'the roles or their holders that cannot be read are a FAIL: <Case> (must fire)' -ForEach @(
            @{ Case = 'the roles'; Gaps = 2; Change = { param($w) $w.FailRead = '^roles\?\$select=roleid,_parentrootroleid_value(&|$)' } }
            @{ Case = 'the roles without a list'; Gaps = 2; Change = { param($w) $w.NoList = '^roles\?\$select=roleid,_parentrootroleid_value(&|$)' } }
            @{ Case = 'a role''s users'; Change = { param($w) $w.FailRead = '^roles\(writer\)/systemuserroles_association' } }
            @{ Case = 'a role''s users without a list'; Change = { param($w) $w.NoList = '^roles\(writer\)/systemuserroles_association' } }
            @{ Case = 'a role''s teams'; Change = { param($w) $w.FailRead = '^roles\(writer\)/teamroles_association' } }
            @{ Case = 'a role''s teams without a list'; Change = { param($w) $w.NoList = '^roles\(writer\)/teamroles_association' } }
            @{ Case = 'a team''s members'; Change = { param($w) $w.People[5].TeamRoles = @('writer'); $w.People[5].Types = @('Write'); $w.People[5].App = '00000000-0000-4000-8000-000000000051'; $w.FailRead = '^teams\(with-writer\)/teammembership_association' } }
            @{ Case = 'a team''s members without a list'; Change = { param($w) $w.People[5].TeamRoles = @('writer'); $w.People[5].Types = @('Write'); $w.People[5].App = '00000000-0000-4000-8000-000000000051'; $w.NoList = '^teams\(with-writer\)/teammembership_association' } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $Change $w
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+the roles that give Create, Write or Delete on sprk_ipfilingtype_ref, or who holds them, could not be read, so it is not proved who can'
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"   # more than one: the question about Read on a right fails on the same answer
            $r.Output | Should -Not -Match 'OK\s+0 enabled users'
        }
        It 'the roles that give the rights are asked per right: <Case> is a FAIL, and nobody is judged (must fire)' -ForEach @(
            foreach ($kind in 'Create', 'Write', 'Delete') {
                @{ Case = "$kind, a call that fails"; Kind = $kind; Change = { param($w, $kind) $w.FailRead = "^roleprivilegescollection\?.*$($script:TypePrivilegeId[$kind])" } }
                @{ Case = "$kind, an answer without a list"; Kind = $kind; Change = { param($w, $kind) $w.NoList = "^roleprivilegescollection\?.*$($script:TypePrivilegeId[$kind])" } }
                @{ Case = "$kind, a second page that fails"; Kind = $kind; Change = { param($w, $kind) $w.Paged = "^roleprivilegescollection\?.*$($script:TypePrivilegeId[$kind])"; $w.FailRead = "$($script:TypePrivilegeId[$kind]).*&page=2$" } }
                @{ Case = "$kind, a role that is not among the roles"; Kind = $kind; Change = { param($w, $kind) $w.RoleAnswer[$kind] = @('sysadmin', 'unlisted') } }
                @{ Case = "$kind, a row without a role"; Kind = $kind; Change = { param($w, $kind) $w.RoleAnswer[$kind] = @('sysadmin', $null) } }
            }
            @{ Case = 'a privilege without its id'; Change = { param($w) $w.TypePrivileges[2].PrivilegeId = $null } }
            @{ Case = 'a root role that cannot be read'; Change = { param($w) $w.FailRead = '^roles\(writer\)\?' } }
            @{ Case = 'a root role without a name'; Change = { param($w) $w.RootRoles.writer.name = $null } }
            @{ Case = 'a root role that names another root role'; Change = { param($w) $w.RootRoles.writer.Root = 'other' } }
            @{ Case = 'the account that runs this'; Gaps = 2; Change = { param($w) $w.FailRead = '^WhoAmI$' } }
            @{ Case = 'the account that runs this, an answer without it'; Gaps = 2; Change = { param($w) $w.NoList = '^WhoAmI$' } }
            @{ Case = 'the roles of that account'; Gaps = 2; Change = { param($w) $w.FailRead = "^systemusers\($($w.Operator.Id)\)/systemuserroles" } }
            @{ Case = 'the teams of that account'; Gaps = 2; Change = { param($w) $w.FailRead = "^systemusers\($($w.Operator.Id)\)/teammembership" } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            (Invoke-TypeRun).ExitCode | Should -Be 0 -Because 'it passes before the change'
            & $Change $w $Kind
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+the roles that give Create, Write or Delete on sprk_ipfilingtype_ref, or who holds them, could not be read, so it is not proved who can'
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"   # more than one: the question about Read on a right fails on the same answer
            $r.Output | Should -Not -Match 'OK\s+0 (enabled users|Entra group teams)'
        }
        It 'the answer is taken only with its control: <Case> (must fire)' -ForEach @(
            foreach ($kind in 'Create', 'Write', 'Delete') {
                @{ Case = "an empty answer for $kind"; Kind = $kind; Change = { param($w, $kind) $w.RoleAnswer[$kind] = @() } }
                @{ Case = "System Administrator is not named for $kind, so it gives two rights"; Kind = $kind; Change = { param($w, $kind) $w.RoleAnswer[$kind] = @('writer', 'other', 'customizer') } }
            }
            @{ Case = 'no role has the template id of System Administrator'; Gaps = 3; Change = { param($w) $w.RootRoles.sysadmin._roletemplateid_value = $null; $w.RootRoles.sysadmin.name = 'System Administrator' } }
            @{ Case = 'the account that runs this has no role'; Gaps = 2; Change = { param($w) $w.Operator.Roles = @() } }
            @{ Case = 'the account that runs this has other roles only'; Gaps = 2; Change = { param($w) $w.Operator.Roles = @('customizer', 'writer') } }
            @{ Case = 'the account that runs this has a role with the name alone'; Gaps = 2; Change = { param($w) $w.Operator.Roles = @('namedadmin') } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $Change $w $Kind
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+the roles are judged only when the platform names the System Administrator role for Create, Write and Delete on sprk_ipfilingtype_ref and the account that runs this holds that role, own or through a team, so it is not proved who can'
            $r.Output | Should -Match "FAIL \($(if ($Gaps) { $Gaps } else { 1 })\):"   # more than one: the question about Read on a right fails on the same answer
            $r.Output | Should -Not -Match 'OK\s+0 (enabled users|Entra group teams)'
        }
        It 'the account that runs this may hold System Administrator by <Case> (must not fire)' -ForEach @(
            @{ Case = 'a team'; Roles = @(); TeamRoles = @('sysadmin') }
            @{ Case = 'the copy of a business unit'; Roles = @('copy:sysadmin') }
            @{ Case = 'the copy, through a team'; Roles = @(); TeamRoles = @('copy:sysadmin') }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.Operator.Roles = $Roles; $w.Operator.TeamRoles = $TeamRoles
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match $script:TypeOk
        }
        It 'the dry run shows a failed control as not yet met and goes on' {
            $w = Reset-World 'IpRightTypeAndParent' 'Before'; $w.Operator.Roles = @()
            $r = Invoke-TypeRun @{}
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+the roles are judged only when [^\r\n]*\(not yet met: -Verify requires it\)'
            $r.Output | Should -Match 'DRY RUN complete'
        }
        It 'reads every page of the roles of each right: System Administrator on the second page (must not fire)' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            foreach ($kind in 'Create', 'Write', 'Delete') { $w.RoleAnswer[$kind] = @('writer', 'sysadmin') }
            $w.Paged = '^roleprivilegescollection\?'
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match $script:TypeOk
            foreach ($kind in 'Create', 'Write', 'Delete') { @($w.Calls | Where-Object { $_ -match "^roleprivilegescollection\?.*$($script:TypePrivilegeId[$kind]).*&page=2$" }).Count | Should -Be 1 }
        }
        It 'reads every page of the roles of a right: the only other role on the second page (must fire): <_>' -ForEach 'Create', 'Write', 'Delete' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            $w.RoleAnswer[$_] = @('sysadmin', 'plain'); $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 2; Roles = @('plain') })
            $w.Paged = "^roleprivilegescollection\?.*$($script:TypePrivilegeId[$_])"
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+1 Entra group team\(s\) hold a role'
        }
        It 'a role that the answer names by <Case> counts for its root and every copy (must fire)' -ForEach @(
            @{ Case = 'its root, held as a copy'; Named = 'other'; Held = 'copy:other' }
            @{ Case = 'a copy, held as the root'; Named = 'copy:other'; Held = 'other' }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; $w.RootRoles.other.Gives = @('Write')
            $w.RoleAnswer.Write = @('sysadmin', 'writer', $Named)
            # A listed role id of each form: the answer's and the holder's.
            $w.People[2].Roles = @($Held); $w.GroupTeams.Add(@{ Id = 'group-1'; Type = 0; Roles = @($Named) })
            $r = Invoke-TypeRun
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match "FAIL\s+the platform's answer and the roles differ for 1 enabled user\(s\)[^\r\n]*0 hold [^\r\n]* by the platform's answer and 1 by the roles"
            @($w.Calls | Where-Object { $_ -match '^roles\(copy:' -and $_ -notmatch '_association' }).Count | Should -Be 0 -Because 'name and template id are read for root roles only'
        }
        It 'the number of requests does not grow with roles that give none of the rights' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            (Invoke-TypeRun).ExitCode | Should -Be 0
            $before = $w.Calls.Count
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'
            foreach ($i in 1..138) { $w.RootRoles["none$i"] = @{ name = "Role $i"; ismanaged = $false; Gives = @('Read') } }
            (Invoke-TypeRun).ExitCode | Should -Be 0
            $w.Calls.Count | Should -Be $before
            @($w.Calls | Where-Object { $_ -match '^roles\((none\d+|plain)\)' }).Count | Should -Be 0
        }
        It 'no other target asks it' {
            $w = Reset-World 'IpRightBaseDates' 'Locked'; $w.People[2].Types = @('Write'); $w.FailRead = "ipfilingtype_ref|$($script:TypePrivilegeId.Values -join '|')"
            $r = Invoke-Script 'IpRightBaseDates' @{ Verify = $true }
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Not -Match 'sprk_ipfilingtype_ref'
        }
    }

    Context 'the filing type and the parent: the rights with another filing date than the right it comes from are counted' {
        BeforeAll {
            $script:Count = { param($n) "INFO\s+$n right\(s\) hold another filing date than the PCT application or European patent above them, or none while that one has a date" }
            $script:AddRights = { param($w)
                foreach ($r in @(
                        @{ Id = 'r-pct'; Type = 'type-pct'; Date = '2024-03-01' }, @{ Id = 'r-ep'; Type = 'type-ep'; Date = '2023-05-02' }, @{ Id = 'r-bare'; Type = 'type-pct'; Date = $null }
                        @{ Id = 'r-same'; Type = 'type-national'; Parent = 'r-pct'; Date = '2024-03-01' }, @{ Id = 'r-other'; Type = 'type-national'; Parent = 'r-pct'; Date = '2024-03-02' }
                        @{ Id = 'r-none'; Type = 'type-validation'; Parent = 'r-ep'; Date = $null }, @{ Id = 'r-undated'; Type = 'type-national'; Parent = 'r-bare'; Date = '2024-01-01' }
                        @{ Id = 'r-wrongparent'; Type = 'type-validation'; Parent = 'r-pct'; Date = '2024-07-07' }, @{ Id = 'r-ownroute'; Type = 'type-ep'; Parent = 'r-pct'; Date = '2024-08-08' }
                        @{ Id = 'r-notype'; Type = $null; Parent = 'r-pct'; Date = '2024-09-09' })) { $w.Rights.Add($r) }
            }
        }
        It 'the dry run and -Verify say the number, and neither fails on it: <State>' -ForEach @(@{ State = 'Before'; Extra = @{} }, @{ State = 'Locked'; Extra = @{ Verify = $true } }) {
            $w = Reset-World 'IpRightTypeAndParent' $State
            (Invoke-Script 'IpRightTypeAndParent' $Extra).Output | Should -Match (& $script:Count 0)
            & $script:AddRights $w
            $r = Invoke-Script 'IpRightTypeAndParent' $Extra
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match (& $script:Count 2)
            $r.Output | Should -Not -Match 'r-(other|none|pct|ep)|2024-|type-' -Because 'a number, and nothing about a right'
            $w.Writes.Count | Should -Be 0
        }
        It 'reads every page of the rights (must fire)' {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $script:AddRights $w; $w.Rights.Add(@{ Id = 'r-last'; Type = 'type-national'; Parent = 'r-pct'; Date = '2020-01-01' }); $w.Paged = '^sprk_iprights\?'
            (Invoke-Script 'IpRightTypeAndParent' @{ Verify = $true }).Output | Should -Match (& $script:Count 3)
        }
        It 'an answer that cannot be read is said, never 0: <Case> (must fire)' -ForEach @(
            @{ Case = 'the rights'; Change = { param($w) $w.FailRead = '^sprk_iprights\?' } }
            @{ Case = 'the rights without a list'; Change = { param($w) $w.NoList = '^sprk_iprights\?' } }
            @{ Case = 'the second page of the rights'; Change = { param($w) $w.Paged = '^sprk_iprights\?'; $w.FailRead = '^sprk_iprights\?.*&page=2$' } }
            @{ Case = 'the filing types'; Change = { param($w) $w.FailRead = '^sprk_ipfilingtype_refs\?' } }
            @{ Case = 'a filing type that a right names'; Change = { param($w) $w.FilingTypes = @($w.FilingTypes | Where-Object { $_.sprk_ipfilingtype_refid -ne 'type-national' }) } }
            @{ Case = 'the filing type of a parent'; Change = { param($w) $w.FilingTypes = @($w.FilingTypes | Where-Object { $_.sprk_ipfilingtype_refid -ne 'type-pct' }) } }
            @{ Case = 'a parent that a right names'; Change = { param($w) $w.Rights.RemoveAt(0) } }
        ) {
            $w = Reset-World 'IpRightTypeAndParent' 'Locked'; & $script:AddRights $w; & $Change $w
            $r = Invoke-Script 'IpRightTypeAndParent' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+NOT COUNTED: [^\r\n]* could not be read\. That is not 0'
            $r.Output | Should -Match 'FAIL \(1\):'
            $r.Output | Should -Not -Match '\d+ right\(s\) hold another filing date'
            $w.BffAdmin = 'Direct'
            $r = Invoke-Script 'IpRightTypeAndParent'
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+NOT COUNTED: '
        }
        It 'no other target counts' {
            foreach ($t in 'IpRightBaseDates', 'IpRightStatus') {
                $w = Reset-World $t 'Locked'; $w.FailRead = '^sprk_iprights\?|^sprk_ipfilingtype_refs\?'
                $r = Invoke-Script $t @{ Verify = $true }
                $r.ExitCode | Should -Be 0
                $r.Output | Should -Not -Match 'NOT COUNTED|another filing date'
            }
        }
    }

    Context 'the Ontology writer''s own profile: <Right>' -ForEach @{ Right = 'IpRightStatus' }, @{ Right = 'IpRightLastChangedBy' } {
        It 'refuses -Apply and fails -Verify when <Case> (must fire)' -ForEach @(
            @{ Case = 'it is missing'; Change = { param($w) $w.ProfileCount.Ontology = 0 }; Pattern = 'FAIL\s+\(p1\) 0 profile\(s\) named ''Spaarke Ontology Writer IP Right Writers''' }
            @{ Case = 'there are two'; Change = { param($w) $w.ProfileCount.Ontology = 2 }; Pattern = 'FAIL\s+\(p1\) 2 profile\(s\) named ''Spaarke Ontology Writer IP Right Writers''' }
            @{ Case = 'it has another id'; Change = { param($w) $w.OntologyProfileId = '00000000-0000-4000-8000-000000000039' }; Pattern = 'FAIL\s+\(p1\) profile ''Spaarke Ontology Writer IP Right Writers'' does not have the fixed id' }
            @{ Case = 'the Ontology writer is not a member'; Change = { param($w) $w.OntologyUsers = @() }; Pattern = 'FAIL\s+\(p3\) the Ontology writer does not hold ''Spaarke Ontology Writer IP Right Writers''' }
            @{ Case = 'another user is a member'; Change = { param($w) $w.OntologyUsers += $w.Stranger }; Pattern = 'FAIL\s+\(p3\) 1 other user\(s\) and 0 team\(s\) hold ''Spaarke Ontology' }
            @{ Case = 'the BFF is a member'; Change = { param($w) $w.OntologyUsers += $w.Bff }; Pattern = 'FAIL\s+\(p3\) 1 other user\(s\) and 0 team\(s\) hold ''Spaarke Ontology' }
            @{ Case = 'a team is a member'; Change = { param($w) $w.OntologyTeams = @($w.UnitTeam) }; Pattern = 'FAIL\s+\(p3\) 0 other user\(s\) and 1 team\(s\) hold ''Spaarke Ontology' }
            @{ Case = 'it holds another column'; Change = { param($w) $w.Perms["$($w.OntologyProfileId)|sprk_ipright.sprk_st27state"] = @{ canread = 4; cancreate = 0; canupdate = 4 } }; Pattern = 'FAIL\s+\(p3\) .* holds read=4 create=0 update=4 on sprk_ipright\.sprk_st27state' }
            @{ Case = 'it holds a column of another table'; Change = { param($w) $w.Perms["$($w.OntologyProfileId)|sprk_ipfamily.sprk_lifecycle"] = @{ canread = 4; cancreate = 0; canupdate = 0 } }; Pattern = 'FAIL\s+\(p3\) .* on sprk_ipfamily\.sprk_lifecycle' }
            @{ Case = 'it holds Create on one of its columns'; Change = { param($w) foreach ($c in 'sprk_stageid', 'sprk_keychangebyid') { $w.Perms["$($w.OntologyProfileId)|sprk_ipright.$c"] = @{ canread = 4; cancreate = 4; canupdate = 4 } } }; Pattern = 'FAIL\s+\(p3\) .* holds read=4 create=4 update=4 on sprk_ipright\.sprk_stageid' }
            @{ Case = 'a row beyond its columns is on the second page'; Change = { param($w) foreach ($c in 'sprk_st27state', 'sprk_st27stage') { $w.Perms["$($w.OntologyProfileId)|sprk_ipright.$c"] = @{ canread = 4; cancreate = 0; canupdate = 4 } }; $w.Paged = '_fieldsecurityprofileid_value eq [0-9a-f-]+(&page=2)?$' }; Pattern = '(?s)(?=.*FAIL\s+\(p3\) [^\n]* on sprk_ipright\.sprk_st27state)(?=.*FAIL\s+\(p3\) [^\n]* on sprk_ipright\.sprk_st27stage)' }
        ) {
            $w = Reset-World $Right 'Before'; & $Change $w
            Assert-Refused (Invoke-Apply $Right) $Pattern
            $w = Reset-World $Right 'Locked'; & $Change $w
            $r = Invoke-Script $Right @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
        }
        It 'rows of the other of the two targets are accepted, before and after this one is applied (must not fire)' {
            foreach ($state in 'Before', 'Locked') {
                $w = Reset-World $Right $state
                foreach ($p in $script:OntologyPairs) { if ($state -eq 'Locked' -or $p -notin $w.Pairs) { $w.Perms["$($script:OntologyProfileId)|$p"] = @{ canread = 4; cancreate = 0; canupdate = 4 } } }
                $r = if ($state -eq 'Before') { Invoke-Apply $Right } else { Invoke-Script $Right @{ Verify = $true } }
                $r.Output | Should -Match 'PASS: '
                $r.ExitCode | Should -Be 0
            }
        }
        It '-Verify fails while its row on a column of the target is missing (must fire)' {
            $w = Reset-World $Right 'Locked'; $w.Perms.Remove("$($script:OntologyProfileId)|$($w.Pairs[0])")
            $r = Invoke-Script $Right @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match ('MISSING\s+Spaarke Ontology Writer IP Right Writers on ' + [regex]::Escape($w.Pairs[0]))
        }
        It 'a failed grant to it makes the column unsecured again, as for the other two profiles' {
            $w = Reset-World $Right 'Before'; $w.FailGrantTo = $script:OntologyProfileId
            $r = Invoke-Apply $Right
            $r.Error | Should -Match 'grant refused'
            $r.Output | Should -Match ('REVERTED ' + [regex]::Escape($w.Pairs[0]) + ' is NOT field-secured again')
            @($w.Secured.Values | Where-Object { $_ }).Count | Should -Be 0
        }
    }
    It 'the Ontology writer''s profile is no accepted writer of the other five targets: <_> (must fire)' -ForEach 'IpRenewalRow', 'IpRenewalInstruction', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily' {
        $w = Reset-World $_ 'Before'; $w.ProfileCount.Ontology = 0
        (Invoke-Apply $_).ExitCode | Should -Be 0
        $w = Reset-World $_ 'Before'; $w.Perms["$($script:OntologyProfileId)|$($w.Pairs[-1])"] = @{ canread = 4; cancreate = 0; canupdate = 4 }
        Assert-Refused (Invoke-Apply $_) "FAIL\s+\(p11\) profile 'Spaarke Ontology Writer IP Right Writers' already grants"
    }

    Context 'what must be there first' {
        It '-Apply refuses when <Case> (must fire)' -ForEach @(
            @{ Case = 'the reader profile is missing'; Change = { param($w) $w.ProfileCount.Reader = 0 }; Pattern = 'FAIL\s+\(p1\) 0 profile\(s\) named ''Spaarke BFF-Managed Field Readers''' }
            @{ Case = 'there are two writer profiles'; Change = { param($w) $w.ProfileCount.Writer = 2 }; Pattern = 'FAIL\s+\(p1\) 2 profile\(s\) named ''Spaarke BFF-Managed Field Writers''' }
            @{ Case = 'the solution is not there'; Change = { param($w) $w.NoSolution = $true }; Pattern = 'FAIL\s+\(p1\) solution ''SpaarkeMaster'' not found' }
            @{ Case = 'the writer profile is outside the solution'; Change = { param($w) $w.OutsideSolution = @($w.Writer) }; Pattern = 'FAIL\s+\(p1\) ''Spaarke BFF-Managed Field Writers'' is not in SpaarkeMaster' }
            @{ Case = 'the table is outside the solution'; Change = { param($w) $w.OutsideSolution = @('sprk_ipright') }; Pattern = 'FAIL\s+\(p6\) sprk_ipright is not a component of SpaarkeMaster' }
            @{ Case = 'the table is there without its subcomponents'; Change = { param($w) $w.TableBehavior['sprk_ipright'] = 1 }; Pattern = 'FAIL\s+\(p6\) sprk_ipright is in SpaarkeMaster without rootcomponentbehavior 0' }
            @{ Case = 'a column is not there'; Change = { param($w) $w.Missing = @('sprk_ipright.sprk_stageid') }; Pattern = 'FAIL\s+\(p7\) sprk_ipright\.sprk_stageid does not exist' }
            @{ Case = 'a column''s security cannot be read'; Change = { param($w) $w.Unreadable = @('sprk_ipright.sprk_stageid') }; Pattern = 'FAIL\s+\(p7\) read refused' }
            @{ Case = 'a column''s security answers empty'; Change = { param($w) $w.Empty = @('sprk_ipright.sprk_stageid') }; Pattern = 'FAIL\s+\(p7\) whether sprk_ipright\.sprk_stageid is field-secured could not be read' }
            @{ Case = 'the BFF is not System Administrator and not stopped'; Change = { param($w) $w.BffAdmin = '' }; Pattern = 'FAIL\s+\(p10\) 0 of 1 BFF application user\(s\) hold System Administrator' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; & $Change $w
            Assert-Refused (Invoke-Apply 'IpRightStatus') $Pattern
        }
        It '(p10) for every target: refused without the role or the switch, accepted with the switch, or with the role through a team; <_>' -ForEach 'IpRenewalRow', 'IpRenewalInstruction', 'IpRightStatus', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily', 'IpRightLastChangedBy' {
            $w = Reset-World $_ 'Before'; $w.BffAdmin = ''
            Assert-Refused (Invoke-Apply $_) 'FAIL\s+\(p10\)'
            (Invoke-Script $_).Output | Should -Match 'INFO\s+\(p10\) 0 of 1'
            $w = Reset-World $_ 'Before'; $w.BffAdmin = ''; $w.AllowWrites = $true
            $r = Invoke-Script $_ @{ Apply = $true; BffStoppedDuringApply = $true; $script:Switches[$_] = $true }
            $r.Output | Should -Match 'OK\s+\(p10\) .*the operator states that the BFF is stopped while -Apply runs'
            $r.ExitCode | Should -Be 0
            $w = Reset-World $_ 'Before'; $w.BffAdmin = 'Team'
            $r = Invoke-Apply $_
            $r.Output | Should -Match 'OK\s+\(p10\) 1 of 1 BFF application user\(s\) hold System Administrator'
            $r.ExitCode | Should -Be 0
        }
        It '(p10) a BFF application user is no System Administrator by <Case> (must fire)' -ForEach @(
            @{ Case = 'the name with another template id'; Change = { param($w) $w.RootRoles.namedadmin._roletemplateid_value = '236750cd-45ae-4939-ab12-b24b920ced93'; $w.People[0].Roles = @('namedadmin') } }
            @{ Case = 'the name with another template id, through a team'; Change = { param($w) $w.RootRoles.namedadmin._roletemplateid_value = '236750cd-45ae-4939-ab12-b24b920ced93'; $w.People[0].TeamRoles = @('namedadmin') } }
            @{ Case = 'the copy of a role whose root role is not in the answer'; Change = { param($w) $w.People[0].Roles = @('copy:sysadmin'); $w.Unlisted = @('sysadmin') } }
            @{ Case = 'a role without its root role'; Change = { param($w) $w.People[0].Roles = @('rootless') } }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.BffAdmin = ''; & $Change $w
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p10\) 0 of 1 BFF application user\(s\) hold System Administrator'
        }
        It '(p10) while the root roles cannot be read, nobody holds System Administrator (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.FailRead = '^roles\?.*_roletemplateid_value$'
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p10\) 0 of 1 BFF application user\(s\) hold System Administrator \(which roles are System Administrator could not be read, so no user counts as one\)'
        }
        It '(p10) the list of roles is answered without a list: nobody holds System Administrator, and the line says why (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.NoList = '^roles\?.*_roletemplateid_value$'
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p10\) 0 of 1 BFF application user\(s\) hold System Administrator \(which roles'
        }
        It '(p10) the line gives no such reason when the roles were read (must not fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.BffAdmin = ''
            $r = Invoke-Apply 'IpRightStatus'
            $r.Output | Should -Match 'FAIL\s+\(p10\) 0 of 1'
            $r.Output | Should -Not -Match 'which roles are System Administrator could not be read'
        }
        It '(p10) System Administrator is found on every page: <Case> (must not fire)' -ForEach @(
            @{ Case = 'the role on the second page of the roles'; Roles = @('plain', 'copy:sysadmin'); TeamRoles = @(); Paged = '^roles\?.*_roletemplateid_value$' }
            @{ Case = 'the team on the second page of the user''s teams'; Roles = @(); TeamRoles = @('plain', 'sysadmin'); Paged = '^systemusers\([0-9a-f-]+\)/teammembership_association' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.BffAdmin = ''; $w.People[0].Roles = $Roles; $w.People[0].TeamRoles = $TeamRoles; $w.Paged = $Paged
            $r = Invoke-Apply 'IpRightStatus'
            @($w.Calls | Where-Object { $_ -match '&page=2$' -and $_ -match $Paged.TrimEnd('$') }).Count | Should -BeGreaterThan 0
            $r.Output | Should -Match 'OK\s+\(p10\) 1 of 1 BFF application user\(s\) hold System Administrator'
            $r.ExitCode | Should -Be 0
        }
        It '(p10) a BFF application user is a System Administrator by the template id of the root role, whatever its name: <_> (must not fire)' -ForEach 'sysadmin', 'copy:sysadmin' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.BffAdmin = ''; $w.People[0].Roles = @('plain', $_); $w.Paged = '^systemusers\([0-9a-f-]+\)/systemuserroles_association'
            $w.RootRoles.sysadmin.name | Should -Not -Be 'System Administrator'
            $r = Invoke-Apply 'IpRightStatus'
            $r.Output | Should -Match 'OK\s+\(p10\) 1 of 1 BFF application user\(s\) hold System Administrator'
            $r.ExitCode | Should -Be 0
        }
        It 'an empty answer about a column''s security fails -Verify and -Revert; it never counts as not secured (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.Empty = @('sprk_ipright.sprk_stageid')
            $r = Invoke-Script 'IpRightStatus' @{ Verify = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_stageid was left as it is: whether .* could not be read'
            $r.Output | Should -Match 'FAIL\s+Read is not proved for one column'
            $r.Output | Should -Not -Match 'sprk_stageid is NOT field-secured'
            $w.AllowWrites = $true
            $r = Invoke-Script 'IpRightStatus' @{ Revert = $true; Apply = $true }
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match 'FAIL\s+sprk_ipright\.sprk_stageid could not be reverted'
        }
    }

    Context 'a step that fails' {
        It 'a failed grant leaves its column unsecured, and the run stops' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.FailGrant = 'sprk_ipright.sprk_lifecycle'
            $r = Invoke-Apply 'IpRightStatus'
            $r.Error | Should -Match 'grant refused'
            $r.Output | Should -Match 'REVERTED sprk_ipright\.sprk_lifecycle is NOT field-secured again'
            $r.Output | Should -Match 'STOPPED\. The columns that this run reported as DONE stay secured with their grants'
            $w.Secured['sprk_ipright.sprk_lifecycle'] | Should -BeFalse
            $w.Secured['sprk_ipright.sprk_stageid'] | Should -BeFalse
            $w.Secured['sprk_ipright.sprk_closedreasonid'] | Should -BeTrue
        }
        It 'a secure write that was applied but whose answer was lost is rolled back (F1)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Put['sprk_ipright.sprk_closedreasonid|True'] = 'LostAnswer'
            $r = Invoke-Apply 'IpRightStatus'
            $r.Error | Should -Match 'the answer was lost'
            $r.Output | Should -Match 'REVERTED sprk_ipright\.sprk_closedreasonid is NOT field-secured again'
            @($w.Secured.Values | Where-Object { $_ }).Count | Should -Be 0
        }
        It 'the recovery message names the column and both ways out when the rollback fails too: <Case>' -ForEach @(
            @{ Case = 'the write answer was lost'; Change = { param($w) $w.Put['sprk_ipright.sprk_closedreasonid|True'] = 'LostAnswer'; $w.Put['sprk_ipright.sprk_closedreasonid|False'] = 'Refused' } }
            @{ Case = 'a grant failed'; Change = { param($w) $w.FailGrant = 'sprk_ipright.sprk_closedreasonid'; $w.Put['sprk_ipright.sprk_closedreasonid|False'] = 'Refused' } }
            @{ Case = 'the rollback was accepted and not applied'; Change = { param($w) $w.FailGrant = 'sprk_ipright.sprk_closedreasonid'; $w.Put['sprk_ipright.sprk_closedreasonid|False'] = 'Ignored' } }
            @{ Case = 'the read after the rollback answers empty'; Change = { param($w) $w.FailGrant = 'sprk_ipright.sprk_closedreasonid'; $w.EmptyAfterWrite = @('sprk_ipright.sprk_closedreasonid') } }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; & $Change $w
            $r = Invoke-Apply 'IpRightStatus'
            $r.Error | Should -Not -BeNullOrEmpty
            $r.Output | Should -Match 'RECOVERY REQUIRED NOW . sprk_ipright\.sprk_closedreasonid may be field-secured WITHOUT its reader permission'
            $r.Output | Should -Match 'fix the cause and re-run -Apply'
            $r.Output | Should -Match 'run -Target IpRightStatus -Revert -Apply'
            $r.Output | Should -Not -Match 'REVERTED sprk_ipright'
        }
        It 'a column that still reads as not secured after the lock is not DONE: it is rolled back (<Case>)' -ForEach @(
            @{ Case = 'the write was accepted and not applied'; Change = { param($w) $w.Put['sprk_ipright.sprk_closedreasonid|True'] = 'Ignored' }; Pattern = 'still reads as not field-secured' }
            @{ Case = 'the read answers empty'; Change = { param($w) $w.EmptyAfterWrite = @('sprk_ipright.sprk_closedreasonid') }; Pattern = 'could not be read \(empty answer\)' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; & $Change $w
            $r = Invoke-Apply 'IpRightStatus'
            $r.Error | Should -Match $Pattern
            $r.Output | Should -Not -Match 'DONE\s+sprk_'
            $w.Secured['sprk_ipright.sprk_closedreasonid'] | Should -BeFalse
        }
        It 'a re-run grants what is missing on a column that is already secured, and nothing else; when that fails it says how to recover' {
            foreach ($id in 'Reader', 'Writer', 'OntologyProfileId') {
                $w = Reset-World 'IpRightStatus' 'Locked'; $w.BffAdmin = 'Direct'; $key = "$($w[$id])|sprk_ipright.sprk_lifecycle"; $before = $w.Perms[$key]
                $w.Perms.Remove($key)
                $r = Invoke-Apply 'IpRightStatus'
                $r.ExitCode | Should -Be 0
                @($w.Writes) | Should -Be @('Post fieldpermissions', 'Post PublishXml')
                foreach ($right in 'canread', 'cancreate', 'canupdate') { $w.Perms[$key][$right] | Should -Be $before[$right] }
            }
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.BffAdmin = 'Direct'; $w.Perms.Remove("$($w.Reader)|sprk_ipright.sprk_lifecycle"); $w.FailGrant = 'sprk_ipright.sprk_lifecycle'
            $r = Invoke-Apply 'IpRightStatus'
            $r.Error | Should -Match 'grant refused'
            $r.Output | Should -Match 'RECOVERY REQUIRED NOW . sprk_ipright\.sprk_lifecycle'
        }
        It '-Apply whose publish fails says so and how to finish' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.PublishFails = $true
            $r = Invoke-Apply 'IpRightStatus'
            $r.Error | Should -Match 'publish refused'
            $r.Output | Should -Match 'NOT PUBLISHED: .*re-run -Apply'
            $r.Output | Should -Not -Match 'PASS: '
        }
        It '-Revert -Apply fails, goes on with the other columns, and says to re-run it: <Case> (must fire)' -ForEach @(
            @{ Case = 'the write fails'; Change = { param($w) $w.Put['sprk_ipright.sprk_lifecycle|False'] = 'Refused' }; Pattern = 'FAIL\s+sprk_ipright\.sprk_lifecycle could not be reverted: write refused'; Left = 'sprk_ipright.sprk_lifecycle' }
            @{ Case = 'the write is accepted and not applied'; Change = { param($w) $w.Put['sprk_ipright.sprk_lifecycle|False'] = 'Ignored' }; Pattern = 'FAIL\s+sprk_ipright\.sprk_lifecycle still reads as field-secured'; Left = 'sprk_ipright.sprk_lifecycle' }
            @{ Case = 'the read-back answers empty'; Change = { param($w) $w.EmptyAfterWrite = @('sprk_ipright.sprk_lifecycle') }; Pattern = 'FAIL\s+sprk_ipright\.sprk_lifecycle could not be reverted: whether'; Left = $null }
            @{ Case = 'the publish fails'; Change = { param($w) $w.PublishFails = $true }; Pattern = 'FAIL\s+the publish of sprk_ipright failed: publish refused'; Left = $null }
            @{ Case = 'the Ontology writer''s permission cannot be removed'; Change = { param($w) $w.DeleteFails = $true }; Pattern = 'FAIL\s+sprk_ipright\.sprk_lifecycle is not field-secured, but .* could not be removed: .*delete refused'; Left = $null }
        ) {
            $w = Reset-World 'IpRightStatus' 'Locked'; & $Change $w; $w.AllowWrites = $true
            $r = Invoke-Script 'IpRightStatus' @{ Revert = $true; Apply = $true }
            $r.Error | Should -BeNullOrEmpty
            $r.ExitCode | Should -Be 1
            $r.Output | Should -Match $Pattern
            $r.Output | Should -Match 'REVERT INCOMPLETE \(\d\): fix the cause, then re-run it'
            $r.Output | Should -Not -MatchExactly 'REVERTED: '
            foreach ($p in $w.Pairs) { $w.Secured[$p] | Should -Be ($p -eq $Left) }
            if ($Left) { $w.Perms.ContainsKey("$($script:OntologyProfileId)|$Left") | Should -BeTrue -Because 'a column that is still secured keeps its writers' }
            # Re-run once the cause is gone: it finishes what is left, and publishes.
            $w.Put = @{}; $w.PublishFails = $false; $w.DeleteFails = $false; $w.EmptyAfterWrite = @(); $w.PublishXml = @()
            $r = Invoke-Script 'IpRightStatus' @{ Revert = $true; Apply = $true }
            $r.ExitCode | Should -Be 0
            @($w.Secured.Values | Where-Object { $_ }).Count | Should -Be 0
            @($w.Perms.Keys | Where-Object { $_ -like "$($script:OntologyProfileId)|*" }).Count | Should -Be 0
            $w.PublishXml.Count | Should -Be 1
        }
        It '-Revert finds no row to remove where Dataverse removed the rows with the security, and never touches the other target''s rows' {
            $w = Reset-World 'IpRightStatus' 'Locked'; $w.AllowWrites = $true; $w.RowsGoWithTheSecurity = $true
            $w.Perms["$($script:OntologyProfileId)|sprk_ipright.sprk_keychangebyid"] = @{ canread = 4; cancreate = 0; canupdate = 4 }
            (Invoke-Script 'IpRightStatus' @{ Revert = $true; Apply = $true }).ExitCode | Should -Be 0
            @($w.Writes | Where-Object { $_ -like 'Delete *' }).Count | Should -Be 0
            @($w.Perms.Keys) | Should -Be @("$($script:OntologyProfileId)|sprk_ipright.sprk_keychangebyid")
        }
    }

    Context 'what writes the columns' {
        It 'lists every form, view, flow and web resource; the active flow and the web resources refuse -Apply (must fire)' {
            $build = {
                $w = Reset-World 'IpRightStatus' 'Before'
                $w.WebResources = @(
                    @{ name = 'sprk_page.html'; text = 'await x.updateRecord("sprk_ipright",i,{sprk_lifecycle:1})' }
                    @{ name = 'sprk_ipright_form.js'; text = 'ctx.getAttribute("sprk_stageid").setValue(null)' }
                    @{ name = 'sprk_other.js'; text = 'ctx.getAttribute("sprk_stageid").setValue(null)' }
                )
                $w.FormXml = @{ sprk_ipright = '<form><formLibraries><Library name="sprk_ipright_form.js"/></formLibraries><control id="a" datafieldname="sprk_stageid"/><control id="b" datafieldname="sprk_lifecycle" disabled="true"/></form>' }
                $w.EditableGrid = $true
                $w.Processes = @(
                    @{ workflowid = 'flow-1'; name = 'Maker Name'; category = 5; primaryentity = 'none'; statecode = 1; xaml = ''; clientdata = '{"entityName":"sprk_iprights","item/sprk_StageId@odata.bind":"x"}' }
                    @{ workflowid = 'flow-2'; name = 'Maker Name'; category = 5; primaryentity = 'none'; statecode = 0; xaml = ''; clientdata = '{"entityName":"sprk_iprights","item/sprk_lifecycle":1}' }
                    @{ workflowid = 'flow-3'; name = 'Maker Name'; category = 5; primaryentity = 'none'; statecode = 1; xaml = ''; clientdata = '{"entityName":"sprk_events","item/sprk_lifecycle":1}' }
                )
                $w
            }
            $w = & $build
            $r = Invoke-Script 'IpRightStatus'
            $r.ExitCode | Should -Be 0
            $r.Output | Should -Match 'INFO\s+\(p4\) form form-sprk_ipright on sprk_ipright can edit sprk_stageid;'
            $r.Output | Should -Match 'INFO\s+\(p4\) view view-sprk_ipright on sprk_ipright can edit sprk_closedreasonid, sprk_lifecycle, sprk_stageid;'
            $r.Output | Should -Match 'FAIL\s+\(p4\) active cloud flow flow-1 WRITES sprk_ipright\.sprk_stageid'
            $r.Output | Should -Match 'INFO\s+\(p4\) inactive cloud flow flow-2 WRITES sprk_ipright\.sprk_lifecycle'
            $r.Output | Should -Match "FAIL\s+\(p4\) web resource 'sprk_page\.html' WRITES sprk_ipright"
            $r.Output | Should -Match "FAIL\s+\(p4\) web resource 'sprk_ipright_form\.js' WRITES a column of its form"
            $r.Output | Should -Not -Match 'flow-3|sprk_other\.js'
            $w.Writes.Count | Should -Be 0
            [void](& $build)
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'active cloud flow flow-1'
        }
        It 'a form with the column disabled, a quick view form and a read-only grid are not writers (must not fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'
            $w.FormXml = @{ sprk_ipright = '<form><control id="a" datafieldname="sprk_stageid" disabled="true"/></form>' }
            $r = Invoke-Script 'IpRightStatus'
            $r.Output | Should -Match 'forms on sprk_ipright: 0 of 1 can edit'
            $r.Output | Should -Match 'views on sprk_ipright: 0 of 1 can edit one of the columns \(1 show one'
            $w.FormType = 6; $w.FormXml = @{ sprk_ipright = '<form><control id="a" datafieldname="sprk_stageid"/></form>' }
            (Invoke-Script 'IpRightStatus').Output | Should -Match 'forms on sprk_ipright: 0 of 1 can edit'
        }
        It 'fails when no web resource, or no form, was read: an empty scan proves nothing (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.WebResources = @()
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p4\) no web resource was read'
            $w = Reset-World 'IpRightStatus' 'Before'; $w.NoForms = $true
            Assert-Refused (Invoke-Apply 'IpRightStatus') 'FAIL\s+\(p4\) no form of sprk_ipright was read'
        }
        It 'refuses while <Case> (must fire)' -ForEach @(
            @{ Case = 'an active workflow sets a column'; Process = @{ category = 0; statecode = 1; xaml = '<mxswa:SetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" Value="[v]" />' }; Pattern = 'FAIL\s+\(p4\) active workflow process-1 WRITES sprk_ipright\.sprk_stageid' }
            @{ Case = 'an active business rule sets a column'; Process = @{ category = 2; statecode = 1; xaml = '<mcwb:SetAttributeValue Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" />' }; Pattern = 'FAIL\s+\(p4\) active business rule process-1 WRITES sprk_ipright\.sprk_stageid' }
            @{ Case = 'an active business rule sets a default'; Process = @{ category = 2; statecode = 1; xaml = '<mcwb:SetDefaultValue ControlId="sprk_stageid" />' }; Pattern = 'FAIL\s+\(p4\) active business rule process-1 WRITES sprk_ipright\.sprk_stageid' }
            @{ Case = 'an active workflow has no definition'; Process = @{ category = 0; statecode = 1; xaml = '' }; Pattern = 'FAIL\s+\(p4\) active workflow process-1 was read without a definition' }
            @{ Case = 'an active cloud flow has no client data'; Process = @{ category = 5; statecode = 1; xaml = '<x/>' }; Pattern = 'FAIL\s+\(p4\) active cloud flow process-1 was read without a definition' }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Processes = @(@{ workflowid = 'process-1'; name = 'Maker Name'; primaryentity = 'sprk_ipright'; clientdata = '' } + $Process)
            Assert-Refused (Invoke-Apply 'IpRightStatus') $Pattern
        }
        It 'an inactive process without a definition does not refuse; a web resource without content does' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Processes = @(@{ workflowid = 'process-1'; category = 0; statecode = 0; primaryentity = 'sprk_ipright'; xaml = ''; clientdata = '' })
            (Invoke-Apply 'IpRightStatus').ExitCode | Should -Be 0
            $w = Reset-World 'IpRightStatus' 'Before'; $w.WebResources += @{ name = 'sprk_empty.js'; text = $null }
            Assert-Refused (Invoke-Apply 'IpRightStatus') "FAIL\s+\(p4\) web resource 'sprk_empty\.js' was read without content"
        }
        It 'accepts the one managed Microsoft file whose stored content is empty' {
            $w = Reset-World 'IpRightStatus' 'Before'
            $w.WebResources += @{ name = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/browserPreivewFrame.html'; text = ''; managed = $true }
            $run = Invoke-Apply 'IpRightStatus'
            $run.ExitCode | Should -Be 0
            $run.Output | Should -Match 'INFO\s+\(p4\) web resource .+browserPreivewFrame\.html. is a managed Microsoft file with empty content'
        }
        It 'refuses an empty web resource when <Case> (must fire)' -ForEach @(
            @{ Case = 'the Microsoft file is not managed'; Resource = @{ name = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/browserPreivewFrame.html'; text = ''; managed = $false } }
            @{ Case = 'the Microsoft file was read without a content value'; Resource = @{ name = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/browserPreivewFrame.html'; text = $null; managed = $true } }
            @{ Case = 'its name differs only in case'; Resource = @{ name = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/BrowserPreivewFrame.html'; text = ''; managed = $true } }
            @{ Case = 'it is another file of the same control'; Resource = @{ name = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/other.html'; text = ''; managed = $true } }
            @{ Case = 'it is any other managed file'; Resource = @{ name = 'msdyn_empty.js'; text = ''; managed = $true } }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.WebResources += $Resource
            Assert-Refused (Invoke-Apply 'IpRightStatus') "FAIL\s+\(p4\) web resource '$([regex]::Escape($Resource.name))' was read without content"
        }
        It 'the Microsoft file is scanned like any other when it has content (must fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'
            $w.WebResources += @{ name = 'cc_MscrmControls.KbEditorControl.KbEditorControl/libs/Preview/browserPreivewFrame.html'; text = 'await x.updateRecord("sprk_ipright",i,{sprk_lifecycle:1})'; managed = $true }
            Assert-Refused (Invoke-Apply 'IpRightStatus') "browserPreivewFrame\.html' WRITES sprk_ipright"
        }
        It 'reads every page of the <Case> (must fire)' -ForEach @(
            @{ Case = 'web resources'; Paged = '^webresourceset\?'; Change = { param($w) $w.WebResources += @{ name = 'sprk_page.html'; text = 'await x.updateRecord("sprk_ipright",i,{sprk_lifecycle:1})' } }; Pattern = "web resource 'sprk_page\.html' WRITES sprk_ipright" }
            @{ Case = 'processes'; Paged = '^workflows\?'; Change = { param($w) $w.Processes = @(@{ workflowid = 'flow-1'; category = 5; primaryentity = 'none'; statecode = 1; xaml = ''; clientdata = '{"entityName":"sprk_iprights","item/sprk_lifecycle":1}' }) }; Pattern = 'active cloud flow flow-1 WRITES' }
            @{ Case = 'forms'; Paged = '^systemforms\?'; Change = { param($w) $w.WebResources += @{ name = 'sprk_f.js'; text = 'c.getAttribute("sprk_stageid").setValue(null)' }; $w.FormXml = @{ sprk_ipright = '<form><formLibraries><Library name="sprk_f.js"/></formLibraries></form>' } }; Pattern = "web resource 'sprk_f\.js' WRITES a column of its form" }
        ) {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Paged = $Paged; & $Change $w
            Assert-Refused (Invoke-Apply 'IpRightStatus') $Pattern
        }
        It 'a configuration row counts on a table of the target, or on a table that cannot be read, and not on another table' {
            $w = Reset-World 'IpRenewalRow' 'Before'
            $w.Config = @{
                'sprk_fieldmappingrules|sprk_duedate'     = @(@{ _sprk_fieldmappingprofile_value = 'profile-sprk_event' })
                'sprk_emailupdatefields|sprk_duedate'     = @(@{ _sprk_targetentity_value = 'type-sprk_event' })
                'sprk_aitopicregistries|sprk_duedate'     = @(@{ sprk_hostentity = 'sprk_event' })
            }
            $r = Invoke-Script 'IpRenewalRow'
            $r.Output | Should -Match 'OK\s+\(p5\) no field mapping rule'
            $w.Config = @{
                'sprk_fieldmappingrules|sprk_duedate'  = @(@{ _sprk_fieldmappingprofile_value = 'profile-sprk_iprenewal' })
                'sprk_emailupdatefields|sprk_paidon'   = @(@{ _sprk_targetentity_value = $null })
                'sprk_aitopicregistries|sprk_decision' = @(@{ sprk_hostentity = 'sprk_iprenewal' })
            }
            $r = Invoke-Apply 'IpRenewalRow'
            Assert-Refused $r 'FAIL\s+\(p5\) 1 field mapping rule\(s\) target sprk_iprenewal\.sprk_duedate'
            $r.Output | Should -Match 'FAIL\s+\(p5\) 1 email update field\(s\) target sprk_paidon on a table that could not be read'
            $r.Output | Should -Match 'FAIL\s+\(p5\) 1 AI topic registry row\(s\) target sprk_iprenewal\.sprk_decision'
        }
    }

    Context 'a failed call is reported by its step, table, column and HTTP status code, and by nothing else of its error' {
        It '<Case>' -ForEach @(
            @{ Case = 'a grant on a column that this run secured'; State = 'Before'; Mode = 'Apply'; Change = { param($w) $w.HttpFail['^Post fieldpermissions$'] = 403 }
                Says = 'FAIL\s+securing sprk_ipright\.sprk_closedreasonid or granting its profiles failed: HTTP 403', 'REVERTED sprk_ipright\.sprk_closedreasonid'
                Throws = 'securing or granting sprk_ipright\.sprk_closedreasonid failed: HTTP 403' }
            @{ Case = 'the securing write and then the rollback'; State = 'Before'; Mode = 'Apply'; Change = { param($w) $w.Put['sprk_ipright.sprk_closedreasonid|True'] = 412; $w.Put['sprk_ipright.sprk_closedreasonid|False'] = 423 }
                Says = 'failed: HTTP 412', 'RECOVERY REQUIRED NOW . sprk_ipright\.sprk_closedreasonid', 'Cause: securing or granting failed \(HTTP 412\) AND the revert failed \(HTTP 423\)'
                Throws = 'securing or granting sprk_ipright\.sprk_closedreasonid failed: HTTP 412' }
            @{ Case = 'the publish inside the rollback'; State = 'Before'; Mode = 'Apply'; Change = { param($w) $w.HttpFail['^Post fieldpermissions$'] = 403; $w.HttpFail['^Post PublishXml$'] = 502 }
                Says = 'Cause: securing or granting failed \(HTTP 403\) AND the revert failed \(HTTP 502\)'
                Throws = 'securing or granting sprk_ipright\.sprk_closedreasonid failed: HTTP 403' }
            @{ Case = 'a missing grant on an already secured column'; State = 'Locked'; Mode = 'Apply'; Change = { param($w) $w.BffAdmin = 'Direct'; $w.Perms.Remove("$($w.Reader)|sprk_ipright.sprk_lifecycle"); $w.HttpFail['^Post fieldpermissions$'] = 409 }
                Says = 'RECOVERY REQUIRED NOW . sprk_ipright\.sprk_lifecycle', 'Cause: granting a missing profile permission on the already-secured column failed: HTTP 409'
                Throws = 'granting the profiles of sprk_ipright\.sprk_lifecycle failed: HTTP 409' }
            @{ Case = 'the read of a permission row'; State = 'Locked'; Mode = 'Verify'; Change = { param($w) $w.HttpFail['^Get fieldpermissions\?.*_value eq [0-9a-f-]+ and entityname'] = 429 }
                Throws = 'field security of sprk_ipright\.sprk_closedreasonid failed: HTTP 429' }
            @{ Case = 'the read of who else writes a column'; State = 'Locked'; Mode = 'Verify'; Change = { param($w) $w.HttpFail['^Get fieldpermissions\?.*expand=fieldsecurityprofileid'] = 500 }
                Throws = 'field security of sprk_ipright\.sprk_closedreasonid failed: HTTP 500' }
            @{ Case = 'the same read before the first write'; State = 'Before'; Mode = 'Apply'; Change = { param($w) $w.HttpFail['^Get fieldpermissions\?.*expand=fieldsecurityprofileid'] = 500 }
                Throws = 'reading who else writes sprk_ipright\.sprk_closedreasonid failed: HTTP 500' }
            @{ Case = 'the read of a column''s security'; State = 'Locked'; Mode = 'Verify'; Change = { param($w) $w.HttpFail["^Get EntityDefinitions.*'sprk_stageid'\)\?.*IsSecured"] = 503 }
                Says = '\(p7\) reading sprk_ipright\.sprk_stageid failed: HTTP 503', 'sprk_ipright\.sprk_stageid was left as it is: HTTP 503', 'Read is not proved for one column: reading sprk_ipright\.sprk_stageid failed: HTTP 503'; Code = 1 }
            @{ Case = 'the read of a column''s security in -Revert'; State = 'Locked'; Mode = 'Revert'; Change = { param($w) $w.HttpFail["^Get EntityDefinitions.*'sprk_stageid'\)\?.*IsSecured"] = 503 }
                Says = 'FAIL\s+sprk_ipright\.sprk_stageid could not be reverted: HTTP 503'; Code = 1 }
            @{ Case = 'the write of -Revert'; State = 'Locked'; Mode = 'Revert'; Change = { param($w) $w.Put['sprk_ipright.sprk_lifecycle|False'] = 400 }
                Says = 'FAIL\s+sprk_ipright\.sprk_lifecycle could not be reverted: HTTP 400'; Code = 1 }
            @{ Case = 'the removal of a permission in -Revert'; State = 'Locked'; Mode = 'Revert'; Change = { param($w) $w.HttpFail['^Delete fieldpermissions'] = 403 }
                Says = 'could not be removed: the permission is still there\. HTTP 403'; Code = 1 }
            @{ Case = 'the publish of -Revert'; State = 'Locked'; Mode = 'Revert'; Change = { param($w) $w.HttpFail['^Post PublishXml$'] = 502 }
                Says = 'FAIL\s+the publish of sprk_ipright failed: HTTP 502'; Code = 1 }
            @{ Case = 'the publish of -Apply'; State = 'Before'; Mode = 'Apply'; Change = { param($w) $w.HttpFail['^Post PublishXml$'] = 502 }
                Says = 'NOT PUBLISHED'; Throws = 'the publish of sprk_ipright failed: HTTP 502' }
            @{ Case = 'the first read of the run'; State = 'Before'; Mode = 'DryRun'; Change = { param($w) $w.HttpFail['^Get organizations'] = 401 }
                Throws = 'reading the environment failed: HTTP 401' }
            @{ Case = 'a read of the preconditions'; State = 'Before'; Mode = 'DryRun'; Change = { param($w) $w.HttpFail['^Get teams\?'] = 401 }
                Throws = 'reading the preconditions failed: HTTP 401' }
            @{ Case = 'a call that gets no answer'; State = 'Before'; Mode = 'DryRun'; Change = { param($w) $w.HttpFail['^Get teams\?'] = 0 }
                Throws = 'reading the preconditions failed: no HTTP status' }
            @{ Case = 'the read of the System Administrator holders'; State = 'Before'; Mode = 'DryRun'; Change = { param($w) $w.HttpFail['^Get roles\?.*_roletemplateid_value'] = 403 }
                Throws = 'reading the System Administrator role holders failed: HTTP 403' }
        ) {
            $w = Reset-World 'IpRightStatus' $State; & $Change $w; $w.AllowWrites = $Mode -in 'Apply', 'Revert'
            $extra = switch ($Mode) {
                'Apply' { @{ Apply = $true; BffStageChangeWritesAsApp = $true } }
                'Verify' { @{ Verify = $true } }
                'Revert' { @{ Revert = $true; Apply = $true } }
                'DryRun' { @{} }
            }
            $r = Invoke-Script 'IpRightStatus' $extra
            foreach ($s in $script:Secrets) { "$($r.Output) $($r.Error)" | Should -Not -Match ([regex]::Escape($s)) }
            foreach ($pattern in @($Says | Where-Object { $_ })) { $r.Output | Should -Match $pattern }
            if ($Throws) { $r.ExitCode | Should -Be -1; $r.Error | Should -Match $Throws }
            else { $r.Error | Should -BeNullOrEmpty; $r.ExitCode | Should -Be $Code }
        }
        It 'a column whose first read ends with status <Status> is reported as <Says>' -ForEach @(
            @{ Status = 404; Says = 'does not exist in this environment' }
            @{ Status = 403; Says = 'could not be read \(HTTP 403\)' }
            @{ Status = 503; Says = 'could not be read \(HTTP 503\)' }
            @{ Status = 0; Says = 'could not be read \(no answer\)' }
        ) {
            foreach ($mode in 'Apply', 'Verify') {
                $w = Reset-World 'IpRightStatus' $(if ($mode -eq 'Apply') { 'Before' } else { 'Locked' })
                $w.HttpFail["^Get EntityDefinitions.*'sprk_stageid'\)\?\`$select=LogicalName`$"] = $Status
                $r = if ($mode -eq 'Apply') { Invoke-Apply 'IpRightStatus' } else { Invoke-Script 'IpRightStatus' @{ Verify = $true } }
                $r.Output | Should -Match "FAIL\s+\(p7\) sprk_ipright\.sprk_stageid $Says"
                if ($Status -ne 404) { $r.Output | Should -Not -Match 'does not exist' }
                $r.Output | Should -Not -Match 'every column to lock exists'
                foreach ($s in $script:Secrets) { "$($r.Output) $($r.Error)" | Should -Not -Match ([regex]::Escape($s)) }
                $r.ExitCode | Should -Be 1
                $w.Writes.Count | Should -Be 0
            }
        }
        It 'the made-up failure holds the three values that the cases look for' {
            $record = New-CallFailure 403
            foreach ($s in $script:Secrets) { $record.Exception.Message | Should -Match ([regex]::Escape($s)); $record.ErrorDetails.Message | Should -Match ([regex]::Escape($s)) }
        }
        It 'a text that the script writes itself is kept whole, in the output and in what it throws (must not fire)' {
            $w = Reset-World 'IpRightStatus' 'Before'; $w.Put['sprk_ipright.sprk_closedreasonid|True'] = 'Ignored'; $w.Put['sprk_ipright.sprk_closedreasonid|False'] = 423
            $r = Invoke-Apply 'IpRightStatus'
            $own = 'sprk_ipright\.sprk_closedreasonid was secured and granted, but still reads as not field-secured'
            $r.Output | Should -Match "or granting its profiles failed: $own"
            $r.Error | Should -Match "^$own$"
        }
    }

    It 'the engine keeps -Revert and names from the other targets, and names out of the IP targets' {
        $engine = Join-Path $script:RepoRoot 'scripts' 'Set-DocumentPointerFieldSecurity.ps1'
        $common = @{ EnvironmentUrl = 'https://example.crm.dynamics.com'; BffApplicationIds = @($script:BffAppId) }
        { & $engine @common -Target InvoiceFamilyLinks -Revert } | Should -Throw '*apply to the IP targets only*'
        { & $engine @common -Target InvoiceFamilyLinks -BffStoppedDuringApply } | Should -Throw '*apply to the IP targets only*'
        { & $engine @common -Target IpRightStatus -ListSystemAdministrators } | Should -Throw '*never names*'
        { & $engine @common -Target IpRightStatus -Revert -Verify } | Should -Throw '*separate modes*'
    }
}

Describe 'Find-IpColumnWriter.ps1: what a process sets' {
    BeforeAll {
        . (Join-Path $script:RepoRoot 'scripts' 'common' 'Find-IpColumnWriter.ps1')
        $script:IpList = New-IpColumnList -Columns @{ sprk_ipright = @('sprk_stageid') } -EntitySets @{ sprk_ipright = 'sprk_iprights' }
    }
    It 'a form script that sets the column fires; one that sets a column whose name starts the same, or only reads it, does not' {
        [bool](Find-IpFormScriptWrite -Text 'c.getAttribute("sprk_stageid").setValue(null)' -List $script:IpList) | Should -BeTrue
        [bool](Find-IpFormScriptWrite -Text 'c.getAttribute("sprk_stageidold").setValue(null)' -List $script:IpList) | Should -BeFalse
        [bool](Find-IpFormScriptWrite -Text 'var v = c.getAttribute("sprk_stageid").getValue();' -List $script:IpList) | Should -BeFalse
    }
    It '<Case>' -ForEach @(
        @{ Case = 'a classic workflow that sets the column fires'; Category = 0; Primary = 'sprk_event'; Xaml = '<mxswa:SetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" Value="[v]" />'; Data = ''; Want = 1 }
        @{ Case = 'a business rule that sets the column''s value fires'; Category = 2; Primary = 'sprk_ipright'; Xaml = '<mcwb:SetAttributeValue Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" />'; Data = ''; Want = 1 }
        @{ Case = 'a business rule that sets the column''s default fires'; Category = 2; Primary = 'sprk_ipright'; Xaml = '<mcwb:SetDefaultValue ControlId="sprk_stageid" />'; Data = ''; Want = 1 }
        @{ Case = 'a business rule that locks the column does not fire'; Category = 2; Primary = 'sprk_ipright'; Xaml = '<mcwb:SetDisplayMode ControlId="sprk_stageid" IsReadOnly="True" />'; Data = ''; Want = 0 }
        @{ Case = 'a workflow that sets the same column of another table does not fire'; Category = 0; Primary = 'sprk_ipright'; Xaml = '<mxswa:SetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_event" Value="[v]" />'; Data = ''; Want = 0 }
        @{ Case = 'a workflow that reads the column does not fire'; Category = 0; Primary = 'sprk_ipright'; Xaml = '<mxswa:GetEntityProperty Attribute="sprk_stageid" Entity="[e]" EntityName="sprk_ipright" Value="[v]" />'; Data = ''; Want = 0 }
        @{ Case = 'a flow that only filters on the column does not fire'; Category = 5; Primary = 'none'; Xaml = ''; Data = '{"entityName":"sprk_iprights","$filter":"sprk_stageid eq null"}'; Want = 0 }
        @{ Case = 'a flow on a table whose name starts the same does not fire'; Category = 5; Primary = 'none'; Xaml = ''; Data = '{"entityName":"sprk_iprightlinks","item/sprk_stageid":1}'; Want = 0 }
        @{ Case = 'a business process flow with the column on a step is listed'; Category = 4; Primary = 'sprk_ipright'; Xaml = '<Control DataFieldName="sprk_stageid" />'; Data = ''; Want = 1 }
    ) {
        @(Find-IpProcessWrite -Category $Category -PrimaryEntity $Primary -Xaml $Xaml -ClientData $Data -List $script:IpList).Count | Should -Be $Want
    }
}
