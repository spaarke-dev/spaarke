# Task 046 notes: SpaarkeMaster source sync (phase 1 and the phase 2 tables)

Branch `ip-r1/task-046`, cut from `work/spaarke-ip-module-r1` at `fe1888a7f9`. Export read from spaarkedev1 on 2026-12-11 (a read; nothing was written to dev).

## What the export held

`Export-SpaarkeMasterSource.ps1` (unmanaged + managed, unpack `Both`) ran into the worktree. dev holds SpaarkeMaster **1.3.7.0**; git held 1.3.8.0. The unpack changed 448 paths, about 260 of them real content changes, almost all from other sessions. The script's F12 check failed on the other sessions' drift (`FormWizardHost`, `RecordSection` and two icons are referenced but not in the package). The unpacked tree was copied aside, the source tree restored from git, and the IP components copied back selectively with a one-off script (not committed: whole tables and option sets, roles, the profile and web resources copied as files; attributes, relationships, root components, site map areas and app components inserted as text blocks). The rules-engine sync on master (`61ad6e9751`) used the same selective method.

## Synced (IP components only)

| Type | Count | Notes |
|---|---|---|
| Tables, full folders (forms, views, ribbon diff) | 12 | `sprk_ipfamily`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_ipownership`, `sprk_iplinktype_ref`, `sprk_ipfilingtype_ref`, `sprk_ipstage_ref`, `sprk_ipclosedreason_ref`, `sprk_iptrademarkclass`, `sprk_ipdesignitem` (the last two are the phase 2 tables of task 050; they are in the solution in dev) |
| Dependency table | 1 | `sprk_importbatch` (onboarding): eight IP tables look it up (`sprk_importbatchid`), so the managed import fails without it. Its three other consumers stay out |
| Columns added to existing tables | 33 | 16 office columns on `sprk_countryregion_ref`; `sprk_regardingipfamily` and `sprk_regardingipright` on analysis, communication, decisionrecord, event, memo, signal, todo; `sprk_relatedipfamily` and `sprk_relatedipright` on document; `sprk_purposekey` on `sprk_fieldmappingprofile` |
| Relationships | 142 | appended to the per-table files and listed in `Relationships.xml`; 9 new per-table files |
| Global option sets | 6 | |
| Roles | 2 | Spaarke IP Administrator, Spaarke IP User |
| Field security profiles | 1 | Spaarke IP Inventor Personal Data |
| Web resources | 2 | `sprk_ipadministration`, `sprk_ipright_form.js` |
| Site map areas | 5 | four in Matter Management (patents, trademarks, designs, all IP), one in Administration |
| App module components | 13 per file | Matter Management (and its `_managed` twin) |
| Table-search entries | 12 | |
| Solution root components | 24 | |

Version: `Other/Solution.xml` 1.3.8.0 to **1.4.0.0** (Minor: new tables). Set by hand, as the rows above it in the release log were.

## Not committed: other sessions' drift in the export

- Tables: `sprk_patentclassification`, `sprk_technologyarea`, `sprk_workassignmenttype` (owner decision open, per the 1.3.8.0 release row), `sprk_agentprofile`, `sprk_agentprofileversion`, `sprk_rulesimulation` (rules engine, already on master).
- Columns on existing tables: Matter and Project accrued-spend columns, Event docketing columns (`sprk_blockid` and 21 more), EventType catalogue columns, `sprk_organizationcode`, playbook-run gate columns, ruleset release columns, StoredFile and ProcessingJob links, `sprk_workassignmenttype`, `sprk_modifiedbyperson`, and a removed column on `sprk_externalrecordaccess` and `sprk_invoicesubmission`.
- Roles: Spaarke Onboarding Approver (new); changes to Basic User, Core User, Decision Record Reader, Ontology Service.
- Field security: Spaarke Access Marker Writers (the access-marker lock; **it does not cover the IP tables yet: DEF-12**) and the BFF-managed profile reordering.
- Forms, sitemaps and apps: the FormWizardHost control on many main forms, Console rename and icon changes in the Matter Management site map, the Administration app's component list.
- About 60 PCF bundles and web resources with line-ending or rebuild differences, and `EntityMaps.xml` deleted by the export.

## Checks run

- `pac solution pack` (unmanaged) of the source succeeds; 512 root components, version 1.4.0.0.
- `Find-LeakyDependencies`, `Find-MissingWebResourceReferences`, `Find-EnvironmentVariableValues` on the source: all empty.
- `Test-SolutionCompleteness.ps1` (read-only, dev): the only IP finding is the web resource `sprk_createiprightwizard`, which is in scope but not in SpaarkeMaster in dev (task 048; adding it needs `Assemble-SpaarkeMasterSolution.ps1`, a dev write).

## Live step still open: the verification import (POML step 4)

Needs the owner's OK. See the report of this task for the exact command and rollback.

## uac-r2 review follow-up (2026-12-11)

### What changed

1. **022b fixed.** `sprk_ipright` is in `InheritedAccessPermission.SourceOnlyTables` (`ParentLineage.cs:549`), uac-r2 approved. `AccessPermissionTablesGuardTests` passes (2 of 2).
2. **Core User linking ratchet, option (b).** `config/core-user-wizard-linking-role.json` gains `ipRole` (role `Spaarke IP User`, five bind targets). `CoreUserWizardLinkingGuardTests.IpClosedEntitySets` is the closed list in code: `sprk_countryregion_refs`, `sprk_ipfilingtype_refs`, `sprk_ipstage_refs`, `sprk_ipfamilies`, `sprk_iprights`. `UndeclaredSets` counts an IP-role target only when its set is in that list, so every other set still needs Core User. Must-fire: `sprk_projects` listed only in the IP role fails. Must-not-fire: the five pass. `IpGaps` checks, for both IP roles, AppendTo equal to the effective Read depth (the role's own, or Core User's where the IP role holds none), never above it, and no Delete/Assign/Share on the five tables and no Create/Write on the reference tables (the administrator keeps Write on the filing type).
3. **The grant in source** (both IP roles): `prvAppendTosprk_CountryRegion_Ref`, `prvAppendTosprk_ipfilingtype_ref`, `prvAppendTosprk_ipstage_ref`, each Global (their Read depth; Core User's Read on the office table is Global, the IP roles hold none). Administrator gets the same, because the script defines it as everything IP User holds plus the filing-type Write.
4. **Script:** `scripts/Set-IpPartySchema.ps1` wants the three AppendTo grants (`$BindAppendToTables`) and forbids the IP roles any other privilege on `sprk_countryregion_ref`.
5. **Guards for the IP roles** (`IpRoleSecureRecordDepthGuardTests`): no Global on any record table (only the five reference tables and the nine platform defaults), no Delete/Assign/Share, and every IP record table the roles read at Deep is in the Secure Record census set (`config/secure-record-owner-role.json`, graded by `SecureBuRoleDepthAssertion` clause 1); `sprk_ipinventor` is declared ungraded with its reason. Must-fire and must-not-fire controls are in the same file.
6. **Stage-change ratchet replacement:** `NoStageChangeColumnIsSecured` now also fails when the real `sprk_ipright` Entity.xml does not define one of the eight stage-change columns (`MissingColumns`); `ScanFailsWhenAGuardedColumnIsMissing` is the must-fire control (a copy without `sprk_stageid`, and an entity with none).
7. **Role classification (046b):** unchanged from the first commit.

### Live step (not run): apply the grant to DEV

Dry run and read-back (read-only, exit 1 while the grant is missing, 0 once present):

`pwsh scripts/Set-IpPartySchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify -IpUserRoleName 'Spaarke IP User' -IpAdministratorRoleName 'Spaarke IP Administrator'`

Apply (idempotent; adds only, never lowers; repeats the team and solution-membership steps as no-ops):

`pwsh scripts/Set-IpPartySchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ApplyRoles -IpUserRoleName 'Spaarke IP User' -IpAdministratorRoleName 'Spaarke IP Administrator'`

Expected: `MISSING 'Spaarke IP User' lacks prvAppendTosprk_CountryRegion_Ref at Global` (and the other two, for both roles) before; `ADDED 3 privilege(s)` on apply; the verify run after reads `holds all N wanted privileges` and the business-unit copies line OK. `-Verify` reports a FAIL when a role holds a privilege outside its set, so a stray Read on the office table would show. The script does not touch Core User or any other role. Rollback: `RemovePrivilegeRole` for the three privileges on the two roles (no script path; the owner decides).

### Design question: does a Restricted family make its rights Restricted?

Answered from the code at the tip of `work/spaarke-ip-module-r1` plus this branch.

**(a) No, in none of the three places.**

- *Family wizard copy (036 preview):* `IpFamilyWizardService.cs` (work-branch tip) reads and copies no `sprk_accesspermission`; its only access logic is the caller's own read per right (`CallerCanReadRightAsync`, lines 227 and 674). The right's access columns cannot be a mapping target either: `RecordTableRules.Ip.cs:87-100` puts `sprk_issecure`, `sprk_accesspermission` and `sprk_securitybu` in the right's `TableServerOwnedColumns` and `FixedAfterCreateColumns`, and `RecordCreationService.Mapping.cs:251-252` unions `TableServerOwnedColumns` into the protected set. The commit (037) is still in progress.
- *Reconcile:* `ChildAccessPermissionReconciler.cs:318` and `:1048` iterate `InheritedAccessPermission.Tables` (`ParentLineage.cs:518-521`: to do, event, communication, document), and `AppliesTo` (`:524`) is false for the right. Nothing stamps or reconciles the right's own value. `IpKeyFieldChange.cs:339-342` says the same in a comment ("none today: a no-op").
- *Evaluator:* see (b).

What does carry the family's Restricted: the four child tables (a document, to do, event or communication filed under a right) take the family's value as the top of their filing walk (`SecureChildLineage.cs:344-345` links right to family; `InheritedAccessPermission.ResolveAsync`, `ParentLineage.cs:638-643`). The right, its links, ownership and inventor links do not take it.

**(b) No.** The evaluator (`AccessibleRecordSetService`) asks `ExternalParticipationService.GetRootRecordFlagsAsync`, whose `RootFlagSources` (`ExternalParticipationService.cs:883-889`) holds only `sprk_project`, `sprk_matter` and `sprk_workassignment`; any other type returns empty flags with "No veto applies" (`:988-992`). The effective-flags fold (`EffectiveRootFlags.Fold`) and its filing walk run only where `SecureRootInheritance.Inherits` (`SecureRootInheritance.cs:805`, work assignment and project). So the Restricted veto never reads a right's or a family's own value.

Net effect today: a Restricted family changes nothing for its rights, but rights are `ExternalMarker.Never` (`SecureChildLineage.cs:344`), so no contact plane reaches them either way. The gap matters only if (i) an external grant on a family is decided (task 031) or (ii) something outside the contact plane is meant to honour Restricted on a right (the internal Restricted bar for external-flagged users is communication-only, `RestrictedFilingShareBar.cs:285-365`). Secure is different: it does follow (family is a secure root, rights are children in the lineage and in `RecordOwnershipResolver`).
## IP roles self-contained; IP owner team business-unit placement (2026-12-11)

- Spaarke IP User and Spaarke IP Administrator now hold Read (Global) on `sprk_countryregion_ref`, `sprk_ipfilingtype_ref` and `sprk_ipstage_ref` themselves, beside the AppendTo they already held. Neither role depends on Spaarke Core User being assigned. Changed: both role XML files, the wanted set in `scripts/Set-IpPartySchema.ps1`, `config/core-user-wizard-linking-role.json` (no `readFromRoles`), and `CoreUserWizardLinkingGuardTests.IpGaps` (the role's own Read is required at the declared depth; must-fire controls for a missing or lowered Read).
- IP owner team business-unit placement: `Set-IpPartySchema.ps1` places "Spaarke IP Users" in the environment's customer business unit (found as `Set-CustomerOwnerTeams.ps1` finds it) and moves it there if it exists elsewhere; with no customer unit the team is created in the root and is given no role. Decision functions: `scripts/common/IpOwnerTeamPlacement.ps1`; tests: `tests/scripts/IpOwnerTeamPlacement.Tests.ps1` and `IpOwnerTeamPlacementGuardTests`.
- The team carries the IP User role and the inventor profile membership only; no code assigns records to it.
- Read-only check: `pwsh scripts/Set-IpPartySchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify -IpUserRoleName 'Spaarke IP User' -IpAdministratorRoleName 'Spaarke IP Administrator'` (add `-CustomerBusinessUnitName '<name>'` when more than one customer unit exists).
- Live step (owner OK needed, not run): the same command with `-ApplyRoles` in place of `-Verify`.
