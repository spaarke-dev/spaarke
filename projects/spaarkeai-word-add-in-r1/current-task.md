# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives and gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log and `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 161 (FULL, opus @ high, directional), started 2026-12-10 on the owner's "Yes, start ISS-048".** POML `tasks/161-pick-path-secure-owner-container-check.poml`; issue #3988 (ISS-048, uac-r2 194b R4-2). Worktree `C:\wt161`, branch `task/wai-161-pick-path-secure-container` from origin/master 3055440839.
> - **Step:** 8 done as option R (refuse), then paused. Local commit `e6c75f41c6` (not pushed) adds in `OfficeService.SaveCoreAsync`, on the else branch of the container block: `createdDocumentOwner is { IsSecureOwner: true } && !containerIsSecure` gives OFFICE_014, not retryable, before any write.
> - **Tests:** new `OfficeSavePickPathSecureOwnerContainerTests` (11, shared host). Fail-before: 5 refusals failed without the check, 11/11 with it. Each refusal asserts zero writes.
> - **Uncommitted** in C:\wt161: `projects/spaarkeai-word-add-in-r1/notes/161-notes.md` (sites covered and excluded).
> - **BLOCKER:** Office 1565/2. The 2 failures are uac-r2's 194b tests in `OfficeEmailDocumentCommunicationLinkTests` (EmailSave_ToAnOrdinaryMatter_OfASecureCommunication_IsOwnedByTheSecureTeam…, AttachmentSave_WhenTheCaptureFails_ReadsTheSecureCommunicationByMessageId…). They expect 202 for the ISS-048 case. We did not edit them.
> - **Asked uac-r2 (waiting):** (R) refuse and change their 2 tests, or (P, my recommendation, ISS-048's own suggested fix) resolve a secure owner's container through C (`ResolveForRecordAsync("sprk_communication", C)`), keep the pick's filing, and refuse only when no secure container results or the read faults. Plus three questions: (1) add children under a pre-fix .eml in a non-secure drive (dev-data audit?); (2) the editable copy of a secure canonical re-checks its owner after the upload (their test pins success; theirs to decide or file); (3) a lookup fault refuses with 500 OFFICE_INTERNAL (retryable) or `secure_record_container_missing`: keep those codes or map to OFFICE_014?
> - uac-r2 conditions already given: fail closed on an unknown container, nothing written on a refusal, the diff to them before the PR.
> - **Next:** on uac-r2's answer, resume the implementer (an opus agent; or a fresh one if idle) with R or P. Then the remaining gates (six filters, ArchTests, leak check, host budget), Step 9.5, the diff to uac-r2, the PR, and the owner's merge go.
> **TASK 155 ✅ MERGED.** PR [#3987](https://github.com/spaarke-dev/spaarke/pull/3987) merged 2026-12-10T23:43:21Z as merge commit `305544083996` (head 5f92e61c46), on the owner's "Yes, merge on green".
> - CI: all green. Tier 1 ArchTests passed; every Tier 2 shard annotated "All tests passed on first run"; Dependencies audit and office-scope jobs passed.
> - Reviews: uac-r2 ACCEPTED (incl. the test-only re-check); field-mapping-r1 OK. The Codex thread is resolved.
> - TASK-INDEX and POML 155 are marked done. Notes: `notes/155-notes.md` (sections 155a–155h plus the test-host conversion), on master.
> - Last fix before merge: master 66afbee208 (uac-r2 Decision B) split the external narrowing reason, so test M6d now expects `CommunicationRestricted`. No product change.
> - `ChildAccessPermissionReconcileTests` (a uac-r2 class) keeps its own host per test: host-budget row 2, and the exception is named in the PR description. bff-test-host-sharing-r1 will convert it with uac-r2.

## After the merge (task 155)
- **Told:** uac-r2 (merge SHA, for their next BFF candidate) and field-mapping-r1.
- **Dev deploy:** in uac-r2's next candidate, with the owner's go per SHA. After the LIVE notice, run our signed-in probe and record it.
- **WritesEnabled:** `EmailDocumentFilingAlignment__WritesEnabled=true` on dev only with a SEPARATE owner go.
- **Worktree C:\wt155:** removal started with `Remove-WorktreeSafe.ps1`. Confirm it is gone. The branch stays (never delete).

## NEXT ACTIONS

1. **ISS-048 (#3988): task 161, ACTIVE** (see top).
2. **#3880 (Message Attachment source type):** needs the owner's go first.
   - It rebases onto messaging-r4's 002–005 PR (which merges first): route the document create through `CreateFiling.CreateAsync` inside their try block, and keep the `StageEmbeddedAttachmentNarrowing` pair on the entity.
   - Pinned by `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs` (rule c).
3. **#3879 follow-up (DI-062):** `Services/Office/ReconciledEmailFiling.cs` filing through `CreateFiling`, as a new task via task-execute.

## Dev BFF
- **Live:** candidate 77 (`95f9c76302`, 2026-12-10 23:38Z, uac-r2 gate PASS). Our signed-in probe gave /healthz 200 and /api/office/search/matter-types 200.
- #3987 is not on dev yet; it goes in the next candidate. WritesEnabled is OFF.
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
