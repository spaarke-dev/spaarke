# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives and gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log and `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 155 (FULL, opus @ high, directional), started 2026-12-08 on the owner's "Yes, start #3879".**
> - POML: `tasks/155-email-documents-copy-filing-at-create.poml`.
> - PR [#3987](https://github.com/spaarke-dev/spaarke/pull/3987); task worktree `C:\wt155`, branch `task/wai-155-email-docs-filing-at-create`.
> - Notes: `notes/155-notes.md` in C:\wt155 (sections 155a–155h). Briefs: `notes/155-briefs/` (brief155h-resave-follows-filing.md is the latest).
> - Owner decisions recorded in the project CLAUDE.md Decisions: D3 2026-12-08 (keep the pick); 155g 2026-12-09 ("Yes, follow email").

## Task 155: state at checkpoint (2026-12-10 ~16:00Z)

### Pushed (2026-12-10): PR head 5f92e61c46 (range 8eaeff585f..5f92e61c46)
- Master merges 5a528e27bb and 76b8b41999 (#4041). The merge conflict in `OfficeEndpointsContractTests.cs` was resolved: `EmailFiling` is virtual on the base factory and the version-save factory answers `World.EmailFiling`.
- 155h 479a42fcbd + K2/K3 d420384f01 + notes.
- Test-host conversion d68d855d26 + evidence notes 5e47aa15b1:
  - New `OfficeVersionSaveEmailFilingHost.cs`; 10 classes moved onto `SharedHostTest`; the re-save file moved into `OfficeVersionSave/`.
  - uac-r2's ChildAccessPermissionReconcileTests is NOT converted: its Task155 partial keeps its own host.
  - Leak check identical; must-fire seeds matched.
- Gates: Office 1556/0/7, six filters all 0 failed, ArchTests 3316/0.
- The Codex thread is replied to and RESOLVED.
- e01a002fe3: `host-budget.json` row for ChildAccessPermissionReconcileTests (maxHosts 2, measured), as host-sharing asked. The PR description now names the keeps-own-host exception (reason: ownership). Host-sharing: the factory change fits.
- Master was 87 commits ahead at push; merge-tree clean.
- 5f92e61c46: merge of origin/master (0 behind). CI on e01a002fe3 had failed one test, M6d (external plane): master 66afbee208 (uac-r2 Decision B) now reports CommunicationRestricted for a C hidden by its own Restricted value. The assertion was updated; no product change. Merged tree: Office + ChildAccess + ExternalDocumentNarrowing + EmailDocumentFiling 2266/0/7.
- **OWNER GO 2026-12-10: "Yes, merge on green".** Re-checks are DONE: uac-r2 ACCEPTED 8eaeff585f..5e47aa15b1, field-mapping-r1 OK. On green (read the Tier 1 ArchTests, the Tier 2 annotations and the office-scope job): `git merge-tree`, then `gh pr merge 3987 --merge`, then send uac-r2 the merge SHA.
- **Earlier waiting (done):** CI on 5e47aa15b1 (read Tier 1 ArchTests + Tier 2 annotations + the Dependencies audit). Test-only re-checks: uac-r2 (requested) and field-mapping-r1 (requested).
- **Then:** the owner's explicit merge go, `git merge-tree`, then `gh pr merge 3987 --merge`.
### 155h: what it fixes
- **Source:** Codex P2 review thread on #3987 (opened 2026-12-09 09:47Z, still unresolved), confirmed as a real defect.
- **The defect:** a key-matched re-save (task 138 path) of an email whose .eml was filed like its Resolved C (record X), while the pick was Y, silently skipped the new attachments.
- **The fix:**
  - The re-save runs the same `DecideEmailSaveFilingAsync` over the .eml row's own C.
  - Placement uses the new `EmailAttachmentAddPlanner.IsFiledExactlyAs`.
  - The container comes from the extracted `ResolveFiledContainerAsync` (F2/C2).
  - The response carries `EmailFiledTo`.
  - K2: the children link to `resaveCommunicationId`.
- **Gates at d420384f01:**
  - Build 0/0.
  - Five-name filter 121/0.
  - Office 1556/0/7.
  - Re-save test file 12/12; K2 fail-before 1/11 → 12/12; 155h fail-before 4/9 → 9/9.

### 155h: reviews
- **uac-r2:** ACCEPTED 479a42fcbd, no F findings. Their K2 and K3 are now done, K1 recorded as a known limit.
  - They asked for a scoped self-check of the K2/K3 diff, and want it sent only if any filing logic changed beyond K2/K3 (it did not).
  - Courtesy: send them `git show d420384f01`.
- **field-mapping-r1:** OK, no F finding. Their notes are in 155-notes.

### ArchTests blocker (owner decision 2026-12-10: "Convert tests here")
- **The failure:** master's `WithWebHostBuilderRatchetTests` (bff-test-host-sharing-r1 FR-12) flags `EmailFilingSaveHost.Build` (`tests/integration/data-mutation/OfficeVersionSave/OfficeEmailSaveFilingAtCreateTests.cs` ~line 415). It is used about 200 times across 11 files (10 in that folder + `tests/unit/Sprk.Bff.Api.Tests/Api/Office/OfficeEmailResaveFollowsCommunicationFilingTests.cs`).
- **Depends on PR #4041** (host-sharing pilot, session "BFF test suite: share test hosts", local_67fbda45…).
  - The owner approved the pilot in that session.
  - Their CaptureHost moved to `OfficeVersionSaveCaptureHost.cs`; it lands in #4041 on the owner's go there.
  - They will tell us when #4041 merges.
  - #4041 also converts `OfficeEmailDocumentCommunicationLinkTests(.ParentFromRequest).cs`, which #3987 edits (155g: six null → Standard asserts). #3987 lands second and resolves.
- **Conversion mapping (from the host-sharing session):**
  - Fixture: derived from `OfficeVersionSaveTestWebAppFactory` (protected shared constructor; one public parameterless constructor; smallest example `OfficeVersionSaveNarrowingHost.cs`).
  - Ownership: `Fixture.UseOwnership(double)`.
  - EmailUploadCaptureService: derive from `OfficeVersionSaveCaptureHost`.
  - ReconciledEmailFiling, CoreAncestorResolver, ISecurableEntityRegistry: one `SharedHost.CreateSlot<T>()` each, registered with `RemoveAll<T>` + `AddSingleton(slot.Proxy)` AFTER base `ConfigureWebHost`.
  - World: `UseNewWorld()` / `UseWorld(world)`.
  - Never call `WithWebHostBuilder` on a shared host.
  - Procedure: `projects/bff-test-host-sharing-r1/notes/conversion-procedure.md`. The leak check `pwsh scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN>` must give identical results before and after.
  - Also move the re-save test file into `tests/integration/data-mutation/OfficeVersionSave/`.

## NEXT ACTIONS
1. **Now:** send uac-r2 the K2/K3 diff as an FYI (`git show d420384f01`).
2. **When #4041 merges:**
   - Merge origin/master into C:\wt155 and resolve the OfficeEmailDocumentCommunicationLinkTests conflict (keep their shared-host shape plus our 155g asserts).
   - Convert the 11 files per the mapping above; brief an implementer (opus) with the evidence the procedure requires.
   - Run the gates on the committed tree: build, Office filter, the six 155 filters, ArchTests (must reach 0 failures).
   - Push.
   - Reply to the Codex thread on #3987 (155h fixed it, with the commit) and resolve it.
   - Ask uac-r2 and field-mapping-r1 for a scoped re-check (test-only conversion plus the merge).
   - Wait for CI green: read the Tier 1 ArchTests and Tier 2 annotations, and confirm the Dependencies audit passes after #4028.
   - Owner's explicit merge go → `gh pr merge 3987 --merge` (never `--delete-branch`; `git merge-tree` first).
3. **After the merge:**
   - TASK-INDEX + POML 155 done (task-execute Steps 10–11).
   - Remove C:\wt155 with `scripts/worktree/Remove-WorktreeSafe.ps1`.
   - Dev deploy through uac-r2's gate with the owner's go, then our signed-in probe.
   - `EmailDocumentFilingAlignment__WritesEnabled=true` on dev only with a SEPARATE owner go.
4. **ISS-048 (#3988):** the pick-path container is not checked against a secure owner. Fix it after #3987 merges.
5. **#3880 (Message Attachment source type):** needs the owner's go first.
   - It rebases onto messaging-r4's 002–005 PR (which merges first): route the document create through `CreateFiling.CreateAsync` inside their try block, and keep the `StageEmbeddedAttachmentNarrowing` pair on the entity.
   - Pinned by `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs` (rule c).
6. **#3879 follow-up (DI-062):** `Services/Office/ReconciledEmailFiling.cs` filing through `CreateFiling`, as a new task via task-execute.

## Dev BFF
- **Live:** candidate 76 (`e9d1161deb`, 2026-12-10 15:23Z, uac-r2 gate PASS). Our signed-in probe gave /healthz 200 and /api/office/search/matter-types 200.
- #3987 is not on dev. WritesEnabled is OFF.
- **Procedure for each uac-r2 notice:**
  - On BEFORE: check the range for Office/Communication/Spaarke.Dataverse changes and reply.
  - On LIVE + GATE: run the signed-in probe (token `az account get-access-token --resource api://1e40baad-e065-4aea-a8d4-4b7ab273458c`), then record it here and reply.

## Other open items (owner's)
- **Deploys:** PCFs CommunicationConnections 1.8.0 and RegardingResolver 1.6.12; code pages EmailPage, CommunicationReconciliation, SpaarkeAi; dev backfill (owner dry run, then `-Apply`); ACME import of 1.3.8.0.
- **#3136:** live on dev; waits for the owner's live check of Generate Profile in Word.
- **#3907:** its Codex thread is unresolved (bug fixed in da000669d4).
- **Flaky tests:** #3872 (BudgetInquiry) and `CallerChecksConcurrencyTests` (wall-clock).
- **Not started:** #3135, #1505, #2356, #2306, #2307, #2355, #3123, #1504, Submit Invoice supporting files; tasks 156, 157, 144. 154 shows 🔄 in TASK-INDEX though #3777 merged; check before marking it done.
- **messaging-r4 hand-off message** (CreateFiling signature): not delivered; resend only on the owner's ask.
- **Leave alone:** the uncommitted `.claude/agent-memory/researcher/*` files in the main worktree.
