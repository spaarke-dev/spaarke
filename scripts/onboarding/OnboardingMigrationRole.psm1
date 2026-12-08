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
# Task 011's batch bookkeeping. sprk_importbatch rows are the job's own (no Assign). sprk_processingjob stage runs are owned by the batch
# approver team (uac-r2 round 2, 2026-12-08), so that table alone also holds Assign at Deep.
$script:BatchTables = @('sprk_importbatch', 'sprk_processingjob')
$script:ProcessingJobTable = 'sprk_processingjob'
# The reference tables R1 rows bind (Q-021-1, uac-r2 ruling). sprk_recordtype_ref is OUT until task 015 derives the regarding pair.
$script:ReferenceTables = @('sprk_mattertype_ref', 'sprk_practicearea_ref', 'sprk_eventtype_ref', 'sprk_organizationtype_ref', 'sprk_contacttype_ref', 'sprk_projecttype_ref')
$script:IdentityTables = @('systemuser', 'team', 'businessunit')
$script:OverridePrivilege = 'prvOverrideCreatedOnCreatedBy'

# The reserved business units (NFR-05): the migration user is never placed in one, nor a member of any of their teams. Never an operator
# parameter. Read by Get-OnboardingReservedUnits from the SAME sources provisioning and the BFF use (review round 2, uac-r2):
#   - Secure Record: config/secure-record-owner-role.json businessUnitName (provisioning's SecureRecordOwnerRoleSet.Embedded; the BFF's
#     SecureRecord:BusinessUnitName defaults to the same name and no stamp template sets it);
#   - External Collaborators: config/external-collaborator-role.json businessUnit.name (= the BFF's ExternalCollaboratorPlacement constant);
#   - Direct Messages: provisioning's CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName (the BFF's DirectMessageOwnerTeam has
#     NO fallback: unset DirectMessage:BusinessUnitName means "not configured"); no config file carries the name;
#   - Spaarke Ontology Writer: provisioning's SecureRecordSetupProcedure.OntologyWriterBusinessUnitName (CustomerBusinessUnitIntake also
#     reserves it). Not required: provisioning creates it only where task 267 runs, and DEV has none.
# Pester pins the two constants to their C# sources. A renamed reserved unit must be renamed in config too, or the script refuses.
$script:DirectMessageBusinessUnitName = 'Spaarke Direct Messages'
$script:OntologyWriterBusinessUnitName = 'Spaarke Ontology Writer'
# Rows read per reserved-name lookup (provisioning's DataverseWebApiAppUserCreator.ReservedLookupCap); reaching it refuses.
$script:ReservedLookupCap = 50
$script:ConfigRoot = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'config'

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
    $rules[$script:ProcessingJobTable]['Assign'] = 'Deep'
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
        DirectMessageBusinessUnitName = $script:DirectMessageBusinessUnitName
        OntologyWriterBusinessUnitName = $script:OntologyWriterBusinessUnitName
        ReservedLookupCap = $script:ReservedLookupCap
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
            'Assign' { return 'a stage run is owned by the batch approver team (uac-r2 round 2), not by the application user' }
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
    Review round 2 (uac-r2): the Delete or Share the default team's roles pass to EVERY member of the unit. A team role reaches its members
    only when its member privilege inheritance (role.isinherited) is 1, "Direct User (Basic) access level and Team privileges"; 0, "Team
    privileges only", does not. Anything else (unset, unreadable) counts as inheriting (fail closed). Every depth counts. REFUSED by the
    caller. $SuffixByTable: table -> privilege-name suffix (the R1 tables and sprk_processingjob). $Held: objects { Name; Depth; Role;
    IsInherited } for every privilege any role of the default team holds. Returns one line per inherited Delete or Share.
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
            foreach ($h in @($Held | Where-Object { [string]$_.Name -ceq $want -and [string]$_.IsInherited -ne '0' })) {
                $found += "$verb on $t ($want, $($h.Depth)) through role '$($h.Role)' (member inheritance $(if ([string]$h.IsInherited -eq '1') { 'on' } else { "unreadable '$($h.IsInherited)', counted as on" }))"
            }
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
    Review round 2 (uac-r2): the reserved units, from the same sources provisioning and the BFF use (see the constants). Returns objects
    { Name; Required; Source }. A config file that is missing, unreadable or carries a blank name refuses (onboarding.user.reserved_config).
    -ConfigRoot exists for the tests; the scripts never pass it (it is not an operator input).
#>
function Get-OnboardingReservedUnits {
    param([string]$ConfigRoot = $script:ConfigRoot)
    $read = {
        param($file, $pick)
        $path = Join-Path $ConfigRoot $file
        try { $json = Get-Content -Raw -LiteralPath $path -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop }
        catch { throw (New-OnboardingRefusal 'onboarding.user.reserved_config' "$path cannot be read ($($_.Exception.Message)): the reserved units cannot be named. Nothing was read or written.") }
        $name = [string](& $pick $json)
        if ([string]::IsNullOrWhiteSpace($name)) { throw (New-OnboardingRefusal 'onboarding.user.reserved_config' "$path names no business unit. Nothing was read or written.") }
        return $name.Trim()
    }
    return @(
        [pscustomobject]@{ Name = (& $read 'secure-record-owner-role.json' { param($j) $j.businessUnitName }); Required = $true; Source = 'config/secure-record-owner-role.json businessUnitName' }
        [pscustomobject]@{ Name = $script:DirectMessageBusinessUnitName; Required = $true; Source = 'CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName' }
        [pscustomobject]@{ Name = (& $read 'external-collaborator-role.json' { param($j) $j.businessUnit.name }); Required = $true; Source = 'config/external-collaborator-role.json businessUnit.name' }
        [pscustomobject]@{ Name = $script:OntologyWriterBusinessUnitName; Required = $false; Source = 'SecureRecordSetupProcedure.OntologyWriterBusinessUnitName' }
    )
}

<#
    The customer's business unit, as provisioning decides it (DataverseWebApiAppUserCreator.EnsureCustomerBusinessUnitAsync): exactly one
    unit of that name, a direct child of the root, not the root, and not a reserved unit. The reserved NAMES are resolved in Dataverse and
    the IDS compared, never names in code: Dataverse's name eq ignores case and accents, so EVERY unit answering a reserved name is
    reserved (several can, in exactly the collision case). Each reserved read is capped; reaching the cap refuses. A required reserved
    name that answers nothing refuses as missing: a renamed reserved unit must be renamed in config too, or the script refuses.
#>
function Resolve-OnboardingBusinessUnit {
    param([Parameter(Mandatory)][string]$Name, [object[]]$ReservedUnits = (Get-OnboardingReservedUnits))
    $roots = Get-DvValues 'businessunits?$filter=_parentbusinessunitid_value eq null&$select=businessunitid&$top=2'
    if ($roots.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.business_unit' "The environment reports $($roots.Count) root business units (expected one).") }
    $rootId = ConvertTo-Lower $roots[0].businessunitid
    $named = Get-DvValues "businessunits?`$filter=name eq '$(Get-ODataLiteral $Name)'&`$select=businessunitid,name,_parentbusinessunitid_value&`$top=2"
    if ($named.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.business_unit' "$($named.Count) business units answer the name '$Name' (expected exactly one).") }
    $id = ConvertTo-Lower $named[0].businessunitid
    $reservedIds = [System.Collections.Generic.List[string]]::new()
    $absent = @()
    foreach ($ru in $ReservedUnits) {
        $rows = Get-DvValues "businessunits?`$filter=name eq '$(Get-ODataLiteral $ru.Name)'&`$select=businessunitid&`$top=$($script:ReservedLookupCap)"
        if ($rows.Count -ge $script:ReservedLookupCap) {
            throw (New-OnboardingRefusal 'onboarding.user.reserved_unit_cap' "$($rows.Count) or more business units answer the reserved name '$($ru.Name)': the target cannot be decided. Nothing was written.")
        }
        if ($rows.Count -eq 0) {
            if ($ru.Required) {
                throw (New-OnboardingRefusal 'onboarding.user.reserved_unit_missing' "No business unit answers the reserved name '$($ru.Name)' ($($ru.Source)). A renamed reserved unit must be renamed in config too, or the script refuses. Nothing was written.")
            }
            $absent += $ru.Name
            continue
        }
        $ids = @($rows | ForEach-Object { ConvertTo-Lower $_.businessunitid })
        if (@($ids | Where-Object { -not $_ }).Count) { throw (New-OnboardingRefusal 'onboarding.user.reserved_unit_missing' "A business unit answering '$($ru.Name)' has no id. Nothing was written.") }
        if ($ids -contains $id) {
            throw (New-OnboardingRefusal 'onboarding.user.business_unit_reserved' "'$Name' ($id) answers the reserved name '$($ru.Name)'; the migration user is never placed there (NFR-05).")
        }
        foreach ($x in $ids) { $reservedIds.Add($x) }
    }
    if ($id -eq $rootId) {
        throw (New-OnboardingRefusal 'onboarding.user.business_unit_root' "'$Name' ($id) is the root business unit; the application user goes in the customer's main unit (H10).")
    }
    if ((ConvertTo-Lower $named[0]._parentbusinessunitid_value) -ne $rootId) {
        throw (New-OnboardingRefusal 'onboarding.user.business_unit' "'$Name' ($id) is not a direct child of the root; the application user goes in the customer's main unit (H10).")
    }
    return [pscustomobject]@{ Id = $id; Name = [string]$named[0].name; RootId = $rootId; ReservedIds = @($reservedIds); AbsentOptional = $absent }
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

# The privilege-name suffix of a table read from the environment, or $null when the table is not there.
function Get-OnboardingTableSuffix([Parameter(Mandatory)][string]$Table) {
    $e = Get-DvValues "EntityDefinitions?`$filter=LogicalName eq '$Table'&`$select=LogicalName,SchemaName"
    if ($e.Count -ne 1) { return $null }
    return Get-PrivilegeSuffix $Table ([string]$e[0].SchemaName)
}

# Every privilege the team's roles hold: objects { Name; Depth; Role; IsInherited }.
function Get-OnboardingTeamPrivileges([Parameter(Mandatory)][string]$TeamId) {
    $out = [System.Collections.Generic.List[object]]::new()
    $roles = @()
    foreach ($r in (Get-DvValues "teams($TeamId)/teamroles_association?`$select=roleid,name,isinherited")) {
        $roles += [string]$r.name
        $rp = Invoke-OnboardingDv -Path "RetrieveRolePrivilegesRole(RoleId=$($r.roleid))"
        foreach ($p in @($rp.RolePrivileges)) {
            $out.Add([pscustomobject]@{ Name = [string]$p.PrivilegeName; Depth = [string]$p.Depth; Role = [string]$r.name; IsInherited = $r.isinherited })
        }
    }
    return [pscustomobject]@{ Roles = $roles; Privileges = $out.ToArray() }
}

<#
    The default-team preflight, live: the unit's default team, its roles, each role's privileges. Gaps: the R1 tables whose Read no role
    of the default team holds (a table missing from the environment is a gap: fail closed). InheritedRights (round 2): the Delete or Share
    on an R1 table or sprk_processingjob that a role with member inheritance passes to every member (Get-DefaultTeamInheritedRights);
    sprk_processingjob missing from the environment is a finding too (cannot be checked).
#>
function Test-OnboardingDefaultTeamRead {
    param([Parameter(Mandatory)][string]$BusinessUnitId, [string[]]$R1Tables = $script:R1Tables)
    $names = [ordered]@{}
    $suffixes = [ordered]@{}
    $missing = @()
    foreach ($t in $R1Tables) {
        $sfx = Get-OnboardingTableSuffix $t
        if (-not $sfx) { $missing += $t; continue }
        $suffixes[$t] = $sfx
        $names[$t] = "prvRead$sfx"
    }
    $inheritedMissing = @()
    $pj = Get-OnboardingTableSuffix $script:ProcessingJobTable
    if ($pj) { $suffixes[$script:ProcessingJobTable] = $pj } else { $inheritedMissing += "$($script:ProcessingJobTable) is not in the environment, so its Delete and Share cannot be checked" }
    $teams = Get-DvValues "teams?`$filter=isdefault eq true and _businessunitid_value eq $BusinessUnitId&`$select=teamid,name"
    if ($teams.Count -ne 1) { throw (New-OnboardingRefusal 'onboarding.user.default_team' "Business unit $BusinessUnitId has $($teams.Count) default teams (expected one).") }
    $tp = Get-OnboardingTeamPrivileges (ConvertTo-Lower $teams[0].teamid)
    $gaps = @(Get-DefaultTeamReadGaps -ReadPrivilegeNames $names -HeldPrivilegeNames @($tp.Privileges | ForEach-Object { $_.Name })) + $missing
    $inherited = @(Get-DefaultTeamInheritedRights -SuffixByTable $suffixes -Held @($tp.Privileges)) + $inheritedMissing
    return [pscustomobject]@{ Team = [string]$teams[0].name; TeamId = ConvertTo-Lower $teams[0].teamid; Roles = $tp.Roles; Gaps = $gaps; InheritedRights = $inherited }
}

<#
    Review round 2 (uac-r2): the batch approver team owns the stage runs (sprk_processingjob), and Dataverse requires an assignee to hold
    Read on the table. The team is found as the BFF finds it (ConfiguredOwnerTeam, settings OnboardingAdmin:BatchApproverTeamId, or
    BatchApproverTeamName + BatchApproverBusinessUnitId): an Owner team (teamtype 0), never a default team, by id (plus the name and unit
    when given) or by name inside the unit; top 2, none or two refuse. Then any of its roles must hold prvRead on sprk_processingjob (any
    depth; a team's own privileges, so member inheritance does not matter). Throws a coded refusal; returns { TeamId; Name; Roles }.
#>
function Test-OnboardingApproverTeamRead {
    param([string]$TeamId, [string]$TeamName, [string]$BusinessUnitId)
    $set = 'OnboardingAdmin:BatchApproverTeamId, or OnboardingAdmin:BatchApproverTeamName with OnboardingAdmin:BatchApproverBusinessUnitId'
    if (-not $TeamId -and -not ($TeamName -and $BusinessUnitId)) {
        throw (New-OnboardingRefusal 'onboarding.user.approver_team_unset' "The batch approver team is not named: pass the BFF's $set. Stage runs are assigned to it.")
    }
    $clauses = @('teamtype eq 0', 'isdefault eq false')
    if ($TeamId) { $clauses += "teamid eq $(Assert-Guid $TeamId 'ApproverTeamId (OnboardingAdmin:BatchApproverTeamId)')" }
    if ($TeamName) { $clauses += "name eq '$(Get-ODataLiteral $TeamName.Trim())'" }
    if ($BusinessUnitId) { $clauses += "_businessunitid_value eq $(Assert-Guid $BusinessUnitId 'ApproverBusinessUnitId (OnboardingAdmin:BatchApproverBusinessUnitId)')" }
    $found = Get-DvValues "teams?`$filter=$($clauses -join ' and ')&`$select=teamid,name,_businessunitid_value&`$top=2"
    $label = if ($TeamId) { "id $TeamId" } else { "'$TeamName' in unit $BusinessUnitId" }
    if ($found.Count -eq 0) { throw (New-OnboardingRefusal 'onboarding.user.approver_team_not_found' "No Owner team that is not a default team matches the batch approver team ($label).") }
    if ($found.Count -gt 1) { throw (New-OnboardingRefusal 'onboarding.user.approver_team_ambiguous' "$($found.Count) teams match the batch approver team ($label); expected exactly one.") }
    $tid = ConvertTo-Lower $found[0].teamid
    $sfx = Get-OnboardingTableSuffix $script:ProcessingJobTable
    if (-not $sfx) { throw (New-OnboardingRefusal 'onboarding.user.approver_team_read' "$($script:ProcessingJobTable) is not in the environment: the approver team's Read on it cannot be checked.") }
    $tp = Get-OnboardingTeamPrivileges $tid
    if (@($tp.Privileges | Where-Object { $_.Name -ceq "prvRead$sfx" }).Count -eq 0) {
        throw (New-OnboardingRefusal 'onboarding.user.approver_team_read' "The batch approver team '$($found[0].name)' ($tid; roles: $($tp.Roles -join ', ')) holds no prvRead${sfx}: Dataverse refuses a stage run assigned to it.")
    }
    return [pscustomobject]@{ TeamId = $tid; Name = [string]$found[0].name; Roles = $tp.Roles }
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
        [string]$EnvironmentUrl = $script:DevUrl,
        # The BFF's OnboardingAdmin:BatchApproverTeamId, or BatchApproverTeamName + BatchApproverBusinessUnitId (round 2; not -Remove).
        [string]$ApproverTeamId,
        [string]$ApproverTeamName,
        [string]$ApproverBusinessUnitId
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
    $lines.Add("business unit '$($bu.Name)' $($bu.Id) (child of the root $($bu.RootId); reserved unit(s) $($bu.ReservedIds -join ', ')$(if ($bu.AbsentOptional.Count) { "; not in this environment: $($bu.AbsentOptional -join ', ')" }))")
    $copy = Get-OnboardingRoleCopy $bu.Id
    if (-not $copy) {
        if ($Mode -eq 'DryRun') { $lines.Add("role '$($script:RoleName)' ($($script:RoleId)) does not exist yet: run Deploy-OnboardingMigrationRole.ps1 -Apply first") }
        else { & $refuse 'onboarding.user.role_missing' "role '$($script:RoleName)' ($($script:RoleId)) does not exist: run Deploy-OnboardingMigrationRole.ps1 -Apply first" }
    } else { $lines.Add("role copy in the unit: $copy") }

    $pre = Test-OnboardingDefaultTeamRead -BusinessUnitId $bu.Id
    if ($pre.Gaps.Count) {
        & $refuse 'onboarding.user.default_team_read' "the default team '$($pre.Team)' (roles: $($pre.Roles -join ', ')) holds no Read on $($pre.Gaps -join ', '): rows assigned to it would fail, so no batch may load"
    } else { $lines.Add("preflight: the default team '$($pre.Team)' holds Read on every R1 table (roles: $($pre.Roles -join ', '))") }
    # Review round 2 (uac-r2): a Delete or Share on an R1 table or sprk_processingjob that a default-team role passes to every member of
    # the unit (member inheritance on) is REFUSED at every depth; under -Verify each one is a gap naming the role and the privilege. If
    # this fires on a real stamp it is an owner escalation, never a reason to weaken the check.
    if ($pre.InheritedRights.Count) {
        $why = "every member of the unit could delete or share rows assigned to the team"
        if ($verify) { foreach ($ir in $pre.InheritedRights) { $gaps.Add("onboarding.user.default_team_inherited_rights: the default team '$($pre.Team)' passes $ir; $why") } }
        else { & $refuse 'onboarding.user.default_team_inherited_rights' "the default team '$($pre.Team)' passes $($pre.InheritedRights -join '; '); $why. Owner escalation" }
    } else { $lines.Add("preflight: no default-team role passes Delete or Share on an R1 table or $($script:ProcessingJobTable) to the unit's members") }

    # Review round 2 (uac-r2): the batch approver team owns the stage runs, so it must hold Read on sprk_processingjob.
    try {
        $ap = Test-OnboardingApproverTeamRead -TeamId $ApproverTeamId -TeamName $ApproverTeamName -BusinessUnitId $ApproverBusinessUnitId
        $lines.Add("preflight: the batch approver team '$($ap.Name)' $($ap.TeamId) holds Read on $($script:ProcessingJobTable) (roles: $($ap.Roles -join ', '))")
    }
    catch {
        $code = Get-OnboardingRefusalCode $_
        if (-not $code) { throw }
        & $refuse $code ($_.Exception.Message -replace "^$([regex]::Escape($code)): ", '')
    }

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
    'Get-OnboardingReservedUnits', 'Test-OnboardingApproverTeamRead', 'Resolve-OnboardingBusinessUnit', 'Get-OnboardingAppUser', 'Get-OnboardingRoleCopy', 'Get-OnboardingUserRoles',
    'Test-OnboardingDefaultTeamRead', 'Invoke-OnboardingMigrationUser'
)
