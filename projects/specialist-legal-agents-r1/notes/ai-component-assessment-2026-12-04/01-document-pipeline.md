# 01 — Document AI pipeline and the agreement/NDA review harness

> Reviewer 1 of 4. Read from master `b222fcc4e3` (`C:\code_files\spaarke-wt-ai-assess`), 2026-12-04. Read-only; no build, deploy or live call.
> Paths: `BFF/` = `src/server/api/Sprk.Bff.Api/`. "Not verified" = could not be confirmed from code (mostly live deployment state).

## Top 5 findings

1. **There are three NDA reviews, two NDA standards and three output contracts.** Console advisory review (`agreement-review` Action, KNW-011 clauses B1–B16), intake redline harness (`agreement-edit-plan` Action + Python engines, "Spaarke NDA – Mutual v1.2", 24 `nda.*` topics), and the Cowork/Copilot accelerator skill (same engines, playbook file). Both standards are compiled into the BFF and neither is attorney-approved (`BFF/Services/Ai/NdaStandard/NdaStandardClauseProvider.cs:23`; `src/accelerators/practices/nda/positions/Spaarke NDA – Mutual v1.2.md:2`).
2. **The redline harness is merged but has one door, and it ships off.** Only `FrontDoorIntake` creates an intake run (`BFF/Services/Intake/FrontDoorIntake.cs:198`); the Front Door is off unless a stamp enables it (`BFF/Configuration/IntakePipelineOptions.cs:95`). Console, email and Copilot doors are not on master (`BFF/Infrastructure/DI/JobProcessingModule.cs:66`, "022, 043, 044 to come"). No MCP tool names intake, agreement or NDA.
3. **The NDA review cannot take an attorney profile today.** The standard is a static embedded resource (`BFF/Services/Ai/PublicContracts/PinnedNdaStandard.cs:24-57`); the request has no standard, position or profile field (`AgreementAiContracts.cs:85-118`); the harness passes only segmentation, file name and time (`BFF/Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs:545-551`). The Action itself already receives the standard and topics as input data, so the prompt side is ready.
4. **Document profiling does not route anything.** It writes a generic `sprk_documenttype` and summary fields; nothing downstream reads them to start a review. Intake classifies only documents attached to a request already typed `nda` (`BFF/Services/Intake/IntakeSubjectClassifier.cs:60-63`).
5. **Dead and stale parts sit beside the live profile path.** `AnalyzeEmailAsync` and `AnalyzeDocumentFromStreamAsync` have no production caller; `ProfileSummaryWorker` is a hosted service with no producer; `AttachmentClassificationJobHandler` has no producer; `POST /api/documents/{id}/analyze` is labelled "Send to Index" in the client but only profiles, and is a silent no-op for 7 days after a success. The canonical AI architecture doc mentions none of this area.

## A. Document create → profile pipeline

### A1. `AppOnlyAnalysisService` (document profile, app-only)

| Item | Detail |
|---|---|
| What | Downloads a `sprk_document`'s file app-only, extracts text, runs the "Document Profiler" Action (ACT-011) once, writes profile fields on the document. |
| Entry points | `AnalyzeDocumentAsync` `BFF/Services/Ai/AppOnlyAnalysisService.cs:248`; routes to `ProfileViaLinearActionAsync` `:547` when the playbook name is "Document Profile" and the Action seams exist (`:641-650`). |
| Writes | `sprk_filesummary`, `sprk_filetldr`, `sprk_filekeywords`, `sprk_documenttype`, `sprk_extractorganization`, `sprk_extractpeople`, `sprk_filetype`, `sprk_searchprofile` (`BFF/Services/Ai/DocumentProfileOutputMapper.cs:66-87`); `sprk_filesummarystatus` Pending/Completed/Failed/NotSupported (`AppOnlyAnalysisService.cs:57-60`); one `sprk_analysis` row per run (`:360`). |
| Status | **Live and used.** Reached by `AppOnlyDocumentAnalysisJobHandler` (`BFF/Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs:125`), registered at `JobProcessingModule.cs:45`. |
| Tests | `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/AppOnlyAnalysisServiceResolveTests.cs`, `.../AnalysisWriterAnchorTests.cs`, `.../DocumentProfileOutputMapperRefusalTests.cs`, `tests/unit/Sprk.Bff.Api.Tests/Services/Jobs/AppOnlyDocumentAnalysisJobHandlerTests.cs`, `tests/integration/regression/Intake10_1_Item5a_DocumentProfileIdempotencyKeyTests.cs`. No test found that exercises `ProfileViaLinearActionAsync` end to end. |
| Issues | (a) The linear path creates a `sprk_analysis` row "Document Profile - {time}" and never writes an output to it (create `:360`; outputs only in the legacy branch `:811-859`): every profile and re-profile leaves an empty analysis row. Found by reading; not verified live. (b) It still resolves the node playbook only to stamp its id on that row (`:340-345`). (c) About 1,000 lines of node-based and sequential-tool fallback remain (`:652-1360`), reachable only for a non-default playbook name, which no producer sends (the one explicit name is "Document Profile", `BFF/Api/DocumentOperationsEndpoints.cs:641`). Referenced: #919, #233, #2257. |
| Since July | July listed `LinearConsumers/DocumentProfileService`, routed from appsettings. That class is gone; routing is the Binding table only (`AppOnlyAnalysisService.cs:74-78`), and the app-only path moved off the node playbook (#919). |

### A2. Triggers of the profile job (`AppOnlyDocumentAnalysis`)

| Trigger | Producer | Notes |
|---|---|---|
| Office / Outlook add-in save | `BFF/Workers/Office/UploadFinalizationWorker.cs:1048` (`QueueNextStageAsync`, gated `:375`); attachments `:1665` | Version saves use a per-save key. |
| Office "Generate Profile" | `BFF/Services/Office/OfficeProfileQueue.cs:94` | Per-request key (#1086, #1090). |
| Upload wizard / record create (model-driven app, Console) | client `EntityCreationService.ts:764` → `POST /api/documents/{id}/analyze` → `BFF/Api/DocumentOperationsEndpoints.cs:116,632` | |
| Outbound and inbound email archive + attachments | `BFF/Services/Communication/CommunicationService.cs:5007` (callers `:428,713,754,2885,3274,4663`); `IncomingCommunicationProcessor.cs:1670` (callers `:1375,1578`) | Unconditional: `EmailProcessingOptions.AutoEnqueueAi` (`:177`) and `AutoIndexToRag` (`:184`) are never read. |
| External (Front Door SPA) upload | `BFF/Api/ExternalAccess/ExternalProjectDataEndpoints.cs:2386-2402` | |
| Compose create-on-save (as the user, not this job) | `BFF/Services/Compose/ComposeProfileDispatcher.cs:214` → `DocumentProfileAi.ProfileDocumentAsUserAsync` (`BFF/Services/Ai/PublicContracts/DocumentProfileAi.cs:87`) | Same Action and mapper. |
| Interactive wizard (as the user) | `BFF/Api/Ai/AnalysisEndpoints.cs:943` | Same Action and mapper. |

Issues: the `JobContract` for this job is hand-built in seven places (rows above). `POST /analyze` uses the per-document key with a 7-day mark (`DocumentOperationsEndpoints.cs:636`; handler `AppOnlyDocumentAnalysisJobHandler.cs:98-106,152-155`), so the client's "Send to Index" action (`src/client/shared/Spaarke.UI.Components/src/hooks/useDocumentActions.ts:11,127`) returns 202, does not index, and does nothing within 7 days of a successful profile.

### A3. Dead or orphaned pipeline parts

| Component | Evidence | Status |
|---|---|---|
| `AnalyzeEmailAsync` (`AppOnlyAnalysisService.cs:1394`) and the `email-analysis` Binding (`infra/dataverse/sprk_playbookconsumer-rows.json:439`) | Only tests call it (`tests/unit/Sprk.Bff.Api.Tests/Services/Ai/EmailAnalysisIntegrationTests.cs:19` notes the job handler was deleted) | **Dead** |
| `AnalyzeDocumentFromStreamAsync` (`:451`) | No caller in `src` or `tests` | **Dead** |
| `ProfileSummaryWorker` (`BFF/Workers/Office/ProfileSummaryWorker.cs:36`, hosted at `OfficeWorkersModule.cs:52`) | Listens on `office-profile`; nothing sends to it (`UploadFinalizationWorker.cs:384-386` says so; const `:67` unused). Its header still says "stub" (`ProfileSummaryWorker.cs:31`) | **Dead but running** |
| `AttachmentClassificationJobHandler` (`BFF/Services/Jobs/Handlers/AttachmentClassificationJobHandler.cs:44`, registered `FinanceModule.cs:432`) | No code submits job type `AttachmentClassification` | **Built, not wired** |

## B. Agreement / NDA review

### B1. `IAgreementAi` / `AgreementAi` (app-only facade)

| Item | Detail |
|---|---|
| What | Four calls: classify a document against the live `sprk_agreementtype` registry; list that registry; build an NDA edit plan; rewrite refused edits once. |
| Entry points | `BFF/Services/Ai/PublicContracts/IAgreementAi.cs:28,38,50,68`; impl `AgreementAi.cs:60,122,146,195`; plan assembly `AgreementEditPlanAssembler.cs:72,215`; exact-match anchor check `AgreementSegmentation.cs:95`. |
| Actions | `agreement-classify`, `agreement-edit-plan`, `agreement-edit-replan` (`ConsumerTypes.cs:421,455,463`; `infra/dataverse/actions/*.action.json`). **Not** `agreement-review`: its closed output cannot carry a plan (`IAgreementAi.cs:11-13`). |
| Status | **Live in code, reachable only through intake.** Registered `AnalysisServicesModule.cs:1490`; kill-switch peer `:656`. Callers: `NdaIntakeHarness.cs:545`, `IntakeSubjectClassifier.cs:149,246`. Whether the three Action and Binding rows exist in each environment: not verified. |
| Tests | `tests/integration/seam/Intake/AgreementAiEditPlanSeamTests.cs`, `AgreementAiEditReplanSeamTests.cs`, `AgreementAiEditPlanLiveTests.cs`; `tests/integration/contract/Catalog/AgreementEditPlanActionContractTests.cs` (incl. pinned-standard parity, `:361`), `AgreementEditReplanActionContractTests.cs`, `AgreementClassifyActionContractTests.cs`; `tests/unit/domain/Ai/PublicContracts/AgreementAiContractTests.cs`. |
| Issues | Resolve-and-run helper duplicates `InvoiceAi`'s (`AgreementAi.cs:30-31`). A transient routing read surfaces as `binding_missing` (#1936, `AgreementAi.cs:372-374`). Callers never set `TenantId` (`NdaIntakeHarness.cs:545-551`; `IntakeSubjectClassifier.cs:149`). Author is the constant "Spaarke Reviewer" (`AgreementAiContracts.cs:115`). |
| Since July | Did not exist. |

### B2. NDA intake harness + engine job (PRs #3518, #3610)

| Item | Detail |
|---|---|
| What | For a service request typed `nda`: classify each subject document, segment the .docx, build the plan, apply it as tracked changes, check outputs, file the results, wait for attorney approval, return the shareable copies. |
| Entry points | Submit route `BFF/Api/ExternalAccess/ExternalIntakeClassificationEndpoints.cs:90` → `FrontDoorIntake.SubmitAsync` `:96` → run job `IntakeRunJobHandler` (`:52`; Classify `:264`, Route `:331`, Persist `:467`, Return `:506`) → `NdaIntakeHarness` (steps `:25-45`) → `IntakeEngineDispatcher` → container job `src/server/services/Sprk.Intake.EngineJob/entrypoint/engines.py:226,242`, which runs the accelerator engines unchanged (`src/accelerators/core/engines/segment_clauses.py`, `ooxml_redline.py`, `summary_table.py`, `check_outputs.py`). |
| Writes | Three `sprk_document`s (internal redline, external redline, clean; `NdaIntakeHarness.cs:147-152`), one `sprk_analysis` regarding the request with `sprk_sourcestandard`, and one `sprk_analysisoutput` "NDA clause table" (`:1553-1582`). Outputs are Restricted until return; only external and clean are returned (`:158`). |
| Status | **Built; partial wiring.** Harness registered `JobProcessingModule.cs:60`; only return door is Front Door (`:93`); completion consumer exists only where the engine queue is configured (`:109-111`). Front Door switch default off (`IntakePipelineOptions.cs:95`). No Bicep or script for the container job in `infra/`; the image workflow is `.github/workflows/build-intake-engine-image.yml`. Live state on dev: not verified (project note says engine image deployed, door switch pending, `projects/spaarke-intake-pipeline-r1/current-task.md`). |
| Tests | `tests/integration/seam/Intake/NdaIntakeHarnessSeamTests.cs`, `NdaIntakeHarnessSubjectTests.cs`, `IntakeEngineDispatchSeamTests.cs`, `IntakeEngineStepModelTests.cs`; `tests/integration/data-mutation/Intake/*` (run handler, resume, Front Door); `src/server/services/Sprk.Intake.EngineJob/tests/*`; `src/accelerators/core/engines/tests/*`. |
| Limits | .docx only (`NdaIntakeHarness.cs:1747`); mutual NDAs only (standard scope line 4); at most 3 subjects per run (`IntakePipelineOptions.cs:79`); confidence threshold 0.85 (`:55`); one AI rewrite, then "change by hand" comments. Status emails default off (`:135`). |
| Since July | Did not exist. |

### B3. Console agreement review (advisory)

| Item | Detail |
|---|---|
| What | Chat/Compose review of an uploaded agreement: classify, then a whole-document advisory review that returns `{overallRisk, flaggedSections[]}`, shown as a summary panel and comments; a review memo can be generated. No redline. |
| Entry points | Bindings `agreement-classify`, `nda-review` → Action `agreement-review`, `nda-standard-summary` (`infra/dataverse/sprk_playbookconsumer-rows.json:8,756,776`); client dispatch `src/solutions/SpaarkeAi/src/components/conversation/ConversationPane.tsx:571-638`; clause lookup `BFF/Api/Ai/NdaStandardEndpoints.cs:31,41`; memo `BFF/Api/Ai/ReviewMemoEndpoints.cs:68,89,104`. |
| Status | **Live and used** in the Console client (server run goes through the session dispatch path, another reviewer's area). |
| Tests | `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/NdaStandard/NdaStandardClauseProviderTests.cs`, `tests/unit/domain/ReviewMemo/*`, `tests/integration/contract/Api/Ai/ReviewMemoEndpointContractTests.cs`, client `AgreementReviewSummaryPanel.test.tsx`. |
| Issues | Consumer type `nda-review` binds to Action `agreement-review` on purpose (`ConsumerTypes.cs:424-428`). Standard baseline v0.1 is hard-coded and not counsel-ratified (`NdaStandardClauseProvider.cs:23`). |
| Since July | Did not exist in the inventory. |

### B4. Accelerator (Cowork / Copilot skill)

`src/accelerators/` packages the same Python engines with a Markdown playbook and skills (`practices/nda/skills/spaarke-nda-review`, `spaarke-nda-library-review`) for Microsoft 365 Copilot Cowork and the Word plugin (`src/accelerators/README.md:1-5`, "NDA MVP spike"). It runs in the Copilot sandbox and does not call the BFF. It accepts a customer playbook (`core/engines/playbook_parse.py`, `playbook_import.py`). Status: built; pilot state not verified.

## C. Other document AI consumers

| Component | What | Status and caller | Tests |
|---|---|---|---|
| `IInvoiceAi` (`BFF/Services/Ai/PublicContracts/IInvoiceAi.cs:41-145`) | Seven calls: embed, classify, code lines, match code set, draft rules, draft firm notice, read invoice (Content Understanding, `InvoiceAi.cs:237`) | **Live**: `LineCodingService.cs:41`, `CodeSetProposalService.cs:253`, `FirmNoticeComposer.cs:424`, `InvoiceSearchService.cs:42`. `ClassifyAsync` has no live caller (A3). Model-tier override not applied on the linear path (ISS-005, Binding row comment). July's `InvoiceExtractionJobHandler` is gone. | `tests/integration/seam/Finance/InvoiceAiActionSeamTests.cs`, `tests/unit/domain/Ai/PublicContracts/InvoiceAiContractTests.cs` |
| `IFileSummarizeAi` | Summarize uploaded workspace files | **Live**: `BFF/Api/Workspace/WorkspaceFileEndpoints.cs:158` | Not searched |
| Email triage / propose / create-task (`ICommunicationTriageAi` etc.) | Structures an email after send or capture | **Live**: `BFF/Services/Communication/CommunicationEnrichmentService.cs:488,976`. This replaced `AnalyzeEmailAsync`. | Not searched |

## D. Fit for the three projects

| Question | Answer |
|---|---|
| Can the NDA review take an attorney's profile? | Not today (finding 3). The smallest change is a new input on `AgreementEditPlanRequest` carried to the Action's existing `standard` and `topics` operands (`AgreementAi.cs:165-171`). Topic ids are validated against the pinned set (`PinnedNdaStandard.cs:57`), the stamp names one standard version, and the redline author is a constant, so a per-attorney profile needs a decision: overrides on the pinned topics, or a second standard. The accelerator already takes a playbook file. |
| Can it run from Copilot? | Two separate ways exist, neither joined. The accelerator skill runs in Cowork without the BFF. The BFF harness needs a service request, a `sprk_document` in SharePoint Embedded and a door (`IntakeRunStore.cs:191`; `NdaIntakeHarness.cs:121`); no Copilot door or MCP tool exists. The edit-plan Bindings have no tool description by design, so the chat loop cannot select them. A Console chat upload is a session file, not a document (owner question open in the intake project note). |
| Could profiling route an inbound NDA to review? | Not as built. Profile output is generic and nothing consumes it. `agreement-classify` plus the registry and threshold are reusable (`IAgreementAi.ClassifyAsync`), and inbound email attachments already become profiled documents (`IncomingCommunicationProcessor.cs:1375`), but no code creates a request or run from them. |
| What do intake outputs give an attorney? | A claim/approve/reject step (`BFF/Services/Intake/IntakeApprovalService.cs`), the clause table as `sprk_analysisoutput`, and three documents. Specialist agents could read these; no read API beyond run status (`BFF/Api/Intake/IntakeRunStatusEndpoints.cs:37`) was found. |

## E. Duplicated or competing implementations

| Capability | Implementations |
|---|---|
| NDA review | Console `agreement-review` (B3); intake `agreement-edit-plan` + engines (B2); accelerator skill (B4) |
| NDA standard | `NdaStandardClauseProvider.cs:37-95` (B1–B16); `BFF/Services/Ai/PublicContracts/Standards/spaarke-nda-mutual-v1.2.md` (embedded copy of the accelerator file; parity test keeps the copy honest); the RAG knowledge source KNW-011 |
| Edit-plan schema | `src/accelerators/core/schemas/edit-plan.schema.json` and `BFF/Services/Ai/PublicContracts/Standards/edit-plan.schema.json` |
| Anchor matching rules | Python `ooxml_redline.py` and C# `AgreementSegmentation.cs` (same refusal codes, `AgreementAiContracts.cs:300-336`) |
| Document profile runner | Three callers of one Action and mapper (A2), plus the retained node and sequential fallbacks (A1) |
| Profile job enqueue | Seven hand-built `JobContract`s (A2) |
| Action resolve-and-run helper | `AgreementAi.cs:360-423` and `InvoiceAi` (acknowledged, `AgreementAi.cs:30-31`) |
| Document type classification | Profile `sprk_documenttype`; `agreement-classify`; `invoice-classify`; Insights layer-1 classification |
| Text extraction | `ITextExtractor` (profile, intake classify); Content Understanding (invoice read); Python `segment_clauses.py` (harness) |

## F. Docs versus code

- `docs/architecture/DOCUMENT-PROFILE-AND-AI-EXECUTION-MODELS.md` is mostly current, but Part 2's opening still says the app-only path uses the playbook (line 100), the Part 3 diagram still ends in "Node-based playbook — Path C, bug" (line 169), line numbers are stale (`QueueNextStageAsync:790` is now `:1048`), and it omits the email, manual `/analyze` and intake producers.
- `docs/architecture/SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md` (v0.5, 2026-07-07) has no mention of `IAgreementAi`, the intake harness, `IInvoiceAi`, `AppOnlyAnalysisService` or the accelerator.
- `infra/dataverse/sprk_playbookconsumer-rows.json` says it is an export dated 2026-07-07 that must not be hand-authored (line 2-3), yet carries later hand-added rows (`:576,696,716`).
- `BFF/CLAUDE.md` is a pointer file; nothing to correct.
