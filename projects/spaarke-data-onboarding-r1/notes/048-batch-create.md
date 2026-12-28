# Task 048: batch create and trigger-policy request routes

Status: implementation done, under review (2026-12-09). The review, publish-size and uac-r2 sections are filled in at close.

## What shipped

| Surface | Change |
|---|---|
| `POST /api/admin/onboarding/batches` | Creates one Draft batch. The owner is the resolver's answer (the approver team, by id). `sprk_createdbyperson` is the caller from their own token. The request is stored canonical. A repeat with equal fields returns 200; other fields or another owner return 409 `ONBOARDING_BATCH_EXISTS`. |
| `PUT /api/admin/onboarding/batches/{batchId:guid}/trigger-policy` | Draft or Staged: stores the request. Validated: stores the request and moves the batch to Staged (time, `sprk_stagedby` = caller) in ONE conditional update. Later states return 409 `ONBOARDING_BATCH_WRONG_STATE`. An equal request is a 200 no-op. A lost race is 409 `ONBOARDING_BATCH_CHANGED`. |
| `OnboardingCapability.OperateBatch` (= 2) | Membership of the configured approver team, by id only (K-a). `DecideForBatchAsync` also requires the batch to exist with `ownerid` = that team (one app-only read, only for a member). |
| `ImportBatchAuthorizationFilter` | A new overload takes the batch route value. A non-member, an unknown batch and a foreign batch get ONE 404 `ONBOARDING_BATCH_NOT_FOUND` with identical bodies; every other refusal is the usual 403. |
| `RecordOwnershipResolver` | A table rule: a `sprk_importbatch` row is owned by the approver team, bound by its id only. With no id configured it refuses with `ImportBatchApproverTeamUnresolved`; it never falls back to the caller's business-unit team. |
| `ImportBatchStore` | Adds the column consts, `BatchIdFor` (name-based v5 Guid over customer + name), `AcceptsTriggerPolicyRequest`, `SetTriggerPolicyRequestAsync` (the one writer of `sprk_triggerpolicyrequest`) and `IsRecordNotFoundFault`. |
| Census | `sprk_importbatch` is added to `ChildTables` (census-only), `Routed`, `PersonBearingWriters`, `RecordCreatorPerson.StampedChildTables`, the schema script's `$Tables` (check only; SpaarkeMaster) and `StampedOutsideCodifiedChildren`. |
| Route ledger | Two routes join the OnboardingAdminEndpoints admin-only group. The file count stays 163 because no file was added. |

Neither route writes `sprk_triggerpolicy` (the job's, at validate) or `sprk_triggerpolicyhash` (the approval's).

## Codes

| Code | Status | When |
|---|---|---|
| `ONBOARDING_INVALID_REQUEST` | 400 | A field is missing or invalid; the detail names the field, never the value. Also covers an unknown or duplicate property and a body that is not a JSON object. |
| `ONBOARDING_BATCH_KIND_INVALID` | 400 | The kind is not Pre-load, Main or Delta (Correction included). |
| `ONBOARDING_CAPABILITY_REQUIRED` | 403 | Any create refusal; on PUT, an unresolved caller or team, a fault or a timeout. |
| `ONBOARDING_BATCH_NOT_FOUND` | 404 | PUT: a non-member, an unknown or foreign batch, or a batch that vanished after the filter ran. |
| `ONBOARDING_BATCH_EXISTS` | 409 | A create repeated with other fields, or the row is under another owner. |
| `ONBOARDING_OWNER_UNRESOLVED` | 409 | The resolver refused; nothing is written. |
| `ONBOARDING_BATCH_WRONG_STATE` / `ONBOARDING_BATCH_CHANGED` | 409 | PUT after validation / a lost race. |
| `ONBOARDING_APPROVER_ROLE_MISSING` | 503 | Dataverse refused the team as owner (0x80040299): the team lacks the approver role. |

## Canonical request

- `{"preset":"delta"}`
- `{"preset":"initial-import","recordCutoff":"yyyy-MM-dd"}`
- `{"document":<ImportTriggerPolicy canonical JSON>,"preset":"custom"}`

Only the structure is checked here (D-ON-23 §1); column names are checked by the job at validate. Two spellings of one request are stored identically, so the equality no-op is exact.

## Deviations from the POML (directional steps)

1. **No `ImportBatchStore.CreateAsync(owner)`.** The create lives in the BFF service, which asks the resolver itself, so no method anywhere takes an owner id. The census scanner sees the create because the service spells the table name as a local const.
2. **The resolver gained a table rule.** This is escalation trigger 2. Without the rule, a new batch row has no ownership parent and falls back to the caller's business-unit team, which contradicts D-ON-24. The rule binds by id only (K-a). Sent to uac-r2 on 2026-12-09.

## uac-r2 answers (2026-12-09)

- (a) Resolver table rule: **agreed** as built. It asked for a must-fire test (no team configured: refused, nothing written). That is covered by `ImportBatchDecisionOwnerTests.ANewBatchRow_Unconfigured_Refuses` and `OnboardingBatchCreateServiceTests.Create_OwnerRefused_CreatesNothing`.
- (b) OperateBatch, the stricter rule: **agreed**. A batch reassigned elsewhere fails closed. Re-alignment is filed in the POMLs: 061 (drops `OperatorTeamName`, reuses 048's capability and filter overload), 062 (the 404 shape) and 042 (by id, batch owned by that team).
- (c) A policy change on a Validated batch re-stages it and the changer becomes the stager: **agreed**, then replaced by the F1 rulings below (Validated and later now refuse a PUT, and the author is recorded in `sprk_triggerpolicyrequestedby`).
- (d) **Fix the code, not the doc.** The create writes content the approval covers (the trigger policy request, the source system), so the creator shaped it. `OnboardingApprovalService` four-eyes now also bars the batch's own `sprk_createdbyperson`; an unknown creator fails closed (409 STAGER_UNKNOWN), as an unknown stager does. Tests: `FourEyesOn_TheCreator_IsRefused`, `FourEyesOff_TheCreatorMayApprove`, and `no-creator` in `FourEyesOn_AnUnknownPerson_IsStagerUnknown`.
- The data-model doc now states the batch owner (D-ON-24) and that the PUT on a Validated batch also moves it to Staged. Its old "never with a status move" wording contradicted the POML.

## Tests and publish size (2026-12-09)

- Full BFF suite on the pre-gate commit 0393f05620: 62,297 passed, 7 failed.
  - Three failed under load and pass alone (`ProvisionProjectIdempotency`, `DocumentEmailIdentity`, `ChatMessageStreaming`).
  - Two were ours: 036c's `decision_import_batch_lookup_failed` had no class in `RecordProcedureDecisionJob` (its K1 guard). Fixed in the same commit, as Retryable (a lookup fault).
  - Two are `DataverseEntitySchemaTests` (`ModifiedByPersonId`). Master fixed them in #2060 after our merge base; they clear with the next master merge.
- Publish size: two fresh worktrees, `dotnet publish -c Release`, zipped with Optimal compression.
  - Master c1f4d88b2e: 44,280,244 B, 186 files.
  - Branch 0393f05620: 44,431,963 B, 186 files.
  - Task 048 itself is about +19 KB over 040's 44,412,986 B; the rest is the branch's earlier tasks. No package was added.

## Reviews (2026-12-09)

Two Opus adversarial passes on 0393f05620: authorization, and correctness.

- **F1 (both passes): a policy PUT on a Draft or Staged batch records nobody, so its author can approve.** This needs a ruling and was sent to uac-r2 with options:
  - (A) a new person column for the last request writer;
  - (B) Staged re-stages in place (`sprk_stagedby` = caller), and Draft accepts a PUT only from the creator.
- Fixed in 3045c5cb5c (no ruling needed):
  - dates before 1753-01-01 are a 400 (they were a 500);
  - the request parser moved to `Spaarke.Dataverse/Onboarding/TriggerPolicyRequest` so task 034 shares it;
  - a repeat create is answered from a read, so no error is logged;
  - stale doc lines fixed;
  - task 034's POML gained the row-version and stay-Staged constraints.
- Known limits accepted:
  - A member who creates a batch whose customer and name match a foreign batch gets a 409, which reveals that name exists. This reaches members only.
  - The owner could change between the filter's `ownerid` read and the row-version write. No role grants Assign on `sprk_importbatch`.
  - A create that commits but times out reports `Created:false`. The data is correct.
  - Names that differ only in case are two batches.
  - The batch-row resolver rule ignores parent lookups; the batch has none.
- Sound, per the passes:
  - 404 parity: a non-member's batch is never read;
  - the strict body allow-list;
  - fail-closed timeouts;
  - the 0x80040299 mapping;
  - the canonical request;
  - the DateOnly round trip;
  - the census and ledger edits;
  - non-vacuous tests.

## uac-r2 ruling on F1 (2026-12-09): option (A), after (B) was withdrawn

uac-r2 first ruled (B): a PUT on a Staged batch writes the caller into `sprk_stagedby`. Its gate on 49b573dba2 found the hole. Task 042's stage start sets `sprk_stagedby` on EVERY start, validate included. So Dave creates, Alice stages, Bob PUTs, Carol starts validate (`sprk_stagedby` = Carol), and Bob approves. The tests had missed it because they reached Validated with a bare `TransitionAsync`, with no validate start. uac-r2 withdrew (B) and asked for the request author to be recorded durably: (A), a column, or (A'), an immutable run row.

**Chosen: (A).** (A') is ruled out by K3 below: run rows can be deleted by approver-team members who hold the add-in role.

- **Column.** `sprk_importbatch.sprk_triggerpolicyrequestedby` is a lookup to `systemuser`. It is field-secured with the same writer/reader profile pair as the other person lookups, audited, and RemoveLink. It is defined in `Setup-OnboardingBatchSchema.ps1`; the Pester suite and the fake cover five person lookups and ten audited lookups.
- **Writers.** The create writes the column (= caller) with the row. Every stored PUT writes it (= caller) in the same row-version-conditioned update as the request. Nothing else writes it. The PUT no longer writes `sprk_stagedby`, and task 042 is its only writer; 042's POML now says so and requires a test that a validate start leaves the column unchanged.
- **Four-eyes.** `OnboardingApprovalService` reads the column with the creator. With the switch on, it bars the creator, the request author, the current stager and every type-8 run's person. An unknown request author is 409 STAGER_UNKNOWN.
- **Decision Record.** `policyRequestedBy` is an additive fact, outside the key and the content hash, like `createdBy`. K2: with four-eyes on, the writer refuses an unknown creator or request author, and an approval by either.
- **Only the last writer is barred.** That is sound only because a PUT replaces the request whole (condition 1 still holds). `FourEyesOn_AFullyReplacedRequestWriter_IsNotBarred` states it.
- **Tests.** uac-r2's required must-fire runs through the real store and approval with a simulated validate start: a Staged → Staged move with Carol as the acting person, which overwrites `sprk_stagedby` the way 042 will. The test is `FourEyesOn_TheRequestAuthor_IsBarred_AfterAValidateStart`: Bob, Alice and Carol are refused, Dave approves, and the record states `policyRequestedBy`. Test (ii) is kept with the validate start. Mutation check: with the request-author bar removed, the required test, test (ii) and the direct test all fail.
- **Accepted by uac-r2 from 49b573dba2 and unchanged:** Draft creator-only; no PUT on Validated or later (stale job columns stay inert, nothing is cleared); the server-only person; the run query; `createdBy` outside the key and hash.

## K3 (CLOSED 2026-12-09; fixed by uac-r2, #4025)

- "Spaarke Office Add In User" is the only role XML with Write, Delete or Share on `sprk_processingjob`, all at Basic (User) depth.
- Stage-run rows are owned by the approver TEAM (`OnboardingStageRunCreator` uses the resolver's owner).
- Per Microsoft Learn ("How access to a record is determined"), User-level access covers records owned by a team the user is a member of.
- So an approver-team member who also holds the add-in role can delete their own stage run. They can also rewrite its unsecured `sprk_jobtype` or `sprk_importbatch` (only `sprk_createdbyperson` is field-secured) and drop out of the run-person bar. This weakens 036c's existing check as well.
- No client code writes or deletes `sprk_processingjob`: the add-in only reads job status.
- **Fix:** owned by uac-r2 (see the gate section below): drop Write, Delete and Share on `sprk_processingjob` from the add-in role, keeping Read.

## uac-r2 gate: ACCEPTED (3aa55ff0b8, 2026-12-09)

uac-r2 re-checked the fix diff and its callers and accepted it. No third adversarial pass was run: the approach change was re-checked by uac-r2's security gate, and a mutation check showed the must-fire tests bind (§8.5).

- **K3** is fix-now and **owned by uac-r2**. It also affects rules-engine's run rows. uac-r2 will remove Write, Delete and Share on `sprk_processingjob` from "Spaarke Office Add In User" (keeping Read), add a role-source guard, and ship a live removal script (dry run, then `-Apply`, then `-Verify`) to run on the owner's go. Do NOT change the role from this project; uac-r2 will say when it is live on DEV.
- **For the master PR (state it there):** a batch created before `sprk_triggerpolicyrequestedby` existed has no request author. With four-eyes on, approving it returns 409 `ONBOARDING_STAGER_UNKNOWN`. That is correct fail-closed behaviour. Backfilling creator → requestedby for a DEV batch already in flight needs its own owner OK and is never done silently.
- **Deploy edge:** no environment gets this BFF before the owner-approved schema run and the SpaarkeMaster export. uac-r2 applies that rule to any deploy candidate.

## Live steps (owner)

- **Done 2026-12-09 (owner: "Yes, run the check"):** `Set-ChildRecordCreatorPersonSchema.ps1 -Verify` on spaarkedev1 (read-only) printed VERIFY PASS with exit 0 and 0 FAIL lines. `sprk_importbatch.sprk_createdbyperson` is a lookup to systemuser with RemoveLink and no Assign or Share cascade, is field-secured, has both profiles granted, and is in SpaarkeMaster. There are 0 batch rows without a person. For information only: 125 older app-created `sprk_processingjob` rows have no person; they predate the stamp, are not this task's, and F3 admits only Full Access holders to them.
- Deploy the BFF only through uac-r2. The ACME hold still applies.
- **Done 2026-12-09 (owner: "Approve schema run"):** `Setup-OnboardingBatchSchema.ps1 -IncludeStoredFile -IncludeDecisionRecordLookup` on spaarkedev1. The dry run planned exactly the new column (created 3, changed 2). The live run exited 0 and published. `-VerifyOnly` exited 0 (58 items as planned). SpaarkeMaster 1.3.7.0 was exported from DEV; only the column's attribute, its systemuser relationship and its two FieldPermission rows were copied into source, matching the export. First the script had to tolerate rules-engine-r1's purpose values 100000005 and 100000006: they are allowed when present, never required, and must keep their labels. Any other unknown value still escalates; Pester has must-fire and must-not-fire tests.
- K3 role change: uac-r2 owns it. The source fix #4025 merged to master on 2026-12-09 (18cfb1ac3c): Office Add In User now has Read only on `sprk_processingjob`, kept that way by a guard. **Closed:** applied on DEV (uac-r2, 04:40Z, verify PASS) and on ACME (provisioning-r1, 03:28Z). Re-checked on DEV from this project, read-only: all 8 business-unit copies of the role hold only `prvReadsprk_ProcessingJob` (Basic). ACME was not re-checked from here.
