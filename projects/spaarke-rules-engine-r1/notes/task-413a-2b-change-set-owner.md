# Task 413a-2b: change-set ownership by the customer's restricted-content owner team (D6)

> spaarke-rules-engine-r1 task 413, sub-slice 413a-2b (FULL rigor; uac-r2 hot path, two review passes). Binding spec: `notes/task-413-design-escalation.md`, "D6: owner of a change set" and the "uac-r2, 413a-2 ... Condition for master" line. Branch `work/spaarke-rules-engine-r1-t413a2b`, on top of c3826afd69. Out of scope: the read route (D6 condition 4).

## 1. What was built

| Piece | Where | What |
|---|---|---|
| The question | `Services/Dataverse/RecordOwnershipResolver.cs`, `RecordOwnershipContext.ForRulesChangeSet(table)` and `RulesChangeSet { get; private init; }` | Modelled on `ForOfficialRulesRelease`: one factory, a private-init flag, allowed only for `RecordOwnershipResolver.RulesChangeSetTables` = `sprk_rulesimulation`, `sprk_storedfile` (any other table throws `ArgumentException`). Names no parent and no caller. |
| The answer | same file, `RulesChangeSetOwnerAsync`, reached from `ResolveOwnerOnlyAsync` right after the Official branch, behind the flag | (1) Refuses a widened question before any read: another table, a target, a parent, a Secure-only parent, a caller (oid or systemuserid), another unfiled rule, `UnfiledFrom`, `KeepCreatorUnlessTargetIsTeamOwned`, an unsecuring root, planned owners. Only `RequestedBy` may be added; it decides nothing. (2) The application user: `IGenericEntityService.GetCurrentIdentityIdAsync` (WhoAmI on the app-only connection; a fault propagates). (3) Its business unit: the enabled `systemuser` row by id, TOP 2; not exactly one row with a unit refuses. (4) The existing `RestrictedContentOwnerTeamForAsync` (reused, not copied): the walk to the customer's top unit, the Secure Record check, then `RestrictedContentOwnerTeam.IdentifyAsync` (named, Owner type, non-default, exactly one, no member). Every refusal is `RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved`; the reason names the status. No fallback of any kind. |
| Report file | `Services/Finance/Files/StoredFileService.cs` | New `internal CreateRulesChangeSetReportFileAsync(spec, content, requestedBy, ct)`, the same shape as `CreateOfficialRulesReleaseFileAsync`: refuses (InvalidRequest, before any read or write) anything but purpose Rules simulation report under a rule-simulation parent, not Firm-visible, no source. Its question is built only in `RulesChangeSetQuestionOf` and put to the resolver only in `AskRulesChangeSetOwnerAsync`. `StageCreateFlipAsync`'s `bool officialRulesRelease` became a private enum `OwnerQuestionKind { Row, OfficialRulesRelease, RulesChangeSet }` (the three existing call sites map one to one). `requestedBy` is recorded as the creator person only. |
| Store | `Services/Rules/Recalculation/ChangeSetStore.cs` (ownership lines only) | `CreateRowAsync` asks `OwnerQuestionOf(requestedBy)` = `ForRulesChangeSet("sprk_rulesimulation") with { RequestedBy }` instead of `ForRow(Table, [], callerSystemUserId: requestedBy)`; `SaveAsync` calls `CreateRulesChangeSetReportFileAsync` instead of `CreateForAppAsync`. The remarks paragraph on the owner is rewritten. Nothing else in the file moved (413a-3 merges there). |
| Role | `config/restricted-content-owner-role.json` | A `sprk_rulesimulation` entry (`prvReadsprk_RuleSimulation`, Basic like the rest): Dataverse refuses an owner team whose roles lack Read on the table. `RestrictedContentOwnerRoleGuardTests`' declared table set is now `RestrictedContentTables ∪ RulesChangeSetTables`. `sprk_rulesimulation` is NOT made a hard-deny table (that would widen `OrdinaryExitAsync` and the reconciler to it). |
| Role census | `tests/Spaarke.ArchTests/RuleSimulationReadDepthGuardTests.cs` (new) | No role XML under `src/dataverse/solutions/**/Roles` and no declared `config/*role*.json` entry holds Read on `sprk_rulesimulation` above Basic. |
| Caller guard | `tests/Spaarke.ArchTests/RulesChangeSetOwnerCallerGuardTests.cs` (new) | IL allow-list (modelled on `OfficialRulesReleaseOwnerCallerGuardTests`): `ForRulesChangeSet` ← `ChangeSetStore.OwnerQuestionOf`, `StoredFileService.RulesChangeSetQuestionOf`; `CreateRulesChangeSetReportFileAsync` ← `ChangeSetStore.SaveAsync`; `OwnerQuestionOf` ← `ChangeSetStore.CreateRowAsync`; the internal hops; the resolver answer ← `ResolveOwnerOnlyAsync`. Stale-entry check plus must-fire (direct, lambda, report create) and must-not-fire (ForRow, nameof) controls. |
| Docs | `docs/data-model/sprk_rulesimulation.md` Security and task rows | The owner is the restricted-content team (D6); no role Read above Basic (replaces the old Docketing administrator Organization-depth Read for task 700). |
| Test harness | `TestInfrastructure/OwnershipDirectory.cs` | `ApplicationUserId` and a `GetCurrentIdentityIdAsync` setup (unset: throws, as an unknown identity does). |

No DI registration, no endpoint, no package: no publish-size or CVE delta.

## 2. Component justification (CLAUDE.md §11)

- `ForRulesChangeSet` / `RulesChangeSetOwnerAsync`: (1) Existing — `ForOfficialRulesRelease` (root product team) and the ordinary hard-deny exit (`OrdinaryExitAsync`, which starts from the requester's or a parent's unit). (2) Extension — neither answers from the application user's own unit; a parameter on either would let other callers ask for it. (3) Cost of doing nothing — the row and the report keep the requester's customer team (conflicts with D6, blocks master).
- `CreateRulesChangeSetReportFileAsync`: see its remarks; the same swap as the Official file.
- `RulesChangeSetTables`: the factory's allow-list, the role guard's input.

## 3. Decisions taken inside the brief (for uac-r2)

1. **Refusal code:** `RestrictedContentOwnerTeamUnresolved` for every refusal, including the widened question and the unreadable application user (the Official route also uses one code for both). `ApExportService` treats this code as "no retry changes it"; it never asks this question.
2. **Application user lookup:** `isdisabled = false` and TOP 2, as `ResolveFromUserAsync` reads an acting user. The external-collaborator redirect in that method does not apply (the application user is never flagged external), so it is not reused.
3. **The walk's pass cache** (`LookupCache`) is honoured as for every restricted-content answer; the store passes none.
4. **Role entry, not hard-deny:** listed above. Consequence: `scripts/Set-CustomerOwnerTeams.ps1` AND the control plane (which embeds `config/restricted-content-owner-role.json`, `Sprk.Provisioning.ControlPlane.Core.csproj:350`; `CustomerOwnerTeamsProcedure.ReadDeclaredAsync` refuses `PrivilegeNameMismatch`) read the table's Read privilege from metadata and refuse on a stamp without `sprk_rulesimulation`. *(Corrected after uac-r2 pass 1 F4; the first text said the table was not applied anywhere.)* Facts: the table is LIVE on spaarkedev1 and metadata names `prvReadsprk_RuleSimulation`, an ordinal match for the config entry (read-only checks, this project and uac-r2, 2026-12-11); SpaarkeMaster **1.3.9.0** carries it, 1.3.8.0 (the latest released when 413a-2b was built) does not. **Precondition:** 1.3.9.0 is published AND imported on every stamp H7c targets before a control plane with this config deploys, with no manifest rollback below 1.3.9.0; on DEV, `Set-CustomerOwnerTeams.ps1 -Apply` then `-Verify` runs before the 413a-4 BFF (a live step: the owner's go in the session that runs it).

## 4. Known limits

- K1: the read route (D6 condition 4) is not built; nothing reads a change set as a caller yet.
- K2: no pass re-asks this question for an existing row: `sprk_rulesimulation` is writer-only and excluded from the repair pass, and `sprk_storedfile` is not a `RecordTableRules` table nor in the secure-child lineage. Same position as the Official release files. A future pass that re-owns these rows must ask `ForRulesChangeSet` (the caller guard will then need its entry, by uac-r2 review).

## 5. Tests and gates

New tests: `tests/unit/domain/Dataverse/RulesChangeSetOwnerTests.cs` (real resolver over `OwnershipDirectory`: answer for both tables; requester recorded and never decides; job-started; the store's question; must-not-fire on the old `ForRow` question; one must-fire per refusal — root unit, Secure Record unit, Secure Record ambiguous, team missing, team ambiguous, team with a member, unit unreadable, application user unknown/disabled/duplicated, WhoAmI fault propagates, widened question x8; factory refuses other tables), `ChangeSetStoreTests` (both questions are the change-set one with no caller; person-started row AND report both get the customer team, never the requester's customer or default team; job-started the same; no customer unit writes nothing), `StoredFileServiceTests` (the report question; any other file refused before any read or write; the generic create keeps its own question), ArchTests `RulesChangeSetOwnerCallerGuardTests` and `RuleSimulationReadDepthGuardTests` (each with must-fire / must-not-fire controls). Updated: `RestrictedContentOwnerRoleGuardTests` (table set), `ChildRowOwnershipBuilderGuardTests` (exemption for `ForRulesChangeSet`, the same as `ForOfficialRulesRelease`: it names no parent), census texts.

Seeding proofs (each reverted, files restored from scratch copies):
- A: resolver refusals of the team or walk replaced by the default team, the shape check off, and `ChangeSetStore`'s two ownership lines put back to `ForRow(..., callerSystemUserId)` / `CreateForAppAsync`: 12 tests failed (8 resolver fail-closed incl. the widened question, 4 store tests incl. person-started and job-started).
- B: the application-user refusal replaced by an arbitrary team: its test failed. An extra `ForRulesChangeSet` caller in `ReleaseImporter`: the caller guard failed. `prvReadsprk_RuleSimulation` at Global in `Spaarke Basic User.xml`: the role census failed.

Gates: BFF build 0 warnings / 0 errors; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules|FullyQualifiedName~RecordCreation|FullyQualifiedName~Ownership"` 7054/7054; full ArchTests 3425/3425; `dotnet format whitespace --verify-no-changes` clean on every changed C# file. One run of the filtered unit suite before the final code had a single failure that did not reproduce in two later runs (its name was lost to the output filter); recorded here, not chased.

## 6. uac-r2 pass 1 fixes (2026-12-11)

Binding list: `notes/task-413-design-escalation.md`, "uac-r2 pass 1 on 413a-2b" and "Facts for the 413a-2b F4 text fix". The Docketing administrator role and its depth are NOT changed (owner question pending).

| Finding | Before | After |
|---|---|---|
| F4 text | `config/restricted-content-owner-role.json:55` `evidence` said "not applied to any environment yet (task 700)"; `docs/data-model/sprk_rulesimulation.md:5,54,127` and §3 item 4 above said the same. | The table is LIVE on spaarkedev1 with `prvReadsprk_RuleSimulation` (ordinal match); SpaarkeMaster 1.3.9.0 carries it, 1.3.8.0 does not. Precondition stated in all three places: 1.3.9.0 published AND imported on every H7c stamp before a control plane with this config deploys; no manifest rollback below it; on DEV `Set-CustomerOwnerTeams.ps1 -Apply` then `-Verify` before the 413a-4 BFF. |
| F3 depth guard | `RuleSimulationReadDepthGuardTests.JsonFindings` read only an object's direct string values, so `writerRole { depth, privileges: [ "prvReadsprk_RuleSimulation" ] }` (the shape of `config/contact-organization-membership-role.json`) was never a mention. | String elements of an object's arrays (any array nesting) are that object's values, judged at its own depth, else the file's. New must-fire/must-not-fire control `JsonGuard_JudgesPrivilegeArraysAtTheirObjectsDepth` (Global array, inherited Deep, nested array; Basic array and other verbs / look-alikes not reported). |
| F3 resolver tests | `UnfiledFrom`, `UnsecuringRoot`, `PlannedOwningTeams` (resolver widening clauses) had no test. | One must-fire test each in `RulesChangeSetOwnerTests` (`AQuestionWithUnfiledFrom_Refuses`, `AQuestionWithAnUnsecuringRoot_Refuses`, `AQuestionWithPlannedOwningTeams_Refuses`): the clause is the only difference from the store's question; refused, nothing read. |
| F3 file tests | `StoredFileServiceTests` covered 5 of the 10 refusal clauses of `CreateRulesChangeSetReportFileAsync`. | Theory `CreateRulesChangeSetReportFile_RefusesEachRemainingClause`: `Invalid()` (empty file id), `SourceCommunicationId`, `SourceAttachmentIdentity`, `SourceVersion`, `SourceSha256`, `SubmissionId`; each other case asserts the spec passes `Invalid()` so only its own clause can refuse. (Purpose and parent clauses are also caught by `Invalid()`'s purpose/parent pairing; the earlier test covers them.) |
| F3 doc | `ChangeSetStore.cs:77` said the report goes through `CreateForAppAsync`. | `CreateRulesChangeSetReportFileAsync`. |
| K1 (built) | `RecordOwnershipResolver.RulesChangeSetOwnerAsync` took the WhoAmI row's unit whatever the row was: a resolver over a USER's connection would answer from that person's unit. | The `systemuser` read also selects `applicationid` and `accessmode` (shared column names from `RecordContainerResolver`); a row with neither an application id nor access mode Non-interactive (4) refuses `RestrictedContentOwnerTeamUnresolved` ("not an application user") before any walk or team read (`IsApplicationUserRow`). |

**413a-4 must give `ChangeSetStore` the singleton (app-only) `IRecordOwnershipResolver`**, never one built over a user's connection; K1 now refuses the latter at run time, but the wiring must not depend on that refusal.

Test harness: `OwnershipDirectory.WithPrincipalKind(systemUserId, applicationId, accessMode)`; a systemuser returns `applicationid` / `accessmode` only when asked (a person: no application id, access mode 0). `RulesChangeSetOwnerTests.World()` seeds the application user with an application id and access mode 4.

New tests: `AHumanWhoAmIRow_Refuses` (access mode 0 and 1, the person homed under the customer unit so the walk would otherwise succeed), `AnApplicationUser_IsKnownByEitherColumn` (application id alone; access mode 4 alone: owned), the three widening tests, the six-case file theory, the guard control.

Seeding proofs (each reverted; files restored from scratch copies, `cmp` clean):
- K1 check disabled (`if (false && ...)`), the three widening clauses removed from the resolver, and `Invalid()` plus the five source clauses removed from `CreateRulesChangeSetReportFileAsync`: **11 failed** (2 K1, 3 widening, 6 file clauses), 202 passed.
- Guard back to the direct-values reader: the new array control failed (1).
- `prvReadsprk_RuleSimulation` added to `contact-organization-membership-role.json`'s `writerRole.privileges` (Global): `NoDeclaredRoleFileGrantsWideReadOnRuleSimulations` failed, naming the file at 'Global'.

Gates (pass-1 fix):
- BFF build: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Rules|FullyQualifiedName~RecordCreation|FullyQualifiedName~Ownership|FullyQualifiedName~StoredFile"`: 7381/7381.
- Full ArchTests: 3426/3426.
- `Sprk.Provisioning.ControlPlane.Tests` (embeds the config, `Sprk.Provisioning.ControlPlane.Core.csproj:350`): 5175 passed, 1 skipped, 0 failed.
- Pester `tests/scripts/Set-CustomerOwnerTeams.Tests.ps1` (Pester 5.7.1, the CI pin): 86/86. `tests/scripts/Set-ProductConfigurationReadDepth.Tests.ps1` (Pester 3.4.0, as its header says; under 5.x it fails on legacy `Should` syntax, unrelated to this change): 13/13.
- `dotnet format whitespace --folder --include <6 changed .cs> --verify-no-changes`: clean.

## uac-r2 pass 2 (dcd239cafb): FIX, two one-line items, fixed in the main session (2026-12-11)

- **F4:** `IsApplicationUserRow` accepts only a set, non-empty `applicationid`. Access mode 4 alone admits SYSTEM, INTEGRATION and any licensed person an admin switched to Non-interactive, and those can call with a delegated token (`SystemUserPerson.cs`). The WhoAmI read no longer asks for `accessmode`.
  - Test: `AHumanWhoAmIRow_Refuses` gains the case of access mode 4 with no application id (must fire). The must-not-fire theory is now `AnApplicationUser_IsKnownByItsApplicationId`: an application id with access mode 0 or 4.
  - Seeding: with access mode 4 accepted again, exactly that case fails (1 of 29). Restored, 29/29 pass.
- **F4 text:** `docs/data-model/INDEX.md` now says the table is live on spaarkedev1 and ships in SpaarkeMaster 1.3.9.0.
- **Gates:** BFF build OK; `RulesChangeSetOwner|RecordOwnership|ChangeSet` 3404/3404; format clean.
- **Known limits recorded from pass 2:**
  - **K3:** the depth guard takes depth only from the object itself or the file's top level, never from the nearest parent. It doesn't read numeric depths or privilege names used as keys. No current file has those shapes. False positives on removals/excluded lists are the safe direction.
  - **K4:** the 418 marker must not pass for a privilege inherited through the restricted-content team. That fix is in 418.
  - **K5:** the caller guard doesn't pin the `OwnerQuestionKind.RulesChangeSet` enum value, the same as the Official path.