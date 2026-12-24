# Task 041 — RecordUpdateService (FR-13) — notes

Status: **blocked before the gates.** The code and tests are done and green. The ArchTests are red (14) until 11 guard rosters are repointed from the handler's members to the service's. The implementer's auto-mode classifier refused that edit because it changes security-guard allow-lists and one pin, so it waits for the operator (see "Blocker" below). Nothing is committed (shared-worktree rule).

## What moved where

| Where | What |
|---|---|
| `Services/Records/RecordUpdateService.cs` (new) | Every update rule, moved verbatim from `DataverseUpdateRecordHandler`: the three column checks (`CheckColumns`: fixed-after-create, writer-only table, writer-only columns); the inquiry To Do pre-confirm check (`RefuseBeforeConfirmAsync`); and `ApplyAsync`, which runs the caller's metadata read (request-scoped memo), the inquiry check, the search-index drop, the mapper, `OwnedChildWrite.KeepPairInStepAsync`, the project filing (`ProjectMatterFiling.FileAsync`), the secure-root filing gate, the isolation read, the re-file (`OwnedChildWrite.RefileAsync`), the PATCH, the core-ancestor restamp, `AfterRefileAsync`, the filed-communication signal trigger, `SecureAfterWriteAsync`, the assigned-access materializer and the securing/document-filing outcomes. |
| `DataverseUpdateRecordHandler.cs` (~400 lines, from 1,003) | Chat orchestration only: argument parsing, the tenant check, `ToolResult` mapping (`ToToolResult`), `LogOutcome`, and the cancelled/unexpected catch blocks. The constructor signature is unchanged. It composes the service itself with the handler's own logger, so the chat log category and the `[dataverse.update_record]` lines stay byte-identical. `ChangedOnlyByItsWriterChatMessage` stays on the handler as a delegate, because tests reference it there. |
| `AnalysisServicesModule.cs` | `services.AddScoped<RecordUpdateService>()` in `AddUnconditionalChatAndNotificationServices`. Its dependencies are unconditional (`AddSpaarkeCore`; `AddDataverseMetadataServices` → `AddCoreAncestorResolver`), §10 F.1. Its consumers are the Copilot record tools (tasks 042/043); the chat handler composes its own instance. |

**Concurrency mode (FR-12, FR-13).** `RecordUpdateConcurrency.ChatUnconditional` keeps the existing path: `InvoiceFamilyLockedWrite.PatchAsCallerAsync` → `PatchAsync(path, body, ct)` with `If-Match: *`. `RecordUpdateConcurrency.CopilotVersioned(v)` sends `PatchAsync(path, body, v, ct)` with `If-Match: W/"v"`. A 412 returns `record.changed` and nothing is written: none of the after-write steps runs. Any other failure is the caller's own error. The versioned mode refuses `record.versioned_update_unsupported` before any write in three cases: the update would write a project's BFF-managed pair; the table is a reparentable child, where a re-file or the locked-write split is not a single conditional PATCH; or the body carries an invoice-family locked column. That refusal is what keeps the versioned PATCH off every locked column and every re-file.

**No read added (escalation trigger 3 not fired).** The version is the caller's (from the draft, task 042/043). The service reads nothing the handler did not already read.

**412 mapper.** The POML note says to reuse the handler's `:445` versioned-write mapping. That write is `ProjectMatterFiling`'s app-only conditional write. It maps conflicts to `SecureRootInheritance.ReasonChangedConcurrently` inside its own core, not to FR-12a's `record.changed`, and the Copilot path refuses the project-pair case before reaching it. So there is no shared 412 mapper to reuse. The service checks `StatusCode == 412` on the caller's `PatchAsync` in one place.

## Tests

- **Regression net, unmodified.** Filter `DataverseUpdateRecordHandler|SecureChildOwnershipAiToolTests|AssignedAccessWriterTriggerTests|SecureRootInheritanceWriterTests|WriterOnlyTablesUpdateRefusalTests` passed 1,247/1,247 before the change and 1,247/1,247 after. It includes task 040's 42 frozen-bytes tests and `DataverseUpdateRecordHandlerTests`. Escalation trigger 1 did not fire.
- **`RecordUpdateServiceTests`: 14 pass (12 methods).** They cover:
  - the versioned PATCH carries the version;
  - a 412 returns `record.changed`, with calls exactly [metadata GET, PATCH(version=42)] and nothing written;
  - any other failure is the caller's own error;
  - the chat mode sends the 3-argument PATCH;
  - `sprk_event` and `sprk_invoice` in versioned mode return `record.versioned_update_unsupported` after the metadata read only;
  - a null concurrency throws and calls nothing;
  - on the **real `DataverseUserClient`**, chat sends `If-Match: *` and versioned sends `If-Match: W/"42"` (the gap task 040 found), and a real-client 412 returns `record.changed`;
  - four refused payloads give the same code and message from the handler, `CheckColumns` and versioned `ApplyAsync`, with no calls;
  - a caller-client 401 on the metadata read gives the caller's own error and writes nothing.
- **Fail-before proof.** With the versioned guard disabled, 412 unmapped and the unconditional PATCH sent in versioned mode, 6 of 14 failed. The file was then restored (byte-compared).
- **Scope.** All of the above are the stated contract plus the POML's edge cases; nothing beyond that.
- **ArchTests (full run).** 3,388 pass and 14 fail. All 14 are rosters that name the handler's moved members (see "Blocker"). The new guard's 5 tests pass.
- **Format.** `dotnet format whitespace --verify-no-changes` is clean on all five files.

## FR-13b guard — `tests/Spaarke.ArchTests/RecordUpdateRulesSingleOwnerGuardTests.cs`

A precise guard was feasible. The caller files (the chat handler and `Api/Mcp/LegalOperations/Records/**`) must not call any update-rule entry point: the four `RecordTableRules` update checks, `InvoiceFamilyLockedWrite.PatchAsCallerAsync`, `OwnedChildWrite.RefileAsync`/`KeepPairInStepAsync`, `ProjectMatterFiling.FileAsync`, `InquiryTodoCloseRefusalAsync`, or any `.PatchAsync(`. The literal `"record.changed"` may appear only in `RecordUpdateService.cs` across `src/server/**`. Non-vacuity: the service holds every token, and the handler calls `_updates.ApplyAsync(` and `RecordUpdateService.CheckColumns(`. It has must-fire and must-not-fire controls. **Limit:** a check re-implemented under another name (a hand-written column list) is not seen; review owns that.

## Blocker — 11 ArchTest rosters to repoint (operator review)

The rules moved, so guards that pin them by member name now name members that no longer hold them. They fail with "the scan lost its signal". The proposed edit is a script with exact-match anchors, **not applied**: `C:\Users\ralph\AppData\Local\Claude-Data\claude_pzs8sxrjxfjjc\side-session-notes\local_b9a9f678-1823-4647-8d9b-2711c112dbc7\mcp-r3-task-041-archtest-repoint.py`. These files are outside the POML's file list, so this is a scope deviation forced by the extraction.

| Guard file | Change |
|---|---|
| BillingExportClaimWriterOnlyGuardTests | `DirectColumnAskers`: handler `ValidateChat`/`ExecuteChatAsync` → service `CheckColumns`/`ApplyAsync` |
| CoreRecordPairUpdateCheckGuardTests | non-vacuity `ExecuteChatAsync` → `ApplyAsync`; one reason text |
| GenericUpdatePathsPreparePairGuardTests | entry point → `RecordUpdateService.cs`/`ApplyAsync` |
| InvoiceFamilyCoreLookupWriterGuardTests | two delegate rows → service `ApplyAsync`/`RefileIfFiledAsync`; one reason text |
| **InvoiceFamilyFieldLockGuardTests** | **pin count 0 → 1** for `RecordUpdateService.ApplyAsync`: the Copilot versioned PATCH is a direct caller write beside `PatchAsCallerAsync`, safe only because of the versioned-mode refusal above. Two non-vacuity rows repointed. |
| RecordOwnerAssignmentCensusTests | `UnscannedWriter` file `DataverseUpdateRecordHandler.cs` → `RecordUpdateService.cs` (it holds the resolver call now); reason texts |
| RefileWriterAfterRefileGuardTests | two non-vacuity type names → service |
| **RequestMetadataScopeCallerGuardTests** | **a third allowed caller of `RequestScope.Of`** (tenant-isolation relevant). The service cannot call `ChatToolMetadataReads.For` (folder-restricted, and ADR-013 keeps CRUD off `Services.Ai.Handlers.Dataverse`). Both callers are one request, one caller (chat request/confirm; MCP request), over the scoped `DataverseUserClient` that takes its token from that request. With no request, `RequestScope.Of(null)` returns null (`CallerMetadataReadMemo.cs:162`). |
| SearchIndexDropGuardTests | non-vacuity path → service; one reason text |
| WriterOnlyTablesUpdateGuardTests | `UpdateTools` → service `CheckColumns`/`ApplyAsync` |
| WriterOnlyTablesWritersGuardTests | (not failing) adds the service to `GeneralUpdate`, so a writer-only writer may not route through it either (fail-closed) |

The two bold rows are the ones the adversarial passes (tenant-isolation tag) must look at hardest.

## BFF hygiene (§10, NFR-10)

- **Publish size.** Command: `dotnet publish -c Release src/server/api/Sprk.Bff.Api -o …\deploy\api-publish`. Framework-dependent linux-x64, Release, PDBs included, `Compress-Archive -CompressionLevel Optimal`. Both sides were fresh worktrees at `C:\tmp\pubsize\mcpr3-041\{m,b}`. Master: `origin/master` @ `ed91dc456b` = **42.86 MB**, 185 files. Branch: HEAD `14cb6b39cb` plus this task's three source files = **42.90 MB**, 185 files. **Delta +0.04 MB.** Well under the thresholds.
  - Cleanup: m was removed. b was first refused (uncommitted: the copied files), then removed with `Remove-WorktreeSafe.ps1 -Force`. The folder is gone. (`C:\tmp\pubsize\020\{m,b}` belong to task 020 and were not touched.)
- **CVE.** `dotnet list …Sprk.Bff.Api.csproj package --vulnerable --include-transitive`: no vulnerable packages. No package added.
- BFF Hygiene §10 + NFR-01 verified: publish size 42.90 MB, delta +0.04 MB, no new HIGH CVEs.

## ADR / tension notes

- **Path A (owner D-003).** The update tools wrap `RecordUpdateService`, with no REST route. Cite it in the PR of tasks 042/043. The ADR-002 one-owner tension is path C: this extraction.
- **ADR-013.** The service is in `Services.Records`. It references `Services.Ai.ToolErrorCodes` constants (allowed; not `Services.Ai.Handlers.Dataverse.*`) and no AI-internal type.
- **ADR-015.** Logs carry entity, record id, reason code and correlation id only; no field values.
- **ADR-010.** A concrete class with no interface.
- uac-r2 review is pending (no PR from this task).

## Known limits (K-class)

- **K3.** The `LockedColumnsOf > 0` branch of the versioned refusal guards four tables. `sprk_invoicesubmission` is refused only by it (it is not a reparentable child); a theory case in `RecordUpdateServiceTests` pins that. It is also the stated reason for the #2799 pin above.
- **K2.** The service's chat-path log lines keep the `[dataverse.update_record]` prefix for chat byte identity; the new Copilot-only lines use `[record.update]`.
- **K2.** The handler builds its own `RecordUpdateService` (so its constructor, used by many tests, is unchanged), while DI registers the scoped service for the Copilot tools. That makes two composition sites, with the same dependencies.

## Gates

Not run yet: code-review, adr-check, and two adversarial-reviewer passes (tenant-isolation). They are deferred until the roster edit is approved and applied, so one review covers the final change set (agent-cost: one top-tier review per change set).

rework: none task 041

## Fix round 1

Two adversarial reviews; each finding fixed.

- **F1** (pre-existing, newly reachable from Copilot): both `AssignedAccessMaterializer.RunAfterWriteAsync` calls in `RecordUpdateService` now pass `CancellationToken.None` (as `AfterRefileAsync` already did). The materializer rethrows `OperationCanceledException`, so a token cancelled after the PATCH committed made `ApplyAsync` throw for a write that had landed. Test: `ApplyAsync_TheTokenCancelledAfterThePatchCommitted_StillReturnsTheWrittenOutcome_AndTheMaterializerRan`. The chat path changes only under cancellation; the frozen-bytes tests are untouched.
- **F2**: `RecordUpdateRulesSingleOwnerGuardTests` forbids `RecordUpdateConcurrency.ChatUnconditional` in all of `src/server/**` except `RecordUpdateService.cs` and `DataverseUpdateRecordHandler.cs`, with a must-fire and a must-not-fire control.
- **F2-1**: theory case `sprk_invoicesubmission` added (refused only by `LockedColumnsOf`); K3 above corrected.
- **F2-2**: the 412 test now updates an "Assigned attorney" column, an update whose success runs the materializer; it asserts no grant is written on 412, and a twin test asserts the grant is written on success.
- **F2-3**: stale "exactly two callers" docs updated (`CallerMetadataReadMemo`, `RequestMetadataScopeCallerGuardTests`, `ChatToolMetadataReads`).
- **K2 wording**: `RecordUpdateService` class doc scoped to "the one owner for the chat update tool and the Copilot record tools (`ChildRecordEndpoints.UpdateAsync` applies the same rules separately)".
