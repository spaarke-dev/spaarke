# Task 036 BLOCKED: two POML escalation triggers fire (2026-12-08)

Checked before writing any code, against `work/spaarke-data-onboarding-r1` as of `1c716b232d`. No code, test, schema or Bicep file was changed by task 036.

## Trigger 1 FIRES: the Decision Record cannot be filed under `sprk_importbatch`

POML trigger: "If the Decision Record shared create cannot file a record whose subject is `sprk_importbatch` (no subject lookup or regarding pair on `sprk_decisionrecord` ...), STOP and escalate; do not store the approval elsewhere."

Evidence:

- `src/server/api/Sprk.Bff.Api/Services/Signals/DecisionRecordWriter.cs:623-624`: the writer's subject map is `TodoRegardingBuilder.RegardingLookupsByHostTable["sprk_decisionrecord"]`, the shared regarding builder's map, "never a copy".
- `src/server/api/Sprk.Bff.Api/Services/Workspace/TodoRegardingBuilder.cs:103-114` (`SignalAndDecisionRecordRegardingLookupByEntity`, used for `sprk_decisionrecord` at :127): the subject tables are matter, communication, project, service request, work assignment, To Do, event, invoice, document and billing event. There is no `sprk_importbatch` entry and no `sprk_regardingimportbatch` column.
- `DecisionRecordWriter.cs:3061-3066` (`SubjectOf`, the shared create's subject check): a subject whose table is not in that map is refused with `DecisionRecordRefusalReason.SubjectUnsupported` before any I/O. The keyed writers do the same check (`:1160`, `:2348`, `:2399`).
- Task 011 adds no subject lookup on `sprk_decisionrecord`. `scripts/dataverse/Setup-OnboardingBatchSchema.ps1:442` and `:446` add only the batch's own lookups INTO the Decision Record (`sprk_importbatch.sprk_approval`, `sprk_importbatch.sprk_crosswalksignoff`). `docs/data-model/sprk_importbatch.md:59-60` lists the same two N:1 relationships.
- The owner rule for a no-core `sprk_importbatch` subject (`RecordOwnershipResolver`) is not reached: the refusal comes first. Its answer for a user-owned batch with no core record cannot be checked until a subject lookup exists.

So `WriteImportBatchDecisionAsync` as specified (reuse the shared create, owner resolution and refusal type; ADR-002 constraint) would always throw `decision_subject_unsupported`. Per the trigger, the approval is NOT stored elsewhere and no second create path was written.

Precedent for the fix: ebilling-r1 added `sprk_invoice` -> `sprk_regardinginvoice` and `sprk_billingevent` -> `sprk_regardinginvoiceline` to the same map, with the column on `sprk_decisionrecord`.

Options for the owner:

| Option | What | Who |
|---|---|---|
| A (recommended) | Add lookup `sprk_decisionrecord.sprk_regardingimportbatch` -> `sprk_importbatch` (schema: task 011's script, a new switched section like `-IncludeStoredFile`), add `["sprk_importbatch"] = "sprk_regardingimportbatch"` to `SignalAndDecisionRecordRegardingLookupByEntity`, and confirm with uac-r2 how `RecordOwnershipResolver` owns a no-core Decision Record whose subject is a user-owned batch. Then 036 runs unchanged. | ontology-r1 owns the shared map (D-133, task 141); uac-r2 owns the owner rule; schema change needs owner OK for the live apply |
| B | File the approval under another subject (for example a core record). Rejected: a batch has no core record; the trigger forbids storing the approval elsewhere. | - |

The map is shared with `sprk_signal` (same dictionary), so adding a key also makes `sprk_importbatch` a valid Signal subject. Task 063 (batch signals) may want that; ontology-r1 should say whether the Signal side needs the column too or whether the Decision Record needs its own map.

## Trigger 2 FIRES: the BFF identity cannot read the onboarding staging container

POML trigger: "If the BFF identity cannot read the onboarding staging container (task 018), STOP and escalate; do not accept report bytes in the request body."

The approve order (POML project constraint, step 3) needs the BFF to read the staged `report/summary.json` and compare its SHA-256 with `sprk_reporthash`. The POML's dependency on 018 lists "the BFF identity's read role on it".

Evidence:

- `infrastructure/bicep/modules/onboarding-staging-storage.bicep:13-16`: "ONE grantee, not two: the onboarding job identity only. The approval reads the report hash from the batch row, not from staging, so the BFF gets no grant here." The one role assignment (`:67-76`) is scoped to the container with `principalId: jobPrincipalId`.
- `infrastructure/bicep/customer.bicep:988-993`: the module is called with the onboarding job identity only (`uamiOnboardingJob`).
- Stamp blob roles are container-scoped by rule (`tests/Spaarke.ArchTests/CustomerStampKeylessTemplateTests.cs:270`, `StampBlobDataRoles_AreContainerScoped`), so no account-level BFF grant covers `onboarding-staging`. The BFF's file-store grants (`ebilling-file-store.bicep`, `containerNames` at `:50-55`) cover `procedures`, `invoice-files`, `billing-exports` and `onboarding-reports`, not `onboarding-staging`.
- The BFF has no onboarding staging configuration or reader (`grep` of `Sprk.Bff.Api` for `onboarding-staging` / an onboarding `StagingContainer`: no hit; only intake's `IntakePipelineOptions.StagingContainer`).

Task 018's design decision ("the approval reads the report hash from the batch row") contradicts 036's approve step 3 ("staged `report/summary.json` SHA-256 equals `sprk_reporthash`") and step 4 (attach those bytes as a `sprk_storedfile`, which needs the bytes).

Options for the owner:

| Option | What | Effect |
|---|---|---|
| A (recommended) | Task 018 follow-up: add a second container-scope grant on `onboarding-staging` for the BFF identity (stamp UAMI; `mi-bff-api-dev` on dev), built-in Storage Blob Data Reader, with its reason (approve reads and hashes the staged report and copies it to `onboarding-reports`). New `customer.bicep` wiring of the BFF principal into the module; recompile `customer.json`. The live what-if stays pending owner OK as in 018. | 036 runs as specified. ADR-028 least privilege: read only, one container |
| B | The job writes the report straight into `onboarding-reports` (it would need a grant there, and the BFF stays the only `sprk_storedfile` writer). | Changes the writer split from 011 (the BFF is the only `sprk_storedfile` writer) and ebilling-r1's container ownership; needs ebilling-r1 and uac-r2 review |
| C | Drop approve step 3 and trust `sprk_reporthash` on the row. | Loses the check that the staged bytes are the ones validated and leaves nothing to attach as the stored file (FR-03 "attaches the validation report"). Not recommended |

## Trigger 3 does not fire (open question kept)

No owner statement limits approvers to the SystemAdmin app role (`grep` of `spec.md`, `design.md`, `notes/decisions.md`, `notes/coordination-log.md` for "approver" / "SystemAdmin": FR-03 and D-ON-08 name "the approver" only). The POML's design (a Dataverse team named by `OnboardingAdminOptions.BatchApproverTeamName`) stands. Still to confirm with the owner when unblocking: the team's name per environment, and who sits in it (customer-side approvers, Spaarke operators, or both).

## To unblock

1. Owner chooses an option for trigger 1 (recommended A) and the main session relays it to ontology-r1 (shared map) and uac-r2 (owner rule for a no-core batch subject).
2. Owner chooses an option for trigger 2 (recommended A); task 018's follow-up adds the BFF read grant.
3. Re-run task 036 unchanged once both land on the branch (the schema need not be live on DEV: the tests use no live Dataverse).

## Rulings received (uac-r2, 2026-12-08); still waiting on ontology-r1 for trigger 1

**Owner of the approval Decision Record:** the configured batch approver team.
- Rule: a no-core owner rule INSIDE `RecordOwnershipResolver`, keyed on the subject table `sprk_importbatch`, modelled on the To Do assignee `NoCoreOwnerRule`.
- Both paths give the same answer: the create path (`ResolveOwnerAsync` via `DecisionRecordWriter`) and the existing-row path (`ForExistingRowAsync` / `SecureChildReconciler`).
- Fail closed: if the team is missing, matches 0 or 2+ teams, or is not an owner team, refuse with a new stable `RecordOwnerRefusal` code. No fallback.
- Secure-if-any still applies.
- No new census OwnerSeam entry (the record is routed through `DecisionRecordWriter`).
- Required resolver tests, must-fire and must-not-fire:
  - the team resolves;
  - the team is missing;
  - two teams have the name;
  - a secure parent is present;
  - the existing-row answer equals the create answer.
- Send uac-r2 the resolver diff together with ontology-r1's map/column diff; uac-r2 reviews before merge.
- **Content:** the Decision Record steps/summary and the report never name secure records or carry their values. At most one aggregate count of secure items, and only if the owner allows it (Q-O6).
- **StoredFile** in `onboarding-reports`: routed through the resolver with the Decision Record/batch as parent, so it gets the same team. Its audience is no wider than the Decision Record's.

**BFF read grant on `onboarding-staging`:** acceptable under ADR-028 (precedent: `intake-staging-storage.bicep`).
- (a) Built-in Storage Blob Data Reader, container scope only, keyless; pinned in `CustomerStampKeylessTemplateTests`.
- (b) The blob path is built server-side from the batch id (`…/{batchId}/report/summary.json`). Never take a path from the request; one reader method; no container listing.
- (c) Cap the size before reading, and compare the SHA-256 with `sprk_reporthash` BEFORE the copy. On a mismatch, refuse and copy nothing.
- (d) The grant lets the BFF read the raw staged rows; the code must not. Record this in the design's ADR section.
- (e) Deploying the role assignment is an owner go (`customer.bicep`).

**Approvers:** a Dataverse team named by config.
- Resolve to exactly one OWNER team; refuse on 0 or 2+. Prefer configuring the team id, or name + business unit.
- Check membership server-side on every approval with an app-only `teammembership` read, never from a token claim. No cache, or only a brief one; fail closed on a read fault.
- No Entra-group team: its membership syncs lazily.
- Deployment guide: who can change the team's membership now holds an approval privilege.

**Owner calls:**
- Q-O6: the aggregate secure count in the report and Decision Record. Is it allowed?
- Q-O7: four-eyes. Should the operator who staged a batch be barred from approving it? uac-r2 recommends yes.

## Trigger 1 resolved by design (ontology-r1, 2026-12-08). Option B: a Decision-Record-only map

The proposal as first written was refused. `SignalAndDecisionRecordRegardingLookupByEntity` is also `sprk_signal`'s map, and five Signal readers `$select` every value of it:
- `DecisionCommitService.cs:361, :2253`
- `DecisionRecordWriter.cs:2647`
- `SignalCoreRecordAccess.cs:764`
- `StoredSignalSetCheck.cs:43`

A key without a column on `sprk_signal` would therefore break the commit route, Signal access and invoice submission. Task 063's "batch signals" are Service Bus job envelopes, not `sprk_signal` rows with a batch subject, so **Option B** applies.

Steps (all on our branch; ontology-r1 reviews the map, uac-r2 reviews lineage and owner):
1. **Schema:** a lookup on `sprk_decisionrecord` ONLY, `sprk_regardingimportbatch` -> `sprk_importbatch`. It goes in a new switched section of task 011's script. Nothing on `sprk_signal`.
2. **Map:** `TodoRegardingBuilder.RegardingLookupsByHostTable["sprk_decisionrecord"]` points to a new DR-only map: the shared entries plus `["sprk_importbatch"] = "sprk_regardingimportbatch"`. The shared map is untouched; update its "both carry" doc comment.
3. **AppendTo guard:** make `OntologyWriterAppendToGuardTests` read the DR map's keys too. Add `prvAppendTosprk_importbatch` (Global) to the repo role `Spaarke Ontology Service.xml`. The live role edit is an owner go.
4. **Lineage:** register the column in `SecureChildLineage` `Children["sprk_decisionrecord"].Lookups`, following the `sprk_regardinginvoiceline` precedent at :242-248 and :348-353. Lineage and role config go in one PR.
5. **Owner:** the uac-r2 no-core rule (see above).
6. **Write order:** the Decision Record is written LAST, after the approval state change has persisted, and is idempotent on retry (the D-17 / D-139 gate-DR pattern).
7. **Tests:**
   - an importbatch-subject DR is filed under the new lookup;
   - a subject outside the map is still refused (`decision_subject_unsupported`);
   - a Signal create with an importbatch subject is refused by the builder;
   - the Signal readers' `$select` lists do NOT contain the new column.
8. **Deploy order:** the schema goes to the target environment FIRST, then the BFF carrying the map entry.

Trigger 2 resolves when the 018 follow-up (the BFF Reader grant) is on the branch. Then 036 re-runs with this design. Until the owner answers Q-O6 and Q-O7: no secure count, and four-eyes behind a config switch defaulting ON, to be confirmed.

- ontology-r1 addition (2026-12-08): the diff confirms the five Signal `\` readers still read the unchanged shared map, because `RegardingLookupsByHostTable["sprk_signal"]` keeps pointing at the shared map. Add a test asserting it.

## Re-run 2026-12-08 (task036 re-run agent): stopped before code, for size and for one unanswered design point

Nothing was changed except this section. Context was read: the POML, the rulings above, `RecordOwnershipResolver.cs` (5,958 lines; the To Do no-core rule is at `ForExistingRowAsync` :866-958 and the create-path assignee rule is in `DecisionRecordWriter.ResolveOwnerAsync` :2961-2992), `DecisionRecordWriter.cs` (3,806 lines; the template for the new keyed entry is `WriteRecordProcedureDecisionAsync` :2038-2122 with `RecordProcedureDecisionKey`, `FindKeyedRecordsAsync`, `AlreadyRecordedOrRefuse` and `DerivedRecordIdEntriesByDefault`), and task 011's landed pieces (`StoredFilePurpose.ImportReport = 100000004`, `StoredFileParentKind.ImportBatch` and the `onboarding-reports` container are already on the branch; `ProcessingJobType` 8 is not).

### Why stopped

1. **Size.** With the rulings, 036 is about 170 to 190 tool steps (shared state model and store; DR-only map, AppendTo guard, role XML and lineage; the resolver's no-core rule on both paths with five must-fire/must-not-fire tests; the keyed DR entry; staged-report reader with size cap and hash; filter, service, endpoints, DI and four-eyes switch; contract and auth tests; schema section and Pester; docs; two review gates). The implementer limit is about 100. Proposed split below.
2. **Q-O7 has no data source (design point).** No column records who staged a batch. `sprk_importbatch` has no operator column (data-model doc :22-45); the job writes Staged under the app identity, so `modifiedby` and `createdby` name the app. The only candidate is `sprk_processingjob.sprk_initiatedby` on the batch's Stage run (`ProcessingJobRecord.cs:41`), but nothing yet says the operator's script or the job sets it. Needs a ruling: (a) where "staged by" comes from (recommended: the Stage run's `sprk_initiatedby`, written by the job from the starting operator's identity, which makes task 017/031 change too), and (b) with four-eyes ON, whether an unknown stager refuses approval (fail closed, recommended) or admits it.

### Two smaller points to settle in the brief (recommended defaults)

- **DR last vs `sprk_approval`.** The ruling puts the Decision Record after the Approved transition, so `sprk_approval` cannot be set in that transition. Recommended: transition to Approved (status, `sprk_statuschangedon`, approved hash and version) under the row-version condition; then the idempotent DR; then a separate conditional update that sets only `sprk_approval` when it is empty. A retry on an Approved batch with equal approved fields re-runs the DR (finds it) and the link.
- **"Approved gives 409" vs "a repeat creates nothing".** Recommended: an Approved batch whose approved hash and version equal the request is the idempotent repeat (200, completes missing DR or link, writes no second record or file); any other Approved request gives 409 `ONBOARDING_BATCH_WRONG_STATE`. The contract test for 409 uses differing inputs.
- **ebilling constraint (1), the report download route**, has no acceptance criterion in 036. Recommended: out of 036, filed as its own task (it needs ebilling-r1 and uac-r2 review).

### Proposed split (each one agent, ≤ ~100 steps)

| Part | Scope | Model | Depends | Reviewers |
|---|---|---|---|---|
| 036a platform **DONE 2026-12-08, pending one uac-r2 ruling** (evidence: `notes/task-036a-platform.md`; the import batch is a non-secure core like the service request; stored-file Q2 closed by uac-r2 ruling (B), the Decision Record Entity.xml declaration by ontology-r1 ruling (a); UAC 099b F4 passes) | DR-only map in `TodoRegardingBuilder` (+ doc comment, the four map tests, the `sprk_signal` still-shared-map test); `OntologyWriterAppendToGuardTests` reads DR map keys; `prvAppendTosprk_importbatch` in `Spaarke Ontology Service.xml`; `SecureChildLineage` registration (+ test); resolver no-core rule keyed on `sprk_importbatch`, both paths, new `RecordOwnerRefusal` code, the five resolver tests; the approver-team resolution helper the filter will reuse (id, or name + business unit; exactly one Owner team); schema section `-IncludeDecisionRecordLookup` in `Setup-OnboardingBatchSchema.ps1` with Pester 3.4.0 tests | opus / high | none | uac-r2 (resolver, lineage, role), ontology-r1 (map, column) |
| 036b state model **DONE 2026-12-08** (evidence: `notes/task-036b-state-model.md`; census entry for the stage-run create awaits uac-r2) | `Spaarke.Dataverse/Onboarding/` (status, state machine, store with row-version conditional update, stage runs keyed batch + stage + attempt), `ProcessingJobType` 8, `tests/unit/domain/Dataverse/ImportBatchStateMachineTests.cs` | sonnet / high | none (parallel with 036a) | none beyond gates |
| 036c approve | `WriteImportBatchDecisionAsync` + key + catalog code; staged-report reader (`StagingPaths` rule, size cap, hash before copy); `OnboardingAdminOptions` (team, staging, four-eyes switch default ON); filter; `OnboardingApprovalService` (order above, DR last); endpoints, DI, mapping; contract and auth tests incl. four-eyes must-fire/must-not-fire; deployment-guide section (schema first, then BFF); notes, Placement Justification, §11; delete this file | opus / high | 036a, 036b, Q-O7 ruling | uac-r2 (filter, four-eyes), ebilling-r1 (stored file) |

## D-ON-23 scope changes (2026-12-08, owner confirmed)

Detail: the three D-ON-23 constraints and criteria in the 036 POML, and `notes/d-on-23-task-changes.md`.

**Q-O7 answered** (D-ON-18, D-ON-23): the stager is `sprk_stagedby` on the batch, written by the BFF stage-start route (task 042) from the calling person before the job starts. The job never writes a person. Four-eyes is the per-environment switch `OnboardingAdminOptions.RequireFourEyes` (default true), not a batch column. With the switch ON, an unknown stager refuses, and the check covers every stage run's person, not only `sprk_stagedby` (uac-r2 2026-12-08). The "Stage run `sprk_initiatedby` written by the job" recommendation above is superseded.

**036a:** unchanged.

**036b round 2** (one agent, sonnet / high; reviewer uac-r2):
- `ImportBatchStatus.Baselining = 100000010`. Transitions `Verified -> Baselining -> Released`; `Verified -> Released` is removed. Baselining may also go to Failed or Rolled back; a repeat with equal inputs is a NoOp. Baselining -> Released only after the baseline pass completed (task 045) and when the confirmed N and M equal the stored counts. Matrix test 11 x 11.
- `ApprovedFieldsMatch` includes the trigger-policy hash; `Approved -> Staged` clears `sprk_triggerpolicyhash`.
- Stage-run create (uac-r2 2026-12-08, final): only the BFF creates runs, in a BFF store (`OnboardingStageRunCreator`) that copies `IntakeRunStore.cs:254`. It resolves the owner itself through `RecordOwnershipResolver` over the run's own `sprk_importbatch` lookup. The caller NEVER passes an owner id. The shared store loses its public create (round 1's `StartAsync` with an owner parameter is removed), and an ArchTest keeps the job from referencing any run create. The BFF create stamps `sprk_createdbyperson` and `sprk_initiatedby` (census `PersonBearingWriters`).
- Runs are created Queued. The job keeps `FindQueuedAsync`, `AdoptAsync` and `CompleteAsync` and writes no person (census `PersonLessWriters`; the census counts both). `AdoptAsync` is one conditional update, Queued -> Running, matching the run id (correlation id) AND the batch id. Two executions can never adopt one run. No match, a different batch, or a lost race fails closed and creates nothing. One negative test per case.

**036c** (unchanged parts stand; added):
- The approve request carries `triggerPolicyHash`. It must equal the stored `sprk_triggerpolicy` hash and the staged report's hash. Approved sets `sprk_triggerpolicyhash`. The Decision Record records the policy hash, the stager and the four-eyes state.
- Four-eyes switch (uac-r2 2026-12-08: NOT "last stager only"): with it ON, the approver is checked against `sprk_createdbyperson` on EVERY stage run of the batch, whatever the re-stage history.
  - Any run with no person -> 409 `ONBOARDING_STAGER_UNKNOWN`.
  - The approver equal to the person on any run -> 403 `ONBOARDING_FOUR_EYES_REQUIRED`.
  - Switch OFF -> both people recorded, and the Decision Record says the switch was off.
- New dependencies: task 040 (policy hash) and the task 011 amendment (columns).
- Batch create and the policy request are task 048; stage start is task 042. Neither is part of 036c.

### 036c must (from the 036a/036b adversarial review, 2026-12-08)

- (a) **Skip the D-134 assignee override for a batch subject.** `DecisionRecordWriter` (~:2989) re-resolves a no-core record's owner to the assignee's team when `AssigneeSystemUserId` is set. When the subject is `sprk_importbatch`, skip that override, so the approval Decision Record always takes the resolver's approver-team answer. Add a test: a batch approval request that carries an assignee is still owned by the approver team.
- (b) **The approver team's role gets no Write on `sprk_processingjob`.** Its members read their batch's stage runs. Only the BFF creates a run, and only the job adopts or completes one, so the team never writes one. The role XML must not grant `prvWritesprk_ProcessingJob` (or Create, Delete or Assign) to the approver team's role.
- (c) **Four-eyes per uac-r2.** Switch `OnboardingAdminOptions.RequireFourEyes`, default ON. With it ON, check the approver against `sprk_createdbyperson` on EVERY stage run of the batch, and against `sprk_stagedby`:
  - a run with no person gives 409 `ONBOARDING_STAGER_UNKNOWN`;
  - a match on any run gives 403 `ONBOARDING_FOUR_EYES_REQUIRED`;
  - nothing is written in either case.
  With it OFF, record both people, and the Decision Record says four-eyes was off. Must-fire and must-not-fire tests as in the POML criterion.
- (d) **DI wiring only after the 011 amendment columns exist.** Register `AddImportBatchState()` and `OnboardingStageRunCreator` in the BFF only once these columns are in the 011 script and applied on DEV: `sprk_triggerpolicy`, `sprk_triggerpolicyhash`, `sprk_triggerpolicyrequest`, `sprk_baselinepasscompletedon`, `sprk_baselinedcount`, `sprk_willraisecount`, `sprk_stagedby` and `sprk_createdbyperson` on the run. The store reads them on every transition, so a deployed BFF without them fails every batch read.
- Store contract 036c must follow (036b review): the approval columns (`sprk_approvedmappingversion`, `sprk_approvedreporthash`, `sprk_approval`, `sprk_triggerpolicyhash`) are accepted ONLY on Validated -> Approved and its repeat. The "set `sprk_approval` in a later separate update" plan in the re-run notes above no longer works: an Approved -> Approved repeat whose `sprk_approval` differs from the stored one (empty) is refused as a wrong state. Write the approval link in the Approved transition itself. One way: the keyed Decision Record's id is derived (the D-17 / D-139 pattern), so it is known before the record is written. `ApprovedFieldsMatch` also requires `sprk_approval` to be set, so a batch approved without a link can never resume Failed -> Loading.
- (e) **Same answer for an unknown batch and a privilege fault** (uac-r2 gate on 9efde5cd1c, finding 10). The approve and stage routes give one response for "no such batch" and "caller may not read it", so the route does not reveal whether a batch exists.
- (f) **Confirm who owns the batch row itself** (same gate). The `RecordOwnershipResolver` comment says the onboarding identity, not the approver team. Settle it, make the comment and the code agree, and test it.
- (g) **Person columns come only from the resolved caller** (gate finding 3, fixed in the store before 036c). The approve route passes the person resolved from the authenticated user to the store's typed parameter. It never passes a person column in `fields`; the store refuses one there.
  - As built in the gate fix, the store's `actingPersonId` is OPTIONAL on Staged, Released and RolledBack, and a NoOp repeat writes no person. Every route that makes those moves MUST pass it. Four-eyes fails closed when `sprk_stagedby` is empty (409 `ONBOARDING_STAGER_UNKNOWN`), so a missing person blocks approval rather than letting it through. 036c adds a test per route that the person is written.
  - (Superseded by uac-r2's second pass, finding C: `actingPersonId` is now REQUIRED on Staged, Released and RolledBack.)
- (h) **Four-eyes input** (uac-r2 second pass). Staged→Validated and Validated→Validated change the mapping version and the hashes but record no person. So 036c's four-eyes check compares the approver against every person who staged OR validated: `sprk_createdbyperson` on every stage run of the batch, not only `sprk_stagedby`. An unknown person fails closed (409 `ONBOARDING_STAGER_UNKNOWN`). It also checks that the approval Decision Record's outcome is an approval and that its author is not one of those people.
- (i) **Bulk writer gate.** `BulkRecordWriter.EnsureImportBatchExistsAsync` (~:508) must require `sprk_batchstatus == Loading`, not only that the batch exists, so nothing lands on an unapproved batch. Must-fire test.
- (j) **Report readable by approvers.** Confirm that the approver team's role grants Read on `sprk_storedfile` at the depth the report needs, so the team can open its batch's report. Add it to the role if it is missing (role change: owner OK).
- (l) **The approval must be an approval** (uac-r2 re-check of cace161fe5, 2026-12-08). This must land BEFORE any production caller of `TransitionAsync`, i.e. before the approve endpoint ships. `ApprovalIsForThisBatchAsync` (ImportBatchStore ~:642) proves only that the Decision Record regards this batch. A later REJECTION record on the same batch, passed as `sprk_approval` with matching hashes, would approve it. The store must also require that the record's decision type and outcome are approve, or the approve endpoint passes only the record its own commit created. Must-fire test with a rejection record. Known limits uac-r2 accepted: the check→write gap (the Decision Record is writer-only); the Update Record node's typed lookups count a batch stamp as a parent change, which fails safe; Staged→Staged rewrites the stager.
- (k) **Release:** see task 045. Its `sprk_baselinepasscompletedon` writer goes through the store as a conditional move.
  - The store has no create method, so nothing writes `sprk_importbatch.sprk_createdbyperson` yet. Task 048's batch-create route sets it from the resolved caller on create, never from the request body.
