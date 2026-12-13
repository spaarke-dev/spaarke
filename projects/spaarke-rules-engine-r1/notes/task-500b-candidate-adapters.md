# Task 500b: candidate Dataverse adapters

> spaarke-rules-engine-r1 task 500b (FR-28, FR-29; binding spec `notes/task-500-candidate-contract-gate.md` sections 3, 4, 6 and "Main-session decisions (2026-12-11)"). Worktree `spaarke-wt-rre-t500b`, branch `work/spaarke-rules-engine-r1-t500b`. No live change of any kind: the schema script was not run.

## Slice 500b-1 (2026-12-11): partial, stopped at the create kind

Items 1 and 2 of the slice are done, with the writer-only half of item 3. The candidate create kind (rest of item 3) and the store adapter (item 4) are **not built**: each needs a decision this brief does not answer (section 2). The Null-Object store and recorder stay registered, so every submit and confirm still fails closed.

### 1. What was built

| Item | Change |
|---|---|
| Payload column (item 1) | `scripts/rules/Deploy-RulesEventSchema.ps1`: one entry in the closed column list, `sprk_candidatepayload` (`Memo`, `Max = 100000`, schema `sprk_CandidatePayload`, intake group), in the script's own idempotent check-then-create style; header updated. Not field-secured (the script secures nothing). Pester: `tests/scripts/Deploy-RulesEventSchema.Tests.ps1` expects the column in every mode and its width; the re-run count is 23 (21 columns, the key, the option). `docs/data-model/sprk_event-related-tables.md` lists it as planned. |
| Catalog (item 2) | `content/docketing/catalog/GENERIC.json`: `SYS.DOCKET_CANDIDATE`, label "Docket candidate", category `review`, outcomes Completed and NotApplicable, exactly as task 404 added `SYS.HELD_FIELD_CHANGE` (commit a7c9c71d51). No release bundle, golden case or hash file changes: the released bundles are frozen snapshots and the CI bundle step rebuilds deterministically. |
| Writer-only (item 3, part) | Verified: the five task 300 intake columns (`sprk_intakechannel`, `sprk_confidenceband`, `sprk_candidateid`, `sprk_sourcedocument`, `sprk_confirmationstate`) are already in `EngineEventColumns.WriterOnly`, which `RecordTableRules` registers as `sprk_event`'s `WriterOnlyColumns`. Added `EngineEventColumns.CandidatePayload` to that list, so the new column is writer-only on every generic writer the day it exists on DEV. `RecordTableRules.cs` is not edited (it reads the list). |
| Tests | `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Intake/Gate/CandidateStorageContractTests.cs`: each intake column (named explicitly, not read from the list under test) refused by `RefuseWriterOnlyColumns` (also upper-case with spaces) and by `InheritedAccessPermission.RefuseAppOnlyWrite` for the app-only, caller and playbook identities (must-fire); `sprk_description`, two neighbouring names and the payload name on `sprk_todo` not refused (must-not-fire); the script's payload column is `Memo` and exactly `CandidatePayload.MaxLength` wide; the catalog declares `DocketCandidate.TypeCode` once as a `review` Task type. |

### 2. Stopped: two undecided design points

**B1. "Filed under the right; ownership resolved over the right" cannot be done on this branch.** The engine's create goes through the one server create (`RecordCreationService`, the only place `EngineRoute` may be set: ArchTest `OnlyTheEngineCreatorSetsTheEngineRoute`). That create decides the owner from the row's lookups, keeping only lookups to an ownership parent (`RecordOwnershipContext.ForRow` → `PrimaryOrdered` → `RecordOwnershipResolver.IsOwnershipParent`). On this branch (and master at 106063c624):
- `sprk_event` has no lookup to `sprk_ipright` in `SecureChildLineage` (its regarding lookups are agreement, analysis, budget, communication, event, invoice, matter, project, report card, work assignment);
- `sprk_ipright` is not in `RecordOwnershipResolver.OwnershipParentEntities`.

Both arrive with the IP branch (`work/spaarke-ip-module-r1`: `SecureChildLineage.IpLookups = [sprk_regardingipfamily, sprk_regardingipright]`), which reaches master after IP 037b at the earliest (`notes/ip-contract-alignment.md` section 17). Built now, a candidate row (client facts in the payload) bound to `sprk_regardingipright` would have its right lookup dropped when the owner is decided, so it would not be owned or walled as its right: a fail-open. Options:
- **(a) Wait for the IP merge, then build the create kind and the store (recommended).** Same stance as 408b part B ("`EngineEventCreator` sets `sprk_regardingipright` ... once the column is on master").
- (b) Bring the IP lineage into the rules branch early: cross-project, uac-r2's lineage, conflicts with the IP branch.
- (c) Build the create kind now behind a fail-closed precondition (refuse unless the lineage knows `sprk_event.sprk_regardingipright → sprk_ipright` and `sprk_ipright` is an ownership parent), so it starts working when the IP lineage merges. Only the refusal can be proven now; the "owned over the right" proof waits. Needs uac-r2 to accept the shape.

**B2. The store's replace has no route.** `ICandidateStore.ReplaceAsync` (every disposition, every dedupe merge) is a version-conditional UPDATE of writer-only columns (payload, confirmation state, band; on a correction also the claim key). The only engine update route, `EngineEventWriter.UpdateAsync`, writes only the date fields of `EngineEventUpdate` and requires rule stamps; `sprk_intentkey` is an identity stamp "never changed afterwards, not even by the engine" (`EngineEventColumns.IdentityStamps`); and a direct `IGenericEntityService` update of those columns from a new file trips `EventStateWriteOwnerGuardTests` ("sprk_event engine stamps": owner `EngineEventWriter.cs` only). The brief names only a create kind. Decisions needed (uac-r2 for the route, main session for the key):
1. A candidate update kind on `EngineEventWriter` (conditional on the row version, only rows of type `SYS.DOCKET_CANDIDATE` with origin Engine, only the payload, state and band columns), or another reviewed shape.
2. A correction that changes the key: rewrite `sprk_intentkey` (atomic through the alternate key, but against the identity-stamp rule), or keep the first key as the claim for life. Either way `FindByKeyAsync` must find a candidate by its original key, which needs a filterable column; the payload memo is not one and no other new column is allowed (POML constraint "one payload column").
3. `DocketCandidate.OwnerId` says the reviewer is "the row's owner once the store writes it": a reassign would re-own a walled row (another uac-r2 point; reassign is refused today, so it can wait).

### 3. Results

| Gate | Result |
|---|---|
| Rules content check (`scripts/ci/rules-content-check.ps1`, all steps) | ajv, validate, analyze, purposes, golden (46 rules evaluated), tests (Spaarke.Rules.Tests 2580, Spaarke.Rules.Cli.Tests 176, 0 failed), bundle (two builds byte-identical): all PASS |
| Schema script Pester (5.7.1) | 31 passed, 0 failed |
| Seeding proof, schema | the task 300 script against the new tests: 26 passed, 5 failed; restored |
| BFF build | 0 warnings, 0 errors |
| `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` | 2556 passed, 0 failed (9 new in `CandidateStorageContractTests`) |
| Seeding proof, C# | payload dropped from `WriterOnly` and the task 404 catalog restored: 2 of 9 failed (the payload must-fire row, the catalog test); restored |
| ArchTests (full) | 3416 passed, 0 failed (no ADR-010 ceiling change: nothing registered) |
| `dotnet format whitespace --folder --verify-no-changes` on changed `*.cs` | clean |
| CVE scan | not needed: no package, `.csproj` or props change |

Not run: code-review, adr-check and the adversarial pass (task-execute Step 9.5). They belong with the create kind and store, the security-sensitive half, when it is built.

Placement and justification: no new component. One schema column (decided by the main session), one catalog entry, one constant added to an existing list; nothing registered, no package, no endpoint.

## Main session decision (2026-12-11)

- **(a) adopted.** The candidate create kind and the store adapter wait for the IP branch's lineage on master: `sprk_regardingipright` on sprk_event in `SecureChildLineage`, with `sprk_ipright` as an ownership parent. This is the same wait as 408b part B. The Null-Object store and recorder stay registered, so submit and confirm still fail closed.
- **For the 500b re-run, to decide with uac-r2 then:**
  - the update kind for `ReplaceAsync`;
  - the key-changing correction. The main session leans to keeping the first `sprk_intentkey` for life and recording the corrected key in the payload. That needs `FindByKeyAsync` to search both, and is to be designed then.
  - re-owning on reassign, which is refused today.
- **Next DEV step:** `sprk_candidatepayload` is applied on DEV through the task 700 path, then copied into the SpaarkeMaster source.
