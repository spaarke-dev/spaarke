# Pester 5.7.1. Run: Import-Module Pester -RequiredVersion 5.7.1; Invoke-Pester tests/scripts/Deploy-RulesTaskChoiceReasonColumn.Tests.ps1
# Rules Engine R1 task 408b-2: scripts/rules/Deploy-RulesTaskChoiceReasonColumn.ps1 adds sprk_processingjob.sprk_taskchoicereasons. The
# script is written only (the release coordinator applies it), so it is proved here with no environment and no network: the shared module's
# single request function (Invoke-Dv) is replaced inside the module by an in-memory Dataverse, and the real script runs against it.

BeforeAll {
    $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
    $script:ScriptPath = Join-Path $script:RepoRoot 'scripts' 'rules' 'Deploy-RulesTaskChoiceReasonColumn.ps1'
    $script:Text = Get-Content -Raw $script:ScriptPath
    Import-Module (Join-Path $script:RepoRoot 'scripts' 'ebilling' 'EbillingSchema.psm1') -Force
    $script:Module = Get-Module EbillingSchema

    # The in-memory Dataverse. $global:Fake is read by the replaced Invoke-Dv.
    $null = & $script:Module {
        function script:Invoke-Dv {
            param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$ExtraHeaders = @{}, [switch]$NoRetry)
            $f = $global:Fake
            $f.Calls.Add("$Method $Path")
            foreach ($k in @($f.Fail.Keys)) { if ("$Method $Path" -match $k) { throw [System.Exception]::new("API error ($Method $Path) HTTP 400: $($f.Fail[$k])") } }
            if ($Method -eq 'GET') {
                $missing = $false
                if ($Path -match "^EntityDefinitions\(LogicalName='sprk_processingjob'\)\?") { if ($f.HasTable) { return [pscustomobject]@{ LogicalName = 'sprk_processingjob' } }; $missing = $true }
                elseif ($Path -match "^EntityDefinitions\(LogicalName='sprk_processingjob'\)/Attributes\(LogicalName='sprk_taskchoicereasons'\)") {
                    $a = $f.Column
                    if ($a) {
                        return [pscustomobject]@{ LogicalName = 'sprk_taskchoicereasons'; AttributeType = $a.Type; MaxLength = $a.Max; IsSecured = $a.IsSecured
                            IsAuditEnabled = [pscustomobject]@{ Value = $a.IsAuditEnabled }; MetadataId = $(if (-not $f.NoMetadataId) { 'column-id' }) }
                    }
                    $missing = $true
                }
                if ($missing) { $e = [System.Exception]::new("API error (GET $Path) HTTP 404: does not exist"); $e.Data['Status'] = 404; throw $e }
                if ($Path -match "^fieldsecurityprofiles\?.*name eq '(?<n>[^']+)'") { return [pscustomobject]@{ value = @($f.Profiles | Where-Object { $_.name -eq $Matches.n }) } }
                if ($Path -match "^fieldsecurityprofiles\($($f.WriterId)\)/systemuserprofiles_association") { return [pscustomobject]@{ value = @($f.UserMembers) } }
                if ($Path -match "^fieldsecurityprofiles\($($f.WriterId)\)/teamprofiles_association") { return [pscustomobject]@{ value = @($f.TeamMembers) } }
                if ($Path -match "^fieldpermissions\?.*entityname eq 'sprk_processingjob' and attributelogicalname eq 'sprk_taskchoicereasons'$") { return [pscustomobject]@{ value = @($f.Permissions) } }
                if ($Path -match '^principalobjectattributeaccessset\?.*\$filter=attributeid eq column-id$') { return [pscustomobject]@{ value = @($f.Shares) } }
                throw "fake: unexpected GET $Path"
            }
            if ($Method -ne 'POST') { throw "fake: unexpected $Method $Path" }
            if ($Path -eq "EntityDefinitions(LogicalName='sprk_processingjob')/Attributes") {
                $f.CreateBody = $Body
                # IsSecured and the auditing count only when the create request itself carries them. CreatesUnsecured: a platform that drops the first.
                $f.Column = @{ Type = ($Body.'@odata.type' -replace '^Microsoft\.Dynamics\.CRM\.(\w+)AttributeMetadata$', '$1'); Max = $Body.MaxLength
                    IsSecured = ($Body.IsSecured -eq $true -and -not $f.CreatesUnsecured); IsAuditEnabled = -not ($Body.IsAuditEnabled -and $Body.IsAuditEnabled.Value -eq $false) }
                $f.Writes.Add("attribute $($Body.SchemaName)"); return $null
            }
            if ($Path -eq 'fieldpermissions') {
                if ($f.GrantRefusals -gt 0) { $f.GrantRefusals--; throw [System.Exception]::new("API error (POST $Path) HTTP 400: $($f.GrantRefusal)") }
                $id = $Body.'fieldsecurityprofileid@odata.bind' -replace '^/fieldsecurityprofiles\(|\)$', ''
                $f.Permissions.Add([pscustomobject]@{ canread = $Body.canread; cancreate = $Body.cancreate; canupdate = $Body.canupdate; _fieldsecurityprofileid_value = $id; fieldsecurityprofileid = [pscustomobject]@{ name = 'granted by the script' } })
                $f.Writes.Add("permission $($Body.entityname).$($Body.attributelogicalname) $id r=$($Body.canread) c=$($Body.cancreate) u=$($Body.canupdate)"); return $null
            }
            if ($Path -eq 'PublishXml') { $f.Publishes.Add($Body.ParameterXml); return $null }
            throw "fake: unexpected $Method $Path"
        }
        function script:Get-DataverseToken { throw 'fake: a token must never be requested in these tests' }
        function script:Start-Sleep { }
    }
    Mock Start-Sleep { }

    $script:WriterId = '00000000-0000-0000-0000-0000000000f1'
    $script:SystemAdminProfileId = '572329c1-a042-4e22-be47-367c6374ea45'
    $script:BffApps = @('5967251e-171c-46fe-a6c2-ef843c90309d', '1e40baad-e065-4aea-a8d4-4b7ab273458c')

    function Add-FakePermission([string]$ProfileId, [string]$Name, [int]$Read, [int]$Create, [int]$Update) {
        $global:Fake.Permissions.Add([pscustomobject]@{ canread = $Read; cancreate = $Create; canupdate = $Update; _fieldsecurityprofileid_value = $ProfileId; fieldsecurityprofileid = [pscustomobject]@{ name = $Name } })
    }

    # The writer profile as Deploy-RulesPolicyStoreSchema.ps1 leaves it, and no column yet.
    function New-Fake {
        $global:Fake = @{
            HasTable = $true; Column = $null; CreateBody = $null; NoMetadataId = $false; CreatesUnsecured = $false; WriterId = $script:WriterId
            Calls = [System.Collections.Generic.List[string]]::new(); Writes = [System.Collections.Generic.List[string]]::new(); Publishes = [System.Collections.Generic.List[string]]::new(); Fail = @{}
            Profiles = @([pscustomobject]@{ fieldsecurityprofileid = $script:WriterId; name = 'Spaarke Rules Engine Field Writers' })
            UserMembers = @($script:BffApps | ForEach-Object { [pscustomobject]@{ systemuserid = "user-$_"; applicationid = $_ } }); TeamMembers = @()
            Permissions = [System.Collections.Generic.List[object]]::new(); GrantRefusals = 0; GrantRefusal = ''; Shares = [System.Collections.Generic.List[object]]::new()
        }
    }

    # As -Apply leaves it, with the platform's own profile.
    function New-AppliedFake {
        New-Fake
        $global:Fake.Column = @{ Type = 'Memo'; Max = 50000; IsSecured = $true; IsAuditEnabled = $false }
        Add-FakePermission $script:WriterId 'Spaarke Rules Engine Field Writers' 4 4 4
        Add-FakePermission $script:SystemAdminProfileId 'System Administrator' 4 4 4
    }

    function Invoke-Script([hashtable]$Arguments) {
        $out = & $script:ScriptPath @Arguments *>&1 | Out-String
        return [pscustomobject]@{ Out = $out; Exit = $LASTEXITCODE }
    }

    # Everything that must stop -Apply before its first write and fail -Verify.
    $script:Break = @{
        'no writer profile'                  = { $global:Fake.Profiles = @() }
        'two writer profiles'                = { $global:Fake.Profiles += $global:Fake.Profiles[0] }
        'a person is a member'               = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'person-1'; applicationid = $null } }
        'another application is a member'    = { $global:Fake.UserMembers += [pscustomobject]@{ systemuserid = 'app-3'; applicationid = '00000000-0000-0000-0000-000000000003' } }
        'a team is a member'                 = { $global:Fake.TeamMembers = @([pscustomobject]@{ teamid = 'team-1' }) }
        'a BFF application is not a member'  = { $global:Fake.UserMembers = @($global:Fake.UserMembers[0]) }
        'another profile may read it'        = { Add-FakePermission 'other' 'Other profile' 4 0 0 }
        'another profile may update it'      = { Add-FakePermission 'other' 'Other profile' 0 0 4 }
        'the writers may only read it'       = { $global:Fake.Permissions.Clear(); Add-FakePermission $script:WriterId 'w' 4 0 0 }
        'it is shared on a record'           = { $global:Fake.Shares.Add([pscustomobject]@{ principalobjectattributeaccessid = 's1' }) }
        'it is not secured'                  = { $global:Fake.Column.IsSecured = $false }
        'it is audited'                      = { $global:Fake.Column.IsAuditEnabled = $true }
        'it has another type'                = { $global:Fake.Column.Type = 'String' }
    }
}

AfterAll {
    Remove-Variable -Name Fake -Scope Global -ErrorAction SilentlyContinue
    Remove-Module EbillingSchema -Force -ErrorAction SilentlyContinue
}

Describe 'modes' {
    It '-PlanOnly shows the plan and makes no request' {
        New-Fake
        $r = Invoke-Script @{ PlanOnly = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'sprk_taskchoicereasons: multiline text, max length 50000, field-secured at create, not audited'
        $global:Fake.Calls.Count | Should -Be 0
    }
    It 'refuses no mode, two modes and no application (must fire)' {
        New-Fake
        { & $script:ScriptPath } | Should -Throw '*Choose a mode*'
        { & $script:ScriptPath -Apply -Verify } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -Verify -WhatIf } | Should -Throw '*separate modes*'
        { & $script:ScriptPath -Verify -BffApplicationIds ' , ' } | Should -Throw '*BffApplicationIds is empty*'
        $global:Fake.Calls.Count | Should -Be 0
    }
    It '-WhatIf lists the secured create and the grant, and writes nothing' {
        New-Fake
        $r = Invoke-Script @{ WhatIf = $true }
        $r.Exit | Should -Be 0
        $r.Out | Should -Match 'WOULD CREATE sprk_taskchoicereasons'
        $r.Out | Should -Match "WOULD GRANT permission of 'Spaarke Rules Engine Field Writers' on sprk_processingjob.sprk_taskchoicereasons"
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
}

Describe '-Apply' {
    It 'the create request itself secures the column and turns its auditing off; then the one grant and the publish of the one table; -Verify passes (must fire)' {
        New-Fake
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $global:Fake.CreateBody.IsSecured | Should -BeTrue
        $global:Fake.CreateBody.IsAuditEnabled.Value | Should -BeFalse
        $global:Fake.Column.Type | Should -Be 'Memo'
        $global:Fake.Writes | Should -Be @('attribute sprk_TaskChoiceReasons', "permission sprk_processingjob.sprk_taskchoicereasons $($script:WriterId) r=4 c=4 u=4")
        $global:Fake.Publishes | Should -Be @('<importexportxml><entities><entity>sprk_processingjob</entity></entities></importexportxml>')
        $r.Out | Should -Match '-Verify must end with exit code 0 before a server build'
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
    It 'a second run creates nothing and publishes again (idempotent)' {
        New-Fake
        $null = Invoke-Script @{ Apply = $true }
        $global:Fake.Writes.Clear()
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 0
        $global:Fake.Writes.Count | Should -Be 0
        $r.Out | Should -Match 'created : 0'
        $global:Fake.Publishes.Count | Should -Be 2
    }
    It 'a failed grant stops with exit 1 and leaves the column secured; a re-run grants it (must fire)' {
        New-Fake
        $global:Fake.GrantRefusals = 1; $global:Fake.GrantRefusal = 'no privilege'
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match 'left field-secured on purpose'
        $global:Fake.Column.IsSecured | Should -BeTrue
        $global:Fake.Permissions.Count | Should -Be 0
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 0
    }
    It 'retries a grant while the platform does not see the new column yet: <Refusal>' -TestCases @(@{ Refusal = 'code 0x8004f508' }, @{ Refusal = "Entity doesn't contain attribute" }) {
        param($Refusal)
        New-Fake
        $global:Fake.GrantRefusals = 3; $global:Fake.GrantRefusal = $Refusal
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 0
        $global:Fake.Permissions.Count | Should -Be 1
    }
    It 'stops with exit 2 and grants nothing when the created column does not read as secured (must fire)' {
        New-Fake
        $global:Fake.CreatesUnsecured = $true
        $r = Invoke-Script @{ Apply = $true }
        $r.Exit | Should -Be 2
        $r.Out | Should -Match 'does not read as field-secured'
        $global:Fake.Permissions.Count | Should -Be 0
        $global:Fake.Publishes.Count | Should -Be 0
    }
    It 'stops with exit 1 without the table (must fire)' {
        New-Fake
        $global:Fake.HasTable = $false
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 1
        $global:Fake.Writes.Count | Should -Be 0
    }
}

Describe 'what is not as required: <Case>' -ForEach (@(
    'no writer profile', 'two writer profiles', 'a person is a member', 'another application is a member', 'a team is a member', 'a BFF application is not a member', 'another profile may read it'
    'another profile may update it', 'the writers may only read it', 'it is shared on a record', 'it is not secured', 'it is audited', 'it has another type') | ForEach-Object { @{ Case = $_ } }) {
    It '-Verify fails with exit 1 and -Apply stops with exit 2 before any write (must fire)' {
        New-AppliedFake
        & $script:Break[$Case]
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1 -Because $r.Out
        $r.Out | Should -Match 'FAIL. GAPS:'
        (Invoke-Script @{ Apply = $true }).Exit | Should -Be 2
        ($global:Fake.Writes.Count + $global:Fake.Publishes.Count) | Should -Be 0
    }
}

Describe '-Verify' {
    It 'passes on a correct setup, also with a profile that holds a row without access, and only reads (must not fire)' {
        New-AppliedFake
        Add-FakePermission 'other' 'Other profile' 0 0 0
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 0 -Because $r.Out
        $r.Out | Should -Match 'System Administrator of this environment'
        @($global:Fake.Calls | Where-Object { $_ -notlike 'GET *' }).Count | Should -Be 0
    }
    It 'fails when <What> (must fire)' -TestCases @(
        @{ What = 'the column is missing'; Do = { $global:Fake.Column = $null }; Says = 'does not exist' }
        @{ What = 'its audit setting cannot be read'; Do = { $global:Fake.Column.IsAuditEnabled = $null }; Says = 'the audit setting of sprk_processingjob.sprk_taskchoicereasons could not be read' }
        @{ What = 'its length is another'; Do = { $global:Fake.Column.Max = 2000 }; Says = 'MaxLength 2000, expected 50000' }
        @{ What = 'the writers have no permission'; Do = { $global:Fake.Permissions.RemoveAt(0) }; Says = 'has no permission on' }
        @{ What = 'the permissions are not read'; Do = { $global:Fake.Fail['fieldpermissions'] = 'no privilege' }; Says = 'no privilege' }
        @{ What = 'the shares are not read'; Do = { $global:Fake.Fail['principalobjectattributeaccessset'] = 'no privilege' }; Says = 'no privilege' }
        @{ What = 'the column has no metadata id'; Do = { $global:Fake.NoMetadataId = $true }; Says = 'shares cannot be checked' }
    ) {
        param($What, $Do, $Says)
        New-AppliedFake
        & $Do
        $r = Invoke-Script @{ Verify = $true }
        $r.Exit | Should -Be 1
        $r.Out | Should -Match ([regex]::Escape($Says))
    }
    It 'takes the application ids of the environment, also as one comma list' {
        New-AppliedFake
        $global:Fake.UserMembers = @('AAAAAAAA-0000-0000-0000-000000000001', 'aaaaaaaa-0000-0000-0000-000000000002' | ForEach-Object { [pscustomobject]@{ systemuserid = "u-$_"; applicationid = $_ } })
        (Invoke-Script @{ Verify = $true }).Exit | Should -Be 1
        (Invoke-Script @{ Verify = $true; BffApplicationIds = 'aaaaaaaa-0000-0000-0000-000000000001, aaaaaaaa-0000-0000-0000-000000000002' }).Exit | Should -Be 0
    }
}

Describe 'the script and the server name the same column' {
    It 'name and width are those of TaskChoiceReasons.cs' {
        $code = Get-Content -Raw (Join-Path $script:RepoRoot 'src' 'server' 'api' 'Sprk.Bff.Api' 'Services' 'Rules' 'Evaluation' 'TaskChoiceReasons.cs')
        $code | Should -Match 'Column = "sprk_taskchoicereasons";'
        $null = $code -match 'MaxLength = (?<n>[\d_]+);'
        [int]($Matches.n -replace '_') | Should -Be 50000
        $script:Text | Should -Match '(?m)^\$MaxLength = 50000\r?$'
        $script:Text | Should -Match "(?m)^\`$Column = 'sprk_taskchoicereasons'\r?$"
    }
    It 'the help gives the order of the release, and the script changes and deletes nothing' {
        $script:Text | Should -Match 'RELEASE ORDER, IN EVERY ENVIRONMENT'
        $script:Text | Should -Not -Match "-Method\s+'?(PATCH|PUT|DELETE)"
    }
}
