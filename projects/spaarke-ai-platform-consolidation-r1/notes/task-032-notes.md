# Task 032 notes: no empty analysis row; delete dead AI code (#3652, #3653)

Executed 2026-12-08 in the worktree `spaarke-wt-spaarke-ai-platform-consolidation-r1`, branch `work/spaarke-ai-platform-consolidation-r1`. Not pushed.

## Outcome

- **#3652.** App-only document profiling creates a `sprk_analysis` row only when there is an output to store on it. The row is created at the point the outputs are written, never before the run.
- **#3653.** `AnalyzeDocumentFromStreamAsync`, `AnalyzeEmailAsync` and `AttachmentClassificationJobHandler` are deleted with every reference, in the same change, after the producer search below found no producer.
- A grep of `src` and `tests` for the three names returns no code references (see AC4 below for the one prose hit left on purpose).

## Producer search (AC5; constraint "record the commands and results")

Run against the pre-change tree (`HEAD`), because the working tree has already lost the handler.

| Command | Result |
|---|---|
| `git grep -n -E "AttachmentClassification" HEAD -- src scripts infra .github plugins` | The only definition of the job type string is `AttachmentClassificationJobHandler.JobTypeName = "AttachmentClassification"`, inside the handler file itself. Nothing else references that constant or the literal. The other hits are the `FinanceModule` registration, comments (`FinanceOptions`, `EndpointMappingExtensions`, `InvoiceAiContracts`, `RecordMatchService`) and descriptive text in the INVOICE-CLASSIFY@v1 action seed (`infra/dataverse/actions/invoice-classify.action.json`, `infra/dataverse/inputschemas/invoice-classify.input.schema.json`, `infra/dataverse/sprk_playbookconsumer-rows.json`, `scripts/seed-data/ai-content/sprk_analysisaction.json`). None of them enqueues anything. `.github` and `plugins`: no hit. |
| `git grep -c -E "new JobContract" HEAD -- src` | 30 matches in 26 files: `RagEndpoints`, `CommunicationEndpoints`, `DocumentOperationsEndpoints`, `InvoiceSubmissionRerunJobHandler`, `PostUploadFollowUp`, `DeliverToIndexNodeExecutor`, `PostUploadIndexingEnqueuer`, `AcsEventGridIngressService`, `CommunicationService`, `InboundPollingBackupService`, `IncomingCommunicationProcessor`, `MailboxDeltaReconciliationService`, `MembershipReconcileEnqueuer`, `ComposeCreateOnSavePromoter`, `CoreAncestorRestampQueue`, `EbillingNotificationEnqueuer`, `IntakeEngineDispatcher`, `DeadLetterQueueService`, `InvoiceIndexingJobHandler`, `JobContract` (the type itself), `ScheduledRagIndexingService`, `OfficeProfileQueue`, `AssignTaskNotifier`, `GateDecisionRecordJob`, `SignalEvaluationTriggerHandler`, `UploadFinalizationWorker` (3). |
| `git grep -n -E "JobType\s*=\s*" HEAD -- src` (filtered to non-constant assignments) | Every producer assigns a named constant or a fixed string (`"IncomingCommunication"`, `"MembershipReconcile"`, `"compose-create-on-save"`, `"InvoiceSubmissionProcessing"`, `IntakeEngineJobTypes.*`, `AppOnlyDocumentAnalysisJobHandler.JobTypeName`, `*.JobTypeName`). None is computed, and none names `AttachmentClassification`. `DeadLetterQueueService` only replays a message that is already in the dead-letter queue. |
| Non-.NET producers | The Python intake engine only emits the `IntakeEngineRun` job. The invoice reindex script only emits `InvoiceIndexing`. No Dataverse plugin, flow or workflow names the job type (the `git grep` above covers `src`, `scripts`, `infra`, `.github`, `plugins`). |

Conclusion: no producer. The escalation trigger did not fire. A message of that type left in a deployed queue would dead-letter as `NoHandler` (ADR-004); the NOTE in `FinanceModule` says so.

## What changed

### Source (`src/server/api/Sprk.Bff.Api`)

| File | Change |
|---|---|
| `Services/Ai/AppOnlyAnalysisService.cs` | Deleted `AnalyzeDocumentFromStreamAsync`, `AnalyzeEmailAsync`, the whole "Email Analysis" region (`FindEmailDocumentAsync`, `ExtractEmailMetadataFromDocument`, `ExtractDocumentTextAsync`, `ExtractAttachmentTextsAsync`, `BuildEmailContext`, `ExecuteEmailPlaybookAnalysisAsync`, `MaxEmailContextChars`) and the types `EmailAnalysisResult`, `EmailMetadataForAnalysis`, `AttachmentTextInfo`. Removed the pre-run playbook load and `TryCreateOwnedAnalysisAsync` call from `AnalyzeDocumentAsync`. The tool path (`ExecutePlaybookAnalysisAsync` step 5) now creates the row only when at least one output is non-blank, then stores the outputs on it. The `Guid? dataverseAnalysisId` parameter is gone from `ProfileViaLinearActionAsync`, `ExecutePlaybookAnalysisAsync` and `ExecuteNodeBasedAnalysisAsync`, and so is the `"DataverseAnalysisId"` metadata key. |
| `Services/Ai/IAppOnlyAnalysisService.cs` | Removed `AnalyzeDocumentFromStreamAsync` and `AnalyzeEmailAsync`. |
| `Services/Jobs/Handlers/AttachmentClassificationJobHandler.cs` | Deleted (`git rm`). It also declared `AttachmentClassificationPayload`, `MatterSuggestion` and `MatterCandidate`, used nowhere else. |
| `Infrastructure/DI/FinanceModule.cs` | Removed the `RecordMatchingEnabled`-gated `AddScoped<IJobHandler, AttachmentClassificationJobHandler>()` block. Left a NOTE in the style of the task 197 one (the job type is retired, there was no producer, an old message dead-letters as `NoHandler`, `IInvoiceAi.ClassifyAsync` / INVOICE-CLASSIFY@v1 is untouched). The task 197 NOTE and the `InvoiceIndexingJobHandler` registration are unchanged (ADR-010 constraint). |
| `Configuration/FinanceOptions.cs` | Removed `ClassificationConfidenceThreshold` (ebilling-r1 DEF-018, #1988), whose only reader was the handler. The setting exists in no appsettings file or deployment script. |
| `Infrastructure/DI/EndpointMappingExtensions.cs`, `Services/Ai/PublicContracts/InvoiceAiContracts.cs`, `Services/RecordMatching/RecordMatchService.cs` | Comment-only: they no longer name the deleted class. |

### Tests

| File | Change |
|---|---|
| `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/AnalysisWriterAnchorTests.cs` | Dropped the email-anchor test. The document-profile anchor test now drives the tool path to a real output. Added: exactly one row with its outputs (AC2); no output, so no row (AC1); row write fails or an output write fails, profile still completes (AC3, theory with two cases); row refused by the ownership rule, no row and no outputs, profile completes; the direct-Action spine writes the document and creates no row. |
| `tests/integration/seam/Finance/AttachmentClassificationJobHandlerTests.cs`, `tests/integration/regression/Issue1988_ClassificationConfidenceThresholdTests.cs`, `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/EmailAnalysisIntegrationTests.cs` | Deleted (`git rm`). See the ADR-038 A3 evidence below. |
| `tests/Spaarke.ArchTests/Adr032/AsymmetricRegistrationTests.cs` | Removed `KnownDefects` row `AttachmentClassificationJobHandler <- TextExtractorService` (DEF-FIN) and `FalsePositives` row FP-1. `FalsePositives` is now empty (kept, with a comment). |
| `tests/Spaarke.ArchTests/Adr032/GateCombinationConstructibilityTests.cs` | Removed the DEF-FIN `Defect` row for the handler and its sentence in `DefectNotes["DEF-FIN"]` (the `InvoiceSearchService` row keeps DEF-FIN alive, so the note still carries "punch list" and its length). |
| `tests/Spaarke.ArchTests/ExternalDocumentNarrowingGuardTests.cs` | Removed two `AiContentDownloadsDecidedElsewhere` / generic-writer ledger entries naming deleted members: `AppOnlyAnalysisService::ExtractDocumentTextAsync` (the email-only helper) and `AttachmentClassificationJobHandler::WriteClassificationToDataverseAsync`. |
| `tests/Spaarke.ArchTests/TenantIsolation/I2_AiSearchTenantIdFilterTests.cs`, `tests/unit/Sprk.Bff.Api.Tests/CustomWebAppFactory.cs`, `GlobalUsings.cs`, `Services/Ai/PlaybookRunIdentityTests.cs` | Comment or reason-text only. |

## Design of the #3652 fix, and the alternative not taken

- **Chosen (lazy creation on the tool path only).** The row is created inside `ExecutePlaybookAnalysisAsync` after the tools have run, only if some output is non-blank, and it is created through the same `IAnalysisDataverseService` writer as before (ADR-013: no new CRUD-to-AI dependency). The linear direct-Action spine (ADR-043, the default "Document Profile" route when the AI seams are present) and the node path store their output on the document only. They never wrote anything onto the pre-run row, so they now create no row at all.
- **Rejected.** Make the linear spine write its profile outputs onto an analysis row so that every profile "has" a row. That would add a new write path and a new `sprk_analysisoutput` shape that nothing asked for, so I did not take it. **Owner decision owed if the Analysis Workspace is meant to show a row for every app-only profile.**
- The guard-pinned structure is unchanged: the output-owner resolution stays inside `AppOnlyAnalysisService::ExecutePlaybookAnalysisAsync` (`ChildRowOwnershipBuilderGuardTests`), and the node-engine call stays (`NodeEngineCallerRatchetTests` baseline for `AppOnlyAnalysisService`).

## ArchTest edits (NFR-05; escalation trigger 2 did not fire)

Every edit removes an entry that names a deleted type or member, or shrinks a ledger the deletion emptied. No guard rule, scan, control or assertion was changed or deleted. `ChildRowOwnershipBuilderGuardTests`, `NodeEngineCallerRatchetTests` and `RecordOwnerAssignmentCensusTests` needed no edit. `NodeEngineCallerRatchetTests.cs` shows as modified in the working tree, but that edit is not mine (another task's); I did not stage it.

## ADR-038 Amendment A3 evidence for the three deleted tests

| Cond. | `AttachmentClassificationJobHandlerTests` (seam) | `Issue1988_ClassificationConfidenceThresholdTests` (regression) |
|---|---|---|
| a. subject deleted | The handler is deleted in this change. | The handler and the `FinanceOptions.ClassificationConfidenceThreshold` property it read are both deleted in this change. |
| b. behaviour gone or elsewhere | Gone. The handler had no producer, so no message ever reached it. The classification call itself (`IInvoiceAi.ClassifyAsync`, INVOICE-CLASSIFY@v1) is untouched and is not what these tests exercised. | Gone, with the threshold setting. |
| c. removed route or security path | Not a route or endpoint. | Not a route or endpoint. |
| d. auth, tenant or data-mutation invariant | The file sits under `seam`, not `auth`, `tenant` or `data-mutation`. Its Dataverse write (`WriteClassificationToDataverseAsync`) is deleted with the handler. | Not applicable. |
| e. no other test depends on it | The solution builds with no reference to any type declared in the file. | Same. |
| f. verified in the diff | Reviewer to check a and c in the diff. | Same. |

`EmailAnalysisIntegrationTests` is under `tests/unit`, not a KEEP path. Its subject, `AnalyzeEmailAsync`, is deleted. `tests/Spaarke.ArchTests/**` is outside A3 (A1); no ArchTest was deleted, only ledger entries.

## Placement Justification and publish size

- **Placement Justification (`bff-extensions.md`).** No new surface. The change deletes an unused job handler, an unused service entry point and their DI registration, and relocates one existing row write inside an existing service. No new endpoint, interface, registration, package, setting or host.
- **Publish size.** Net deletion in `src`: 96 lines added, 1,381 removed (net -1,285) across 8 files; no new package, asset or reference. Measured per `.claude/constraints/azure-deployment.md` (NFR-01), all five fields stated:

| Field | Value |
|---|---|
| Command | `dotnet publish -c Release src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj -o pub`, run from two fresh short-path trees. **Before**: `git archive` of `HEAD` (`921538c07c`) `src/server` plus the root props and `config/secure-record-owner-role.json`, in `C:\code_files\art032-base`. **After**: the same tree with this task's 7 source files overlaid and the handler removed, in `C:\code_files\art032-after`. Both removed after measuring. |
| RID and mode | Framework-dependent linux-x64 (`Sprk.Bff.Api.deps.json` target `.NETCoreApp,Version=v10.0/linux-x64`; no `runtimes/` folder). |
| Configuration | Release. |
| Compression | PowerShell `Compress-Archive -CompressionLevel Optimal` over `pub/*`, same tool both sides. |
| PDBs | Included (4 `.pdb` files). |

| Side | Files | Compressed | `Sprk.Bff.Api.dll` |
|---|---|---|---|
| Before (HEAD) | 186 | 42.114 MB (44,160,113 bytes) | 31,516,160 bytes |
| After | 186 | 42.100 MB (44,145,166 bytes) | 31,470,080 bytes |
| Delta | 0 | **-0.015 MB (-14,947 bytes)** | -46,080 bytes |

Absolute 42.10 MB against the 60 MB ceiling: pass; delta far below the +5 MB escalation. File counts match, so neither publish is partial. The baseline is the branch tip, not master, so it isolates this task's contribution (it includes earlier consolidation-r1 commits). BFF Hygiene section 10 and NFR-01 verified: publish size = 42.10 MB, delta = -0.015 MB. `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: no vulnerable packages (no package was added or changed).

## Checks (numbers)

Four other sessions were running builds and test runs in the same machine during this work (CPU at 99 to 100 percent for most of it), which shaped how some checks ran. Intermediate builds used `--artifacts-path C:\code_files\art032` (deleted at the end). The final ArchTests run and the final unit runs were in-repo.

| Check | Result |
|---|---|
| `dotnet build Spaarke.sln --warnaserror` (artifacts path) | Build succeeded, 0 warnings, 0 errors. Every project in the solution compiled, including `Sprk.Bff.Api.IntegrationTests`, `Spe.Integration.Tests` and the provisioning projects. `Spaarke.ArchTests` is not in the solution; it was built in-repo for its own run. |
| `dotnet test tests/Spaarke.ArchTests` (in-repo, no `--artifacts-path`, Debug) | **3,125 passed, 0 failed, 0 skipped** (23 minutes; the 3 guards whose ledgers I edited are in that set: `AsymmetricRegistrationTests`, `GateCombinationConstructibilityTests` with its nine-combination runtime boot, `ExternalDocumentNarrowingGuardTests`). |
| Unit tests this change touches (in-repo): `AnalysisWriterAnchorTests`, `AppOnlyAnalysisServiceResolveTests`, `AppOnlyDocumentAnalysisJobHandlerTests`, `PlaybookRunIdentityTests` | **87 passed, 0 failed.** `AnalysisWriterAnchorTests` has 8 cases (3 old or reworked, 5 new). `PlaybookRunIdentityTests.OnlyTheListedEntries_MarkARunSystem_AtOneCallSiteEach...` still sees one `StartedBy = System` site in `AppOnlyAnalysisService.cs`. |
| Unit tests on the Finance DI and options surface (in-repo): `FinanceModuleRerunRegistrationTests`, `BillingDecisionRecorderRegistrationTests`, `AnalysisServicesModuleGatingTests`, `FinanceContainerIdOptionsTests`, `DocumentIntelligenceOptionsValidatorTests`, `InvoiceIndexingJobHandlerTests`, `EbillingEnabledFilterTests`, `RecordMatchingAdminPolicyTests`, `FinanceSummaryLogTests`, `StartupDiagnostics*` | **99 passed, 0 failed.** |
| Whole `Sprk.Bff.Api.Tests` project, first pass (artifacts path, 12,316 tests) | 12,121 passed, 4 skipped, 191 failed. Every one of the 191 is a source-scan test that walks up from the test assembly to find the repo root (it cannot, from `C:\code_files\art032\bin`): "Could not locate the repo root" and the like, plus a handful of null references and missing-file errors from the same scans. Not a regression; it is the reason the final run is in-repo. |
| Whole `Sprk.Bff.Api.Tests` project, second pass (in-repo, 1 h 36 m) | **60,740 tests: 60,636 passed, 47 skipped, 57 failed.** The 57 are the three groups listed below; none touches a type this change edits. |
| The 50 test classes that held those 57 failures, re-run alone (in-repo, `--no-build`, 16 minutes) | **910 tests: 908 passed, 2 failed.** The two are the `DataverseEntitySchemaTests` pair below. All 54 `TaskCanceledException` tests and the timing test pass when the machine is not starved. |

Failures seen in the in-repo pass, none caused by this change:

- `DataverseEntitySchemaTests.AllUpdateDocumentRequestProperties_HaveFieldMappings` and `ExpectedFieldMappings_MatchesUpdateDocumentRequestPropertyCount`: `UpdateDocumentRequest` has 56 properties and the test maps 55 (`ModifiedByPersonId` is unmapped). Neither file is in this change (nothing under `src/server/shared` is modified); it is a failure that comes with the branch tip.
- 54 `TaskCanceledException` ("The operation was canceled") on tests that boot the whole host through `WebApplicationFactory` (for example `AuthorizationFallbackPolicyTests`, `GetPortfolioToolTests`), each after about three minutes. They are CPU starvation, not a DI fault: re-run alone, all of them pass, and the nine-combination container boot in `GateCombinationConstructibilityTests` passes. The log has no "Unable to resolve service" line and no mention of `AttachmentClassification`, `IAppOnlyAnalysisService`, `AnalyzeEmailAsync` or `AnalyzeDocumentFromStreamAsync`.
- `084g fix round 1 (B4/A4)`: `MaxPrivilegeQuestionsInFlight` expected 6, a concurrency-timing assertion that depends on thread scheduling under load. Passes when re-run.

## Acceptance criteria

| # | Criterion | Result |
|---|---|---|
| AC1 | No output, no `sprk_analysis` row | PASS. `DocumentProfile_WithNoOutput_CreatesNoRow_AndStillCompletes`. |
| AC2 | Output produces exactly one row, as today | PASS. `DocumentProfile_WithOutput_CreatesExactlyOneRowAndStoresTheOutputsOnIt`, plus the anchor test. |
| AC3 | Row write fails, profile still completes | PASS. `DocumentProfile_WhenTheRowWriteFails_StillCompletes` (row-create fault and output-write fault), and the ownership-refused variant. |
| AC4 | Grep of `src` and `tests` for the three names has no code references | PASS for code. One prose hit remains on purpose: `tests/integration/contract/Eval/golden-utterances.json` (GU-142 prose names the handler). It is an eval fixture; editing it changes a contract eval file, so it is left for the owner. The docs under `docs/` also still describe the handler (see Owed). |
| AC5 | Producer search recorded, no producer | PASS (section above). |
| AC6 | Solution builds; `tests/Spaarke.ArchTests` passes | PASS. `dotnet build Spaarke.sln --warnaserror`: 0 warnings, 0 errors. `Spaarke.ArchTests` in-repo: 3,125 of 3,125 pass. Whole BFF unit project in-repo: 60,636 pass, with the only non-environmental failures being the two pre-existing `DataverseEntitySchemaTests` (not from this change; see Checks). |
| AC7 | Beyond-contract changes have a one-line justification | See Deviations. |

## Deviations and one-line justifications (AC7)

- Re-added `public const string EmailAnalysisPlaybookName`. `ResolvePlaybookAsync` still routes the "Email Analysis" name through `ConsumerTypes.EmailAnalysis`, and the existing `AppOnlyAnalysisServiceResolveTests` pin that branch.
- Removed the `dataverseAnalysisId` parameter threading and the `"DataverseAnalysisId"` metadata key. They only existed to carry the pre-run row id.
- Removed `FinanceOptions.ClassificationConfidenceThreshold`. Its only reader was the handler, and the setting is configured nowhere.
- Deleted `AttachmentClassificationPayload`, `MatterSuggestion`, `MatterCandidate`. They were declared in the handler file and used nowhere else.
- Deleted `Issue1988_ClassificationConfidenceThresholdTests`. It tests the removed option.
- Corrected the count in the `AsymmetricRegistrationTests` class comment ("16 real asymmetries, 1 false positive" to 10 and none). The 16 was already stale (the ledger had 11 rows), and the comment now matches the ledger.
- Reworded the `PlaybookRunIdentityTests` reason string for `AppOnlyAnalysisService.cs` ("document-profile / email-analysis jobs" to "document-profile jobs"): the email entry point is gone.
- Commit attribution line: the brief asked for `Co-Authored-By: Claude Opus 5.5`. The session's system reminder (re-issued late in the work) gave `Claude Sonnet 5.5`, which is also the model that actually did the work. The commit uses `Claude Sonnet 5.5` so the attribution is accurate. If the main session wants the Opus line instead, it is a message-only amend of this one unpushed commit.

## Findings from the Step 9.5 review (triage)

Reviewed with `/code-review medium` on the modified files. `git diff` hung in this crowded worktree during the review, so it read current file contents instead.

| Finding | Class and action |
|---|---|
| Output-write (or output-owner) failure after the row was created leaves a row with no or partial outputs. | F1-adjacent, **out of scope, surfaced**. Compensating cleanup needs a delete method on `IAnalysisDataverseService`, which does not exist (adding one changes the shared Dataverse seam, a scope change, root §6). It needs the output owner, which is resolved from the row, so the order cannot be swapped. The pre-change code left an empty row on every profile; the residual is now a Dataverse fault between two best-effort writes. Recommendation: a delete (or a reconciler) on the Dataverse seam, owner's call. The `output` case of the AC3 theory documents that the profile completes; it does not assert the row is gone. |
| `AnalysisId` is still reported when the row was created but its outputs failed. | Left as is, by design. The id names a row that exists, the warning log carries both ids, and the only consumer (`AppOnlyDocumentAnalysisJobHandler`) uses it for telemetry. Reporting null would hide an orphan row. |
| `ExtractStructuredOutputs` calls `GetString()` on `keywords`/`Keywords` and throws `InvalidOperationException` when a tool returns an array. | **Pre-existing, outside this task. To be filed and reported by the main session.** Scenario: a summary tool returns `keywords: ["nda","mutual"]`; the throw escapes to the generic tool-run catch, the profile completes with Summary and TL;DR but no Keywords, and the log says only "Error executing tool". |
| `EmailAnalysisPlaybookName` and its routing branch are now unused outside the resolve tests. | Nit, left on purpose (see Deviations). Follow-up: remove the constant, the branch and the resolve tests together. |
| `ExternalDocumentNarrowingGuardTests` reason for `AnalyzeDocumentAsync` still lists "ProfileSummary jobs". | Nit, pre-existing text that names no deleted type (NFR-05 limits ArchTest edits to entries naming deleted types). Not changed. |
| Docs and data files still describe the handler as live. | Nit, **owed** (docs are outside this task's files). See Owed. |
| `SummaryStatusPending` is stamped before the pointer check; a failed `Failed` stamp leaves the document Pending. | Pre-existing, not touched by this change. To be reported with the other pre-existing finding. |

ADR check (`/adr-check`, done inline against the diff): ADR-001, -002, -007, -008, -009 not touched. ADR-004 compliant (an unknown job type dead-letters as `NoHandler`, documented in `FinanceModule`). ADR-010 compliant, with one warning: `IRecordMatchService` / `RecordMatchService` now have no caller; removal needs `AnalysisServicesModule.cs` (PR #1507's file), so it is a sequenced follow-up. ADR-013 compliant (the row and its outputs still go through `IAnalysisDataverseService`; no new CRUD-to-AI dependency). ADR-032 compliant (two ledgers shrank; no new asymmetric registration). ADR-038 compliant (the new tests substitute only module boundaries and call production code; A3 evidence above). ADR-043 compliant (the direct-Action spine is unchanged but for the dropped parameter). No violation, so no §6.5 path was needed.

## PR #1507 overlap

PR #1507 ("delete unused notification code", OPEN) lists 33 files (`gh pr view 1507 --json files`), among them `AnalysisServicesModule.cs`, `PlaybookOrchestrationService.cs`, `OutputRouter.cs`, `Services/Ai/Nodes/*` and `tests/Spaarke.ArchTests/WorkloadPlacementGuardTests.cs`. This change edits none of them: `AppOnlyAnalysisService.cs` is not in the list, and `AnalysisServicesModule.cs` is untouched on purpose (it holds the `IRecordMatchService` registration at about line 1895). No overlap, so this change needs no sequencing after #1507. The follow-up that removes `RecordMatchService` would overlap and must be sequenced after #1507.

## Owed to the main session

1. **`/conflict-check` before the PR** (POML constraint). Not run here: I do not open the PR.
2. **PR description** must carry the producer-search table above and the Placement Justification and publish-size line.
3. **Pre-existing defects to file** (with the scenarios above): the `keywords` array handling in `ExtractStructuredOutputs`, and the `Pending` stamp left behind when the `Failed` stamp throws.
4. **Owner decisions**: (a) whether the Analysis Workspace should show a row for linear-spine profiles (the rejected alternative); (b) whether to add a delete to the Dataverse seam to clean up a row whose outputs failed.
5. **Follow-ups** (outside this task's files): remove `RecordMatchService`, `IRecordMatchService` and the `RecordMatchingEnabled` admin endpoints now that nothing calls the service (sequence after #1507); remove `EmailAnalysisPlaybookName` and its routing branch; update `docs/architecture/jobs-architecture.md`, `sdap-document-processing-architecture.md`, `sdap-bff-api-patterns.md`, `finance-intelligence-architecture.md` and `ai-troubleshooting.md`, the INVOICE-CLASSIFY@v1 action description (`infra/dataverse/actions/invoice-classify.action.json`, its input schema, `scripts/seed-data/ai-content/sprk_analysisaction.json`) and eval case GU-142 in `golden-utterances.json`, all of which still name the handler.
6. **Not edited by me, per the brief**: `TASK-INDEX.md` (step 6 of the POML, status cell), the POML `<status>`, anything under `.claude/**`. The main session sets the status to done.
7. **Notices**: the POML requires no notice or agreement from another project.
