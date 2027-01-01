# tests/scripts/Setup-OnboardingBatchSecurity.Tests.ps1
# ---------------------------------------------------------------------------
# spaarke-data-onboarding-r1 task 049: scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 against a fake, stateful Dataverse
# (tests/scripts/fixtures/Invoke-OnboardingBatchSecurityAgainstFake.ps1, a child process, no network, no authentication). They prove:
#   - a dry run and -Verify send no write; -Apply writes nothing while anything conflicts;
#   - the migration identity never gets a write on an approval column, sprk_loadedby or a fallback team column, is refused in the BFF writer profile on every
#     path, and in the reader profile but for the one accepted route (uac-r2, 2026-12-25);
#   - a column never stays secured without its grants, and when even the revert fails the script says so and names the column;
#   - -Verify fails on each single gap, a share of one column on one record included; -Rollback unsecures and removes nothing;
#   - the person columns stay the scripts' that secure them: this one gives the job its read of three and changes nothing else on them;
#   - a refused -Apply names every column that is secured without exactly its grants, and a column whose state cannot be read.
#
# Pester 3.4 under pwsh 7 (not Windows PowerShell 5.1, not Pester 6):  Import-Module Pester -RequiredVersion 3.4.0 ; Invoke-Pester tests/scripts/Setup-OnboardingBatchSecurity.Tests.ps1
# ---------------------------------------------------------------------------

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$script:ScriptPath = Join-Path $repoRoot 'scripts/dataverse/Setup-OnboardingBatchSecurity.ps1'
$script:Approval = @('sprk_approval', 'sprk_approvedmappingversion', 'sprk_approvedreporthash', 'sprk_triggerpolicyhash', 'sprk_triggerpolicyrequest')
$script:Shared = @('sprk_batchstatus', 'sprk_reporthash', 'sprk_mappingversion', 'sprk_triggerpolicy', 'sprk_statuschangedon')
$script:Fallback = @('sprk_fallbackteam', 'sprk_fallbackteamby', 'sprk_approvedfallbackteam')
$script:Order = $script:Approval + @('sprk_loadedby') + $script:Fallback + $script:Shared
# The lookups the script creates, each with the write that creates it.
$script:Created = @(
    @{ Column = 'sprk_loadedby'; Write = 'sprk_LoadedBy sprk_importbatch->systemuser sprk_systemuser_sprk_importbatch_loadedby' }
    @{ Column = 'sprk_fallbackteam'; Write = 'sprk_FallbackTeam sprk_importbatch->team sprk_team_sprk_importbatch_fallbackteam' }
    @{ Column = 'sprk_fallbackteamby'; Write = 'sprk_FallbackTeamBy sprk_importbatch->systemuser sprk_systemuser_sprk_importbatch_fallbackteamby' }
    @{ Column = 'sprk_approvedfallbackteam'; Write = 'sprk_ApprovedFallbackTeam sprk_importbatch->team sprk_team_sprk_importbatch_approvedfallbackteam' }
)
# Person columns, secured by other scripts in every world of the fake; run_createdbyperson is its name for sprk_processingjob.sprk_createdbyperson.
$script:JobReads = @('sprk_stagedby', 'sprk_rolledbackby', 'run_createdbyperson')
$script:NoAccess = @('sprk_createdbyperson', 'sprk_triggerpolicyrequestedby', 'sprk_releasedby')
$script:Persons = $script:JobReads + $script:NoAccess
$script:Admin = '572329c1-a042-4e22-be47-367c6374ea45'                        # the platform's System Administrator field security profile
$script:Reader = 'Spaarke BFF-Managed Field Readers'
$script:Writer = 'Spaarke BFF-Managed Field Writers'

# The script's name of a column, as a regex, and the script that secures a person column.
function Get-Tag([string]$Column) { return $(if ($Column -like 'run_*') { "sprk_processingjob\.$($Column -replace '^run_', 'sprk_')" } else { "sprk_importbatch\.$Column" }) }
function Get-Owner([string]$Column) { return $(if ($Column -like 'run_*') { 'scripts/Set-ChildRecordCreatorPersonSchema\.ps1' } else { 'Setup-OnboardingBatchSchema\.ps1 -Apply' }) }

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
        Secured = @($lines | Where-Object { $_ -match '^RUNNER-ATTR: (\w+) secured' -and $Matches[1] -notin $script:Persons } | ForEach-Object { ($_ -split ' ')[1] })
        PersonsSecured = @($lines | Where-Object { $_ -match '^RUNNER-ATTR: (\w+) secured' -and $Matches[1] -in $script:Persons }).Count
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
        $text | Should Match "(?m)^\`$ApprovalColumns = @\('sprk_approval','sprk_approvedmappingversion','sprk_approvedreporthash','sprk_triggerpolicyhash','sprk_triggerpolicyrequest'\)\r?$"
        $text | Should Match "(?m)^\`$SharedColumns = @\('sprk_batchstatus','sprk_reporthash','sprk_mappingversion','sprk_triggerpolicy','sprk_statuschangedon'\)\r?$"
        $text | Should Match "(?m)^\`$LoadedByColumn = 'sprk_loadedby'\r?$"
        $text | Should Match "(?m)^\`$FallbackTeamColumns = @\('sprk_fallbackteam','sprk_fallbackteamby','sprk_approvedfallbackteam'\)\r?$"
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
    It '-Apply needs the confirmation that the BFF and the job are live, before any call, and names the order' {
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-NoConfirm', '-FailRead', '.')
        Assert-Refused $r 'needs -ConfirmBffAndJobLive'
        $r.Text | Should Match '(?s)REFUSED.*1\. the BFF .*\(task 042\).*2\. the onboarding job .*\(task 031\).*3\. this script.*4\. the BFF build and the onboarding job build that read the three fallback team columns \(task 035\)'
    }
    It 'prints the order in mode "<Mode>"' -TestCases @(@{ Mode = '' }, @{ Mode = '-Apply' }) {
        param($Mode)
        (Invoke-AgainstFake 'Members' $Mode).Text | Should Match '(?s)DEV included:\s+1\. the BFF .*2\. the onboarding job .*3\. this script.*1\. Check'
    }
    It '-Verify needs an ordinary user' { Assert-Refused (Invoke-AgainstFake 'Done' '-Verify' '' @('-NoOrdinary')) '-OrdinaryUserId' }
}

Describe 'dry run' {
    It 'writes nothing and says what -Apply would do, in order' {
        $r = Invoke-AgainstFake 'Members' ''
        $r.Exit | Should Be '0'; $r.Counts[0] | Should Be 0
        (@([regex]::Matches($r.Text, 'WOULD SECURE sprk_importbatch\.(\w+)') | ForEach-Object { $_.Groups[1].Value }) -join ',') | Should Be ($script:Order -join ',')
        @([regex]::Matches($r.Text, 'WOULD CREATE sprk_.*') | ForEach-Object { $_.Value.Trim() }) -join '|' | Should Be (@(
                'sprk_loadedby (Lookup -> systemuser', 'sprk_fallbackteam (Lookup -> team', 'sprk_fallbackteamby (Lookup -> systemuser', 'sprk_approvedfallbackteam (Lookup -> team' |
                    ForEach-Object { "WOULD CREATE sprk_importbatch.$_, Restrict on delete)" }) -join '|')
        @([regex]::Matches($r.Text, 'WOULD SET auditing on sprk_importbatch\.(\w+)') | ForEach-Object { $_.Groups[1].Value }) -join ',' | Should Be ($script:Created.Column -join ',')
        @([regex]::Matches($r.Text, 'WOULD \w+ .*(sprk_stagedby|sprk_createdbyperson|sprk_triggerpolicyrequestedby|sprk_releasedby|sprk_rolledbackby).*') | ForEach-Object { $_.Value.Trim() }) -join '|' |
            Should Be (@('sprk_importbatch.sprk_stagedby', 'sprk_importbatch.sprk_rolledbackby', 'sprk_processingjob.sprk_createdbyperson' | ForEach-Object { "WOULD GRANT 'Spaarke Onboarding Migration Field Readers' on $_ (read=4 create=0 update=0)" }) -join '|')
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
    It 'secures the fourteen columns in order, sprk_approval first, each granted before the next one is touched' {
        $r.Exits[0] | Should Be '0'
        (@($r.Writes | Where-Object { $_ -match '^PUT (\w+) secured=True$' } | ForEach-Object { ($_ -split ' ')[1] }) -join ',') | Should Be ($script:Order -join ',')
        $r.Writes[0] | Should Be 'PUT sprk_approval secured=True'
        ($r.Writes[1..3] -join '|') | Should Be 'POST fieldpermissions prof-writer sprk_approval 4/4/4|POST fieldpermissions prof-reader sprk_approval 4/0/0|POST fieldpermissions prof-mig sprk_approval 4/0/0'
    }
    It 'gives each column exactly its planned permissions' {
        $want = @('prof-reader sprk_other 4/0/0')
        foreach ($c in $script:Approval + @('sprk_loadedby') + $script:Fallback) { $want += "prof-writer $c 4/4/4", "prof-reader $c 4/0/0", "prof-mig $c 4/0/0" }
        foreach ($c in $script:Shared) { $want += "prof-shared $c 4/4/4", "prof-reader $c 4/0/0" }
        foreach ($c in $script:Persons) { $want += "prof-writer $c 4/4/4", "prof-reader $c 4/0/0" }
        foreach ($c in $script:JobReads) { $want += "prof-mig $c 4/0/0" }
        (@($r.Perms | Where-Object { $_ -notlike '572329c1*' } | Sort-Object) -join '|') | Should Be (@($want | Sort-Object) -join '|')
    }
    It 'gives the job its read of three person columns and touches no person column otherwise' {
        @($r.Writes | Where-Object { $_ -match '(sprk|run)_(stagedby|createdbyperson|triggerpolicyrequestedby|releasedby|rolledbackby)' }) -join '|' |
            Should Be 'POST fieldpermissions prof-mig sprk_stagedby 4/0/0|POST fieldpermissions prof-mig sprk_rolledbackby 4/0/0|POST fieldpermissions prof-mig run_createdbyperson 4/0/0'
        $r.PersonsSecured | Should Be 6
    }
    It 'creates the four lookups with Restrict, each to its own table, and publishes the table only' {
        @($r.Writes | Where-Object { $_ -like 'POST RelationshipDefinitions *' }) -join '|' | Should Be (@($script:Created | ForEach-Object { "POST RelationshipDefinitions $($_.Write) delete=Restrict" }) -join '|')
        @($r.Writes | Where-Object { $_ -like 'POST PublishXml *' } | Select-Object -Unique) -join '|' | Should Be 'POST PublishXml <importexportxml><entities><entity>sprk_importbatch</entity></entities></importexportxml>'
    }
    It 'a second -Apply changes no column, permission or profile: it only publishes' {
        $r.Exits[1] | Should Be '0'; $r.Counts[1] | Should Be 1
        $r.Writes[-1] | Should Match '^POST PublishXml'
        $r.Text | Should Match '(?s)RUNNER-RUN-BEGIN: 2.*Summary: 0 change\(s\)'
    }
    It 'switches column auditing on for <Column>, before it is secured' -TestCases $script:Created {
        param($Column, $Write)
        $i = [array]::IndexOf($r.Writes, "PUT $Column secured=False audit on")
        $i | Should BeGreaterThan 0
        $r.Writes[$i - 1] | Should Be "POST RelationshipDefinitions $Write delete=Restrict"
        $r.Writes[$i + 1] | Should Be "PUT $Column secured=True"
        $r.Text | Should Match "RUNNER-ATTR: $Column secured delete=Restrict audit=on"
    }
    It 'where only the fallback team columns are missing, creates, audits, secures and grants these and touches nothing else' {
        $x = Invoke-AgainstFake 'Done' '-Apply' 'NoFallbackTeam'
        $x.Exit | Should Be '0'; $x.Secured.Count | Should Be 14
        $want = foreach ($c in $script:Created | Where-Object { $_.Column -ne 'sprk_loadedby' }) {
            "POST RelationshipDefinitions $($c.Write) delete=Restrict", "PUT $($c.Column) secured=False audit on", "PUT $($c.Column) secured=True"
            "POST fieldpermissions prof-writer $($c.Column) 4/4/4", "POST fieldpermissions prof-reader $($c.Column) 4/0/0", "POST fieldpermissions prof-mig $($c.Column) 4/0/0"
        }
        ($x.Writes[0..17] -join '|') | Should Be ($want -join '|')
        $x.Counts[0] | Should Be 19; $x.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'switches auditing on for a finished <Column> that has none, and touches nothing else' -TestCases $script:Created {
        param($Column)
        $x = Invoke-AgainstFake 'Done' '-Apply' "AuditOff:$Column"
        $x.Exit | Should Be '0'; $x.Counts[0] | Should Be 2
        $x.Writes[0] | Should Be "PUT $Column secured=True audit on"
        $x.Writes[1] | Should Match '^POST PublishXml'
        $x.Text | Should Match 'Summary: 1 change\(s\)'
    }
    It 'fails when the auditing switch does not read back' {
        $x = Invoke-AgainstFake 'Members' '-Apply' 'AuditNotKept'
        $x.Exit | Should Be '1'; $x.Text | Should Match 'sprk_loadedby auditing is still off'
        ($x.Secured -contains 'sprk_loadedby') | Should Be $false
    }

    It 'falls back to RemoveLink with a clear message when Dataverse refuses Restrict on a lookup to a user' {
        $x = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', 'systemuser \w+ delete=Restrict')
        $x.Exit | Should Be '0'
        foreach ($c in 'sprk_loadedby', 'sprk_fallbackteamby') {
            $x.Text | Should Match "Dataverse refused Restrict on delete for $c "
            $x.Text | Should Match "RUNNER-ATTR: $c secured delete=RemoveLink"
        }
        $x.Text | Should Match 'RUNNER-ATTR: sprk_fallbackteam secured delete=Restrict'
    }
    It 'has no second way when Dataverse refuses Restrict on <Column>: it stops and does not create it' -TestCases @($script:Created | Where-Object { $_.Write -match '->team ' }) {
        param($Column, $Write)
        $x = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', "$Write delete=Restrict")
        $x.Exit | Should Be '1'; $x.Text | Should Match 'ERROR: .*FAKE: refused POST RelationshipDefinitions'
        @($x.Writes | Where-Object { $_ -like "POST RelationshipDefinitions $Write *" }).Count | Should Be 1
        $x.Text | Should Not Match "RUNNER-ATTR: $Column "
        ($x.Secured -contains $Column) | Should Be $false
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
        @{ With = 'NoColumn:sprk_triggerpolicyrequest'; Why = 'sprk_triggerpolicyrequest does not exist' }
        @{ With = 'Type:sprk_triggerpolicyrequest:String'; Why = 'sprk_triggerpolicyrequest is String, expected Memo' }
        @{ With = 'Unsecured:sprk_stagedby'; Why = 'sprk_stagedby is not field-secured: run Setup-OnboardingBatchSchema.ps1 -Apply first' }
        @{ With = 'NoColumn:sprk_stagedby'; Why = 'sprk_stagedby does not exist: run Setup-OnboardingBatchSchema.ps1 -Apply first' }
        @{ With = 'NoPerm:prof-writer:sprk_stagedby'; Why = "Field Writers' has no permission on sprk_importbatch.sprk_stagedby: run Setup-OnboardingBatchSchema.ps1 -Apply first" }
        @{ With = 'Perm:prof-mig:sprk_stagedby:404'; Why = "Migration Field Readers' on sprk_importbatch.sprk_stagedby is read=4 create=0 update=4; expected read=4 create=0 update=0" }
        @{ With = 'Type:sprk_reporthash:Memo'; Why = 'sprk_reporthash is Memo, expected String' }
        @{ With = 'Type:sprk_statuschangedon:String'; Why = 'sprk_statuschangedon is String, expected DateTime' }
        @{ With = 'NoProfile:prof-writer'; Why = "Field Writers' does not exist" }
        @{ With = 'NoProfile:prof-reader'; Why = "Field Readers' does not exist" }
        @{ With = 'TwinProfile:prof-shared'; Why = "2 profiles are named 'Spaarke Import Batch Shared" }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_reporthash:400'; Why = "'Another profile' holds a permission on sprk_importbatch.sprk_reporthash that is not planned" }
        @{ With = 'Perm:prof-mig:sprk_approval:444'; Why = "'Spaarke Onboarding Migration Field Readers' on sprk_importbatch.sprk_approval is read=4 create=4 update=4; expected read=4 create=0 update=0" }
        @{ With = 'Perm:prof-shared:sprk_approvedreporthash:404'; Why = "'Spaarke Import Batch Shared Field Writers' holds a permission on sprk_importbatch.sprk_approvedreporthash that is not planned" }
    ) { param($With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }

    It '<Column> <Case>, with the script to run first' -TestCases @($script:JobReads | ForEach-Object {
            @{ Column = $_; Case = 'not secured'; With = "Unsecured:$_"; Why = "$(Get-Tag $_) is not field-secured: run $(Get-Owner $_) first" }
            @{ Column = $_; Case = 'missing'; With = "NoColumn:$_"; Why = "$(Get-Tag $_) does not exist: run $(Get-Owner $_) first" }
            @{ Column = $_; Case = 'without the BFF writer''s permission'; With = "NoPerm:prof-writer:$_"; Why = "Field Writers' has no permission on $(Get-Tag $_): run $(Get-Owner $_) first" }
            @{ Column = $_; Case = 'writable by the migration readers'; With = "Perm:prof-mig:${_}:440"; Why = "Migration Field Readers' on $(Get-Tag $_) is read=4 create=4 update=0; expected read=4 create=0 update=0" }
        }) { param($Column, $Case, $With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }
    It 'a column whose definition or permissions cannot be read' {
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', "processingjob'\)/Attributes")) 'sprk_processingjob\.sprk_createdbyperson could not be read'
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', "attributelogicalname eq 'sprk_rolledbackby'")) 'the permissions on sprk_importbatch\.sprk_rolledbackby could not be read'
        Assert-Refused (Invoke-AgainstFake 'Members' '' '' @('-FailRead', "Attributes\(LogicalName='sprk_reporthash'\)")) 'sprk_importbatch\.sprk_reporthash could not be read'
    }

    It 'an existing sprk_loadedby that cascades or points elsewhere' {
        Assert-Refused (Invoke-AgainstFake 'Done' '-Apply' 'Delete:sprk_loadedby:Cascade') "delete behaviour is 'Cascade'"
        Assert-Refused (Invoke-AgainstFake 'Done' '-Apply' 'Target:sprk_loadedby:contact') "a lookup to 'contact'"
    }
    It 'an existing fallback team column that points elsewhere, or a team lookup that does not restrict: <With>' -TestCases @(
        @{ With = 'Target:sprk_fallbackteam:systemuser'; Why = "sprk_fallbackteam is a lookup to 'systemuser', expected team only" }
        @{ With = 'Target:sprk_approvedfallbackteam:systemuser'; Why = "sprk_approvedfallbackteam is a lookup to 'systemuser', expected team only" }
        @{ With = 'Target:sprk_fallbackteamby:team'; Why = "sprk_fallbackteamby is a lookup to 'team', expected systemuser only" }
        @{ With = 'Delete:sprk_fallbackteam:RemoveLink'; Why = "sprk_fallbackteam delete behaviour is 'RemoveLink', expected Restrict" }
        @{ With = 'Delete:sprk_approvedfallbackteam:RemoveLink'; Why = "sprk_approvedfallbackteam delete behaviour is 'RemoveLink', expected Restrict" }
        @{ With = 'Delete:sprk_fallbackteamby:Cascade'; Why = "sprk_fallbackteamby delete behaviour is 'Cascade', expected Restrict \(or RemoveLink" }
    ) { param($With, $Why) Assert-Refused (Invoke-AgainstFake 'Done' '-Apply' $With) $Why }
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
        @{ Case = 'reader, the permission list of the profile comes back empty'; With = 'EmptyReaderPermissions'; Why = 'permissions were not read' }
        @{ Case = 'writer, held directly'; With = 'Member:prof-writer:u-mig'; Why = "Writers' as a direct member" }
        @{ Case = 'writer, through the same default team the reader accepts'; With = 'TeamOn:prof-writer:team-main'; Why = "holds 'Spaarke BFF-Managed Field Writers' through the team 'Main unit'" }
        @{ Case = 'writer, through another team'; With = 'TeamOn:prof-writer:team-extra,InTeam:team-extra:u-mig'; Why = "Writers' through the team 'Extra team'" }
    )
    It '<Case>: -Apply refuses' -TestCases $readerCases { param($Case, $With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }
    It '<Case>: -Verify fails' -TestCases $readerCases { param($Case, $With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }

    $adminCases = @(
        @{ Case = 'the platform profile, held directly'; With = "Member:$($script:Admin):u-mig"; Why = "the migration identity holds 'System Administrator \(the platform profile\)' as a direct member" }
        @{ Case = 'the platform profile, through a team'; With = "TeamOn:$($script:Admin):team-main"; Why = "the migration identity holds 'System Administrator \(the platform profile\)' through the team 'Main unit'" }
        @{ Case = 'the System Administrator role, held directly'; With = 'AdminRole:u-mig'; Why = 'the migration identity holds the System Administrator role' }
        @{ Case = 'the System Administrator role, through a team'; With = 'OrdinaryAdminByTeam'; Why = 'the migration identity holds the System Administrator role' }
    )
    It '<Case>: -Apply refuses' -TestCases $adminCases { param($Case, $With, $Why) Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' $With) $Why }
    It '<Case>: -Verify fails' -TestCases $adminCases { param($Case, $With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }
    It 'refuses when the members of the platform profile, or the roles of the identity, cannot be read' {
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', 'profiles\(572329c1')) 'System Administrator field security profile could not be read'
        Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', 'u-mig\)/systemuserroles')) 'whether the migration identity holds the System Administrator role could not be read'
    }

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
        $r = Invoke-AgainstFake 'Done' '-Apply' 'AuditOff:sprk_loadedby,NoPerm:prof-mig:sprk_approval' @('-LoadingAfterWrites', '1')
        $r.Exit | Should Be '2'; @($r.Writes | Where-Object { $_ -match 'audit' }).Count | Should Be 0
    }
}

# A refusal changes nothing, so a column that an earlier run left half-done stays closed to its writers until somebody acts.
Describe '-Apply: a refusal names every column that is secured without exactly its grants' {
    $half = 'NoPerm:prof-reader:sprk_approval'
    It 'refused by <Case>' -TestCases @(
        @{ Case = 'an active stage run'; With = 'RunStatus:1'; Why = 'stage run run-x is active' }
        @{ Case = 'a loading batch'; With = 'BatchStatus:100000004'; Why = 'batch batch-x is Loading' }
        @{ Case = 'an unrelated conflict'; With = 'Unsecured:sprk_stagedby'; Why = 'sprk_stagedby is not field-secured' }
        @{ Case = 'a missing member'; With = 'NotMember:prof-mig:u-mig'; Why = 'No column was secured' }
    ) {
        param($Case, $With, $Why)
        $r = Invoke-AgainstFake 'Done' '-Apply' "$half,$With"
        Assert-Refused $r $Why
        $r.Text | Should Match 'RECOVERY REQUIRED NOW - 1 column\(s\) are field-secured WITHOUT exactly their grants'
        $r.Text | Should Match "Summary: .*\n+RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval: field-secured=True; .*'$($script:Reader)' has NO permission"
    }
    It 'names each one, a wrong and an unplanned permission included' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'RunStatus:1,NoPerm:prof-shared:sprk_batchstatus,Perm:prof-reader:sprk_approval:404,OtherProfile,Perm:prof-else:sprk_reporthash:400'
        Assert-Refused $r 'stage run run-x is active'
        @([regex]::Matches($r.Text, '(?m)^RECOVERY REQUIRED NOW - sprk_importbatch\.(\w+): ') | ForEach-Object { $_.Groups[1].Value }) -join ',' | Should Be 'sprk_approval,sprk_batchstatus,sprk_reporthash'
        $r.Text | Should Match "(?m)^RECOVERY .*sprk_approval: .*is read=4 create=0 update=4; expected read=4 create=0 update=0"
        $r.Text | Should Match "(?m)^RECOVERY .*sprk_reporthash: .*'Another profile' holds a permission on .* that is not planned"
    }
    It 'names it, too, when the load starts in the middle of the run' {
        $r = Invoke-AgainstFake 'Done' '-Apply' "Unsecured:sprk_approval,NoPerm:prof-reader:sprk_batchstatus" @('-LoadingAfterWrites', '1')
        $r.Exit | Should Be '2'; $r.Text | Should Match 'batch batch-1 is Loading'
        $r.Text | Should Match '(?m)^RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_batchstatus: '; $r.Text | Should Not Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval'
    }
    It 'names a column it cannot read as such: <Case>' -TestCases @(
        @{ Case = 'its definition'; Read = "Attributes\(LogicalName='sprk_approval'\)"; Why = '' }
        @{ Case = 'its permissions'; Read = "attributelogicalname eq 'sprk_approval'"; Why = '' }
        @{ Case = 'the profiles'; Read = "^fieldsecurityprofiles\?"; Why = '.*it is field-secured, and its permissions could not be compared' }
    ) {
        param($Case, $Read, $Why)
        $r = Invoke-AgainstFake 'Done' '-Apply' 'RunStatus:1' @('-FailRead', $Read)
        Assert-Refused $r 'stage run run-x is active'
        $r.Text | Should Match "NOT READ sprk_importbatch\.sprk_approval could not be read, so whether it is field-secured without its grants is unknown$Why"
        $r.Text | Should Not Match 'RECOVERY REQUIRED'
    }
    It 'is silent when every column is whole, or none is secured yet: <World>, <With>' -TestCases @(
        @{ World = 'Done'; With = 'RunStatus:1' }, @{ World = 'Done'; With = 'Unsecured:sprk_stagedby' }, @{ World = 'Members'; With = 'RunStatus:1' }, @{ World = 'Fresh'; With = 'RunStatus:1' }
    ) {
        param($World, $With)
        $r = Invoke-AgainstFake $World '-Apply' $With
        $r.Exit | Should Be '2'; $r.Counts[0] | Should Be 0; $r.Text | Should Not Match 'RECOVERY|NOT READ'
    }
}

Describe '-Apply: a column is never left secured without its grants' {
    It 'a refused grant (<Fail>) leaves the column unsecured, removes the grants made, and stops' -TestCases @(
        @{ Fail = 'prof-writer sprk_approvedreporthash' }, @{ Fail = 'prof-reader sprk_approvedreporthash' }, @{ Fail = 'prof-mig sprk_approvedreporthash' }
    ) {
        param($Fail)
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', "fieldpermissions $Fail ")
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
    It 'sends the unsecuring update although the stored flag reads back stale' {
        $r = Invoke-AgainstFake 'Members' '-Apply' 'SecuredReadsStale'
        $r.Exit | Should Be '1'; $r.Text | Should Match 'still reads IsSecured=False'
        ($r.Writes -join '|') | Should Match '^PUT sprk_approval secured=True\|PUT sprk_approval secured=False\|POST PublishXml'
        $r.Secured.Count | Should Be 0
        $r.Text | Should Not Match 'RECOVERY REQUIRED'
    }
    It 'calls for recovery when the unsecuring update is <Case>, whatever the column reads' -TestCases @(
        @{ Case = 'refused, on a stale read'; With = 'SecuredReadsStale'; More = @('-FailWrite', 'PUT sprk_approval secured=False') }
        @{ Case = 'accepted and not confirmed'; With = 'UnsecureNotKept'; More = @('-FailWrite', 'fieldpermissions prof-reader sprk_approval ') }
        @{ Case = 'refused, after a refused securing update'; With = ''; More = @('-FailWrite', 'PUT sprk_approval ') }
    ) {
        param($Case, $With, $More)
        $r = Invoke-AgainstFake 'Members' '-Apply' $With $More
        $r.Exit | Should Be '1'; $r.Text | Should Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval: field-secured='
        $r.Text | Should Not Match 'REVERTED'
        $r.Writes[-1] | Should Be 'PUT sprk_approval secured=False'
    }
    It 'sends the unsecuring update although the status options cannot be read' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'Unsecured:sprk_batchstatus' @('-FailRead', "sprk_batchstatus'\)/.*expand=OptionSet\(", '-FailReadAfterWrites', '1')
        $r.Exit | Should Be '1'; $r.Text | Should Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_batchstatus'
        ($r.Writes -join '|') | Should Be 'PUT sprk_batchstatus secured=True|PUT sprk_batchstatus secured=False'
        $r.Secured -contains 'sprk_batchstatus' | Should Be $false
    }
    It 'sends no unsecuring update when no securing one was sent' {
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailRead', "sprk_approval'\)/Microsoft")
        $r.Exit | Should Be '1'; $r.Text | Should Match 'no update of sprk_importbatch\.sprk_approval was sent'
        @($r.Writes | Where-Object { $_ -like 'PUT *' }).Count | Should Be 0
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
        $r.Secured.Count | Should Be 14
        @($r.Writes | Where-Object { $_ -eq 'POST fieldpermissions prof-writer sprk_approval 4/4/4' }).Count | Should Be 1
        (@($r.Perms | Where-Object { $_ -match '^prof-\w+ sprk_approval ' }) -join '|') | Should Be 'prof-writer sprk_approval 4/4/4|prof-reader sprk_approval 4/0/0|prof-mig sprk_approval 4/0/0'
    }
    It 'a second -Apply completes a run that stopped between columns, or right after a lookup was created' {
        foreach ($f in 'PUT sprk_triggerpolicyhash', 'PUT sprk_loadedby secured=False audit on', 'PUT sprk_loadedby secured=True', 'sprk_FallbackTeamBy ', 'PUT sprk_approvedfallbackteam secured=False audit on', 'PUT sprk_approvedfallbackteam secured=True') {
            $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', $f, '-Runs', '2')
            ($r.Exits -join ',') | Should Be '1,0'
            $r.Secured.Count | Should Be 14
            $r.Text | Should Match 'delete=Restrict audit=on'
            @($r.Perms | Where-Object { $_ -like 'prof-*' -and $_ -notlike '*sprk_other*' }).Count | Should Be 52
        }
    }
    It 'a column found secured without a grant, whose grant fails, stays as found and is named loudly' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'NoPerm:prof-mig:sprk_approval' @('-FailWrite', 'fieldpermissions prof-mig')
        $r.Exit | Should Be '1'; $r.Text | Should Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval'
        $r.Secured.Count | Should Be 14
        ($r.Writes -join '|') | Should Be 'POST fieldpermissions prof-mig sprk_approval 4/0/0'
    }
    It 'on a column found secured, a failed grant keeps the planned grants that read back right' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'NoPerm:prof-writer:sprk_approval,NoPerm:prof-mig:sprk_approval' @('-FailWrite', 'fieldpermissions prof-mig')
        $r.Exit | Should Be '1'; $r.Text | Should Match 'RECOVERY REQUIRED NOW - sprk_importbatch\.sprk_approval'
        ($r.Writes -join '|') | Should Be 'POST fieldpermissions prof-writer sprk_approval 4/4/4|POST fieldpermissions prof-mig sprk_approval 4/0/0'
        ($r.Perms -contains 'prof-writer sprk_approval 4/4/4') | Should Be $true
    }
    It 'on a column found secured, only the grant that is stored wrong is removed' {
        $r = Invoke-AgainstFake 'Done' '-Apply' 'NoPerm:prof-writer:sprk_approval,NoPerm:prof-mig:sprk_approval,Stored:prof-mig:404'
        $r.Exit | Should Be '1'
        @($r.Writes | Where-Object { $_ -like 'DELETE *' }) -join '|' | Should Be 'DELETE fieldpermissions prof-mig sprk_approval'
        @($r.Perms | Where-Object { $_ -match '^prof-\w+ sprk_approval ' }) -join '|' | Should Be 'prof-reader sprk_approval 4/0/0|prof-writer sprk_approval 4/4/4'
    }
    It 'a refused grant on <Column> leaves the column as the other script secured it, publishes and exits 1; the next run completes it' -TestCases @($script:JobReads | ForEach-Object { @{ Column = $_ } }) {
        param($Column)
        $r = Invoke-AgainstFake 'Members' '-Apply' '' @('-FailWrite', "fieldpermissions prof-mig $Column", '-Runs', '2')
        ($r.Exits -join ',') | Should Be '1,0'; $r.PersonsSecured | Should Be 6; $r.Secured.Count | Should Be 14
        $r.Text | Should Match "$(Get-Tag $Column) stays secured, as $(Get-Owner $Column) requires"; $r.Text | Should Not Match 'RECOVERY REQUIRED'
        @($r.Writes | Where-Object { $_ -like 'POST PublishXml*' }).Count | Should Be 2
        ($r.Perms -contains "prof-mig $Column 4/0/0") | Should Be $true
    }
    It 'a publish that fails after another error is reported too, the first cause last with its exit code: <Case>' -TestCases @(
        @{ Case = 'an error'; More = @('-FailWrite', 'fieldpermissions prof-mig sprk_approval ;;PublishXml'); Exit = '1'; Last = 'ERROR: .*fieldpermissions prof-mig sprk_approval' }
        @{ Case = 'a refusal'; More = @('-LoadingAfterWrites', '2', '-FailWrite', 'PublishXml'); Exit = '2'; Last = 'REFUSED: batch batch-1 is Loading' }
    ) {
        param($Case, $More, $Exit, $Last)
        $r = Invoke-AgainstFake 'Members' '-Apply' '' $More
        $r.Exit | Should Be $Exit
        $r.Text | Should Match "(?s)FAIL +the changes above are made but sprk_importbatch could not be published.*$Last"
        [regex]::Matches($r.Text, '(?m)^(ERROR|REFUSED): ').Count | Should Be 1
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
    It 'fails when only <Column> does not exist' -TestCases @(@($script:Created.Column) + 'sprk_triggerpolicy' | ForEach-Object { @{ Column = $_ } }) {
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
        @{ With = 'NoPerm:prof-mig:sprk_approvedfallbackteam'; Why = "Migration Field Readers' has no permission on sprk_importbatch\.sprk_approvedfallbackteam" }
        @{ With = 'Perm:prof-mig:sprk_fallbackteam:404'; Why = 'Migration Field Readers. on sprk_importbatch\.sprk_fallbackteam is read=4 create=0 update=4' }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_fallbackteamby:440,TeamOn:prof-else:team-main'; Why = 'create=yes update=no for the ordinary user on sprk_importbatch\.sprk_fallbackteamby' }
        @{ With = 'Delete:sprk_loadedby:Cascade'; Why = "delete behaviour is 'Cascade'" }
        @{ With = 'Delete:sprk_fallbackteam:RemoveLink'; Why = "1 gap\(s\):\s+- sprk_importbatch\.sprk_fallbackteam delete behaviour is 'RemoveLink', expected Restrict" }
        @{ With = 'AuditOff:sprk_loadedby'; Why = '1 gap\(s\):\s+- sprk_importbatch\.sprk_loadedby auditing is off' }
        @{ With = 'AuditOff:sprk_fallbackteam'; Why = '1 gap\(s\):\s+- sprk_importbatch\.sprk_fallbackteam auditing is off' }
        @{ With = 'AuditOff:sprk_fallbackteamby'; Why = '1 gap\(s\):\s+- sprk_importbatch\.sprk_fallbackteamby auditing is off' }
        @{ With = 'AuditOff:sprk_approvedfallbackteam'; Why = '1 gap\(s\):\s+- sprk_importbatch\.sprk_approvedfallbackteam auditing is off' }
        @{ With = 'NoAnswer'; Why = 'the platform answers read=unknown create=unknown update=unknown for the ordinary user' }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_approval:440,TeamOn:prof-else:team-main'; Why = 'create=yes update=no for the ordinary user on sprk_importbatch\.sprk_approval' }
        @{ With = 'NoUser:0dd00000-0000-4000-8000-000000000001'; Why = 'no such user' }
        @{ With = 'OrdinaryDisabled'; Why = 'is disabled' }
        @{ With = 'OrdinaryIsApp'; Why = 'is an application user' }
        @{ With = 'OrdinaryAdmin'; Why = 'holds the System Administrator role' }
        @{ With = 'OrdinaryAdminByTeam'; Why = 'holds the System Administrator role' }
        @{ With = 'Unsecured:sprk_stagedby'; Why = 'sprk_stagedby is not field-secured: run Setup-OnboardingBatchSchema.ps1 -Apply first' }
        @{ With = 'NoPerm:prof-mig:sprk_stagedby'; Why = "Migration Field Readers' has no permission on sprk_importbatch\.sprk_stagedby" }
        @{ With = 'NoPerm:prof-mig:sprk_stagedby,NoPerm:prof-reader:sprk_stagedby'; Why = 'the platform answers read=unknown create=unknown update=unknown for the migration identity on sprk_importbatch\.sprk_stagedby' }
        @{ With = 'OtherProfile,Perm:prof-else:sprk_stagedby:404,Member:prof-else:u-mig'; Why = 'update=yes for the migration identity on sprk_importbatch\.sprk_stagedby' }
        @{ With = "TeamOn:$($script:Admin):team-other"; Why = "1 gap\(s\):\s+- the platform's System Administrator field security profile has a member it may not have: the team 'Other unit'" }
        @{ With = "Member:$($script:Admin):0dd00000-0000-4000-8000-000000000001"; Why = "has a member without the System Administrator role: 'Ordinary'" }
        @{ With = 'NoRole:u-admin'; Why = "has a member without the System Administrator role: 'Administrator'" }
    ) { param($With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }

    # What the job reads (uac-r2, 2026-12-25): readable, not writable, secured, and the BFF profiles' permissions whole.
    It '<Column> <Case>' -TestCases @($script:JobReads | ForEach-Object {
            $tag = Get-Tag $_
            @{ Column = $_; Case = 'without the migration readers'' permission'; With = "NoPerm:prof-mig:$_"; Why = "Migration Field Readers' has no permission on $tag; expected read=4 create=0 update=0" }
            @{ Column = $_; Case = 'not readable by the migration identity'; With = "NoPerm:prof-mig:$_,NoPerm:prof-reader:$_"; Why = "the platform answers read=unknown create=unknown update=unknown for the migration identity on $tag" }
            @{ Column = $_; Case = 'left out of the platform''s answer'; With = "NoAnswerFor:$_"; Why = "the platform answers read=unknown create=unknown update=unknown for the migration identity on $tag" }
            @{ Column = $_; Case = 'writable by the migration identity (update)'; With = "OtherProfile,Perm:prof-else:${_}:404,Member:prof-else:u-mig"; Why = "the platform answers read=yes create=no update=yes for the migration identity on $tag" }
            @{ Column = $_; Case = 'writable by the migration identity (create)'; With = "Perm:prof-mig:${_}:440"; Why = "the platform answers read=yes create=yes update=no for the migration identity on $tag" }
            @{ Column = $_; Case = 'not secured'; With = "Unsecured:$_"; Why = "$tag is not field-secured: run $(Get-Owner $_) first" }
            @{ Column = $_; Case = 'missing'; With = "NoColumn:$_"; Why = "$tag does not exist: run $(Get-Owner $_) first" }
        }) { param($Column, $Case, $With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }
    It 'fails when a permission of a BFF profile is missing or wrong on <Column>' -TestCases @($script:Persons | ForEach-Object { @{ Column = $_ } }) {
        param($Column)
        $tag = Get-Tag $Column
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "NoPerm:prof-writer:$Column") "'$($script:Writer)' has no permission on $tag"
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "NoPerm:prof-reader:$Column") "'$($script:Reader)' has no permission on $tag"
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "Perm:prof-writer:${Column}:404") "'$($script:Writer)' on $tag is read=4 create=0 update=4; expected read=4 create=4 update=4"
    }
    It 'fails when the migration readers hold Read on <Column>' -TestCases @($script:NoAccess | ForEach-Object { @{ Column = $_ } }) {
        param($Column)
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "Perm:prof-mig:${Column}:400") "1 gap\(s\):\s+- 'Spaarke Onboarding Migration Field Readers' holds a permission on $(Get-Tag $Column) that is not planned"
    }

    It '<Column> <Case>' -TestCases @($script:NoAccess | ForEach-Object {
            @{ Column = $_; Case = 'writable by the migration identity (update)'; With = "OtherProfile,Perm:prof-else:${_}:404,Member:prof-else:u-mig"; Why = "the platform answers create=no update=yes for the migration identity on sprk_importbatch\.$_" }
            @{ Column = $_; Case = 'writable by the migration identity (create)'; With = "OtherProfile,Perm:prof-else:${_}:440,Member:prof-else:u-mig"; Why = "the platform answers create=yes update=no for the migration identity on sprk_importbatch\.$_" }
            @{ Column = $_; Case = 'not secured'; With = "Unsecured:$_"; Why = "sprk_importbatch\.$_ is not field-secured" }
            @{ Column = $_; Case = 'missing'; With = "NoColumn:$_"; Why = "sprk_importbatch\.$_ does not exist" }
            @{ Column = $_; Case = 'left out of the platform''s answer though the identity holds the reader profile'; With = "NoAnswerFor:$_"; Why = "the platform answers create=unknown update=unknown for the migration identity on sprk_importbatch\.$_" }
            @{ Column = $_; Case = 'without values in the platform''s answer'; With = "NotInTeam:team-main:u-mig,UnknownAnswerFor:$_"; Why = "the platform answers create=unknown update=unknown for the migration identity on sprk_importbatch\.$_" }
        }) { param($Column, $Case, $With, $Why) Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' $With) $Why }
    It 'fails when the definition or the permissions of <Column> cannot be read' -TestCases @($script:Persons + @('sprk_approval', 'sprk_loadedby', 'sprk_fallbackteam') | ForEach-Object { @{ Column = $_ } }) {
        param($Column)
        $table, $name = (Get-Tag $Column) -split '\\\.'
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', "LogicalName='$table'\)/Attributes\(LogicalName='$name'\)")) "1 gap\(s\):\s+- $(Get-Tag $Column) could not be read"
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', "entityname eq '$table' and attributelogicalname eq '$name'")) "1 gap\(s\):\s+- the permissions on $(Get-Tag $Column) could not be read"
    }
    It 'passes when the migration identity holds no reader profile: the answer then leaves the three columns out' {
        $r = Invoke-AgainstFake 'Done' '-Verify' 'NotInTeam:team-main:u-mig'
        $r.Exit | Should Be '0'; $r.Text | Should Match 'VERIFY PASS'
    }

    It 'fails when <Column> is shared on one record' -TestCases @(($script:Order + $script:Persons) | ForEach-Object { @{ Column = $_ } }) {
        param($Column)
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "Share:$Column") "1 gap\(s\):\s+- $(Get-Tag $Column) is shared on single records \(1 "
    }
    It 'fails when the shares of a column, or its metadata id, cannot be read' {
        $r = Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', '^principalobjectattributeaccessset')
        Assert-Gap $r '20 gap\(s\):'
        foreach ($c in $script:Order + $script:Persons) { $r.Text | Should Match "the shares of $(Get-Tag $c) on records could not be read" }
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' 'NoShareList') 'the shares of sprk_importbatch\.sprk_approval on records could not be read .*is incomplete: it holds no list'
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' 'NoMetadataId:sprk_releasedby') 'the metadata id of sprk_importbatch\.sprk_releasedby could not be read'
    }
    It 'fails when the members of the platform profile, or the roles of one, cannot be read' {
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', 'profiles\(572329c1')) 'System Administrator field security profile could not be read'
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', 'u-admin\)/systemuserroles')) "the roles of 'Administrator', a member of the platform's System Administrator field security profile, could not be read"
    }
    It 'fails when the platform cannot be asked' { Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' '' @('-FailRead', 'RetrievePrincipalAttributePrivileges')) 'could not be asked what the ordinary user may do' }
    It 'accepts sprk_loadedby with RemoveLink, and says so' { $r = Invoke-AgainstFake 'Done' '-Verify' 'Delete:sprk_loadedby:RemoveLink'; $r.Exit | Should Be '0'; $r.Text | Should Match 'sprk_loadedby deletes as RemoveLink' }
    It 'accepts sprk_fallbackteamby with RemoveLink, and says so' { $r = Invoke-AgainstFake 'Done' '-Verify' 'Delete:sprk_fallbackteamby:RemoveLink'; $r.Exit | Should Be '0'; $r.Text | Should Match 'sprk_fallbackteamby deletes as RemoveLink' }
}

# The fake gives one row per page. In each world here the first page is as it should be and the offending row comes later.
Describe 'paging: a row on a later page is seen' {
    It 'a second team of the migration identity that holds the reader profile' { Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' 'InTeam:team-extra:u-mig,TeamOn:prof-reader:team-extra') 'through 2 teams' }
    It 'a write among the permissions of the reader profile' { Assert-Refused (Invoke-AgainstFake 'Members' '-Apply' 'ReaderWritesElsewhere:update') 'more than read on sprk_matter.sprk_elsewhere' }
    It 'an unplanned permission on a column' { Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' 'OtherProfile,Perm:prof-else:sprk_approval:400') "'Another profile' holds a permission on sprk_importbatch\.sprk_approval that is not planned" }
    It 'an extra user and an extra team in a profile' {
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' 'Member:prof-mig:u-bff1') "Migration Field Readers' has an extra member: the application user 'BFF one'"
        Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' "TeamOn:$($script:Admin):team-other,TeamOn:$($script:Admin):team-extra") "may not have: the team 'Extra team'"
    }
    It 'a second share of a column' { Assert-Gap (Invoke-AgainstFake 'Done' '-Verify' 'Share:sprk_approval,Share:sprk_approval') 'shared on single records \(2 ' }
}

Describe '-Rollback' {
    $r = Invoke-AgainstFake 'Done' '-Rollback' '' @('-NoIds', '-Runs', '2')
    It 'unsecures the fourteen columns, the approval group last and sprk_approval last of all, and does nothing else' {
        $r.Exits[0] | Should Be '0'; $r.Secured.Count | Should Be 0
        $order = @($r.Writes | Where-Object { $_ -match '^PUT \w+ secured=False$' } | ForEach-Object { ($_ -split ' ')[1] })
        ($order -join ',') | Should Be ($script:Order[13..0] -join ',')
        $order[-1] | Should Be 'sprk_approval'
        $r.Counts[0] | Should Be 15
        $r.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'keeps the four lookups, the permissions, the profiles and their members' {
        foreach ($c in $script:Created.Column) { $r.Text | Should Match "RUNNER-ATTR: $c delete=Restrict" }
        @($r.Perms | Where-Object { $_ -like 'prof-*' -and $_ -notlike '*sprk_other*' }).Count | Should Be 52
        $r.Text | Should Match 'RUNNER-MEMBER: prof-mig u-mig'
    }
    It 'leaves the person columns secured' { $r.PersonsSecured | Should Be 6; @($r.Writes | Where-Object { $_ -match 'stagedby|createdbyperson|requestedby|releasedby|rolledbackby' }).Count | Should Be 0 }
    It 'a second -Rollback only publishes' { $r.Exits[1] | Should Be '0'; $r.Counts[1] | Should Be 1; $r.Writes[-1] | Should Match '^POST PublishXml' }
    It 'refuses before any write: <With>' -TestCases @(
        @{ With = 'BatchStatus:100000004'; Why = 'batch batch-x is Loading' }, @{ With = 'RunStatus:0'; Why = 'stage run run-x is active' }
        @{ With = 'BatchStatus:'; Why = 'status of batch batch-x cannot be read' }, @{ With = 'RunStatus:'; Why = 'status of stage run run-x cannot be read' }
    ) { param($With, $Why) $x = Invoke-AgainstFake 'Done' '-Rollback' $With @('-NoIds'); Assert-Refused $x $Why; $x.Secured.Count | Should Be 14 }
    It 'refuses a finished rollback, too, while a stage run is active' { Assert-Refused (Invoke-AgainstFake 'Fresh' '-Rollback' 'RunStatus:1') 'stage run run-x is active' }
    It 'refuses when <Read> cannot be read' -TestCases @(@{ Read = 'sprk_importbatches' }, @{ Read = 'sprk_processingjobs' }) {
        param($Read)
        Assert-Refused (Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailRead', "^$Read")) 'could not be read'
    }
    It 'asks again before each column: a load that starts mid-run stops it, and what was done is published' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-LoadingAfterWrites', '2')
        $x.Exit | Should Be '2'; $x.Text | Should Match 'batch batch-1 is Loading'
        ($x.Secured -join ',') | Should Be 'sprk_approval,sprk_approvedmappingversion,sprk_approvedreporthash,sprk_triggerpolicyhash,sprk_triggerpolicyrequest,sprk_batchstatus,sprk_reporthash,sprk_mappingversion,sprk_loadedby,sprk_fallbackteam,sprk_fallbackteamby,sprk_approvedfallbackteam'
        $x.Counts[0] | Should Be 3; $x.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'after a column that fails, still tries the others outside the approval group, never starts that group, and exits 1 naming every column left secured' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailWrite', 'PUT sprk_reporthash')
        $x.Exit | Should Be '1'; $x.Text | Should Match 'not rolled back:\s+- sprk_importbatch\.sprk_reporthash'
        @($x.Writes | Where-Object { $_ -like 'PUT *' } | ForEach-Object { ($_ -split ' ')[1] } | Select-Object -Unique) -join ',' | Should Be 'sprk_statuschangedon,sprk_triggerpolicy,sprk_mappingversion,sprk_reporthash,sprk_batchstatus,sprk_approvedfallbackteam,sprk_fallbackteamby,sprk_fallbackteam,sprk_loadedby'
        ($x.Secured -join ',') | Should Be (($script:Approval + 'sprk_reporthash') -join ',')
        $x.Text | Should Match "Left field-secured: $(($script:Approval + 'sprk_reporthash' | ForEach-Object { "sprk_importbatch\.$_" }) -join ', ')\."
        $x.Writes[-1] | Should Match '^POST PublishXml'
    }
    It 'stops inside the approval group, too: sprk_approval stays secured while another approval column is' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailWrite', 'PUT sprk_triggerpolicyhash')
        $x.Exit | Should Be '1'; ($x.Secured -join ',') | Should Be 'sprk_approval,sprk_approvedmappingversion,sprk_approvedreporthash,sprk_triggerpolicyhash'
        @($x.Writes | Where-Object { $_ -match '^PUT sprk_(approval|approvedmappingversion|approvedreporthash) ' }).Count | Should Be 0
    }
    It 'names a column whose state cannot be read as such, and starts no approval column' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailRead', "Attributes\(LogicalName='sprk_reporthash'\)")
        $x.Exit | Should Be '1'; $x.Text | Should Match 'Left field-secured: .*sprk_importbatch\.sprk_reporthash \(its state could not be read'
        ($x.Secured -join ',') | Should Be (($script:Approval + 'sprk_reporthash') -join ',')
    }
    It 'reports a failed publish as well as the column that failed, the column last' {
        $x = Invoke-AgainstFake 'Done' '-Rollback' '' @('-FailWrite', 'PUT sprk_reporthash;;PublishXml')
        $x.Exit | Should Be '1'; $x.Text | Should Match '(?s)FAIL +the changes above are made but sprk_importbatch could not be published.*ERROR: not rolled back:\s+- sprk_importbatch\.sprk_reporthash'
    }
}
