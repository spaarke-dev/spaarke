<#
.SYNOPSIS
    spaarke-data-onboarding-r1, task 021 (FR-29, NFR-08) - the "Spaarke Onboarding Migration" role plan and the migration application
    user's operations, shared by Deploy-OnboardingMigrationRole.ps1 and Set-OnboardingMigrationUser.ps1.

.DESCRIPTION
    Two parts:

    1. The PURE plan builder (no network): New-OnboardingMigrationRolePlan returns every privilege the role holds, with its depth and
       reason, and Assert-OnboardingMigrationRolePlan refuses (fail closed, named error) any plan that holds a bypass privilege, Delete,
       Share, a table outside the lists, a privilege or depth outside the rules, or prvOverrideCreatedOnCreatedBy without a reason. The
       table is the uac-r2 ruling of 2026-12-08 (projects/spaarke-data-onboarding-r1/notes/migration-role-privileges.md lists each row).

    2. The application user's operations (Invoke-OnboardingMigrationUser: DryRun / Apply / Verify / Remove) and the default-team Read
       preflight. Every Dataverse call goes through ONE seam, Invoke-OnboardingDv, which calls the transport the script sets with
       Set-OnboardingDvTransport (the operator's az token through EbillingSchema.psm1 Invoke-Dv). Pester sets a fake transport, so no
       test reaches the network.

    Refusals are thrown as exceptions whose Data['Code'] is a stable code (onboarding.role.* / onboarding.user.* / onboarding.env.*) and
    whose message starts with that code. The scripts map a coded refusal to exit 2 (escalation: nothing further written).

    No secret, certificate or Key Vault value is read, written or stored here: the identity's client id and object id are public ids.

.NOTES
    Project: spaarke-data-onboarding-r1, task 021. Reference: scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 (role script shape);
    src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/DataverseAppUserGraphParity/DataverseWebApiAppUserCreator.cs (H10:
    the user in the customer's unit, the role copy of that unit, never moved, auth-v4 section 10.4 object-id match).
#>

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------------------------------------------
# Constants (the role id is fixed: Set-OnboardingMigrationUser.ps1 finds the role's business-unit copy through it)
# ---------------------------------------------------------------------------------------------------------------

$script:RoleId = '743346f6-f4ef-4fcc-b6b0-b7185a301e82'
$script:RoleName = 'Spaarke Onboarding Migration'
$script:DevUrl = 'https://spaarkedev1.crm.dynamics.com'

# Task 012's eight landing tables (Setup-OnboardingLandingSchema.ps1 $Targets, design section 6.2 order). A Pester test keeps them equal.
$script:R1Tables = @('sprk_organization', 'contact', 'sprk_matter', 'sprk_project', 'sprk_externalidentifier', 'sprk_event', 'sprk_communication', 'sprk_document')
# Task 011's batch bookkeeping. The job creates these rows itself and sets no owner, so they are owned by the application user: no Assign.
$script:BatchTables = @('sprk_importbatch', 'sprk_processingjob')
# The reference tables R1 rows bind (Q-021-1, uac-r2 ruling). sprk_recordtype_ref is OUT until task 015 derives the regarding pair.
$script:ReferenceTables = @('sprk_mattertype_ref', 'sprk_practicearea_ref', 'sprk_eventtype_ref', 'sprk_organizationtype_ref', 'sprk_contacttype_ref', 'sprk_projecttype_ref')
$script:IdentityTables = @('systemuser', 'team', 'businessunit')
$script:OverridePrivilege = 'prvOverrideCreatedOnCreatedBy'

# The reserved business units (NFR-05): the migration user is never placed in one, nor a member of any of their teams. FIXED here, never
# a parameter (review round 1, F1). The repo knows these units by NAME only, never by a fixed id (each environment creates its own):
#   - 'Secure Record': the BFF's SecureRecordOwnerTeam.DefaultBusinessUnitName (setting SecureRecord:BusinessUnitName, default this name);
#   - 'Spaarke Direct Messages': scripts/Set-CustomerOwnerTeams.ps1's -DirectMessageBusinessUnitName default (the BFF setting
#     DirectMessage:BusinessUnitName has no default and is unset on every environment today);
#   - 'External Collaborators': the BFF's ExternalCollaboratorPlacement.BusinessUnitName constant.
# Each must resolve to exactly one unit; none, or two, refuses (fail closed). Known limit: an environment that renamed one is not seen.
$script:ReservedBusinessUnitNames = @('Secure Record', 'Spaarke Direct Messages', 'External Collaborators')

# Privileges Dataverse puts on every new role (the same list scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1 tolerates). The plan
# never asks for them; a role holding them is not out of plan.
$script:PlatformDefaults = @('prvReadPluginAssembly', 'prvReadPluginType', 'prvReadSdkMessage', 'prvReadSdkMessageProcessingStep',
    'prvReadSdkMessageProcessingStepImage', 'prvCreateSharePointData', 'prvReadSharePointData', 'prvWriteSharePointData', 'prvReadSharePointDocument')

# The rules: table -> verb -> depth. The ONLY privileges a plan may hold (plus the override, with a reason).
function Get-OnboardingMigrationRoleRules {
    $rules = [ordered]@{}
    foreach ($t in $script:R1Tables) {
        $rules[$t] = [ordered]@{ Create = 'Deep'; Read = 'Deep'; Write = 'Deep'; Append = 'Deep'; AppendTo = 'Deep'; Assign = 'Deep' }
    }
    foreach ($t in $script:BatchTables) {
        $rules[$t] = [ordered]@{ Create = 'Deep'; Read = 'Deep'; Write = 'Deep'; Append = 'Deep'; AppendTo = 'Deep' }
    }
    foreach ($t in $script:ReferenceTables) { $rules[$t] = [ordered]@{ Read = 'Global'; AppendTo = 'Global' } }
    $rules['systemuser'] = [ordered]@{ Read = 'Deep' }
    $rules['team'] = [ordered]@{ Read = 'Global' }
    $rules['businessunit'] = [ordered]@{ Read = 'Global' }
    return $rules
}

function Get-OnboardingMigrationRoleConstants {
    return [pscustomobject]@{
        RoleId           = $script:RoleId
        RoleName         = $script:RoleName
        DevUrl           = $script:DevUrl
        R1Tables         = $script:R1Tables
        BatchTables      = $script:BatchTables
        ReferenceTables  = $script:ReferenceTables
        IdentityTables   = $script:IdentityTables
        PlatformDefaults = $script:PlatformDefaults
        ReservedBusinessUnitNames = $script:ReservedBusinessUnitNames
    }
}

# ---------------------------------------------------------------------------------------------------------------
# Refusals
# ---------------------------------------------------------------------------------------------------------------

function New-OnboardingRefusal([string]$Code, [string]$Message) {
    $e = [System.InvalidOperationException]::new("${Code}: $Message")
    $e.Data['Code'] = $Code
    return $e
}

function Get-OnboardingRefusalCode($ErrorRecordOrException) {
    $ex = if ($ErrorRecordOrException -is [System.Management.Automation.ErrorRecord]) { $ErrorRecordOrException.Exception } else { $ErrorRecordOrException }
    while ($ex) {
        if ($ex.Data -and $ex.Data.Contains('Code')) { return [string]$ex.Data['Code'] }
        $ex = $ex.InnerException
    }
    return $null
}

# ---------------------------------------------------------------------------------------------------------------
# Environment guard (pure)
# ---------------------------------------------------------------------------------------------------------------

<#
    DEV runs need no extra parameter. Any other environment: a writing mode (-Apply, -Remove) needs -Environment naming the
    environment's host label (https://contoso.crm.dynamics.com -> contoso), typed by the operator in the command after a separate owner
    OK. A -Environment that does not match the URL is refused in every mode. Refuses before any call.
#>
function Assert-OnboardingEnvironmentGuard {
    param(
        [Parameter(Mandatory)][string]$EnvironmentUrl,
        [string]$Environment,
        [switch]$Writes
    )
    $url = $EnvironmentUrl.TrimEnd('/')
    $uri = $null
    if (-not [Uri]::TryCreate($url, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -ne 'https' -or $uri.AbsolutePath -ne '/') {
        throw (New-OnboardingRefusal 'onboarding.env.bad_url' "'$EnvironmentUrl' is not an https environment root URL. Nothing was read or written.")
    }
    $label = $uri.Host.Split('.')[0].ToLowerInvariant()
    if ($Environment -and $Environment.ToLowerInvariant() -ne $label) {
        throw (New-OnboardingRefusal 'onboarding.env.mismatch' "-Environment '$Environment' does not name $url (its label is '$label'). Nothing was read or written.")
    }
    if ($url -ne $script:DevUrl -and $Writes -and -not $Environment) {
        throw (New-OnboardingRefusal 'onboarding.env.guard' "$url is not DEV: a writing run needs the owner's separate OK and -Environment $label in the command. Nothing was read or written.")
    }
    return $url
}

# ---------------------------------------------------------------------------------------------------------------
# Plan builder (pure)
# ---------------------------------------------------------------------------------------------------------------

function Get-PrivilegeReason([string]$Table, [string]$Verb) {
    if ($script:R1Tables -contains $Table) {
        switch ($Verb) {
            'Create' { return 'the loader creates the migrated row (CreateMultiple)' }
            'Read' { return 'keyed reads before send (Create or Update), parent reads for the owner and lineage checks' }
            'Write' { return 'Update of an existing landed row (delta, correction, second-pass deferred columns)' }
            'Append' { return 'the row sets lookups (parents, _ref types, its sprk_importbatch)' }
            'AppendTo' { return 'child R1 rows point at this row (record-first lineage)' }
            'Assign' { return 'a new row is created owned by the team the batch owner route answers (FR-10), not by the application user' }
        }
    }
    if ($script:BatchTables -contains $Table) {
        switch ($Verb) {
            'Create' { return 'the job creates its own batch rows (Correction batches, task 038) and stage-run rows' }
            'Read' { return 'the job reads its batch and stage runs' }
            'Write' { return 'the job writes its stage statuses, counts, hashes and run metrics (task 011 writer split)' }
            'Append' { return 'the row sets its lookups (stage run -> batch)' }
            'AppendTo' { return 'R1 rows and stage runs point at the batch (sprk_importbatch lookup)' }
        }
    }
    if ($script:ReferenceTables -contains $Table) {
        if ($Verb -eq 'Read') { return 'resolve a code-list value by natural key' }
        return 'an R1 row may point at the reference row (no change to the reference row)'
    }
    switch ($Table) {
        'systemuser' { return 'resolve source users (user_ref) inside the application user''s subtree; no AppendTo until task 035 maps a person lookup' }
        'team' { return 'recognise the business unit default teams and the reserved teams by id' }
        'businessunit' { return 'recognise the customer unit and the reserved units by id' }
    }
    return ''
}

<#
    The role's privileges for the given R1 tables (default: all eight). Without -IncludeCreatedOnOverride, prvOverrideCreatedOnCreatedBy is
    not in the plan; with it, -Reason is required (D-ON-12 is open). The result is asserted before it is returned.
#>
function New-OnboardingMigrationRolePlan {
    param(
        [string[]]$R1Tables = $script:R1Tables,
        [switch]$IncludeCreatedOnOverride,
        [string]$Reason
    )
    if ($IncludeCreatedOnOverride -and [string]::IsNullOrWhiteSpace($Reason)) {
        throw (New-OnboardingRefusal 'onboarding.role.override_reason_missing' "-IncludeCreatedOnOverride needs -Reason (D-ON-12 is open; the reason is recorded in notes/migration-role-privileges.md). Nothing was written.")
    }
    foreach ($t in $R1Tables) {
        if ($script:R1Tables -notcontains $t) {
            throw (New-OnboardingRefusal 'onboarding.role.table_out_of_list' "'$t' is not one of task 012's R1 tables. Nothing was written.")
        }
    }
    $rules = Get-OnboardingMigrationRoleRules
    $plan = [System.Collections.Generic.List[object]]::new()
    foreach ($t in $rules.Keys) {
        if ($script:R1Tables -contains $t -and $R1Tables -notcontains $t) { continue }
        foreach ($v in $rules[$t].Keys) {
            $plan.Add([pscustomobject]@{ Table = $t; Verb = $v; Depth = $rules[$t][$v]; Privilege = $null; Reason = (Get-PrivilegeReason $t $v) })
        }
    }
    if ($IncludeCreatedOnOverride) {
        $plan.Add([pscustomobject]@{ Table = $null; Verb = $null; Depth = 'Global'; Privilege = $script:OverridePrivilege; Reason = "D-ON-12 created-on/created-by override: $Reason" })
    }
    Assert-OnboardingMigrationRolePlan -Plan $plan -AllowCreatedOnOverride:$IncludeCreatedOnOverride
    return $plan.ToArray()
}

<#
    Fail closed: every entry must be allowed by the rules. Entries carry Table + Verb + Depth, and once resolved against the environment
    a Privilege name too (both are checked). A non-table entry may only be the override, and only when allowed.
#>
function Assert-OnboardingMigrationRolePlan {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Plan,
        [switch]$AllowCreatedOnOverride
    )
    $rules = Get-OnboardingMigrationRoleRules
    foreach ($p in $Plan) {
        $name = [string]$p.Privilege
        $label = if ($name) { $name } else { "$($p.Verb) on $($p.Table)" }
        if ($name -match '(?i)bypass') {
            throw (New-OnboardingRefusal 'onboarding.role.bypass_privilege' "$name is a bypass privilege; the migration role never holds one (FR-29, ADR-028).")
        }
        if ($p.Verb -eq 'Delete' -or $name -match '^(?i)prvDelete') {
            throw (New-OnboardingRefusal 'onboarding.role.delete_privilege' "$label is a Delete privilege; the migration role holds no Delete (rollback's identity is task 062's).")
        }
        if ($p.Verb -eq 'Share' -or $name -match '^(?i)prvShare') {
            throw (New-OnboardingRefusal 'onboarding.role.share_privilege' "$label is a Share privilege; the migration role holds no Share.")
        }
        if (-not $p.Table) {
            if ($name -ne $script:OverridePrivilege) {
                throw (New-OnboardingRefusal 'onboarding.role.privilege_out_of_list' "$label is not on any R1, batch, reference or identity table, and is not the created-on override.")
            }
            if (-not $AllowCreatedOnOverride) {
                throw (New-OnboardingRefusal 'onboarding.role.override_not_requested' "$name is in the plan without -IncludeCreatedOnOverride and -Reason.")
            }
            if ($p.Depth -ne 'Global') {
                throw (New-OnboardingRefusal 'onboarding.role.depth_out_of_list' "$name can only be held at Global; the plan says $($p.Depth).")
            }
            continue
        }
        if (-not $rules.Contains([string]$p.Table)) {
            throw (New-OnboardingRefusal 'onboarding.role.table_out_of_list' "'$($p.Table)' is outside the R1, batch, reference and identity lists ($label).")
        }
        # AppendTo before Append: the alternation takes the first branch that matches.
        if ($name -and $name -match '^(?i)prv(Create|Read|Write|AppendTo|Append|Assign)' -and $Matches[1] -ne $p.Verb) {
            throw (New-OnboardingRefusal 'onboarding.role.privilege_out_of_list' "$name does not match the entry's verb $($p.Verb) on $($p.Table).")
        }
        if (-not $rules[[string]$p.Table].Contains([string]$p.Verb)) {
            throw (New-OnboardingRefusal 'onboarding.role.privilege_out_of_list' "$label is not allowed: on $($p.Table) the role holds only $(@($rules[[string]$p.Table].Keys) -join ', ').")
        }
        $wanted = $rules[[string]$p.Table][[string]$p.Verb]
        if ($p.Depth -ne $wanted) {
            throw (New-OnboardingRefusal 'onboarding.role.depth_out_of_list' "$label is planned at $($p.Depth); the ruling sets $wanted.")
        }
    }
}

# The privilege-name suffix of a table: its SchemaName, except systemuser, whose privileges are prv*User.
function Get-PrivilegeSuffix([string]$Table, [string]$SchemaName) {
    if ($Table -eq 'systemuser') { return 'User' }
    return $SchemaName
}

<#
    Pure comparison of the plan (resolved: each entry has Privilege and PrivilegeId) with what a role holds (privilege id -> {Name, Depth}).
    Returns ToAdd (missing or held lower), Deeper (held deeper than planned: never lowered), OutOfPlan (held, not planned, not a platform
    default: never removed) and Held.
#>
function Compare-OnboardingRolePrivileges {
    param(
        [Parameter(Mandatory)][object[]]$Plan,
        [Parameter(Mandatory)][AllowEmptyCollection()][hashtable]$Held
    )
    $rank = @{ Basic = 0; Local = 1; Deep = 2; Global = 3 }
    $toAdd = @(); $deeper = @(); $ok = @()
    foreach ($p in $Plan) {
        $id = ([string]$p.PrivilegeId).ToLowerInvariant()
        if (-not $Held.ContainsKey($id)) { $toAdd += $p; continue }
        $d = [string]$Held[$id].Depth
        if ($rank[$d] -lt $rank[$p.Depth]) { $toAdd += $p }
        elseif ($rank[$d] -gt $rank[$p.Depth]) { $deeper += $p }
        else { $ok += $p }
    }
    $planned = @($Plan | ForEach-Object { ([string]$_.PrivilegeId).ToLowerInvariant() })
    $outOfPlan = @($Held.Keys | Where-Object { $planned -notcontains $_ -and $script:PlatformDefaults -notcontains $Held[$_].Name } |
        ForEach-Object { "$($Held[$_].Name) ($($Held[$_].Depth))" } | Sort-Object)
    return [pscustomobject]@{ ToAdd = $toAdd; Deeper = $deeper; OutOfPlan = $outOfPlan; Held = $ok }
}

# ---------------------------------------------------------------------------------------------------------------
# Default-team Read preflight (pure part)
# ---------------------------------------------------------------------------------------------------------------

<#
    uac-r2 ruling 2026-12-08: for each R1 table, the customer business unit's default team must hold Read (any depth) through its roles,
    or a row assigned to it would fail (Dataverse requires the assignee to hold Read on the table). Returns the tables with no Read.
    $ReadPrivilegeNames: R1 table -> its prvRead name. $HeldPrivilegeNames: every privilege name any role of the default team holds.
#>
function Get-DefaultTeamReadGaps {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$ReadPrivilegeNames,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$HeldPrivilegeNames
    )
    $gaps = @()
    foreach ($t in $ReadPrivilegeNames.Keys) {
        if ($HeldPrivilegeNames -cnotcontains [string]$ReadPrivilegeNames[$t]) { $gaps += [string]$t }
    }
    return $gaps
}

<#
    Review round 1 (K): a row assigned to the default team can be deleted or shared by every member of it at the depth its roles hold.
    REPORTED, never refused (a question for uac-r2). $SuffixByTable: R1 table -> its privilege-name suffix (SchemaName). $Held: objects
    { Name; Depth; Role } for every privilege any role of the default team holds. Returns one line per Delete or Share on an R1 table.
#>
function Get-DefaultTeamInheritedRights {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$SuffixByTable,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Held
    )
    $found = @()
    foreach ($t in $SuffixByTable.Keys) {
        foreach ($verb in 'Delete', 'Share') {
            $want = "prv$verb$($SuffixByTable[$t])"
            foreach ($h in @($Held | Where-Object { [string]$_.Name -ceq $want })) { $found += "$verb on $t ($want, $($h.Depth), role '$($h.Role)')" }
        }
    }
    return $found
}

<#
    Review round 1 (K): who holds the migration role (the root role or a business-unit copy). Only the migration application user may:
    a team, a user that is not an application user, and - with -MigrationClientId - any user whose applicationid differs is a gap;
    without it, more than one application user is a gap. $UserHolders: objects { FullName; ApplicationId }.
#>
function Get-OnboardingRoleHolderGaps {
    param(
        [AllowEmptyCollection()][string[]]$TeamHolders = @(),
        [AllowEmptyCollection()][object[]]$UserHolders = @(),
        [string]$MigrationClientId
    )
    $gaps = @()
    if (@($TeamHolders).Count) { $gaps += "'$($script:RoleName)' is held by team(s) $(@($TeamHolders) -join ', '): only the migration application user may hold it" }
    $people = @($UserHolders | Where-Object { [string]::IsNullOrWhiteSpace([string]$_.ApplicationId) } | ForEach-Object { $_.FullName })
    if ($people.Count) { $gaps += "'$($script:RoleName)' is held by user(s) that are not application users: $($people -join ', ')" }
    $apps = @($UserHolders | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_.ApplicationId) })
    if ($MigrationClientId) {
        $want = (ConvertTo-Lower $MigrationClientId)
        $foreign = @($apps | Where-Object { (ConvertTo-Lower $_.ApplicationId) -ne $want } | ForEach-Object { "$($_.FullName) (applicationid $($_.ApplicationId))" })
        if ($foreign.Count) { $gaps += "'$($script:RoleName)' is held by application user(s) other than the migration user ${want}: $($foreign -join ', ')" }
    }
    elseif ($apps.Count -gt 1) {
        $gaps += "'$($script:RoleName)' is held by $($apps.Count) application users ($(@($apps | ForEach-Object { "$($_.FullName) (applicationid $($_.ApplicationId))" }) -join ', ')): only the migration user may hold it (pass -MigrationClientId to name it)"
    }
    return $gaps
}

# ---------------------------------------------------------------------------------------------------------------
# The Dataverse seam
# ---------------------------------------------------------------------------------------------------------------

$script:Transport = $null

function Set-OnboardingDvTransport([Parameter(Mandatory)][scriptblock]$Transport) { $script:Transport = $Transport }

# The ONE place the user operations reach Dataverse. Path is relative to /api/data/v9.2/.
function Invoke-OnboardingDv {
    param([string]$Method = 'GET', [Parameter(Mandatory)][string]$Path, $Body = $null)
    if (-not $script:Transport) { throw 'No Dataverse transport is set (Set-OnboardingDvTransport).' }
    return & $script:Transport $Method $Path $Body
}

function Get-DvValues([string]$Path) { return , @((Invoke-OnboardingDv -Path $Path).value) }

function ConvertTo-Lower($v) { if ($null -eq $v) { return '' } else { return ([string]$v).ToLowerInvariant() } }

function Assert-Guid([string]$Value, [string]$Name) {
    $g = [guid]::Empty
    if (-not [guid]::TryParse($Value, [ref]$g) -or $g -eq [guid]::Empty) {
        throw (New-OnboardingRefusal 'onboarding.user.bad_id' "$Name '$Value' is not a GUID (it is interpolated into an OData filter). Nothing was read or written.")
    }
    return $g.ToString('D')
}

function Get-ODataLiteral([string]$Value) { return [Uri]::EscapeDataString($Value.Replace("'", "''")) }

# ---------------------------------------------------------------------------------------------------------------
# Live reads (through the seam)
# ---------------------------------------------------------------------------------------------------------------

<#
    The customer's business unit (H10's rule): exactly one unit of that name, a direct child of the root, not the root, and none of the
    reserved units ($script:ReservedBusinessUnitNames, fixed; compared by id, never by name: Dataverse's name eq ignores case and accents).
    Each reserved unit must resolve to exactly one unit first: none or two refuses (onboarding.user.reserved_unit_missing / _ambiguous),
    so a missing or duplicated reserved unit can never let the target through.
#>
function Resolve-OnboardingBusinessUnit {
    param([Parameter(Mandatory)][string]$Name)
    $roots = Get-DvValues 'businessunits?$filter=_parentbusinessunitid_value eq null&$select=businessunitid&$top=2'
    if ($roots.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.business_unit' "The environment reports $($roots.Count) root business units (expected one).") }
    $rootId = ConvertTo-Lower $roots[0].businessunitid
    $reserved = [ordered]@{}
    foreach ($rn in $script:ReservedBusinessUnitNames) {
        $rows = Get-DvValues "businessunits?`$filter=name eq '$(Get-ODataLiteral $rn)'&`$select=businessunitid,name&`$top=2"
        if ($rows.Count -eq 0) {
            throw (New-OnboardingRefusal 'onboarding.user.reserved_unit_missing' "No business unit is named '$rn' (a reserved unit, NFR-05): the target cannot be proven not to be it. Nothing was written.")
        }
        if ($rows.Count -gt 1) {
            throw (New-OnboardingRefusal 'onboarding.user.reserved_unit_ambiguous' "$($rows.Count) business units answer the reserved name '$rn' (expected exactly one): the reserved unit cannot be told apart. Nothing was written.")
        }
        $rid = ConvertTo-Lower $rows[0].businessunitid
        if (-not $rid) { throw (New-OnboardingRefusal 'onboarding.user.reserved_unit_missing' "The business unit named '$rn' has no id. Nothing was written.") }
        $reserved[$rn] = $rid
    }
    $named = Get-DvValues "businessunits?`$filter=name eq '$(Get-ODataLiteral $Name)'&`$select=businessunitid,name,_parentbusinessunitid_value&`$top=2"
    if ($named.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.business_unit' "$($named.Count) business units answer the name '$Name' (expected exactly one).") }
    $id = ConvertTo-Lower $named[0].businessunitid
    foreach ($rn in $reserved.Keys) {
        if ($reserved[$rn] -eq $id) {
            throw (New-OnboardingRefusal 'onboarding.user.business_unit_reserved' "'$Name' ($id) is the reserved unit '$rn'; the migration user is never placed there (NFR-05).")
        }
    }
    if ($id -eq $rootId) {
        throw (New-OnboardingRefusal 'onboarding.user.business_unit_root' "'$Name' ($id) is the root business unit; the application user goes in the customer's main unit (H10).")
    }
    if ((ConvertTo-Lower $named[0]._parentbusinessunitid_value) -ne $rootId) {
        throw (New-OnboardingRefusal 'onboarding.user.business_unit' "'$Name' ($id) is not a direct child of the root; the application user goes in the customer's main unit (H10).")
    }
    return [pscustomobject]@{ Id = $id; Name = [string]$named[0].name; RootId = $rootId; ReservedIds = @($reserved.Values) }
}

function Get-OnboardingAppUser([Parameter(Mandatory)][string]$ClientId) {
    $rows = Get-DvValues "systemusers?`$filter=applicationid eq $ClientId&`$select=systemuserid,fullname,_businessunitid_value,azureactivedirectoryobjectid,isdisabled&`$top=2"
    if ($rows.Count -gt 1) { throw (New-OnboardingRefusal 'onboarding.user.ambiguous' "$($rows.Count) systemusers carry applicationid $ClientId (expected at most one).") }
    if ($rows.Count -eq 0) { return $null }
    $r = $rows[0]
    return [pscustomobject]@{
        Id = ConvertTo-Lower $r.systemuserid; FullName = [string]$r.fullname; BusinessUnitId = ConvertTo-Lower $r._businessunitid_value
        ObjectId = ConvertTo-Lower $r.azureactivedirectoryobjectid; IsDisabled = [bool]$r.isdisabled
    }
}

# The role's copy in the unit (Dataverse assigns a user only its own unit's roles). $null when the root role does not exist yet.
function Get-OnboardingRoleCopy([Parameter(Mandatory)][string]$BusinessUnitId) {
    $root = Get-DvValues "roles?`$filter=roleid eq $($script:RoleId)&`$select=roleid,name"
    if ($root.Count -eq 0) { return $null }
    if ([string]$root[0].name -ne $script:RoleName) {
        throw (New-OnboardingRefusal 'onboarding.user.role_conflict' "Role id $($script:RoleId) is named '$($root[0].name)', not '$($script:RoleName)'.")
    }
    $copies = Get-DvValues "roles?`$filter=_parentrootroleid_value eq $($script:RoleId) and _businessunitid_value eq $BusinessUnitId&`$select=roleid,name"
    if ($copies.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.role_copy' "$($copies.Count) copies of '$($script:RoleName)' in business unit $BusinessUnitId (expected one; a new unit's copy can take a minute to appear).") }
    return ConvertTo-Lower $copies[0].roleid
}

# The user's roles: roleid -> { Name, RootId } (RootId = the root role the copy belongs to).
function Get-OnboardingUserRoles([Parameter(Mandatory)][string]$UserId) {
    $m = [ordered]@{}
    foreach ($r in (Get-DvValues "systemusers($UserId)/systemuserroles_association?`$select=roleid,name,_parentrootroleid_value")) {
        $m[(ConvertTo-Lower $r.roleid)] = [pscustomobject]@{ Name = [string]$r.name; RootId = ConvertTo-Lower $r._parentrootroleid_value }
    }
    return $m
}

<#
    The default-team Read preflight, live: the unit's default team, its roles, each role's privileges; then Get-DefaultTeamReadGaps.
    Returns the R1 tables whose Read no role of the default team holds. A table missing from the environment is a gap (fail closed).
#>
function Test-OnboardingDefaultTeamRead {
    param([Parameter(Mandatory)][string]$BusinessUnitId, [string[]]$R1Tables = $script:R1Tables)
    $names = [ordered]@{}
    $suffixes = [ordered]@{}
    $missing = @()
    foreach ($t in $R1Tables) {
        $e = Get-DvValues "EntityDefinitions?`$filter=LogicalName eq '$t'&`$select=LogicalName,SchemaName"
        if ($e.Count -ne 1) { $missing += $t; continue }
        $suffixes[$t] = Get-PrivilegeSuffix $t ([string]$e[0].SchemaName)
        $names[$t] = "prvRead$($suffixes[$t])"
    }
    $teams = Get-DvValues "teams?`$filter=isdefault eq true and _businessunitid_value eq $BusinessUnitId&`$select=teamid,name"
    if ($teams.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.default_team' "Business unit $BusinessUnitId has $($teams.Count) default teams (expected one).") }
    $held = [System.Collections.Generic.List[string]]::new()
    $detail = [System.Collections.Generic.List[object]]::new()
    $roleNames = @()
    foreach ($r in (Get-DvValues "teams($($teams[0].teamid))/teamroles_association?`$select=roleid,name")) {
        $roleNames += [string]$r.name
        $rp = Invoke-OnboardingDv -Path "RetrieveRolePrivilegesRole(RoleId=$($r.roleid))"
        foreach ($p in @($rp.RolePrivileges)) {
            $held.Add([string]$p.PrivilegeName)
            $detail.Add([pscustomobject]@{ Name = [string]$p.PrivilegeName; Depth = [string]$p.Depth; Role = [string]$r.name })
        }
    }
    $gaps = @(Get-DefaultTeamReadGaps -ReadPrivilegeNames $names -HeldPrivilegeNames @($held)) + $missing
    $inherited = @(Get-DefaultTeamInheritedRights -SuffixByTable $suffixes -Held @($detail))
    return [pscustomobject]@{ Team = [string]$teams[0].name; TeamId = ConvertTo-Lower $teams[0].teamid; Roles = $roleNames; Gaps = $gaps; InheritedRights = $inherited }
}

# ---------------------------------------------------------------------------------------------------------------
# The application user: DryRun / Apply / Verify / Remove
# ---------------------------------------------------------------------------------------------------------------

<#
    Returns { Lines; Gaps; Removed; Refusal } and writes only in Apply and Remove. A refusal (escalation) is thrown in DryRun, Apply and
    Remove before the write it guards; in Verify it is a gap. Never removes or changes a role this script did not add; never moves a user.
#>
function Invoke-OnboardingMigrationUser {
    param(
        [Parameter(Mandatory)][ValidateSet('DryRun', 'Apply', 'Verify', 'Remove')][string]$Mode,
        [Parameter(Mandatory)][string]$ClientId,
        [Parameter(Mandatory)][string]$ObjectId,
        [Parameter(Mandatory)][string]$BusinessUnitName,
        [string]$EnvironmentUrl = $script:DevUrl
    )
    $clientId = Assert-Guid $ClientId 'ClientId (onboardingJobIdentityClientId)'
    $objectId = Assert-Guid $ObjectId 'ObjectId (onboardingJobIdentityObjectId)'
    if ($clientId -eq $objectId) {
        throw (New-OnboardingRefusal 'onboarding.user.object_id' "The client id and the object id are the same value: azureactivedirectoryobjectid must be the identity's principal (object) id, never its client id (auth-v4 section 10.4).")
    }
    $lines = [System.Collections.Generic.List[string]]::new()
    $gaps = [System.Collections.Generic.List[string]]::new()
    $removed = [System.Collections.Generic.List[string]]::new()
    $verify = $Mode -eq 'Verify'
    # In Verify a refusal is a gap; otherwise it stops the run.
    $refuse = { param($code, $msg) if ($verify) { $gaps.Add("${code}: $msg") } else { throw (New-OnboardingRefusal $code $msg) } }

    $user = Get-OnboardingAppUser $clientId

    if ($Mode -eq 'Remove') {
        if (-not $user) { $lines.Add("no application user carries applicationid ${clientId}: nothing to remove"); return [pscustomobject]@{ Lines = $lines; Gaps = $gaps; Removed = $removed } }
        if ($user.ObjectId -ne $objectId) {
            & $refuse 'onboarding.user.object_id' "application user $($user.Id) has azureactivedirectoryobjectid '$($user.ObjectId)', not ${objectId}: it is not this identity's row, so nothing is removed from it"
        }
        $roles = Get-OnboardingUserRoles $user.Id
        $ours = @($roles.Keys | Where-Object { $roles[$_].RootId -eq $script:RoleId -or $_ -eq $script:RoleId })
        $others = @($roles.Keys | Where-Object { $ours -notcontains $_ } | ForEach-Object { $roles[$_].Name })
        foreach ($rid in $ours) {
            Invoke-OnboardingDv -Method 'DELETE' -Path "systemusers($($user.Id))/systemuserroles_association($rid)/`$ref" | Out-Null
            $removed.Add("role '$($roles[$rid].Name)' ($rid) from user $($user.Id)")
        }
        $after = Get-OnboardingUserRoles $user.Id
        $still = @($ours | Where-Object { $after.Contains($_) })
        if ($still.Count) { throw "The migration role still reads as held by $($user.Id) after the removal ($($still -join ', '))." }
        if ($ours.Count -eq 0) { $lines.Add("user $($user.Id) does not hold '$($script:RoleName)'") }
        if ($others.Count) {
            throw (New-OnboardingRefusal 'onboarding.user.other_roles' "user $($user.Id) also holds $($others -join ', '), which this script did not add: they are untouched and the user is NOT disabled. Removed: $(if ($removed.Count) { $removed -join '; ' } else { 'nothing' }). Owner decision needed.")
        }
        if (-not $user.IsDisabled) {
            Invoke-OnboardingDv -Method 'PATCH' -Path "systemusers($($user.Id))" -Body @{ isdisabled = $true } | Out-Null
            $re = Get-OnboardingAppUser $clientId
            if (-not $re -or -not $re.IsDisabled) { throw "User $($user.Id) was disabled but reads as enabled afterwards." }
            $removed.Add("user $($user.Id) disabled")
        } else { $lines.Add("user $($user.Id) was already disabled") }
        return [pscustomobject]@{ Lines = $lines; Gaps = $gaps; Removed = $removed }
    }

    # DryRun / Apply / Verify: the unit, the role copy, the default-team preflight, the user, the role association.
    $bu = Resolve-OnboardingBusinessUnit -Name $BusinessUnitName
    $lines.Add("business unit '$($bu.Name)' $($bu.Id) (child of the root $($bu.RootId); reserved unit(s) $($bu.ReservedIds -join ', '))")
    $copy = Get-OnboardingRoleCopy $bu.Id
    if (-not $copy) {
        if ($Mode -eq 'DryRun') { $lines.Add("role '$($script:RoleName)' ($($script:RoleId)) does not exist yet: run Deploy-OnboardingMigrationRole.ps1 -Apply first") }
        else { & $refuse 'onboarding.user.role_missing' "role '$($script:RoleName)' ($($script:RoleId)) does not exist: run Deploy-OnboardingMigrationRole.ps1 -Apply first" }
    } else { $lines.Add("role copy in the unit: $copy") }

    $pre = Test-OnboardingDefaultTeamRead -BusinessUnitId $bu.Id
    if ($pre.Gaps.Count) {
        & $refuse 'onboarding.user.default_team_read' "the default team '$($pre.Team)' (roles: $($pre.Roles -join ', ')) holds no Read on $($pre.Gaps -join ', '): rows assigned to it would fail, so no batch may load"
    } else { $lines.Add("preflight: the default team '$($pre.Team)' holds Read on every R1 table (roles: $($pre.Roles -join ', '))") }
    # Reported, never refused or a gap (review round 1, K; question for uac-r2): rights every member of the default team inherits on a
    # row assigned to it.
    foreach ($ir in $pre.InheritedRights) { $lines.Add("REPORT (not refused, question for uac-r2): the default team '$($pre.Team)' holds $ir; every member can use it on rows assigned to the team") }

    if (-not $user) {
        if ($verify) { $gaps.Add("no application user carries applicationid $clientId") }
        elseif ($Mode -eq 'DryRun') { $lines.Add("WOULD CREATE application user applicationid $clientId, azureactivedirectoryobjectid $objectId, business unit $($bu.Id) (one POST)") }
        else {
            # auth-v4 section 10.4: the object id is written in the SAME POST as applicationid, never patched afterwards.
            Invoke-OnboardingDv -Method 'POST' -Path 'systemusers' -Body @{ applicationid = $clientId; azureactivedirectoryobjectid = $objectId; 'businessunitid@odata.bind' = "/businessunits($($bu.Id))" } | Out-Null
            $user = Get-OnboardingAppUser $clientId
            if (-not $user) { throw "The application user was created but is not readable by applicationid $clientId." }
            $lines.Add("CREATED application user $($user.Id)")
        }
    }
    if ($user) {
        $lines.Add("application user $($user.Id) '$($user.FullName)', unit $($user.BusinessUnitId), object id $($user.ObjectId), disabled $($user.IsDisabled)")
        if ($user.BusinessUnitId -ne $bu.Id) {
            & $refuse 'onboarding.user.foreign_business_unit' "application user $($user.Id) is in business unit $($user.BusinessUnitId), not $($bu.Id); it is never moved (a move strips every role)"
        }
        if ($user.ObjectId -ne $objectId) {
            & $refuse 'onboarding.user.object_id' "application user $($user.Id) has azureactivedirectoryobjectid '$($user.ObjectId)', not the identity's object id ${objectId}: every app-only call would fail (auth-v4 section 10.4). It is never rewritten here"
        }
        $roles = Get-OnboardingUserRoles $user.Id
        $others = @($roles.Keys | Where-Object { $roles[$_].RootId -ne $script:RoleId -and $_ -ne $copy } | ForEach-Object { $roles[$_].Name })
        if ($others.Count) {
            & $refuse 'onboarding.user.other_roles' "application user $($user.Id) holds $($others -join ', '), which this script did not add (POML escalation 3): nothing is removed"
        }
        # Review round 1 (F1): the ONLY team the user may be in is the target unit's default team (Dataverse adds it there itself). Any
        # other membership - a reserved unit's team, an owner or access team anywhere - would give it that team's roles and rows.
        $teams = Get-DvValues "systemusers($($user.Id))/teammembership_association?`$select=teamid,name,_businessunitid_value"
        $extra = @($teams | Where-Object { (ConvertTo-Lower $_.teamid) -ne $pre.TeamId })
        $reservedTeams = @($extra | Where-Object { $bu.ReservedIds -contains (ConvertTo-Lower $_._businessunitid_value) } | ForEach-Object { "'$($_.name)' ($(ConvertTo-Lower $_.teamid))" })
        $otherTeams = @($extra | Where-Object { $bu.ReservedIds -notcontains (ConvertTo-Lower $_._businessunitid_value) } | ForEach-Object { "'$($_.name)' ($(ConvertTo-Lower $_.teamid), unit $(ConvertTo-Lower $_._businessunitid_value))" })
        if ($reservedTeams.Count) {
            & $refuse 'onboarding.user.reserved_team' "application user $($user.Id) is a member of $($reservedTeams -join ', ') in a reserved unit (NFR-05): nothing is removed"
        }
        if ($otherTeams.Count) {
            & $refuse 'onboarding.user.other_team' "application user $($user.Id) is a member of $($otherTeams -join ', '), not only the default team of $($bu.Id): nothing is removed"
        }
        if ($user.IsDisabled) {
            if ($verify) { $gaps.Add("application user $($user.Id) is disabled") }
            elseif ($Mode -eq 'DryRun') { $lines.Add("WOULD REACTIVATE application user $($user.Id)") }
            else {
                Invoke-OnboardingDv -Method 'PATCH' -Path "systemusers($($user.Id))" -Body @{ isdisabled = $false } | Out-Null
                $re = Get-OnboardingAppUser $clientId
                if (-not $re -or $re.IsDisabled) { throw "User $($user.Id) was reactivated but reads as disabled afterwards." }
                $lines.Add("REACTIVATED application user $($user.Id)")
            }
        }
        if ($copy) {
            if ($roles.Contains($copy)) { $lines.Add("skipped: the user holds the role copy $copy") }
            elseif ($verify) { $gaps.Add("application user $($user.Id) does not hold '$($script:RoleName)' ($copy)") }
            elseif ($Mode -eq 'DryRun') { $lines.Add("WOULD ASSIGN role copy $copy to user $($user.Id)") }
            else {
                Invoke-OnboardingDv -Method 'POST' -Path "systemusers($($user.Id))/systemuserroles_association/`$ref" -Body @{ '@odata.id' = "$($EnvironmentUrl.TrimEnd('/'))/api/data/v9.2/roles($copy)" } | Out-Null
                $after = Get-OnboardingUserRoles $user.Id
                if (-not $after.Contains($copy) -or $after.Count -ne 1) { throw "After the assignment user $($user.Id) holds $($after.Count) role(s); expected exactly the migration role copy $copy." }
                $lines.Add("ASSIGNED role copy $copy to user $($user.Id)")
            }
        }
    } elseif ($Mode -eq 'DryRun' -and $copy) { $lines.Add("WOULD ASSIGN role copy $copy to the new user") }
    return [pscustomobject]@{ Lines = $lines; Gaps = $gaps; Removed = $removed }
}

Export-ModuleMember -Function @(
    'Get-OnboardingMigrationRoleRules', 'Get-OnboardingMigrationRoleConstants', 'New-OnboardingRefusal', 'Get-OnboardingRefusalCode',
    'Assert-OnboardingEnvironmentGuard', 'New-OnboardingMigrationRolePlan', 'Assert-OnboardingMigrationRolePlan', 'Get-PrivilegeSuffix',
    'Compare-OnboardingRolePrivileges', 'Get-DefaultTeamReadGaps', 'Get-DefaultTeamInheritedRights', 'Get-OnboardingRoleHolderGaps',
    'Set-OnboardingDvTransport', 'Invoke-OnboardingDv',
    'Resolve-OnboardingBusinessUnit', 'Get-OnboardingAppUser', 'Get-OnboardingRoleCopy', 'Get-OnboardingUserRoles',
    'Test-OnboardingDefaultTeamRead', 'Invoke-OnboardingMigrationUser'
)
