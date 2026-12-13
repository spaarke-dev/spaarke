# Task 066 notes: remove the profile engine fallback; reconcile the playbook seed sets (FR-28, #3661)

Executed 2026-12-11 in the worktree `C:\code_files\wt-ai-066`, branch `task/consolidation-066`, cut from `origin/master` @ `ce25bdb14e`.
Notes file name per the session's brief (the POML output names `066-profile-fallback-and-seeds.md`; see Deviations).

## Outcome

- `AppOnlyAnalysisService` profiles only through the direct-Action spine (`IActionResolver.ResolveAsync(ConsumerTypes.DocumentProfile)` → `IActionRunner.RunAsync` → `DocumentProfileOutputMapper.BuildFields`). Everything after that branch is gone: playbook resolution, the tool path, the node-engine path (`ExecuteNodeBasedAnalysisAsync` → `ExecuteAppOnlyAsync`), the node-output extractors and the analysis-row writes, with nine constructor dependencies. 1405 → 507 lines. The only remaining `ExecuteAppOnlyAsync` text in the file is the class doc comment that records the deletion; there is no call.
- A non-default playbook name returns `UnsupportedPlaybookError` before any I/O. Absent seams return `ProfilingSeamsAbsentError`. Both say "not supported", so `AppOnlyDocumentAnalysisJobHandler.IsPermanentFailure` poisons the job instead of retrying (pinned by a handler test).
- The FR-07 baseline lost its `AppOnlyAnalysisService` entry, and only that entry (task 065 edits the `WorkspacePrefillAi` lines). The ratchet passes.
- `playbooks.json` now uses the deployed PB codes, so one PB id names one playbook across both seed sets. The blocking ArchTest `PlaybookSeedIdUniquenessTests` enforces this.

## Dev check (POML step 1): PENDING, not run by this session

This session was told not to call Dataverse or Azure, so it ran no dev check. The check moves to the deploy step and should run before the merge or the deploy, read-only:

1. `sprk_playbookconsumer` rows where `sprk_consumertype = 'document-profile'`. Expect one row whose `sprk_action` is the "Document Profiler" Action. A row that routes to a playbook is harmless now (the code never reads a playbook for profiling), but record it.
2. `sprk_processingjob` rows from the last 30 days for the `AppOnlyDocumentAnalysis` job type whose payload `PlaybookName` is set and is not "Document Profile". Expect none. Any such job now fails as Poisoned with `UnsupportedPlaybookError` instead of running on the node engine. If one exists, it is the POML's escalation trigger 1; hold the deploy and ask the owner.

The POML criterion "dev check recorded before the deletion commit" is not met in order: the deletion commit `ded3d053c3` lands first. The code census below is the evidence used meanwhile.

## Caller census (code, `ce25bdb14e`)

`IAppOnlyAnalysisService.AnalyzeDocumentAsync` has two callers:

| Caller | Name passed |
|---|---|
| `Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs` (`ProcessAsync`) | payload `PlaybookName` (optional) |
| `Services/Ai/Jobs/ProfileSummaryWorker.cs` | `IAppOnlyAnalysisService.DefaultPlaybookName` |

Producers of `AppOnlyDocumentAnalysisJobHandler.JobTypeName`:

| Producer | Payload `PlaybookName` |
|---|---|
| `Api/DocumentOperationsEndpoints.cs` (MatterCreationWizard) | `"Document Profile"` |
| `Services/Documents/PostUploadFollowUp.cs` | not set |
| `Services/Communication/CommunicationService.cs` (OutboundEmailArchival) | not set |
| `Services/Communication/IncomingCommunicationProcessor.cs` (InboundEmailArchival) | not set |
| `Services/Office/OfficeProfileQueue.cs` | not set |
| `Workers/Office/UploadFinalizationWorker.cs` (OfficeAddin; EmailAttachment) | not set (two sites) |

- Nothing outside the BFF enqueues the job type. The other repo hits are prose in `.claude/CHANGELOG.md` and `.claude/patterns/api/background-workers.md`.
- There is no finance producer.
- `DeadLetterQueueService` only replays messages that already exist. The dev check above covers any queued message that carries a name.

Conclusion: no live producer relies on the fallback, and the escalation trigger did not fire on code evidence.

Other users of the deleted code, all handled:

- `AppOnlyAnalysisService.OwnershipOfNewAnalysis` stays, because `AnalysisEndpoints`, `AnalysisResultPersistence` and `WriterBuilderOwnershipParityTests` use it.
- `ExternalDocumentNarrowingGuardTests` entries for `AnalyzeDocumentAsync` and `ProfileViaLinearActionAsync` stay, because both methods stay.
- `AnalysisServicesModule.cs` was not touched, so PR #1507 was not relevant.

## Parity (NFR-06)

- `ProfileFallbackParityTests` and `ProfileFallbackParity.recording.json` were committed first, in `3375811dc9`, after they passed 5/5 on the pre-deletion code.
- There are four synthetic cases, with no customer text:

  | Case | Recorded outcome |
  |---|---|
  | agreement, no name | success |
  | memo, explicit default name | success |
  | note whose Action output maps no profile field | failed with "action produced no mappable profile fields" |
  | invoice with an unknown document type | success; falls to the "Other" option |

- What is recorded, as ids, codes and counts only (ADR-015): result success and error, the status stamps, the field writes (option values as `option:N`), the resolved consumer types, Action runs and analysis-row writes.
- After the deletion the same recording passes unchanged. Default-name output is unchanged, including the double `Completed`/`Failed` stamp.
- Added with the deletion: negative cases. A non-default name ("Email Analysis", "Full Contract Analysis", "document profile") and absent seams both return the stable failure, with zero calls to any node-engine seam (`IPlaybookOrchestrationService`, `INodeService`, `IPlaybookService`, lookup, routing, scopes, tools), no download and no document write.
- Re-record on purpose with `SPAARKE_PROFILE_PARITY_RECORD=1`.

## Seed sets (#3661)

### Id-by-id map (before)

| PB id | `playbooks.json` (before) | `ai-content/sprk_analysisplaybook.json` (deployed codes; unchanged) |
|---|---|---|
| PB-001 | Quick Document Review | (none) |
| PB-002 | Full Contract Analysis | **Document Profile** |
| PB-003 | NDA Review (future) | **Email Analysis** |
| PB-004 | Lease Review (future) | **Full Contract Analysis** |
| PB-007 | SLA Analysis (future) | **Risk Scan** |
| PB-008 | Compliance Check (future) | Create New Matter Pre-Fill |
| PB-009 | (none) | NDA summary |
| PB-010 | Risk Scan | U.S. Patent Office Action Review |
| PB-011 | Document Profile | (none) |
| PB-012 | Email Analysis | Document Summary |
| PB-014 / PB-015 | (none) | SprkChat / Summarize File |
| no code | Employment, Invoice Processing (future) | Project Pre-Fill, matter-health-single, predict-matter-cost@v1 |

### Decision

`playbooks.json` keeps its role as the script-deploy source (`manifest.yaml`), but its `id` values were renumbered to the deployed `sprk_playbookcode` values:

| Playbook | Old id | New id |
|---|---|---|
| Quick Document Review | PB-001 | PB-001 (unchanged) |
| Full Contract Analysis | PB-002 | PB-004 |
| Document Profile | PB-011 | PB-002 |
| Risk Scan | PB-010 | PB-007 |
| Email Analysis | PB-012 | PB-003 |

The future placeholders' ids are set to `null`: they took codes that are deployed for other playbooks, and none is deployed yet.

Why this direction, and why it is not a STOP:

- `Deploy-Playbooks.ps1` writes only `sprk_name`, `sprk_description` and `sprk_ispublic`, never a code. No code reads `manifest.yaml playbookIds` or `output-types.json playbookAssociations.playbookId`; `Deploy-OutputTypes.ps1` looks playbooks up by `playbookName`. So the `playbooks.json` ids are labels only, and renumbering them changes no deployed playbook's code or content.
- `ai-content/**` is exported from dev (owner decision 2, 2026-11-26), lists the owner-named codes in `Export-AiContent.ps1`, and is what H12a seeds to customer stamps. Changing it would change what a stamp receives (escalation trigger 3), so it is **unchanged**. `Sprk.Provisioning.ControlPlane.Tests` passes.
- `manifest.yaml` calls `playbooks.json` authoritative, but it does not settle the meaning of an id. It contradicted itself: it named Risk Scan PB-004 and omitted Email Analysis.
- Escalation trigger 2 ("the seed sets disagree and the manifest does not settle it") is therefore **arguably live**. This change takes the only direction that changes nothing deployed. **The owner should confirm** that the deployed codes are the authority. If the owner prefers the other direction, `ai-content` and dev must change, with customer-provisioning-orchestration-r1.

References updated to the new ids:

- `manifest.yaml` (`playbookIds` and the note);
- `output-types.json` (`playbookAssociations`, deployment notes);
- `Verify-Playbooks.ps1` (expected ids);
- `README.md` (table row, Document Profile heading);
- the `Deploy-OutputTypes.ps1` comment;
- the Pester pin in `tests/scripts/Remove-EbillingInvoiceExtractionFormControls.Tests.ps1`.

### Guard: `tests/Spaarke.ArchTests/PlaybookSeedIdUniquenessTests.cs` (blocking)

It reads both seed sets plus the three reference files and enforces five rules:

- one id names one playbook;
- one playbook carries one id;
- no id repeats within a file;
- ids match `^PB-\d{3}$`;
- every reference resolves, and names the same playbook where it gives a name.

Controls:

- `Detector_MustFire` covers six planted problems.
- `Detector_MustNotFire` covers the agreed shape.
- `TheSeedFilesAreRead` checks that the input is not empty.

The pattern is `IntakeEngineTimeoutFloorAgreementTests`. This is a new guard; no existing test read these files.

### Seeding proof

Each proof saved `playbooks.json`, changed it in place, ran the guard, then copied the saved file back. `cmp` confirmed the restored file was byte-identical. No git reset or stash was used.

| Plant | Result |
|---|---|
| Risk Scan's id set to `PB-002` | `OnePlaybookIdNamesOnePlaybook_AcrossTheSeedFiles` **FAILED**, with: "playbooks.json: PB-002 appears 2 times"; "PB-002 names 2 playbooks: 'Document Profile' … 'Risk Scan' …"; "'Risk Scan' carries 2 ids: PB-002 … PB-007 …". The other three tests passed. |
| The pre-task `playbooks.json` (`origin/master`) | **FAILED** with the #3661 collisions: PB-002/003/004/007/008/010/012 each name two playbooks; four playbooks carry two ids; and the `output-types.json` and `Verify-Playbooks.ps1` references are wrong. |
| Restored file | All four tests pass. |

## Tests and ledgers changed

| File | Change |
|---|---|
| `tests/unit/.../AppOnlyAnalysisServiceResolveTests.cs` | Rewritten. The six `ResolvePlaybook_*` tests tested the deleted resolution (and its "Email Analysis" route, a 032 follow-up). They are replaced with tests for: the default name resolving the Document Profile binding; a missing binding failing without a fallback; six non-default names (case and whitespace variants, empty) failing and touching nothing; three absent-seam combinations; and both messages being permanent for the job handler. |
| `tests/unit/.../AnalysisWriterAnchorTests.cs` | Five app-only tool-path tests deleted (the "A3 evidence" row explains why). The direct-Action spine test and the `AnalysisResultPersistence` test stay, on the new constructor. |
| `tests/unit/.../Jobs/AppOnlyDocumentAnalysisJobHandlerTests.cs` | Added: a job naming a non-default playbook is Poisoned with the service's stable failure. |
| `tests/unit/.../PlaybookRunIdentityTests.cs` | `SystemEntries["Services/Ai/AppOnlyAnalysisService.cs"]` removed. The only `StartedBy = System` site was in the deleted node path, and the guard requires each listed entry to set the marker exactly once. |
| `tests/integration/data-mutation/PlaybookRuns/PlaybookRunEveryKindTests.cs` (KEEP) | Retargeted, not deleted. "tool path one row" becomes "non-default name writes no row and runs nothing". "node path engine row" becomes "absent seams write no row and run nothing". The failed-run code case now fails on the spine (unmappable output) and still pins the `Failed` code, a shipped category and no stored message. |
| `tests/integration/Sprk.Bff.Api.IntegrationTests/Phase1StableIdMigrationSuite.cs` | Consumer 6 now asserts `IActionResolver` wiring plus `ConsumerTypes.DocumentProfile`. Consumer 7 asserts that the type takes no routing, lookup or playbook seam. Both still forbid the retired by-const GUIDs. |
| `tests/Spaarke.ArchTests/NodeEngineCallerRatchetTests.cs` | FR-07 baseline: the `AppOnlyAnalysisService` entry removed (two lines). |
| `tests/Spaarke.ArchTests/ChildRowOwnershipBuilderGuardTests.cs` | Known violation `ExecutePlaybookAnalysisAsync` removed; the method is gone. |
| `tests/Spaarke.ArchTests/RecordOwnerAssignmentCensusTests.cs` | `UnscannedWriter("AppOnlyAnalysisService.cs")` and its person-less entry removed: the file no longer creates analyses or outputs. The `CreateAnalysisAsync` seam reason no longer names it. |

**A3 evidence for the deleted unit tests** (ADR-038; `tests/unit` is not a KEEP path):

- The five `AnalysisWriterAnchorTests.DocumentProfile_*` tests exercised `ExecutePlaybookAnalysisAsync`'s tool path, which this task deletes. Each one would fail to compile against the new constructor, and none tests a behaviour that still exists.
- The analysis-row anchoring they pinned is still covered for live writers by `WriterBuilderOwnershipParityTests` and the `AnalysisResultPersistence` case in the same file.
- The six `ResolvePlaybook_*` tests are replaced in the same file.

## Verification

| Check | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false` | succeeded, 0 errors |
| `Sprk.Bff.Api.Tests`, filtered: parity, resolve, anchor, job handler, run identity, every-kind, writer-ownership parity and the other suites that construct the service | 257 passed, 0 failed |
| `Sprk.Bff.Api.IntegrationTests` `Phase1StableIdMigrationSuite` | 9 passed |
| `Spaarke.ArchTests`, targeted: seed guard, FR-07 ratchet, child-row builder guard, owner census, external-document narrowing | 132 passed |
| `Spaarke.ArchTests`, full run (working tree = commits `ded3d053c3` + `2b7b81fe6a`) | **3413 passed, 0 failed** (17 m 56 s) |
| `Sprk.Provisioning.ControlPlane.Tests` | 5175 passed, 1 skipped (pre-existing), 0 failed |
| Pester `Remove-EbillingInvoiceExtractionFormControls.Tests.ps1` | Not runnable here: every case (68 of 68) fails in setup under Pester 6.2.0 ("Export-ModuleMember … only from inside a module"), unrelated to this change. The edited assertion was checked directly: the `playbooks.json` ids equal `PB-001, PB-004, PB-002, PB-007, PB-003`, and PB-013 is absent. |
| `dotnet format whitespace . --folder --include <13 changed .cs> --verify-no-changes` | exit 0 (CRLF kept) |
| `dotnet list package --vulnerable --include-transitive` (BFF) | no vulnerable packages |
| Publish size (BFF Hygiene §10 + NFR-01) | **branch 45,191,725 B (45.19 MB / 43.10 MiB) vs fresh master 45,199,361 B (45.20 MB / 43.11 MiB): delta −7,636 B (−0.01 MB)**, well under the 60 MB ceiling. Command: `dotnet publish -c Release src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj -r linux-x64 --self-contained false -o <out>`. RID/mode: framework-dependent linux-x64. Configuration: Release. Compression: `Compress-Archive -CompressionLevel Optimal` over `<out>\*`. PDBs: included (5). Trees: `git archive` of `ce25bdb14e` and `2b7b81fe6a` (`Directory.Build.props`, `global.json`, `src/server`, `config`, `content/docketing`) at `C:\p066\m6` / `\b6`; 188 files on both sides. The conditional widget `dist` embeds are absent on both sides. |

## Coordination owed (not done by this session)

- **mcp-r2 and intake-r1:** the FR-07 baseline shrank by one entry (`AppOnlyAnalysisService`). Task 065 removes another in parallel, so expect a trivial merge in that dictionary.
- **customer-provisioning-orchestration-r1:** `ai-content/**` is unchanged. Tell them the `playbooks.json` ids now equal the deployed codes, and that the new guard reads `ai-content/sprk_analysisplaybook.json`: a future export that reuses a code for another playbook fails the build.
- **Owner:** confirm the seed-authority direction (Decision above), and run the pending dev check.
- `/conflict-check` was not run in this session.

## Deviations

- The dev check was not run: the brief forbids Dataverse and Azure calls. The deletion is committed before it, and the check is pending for the deploy step.
- The notes file is named `task-066-notes.md`, per the brief; the POML output names `066-profile-fallback-and-seeds.md`.
- `ai-content/sprk_analysisplaybook.json` (POML "modify") is unchanged. It is already the deployed truth, and changing it would change customer stamps.
- `[Trait("status", …)]` (bff-extensions §F) was not added. The touched test files did not carry it before, and sibling tasks do not apply it.
- Known gap carried over from 032: `UpdateSummaryStatusAsync` stamps Pending before the pointer check. This is pre-existing and not touched here. The 032 note about an unused `EmailAnalysisPlaybookName` constant is resolved: the constant is deleted.
