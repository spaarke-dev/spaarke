#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Field-level security for the IP columns that only the application writes, one target at a time (spaarke-ip-module-r1
    DEF-40, #4405). Everyone who can read the record keeps reading the columns. Dry run by default; -Apply writes; -Verify checks;
    -Revert takes one target back.

.DESCRIPTION
    This is the named entry point; the ONE mechanism is scripts/Set-DocumentPointerFieldSecurity.ps1: the two profiles of
    scripts/Set-RecordCreatorPersonSchema.ps1 ("Spaarke BFF-Managed Field Readers" on every business unit's default team but the
    reserved units', "Spaarke BFF-Managed Field Writers" on the BFF's application users only), the same preconditions, and the same steps:
    secure a column, grant the profiles at once, read it back, and make the column unsecured again if any of that fails.

    THE ONTOLOGY WRITER has its own profile, "Spaarke Ontology Writer IP Right Writers" (fixed id, from SpaarkeMaster, which
    ships its rows for the targets in the package): Read and Update, no Create, on the columns of the list's OntologyWriterProfile block.
    IpRightStatus and IpRightLastChangedBy grant it their columns as they secure them. -Apply refuses, and -Verify fails, unless it exists
    under its id, has the Ontology writer's application user as its one member, and holds nothing else; and while the Ontology writer holds
    the BFF's writer profile. Its member comes first; this script changes no membership. The other targets grant the Ontology writer
    nothing; -Verify of IpRightBaseDates, of IpRightTypeAndParent and of IpRightFamily needs its application id (below).

    THE COLUMNS: scripts/common/IpRenewalExpectedSecuredColumns.psd1, one block per target, pinned both ways to the BFF's
    writer-only columns by tests/Spaarke.ArchTests/IpFieldSecurityTargetsGuardTests.cs.

    TARGETS, each its own live step on its own go:
      IpRenewalRow          15 columns of sprk_iprenewal, and sprk_ipright.sprk_nextrenewaldate, which the same writer keeps. Needs
                            -BffWritesRenewalRowAsApp (build with bb3a7fb971). Refuses while the retired alternate key
                            sprk_iprenewal_rightperiod exists, and while Set-IpRenewalSchema.ps1 -CheckRowIds does not answer 0.
      IpRenewalInstruction  the six renewal instruction columns of sprk_ipright and of sprk_ipfamily. Needs
                            -BffRefusesGenericInstructionWrites (build with bb3a7fb971). NOBODY CAN SET A RENEWAL INSTRUCTION in the
                            environment until the typed instruction path (task 064c) ships there; the go must say so.
      IpRightStatus         stage, lifecycle and closed reason of sprk_ipright. Needs -BffStageChangeWritesAsApp (build with
                            7be44e7caf) and -OntologyWriterApplicationId.
      IpRightBaseDates      the filing date and the national phase entry date of sprk_ipright. Needs -BffWritesBaseDatesAsApp: the build
                            that takes both on a create, checks a later change as the person, reads and writes them as the application, and
                            refuses them on every generic update and field mapping. -Verify needs -OntologyWriterApplicationId.
      IpRightTypeAndParent  the filing type and the parent of sprk_ipright. Needs -BffWritesTypeAndParentAsApp: the build that takes both on a
                            create, checks a later change as the person, reads and writes both as the application, and refuses them on every
                            generic update and field mapping. -Apply and -Verify need -OntologyWriterApplicationId. Set in the same step as
                            IpRightBaseDates; on DEV it may follow later.
      IpRightFamily         the family of sprk_ipright and its stamp of that family. Needs -BffWritesFamilyAsApp: the build that takes the
                            family on a create, checks a later change as the person, reads and writes both as the application, and refuses
                            both on every generic update and field mapping (the build with PR #5170, or later). -Apply and -Verify need
                            -OntologyWriterApplicationId. Set after IpRightTypeAndParent.
      IpRightLastChangedBy  sprk_ipright.sprk_keychangebyid. Needs -BffWritesKeyChangePersonAsApp (build with ff27cade44) and
                            -OntologyWriterApplicationId.

    IpRightTypeAndParent and IpRightFamily, BEFORE THE FIRST WRITE: -Apply proves for each column that every BFF application user reads it once it is secured, and
    writes nothing without that proof. A System Administrator reads it throughout. Any other one reads it through the writer profile, whose row
    can only be made on a secured column: that needs the BFF stopped for the run (-BffStoppedDuringApply), and the platform's answer that it reads
    the column is asked before the next column is secured. It is asked of an already secured column too: a column that the run did not secure is
    never reverted by it; the run reports FAIL and stops there.

    IpRightFamily asks the same of every other account with Read on sprk_ipright that is not known to be a person: a System Administrator, or
    one that the reader profile reaches, itself or through a team, whose row on the column gives Read. Left out, each in this question only: the
    Ontology writer, by its id, whose own connection reads no right and writes none of the columns, and the platform's own Support User account.
    An answer that cannot be read refuses, too. These applications are not stopped: the dry run says how many read a column empty until its grants are made.

    IpRightFamily, COUNTED BEFORE THE FIRST WRITE AND BY -VERIFY, read only: the rights without a family, and the rights whose stamp is missing
    or names another family. Two numbers and the number of rights. -Apply writes nothing, and -Verify fails, while one of them is above 0 or could
    not be read; the account that runs the script must hold the System Administrator role. The dry run shows them. The script corrects none.

    IpRightTypeAndParent, COUNTED BY THE DRY RUN AND -VERIFY, read only: the rights that hold another filing date than the PCT
    application or European patent above them. A number and nothing else; a count that could not be read says so, and is a FAIL of -Verify.

    THE DRY RUN lists every form, view, flow, workflow, business rule and web resource that writes one of the target's columns. A web
    resource, or an active flow, workflow, action or business rule, is a FAIL that -Apply refuses on; so is one that was read without its
    content or definition. Forms, views and business process flows are listed as information: they show a secured column read-only. The
    output holds counts, column names and the technical names or ids of components; it never names a person, a team or a business unit.

    -VERIFY has two parts.
      Part 1, always: every column is secured; the reader and writer profiles hold exactly their permissions; no other profile grants
        create or update; each writer profile is held by its named application users and nobody else; the platform answers that the writer
        application users can read each column; every column that a change compares with the caller's own read (ComparedOnTheCallersRead
        in the list) is not secured; and the roles Spaarke IP User and Spaarke IP Administrator exist.
        IpRightStatus, IpRightBaseDates, IpRightTypeAndParent and IpRightFamily ask two more, about every enabled user in the environment. An answer that cannot
        be read is a FAIL. The Ontology writer is left out by its application user's id and not by its business unit: of both questions for
        IpRightBaseDates, IpRightTypeAndParent and IpRightFamily, whose columns it neither reads nor writes; of the second one only for IpRightStatus,
        whose columns it writes and its own profile lets it read:
          1. everyone who has Read on sprk_ipright by any role, own or through a team, can read every column of the target. The platform's own
             Support User account (access mode 3, no application id, no Entra object id) is not asked this; it is asked the second question;
          2. nobody of a reserved business unit has Read on sprk_ipright. That includes the Entra group teams (security or Office group) of
             such a unit, whoever is listed as a member: one with a role that gives Read, System Administrator included, or with roles that
             cannot be read, is a FAIL. The other group teams with such a role are counted in one INFO line: their members who never signed in to
             the environment were not asked. Where the roles of one of these teams cannot be read, that line says so; it is no FAIL.
        These two questions do not depend on a holder of an IP role: exit code 3 means that both were answered and passed.
        WHEN, the same for these four targets, in any environment outside dev:
          - before the first IP role is given, -Verify of each ends with 0, or with 3 where "no holder" is the only thing not checked. Any
            other NOT CHECKED or NOT FULLY CHECKED (an Entra group team) stops, also beside "no holder"; so does every FAIL;
          - the first IP roles are given to all first holders together, -Verify of every target runs directly afterwards, and only when each
            ends with 0 are the people told that they can work. Otherwise the role or the team membership is taken back at once;
          - again when users, roles, team memberships or business units change. A new business unit: its default team needs the reader profile
            (Set-RecordCreatorPersonSchema.ps1) before its people work with rights; then -Verify.
        IpRightTypeAndParent asks a third: nobody holds Create, Write or Delete on sprk_ipfilingtype_ref, by any role, own or through a team,
        except System Administrators, the application users that the run names, and an application user whose every such right comes from
        the platform's own roles Service Writer, Service Deleter or System Customizer. These are counted per role in one INFO line. One other
        role that gives one of the rights is a FAIL, and so are an account that is not known to be a person or an application user, and roles
        that cannot be read. System Customizer is known by its role template id, the other two by their exact name and by being managed; the copy
        of a role in a business unit counts as its root role. A System Administrator is known by the role template id, not by the name. No Entra
        group team (security or Office group) may hold a role that gives one of the rights, the System Administrator role excepted. The platform's
        answer per user and the roles with their holders, directly and through a team of any type, must agree for every user that is neither a
        System Administrator nor named by the run. The dry run shows the same counts as not yet met.
        The third question, and the second one for the group teams, need the account that runs the script to hold the System Administrator role
        (by its template id), own or through a team, and the platform's list of the roles that give the right to name that role: for Create,
        Write and Delete, and for Read. Otherwise it is a FAIL.
      Part 2, per role: the platform answers that every enabled holder, directly or through a team, who is not a System Administrator can
        read each column. A role without such a holder is reported as "NOT CHECKED: no holder", and Read is not asked for it. A role that an
        Entra group team has is reported as "NOT FULLY CHECKED", also when its listed holders were asked: Dataverse lists a member of a group
        team from the first sign-in on.
    A SYSTEM ADMINISTRATOR is known by the role template id of the root role, in every mode and every part. A role that only has the name, or
    whose root role cannot be read, is not that role.
    EXIT CODES of -Verify:
      0  both parts passed, for both roles, and no Entra group team has one of them.
      1  at least one FAIL or MISSING, a read that failed included; also when a role was not checked. A FAIL on one of the questions about
         every enabled user is never covered by an accepted 3.
      3  no FAIL, but at least one role was not checked, or not fully. The output says which.
         Not checked, no holder: required next is -Verify again, with no FAIL, before the first IP role is given in the environment; then
         assign the first holders of both IP roles together, and run the full -Verify with exit code 0 before either of them works with the
         role. If it fails, both roles are taken back.
         Not fully checked, an Entra group team has the role: its members who never signed in to the environment were not asked. Exit code 0
         needs each IP role held directly or through an owner team only.

    THE ACCESS TOKEN: -Apply refuses, with exit code 1 and before it reads or writes anything, while the token has less than 30 minutes left or
    when its expiry cannot be read. Start again when the token has expired; 'az logout' and 'az login' renew it at once, for everything on the computer that uses az. -Verify, the dry run and -Revert do not ask it.

    ORDER, per target: deploy the build the target needs -> dry run, every precondition OK -> the owner's go -> -Apply with the
    confirmation switch -> -Verify. IpRenewalRow comes after the key removal. While a column is being secured, only a System Administrator
    reads it until its grants are made: every BFF application user holds that role, or the BFF is stopped for the run
    (-BffStoppedDuringApply).

    WHERE -APPLY IS FOR: the development environment, and repair. An environment that gets SpaarkeMaster by managed import receives the
    column security and the profile rows from the package (DEF-51), with -Verify afterwards. A managed import removes profile rows that a
    script added. THE PACKAGE HOLDS IpRightStatus; the other targets are not in it yet. Where the import has done the work, the dry run
    and -Verify report every column and row OK, and -Apply writes no column and no row: it only publishes the table.

    AFTER EVERY SPAARKEMASTER IMPORT: run -Verify again for each target that the environment holds. It names two cases, each with the
    command to run:
      NOT SECURED                  the column is no longer field-secured: a person with Write on the record can change it.
      SECURED WITHOUT PERMISSIONS  the column is still field-secured, but a profile has no row on it: users read it as empty, and the
                                   application's writes can fail.

    ROLLBACK, per target: -Revert -Apply FIRST, then deploy the older BFF. The next import of a SpaarkeMaster package that holds the target
    can secure its columns again, so no such import runs while the older BFF is deployed; run -Verify after the import, and -Apply if it
    fails. NOT TRIED where the package came by a managed import: whether that import secures the columns again, and whether -Revert can
    delete the package's rows (it makes the column unsecured first, and says REVERT INCOMPLETE for a row it cannot delete).

    A RUN THAT STOPS: -Apply makes the column it was working on unsecured again, or says RECOVERY REQUIRED with the steps. Re-run -Apply: it
    does only what is left. A -Revert that ends with REVERT INCOMPLETE is re-run the same way.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER Target
    IpRenewalRow, IpRenewalInstruction, IpRightStatus, IpRightBaseDates, IpRightTypeAndParent, IpRightFamily or IpRightLastChangedBy.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF's Dataverse application users. Per-customer input, never hard-coded.

.PARAMETER OntologyWriterApplicationId
    Application (client) id of the Ontology writer's Dataverse application user. It writes the right's status and the person who
    changed it when a close needs a Decision Record, so IpRightStatus and IpRightLastChangedBy require it with -Apply and -Verify. IpRightBaseDates
    requires it with -Verify only, and IpRightTypeAndParent and IpRightFamily with -Apply and -Verify: the one identity that their questions about every reader leave
    out. IpRightStatus leaves it out of the question about the reserved business units only. The other targets do not take it. It is another
    identity than the BFF's, and the one member of its own profile.

.PARAMETER SolutionUniqueName
    The unmanaged solution carrying the profiles and the IP tables. Default SpaarkeMaster.

.PARAMETER BffWritesRenewalRowAsApp
    IpRenewalRow: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffRefusesGenericInstructionWrites
    IpRenewalInstruction: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffStageChangeWritesAsApp
    IpRightStatus: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffWritesBaseDatesAsApp
    IpRightBaseDates: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffWritesTypeAndParentAsApp
    IpRightTypeAndParent: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffWritesFamilyAsApp
    IpRightFamily: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffWritesKeyChangePersonAsApp
    IpRightLastChangedBy: confirms that the build it needs is deployed. Required with -Apply.

.PARAMETER BffStoppedDuringApply
    States that the BFF is stopped while -Apply runs. -Apply needs it unless every BFF application user holds System Administrator.

.PARAMETER Apply
    Write mode. Without it the script never writes. Needs an access token with at least 30 minutes left.

.PARAMETER Verify
    Read-only check: exit code 0, 1 (names each gap) or 3 (no gap, but an IP role has no holder to ask, or an Entra group team has it); see
    EXIT CODES above. Cannot be combined with -Apply or -Revert.

.PARAMETER Revert
    Makes this target's columns, and no others, not field-secured again, and publishes. A dry run unless -Apply is also passed. The
    profiles and their members stay, and so do the permission rows of the two BFF profiles, as far as Dataverse keeps them. The Ontology
    writer's profile ends without rows for the reverted columns.

.EXAMPLE
    .\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target IpRenewalRow -BffApplicationIds <ids>
    Dry run: every precondition, everything that writes one of the columns, and each step's state; zero writes.

.EXAMPLE
    .\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target IpRightStatus -BffApplicationIds <ids> `
        -OntologyWriterApplicationId <id> -BffStageChangeWritesAsApp -Apply

.EXAMPLE
    .\Set-IpFieldSecurity.ps1 -EnvironmentUrl <org url> -Target IpRightStatus -BffApplicationIds <ids> -Revert -Apply

.NOTES
    projects/spaarke-ip-module-r1/notes/defer-issues.md, DEF-40. Live -Apply and -Revert -Apply = owner-approved steps. Auth: the
    operator's own az CLI identity (System Administrator in the environment). No secrets.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [Parameter(Mandatory)][ValidateSet('IpRenewalRow', 'IpRenewalInstruction', 'IpRightStatus', 'IpRightBaseDates', 'IpRightTypeAndParent', 'IpRightFamily', 'IpRightLastChangedBy')][string]$Target,
    [Parameter(Mandatory)][string[]]$BffApplicationIds,
    [string]$OntologyWriterApplicationId,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$BffWritesRenewalRowAsApp,
    [switch]$BffRefusesGenericInstructionWrites,
    [switch]$BffStageChangeWritesAsApp,
    [switch]$BffWritesBaseDatesAsApp,
    [switch]$BffWritesTypeAndParentAsApp,
    [switch]$BffWritesFamilyAsApp,
    [switch]$BffWritesKeyChangePersonAsApp,
    [switch]$BffStoppedDuringApply,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Revert
)

$ErrorActionPreference = 'Stop'
$engine = Join-Path $PSScriptRoot 'Set-DocumentPointerFieldSecurity.ps1'
$arguments = @{
    EnvironmentUrl     = $EnvironmentUrl
    BffApplicationIds  = $BffApplicationIds
    Target             = $Target
    SolutionUniqueName = $SolutionUniqueName
}
if ($OntologyWriterApplicationId) { $arguments.OntologyWriterApplicationId = $OntologyWriterApplicationId }
if ($BffWritesRenewalRowAsApp) { $arguments.BffWritesRenewalRowAsApp = $true }
if ($BffRefusesGenericInstructionWrites) { $arguments.BffRefusesGenericInstructionWrites = $true }
if ($BffStageChangeWritesAsApp) { $arguments.BffStageChangeWritesAsApp = $true }
if ($BffWritesBaseDatesAsApp) { $arguments.BffWritesBaseDatesAsApp = $true }
if ($BffWritesTypeAndParentAsApp) { $arguments.BffWritesTypeAndParentAsApp = $true }
if ($BffWritesFamilyAsApp) { $arguments.BffWritesFamilyAsApp = $true }
if ($BffWritesKeyChangePersonAsApp) { $arguments.BffWritesKeyChangePersonAsApp = $true }
if ($BffStoppedDuringApply) { $arguments.BffStoppedDuringApply = $true }
if ($Apply) { $arguments.Apply = $true }
if ($Verify) { $arguments.Verify = $true }
if ($Revert) { $arguments.Revert = $true }

& $engine @arguments
exit $LASTEXITCODE
