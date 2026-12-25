# tests/scripts/Setup-OnboardingBatchSecurity.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 049: scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 against a fake, stateful Dataverse
# (tests/scripts/fixtures/Invoke-OnboardingBatchSecurityAgainstFake.ps1, a child process, no network, no authentication). They prove:
#   - a dry run and -Verify send no write; -Apply writes nothing while anything conflicts;
#   - the migration identity never gets a write on an approval column or sprk_loadedby, is refused in the BFF writer profile on every
#     path, and in the reader profile but for the one accepted route (uac-r2, 2026-12-25);
#   - a column never stays secured without its grants, and when even the revert fails the script says so and names the column;
#   - -Verify fails on each single gap; -Rollback unsecures and removes nothing.
#
# Pester 3.4 under pwsh 7 (not Windows PowerShell 5.1, not Pester 6):  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-OnboardingBatchSecurity.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingBatchSecurity.ps1'
$script:Approval = @('sprk_approval', 'sprk_approvedmappingversion', 'sprk_approvedreporthash', 'sprk_triggerpolicyhash')
$script:Shared = @('sprk_batchstatus', 'sprk_reporthash', 'sprk_mappingversion', 'sprk_triggerpolicy', 'sprk_statuschangedon')
$script:Order = $script:Approval + @('sprk_loadedby') + $script:Shared
$script:Reader = 'Spaarke BFF-Managed Field Readers'
$script:Writer = 'Spaarke BFF-Managed Field Writers'

# $More: the fixture's own parameters, e.g. '-Runs', '2'.
function Invoke-AgainstFake([string]$World, [string]$Mode, [string]$With = '', [string[]]$More = @()) {
    $fixture = Join-Path $PSScriptRoot 'fixtures/Invoke-OnboardingBatchSecurityAgainstFake.ps1'
    $extra = @(if ($Mode) { $Mode -split ' ' }; if ($With) { '-With'; $With }) + $More
    $raw = (& pwsh -NoProfile -File $fixture -ScriptPath $script:ScriptPath -World $World @extra 2>&1 | Out-String -Width 4000)
    $text = [regex]::Replace($raw, "\x1b\[[0-9;]*m", '') -replace "`r", ''
    $exits = @([regex]::Matches($text, 'RUNNER-RUN-\d+-EXIT: (-?\d+)') | ForEach-Object { $_.Groups[1].Value })
    $counts = @([regex]::Matches($text, 'RUNNER-RUN-\d+-NONGET: (\d+)') | ForEach-Object { [int]$_.Groups[1].Value })
    $lines = $text -split "`n"
    return [pscustomobject]@{
        Text = $text; Exits = $exits; Exit = $exits[-1]; Counts = $counts
        Writes = @($lines | Where-Object { $_ -like 'RUNNER-WRITE: *' } | ForEach-Object { $_.Substring(14) })
        Secured = @($lines | Where-Object { $_ -match '^RUNNER-ATTR: \w+ secured' } | ForEach-Object { ($_ -split ' ')[1] })
        Perms = @($lines | Where-Object { $_ -like 'RUNNER-PERM: *' } | ForEach-Object { $_.Substring(13) })
    }
}

# Refused before any write.
function Assert-Refused($r, [string]$Why) { $r.Exit | Should Be '2'; $r.Counts[0] | Should Be 0; $r.Text | Should Match $Why }
# -Verify: a gap, and still no write.
function Assert-Gap($r, [string]$Why) { $r.Exit | Should Be '1'; $r.Counts[0] | Should Be 0; $r.Text | Should Match 'VERIFY FAILED'; $r.Text | Should Match $Why }

Describe 'the script text' {
    $text = Get-Content -LiteralPath $script:ScriptPath -Raw
    It 'declares the column lists as the exact single lines a C# test parses' {
        $text | Should Match "(?m)^\`$ApprovalColumns = @\('sprk_approval','sprk_approvedmappingversion','sprk_approvedreporthash','sprk_triggerpolicyhash'\)\r?$"
        $text | Should Match "(?m)^\`$SharedColumns = @\('sprk_batchstatus','sprk_reporthash','sprk_mappingversion','sprk_triggerpolicy','sprk_statuschangedon'\)\r?$"
        $text | Should Match "(?m)^\`$LoadedByColumn = 'sprk_loadedby'\r?$"
    }
}

Describe 'parameters and environment' {
    It 'refuses two modes at once: <Mode>' -TestCases @(@{ Mode = '-Apply -Verify' }, @{ Mode = '-Apply -Rollback' }, @{ Mode = '-Verify -Rollback' }) {
        param($Mode)
        Assert-Refused (Invoke-AgainstFake 'Done' $Mode) 'exclude each other'
    }
    It 'refuses a non-DEV environment in mode "<Mode>"' -TestCases @(@{ Mode = '' }, @{ Mode = '-Apply' }, @{ Mode = '-Rollback' }) {
        param($Mode)
        Assert-Refused (Invoke-AgainstFake 'Members' $Mode '' @('-Url', 'https://customer1.crm.dynamics.com')) 'only in https://spaarkedev1'
    }
    It 'verifies another environment (read calls only), but no address that is not https' {
        $r = Invoke-AgainstFake 'Done' '-Verify' '' @('-Url', 'https://customer1.crm.dynamics.com')
        $r.Exit | Should Be '0'; $r.Counts[0] | Should Be 0
        Assert-Refused (Invoke-AgainstFake 'Done' '-Verify' '' @('-Url', 'http://customer1.crm.dynamics.com')) 'not an https environment URL'
    }
    It 'needs the application ids, and the migration id is never a BFF id' {
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-NoIds')) '-BffApplicationIds is required'
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-SameIds')) 'never a BFF identity'
    }
    It '-Verify needs an ordinary user' { Assert-Refused (Invoke-AgainstFake 'Done' '-Verify' '' @('-NoOrdinary')) '-OrdinaryUserId' }
}

Describe 'dry run' {
    It 'writes nothing and says what -Apply would do, in order' {
        $r = Invoke-AgainstFake 'Members' ''
        $r.Exit | Should Be '0'; $r.Counts[0] | Should Be 0
        (@([regex]::Matches($r.Text, 'WOULD SECURE sprk_importbatch\.(\w+)') | ForEach-Object { $_.Groups[1].Value }) -join ',') | Should Be ($script:Order -join ',')
        $r.Text | Should Match 'WOULD CREATE sprk_importbatch\.sprk_loadedby'
        $r.Text | Should Match 'WOULD SET auditing on sprk_importbatch\.sprk_loadedby'
    }
    It 'lists the roles that hold Write, once each with the depth, and says the list stays out of git' {
        $r = Invoke-AgainstFake 'Members' ''
        [regex]::Matches($r.Text, 'Role A: Global').Count | Should Be 1
        $r.Text | Should Match 'Role B: Local'
        $r.Text | Should Match 'keep it out of git'
    }
    It 'names a conflict (exit 2) and a running load, without a write' {
        Assert-Refused (Invoke-AgainstFake 'Members' '' 'Member:prof-writer:u-mig') '-Apply would refuse'
        (Invoke-AgainstFake 'Members' '' 'BatchStatus:100000004').Text | Should Match 'would refuse now: batch batch-x is Loading'
    }
}

Describe '-Apply: the plan' {
    $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-Runs', '2')
    It 'secures the ten columns in order, sprk_approval first, each granted before the next one is touched' {
        $r.Exits[0] | Should Be '0'
        (@($r.Writes | Where-Object { $_ -match '^PUT (\w+) secured=True$' } | ForEach-Object { ($_ -split ' ')[1] }) -join ',') | Should Be ($script:Order -join ',')
        $r.Writes[0] | Should Be 'PUT sprk_approval secured=True'
        ($r.Writes[1..3] -join '|') | Should Be 'POST fieldpermissions prof-writer sprk_approval 4/4/4|POST fieldpermissions prof-reader sprk_approval 4/0/0|POST fieldpermissions prof-mig sprk_approval 4/0/0'
    }
    It 'gives each column exactly its planned permissions' {
        $want = @('prof-reader sprk_other 4/0/0')
        foreach ($c in $script:Approval + @('sprk_loadedby')) { $want += "prof-writer $c 4/4/4", "prof-reader $c 4/0/0", "prof-mig $c 4/0/0" }
        foreach ($c in $script:Shared) { $want += "prof-shared $c 4/4/4", "prof-reader $c 4/0/0" }
        (@($r.Perms | Where-Object { $_ -notlike '572329c1*' } | Sort-Object) -join '|') | Should Be (@($want | Sort-Object) -join '|')
    }
    It 'creates sprk_loadedby to systemuser with Restrict, and publishes the table only' {
        @($r.Writes | Where-Object { $_ -eq 'POST RelationshipDefinitions sprk_LoadedBy sprk_importbatch->systemuser sprk_systemuser_sprk_importbatch_loadedby delete=Restrict' }).Count | Should Be 1
        @($r.Writes | Where-Object { $_ -like 'POST PublishXml *' } | Select-Object -Unique) -join '|' | Should Be 'POST PublishXml <importexportxml><entities><entity>sprk_importbatch</entity></entities></importexportxml>'
    }
    It 'a second -Apply changes no column, permission or profile: it only publishes' {
        $r.Exits[1] | Should Be '0'; $r.Counts[1] | Should Be 1
        $r.Writes[-1] | Should Match '^POST PublishXml'
        $r.Text | Should Match '(?s)RUNNER-RUN-BEGIN: 2.*Summary: 0 change\(s\)'
    }
    It 'switches column auditing on for sprk_loadedby, before it is secured' {
        $i = [array]::IndexOf($r.Writes, 'PUT sprk_loadedby secured=False audit on')
        $i | Should BeGreaterThan 0
        $r.Writes[$i - 1] | Should Match '^POST RelationshipDefinitions'
        $r.Writes[$i + 1] | Should Be 'PUT sprk_loadedby secured=True'
        $r.Text | Should Match 'RUNNER-ATTR: sprk_loadedby secured delete=Restrict audit=on'
    }
    It 'switches auditing on for a finished column that has none, and touches nothing else' {
        $x = Invoke-AgainstFake 'Done' '-Apply' 'LoadedByAuditOff'
        $x.Exit | Should Be '0'; $x.Counts[0] | Should Be 2
        $x.Writes[0] | Should Be 'PUT sprk_loadedby secured=True audit on'
        $x.Writes[1] | Should Match '^POST PublishXml'
        $x.Text | Should Match 'Summary: 1 change\(s\)'
    }
    It 'fails when the auditing switch does not read back' {
        $x = Invoke-AgainstFake 'Members' '-Apply' 'AuditNotKept'
        $x.Exit | Should Be '1'; $x.Text | Should Match 'sprk_loadedby auditing is still off'
        ($x.Secured -contains 'sprk_loadedby') | Should Be $false
    }

    It 'falls back to RemoveLink with a clear message when Dataverse refuses Restrict' {
        $x = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', 'delete=Restrict')
        $x.Exit | Should Be '0'
        $x.Text | Should Match 'Dataverse refused Restrict on delete for sprk_loadedby'
        $x.Text | Should Match 'RUNNER-ATTR: sprk_loadedby secured delete=RemoveLink'
    }
    It 'creates the two profiles empty, adds no member, names the missing ones and secures nothing' {
        $x = Invoke-AgainstFake 'Fresh' '-Apply'
        $x.Exit | Should Be '2'
        ($x.Writes -join '|') | Should Be 'POST fieldsecurityprofiles Spaarke Import Batch Shared Field Writers|POST fieldsecurityprofiles Spaarke Onboarding Migration Field Readers'
        $x.Text | Should Match "add 'Migration' .* to 'Spaarke Onboarding Migration Field Readers'"
        $x.Text | Should Match "add 'BFF two' .* to 'Spaarke Import Batch Shared Field Writers'"
        $x.Text | Should Not Match 'RUNNER-MEMBER: prof-(shared|mig)'
        $x.Secured.Count | Should Be 0
    }
    It 'secures nothing while a member is missing: <With>' -TestCases @(@{ With = 'NotMember:prof-writer:u-bff2' }, @{ With = 'NotMember:prof-shared:u-mig' }, @{ With = 'NotMember:prof-mig:u-mig' }, @{ With = 'NoUser:u-bff2,NotMember:prof-writer:u-bff2,NotMember:prof-shared:u-bff2' }) {
        param($With)
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) 'No column was secured'
    }
}

Describe '-Apply: conflicts are refused before any write' {
    It '<With>' -TestCases @(
        @{ With = 'Member:prof-writer:0dd00000-0000-4000-8000-000000000001'; Why = "has an extra member: the person 'Ordinary'" }
        @{ With = 'Member:prof-shared:0dd00000-0000-4000-8000-000000000001'; Why = "Shared Field Writers' has an extra member: the person" }
        @{ With = 'Member:prof-mig:u-bff1'; Why = "Migration Field Readers' has an extra member: the application user" }
        @{ With = 'TeamOn:prof-writer:team-other'; Why = "Field Writers' has an extra member: the team 'Other unit'" }
        @{ With = 'TeamOn:prof-shared:team-main'; Why = "has an extra member: the team 'Main unit'" }
        @{ With = 'NoColumn:sprk_triggerpolicyhash'; Why = 'sprk_triggerpolicyhash does not exist' }
        @{ With = 'Type:sprk_reporthash:Memo'; Why = 'sprk_reporthash is Memo, expected String' }
        @{ With = 'Type:sprk_statuschangedon:String'; Why = 'sprk_statuschangedon is String, expected DateTime' }
        @{ With = 'NoProfile:prof-writer'; Why = "Field Writers' does not exist" }
        @{ With = 'NoProfile:prof-reader'; Why = "Field Readers' does not exist" }
        @{ With = 'TwinProfile:prof-shared'; Why = "2 profiles are named 'Spaarke Import Batch Shared" }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_reporthash:400'; Why = "'Another profile' holds a permission on sprk_importbatch.sprk_reporthash that is not planned" }
        @{ With = 'Perm:prof-mig:sprk_approval:444'; Why = "'Spaarke Onboarding Migration Field Readers' on sprk_importbatch.sprk_approval is read=4 create=4 update=4; expected read=4 create=0 update=0" }
        @{ With = 'Perm:prof-shared:sprk_approvedreporthash:404'; Why = "'Spaarke Import Batch Shared Field Writers' holds a permission on sprk_importbatch.sprk_approvedreporthash that is not planned" }
    ) { param($With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }

    It 'an existing sprk_loadedby that cascades or points elsewhere' {
        Assert-Refused (Invoke-AgainstFake 'Done' '-Apply' 'LoadedByDelete:Cascade') "delete behaviour is 'Cascade'"
        Assert-Refused (Invoke-AgainstFake 'Done' '-Apply' 'LoadedByTarget:contact') "a lookup to 'contact'"
    }
}

Describe 'the migration identity in the BFF profiles' {
    It 'reader profile through the default team of its own unit only: accepted' {
        $r = Invoke-AgainstFake 'Members' '-Apply'
        $r.Exit | Should Be '0'; $r.Text | Should Match "only as a member of its own business unit's default team"
    }
    It 'in neither profile: accepted' { (Invoke-AgainstFake 'Members' '-Apply' 'NotInTeam:team-main:u-mig').Exit | Should Be '0' }

    $readerCases = @(
        @{ Case = 'reader, held directly'; With = 'Member:prof-reader:u-mig,NotInTeam:team-main:u-mig'; Why = "Readers' as a direct member" }
        @{ Case = 'reader, directly as well as through the accepted team'; With = 'Member:prof-reader:u-mig'; Why = "Readers' as a direct member" }
        @{ Case = 'reader, through another team'; With = 'NotInTeam:team-main:u-mig,InTeam:team-extra:u-mig,TeamOn:prof-reader:team-extra'; Why = 'which is no default Owner team' }
        @{ Case = 'reader, through the default team of another unit'; With = 'NotInTeam:team-main:u-mig,InTeam:team-other:u-mig'; Why = 'the default team of another business unit' }
        @{ Case = 'reader, through two teams, one of them allowed'; With = 'InTeam:team-extra:u-mig,TeamOn:prof-reader:team-extra'; Why = 'through 2 teams' }
        @{ Case = 'reader, the team is not marked default'; With = 'MainTeamNotDefault'; Why = 'which is no default Owner team' }
        @{ Case = 'reader, the default team is not of type Owner'; With = 'MainTeamType:2'; Why = 'which is no default Owner team' }
        @{ Case = 'reader, the type of the team cannot be read'; With = 'MainTeamType:'; Why = 'which is no default Owner team' }
        @{ Case = 'reader, the unit of the identity cannot be read'; With = 'MigrationUnitUnknown'; Why = 'another business unit' }
        @{ Case = 'reader, the profile gives one create somewhere'; With = 'ReaderWritesElsewhere:create'; Why = 'more than read on sprk_matter.sprk_elsewhere' }
        @{ Case = 'reader, the profile gives one update somewhere'; With = 'ReaderWritesElsewhere:update'; Why = 'more than read on sprk_matter.sprk_elsewhere' }
        @{ Case = 'reader, one right of the profile cannot be read'; With = 'ReaderWritesElsewhere:unknown'; Why = 'more than read on sprk_matter.sprk_elsewhere' }
        @{ Case = 'writer, held directly'; With = 'Member:prof-writer:u-mig'; Why = "Writers' as a direct member" }
        @{ Case = 'writer, through the same default team the reader accepts'; With = 'TeamOn:prof-writer:team-main'; Why = "holds 'Spaarke BFF-Managed Field Writers' through the team 'Main unit'" }
        @{ Case = 'writer, through another team'; With = 'TeamOn:prof-writer:team-extra,InTeam:team-extra:u-mig'; Why = "Writers' through the team 'Extra team'" }
    )
    It '<Case>: -Apply refuses' -TestCases $readerCases { param($Case, $With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }
    It '<Case>: -Verify fails' -TestCases $readerCases { param($Case, $With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }

    It 'refuses when the permissions of the reader profile, or the teams of the identity, cannot be read' {
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', '_fieldsecurityprofileid_value eq prof-reader')) "profile's permissions could not be read"
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', 'teammembership_association')) 'the teams of the migration identity could not be read'
    }
}

Describe '-Apply: no change while a batch loads or a stage run is active' {
    It '<With>' -TestCases @(
        @{ With = 'BatchStatus:100000004'; Why = 'batch batch-x is Loading' }, @{ With = 'BatchStatus:'; Why = 'status of batch batch-x cannot be read' }
        @{ With = 'RunStatus:0'; Why = 'stage run run-x is active' }, @{ With = 'RunStatus:1'; Why = 'stage run run-x is active' }
        @{ With = 'RunStatus:9'; Why = 'stage run run-x is active' }, @{ With = 'RunStatus:'; Why = 'status of stage run run-x cannot be read' }
    ) { param($With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }
    It 'refuses before it creates the profiles, too' { Assert-Refused (Invoke-AgainstFake 'Fresh' '-Apply' 'RunStatus:1') 'stage run run-x is active' }
    It 'refuses when <Read> cannot be read' -TestCases @(@{ Read = 'sprk_importbatches' }, @{ Read = 'sprk_processingjobs' }) {
        param($Read)
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', "^$Read")) 'could not be read'
    }
    It 'asks again before each column: a load that starts mid-run stops the run between two complete columns' {
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-LoadingAfterWrites', '2')
        $r.Exit | Should Be '2'; $r.Text | Should Match 'batch batch-1 is Loading'
        ($r.Secured -join ',') | Should Be 'sprk_approval'
        @($r.Perms | Where-Object { $_ -match '^prof-\w+ sprk_approval ' }).Count | Should Be 3
        $r.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'asks again before it switches auditing on' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'LoadedByAuditOff,NoPerm:prof-mig:sprk_approval' @('-LoadingAfterWrites', '1')
        $r.Exit | Should Be '2'; @($r.Writes | Where-Object { $_ -match 'audit' }).Count | Should Be 0
    }
}

Describe '-Apply: a column is never left secured without its grants' {
    It 'a refused grant (<Fail>) leaves the column unsecured, removes the grants made, and stops' -TestCases @(
        @{ Fail = 'prof-writer sprk_approvedreporthash' }, @{ Fail = 'prof-reader sprk_approvedreporthash' }, @{ Fail = 'prof-mig sprk_approvedreporthash' }
    ) {
        param($Fail)
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', "fieldpermissions $Fail")
        $r.Exit | Should Be '1'
        ($r.Secured -join ',') | Should Be 'sprk_approval,sprk_approvedmappingversion'
        @($r.Perms | Where-Object { $_ -match '^prof-\w+ sprk_approvedreporthash ' }).Count | Should Be 0
        $r.Text | Should Match 'REVERTED sprk_importbatch\.sprk_approvedreporthash is NOT field-secured'
        $r.Text | Should Not Match 'RECOVERY REQUIRED'
        @($r.Writes | Where-Object { $_ -match 'sprk_triggerpolicyhash' }).Count | Should Be 0
        $r.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'reads back after each grant: <With>' -TestCases @(
        @{ With = 'Stored:prof-writer:400'; Why = 'is read=4 create=0 update=0; expected read=4 create=4 update=4' }
        @{ With = 'Stored:prof-reader:404'; Why = 'is read=4 create=0 update=4; expected read=4 create=0 update=0' }
        @{ With = 'OtherProfile,Extra'; Why = "'Another profile' holds a permission on sprk_importbatch.sprk_approval that is not planned" }
    ) {
        param($With, $Why)
        $r = Invoke-AgainstFake 'Members' '-Apply' $With
        $r.Exit | Should Be '1'; $r.Text | Should Match $Why; $r.Secured.Count | Should Be 0
        # The first bad grant stops the column: nothing is granted after it.
        $r.Writes[@($r.Writes | Where-Object { $_ -like 'POST fieldpermissions*' }).Count + 1] | Should Be 'PUT sprk_approval secured=False'
        if ($With -match 'Extra') { @($r.Perms | Where-Object { $_ -like 'prof-else*' }).Count | Should Be 1; $r.Writes[1] | Should Match 'prof-writer'; $r.Writes[2] | Should Match 'secured=False' }
    }
    It 'a column that does not read back as secured gets no grant' {
        $r = Invoke-AgainstFake 'Members' '-Apply' 'SecureNotKept'
        $r.Exit | Should Be '1'; $r.Text | Should Match 'still reads IsSecured=False'
        @($r.Writes | Where-Object { $_ -like 'POST fieldpermissions*' }).Count | Should Be 0
    }
    It 'a status option lost while securing stops the run and unsecures the column' {
        $r = Invoke-AgainstFake 'Members' '-Apply' 'LoseOption'
        $r.Exit | Should Be '1'; $r.Text | Should Match 'sprk_batchstatus lost option value\(s\) 100000010'
        ($r.Secured -contains 'sprk_batchstatus') | Should Be $false
    }
    It 'when the revert fails too: names the column and its state, exits 1 and touches nothing more' {
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', 'fieldpermissions prof-reader sprk_approval ;;PUT sprk_approval secured=False')
        $r.Exit | Should Be '1'
        $r.Text | Should Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval may be field-secured WITHOUT all of its grants'
        $r.Text | Should Match "Summary: .*\n+RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval: field-secured=True; .*'$($script:Reader)' has NO permission"
        ($r.Secured -join ',') | Should Be 'sprk_approval'
        # The grant that did succeed stays: without it only an administrator could use the column.
        ($r.Perms -contains 'prof-writer sprk_approval 4/4/4') | Should Be $true
        $r.Writes[-1] | Should Be 'PUT sprk_approval secured=False'
    }
    It 'a second -Apply completes that half-done state' {
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', 'fieldpermissions prof-reader sprk_approval ;;PUT sprk_approval secured=False', '-Runs', '2')
        ($r.Exits -join ',') | Should Be '1,0'
        $r.Secured.Count | Should Be 10
        @($r.Writes | Where-Object { $_ -eq 'POST fieldpermissions prof-writer sprk_approval 4/4/4' }).Count | Should Be 1
        (@($r.Perms | Where-Object { $_ -match '^prof-\w+ sprk_approval ' }) -join '|') | Should Be 'prof-writer sprk_approval 4/4/4|prof-reader sprk_approval 4/0/0|prof-mig sprk_approval 4/0/0'
    }
    It 'a second -Apply completes a run that stopped between columns, or right after sprk_loadedby was created' {
        foreach ($f in 'PUT sprk_triggerpolicyhash', 'PUT sprk_loadedby secured=False audit on', 'PUT sprk_loadedby secured=True') {
            $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', $f, '-Runs', '2')
            ($r.Exits -join ',') | Should Be '1,0'
            $r.Secured.Count | Should Be 10
            $r.Text | Should Match 'delete=Restrict audit=on'
            @($r.Perms | Where-Object { $_ -like 'prof-*' }).Count | Should Be 26
        }
    }
    It 'a column found secured without a grant, whose grant fails, stays as found and is named loudly' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'NoPerm:prof-mig:sprk_approval' @('-FailWrite', 'fieldpermissions prof-mig')
        $r.Exit | Should Be '1'; $r.Text | Should Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval'
        $r.Secured.Count | Should Be 10
        ($r.Writes -join '|') | Should Be 'POST fieldpermissions prof-mig sprk_approval 4/0/0'
    }
    It 'says so when the publish fails, and the next -Apply publishes though it finds nothing else to do' {
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', 'PublishXml', '-Runs', '2')
        ($r.Exits -join ',') | Should Be '1,0'; $r.Text | Should Match 'could not be published .* run this again'
        $r.Counts[1] | Should Be 1; $r.Writes[-1] | Should Match '^POST PublishXml'
    }
}

Describe '-Verify' {
    It 'passes on the finished world, with read calls only' { $r = Invoke-AgainstFake 'Done' '-Verify'; $r.Exit | Should Be '0'; $r.Counts[0] | Should Be 0; $r.Text | Should Match 'VERIFY PASS' }
    It 'fails when only <Column> is not secured' -TestCases @($script:Order | ForEach-Object { @{ Column = $_ } }) {
        param($Column)
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "Unsecured:$Column") "sprk_importbatch\.$Column is not field-secured"
    }
    It 'fails when only <Column> does not exist' -TestCases @(@{ Column = 'sprk_loadedby' }, @{ Column = 'sprk_triggerpolicy' }) {
        param($Column)
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "NoColumn:$Column") "1 gap\(s\):\s+- sprk_importbatch\.$Column does not exist"
    }
    It '<With>' -TestCases @(
        @{ With = 'NoPerm:prof-reader:sprk_mappingversion'; Why = "Field Readers' has no permission on sprk_importbatch\.sprk_mappingversion" }
        @{ With = 'NoPerm:prof-writer:sprk_loadedby'; Why = "Field Writers' has no permission on sprk_importbatch\.sprk_loadedby" }
        @{ With = 'Perm:prof-mig:sprk_approval:444'; Why = 'the platform answers read=yes create=yes update=yes for the migration identity on sprk_importbatch\.sprk_approval; expected read=yes create=no update=no' }
        @{ With = 'Perm:prof-mig:sprk_loadedby:404'; Why = 'Migration Field Readers. on sprk_importbatch\.sprk_loadedby is read=4 create=0 update=4' }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_approval:404,Member:prof-else:u-mig'; Why = 'update=yes for the migration identity on sprk_importbatch\.sprk_approval' }
        @{ With = 'Member:prof-writer:0dd00000-0000-4000-8000-000000000001'; Why = 'extra member' }
        @{ With = 'Member:prof-shared:0dd00000-0000-4000-8000-000000000001'; Why = 'update=yes for the ordinary user on sprk_importbatch\.sprk_batchstatus' }
        @{ With = 'NotMember:prof-writer:u-bff2'; Why = "missing member: add 'BFF two'" }
        @{ With = 'NotMember:prof-shared:u-bff1'; Why = "missing member: add 'BFF one'" }
        @{ With = 'NoProfile:prof-mig'; Why = "the profile 'Spaarke Onboarding Migration Field Readers' does not exist" }
        @{ With = 'LoadedByDelete:Cascade'; Why = "delete behaviour is 'Cascade'" }
        @{ With = 'LoadedByAuditOff'; Why = '1 gap\(s\):\s+- sprk_importbatch\.sprk_loadedby auditing is off' }
        @{ With = 'NoAnswer'; Why = 'the platform answers read=unknown create=unknown update=unknown for the ordinary user' }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_approval:440,TeamOn:prof-else:team-main'; Why = 'create=yes update=no for the ordinary user on sprk_importbatch\.sprk_approval' }
        @{ With = 'NoUser:0dd00000-0000-4000-8000-000000000001'; Why = 'no such user' }
        @{ With = 'OrdinaryDisabled'; Why = 'is disabled' }
        @{ With = 'OrdinaryIsApp'; Why = 'is an application user' }
        @{ With = 'OrdinaryAdmin'; Why = 'holds the System Administrator role' }
        @{ With = 'OrdinaryAdminByTeam'; Why = 'holds the System Administrator role' }
    ) { param($With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }
    It 'fails when the platform cannot be asked' { Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', 'RetrievePrincipalAttributePrivileges')) 'could not be asked what the ordinary user may do' }
    It 'accepts sprk_loadedby with RemoveLink, and says so' { $r = Invoke-AgainstFake 'Done' '-Verify' 'LoadedByDelete:RemoveLink'; $r.Exit | Should Be '0'; $r.Text | Should Match 'deletes as RemoveLink' }
}

Describe '-Rollback' {
    $r = Invoke-AgainstFake 'Done' '-Rollback' '' @('-NoIds', '-Runs', '2')
    It 'unsecures the ten columns and does nothing else' {
        $r.Exits[0] | Should Be '0'; $r.Secured.Count | Should Be 0
        @($r.Writes | Where-Object { $_ -match '^PUT \w+ secured=False$' }).Count | Should Be 10
        $r.Counts[0] | Should Be 11
        $r.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'keeps sprk_loadedby, the permissions, the profiles and their members' {
        $r.Text | Should Match 'RUNNER-ATTR: sprk_loadedby delete=Restrict'
        @($r.Perms | Where-Object { $_ -like 'prof-*' }).Count | Should Be 26
        $r.Text | Should Match 'RUNNER-MEMBER: prof-mig u-mig'
    }
    It 'a second -Rollback only publishes' { $r.Exits[1] | Should Be '0'; $r.Counts[1] | Should Be 1; $r.Writes[-1] | Should Match '^POST PublishXml' }
    It 'refuses before any write: <With>' -TestCases @(
        @{ With = 'BatchStatus:100000004'; Why = 'batch batch-x is Loading' }, @{ With = 'RunStatus:0'; Why = 'stage run run-x is active' }
        @{ With = 'BatchStatus:'; Why = 'status of batch batch-x cannot be read' }, @{ With = 'RunStatus:'; Why = 'status of stage run run-x cannot be read' }
    ) { param($With, $Why) $x = Invoke-AgainstFake 'Done' '-Rollback' $With @('-NoIds'); Assert-Refused $x $Why; $x.Secured.Count | Should Be 10 }
    It 'refuses a finished rollback, too, while a stage run is active' { Assert-Refused (Invoke-AgainstFake 'Fresh' '-Rollback' 'RunStatus:1') 'stage run run-x is active' }
    It 'refuses when <Read> cannot be read' -TestCases @(@{ Read = 'sprk_importbatches' }, @{ Read = 'sprk_processingjobs' }) {
        param($Read)
        Assert-Refused (Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailRead', "^$Read")) 'could not be read'
    }
    It 'asks again before each column: a load that starts mid-run stops it, and what was done is published' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-LoadingAfterWrites', '2')
        $x.Exit | Should Be '2'; $x.Text | Should Match 'batch batch-1 is Loading'
        ($x.Secured -join ',') | Should Be 'sprk_approvedreporthash,sprk_triggerpolicyhash,sprk_batchstatus,sprk_reporthash,sprk_mappingversion,sprk_triggerpolicy,sprk_statuschangedon,sprk_loadedby'
        $x.Counts[0] | Should Be 3; $x.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'goes on after a column that fails, and exits 1 naming it' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailWrite', 'PUT sprk_reporthash')
        $x.Exit | Should Be '1'; ($x.Secured -join ',') | Should Be 'sprk_reporthash'; $x.Text | Should Match 'not rolled back:\s+- sprk_importbatch\.sprk_reporthash'
    }
}
