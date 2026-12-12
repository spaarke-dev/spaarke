# Task 418 — Admin settings service (results)

Decisions are in `task-418-escalation-admin-marker.md` (owner decision 2026-12-11, points 1 to 5). This note records what was built, the
deviations, the gates, and what tasks 700 / 701 and the reviewer must do.

## What was built

| Piece | File |
|---|---|
| Docketing administrator marker (ADR-008 filter) | `src/server/api/Sprk.Bff.Api/Services/Rules/Admin/DocketingAdminMarker.cs` |
| Settings rows (DK-SETTINGS, versions) | `Services/Rules/Admin/DocketingSettingsStore.cs` |
| Checks (schema + release) | `Services/Rules/Admin/DocketingSettingsValidator.cs` |
| Propose / apply / seed / preview check | `Services/Rules/Admin/DocketingSettingsService.cs` |
| Audit event per change | `Services/Rules/Admin/AdminAuditWriter.cs` (EventIds 50560-50562) |
| Per-run settings version + gate snapshot | `Services/Rules/Admin/DocketingRunSettingsLoader.cs` |
| Routes | `Api/Rules/RulesAdminEndpoints.cs` (4 routes); marker added to both routes of `Api/Rules/RulesStoreEndpoints.cs` |
| DI | `Infrastructure/DI/RulesModule.Admin.cs` |
| Job wiring (401 hand-off) | `EvaluateActionJobHandler.SettingsVersionOfAsync` + `LoadGatesAsync` |
| Gate map per (rule, kind) (402 hand-off) | `Execution/Core/GatePolicy.cs` (`GateSettings.ByRuleKeyAndKind`, one line in `Effective`) |
| Deterministic settings ids | `Release/ReleaseManifestRow.cs` (`DocketingSettingsPolicyId`, `DocketingSettingsVersionIdFor(n)`; v1 = the H12b seeder's ids, pinned by a test) |
| Unversioned index reuse | `Store/CompiledIndexCache.cs` (`UnversionedSettings`, `ServesUnversioned`) |
| Embedded content | `Sprk.Bff.Api.csproj`: `settings.schema.json`, `rule.schema.json`, `default-settings.json` (linked) |
| Schema description fix | `content/docketing/schema/settings.schema.json` `gateOverrides` item: GatePolicy.Rank order, tightening only |

### Routes (all: `RequireAuthorization("SystemAdmin")` then `RequireDocketingAdministrator()`)

- `GET /api/rules/settings` — the version in force; the embedded defaults with `seeded: false` before the first change.
- `GET /api/rules/settings/versions/{versionId}` — one version; 404 `rules.settings.not_found` for any id that is not a DK-SETTINGS version.
- `POST /api/rules/settings/proposals` — body = the whole settings document; 201 `{proposalId, versionNumber, previewRequired}`.
- `POST /api/rules/settings/proposals/{versionId}/apply` — body `{previewId?}`; 200 `{versionId, versionNumber, replacedVersionId, settingsVersion}`.
- `POST /api/rules/releases`, `GET /api/rules/releases/current` — unchanged handlers, marker added.

### Marker

`prvReadsprk_RuleSimulation` (schema name casing; the probe compares ordinal-ignore-case), asked through
`CallerRecordAccessProbe.CallerPrivilegeAnswerAsync` with the caller's bearer token. Held: next. NotHeld: 403 `rules.admin.not_docketing_admin`
(reasonCode `sdap.access.deny.insufficient_privilege`). Faulted, an exception, or no probe registered: 403 `rules.admin.system_failure`
(reasonCode `sdap.access.error.system_failure`). The policy runs first, so a non-admin is 403 before the probe is asked.

### Settings flow

1. Propose: strict parse (no duplicate keys, at most 100,000 characters) → JSON Schema (settings + rule schema, embedded) → release checks →
   seed DK-SETTINGS if absent → create version N+1 (id = v5 UUID of `docketing-settings-policy-v{N+1}`; `sprk_inforcefrom` empty; author = caller's
   systemuser; owner from the resolver) → audit `SettingsProposed`.
2. Apply: proposal must be a DK-SETTINGS version, not already applied, numbered above the version in force and created after it was applied
   (else 409 `stale_proposal`) → re-check against the release applied NOW → when `profile`, `ruleApplicability` or `killSwitches` differ from the
   version in force, a preview is required → stamp proposal `inforcefrom` = now and old `inforceto` = now → move `sprk_currentversion`
   conditionally on the policy row version (DBConcurrency → undo both stamps, 409 `concurrent_change`) → `CompiledIndexCache.Invalidate` → audit `SettingsApplied`.
3. Preview check (`sprk_rulesimulation`): kind 100000002, status 100000002, domain Docketing, `sprk_settingsversion` = the proposal,
   `sprk_createdbyperson` = the caller, `sprk_completedon` set, not more than 1 minute in the future, and at most `PreviewValidity` (30 min) old.
   Missing id 400 `preview_required`; mismatch 400 `preview_invalid`; too old 400 `preview_expired`.
4. Seed: the policy is found by code AND the Docketing domain filter (re-checked per row); two rows = 503. Absent: create the policy with the
   seeder's id, version 1 from the embedded defaults (in force from 2026-01-01, the seeder's date), then the pointer (`SettingsSeeded`). A policy with
   no current version is completed only when it has the seeder's id (the seeder refuses the other case too). A create fault is re-read; never a second policy.

### Checks (DocketingSettingsValidator)

- `excludedRuleKeys`: unknown key 400 `unknown_rule`; Mandatory rule (any Mandatory member or a Mandatory watch) 400 `mandatory_rule`.
- `suppressedReminderSets`: a set used by a Mandatory member or watch 400 `mandatory_reminders`.
- `gateOverrides`: unknown rule 400; an `outcomeType` the rule has no gate for 400 `gate_scope_empty`; rank below the strictest covered gate 400
  `gate_looser_than_rule` (GatePolicy.Rank: Auto 0, Draft 1, Confirm 2, Manual 3 — so Confirm→Auto and Confirm→Draft are both 400).
  Covered gates are the evaluator's: members, watch, watch lapse Action (Auto), cycle schedule → CreateEvent; closure-group close gates, block close
  (Confirm if a Mandatory member, else Auto), watch close (quick Auto, else Confirm) → CloseEvent; gated outcomes by type.
- No release applied while the document names rule keys or reminder sets: 409 `no_release`. A release that is pending or unavailable: 503.

### Engine wiring

- `SettingsVersionOfAsync`: the id of the version in force; `"none"` when DK-SETTINGS does not exist or no settings service is registered
  (the evaluation unit rigs); unreadable/unusable settings → the run fails retryable with `rules.settings.unavailable` before evaluation.
- `LoadGatesAsync(settingsVersion)` runs at the start of `ExecuteAsync`, before anything is written, so a redelivery executes under the version its
  first delivery recorded. `GateSettings` is registered scoped from `DocketingRunSettingsLoader.Gates` in `RulesModule.Admin.cs` (after
  `RulesModule.Executor.cs`'s `TryAddSingleton(GateSettings.None)`; AddAdmin runs after AddExecutor).
- `outcomeType` → IntentKind: CreateEvent→CreateTask, CloseEvent and SupersedeEvent→CloseTask, UpdateField, CreateRecord, CreateFamilyMembers,
  Notify, Email→EmailDraft. An override with no outcomeType goes to `ByRuleKey` (every intent of the rule, RaiseRenewal included).
- Index: the compiled index does not depend on the settings, so an unversioned (`"none"`) load reuses the tenant's index of the same release and
  content whatever its settings version; a versioned load is never served another version's index. Without this the one-entry cache would rebuild
  every time a job (versioned) and an interactive / provenance / office-notice request (`"none"`) alternate.

## Deviations (for review)

1. **Handler edit beyond `SettingsVersionOf()`.** The method became `SettingsVersionOfAsync` (async; it reads Dataverse), its one call site awaits
   it and fails the run retryable when it returns null, and `ExecuteAsync` gained the `LoadGatesAsync` call (the resume path must apply the gates of
   the recorded version). `UnversionedSettings` now aliases `CompiledIndexCache.UnversionedSettings` (same value, pinned by a test).
2. **Files outside the brief's edit list:** `GatePolicy.cs` (the per-(rule, kind) map: without it an override limited to one outcome type cannot be
   applied), `ReleaseManifestRow.cs` (deterministic ids, the seeder's), `CompiledIndexCache.cs` (index thrash), `Sprk.Bff.Api.csproj` (embedding),
   `settings.schema.json` (description fix, decided).
3. **Audit is a structured log event**, not a table row (EventIds 50560-50562, ids only). The durable record of what changed and who authored it is
   the immutable version row (`sprk_authoredby`, `sprk_inforcefrom`, `sprk_inforceto`), as the Ontology change history does. Known limit: who
   applied a version (as opposed to who authored it) and with which preview is only in the log.
4. **Preview requirement trigger** is `profile`, `ruleApplicability` or `killSwitches` differing from the version in force (the sections that can
   switch rules or engine parts off). The notes say "a disable"; this is the reading used.

## Undecided / hand-offs (not done here)

- **`ruleApplicability.entries` semantics.** The schema says a bulk disable "never reaches a Mandatory rule (service check, 400)" and "most specific
  scope wins (the precedence table of Helios review R14 is task 418's acceptance test)". The notes do not decide whether a bulk entry that covers
  Mandatory rules is a 400 or is applied minus the Mandatory rules, and nothing in the engine applies applicability, profile or kill switches yet.
  The validator does not refuse bulk entries. Owner / later task. **Decided in the pass 1 fixes: 400** (see below).
- **Engine-time application** of profile, applicability, kill switches, reminders suppression, severity overrides: not built (only gates are wired).
- **Remaining schema "service checks"** not built: `pinnedRelease` exists, field allow-list (task 404), `severityOverrides` registry, recordScope client resolve.
- **A new release is not re-checked against the settings in force** (a later release could make an excluded rule Mandatory). The engine-time
  application must ignore an exclusion of a Mandatory rule.
- **Interactive path** (`InteractiveRulesService`) still records `"none"` and applies no gate overrides; it now shares the job's index (no thrash).
  **Pass 1 fixes:** it now records the version in force; gate overrides are still not applied there (known limit).
- **By-version report route** (`RulesProvenanceEndpoints.cs`, 419): its ledger text says 418 adds the marker; not in this brief, not added.
  **Pass 1 fixes:** added.

## Tasks 700 / 701

- **700 (live, owner's yes per step):** create the security role **Docketing administrator** on DEV and in SpaarkeMaster. **Read on
  `sprk_rulesimulation` (privilege `prvReadsprk_RuleSimulation`) at Organization: owner decision 2026-12-12** ("Docketing administrator reads
  all change sets and previews"). Nothing else docketing-specific. Besides it, only the restricted-content owner role holds a privilege on
  `sprk_rulesimulation` (Read at Basic, 413a-2b D6). uac-r2's binding conditions for the Organization depth:
  - **(a) One allowance.** The 413a-2b depth census (`RuleSimulationReadDepthGuardTests`) gets a single, named, explicit allowance for this
    ONE role and this ONE privilege at Organization, citing "owner decision 2026-12-12". Every other role keeps the Basic ceiling, and a control
    shows another role at Organization still fails. NOT built on the 418 branch: the guard is 413a-2b's and is not on this branch, and the role
    file does not exist yet. It lands with task 700 (or on the project branch once 418 and 413a-2b are both in), in the same change as the
    role file.
  - **(b) No other wide reads.** The role holds no Read above Basic on `sprk_storedfile` or on any other table the change-set report touches.
    The report file is readable only through the BFF route (the docketing marker plus D6 condition-4 trimming). A guard assertion for this
    goes in with (a).
  - **(c) Named users only.** Assign the role only to named users, never to a team (business-unit default, owner or Secure Record teams).
    Nothing on the 418 branch scripts role placement, so this is a task 700 requirement: any script that places the role must refuse a team
    and `-Verify` must report a team holding it.
  - **(d) Direct grant only.** The docketing marker passes only when a role assigned to the user directly grants the privilege
    (`DocketingAdminRoleGrant`, K4 above); team-inherited does not count. Built.
  - **(e) Stored counts.** The columns stored on `sprk_rulesimulation` keep excluding secure items: 413a-3's F4-1, done on its branch. The
    Organization depth depends on it.
  Assign the role to the people who also hold the BFF Admin or SystemAdmin app role. Until then every docketing admin route (settings AND
  `/api/rules/releases`) answers 403 to everyone, except users whose own directly-assigned role grants the privilege (K4).
- **701 (smoke):** on DEV, a platform admin WITHOUT the role gets 403 `rules.admin.not_docketing_admin` on `GET /api/rules/settings` and
  `GET /api/rules/releases/current`; WITH the role gets 200 (settings) / 200 or 404 `rules.release.none_applied` (releases).

## Gates

All local; no DEV/Azure call. Rigor FULL. `/conflict-check` not run (sub-agent; the caller runs it at merge). Ledger count: 167 here (166 + the
new `RulesAdminEndpoints.cs`); a count conflict with parallel branches at merge is expected.

- **BFF build:** 0 warnings, 0 errors.
- **Rules unit + auth tests** (`dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`): 2654 passed, 0 failed (final run after every fix and after the mutation files were restored). The first full run
  found 14 failures caused by this change and fixed: the 4 admin handlers took services without `[FromServices]` and minimal APIs inferred a body,
  which broke every host that maps `MapRulesEndpoints` (11 `HeldChangeAcceptAuthTests` cases plus the admin source test's repo-root lookup).
- **Full ArchTests:** first run 5 failed / 3411 passed; all five were this change and are fixed (re-run of the affected classes: 257/257):
  - ADR-010: a `*Settings` type must be an options POCO, so the scoped run-settings service is now `DocketingRunSettingsLoader`.
  - ADR-038 B3: the DI test asserted `NotBeNull`; it now exercises the resolved loader.
  - 082d current-version ratchet: the guard did not know the task-302 helpers `RuleDomains.AddDomainFilter` / `IsDomainRow` (the store uses
    both). Added them to the guard's set, with two must-not-fire controls; the existing must-fire controls are unchanged.
  - 188 r4e generic writers: `DocketingSettingsStore::MovePointerAsync` listed (writes `sprk_policy.sprk_currentversion` only).
  - 146 child-record census: `DocketingSettingsService.cs` `sprk_policy` 1 and `sprk_policyversion` 1, both Routed (IRecordOwnershipResolver,
    refusal 403 `owner_unresolved`, nothing written).
- **`dotnet format whitespace --verify-no-changes`** on every changed C# file: clean.
- **Mutation proofs** (one build, six mutations, then every file restored from a copy; filter Rules.Admin + AdminAuthTests + ReleaseImportAuthTests,
  17 failed / 100 passed under mutation):
  - Marker lets NotHeld through → the 4 "platform administrator WITHOUT the docketing privilege" settings cases fail.
  - `RulesStoreEndpoints.cs` back to HEAD (no marker) → the releases marker must-fire cases (4) and the ADR-008 source test fail.
  - Preview age check disabled → the 31- and 600-minute expired-preview cases fail.
  - Per-(rule, kind) gate lookup broken → `A_rule_and_kind_override_tightens_only_that_kind_of_that_rule` fails.
  - Cache unversioned reuse off → the reuse test and the two apply/cache-drop tests fail.
  - Handler ignores the settings loader (the old behaviour: records "none", no gates) → both `EvaluateActionSettingsTests` fail.
- **Publish size** (BFF Hygiene §10 + NFR-01): `dotnet publish -c Release`, framework-dependent linux-x64, Release, `Compress-Archive -CompressionLevel
  Optimal` (PowerShell 7) over the publish folder, PDBs included; both sides from clean exports at short scratch paths. Master b5b356aade (the
  merge-base): 45,193,430 bytes; branch: 45,385,646 bytes; **delta +192,216 bytes (+0.19 MB)**. Uncompressed: `Sprk.Bff.Api.dll` +512,000,
  `.pdb` +79,512; no new files (188 = 188). No package added.
- **CVE:** `dotnet list package --vulnerable --include-transitive` for Sprk.Bff.Api: no vulnerable packages.
- **Placement:** BFF, per the design's placement section and `.claude/constraints/bff-extensions.md` (admin surface of an existing BFF module; no
  new package, no new hosted service).

## uac-r2 pass 1 fixes (2026-12-11)

Base: `b0e40afb02` merged with `work/spaarke-rules-engine-r1` (`d74dc9abc8`: 413a-2's `sprk_rulesimulation` registry entry, ChangeSetStore and
the notes; no conflicts). Item by item:

1. **Role depth: HELD for the owner, unchanged here** (the role config and the Organization/Basic text above are as they were). Done regardless
   of the answer: `("sprk_rulesimulation", "prvReadsprk_RuleSimulation")` is in `SecureBuRoleDepthAssertion.RestrictedContentPrivileges`.
   The pin test `RestrictedContentPrivileges_CoverTheFiveHardDenyTables_UnderTheirLiveNames` required the depth list to equal the resolver's
   hard-deny tables exactly; it now names six privileges and requires the hard-deny tables plus `sprk_rulesimulation` (the one entry outside
   them). **For the owner:** the census grades a depth-list Read like a hard-deny table's, so if the answer is Organization the census will
   report the Docketing administrator role; with Basic it does not. **K8:** after the merge `sprk_rulesimulation` is NOT in
   `RecordOwnershipResolver.RestrictedContentTableSet` (sprk_storedfile, sprk_procedureassignment, sprk_ruleset, sprk_policy,
   sprk_policyversion). 413a-2b (`68762758b9`, branch `...-t413a2b`, not merged here) does not add it there either: it adds a separate
   `RulesChangeSetTableSet` [sprk_rulesimulation, sprk_storedfile] and says in its comment that `sprk_rulesimulation` "is not a hard-deny table".
   So K8 as worded does not hold on either branch; the depth list carries the table on its own entry instead.
2. **Generic writers.** `sprk_rulesimulation` stays CreatedOnlyByItsWriter. `sprk_policy` {`sprk_currentversion`, `sprk_policycode`,
   `sprk_domain`} and `sprk_policyversion` {`sprk_rulebody`, `sprk_inforcefrom`, `sprk_inforceto`, `sprk_versionnumber`, `sprk_ruletype`,
   `sprk_policy`} are `WriterOnlyColumns`, with `GenericCreateOnlyRefused` (the `sprk_playbookrun` / DEF-061 precedent) and both tables in
   `RecordCreationService.NotCreatedHereTables` (Repair and the repair pass skip them, as when they were unregistered).
   **Not the whole tables.** No generic path writes either table (grep proof below), so whole-table was tried first; the full ArchTests
   then failed `FeatureRolePrivilegeGuardTests` "native write hardening": a CreatedOnlyByItsWriter table admits no person-role write, and the
   role files give **Spaarke Billing Administrator** Create/Write (Basic) and **Spaarke Ontology Administrator** Create/Write/Delete (Deep) on
   both tables, because `RuleSetService`, `ProcedureAssignmentService` and the ontology admin services write them AS the person. Whole-table
   would mean taking those privileges away (or baselining them), which is not this task's call, so the brief's column set is used. Known
   limit: a generic **delete** of a policy or version, and a generic update of its other columns (`sprk_name`, description), are not refused.
   Grep proof (BFF `src/`) that no ontology or billing writer uses the generic paths:
   - Writers of the two tables are typed: `DocketingSettingsService`/`DocketingSettingsStore`, `RuleSetService`, `ProcedureAssignmentService`,
     `OntologyAdminAuthoringService`/`OntologyAdminClassificationService`/`OntologyAdminRulesService` (run-as-user POSTs). None of these files
     references `RecordCreationService`, `UpdateRecordActionCore`, `DataverseUpdateHandler`, `OwnedChildWrite`, `ChildRecordEndpoints` or
     `IFieldMappingDataverseService`, and none asks `RefuseAppOnlyWrite` / `RefuseWriterOnlyColumns`, so the column refusal does not reach them.
   - `ChildRecordEndpoints.RefileTables` = todo, memo, invoice, reportcard, analysis; the client's `BFF_CHILD_CREATE_TABLES` has no policy table.
   - `config/*.json` hits for the two tables are role privilege files only; the H12b / control-plane seeders run outside the BFF.
   - `RecordCreationService` refused a table with no registry entry, so the generic create of both was already refused; it still is.
   The chat create tool now refuses the two tables with its own words ("written only from their administration pages"), not the signal
   wording. Must-fire tests (new): `PolicyRuleColumnsWriterOnlyTests` (every column x 4 key forms x 3 identities; Update Record node set,
   cleared and as a lookup bind; output mapping typed, text and clear; must-not-fire `sprk_name` and other tables; registry; Repair skips) and
   `SecureChildOwnershipAiToolTests.PolicyRuleColumns` (chat update at validation and on execute; child-records update core; must-not-fire).
   Create pipeline: both tables added to `RecordCreationServicePipelineSeamTests.WriterOnlyCreates` (caller Web API, caller mapped, system).
3. **Concurrent apply.** `ApplyAsync` moves the pointer FIRST (the conditional write on the policy row read), then stamps the proposal's
   `sprk_inforcefrom` and the replaced version's `sprk_inforceto`. A concurrency fault returns 409 `ConcurrentChange` with nothing written; the
   undo is gone. The stale check also refuses when the version in force is above 1 and has no `sprk_inforcefrom` (an apply that moved the
   pointer and stopped before its stamps): every later apply is 409 until the stamp is repaired (fail closed; known limit, no repair path).
   Tests: `A_concurrent_change_of_the_policy_is_409_and_writes_nothing` (the refused pointer move is the only write attempted),
   `Of_two_concurrent_applies_the_loser_writes_nothing_and_the_winners_stamps_survive` (replaces the undo test: the winner's apply runs inside
   the loser's conditional write), `A_later_version_in_force_without_its_in_force_stamp_refuses_every_apply`.
4. **Cycle override.** `outcomeType: CreateEvent` governs CreateTask AND RaiseRenewal (`DocketingRunSettingsLoader.IntentKindsOf`); an unknown
   outcome type governs nothing and the settings are unreadable, as before. A watch's lapse Action is a `CreateTaskIntent`
   (`WatchEvaluator.cs:144`, EventKind SystemAction, gate Auto), so it was already governed by CreateEvent; the cycle's renewal
   (`CycleScheduleEvaluator.cs:93`, `RaiseRenewalIntent`) was not. Test:
   `A_CreateEvent_override_governs_the_rules_Tasks_and_Actions_and_a_cycles_renewal`.
5. **Report route.** `/api/rules/reports/by-version` now carries `RequireDocketingAdministrator()` after `RequireAuthorization("SystemAdmin")`.
   Must-fire: `ProvenanceAuthTests.Report_AdministratorWithoutTheDocketingPrivilege_IsForbidden` (403 `not_docketing_admin`, privilege asked,
   nothing read) and `Report_APrivilegeFault_IsForbiddenAsASystemFailure`; the source test pins the order. Route ledger text updated.
6. **Owner refusal** is 409 `owner_unresolved` (the code returned 500; the census text said 403); the census text for both entries now says 409.
7. **Created-on test:** `A_proposal_made_before_another_proposal_was_applied_is_stale_by_its_creation_time` (propose v2 and v3, apply v2, v3 is 409).
- **K2:** a policy with versions above 1 and no pointer reads as Unavailable (`pointer-missing-with-later-versions`) and is never reseeded
  (`A_policy_with_later_versions_and_no_pointer_is_unavailable_and_is_never_reseeded`).
- **K5:** the preview row counts only when `createdby` is the BFF application user (`GetCurrentIdentityIdAsync`) and `createdonbehalfby` is
  empty; an unknown application identity refuses (three new preview-mismatch cases).
- **418b (a):** a bulk `ruleApplicability` entry with `enabled: false` whose scope reaches a Mandatory rule is 400 `MandatoryRule` at
  `/ruleApplicability/entries/{i}` (`DocketingSettingsValidator.DisableReaches`: jurisdiction = the rule's offices, ipType = its IP types,
  ruleType = its rule type). A practice group is a property of the matter, not the rule, so a practice-group disable reaches every rule and is
  refused whenever the release has a Mandatory rule (fail closed; design point for the engine-time task, which may narrow it). Enabling entries
  are not refused. A disable with no release applied is 409 `NoRelease`, like the other release checks. This decides the "Undecided" bullet
  above as **400**.
- **418b (b):** the interactive commit records the settings version in force (`DocketingRunSettingsLoader.CurrentVersionAsync`, optional
  constructor argument, resolved by DI), not "none"; a run that already began keeps the version it recorded. Settings that cannot be read stop
  the commit with 503 `run_unavailable` (reason `rules.settings.unavailable`) before the run is written. The interactive path still applies no
  gate overrides (the executor is resolved with the default gates): a known limit, a precondition of enabling commit (commit is off in
  production until 408's right source exists). Tests: `Commit_RecordsTheSettingsVersionInForce`, `Commit_WithUnreadableSettings_Is503_AndExecutesNothing`.
- **Not changed:** the escalation note, the role config and the Organization/Basic text (item 1 held).

### Pass 1 fix gates

All local; no DEV/Azure call; no push.
- **BFF build:** 0 warnings, 0 errors.
- **Affected suites** (Rules filter incl. auth, plus every writer-only, registry, repair, chat, child-route, create-pipeline, persister, push and
  depth-assertion class): **5443 passed, 0 failed**. First runs found 3 then 3 test-side failures, all fixed (validator practice-group values must match the
  schema's code pattern; the 409 test now counts the refused conditional write as the one write attempted; three registry inventories pinned
  elsewhere were extended with the two tables).
- **Full ArchTests:** **3420 passed, 0 failed** (final run, after the format pass and the mutation restore). The first full run (whole-table registration) failed 3: the CreatedOnlyByItsWriter count pin (6) and the
  two "native write hardening" role-file guards. That is what moved item 2 to columns (above); the count pin is back to 6. A second run
  failed only `SourceScanSnapshotTests` because test files were edited while it ran.
- **Seeding proofs** (one build, seven mutations, then every file restored from a copy and compared byte for byte; 144 failed / 1383 passed
  under mutation):
  - Registry entries for the two tables removed -> every `PolicyRuleColumnsWriterOnlyTests` refusal (36 key-form cases x Update Record node,
    output mapping and `RefuseAppOnlyWrite`), the lookup bind, the registry test, the 18 chat/child-route cases and the GenericCreateRefused pin fail.
    (The create-pipeline cases still pass: an unregistered table was already refused there.)
  - Stamp-first ordering restored -> `Of_two_concurrent_applies_the_loser_writes_nothing_and_the_winners_stamps_survive` and
    `A_concurrent_change_of_the_policy_is_409_and_writes_nothing` fail.
  - InForceFrom-null stale clause removed -> `A_later_version_in_force_without_its_in_force_stamp_refuses_every_apply` fails.
  - Preview createdby check removed -> the preview-mismatch theory fails.
  - Report-route marker removed -> both report must-fire cases and the ADR-008 source test fail.
  - Bulk-disable check off -> the four refusal cases fail. Interactive path back to "none" -> both 418b interactive tests fail.
    CreateEvent mapped to CreateTask only -> the cycle-renewal override test fails. K2 off -> the no-pointer test fails.
- **`dotnet format whitespace --verify-no-changes`** on every changed C# file: clean.
- **Publish size:** same method as above (Release, framework-dependent linux-x64, pwsh 7 `Compress-Archive -CompressionLevel Optimal`, PDBs
  included; branch from an export of the working tree with `config/` and `content/docketing/`). Master b5b356aade: 45,193,430 bytes; branch:
  45,395,979 bytes; **delta +202,549 bytes (+0.20 MB)** (+10,333 over the first round). 188 files both sides. No package added.
- **CVE:** `dotnet list package --vulnerable --include-transitive` for Sprk.Bff.Api: no vulnerable packages.

## uac-r2 ruling on pass 1, and K4 from the 413a-2b review (2026-12-11)

### K4: the docketing administrator must hold the privilege through a role of their own

- **Problem.** `RetrieveUserSetOfPrivilegesByNames` (the marker's question, asked as the caller) counts team roles. The restricted-content owner
  team holds `prvReadsprk_RuleSimulation` (413a-2b D6), so a member of that team, or of any team given the Docketing administrator role, passed.
- **Option 1 (a privilege only the Docketing administrator role grants) does not exist naturally.** The role plan (task 700) gives it Read on
  `sprk_rulesimulation` and nothing else docketing-specific; Create/Write/Delete on that table belong to the BFF application user only. No table
  was invented.
- **Option 2, built.** `Services/Rules/Admin/DocketingAdminRoleGrant.cs`: app-only (`IGenericEntityService`), with the caller's systemuser from
  `ICallerSystemUserResolver`. One query: `role` inner-joined to `systemuserroles` on the caller (the user's own assignments; `teamroles` and
  `teammembership` are never read) and, through `role.parentrootroleid`, to `roleprivileges` and `privilege` by name (only the root copy of a role
  carries privileges; a child-business-unit copy reaches them through `parentrootroleid`). A row means Held, none NotHeld; an unresolved caller or a
  throw means Faulted, 403 `system_failure`. `DocketingAdminMarker.AskAsync` asks it only after the probe answers Held; a missing service is
  Faulted. Registered scoped in `RulesModule.Admin.cs`. The depth of the role is not read or changed (still the owner's question).
- **Side effect.** Import by an administrator with no active systemuser was 403 `rules.release.caller_unresolved` (the route's own check); the
  marker now refuses first with 403 `rules.admin.system_failure`. Still 403 and nothing written. In production the probe already faults here
  (WhoAmI fails), so the stub-only difference is in `ReleaseImportAuthTests.NoSystemUser_Forbidden`.
- **Tests.** `DocketingAdminRoleGrantTests` (an in-memory role world, `DocketingRoleWorld`, that answers the query's joins over role,
  roleprivileges, privilege, systemuserroles, teamroles and teammembership): team-only through the restricted-content team NotHeld; the Docketing
  role given to a team NotHeld; a direct holder Held; a direct holder of the child-BU copy Held; a direct role without the privilege, and another
  user's grant, NotHeld; an unresolved caller Faulted with no query; the query never links a team table. `AdminAuthTests`: on every settings
  route, an administrator whose probe answer is Held but who inherits only through a team is 403 `not_docketing_admin` (must-fire); a fault of
  the direct check is 403 `system_failure`; the existing tests are the must-not-fire (the fixtures now hold the role directly).
- **Seeding.** Reverting `DocketingAdminMarker.cs` to the inheriting check: the 4 team-only and 4 fault cases fail. Dropping the
  `systemuserroles` join from the query: 4 grant unit tests and the 4 team-only auth cases fail.

### A.1: generic delete of a policy or a policy version: refused (held, then applied after uac-r2 approved the guard split, 2026-12-12)

- **Paths.** `WriterOnlyTablesDeleteGuardTests` (ArchTests) scans every BFF member that sends a delete through `IDataverseUserClient.DeleteAsync`,
  `IGenericEntityService.DeleteAsync` or `DataverseWebApiClient.DeleteAsync`: the only one whose table a caller, a model or a playbook chooses is
  the chat delete tool, `DataverseDeleteRecordHandler` (`ValidateChat` and `ExecuteChatAsync`, both asking `RefuseWriterOnlyTableDelete`). Every
  other delete names a fixed table in code; no `MapDelete` route takes a table. So one path, two seams.
- **Built, then held.** A delete-only flag (`RecordTableRule.GenericDeleteOnlyRefused`; `GenericDeleteRefused` =
  `CreatedOnlyByItsWriter || GenericDeleteOnlyRefused`; `RefuseWriterOnlyTableDelete` reads `GenericDeleteRefused`), set on both tables, a
  policy-specific chat wording, and must-fire tests (chat delete, both tables, approved and not, validate and execute, no Dataverse call; seeded:
  reading `CreatedOnlyByItsWriter` again fails the 8 chat cases, 2 plain-message cases and the registry pin). Gates green except one ArchTest:
  `WriterOnlyTablesDeleteGuardTests.TheDeleteRefusal_IsTheRegistryFlag_TheListTheOtherRefusalsRead` asserts, for every registry row, delete
  refusal == `CreatedOnlyByItsWriter` == update refusal, and `ReadsTheWriterOnlyFlag` checks the delete refusal reads that flag. Per the
  coordinator's instruction the change is NOT committed; it is kept as `notes/patches/task-418-a1-generic-delete-refusal.patch`
  (`git apply --check` clean on this head).
- **Proposed guard amendment (needs uac-r2):** delete refusal == `GenericDeleteRefused`; update refusal == `CreatedOnlyByItsWriter`; every
  update-refused table is delete-refused (delete covers update); the chat create refuses every delete-refused table (already true: both policy
  tables are `GenericCreateOnlyRefused`); `ReadsTheWriterOnlyFlag` for the delete method accepts `GenericDeleteRefused`. Same shape as the
  164a-1 amendment that split create from update and delete.

### A.2: the final writer-only column set

There is no Mandatory column on either table: Mandatory is a member's class inside `sprk_rulebody` (already covered).

| Table | Writer-only columns |
|---|---|
| `sprk_policy` | `sprk_currentversion` (the in-force pointer), `sprk_policycode`, `sprk_domain`, `sprk_enabled`, `sprk_ruleset`, `sprk_matter`, `statecode`, `statuscode` |
| `sprk_policyversion` | `sprk_rulebody`, `sprk_inforcefrom`, `sprk_inforceto`, `sprk_versionnumber`, `sprk_ruletype`, `sprk_policy` (policy → version lookup), `sprk_publishstate`, `sprk_procedureversion`, `sprk_basedonversion`, `sprk_proposalstatus`, `statecode`, `statuscode` |

Added in this round beyond the ruling's list, because each changes what loads as in force: `sprk_enabled`, `sprk_ruleset`, `sprk_matter`
(policy) and `sprk_publishstate`, `sprk_procedureversion`, `sprk_basedonversion`, `sprk_proposalstatus` (version; the billing loaders read them to
choose the rule). None of the typed writers (DocketingSettingsService, RuleSetService, ProcedureAssignmentService, OntologyAdminAuthoringService)
asks the column refusal, so they are unaffected.

- **Must-fire.** `PolicyRuleColumnsWriterOnlyTests`: deactivation (statecode and statuscode; statecode alone; with an ordinary column) on both
  tables through the Update Record node; the in-force pointer through the Update Record node (and the existing lookup-bind case); every column in
  every key form for the app-only, playbook and caller identities, the Update Record node and the output mapping.
  `SecureChildOwnershipAiToolTests.PolicyRuleColumns`: the chat update tool and the child-records update for statecode, statuscode, sprk_enabled
  and sprk_publishstate.
- **Seeding.** Removing `statecode` from both entries: the 2 deactivation cases, the statecode key-form cases and the chat/child-records
  statecode cases fail.

### A.3: known limit (not built)

The Billing administrator role (Create/Write at Basic) and the Ontology administrator role (Create/Write/Delete at Deep) can still change the
rule columns, or delete a row, with a native Dataverse write (model-driven form, Web API). The BFF's refusals cover only the BFF's generic paths.
Follow-up option: a field-security profile on the rule columns (the A.2 set), held only by the BFF application user. Not built now.

### B: K8, generic reads of `sprk_rulesimulation` (NOT done here: stopped, needs a decision)

Findings so far (file:line, branch t418):
- `RecordOwnershipResolver.cs:2618` `RestrictedContentTableSet` is an OWNERSHIP set (which owner team a row goes to), not a read refusal. No
  generic read path refuses those five tables by that set, so "mirror how RestrictedContentTableSet tables are refused" has nothing to mirror.
- The chat read tools run as the caller (OBO), so Dataverse's own Read privilege decides: `DataverseReadQueryHandler.cs:75`,
  `DataverseSearchDataHandler.cs:81`, `DataverseDescribeHandler.cs:84` (all `IDataverseUserClient`). Only Docketing administrators (and the
  memberless restricted-content team) hold Read on the table.
- `QueryDataverseNodeExecutor.cs:286`: a playbook's Query Dataverse node runs its configured FetchXML APP-ONLY (`IGenericEntityService`) with
  no table refusal at all. It reaches `sprk_rulesimulation` and every RestrictedContentTableSet table. Adding a refusal is a design decision
  (which tables; whether existing playbooks read policy tables this way), not a mirror of an existing one.
- External: `SecureChildLineage.cs:322-368` marks the policy, version, assignment, rule set and stored-file tables HardDeny for external callers;
  `sprk_rulesimulation` is not registered in `SecureChildLineage` at all (how an unregistered table is answered on
  `ExternalModuleDataEndpoints.cs:141` `/record/{entityLogicalName}/{id}` was not checked).
- Not yet checked: export, the AI index, `CommunicationEndpoints.cs:340` by-regarding, the Insights search/query routes.

### Gates (this round)

- BFF build: 0 warnings, 0 errors.
- Affected suites (Rules, RecordTableRules, WriterOnly, RecordCreation, Auth, chat delete and update tools, SecureChildOwnership,
  FieldMapping, RecordRepair, Docketing): 11,064 passed, 0 failed, 2 skipped (with A.1 in). After holding A.1: the focused filter 1,774
  passed, 0 failed.
- ArchTests: full run 3,419 passed, 1 failed (the A.1 guard above, so A.1 was held); after holding A.1, the WriterOnly, RecordTableRules,
  RouteAuthorization, FeatureRolePrivilege and SourceScan classes: 211 passed, 0 failed.
- `dotnet format whitespace --verify-no-changes` on every changed C# file: clean.
- Publish size (same method; measured with A.1 in, a few hundred bytes of difference): 45,402,243 bytes against master 45,193,430,
  **delta +208,813 bytes (+0.21 MB)**, 188 files both sides. No package added.
- CVE: no vulnerable packages.

### Why A.1 was held, not dropped (resolved: applied 2026-12-12)

The uac-r2 condition (A.1: no generic path deletes a policy or a policy version) was built and passed its own tests. It was held because the
coordinator's instruction was to stop and report if a guard fought it, and `WriterOnlyTablesDeleteGuardTests` does: it pins the delete refusal
to `CreatedOnlyByItsWriter`. The condition is still open. The change is ready as `notes/patches/task-418-a1-generic-delete-refusal.patch`,
together with the proposed guard amendment above. Today the chat delete tool, the one generic path, still deletes these tables as the caller,
within the caller's own Dataverse Delete privilege.

### A.1 applied with the guard split (uac-r2 approval, 2026-12-12)

- The held change is applied as it was (the patch file is removed; the change is in the commit). `RefuseWriterOnlyTableDelete` reads
  `RecordTableRule.GenericDeleteRefused` (`CreatedOnlyByItsWriter || GenericDeleteOnlyRefused`); the update refusal still reads
  `CreatedOnlyByItsWriter`.
- **Guard split** (`tests/Spaarke.ArchTests/WriterOnlyTablesDeleteGuardTests.cs`): for every registry row the delete refusal equals
  `GenericDeleteRefused` and the update refusal equals `CreatedOnlyByItsWriter`; `GenericDeleteRefused` reads `CreatedOnlyByItsWriter`, so
  refused on update implies refused on delete; the tables refused on delete only are the explicit `DeleteOnlyRefusedTables` list (sprk_policy,
  sprk_policyversion, each with its reason). `DeleteSplitProblems` is the checker. Its control fires on a table refused on update but not on
  delete, a listed table not in the registry, a listed table whose delete is not refused, and an unlisted delete-only table, and stays quiet on
  the current registry. The delete-flag read is checked on the IL (hand-written list found, flag read not).
- **Seeding.** Making `GenericDeleteRefused` ignore `CreatedOnlyByItsWriter`: the split test, its control and the one-list test fail (3).
  Removing the delete-only flag from `sprk_policyversion`: the split test and its control fail (2). Restored: 5 of 5 pass.
- **Gates.** Format verify on the changed C# files: clean. Focused set (DocketingAdminRoleGrant, Auth.Rules, PolicyRuleColumns, the chat delete
  tool, RecordTableRules, SecureChildOwnershipAiToolTests, WriterOnly): 1,786 passed, 0 failed. FULL ArchTests: 3,422 passed, 0 failed.

## uac-r2 pass 2 on 418 (FIX, three items) (2026-12-12)

- **F4-1:** `sprk_policyversion.sprk_authoredby` (`DocketingSettingsStore.AuthoredByColumn`) is writer-only. A playbook's Update Record node
  or output mapping, or the chat or child-records update, could otherwise rewrite who authored a DK-SETTINGS version, which the settings-versions
  route and the ontology history (`OntologyAdminRulesService`) show. The final version column set (A.2 table) gains `sprk_authoredby`. Tests:
  key-form rows in `PolicyRuleColumnsWriterOnlyTests` (all identities, Update Record node, output mapping) and a chat/child-records row.
  Seeding: removing it from the registry fails 13.
- **K-3:** `DocketingAdminRoleGrant` requires `roleprivileges.privilegedepthmask` = `OrganizationDepthMask` (8, Dataverse's Organization /
  Global) on the user's own role. A role held directly that grants the privilege lower (the restricted-content owner role, Read at Basic; a role
  at Deep) is not an administrator. Tests: unit (Basic and Deep direct holders NotHeld; the Organization holder and its child-BU copy Held; the
  query pins the depth condition and the mask value) and auth (an administrator holding the restricted-content role directly is 403
  `not_docketing_admin` on every settings route). Seeding: dropping the depth condition fails 2 unit, 4 auth and the query pin.
- **K-5:** an apply now stamps the replaced version's `InForceTo` FIRST and the new version's `InForceFrom` last, each only when not already
  set, so a new version with no `InForceFrom` stays the single marker of stamps owed. A stamp failure after the pointer moved is 503
  `rules.settings.stamps_pending` ("in force; apply again"), not a 500. An apply that finds the pointer on a version with no `InForceFrom`
  completes its stamps first (`CompleteStampsAsync`; the replaced version is the highest-numbered earlier version with `InForceFrom`,
  `DocketingSettingsStore.ReadPreviouslyInForceAsync`). A retry of that same apply then answers as applied; any other proposal answers 409
  `stale_proposal`, because when the earlier apply happened is unknown (fail closed; a new proposal applies normally). The Applied audit entry
  is now written when the pointer moves, before the stamps. Tests: the InForceFrom write fails (503, the pointer moved, the replaced version is
  stamped; the retry completes and answers applied, an existing stamp is not rewritten, a third apply is the ordinary 409); the replaced
  version's write fails (503; the retry completes both); a half-done apply found by a different proposal (stamps completed, that proposal 409,
  not applied). Seeding: the service and store at the previous commit fail all 3.

### Pass 2 notes only

- **K-1, ruling B's scope:** B covers the paths where the BFF reads app-only: met by the refusals built plus #4179 (the Query Dataverse node
  now runs as the caller). The chat read tools run as the caller (OBO), so a docketing administrator sees there what Dataverse gives them
  natively: the access the owner chose with Organization. Safety rests on condition (e): stored counts and names exclude secure items. No chat
  refusal is required.
- **K-2:** System Administrator and System Customizer pass the marker by design; task 701 checks this live. Since K-3 the direct grant must be
  at Organization depth: System Administrator holds every privilege at Organization. Whether the System Customizer role holds
  `prvReadsprk_RuleSimulation` at Organization (not Basic) is not established here, so 701 must confirm it; if it does not, System Customizer
  does not pass.
- **K-4:** see task 700.
