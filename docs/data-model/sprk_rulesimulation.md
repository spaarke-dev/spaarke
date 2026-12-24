# sprk_rulesimulation (Rule Simulation) and the docketing settings policy rows

> **Project**: spaarke-rules-engine-r1, task 303 (FR-15, FR-24, FR-26; decisions U-06, Q5, Q10)
> **Last Updated**: 2026-12-24
> **Status**: Specified and scripted. The table is **live on spaarkedev1** (read-only check 2026-12-11: it exists and its Read privilege is `prvReadsprk_RuleSimulation`) and ships in **SpaarkeMaster 1.3.9.0** (1.3.8.0 does not carry it). The rest of task 700's apply below (purposes, lookups, the `-Verify` run) is not confirmed here; task 700 does it with the owner's go.
> **Script**: `scripts/rules/Deploy-RulesSimulationTable.ps1` (idempotent, additive; `-PlanOnly`, `-WhatIf`, `-Apply`, `-Verify`; `-IncludeStoredFile` adds the stored-file items). Proof: `tests/scripts/Deploy-RulesSimulationTable.Tests.ps1` (in-memory Dataverse).
> **Decision record**: [policy-store-fit.md](../../projects/spaarke-rules-engine-r1/notes/policy-store-fit.md) sections 4.5, 4.6, 4.7 and 10.1 to 10.3 (owner approval 2026-12-09, with the reviewers' conditions).
> **Settings schema**: `content/docketing/schema/settings.schema.json`; defaults `content/docketing/settings/default-settings.json`.
> **Wording**: "rules release" and "release bundle", never a bare "release" (data-onboarding uses "release" for an import batch, D-240).

## Purpose

A run of the rules engine that previews or records a change before it takes effect: the impact report of a candidate rules release, a calendar change, a settings change, or a recalculation change set. One row holds the run's status, its counts and a pointer to the stored per-line report. The per-line diff is a file in the Stored File store (purpose Rules simulation report), never rows, and the row carries counts, ids and codes only, never client data (ADR-015).

User-owned, entity set `sprk_rulesimulations` (the BFF pins this name; the script refuses another), primary name `sprk_name` (text 200, application-required: enforced on forms only, not on API writes). No form, view, ribbon, plugin, business rule or flow: the table is written and read through the BFF only (ADR-002).

## Fields

"Writer" is who may create or update the column. Every column except `sprk_name` is written only by the BFF (server write path). `sprk_createdbyperson` is field-secured (see Security, Field security). The other columns are not: they rest on the table's rights (nobody but the BFF application user holds Create or Write on the table) plus the settings apply's preview check, and a column mask on them would turn a missing grant into a silent null (the ontology review's objection to a secured `sprk_domain`).

| Display name | Logical name | Type | Writer | Description |
|---|---|---|---|---|
| Run (primary key) | `sprk_rulesimulationid` | Primary key | BFF | A deterministic GUID computed from the run id, so a retried create lands on the same row. No alternate key. |
| Name | `sprk_name` | Text (200), primary name | BFF | e.g. "Impact of 2027.Q1.1". A code or label, never client data. |
| Domain | `sprk_domain` | Choice, global `sprk_policydomain` | BFF | Docketing in R1. Keeps the table open to a second engine domain. |
| Kind | `sprk_kind` | Choice (local) | BFF | Release apply 100000000, Calendar change 100000001, Settings change 100000002, Rule version 100000003 (reserved for R2), Recalculation 100000004. See "Deviation" below. |
| Status | `sprk_status` | Choice (local) | BFF job | Queued 100000000, Running 100000001, Completed 100000002, Failed 100000003, Cancelled 100000004. |
| Processing Job | `sprk_processingjob` | Lookup -> `sprk_processingjob`, **RemoveLink** | BFF | The run record of the job (the task 401 run-record pattern). |
| Rules Release From | `sprk_releasefrom` | Lookup -> `sprk_ruleset`, **RemoveLink** | BFF | The applied rules release compared from (its manifest row); empty for a first rules release. A citation (see Secure matters). |
| Rules Release To | `sprk_releaseto` | Lookup -> `sprk_ruleset`, **RemoveLink** | BFF | The candidate rules release. A citation. |
| Settings Version | `sprk_settingsversion` | Lookup -> `sprk_policyversion`, **RemoveLink** | BFF | The docketing settings version the run used. **Organization-level versions only** (see Secure matters). A citation, not a filing parent. |
| Created Count | `sprk_createdcount` | Whole number 0 to 2,147,483,647 | BFF job | Tasks the run would create or created. |
| Changed Count | `sprk_changedcount` | Whole number | BFF job | Tasks whose dates or fields would change. |
| Superseded Count | `sprk_supersededcount` | Whole number | BFF job | Tasks that would be superseded. |
| Unchanged Count | `sprk_unchangedcount` | Whole number | BFF job | Tasks found unchanged. |
| Held Count | `sprk_heldcount` | Whole number | BFF job | Changes held for a person to accept because the Task was edited or accepted (FR-17). |
| Error Count | `sprk_errorcount` | Whole number | BFF job | Items the run could not evaluate ("cannot evaluate"). |
| Report File | `sprk_reportfile` | Lookup -> `sprk_storedfile`, **RemoveLink** | BFF | The per-line JSON diff, a stored file with purpose Rules simulation report. |
| Completed On | `sprk_completedon` | Date and time (UserLocal, explicit) | BFF job | Empty until the run finishes. |
| Created By (Person) | `sprk_createdbyperson` | Lookup -> `systemuser`, **RemoveLink** | BFF | The person who asked for the run, resolved server-side (`createdby` is the BFF application user). **Field-secured.** A preview writer (task 414) stamps it on the server from the caller, in the create, never from a request value. |

`statecode` / `statuscode` keep the platform defaults and carry no run meaning; the lifecycle is `sprk_status`.

Every lookup is RemoveLink, shows no entry in the target's Related menu (`DoNotDisplay`), and none cascades: deleting a rules release, a job or a settings version outside the BFF leaves the simulation row intact.

### Relationship names

`sprk_rulesimulation_processingjob`, `sprk_rulesimulation_releasefrom`, `sprk_rulesimulation_releaseto`, `sprk_rulesimulation_settingsversion`, `sprk_rulesimulation_reportfile`, `sprk_systemuser_sprk_rulesimulation_createdbyperson`.

## Security

| Control | Setting | Where it is applied |
|---|---|---|
| Table privileges | Create, Write, Delete, Append, Assign and Share: the BFF application user only. **No security role holds Read above Basic** (no Business Unit, Deep or Organization Read; task 413 D6, uac-r2 2026-12-11, which replaces the earlier Docketing administrator Organization-depth Read). The only Read is the restricted-content owner team's own role, at Basic (`config/restricted-content-owner-role.json`, `prvReadsprk_RuleSimulation`), so Dataverse accepts the team as the owner. The BFF is the only reader and filters per reader (the read route is a later slice). | The table is live on spaarkedev1 (read-only check 2026-12-11: `prvReadsprk_RuleSimulation` matches the config entry exactly) and ships in SpaarkeMaster 1.3.9.0 (1.3.8.0 does not carry it). `scripts/Set-CustomerOwnerTeams.ps1` and the control plane's H7c / H13 apply the team's role. **Precondition:** the control plane embeds `config/restricted-content-owner-role.json` and refuses (`PrivilegeNameMismatch`) on a stamp without the table, so SpaarkeMaster 1.3.9.0 is published AND imported on every stamp H7c targets before a control plane with this entry deploys, with no manifest rollback below 1.3.9.0. On DEV, `Set-CustomerOwnerTeams.ps1 -Apply` then `-Verify` runs before any BFF with the 413a-4 wiring. Enforced by `RuleSimulationReadDepthGuardTests` (Read at most at Basic; no role in the solution source, `config/*.json` or the control plane's sources holds Create, Write, AppendTo, Assign, Share or Delete) and `RestrictedContentOwnerRoleGuardTests`. |
| Owner | UserOwned. **The customer's restricted-content owner team** (`Spaarke Restricted Content Owners`, memberless) in the customer's top business unit above the BFF application user's OWN business unit, for a person-started and a job-started change set alike, and for its report Stored File too (`RecordOwnershipContext.ForRulesChangeSet`, task 413a-2b, D6). Never the requester's team, the application user or a default team. Fail closed: no customer unit, the Secure Record unit, or a team that is missing, ambiguous or has a member refuses (`record_owner_restricted_content_team_unresolved`) and writes nothing. | Task 413a-2b (`ChangeSetStore`; callers pinned by `RulesChangeSetOwnerCallerGuardTests`) |
| Writer-only in code | `RecordTableRules` registers the table with `GenericCreateRefused` and every column except `sprk_name` in `WriterOnlyColumns`, so the generic create path, `noClientRegistryCreate.test.ts` and the data-onboarding bulk writer all refuse it. | Task 414 |
| Field security | `sprk_createdbyperson` only: "Spaarke BFF-Managed Field Writers" reads, creates and updates it, "Spaarke BFF-Managed Field Readers" reads it. The lock and its two rows go together. | Solution source (`Entities/sprk_RuleSimulation/Entity.xml`, `Other/FieldSecurityProfiles.xml`) and `Deploy-RulesSimulationTable.ps1`, with or without `-IncludeStoredFile`. Not in `Set-ChildRecordCreatorPersonSchema.ps1`: its list equals `RecordCreatorPerson.StampedChildTables`, the child tables whose creator the ownership resolver reads, and this table is not one. Enforced by `ScriptSecuredColumnsSourceGuardTests`. |
| Preview check | A settings apply accepts a preview row only when the BFF application user created it and was the last to change it, neither on anyone's behalf, and its kind, status, domain, settings version, person and completion time match. So a preview writer creates and completes the row as the application. | `DocketingSettingsService.CheckPreviewAsync` |
| Not in | The owner census `ChildTables`, `SecureChildLineage`, `RecordFamilyEdges` and `secure-record-owner-role.json`; nothing in access inheritance. It is not a secure-family table (uac-r2 review, 2026-12-08). | n/a |

### Secure matters (uac-r2 conditions a and b)

The table is not a secure-family table **only if both hold**:

- **(a) `sprk_settingsversion` names only an organization-level policy version.** A matter-scoped version is that matter's own content. The BFF refuses a matter-scoped version when it stamps the lookup. The lookup, and any `sprk_ruleset` lookup that could name a matter-scoped rule set, is classified as a **citation** (`RecordOwnershipResolver.CitationLookups`), not a filing parent, so it never makes the simulation a child of that matter.
- **(b) The report file omits every event in an effectively secure matter** (unknown counts as secure). The counts exclude those events and carry no aggregate for them (owner decision U-22, working position: exclude). The Stored File row that holds the report has an audience no wider than the simulation's.

## Stored File additions (ebilling-r1 owns `sprk_storedfile`; reviewed 2026-12-08)

Created by the script only with `-IncludeStoredFile`; run it in the same release as the C# change below, because the script is the only place the Dataverse side is made.

| Item | Setting |
|---|---|
| Global choice `sprk_storedfilepurpose` | **100000005 Rules release bundle** (parent `sprk_ruleset`) and **100000006 Rules simulation report** (parent `sprk_rulesimulation`), after ebilling's 100000000 to 100000003 and data-onboarding's **100000004 Import report**. The script never inserts 100000004: it stops with exit 2 when 100000004 is missing, so the values keep the order `Deploy-EbillingStoredFileSchema.ps1` lists them in. |
| `sprk_storedfile.sprk_ruleset` | Lookup -> `sprk_ruleset`, RemoveLink, Related-menu entry hidden. Relationship `sprk_storedfile_ruleset_ruleset`. |
| `sprk_storedfile.sprk_rulesimulation` | Lookup -> `sprk_rulesimulation`, RemoveLink, hidden. Relationship `sprk_storedfile_rulesimulation_rulesimulation`. |
| Field security on both lookups | Secured like the other parents: read for every user, create and update for the BFF application user only. Profiles "Spaarke BFF-Managed Field Readers" (read) and "Spaarke BFF-Managed Field Writers" (read, create, update). The script reuses them and never creates a profile or changes a member; it stops with exit 2 when the pair is missing, the writer holds a human or a team, or no application user is in the writer profile. |
| `$PurposeChoice` in `Deploy-EbillingStoredFileSchema.ps1` | Now lists all seven purposes. A live environment must gain 100000005 and 100000006 (this script, or the owner's apply) **before** the ebilling script is run again: its `Get-GlobalChoiceConflict` demands an exact option match and stops otherwise. |

Exactly one parent lookup is set on a Stored File row (enforced by the BFF, not the schema).

### C# sites for the stored-file change (hand-off to tasks 201, 210, 414)

Not part of task 303; listed so none is missed. Each needs the two new purposes and parent kinds:

- `Services/Finance/Files/StoredFileContracts.cs`: `StoredFileParentKind`, `TableOf`, `EntitySetOf`, `ParentLookups`, `ContainerOf`.
- `StoredFileReconcileJob`: its column set and `ContainerOfTable`.
- The stored-file contract and reconcile tests; container changes in bicep, the role script and the tests (a dev provisioning step needing the owner's OK).
- Writes only through `StoredFileService`, with the approving user as the acting user; readers need Read on the parent; the Servable wait applies as for every purpose. A recalculation report (purpose Rules simulation report) is written through `CreateRulesChangeSetReportFileAsync` and owned like its row (D6, task 413a-2b); the person who started it is only recorded.

## Deviation from the approved column list

policy-store-fit.md 4.6 lists four kinds. This script adds a fifth, **Recalculation 100000004**, appended after the approved four so no approved value moves. Task 413 stores its recalculation change sets here (FR-24, previewed and rollback-able) and has no other kind to use. It is additive; the owner's sign-off of 4.6 did not cover it, so it is reported as a question (see the task notes).

## The docketing settings rows (policy store, no new table)

Docketing settings are **one policy**, `DK-SETTINGS`, not a table. They are policy rows, so the Q5 conditions from the ontology-r1 review apply.

| Column | Value |
|---|---|
| `sprk_policy.sprk_policycode` | `DK-SETTINGS`. Every docketing policy code uses the **`DK-` prefix**. |
| `sprk_policy.sprk_domain` | Docketing (100000002) |
| `sprk_policyversion.sprk_ruletype` | **DocketingSettings (100000022)**: a *system* rule type. |
| `sprk_policyversion.sprk_rulebody` | The settings JSON, at most 100,000 characters, valid against `settings.schema.json`. |
| The six domain-conditional required columns (`sprk_lane`, `sprk_subjecttype`, `sprk_priority`, `sprk_messagetemplate`, `sprk_proposedaction`, `sprk_shortheadline`) | **Empty** (Q6). Empty is safe for every Signals reader because the domain filter drops the row first. |
| `sprk_ruleset`, `sprk_matter`, `sprk_tenant`, `sprk_severity`, `sprk_worktype`, `sprk_shortname`, `sprk_countstowardsuppression`, version `sprk_procedureversion` | Never set. |
| `sprk_procedureassignment` | **No row is ever written** (L-1); billing's resolver throws on a row it does not know. An ArchTest in task 302 enforces it. |

Conditions on these rows (ontology-r1 review, Q5):

- **(a) Ownership of the stamps.** The docketing settings service (task 418) is the only writer of the settings policy. It owns `sprk_currentversion` and `sprk_inforceto` on `DK-` rows and states this in its code and tests. The ontology D-14 admin stamps apply to Ontology policies only.
- **(b) System rule type.** A system rule type holds configuration, not a predicate: it is never authorable and never evaluated (`SubmissionIntegrity`, `DocketingSettings`). The component model section 4.11 gets one line saying so, through the terminology PR (reviewed by ontology-r1).
- **(c) The `DK-` prefix** is agreed; `sprk_policycodekey` already makes codes unique across domains.

Versioning: each save writes a new immutable `sprk_policyversion` (effective-dated through `sprk_inforcefrom`, audited, previewed before save per FR-26 and design 14.1). The default file `content/docketing/settings/default-settings.json` is seeded by task 418 as version 1, idempotently: a tenant that already has a version is never overwritten.

### Settings body (shape)

Closed schema (`additionalProperties: false`); an unknown key or a wrong type fails validation. Top-level keys: `schemaVersion`, `profile` (Essential, Standard, Comprehensive), `releaseApply` (Approve or Auto, `impactReportRequired` fixed true, optional pinned rules release), `ruleApplicability` (bulk entries by jurisdiction, IP type, rule type or practice group, and excluded rule keys), `recordScope` (client and record-type exclusions), `fieldWriteControl` (Auto, Confirm or Never per field, with defaults), `gateOverrides` (lowering only), `manualValuesWin` (fixed true), `recalculation` (approval role, preview fixed true), `projection` (horizon, `maxSteps` 1 to 1000, expectations), `reminders`, `killSwitches` (engine, sweeps, USPTO pollers, AI parts), `severityOverrides` and `creationTimeDateFacts` (map one to one onto `AnalysisSettings.Create`). A per-record engine scope is **not** in the body: it belongs on the IP right record (open with spaarke-ip-module-r1).

What the schema cannot say is checked by the settings service and stated in the schema descriptions: a Mandatory rule cannot be disabled, a gate may only be lowered (Confirm to Auto returns 400), a disable needs a fresh impact-preview id, ids must resolve against the applied rules release, and a registered check id is required in `severityOverrides`.

## Hand-offs

| To | What |
|---|---|
| Task 418 (settings service and seeding) | The body shape above; seed `default-settings.json` as version 1 of `DK-SETTINGS`; own `sprk_currentversion` and `sprk_inforceto`; the precedence order of `ruleApplicability` entries is yours (Helios review R14). |
| Task 700 (live apply) | The script needs the two BFF-managed profiles in every mode but `-PlanOnly` (it secures `sprk_createdbyperson`; without the pair as required it writes nothing and exits 2, `-Verify` 1). Run the script `-PlanOnly`, then `-WhatIf`, then `-Apply -IncludeStoredFile` twice (the second must create nothing), then `-Verify -IncludeStoredFile`. No role gets Read above Basic on `sprk_rulesimulation` (D6), and no Create / Write / Delete for any user; the table is already live on spaarkedev1 and ships in SpaarkeMaster 1.3.9.0; publish and import 1.3.9.0 on every stamp H7c targets before a control plane carrying the `sprk_rulesimulation` entry of `config/restricted-content-owner-role.json` deploys (it refuses with `PrivilegeNameMismatch` on a stamp without the table; no manifest rollback below 1.3.9.0), and on DEV run `scripts/Set-CustomerOwnerTeams.ps1 -Apply` then `-Verify` before the 413a-4 BFF, so the restricted-content owner role gains `prvReadsprk_RuleSimulation` at Basic. Insert 100000005 and 100000006 before the ebilling script is run again. Each live step needs the owner's yes. |
| Tasks 414, 413 | `RecordTableRules` writer-only registration, `CitationLookups`, the change-set owner (D6: the customer's restricted-content owner team, 413a-2b), the secure-matter exclusion (conditions a and b), the `Recalculation` kind. |
| Tasks 201, 210 | The stored-file C# sites above. |
| Task 302 | The `sprk_storedfile.sprk_ruleset` lookup and both purposes are created by the 303 script, not by 302; 302 must not duplicate them. |
