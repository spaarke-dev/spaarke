# Task 015 notes: the NDA harness (FR-09), built as 015a

> 2026-12-01. Rigor FULL. Built to the owner decisions of 2026-12-01 (items 1 to 5 below), which narrow the POML. The AI rewrite of a refused edit, the second engine pass and the refused-edit comment are task **015b**.

## What runs where

| Step (stage) | Kind | What it does | Stored on the run |
|---|---|---|---|
| `target` (Analyse) | internal | Locates the submitted draft from its `sprk_document` row (`IntakeContentTextReader.LocateSourceAsync`, the same row read and pointer check as the text read), requires `.docx`, decides the output drive (below), writes `{run}/in/nda/target.json` (ids, file name, drive, which rule chose it). | `nda-target` + the blob path |
| `segment` (Analyse) | external | Dispatches the engine's `segment` operation on the draft (task 014 dispatcher; the draft is opened fresh from its own pointer). | the 014 completion records `engine-segment` + the output prefix |
| `edit-plan` (Analyse) | internal, AI | Reads `clauses.json` from the segment output, calls `IAgreementAi.BuildEditPlanAsync` ONCE, writes `{run}/in/nda/edit-plan.json` (the plan, the standard name and version, the pre-check refusals by index, code and topic, the unplaceable findings by topic and section). If that blob already exists (staged, but the step result was not stored) it is reused and the AI is not called again. | `nda-edit-plan` + the blob path |
| `redline` (Build) | external | Dispatches the engine's `redline` operation with the plan (skip-and-report mode is the engine job's own; task 001/009). | the 014 completion records `engine-redline-passed` only when the check passed; a failed check is held by the completion handler (`intake.engine_check_failed`) |
| `outputs` (Build) | internal | Re-reads `check-report.json` (root `ok` and every check `ok`), validates `refused-report.json` against the plan (the engine's own `read_refusals` rules: engine and version, totals, each index once and in range, closed code set), requires the three .docx files, and pre-checks the owner. Any miss holds the run. | `nda-outputs-verified` |
| Persist | hook | Files the three outputs and the analysis (below). | `IntakePersistedOutputs`: document ids by role, `OutputDocumentId` = the redline, analysis and clause-table ids, `SourceStandard`, `RefusedEditCount`, the first 25 refused edits (source, index, code, topic), approval required, return roles |

Then the orchestrator's own Approve stage: the request goes to Awaiting approval (FR-11, task 017).

### Persist

- **Documents**: for each role (redline = the engine's `redline-internal.docx`, external = `redline-external.docx`, clean = `clean.docx`), a deterministic id from the run and the role. If no row has that id: the bytes go to SPE with `ISpeFileOperations.UploadSmallAsync` (SpeFileStore, ADR-007), `ConflictBehavior.Replace`, at a flat path keyed by the run and the role; then `IDocumentDataverseService.CreateDocumentAsync` with the id, the drive, the owner team and creator person, the SPE pointer, the request lookup (`sprk_relatedservicerequest`) and `sprk_sourcestandard`; then the file metadata update. A row that already has `sprk_hasfile` is left alone. This is the `UploadFinalizationWorker` shape (upload, create with the pointer, update), not `OfficeDocumentPersistence`.
- **Analysis**: `sprk_analysis` with a deterministic id, regarding the request (`sprk_regardingservicerequest`), of the submitted draft (`sprk_documentid`), named "NDA review - {stamp}", stamped. Owner: `IRecordOwnershipResolver` with `ForChild` over the row (secure-if-any); a refusal throws `RecordOwnerUnresolvedException` before the create.
- **Clause table**: `sprk_analysisoutput` with a deterministic id under the analysis, owned with the analysis's team. Its value is JSON, schema `spaarke.intake.nda.clause-table/1`: the standard (name, version, stamp), edits planned and applied, one row per plan edit (index, topic, `applied` or `manual` with the engine's code), the pre-check refusals (index, code, topic), the unplaceable findings (topic, section index), the three document ids. Codes, ids and counts only (ADR-015).
- The run's existing `sprk_outputdocument` column gets the redline id (task 013's Persist write).

### Output container (owner decision item 3)

`RecordContainerResolver.ResolveForRecordAsync("sprk_servicerequest", request)`:

| Answer | Harness |
|---|---|
| Resolved / ResolvedFallback | that container's drive (`ResolveDriveIdAsync`) |
| Unresolved, or `container_ancestor_unverifiable` (the resolver's held answer for a request) | the drive the submitted draft's own row records, and `target.json` says so (`containerFrom: source-document`) |
| FailClosed, or any other 4xx refusal | hold `intake.nda.output_container_refused` before anything is staged or sent |
| 5xx | thrown: retried, then the final delivery holds (task 013) |

No third guess. The fallback keeps every output in the container the draft already lives in, so nobody who could not read the draft can read an output.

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
6. **Analysis created through `IGenericEntityService`**, not `CreateAnalysisAsync`: that seam mints its own id and has no service-request regarding. Owner resolution and refusal are the same as the seam's; census entries added.
7. **Only the first content item** is processed (a request with several documents files outputs for `Content[0]`).
8. **A non-.docx draft holds** (`intake.nda.source_not_docx`) rather than going to triage: the harness was chosen, so an administrator decides.
9. **Return roles** `external` and `clean` (the redline is internal). Not decided anywhere; owner question below.
10. **ArchTest updates** (each with its reason in the file): ADR-010 ceiling 172 → 173 (`IIntakeHarness` gets its first implementation; a second harness drops it back); the SPE write-sink census gains the harness upload (ServerDerivedRecord); the task 146 censuses gain the analysis and clause-table creates and their owner writes (Routed); the task 030b G5 guard admits the harness's create id only when it is the run-and-role derivation (with must-fire and must-not-fire controls).
11. **Publish size not measured** (brief).

## ADR check (FULL rigor self-review)

- **ADR-049, Path C (spec Unresolved Q2): confirmed.** ADR-049's invariants (I-5 untouched blocks preserved, I-7 no text search in the write path) govern the Compose save of a shadow document. The harness authors nothing: the engine writes the three .docx files and the harness copies their bytes unchanged to SPE (the seam test compares them byte for byte). No Compose type, `ComposeShadowPatchEngine`, fuzzy search or .docx edit is referenced (`Services/Intake/Harnesses/Nda/` has no `Compose` reference). Prior markup is preserved by the engine; the tests check it on the filed bytes.
- **ADR-007**: uploads only through `ISpeFileOperations` (SpeFileStore); outputs are never served from staging.
- **ADR-013 / ADR-039**: AI only through `IAgreementAi.BuildEditPlanAsync`; classification is the run's, never recomputed.
- **ADR-015**: logs carry run ids and codes; the run, the clause table and the logs are tested free of plan, clause and file-name text.
- **ADR-002**: no plugin; the BFF writes; owner refusals throw before the create.
- **ADR-004**: the harness is driven by the run job; nothing is added to a job payload but ids.
- **ADR-010**: concrete class registered against the existing seam; ceiling raised with its reason.
- **ADR-003**: the container decision fails closed; the fallback never widens readership.

## Self-review fixes (F-class)

1. **The analysis owner was not pre-checked.** The `outputs` step checked only the documents' owner, so a request whose analysis (regarding the request AND of the draft) resolved to no owner would have filed three documents, then failed in Persist until the run was held `processing_failed`. The step now asks the same question the create will ask (`AnalysisLookups` is the one list both use) and holds `intake.nda.owner_unresolved` before anything is filed. Test: `OutputsOrAnAnalysisWithNoOwnerHoldTheRunBeforePersist` (theory, both rows).
2. **A test asserted nothing.** The seam bed built the harness with a second, uncaptured dispatcher, so "nothing was dispatched" assertions passed vacuously; the harness now uses the bed's capturing dispatcher (`TheAiKillSwitchHoldsTheRunAtTheEditPlan` failed until then, the container-refusal tests now prove what they say).

## Tests

`tests/integration/seam/Intake/NdaIntakeHarnessSeamTests.cs` runs the real orchestrator, dispatcher, staging store and completion handler over in-memory Dataverse and blobs. The engine is played by its real output files for the synthetic corpus, in `tests/fixtures/intake/nda-harness/` (made by `generate_fixtures.py` from the accelerator's corpus and golden plans with the engine CLIs, skip-and-report mode; `nda-02-refused` adds one edit the engine cannot place). No answer key and no real NDA (NFR-10). `tests/unit/domain/Dataverse/DocumentIntakeFieldsStagingTests.cs` pins the two new staged fields.

### Seeding proof (prior-markup test)

2026-12-01: one counterparty (`Harbor Counsel`) `w:ins` was unwrapped from `nda-02-refused/redline-external.docx` (the inserted text kept, the revision gone), and `Nda02_EveryPriorRevisionAndCommentIsKeptInTheRedlineAndExternal_AndCleanAcceptsEveryRevision` failed: "the external redline keeps every prior ins|Harbor Counsel, but found 0". The fixture was restored from its backup (hash checked) and the test passes again.

## Known limits (K-class)

- **SPE small upload.** `UploadSmallAsync` is the simple upload (about 4 MB). An NDA redline is far below it; a larger output fails, retries, then holds.
- **Refused list capped at 25** on the run (the state column holds 10,000 characters); the count is exact and the clause table has every row.
- **Approval Work Item does not show the refused list yet.** The run carries it; showing it on the item before approval is task 017/019's surface (accelerator flag: the external copy silently lacks refused changes).
- **Schema not applied.** Until `Add-IntakeSourceStandardColumns.ps1` runs, every NDA Persist fails on the unknown column and the run holds after its retries.
- **Upload before create.** A crash between them leaves an SPE item with no row; the redelivery replaces the same item and creates the row. An abandoned run leaves the item (no row points at it).
- **First content item only** (deviation 7).

## Out-of-scope defects (described, not filed)

- `src/server/api/Sprk.Bff.Api/Api/Filters/AnalysisAuthorizationFilter.cs:217`: `sprk_regardingservicerequest` is a record anchor whose type has no entity set in `EntityAccessFilter`, so a user who opens the NDA analysis through an analysis route is refused with a uniform 404 (fails closed). The intake approval path does not use those routes; a Console or Work Item link to the analysis would.

## Open owner questions

1. **Return roles.** Which outputs go back to the requester on approval: external + clean (as built), or external only?
2. **Pre-check refusals in 015b.** Should edits refused by the facade's exact-match pre-check get the same one AI rewrite as engine refusals? The facade does not return their content today.
3. **Apply the column script** on dev (`scripts/Add-IntakeSourceStandardColumns.ps1`), before the first NDA run there.
