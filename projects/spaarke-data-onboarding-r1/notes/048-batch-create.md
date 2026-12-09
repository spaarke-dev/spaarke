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
- (c) A policy change on a Validated batch re-stages it and the changer becomes the stager: **agreed**.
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

## uac-r2 ruling on F1 (2026-12-09): option (B), with conditions

Option (A), a separate request-writer column, is not needed. uac-r2 checked that no end-user role holds Write on `sprk_importbatch` and that `sprk_stagedby` is field-secured, so only the BFF writes the person columns. How each condition is met:

1. **Full replacement.** A PUT replaces `sprk_triggerpolicyrequest` whole, with no merge or patch. If this ever changes, (B) no longer holds and (A) is required. The test `FourEyesOn_AFullyReplacedRequestWriter_IsNotBarred` states this.
2. **Every stager is barred.** Four-eyes already bars the creator, the current `sprk_stagedby` and the `sprk_createdbyperson` of every type-8 stage run, which covers the validation runs. `OnboardingStageRunCreator` stamps that person on every run. uac-r2's two scenarios run through the real store:
   - `FourEyesOn_TheStagerAndTheRequestWriter_AreBarred`: Alice stages and Bob changes the request; Alice and Bob are both barred and Carol may approve.
   - `FourEyesOn_AFullyReplacedRequestWriter_IsNotBarred`: Alice stages, then Bob and Carol change the request; Alice and Carol are barred and Bob is not.
3. **Server-only person.** On a Staged batch the PUT writes `sprk_stagedby` = the caller from the filter's WhoAmI decision, in the same row-version-conditioned update as the request. A concurrency loss is 409 `ONBOARDING_BATCH_CHANGED`.
4. **No PUT after validation.** Validated and every later state return 409 WRONG_STATE; the operator re-stages first. This **replaces answer (c)**, the earlier Validated → Staged rule. The POML constraint and criterion are amended to match.
   - On "clears any validation result": the BFF does not null the job's columns (`sprk_reporthash`, `sprk_tablecounts`, `sprk_runmetrics`, `sprk_triggerpolicy`), because that would break the writer split and the "never writes the policy or its hash" criterion.
   - A Staged batch cannot be approved. Reaching Validated needs a validation run, which overwrites those columns.
   - Task 034 is bound to condition its Staged → Validated write on the row version it read with the request, so a run that read an older request loses.
5. **Draft.** Only the creator may PUT. Anyone else, or an unknown creator, gets 409 `ONBOARDING_POLICY_CHANGE_CREATOR_ONLY` and nothing is written.

**Decision Record:** the batch creator is an additive `createdBy` fact. It is outside the record key and outside the content hash, so a record written before the fact existed still matches its retry. The creator column is create-only, so leaving it out of the hash loses nothing. As defence in depth, the writer also refuses a four-eyes-on approval by the creator.

## Live steps (owner)

- Run `Set-ChildRecordCreatorPersonSchema.ps1 -VerifyOnly` on DEV: `sprk_importbatch` is now in its table list (check only; 011 created the column under the same profile pair).
- Deploy the BFF only through uac-r2. The ACME hold still applies.
