# Task 015 notes: the NDA harness (FR-09), built as 015a

> 2026-12-01. Rigor FULL. Built to the owner decisions of 2026-12-01 (items 1 to 5 below), which narrow the POML. The AI rewrite of a refused edit, the second engine pass and the refused-edit comment are task **015b**.

## What runs where

| Step (stage) | Kind | What it does | Stored on the run |
|---|---|---|---|
| `target` (Analyse) | internal | Locates the submitted draft from its `sprk_document` row (`IntakeContentTextReader.LocateSourceAsync`, the same row read and pointer check as the text read), requires `.docx`, decides the output drive (below). Nothing is staged: the target lives only on the step result. | `nda-target` + `doc=…;from=…;drive=…` (the draft id, which rule chose the drive, the drive), on the run row only the BFF writes |
| `segment` (Analyse) | external | Dispatches the engine's `segment` operation on the draft (task 014 dispatcher; the draft is opened fresh from its own pointer). | the 014 completion records `engine-segment` + the output prefix |
| `edit-plan` (Analyse) | internal, AI | Reads `clauses.json` from the segment output, calls `IAgreementAi.BuildEditPlanAsync` ONCE, writes `{run}/in/nda/edit-plan-{sha256}.json` (the plan, the standard name and version, the pre-check refusals by index, code and topic, the unplaceable findings by topic and section), content-addressed: the path carries the SHA-256 of the bytes. A plan blob the run never recorded is never reused: the facade is called again. | `nda-edit-plan` + the blob path (so the hash), on the run row |
| `redline` (Build) | external | Dispatches the engine's `redline` operation with the plan (skip-and-report mode is the engine job's own; task 001/009). | the 014 completion records `engine-redline-passed` only when the check passed; a failed check is held by the completion handler (`intake.engine_check_failed`) |
| `outputs` (Build) | internal | Re-reads the recorded target and checks it still names the request's content item, re-locates the draft (gone or moved holds), re-reads the plan and checks its hash, re-reads `check-report.json` (root `ok` and every check `ok`), validates `refused-report.json` against the plan (the engine's own `read_refusals` rules: engine and version, totals, each index once and in range, closed code set), requires the three .docx files, decides the drive again (it must equal the recorded one), pre-checks both owners, and checks that no row already sits at any of the run's deterministic ids unless it is this run's own (provenance, below). Any miss holds the run. | `nda-outputs-verified` |
| Persist | hook | Files the three outputs and the analysis (below). | `IntakePersistedOutputs`: document ids by role, `OutputDocumentId` = the redline, analysis and clause-table ids, `SourceStandard`, `RefusedEditCount`, the first 25 refused edits (source, index, code, topic), approval required, return roles |

Then the orchestrator's own Approve stage: the request goes to Awaiting approval (FR-11, task 017).

### Persist

- Persist re-reads the target, the plan (hash checked) and the drive decision; any difference throws (Persist cannot hold), so the run is retried and then held on its final delivery.
- **Documents**: for each role (redline = the engine's `redline-internal.docx`, external = `redline-external.docx`, clean = `clean.docx`), a deterministic id from the run and the role. If no row has that id: the bytes go to SPE with `ISpeFileOperations.UploadSmallAsync` (SpeFileStore, ADR-007), `ConflictBehavior.Replace`, at the flat path `{run:N}_{role}.docx` (no requester text in the path or the logs); then `IDocumentDataverseService.CreateDocumentAsync` with the id, the drive, the owner team and creator person, the SPE pointer, the request lookup (`sprk_relatedservicerequest`), `sprk_sourcestandard`, and **Access Permission Restricted with its own-narrowing record** (`AccessInheritance.OwnNarrowing(Restricted)`, non-provisional, in the same create: `RestrictUntilReturn`); then the file metadata update (the display name, from the draft's name, goes only to `sprk_filename`). A row already at the id is used only when its provenance holds (below); one that already has `sprk_hasfile` is left alone. This is the `UploadFinalizationWorker` shape (upload, create with the pointer, update), not `OfficeDocumentPersistence`.
- **Outputs restricted until return.** Restricted narrows the external plane only: the requester's `/servicerequests/{id}/documents` listing hides the outputs (`ExternalDocumentNarrowing`: `OwnRestricted`), while the approvers read them through the owner team (the request's legal team, from `ForChild`). Releasing the return roles at Return (lowering their own narrowing) is the door tasks' job (021 / 043); until then nothing is shown to the requester.
- **Analysis**: `sprk_analysis` through the canonical `IAnalysisDataverseService.CreateAnalysisAsync(AnalysisCreateRequest)` (extended, below), with a deterministic id, regarding the request (the ADR-024 set on `sprk_regardingservicerequest`: lookup, record id, name, record type), of the submitted draft (`sprk_documentid`), named "NDA review - {stamp}", stamped. Owner: `IRecordOwnershipResolver` with `ForChild` over the row (secure-if-any); a refusal throws `RecordOwnerUnresolvedException` before the create.
- **Clause table**: `sprk_analysisoutput` through `CreateAnalysisOutputAsync` with `AnalysisOutputEntity.FixedId`, a deterministic id under the analysis, owned with the analysis's team. Its value is JSON, schema `spaarke.intake.nda.clause-table/1`: the standard (name, version, stamp), edits planned and applied, one row per plan edit (index, topic, `applied` or `manual` with the engine's code), the pre-check refusals (index, code, topic), the unplaceable findings (topic, section index), the three document ids. Codes, ids and counts only (ADR-015).
- The run's existing `sprk_outputdocument` column gets the redline id (task 013's Persist write).

### Output container (owner decision item 3, hardened after review)

The outputs go to the drive the submitted draft's own row records, and only when both container decisions agree with it (fail-closed for r1; task 022 will pre-check at submit):

| Decision | Answer | Harness |
|---|---|---|
| The draft: `ResolveForRecordAsync("sprk_document", draft)` | Fallback or Unresolved (a non-secure draft) | continue |
| | Secure, FailClosed, any other outcome, any 4xx | hold `intake.nda.output_container_refused` before anything is filed |
| The request: `ResolveForRecordAsync("sprk_servicerequest", request)` | Resolved / ResolvedFallback to the draft's drive | continue (`from=request`) |
| | Unresolved, or `container_ancestor_unverifiable` | continue on the draft's drive (`from=source-document`); the request decision cannot be checked against it, so the draft's own decision and drive are the gate |
| | another drive, FailClosed, any other 4xx | hold `intake.nda.output_container_refused` |
| Either | 5xx | thrown: retried, then the final delivery holds (task 013) |

The decision is made at `target`, made again at `outputs` and at Persist, and any change holds (or, at Persist, throws). No third guess: every output stays in the container the draft already lives in, so nobody who could not read the draft can read an output.

## Owner decisions applied (2026-12-01)

1. **Refused edits.** Skip-and-report only. The engine's "Changes to make by hand" rows are the manual rows; the run carries the count and the list (index, code, topic id; no text). No AI rewrite, no second pass, no comment (015b).
   - **AC6 is re-scoped** to: skip mode is used; a single refused edit never fails the run; the other edits are applied; no clause text is logged. Proved by `Nda02_ARefusedEditIsListedOnTheRunAndAsAManualRow_TheOthersAreApplied_AndTheRunDoesNotFail` and `NoClausePlanOrFileNameTextReachesTheLogsTheRunOrTheClauseTable`.
2. **Source standard column.** `sprk_sourcestandard` (text, 200) on `sprk_document` and `sprk_analysis`, written as "<name> v<version>". Script `scripts/Add-IntakeSourceStandardColumns.ps1` (task 010 structure: `-WhatIf`, `-Verify`, idempotent, entity-scoped publish, read-back, `-EnvironmentUrl` required). **Not run.** Until it runs, the NDA create fails on the unknown column (retried, then held; nothing is half-filed). The stamp is also on the run (`IntakePersistedOutputs.SourceStandard`), in `edit-plan.json` and in the clause table.
   - **Data-model docs:** tasks 010/011 had per-table docs to extend; `sprk_document` and `sprk_analysis` have no per-table data-model doc in `docs/data-model/`, so none was edited. The column is described in the script and here.
3. **Writer and container.** As above. "One transaction" is replaced by deterministic ids plus look-before-create, so a redelivery completes what is missing and creates nothing twice. "Linked to the run" = the analysis is regarding the request and the output ids are on the run.
4. 014's decisions were read from the 014 POML `<notes>` and `notes/decisions.md`; the code was the authority.

## Deviations from the POML

1. **Five steps, not three.** `target` (resolve the draft and the container once, before any engine work, so a refused container holds the run before anything leaves) and `outputs` (verify the reports and the owner before Persist, which cannot hold) are added. External steps are named by their engine operation, as task 014 requires.
2. **No single transaction** (owner item 3): deterministic ids, look before create; the SPE upload replaces its own item.
3. **Refused-edit B path, comment and AI rewrite not built** (owner item 1; task 015b).
4. **Pre-check refusals** (the facade's exact-match pre-check, task 004) are listed on the run and in the clause table, but are not engine "make by hand" rows: the facade drops those edits before the engine sees them and does not hand their content back. 015b should decide whether they get the same rewrite.
5. **Shared model change.** `CreateDocumentRequest` gained `RelatedServiceRequestId` and `SourceStandard` (both `[JsonIgnore]`, so no wire contract can set them), staged by `DataverseServiceClientImpl.StageDocumentIntakeFields`. Not through `DocumentAssociationMap`: that map is the closed set a caller may name and moves in lockstep with the access filter.
6. **The canonical analysis seam is extended, not bypassed** (review F2). `IAnalysisDataverseService.CreateAnalysisAsync(AnalysisCreateRequest)` takes an optional fixed id, a service-request regarding target (the ADR-024 set on `sprk_regardingservicerequest`, one regarding set per row) and the standard stamp; the positional overload delegates to it with the same fields, so every other caller's row is unchanged (`AnalysisCreateBuilderTests`). `AnalysisOutputEntity.FixedId` (`[JsonIgnore]`) does the same for the output. The rows are built by `BuildAnalysisForCreateAsync` / `BuildAnalysisOutputForCreate` (pure, no `ServiceClient`), which also carry the owner refusal. A service request stays refused as a matter/project `Regarding` target.
7. **Only the first content item** is processed (a request with several documents files outputs for `Content[0]`).
8. **A non-.docx draft holds** (`intake.nda.source_not_docx`) rather than going to triage: the harness was chosen, so an administrator decides.
9. **Return roles** `external` and `clean` (the redline is internal). Not decided anywhere; owner question below.
10. **ArchTest updates** (each with its reason in the file): ADR-010 ceiling 172 → 173 (`IIntakeHarness` gets its first implementation; a second harness drops it back); the SPE write-sink census gains the harness upload (ServerDerivedRecord; provenance text rewritten for the draft-container rule); the task 030b G5 guard admits the harness's create id only when it is the run-and-role derivation (with must-fire and must-not-fire controls). After review: the task 146 censuses list the harness as a seam caller (`UnscannedWriters`) and move the seam's owner write, refusal and person stamp to the two builders; the I-19 guard (`DocumentCreateStagesCommunicationFieldsGuardTests`) holds a closed list of own-narrowing setters, now `ApplyEmailCommunicationOutcome` and `RestrictUntilReturn` (with a control), and task 189's writer guard and the write-path registry I-19 name the second setter.
11. **Publish size not measured** (brief).

## ADR check (`/adr-check` procedure, run on the final branch diff, 2026-12-01)

Scope: the whole 015a branch diff from the project branch (24 files plus `AnalysisCreateBuilderTests.cs`; fixtures excluded). ADRs considered: the always-check set, the mapping for BFF service, Dataverse writer, SPE and AI files, and one pass over `.claude/adr/INDEX.md`. BFF hygiene (`bff-extensions.md`) loaded because the diff touches `Sprk.Bff.Api` and `Spaarke.Dataverse`. ArchTests run on the final tree (counts in the task report).

| ADR | Result | Evidence |
|---|---|---|
| ADR-049 (Compose shadow document) | Compliant: **Path C confirmed** (spec Unresolved Q2) | Its invariants (I-5 untouched blocks preserved, I-7 no text search in the write path) govern the Compose save. The harness authors nothing: the engine writes the three .docx files and the harness copies their bytes unchanged to SPE (the seam test compares them byte for byte). `Services/Intake/` has no `Compose` reference, no fuzzy search, no .docx post-processing. Prior markup is preserved by the engine and checked on the filed bytes. |
| ADR-001 (Minimal API BFF) | Compliant | No endpoint, no Functions package. |
| ADR-002 (no plugins, server write path) | Compliant | The BFF writes every row; owner refusals throw before the create; outputs Restricted in the create (one owner of that invariant: `RestrictUntilReturn`, listed in the I-19 guard); fail closed on container, provenance and plan integrity. |
| ADR-003 (lean authorization seams) | Compliant | The container decision fails closed for both the draft and the request; outputs never leave the draft's container. |
| ADR-004 (job contract) | Compliant | Runs inside the existing run job; no payload change; Persist is idempotent by deterministic ids. |
| ADR-007 (SpeFileStore facade) | Compliant | Uploads and item reads only through `ISpeFileOperations`; no `Microsoft.Graph` type in `Services/Intake/`; the resolver helper is in `Infrastructure/Dataverse`. |
| ADR-008 / ADR-009 | Not applicable | No endpoint, no cache. |
| ADR-010 (DI minimalism) | Compliant | No new interface or registration in this round; the harness gains one constructor dependency on an existing seam (`IAnalysisDataverseService`); the ceiling raise (172 → 173) is phase 1's, with its reason. |
| ADR-013 / ADR-039 / ADR-043 (AI) | Compliant | AI only through the `IAgreementAi` PublicContracts facade; its closed refusals are held, not retried. |
| ADR-015 (AI data governance) | Compliant | Logs carry run ids, codes and outcomes; the SPE path is `{run:N}_{role}.docx`; the display name goes only to `sprk_filename`. |
| ADR-024 (polymorphic resolver) | Compliant | The service-request regarding is the reduced `sprk_analysis` set (lookup, record id, name, record type, number when the catalog names one), written by the canonical stager. |
| ADR-029 (publish hygiene) | Warning (deferred) | No package added; the publish-size delta is the coordinator's (brief). |
| ADR-038 (testing) | Compliant | New tests in KEEP paths (`tests/integration/seam/`, `tests/unit/domain/`); guard changes carry must-fire and must-not-fire controls. |
| ADR-044 (GUID canonicalization) | Compliant | The stored target writes ids as `D` and parses them strictly (round trip). |
| ADR-052 (workload placement) | Not applicable | No new background work. |
| Others in the index (UI, modal, PCF, auth, comms, memory, ledger) | Not applicable | No such surface touched. |

Result: 0 violations, 1 warning (publish size, deferred by the brief). No ADR conflict to raise.
## Self-review fixes (F-class)

1. **The analysis owner was not pre-checked.** The `outputs` step checked only the documents' owner, so a request whose analysis (regarding the request AND of the draft) resolved to no owner would have filed three documents, then failed in Persist until the run was held `processing_failed`. The step now asks the same question the create will ask (`AnalysisOwnership` is the one question both use) and holds `intake.nda.owner_unresolved` before anything is filed. Test: `OutputsOrAnAnalysisWithNoOwnerHoldTheRunBeforePersist` (theory, both rows).
2. **A test asserted nothing.** The seam bed built the harness with a second, uncaptured dispatcher, so "nothing was dispatched" assertions passed vacuously; the harness now uses the bed's capturing dispatcher (`TheAiKillSwitchHoldsTheRunAtTheEditPlan` failed until then, the container-refusal tests now prove what they say).

## Review hardening (adversarial review, 2026-12-01)

1. **Outputs restricted until return (F1-1).** Every output is created Restricted with its own-narrowing record in the same create. Proved by `EveryOutputIsCreatedRestricted_TheExternalListHidesIt_AndTheApproversTeamOwnsIt` (the real `ExternalDocumentNarrowing` decision answers `OwnRestricted` for each output and `Visible` for the draft; each output is owned by the request's team).
2. **BFF-owned target state (F1-2).** The target (draft id, drive, which rule chose it) is kept on the run's step result, never staged and never read from a blob; every read re-checks the draft against the request's content item and re-locates it. The plan's SHA-256 is part of its recorded reference and is verified on every read; a plan blob without a recorded hash is regenerated through the facade, and a pre-planted blob at the content address is checked before use. Tests: a planted target blob is ignored, a stored target whose draft is no longer the request's holds, a draft gone or moved by `outputs` holds, a plan changed after recording holds, a plan pre-planted at the address holds, an unrecorded plan is not trusted.
3. **Draft's own container decision (F1-3).** The draft's decision is resolved too; a secure draft, a refused decision, or a request container that differs holds `intake.nda.output_container_refused` before anything is filed, and a decision that changes after `target` holds before Persist. The documents' owner question names the draft (secure-only slot) and the request; the test bed's ownership double now refuses a question that names no parent and records every question (`TheOutputsOwnerQuestionNamesTheRequestAndTheDraft_AndTheAnalysisQuestionNamesBoth`).
4. **Provenance check on existing rows (F1-4).** A row at a deterministic id is used only when it was created by the BFF application user, names this request (and, for a document, the target drive and an item uploaded by the BFF under this run-and-role name; for the analysis, the draft and the request; for the clause table, the analysis). Anything else holds `intake.nda.existing_record_refused` at `outputs` (or throws at Persist). Tests: a document planted at each id (four shapes), an analysis or clause table planted at its id, a row planted after `outputs`.
5. **Canonical analysis seam (F2)**: deviation 6.
6. **Closed AI refusals.** `AgreementAiException` with `binding_missing` or `plan_invalid` holds with that code at once (a retry cannot change it, and the AI is not called again); any other failure is retried.
7. **No requester text in the upload path** (`{run:N}_{role}.docx`).
8. **Seam double.** The documents double runs every real stager `CreateDocumentAsync` runs (`RecordCreatorPersonColumn.StampIfKnown`, communication fields, association, parent, file pointer, intake fields) on the request the harness hands it; the method body itself cannot run without a live `ServiceClient` (the same reason `DocumentCreateStagesCommunicationFieldsGuardTests` scans it). The analysis double runs the real `BuildAnalysisForCreateAsync` / `BuildAnalysisOutputForCreate`.

Fails-before proof: the old harness cannot be compiled against the new tests (new constructor and seams), so each fix was reverted in place, one at a time, and the tests built and run, then the file restored. Each reversion failed its tests: no Restricted at create; the stored target not re-checked against the request; the plan hash not verified; a secure draft accepted; the draft dropped from the documents' owner question; any document or analysis at an id adopted; no service-request regarding set; the AI refusal not classified.

## Tests

`tests/integration/seam/Intake/NdaIntakeHarnessSeamTests.cs` runs the real orchestrator, dispatcher, staging store and completion handler over in-memory Dataverse and blobs. The engine is played by its real output files for the synthetic corpus, in `tests/fixtures/intake/nda-harness/` (made by `generate_fixtures.py` from the accelerator's corpus and golden plans with the engine CLIs, skip-and-report mode; `nda-02-refused` adds one edit the engine cannot place). No answer key and no real NDA (NFR-10). `tests/unit/domain/Dataverse/DocumentIntakeFieldsStagingTests.cs` pins the two new staged fields.

### Seeding proof (prior-markup test)

2026-12-01: one counterparty (`Harbor Counsel`) `w:ins` was unwrapped from `nda-02-refused/redline-external.docx` (the inserted text kept, the revision gone), and `Nda02_EveryPriorRevisionAndCommentIsKeptInTheRedlineAndExternal_AndCleanAcceptsEveryRevision` failed: "the external redline keeps every prior ins|Harbor Counsel, but found 0". The fixture was restored from its backup (hash checked) and the test passes again.

## Known limits (K-class)

- **Refused list capped at 25** on the run (the state column holds 10,000 characters); the count is exact and the clause table has every row.
- **Approval Work Item does not show the refused list yet.** The run carries it; showing it on the item before approval is task 017/019's surface (accelerator flag: the external copy silently lacks refused changes).
- **Schema not applied (column script prerequisite).** Until `Add-IntakeSourceStandardColumns.ps1` runs, every NDA Persist fails on the unknown column and the run holds after its retries. The solution's `Entity.xml` for `sprk_document` / `sprk_analysis` is not updated (the script is the only definition); the next solution export must pick the column up.
- **Staging TTL vs a late re-drive.** The plan blob lives in staging. A run re-driven after staging has expired finds no plan at its recorded hash and holds `intake.nda.plan_integrity` (fail closed); an administrator re-runs from the start.
- **Engine write scope on the staging container.** The target is no longer staged and the plan is hash-checked on every read, so a blob the engine identity could write is never trusted for a target id or a plan. Narrowing the engine identity's write scope on staging (task 014's `source.docx` / `plan.json` are staged with create-if-absent) would be defence in depth; not done here.
- **A row planted after the `outputs` step** is refused at Persist by a throw, so the run is held only after its retries (Persist cannot hold).
- **Draft-container strictness.** A secure draft, or one whose container differs from the request's, holds the run (r1 fail-closed) even when filing next to the draft would be safe; task 022's submit-time check is the intended fix.
- **Upload size.** `UploadSmallAsync` is the simple upload, which accepts files up to 250 MB (the old 4 MB guard is gone; `UploadSessionManager`). An NDA redline is far below it; a larger output fails, retries, then holds.
- **Upload before create.** A crash between them leaves an SPE item with no row; the redelivery replaces the same item and creates the row. An abandoned run leaves the item (no row points at it).
- **First content item only** (deviation 7).

## Re-check follow-up and publish size (2026-12-01)

- Scoped Sonnet re-check of the hardening commit `73fe451dd2`: no F1/F2/F4. It found two missing tests (F3) and one tightening (K). All fixed in `e52c516830`: the adopt-and-update branch is tested; wrong-name and person-uploaded items are refused; a row at an output id is adopted only if it is Restricted with its own non-provisional narrowing record (fails closed when the record is unreadable). With the check replaced by `false`, 3 tests fail.
- Merged into the project branch as `9795b6cc60` plus the follow-up merge. Build clean; scoped Intake tests 859 passed; full ArchTests 2,924 passed on the first merge.
- Publish size (fresh short-path worktrees, `dotnet publish -c Release`, `Compress-Archive` Optimal, PDBs included): master `67855ef5aa` 41.96 MB, branch `9795b6cc60` 41.97 MB, 194 files each. The branch is behind master, so the PR re-measures with master merged in.

## Out-of-scope defects

- `src/server/api/Sprk.Bff.Api/Api/Filters/AnalysisAuthorizationFilter.cs:217`: `sprk_regardingservicerequest` is a record anchor whose type has no entity set in `EntityAccessFilter`, so a user who opens the NDA analysis through an analysis route is refused with a uniform 404 (fails closed). Re-checked after F2: unchanged, the canonical seam now writes that column, so the refusal still applies. The intake approval path does not use those routes; a Console or Work Item link to the analysis would. Filed as #3498 (with the requirement that the requester must not see the analysis before return).

## Open owner questions

1. **Return roles.** Which outputs go back to the requester on approval: external + clean (as built), or external only?
2. **Pre-check refusals in 015b.** Should edits refused by the facade's exact-match pre-check get the same one AI rewrite as engine refusals? The facade does not return their content today.
3. **Apply the column script** on dev (`scripts/Add-IntakeSourceStandardColumns.ps1`), before the first NDA run there.
