# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives and gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log and `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 161 (FULL, opus @ high, directional), started 2026-12-10 on the owner's "Yes, start ISS-048".** POML `tasks/161-pick-path-secure-owner-container-check.poml`; issue #3988 (ISS-048, uac-r2 194b R4-2). Worktree `C:\wt161`, branch `task/wai-161-pick-path-secure-container` from origin/master 3055440839.
> - **Step:** 8 done as option R (refuse), then paused. Local commit `e6c75f41c6` (not pushed) adds in `OfficeService.SaveCoreAsync`, on the else branch of the container block: `createdDocumentOwner is { IsSecureOwner: true } && !containerIsSecure` gives OFFICE_014, not retryable, before any write.
> - **Tests:** new `OfficeSavePickPathSecureOwnerContainerTests` (11, shared host). Fail-before: 5 refusals failed without the check, 11/11 with it. Each refusal asserts zero writes.
> - **Uncommitted** in C:\wt161: `projects/spaarkeai-word-add-in-r1/notes/161-notes.md` (sites covered and excluded).
> - **BLOCKER:** Office 1565/2. The 2 failures are uac-r2's 194b tests in `OfficeEmailDocumentCommunicationLinkTests` (EmailSave_ToAnOrdinaryMatter_OfASecureCommunication_IsOwnedByTheSecureTeam…, AttachmentSave_WhenTheCaptureFails_ReadsTheSecureCommunicationByMessageId…). They expect 202 for the ISS-048 case. We did not edit them.
> - **uac-r2 DECIDED P (2026-12-11):** place it securely.
>   - The container comes only from `ResolveForRecordAsync("sprk_communication", C)`; the filing stays as picked.
>   - Refuse before any write on none, non-secure, fault or timeout (existing codes OK: OFFICE_014, OFFICE_INTERNAL, secure_record_container_missing).
>   - Their two 194b tests may be edited: add the C-secure-container assert with the comment `uac-r2 2026-12-11, ISS-048 P`.
>   - The notes must say: filed to the ordinary matter, stored in the secure container.
>   - The implementer agent was resumed with P (reworking on top of e6c75f41c6).
>   - The editable-copy drive question is being checked; report it to uac-r2.
>   - Dev-data audit filed: #4103, for uac-r2.
>   - The owner was asked "store securely vs refuse" (my recommendation P; no answer yet).
> - uac-r2 conditions already given: fail closed on an unknown container, nothing written on a refusal, the diff to them before the PR.
> - **P BUILT** (52980021ff + notes 18b3e5eca4; local). Gates: Office 1570/0, ArchTests 3331/0, leak check identical, host budget 1. A read fault answers `container_ancestor_unresolved` (retryable).
> - **F-A FIXED** 9dd27e7127 (+ notes b46dcc2cc8): both add paths accept an .eml in C's secure container via `IsEmlInItsSecureOwnersContainerAsync`; any fault keeps today's duplicate / 403. Class 22 tests; fail-before 2/20. Gates: build 0/0, Office 1578/0, filters 609/0, ArchTests 3331/0, leak check identical; host budget: our class 1 host. The budget FAIL is pre-existing: `OfficeHostEmailFilingDecisionSmokeTests` (ours, 155b-1) starts 5 hosts. Filed #4106 (our label) and cross-referenced on #4046 (triage owns the #4048 script fix).
> - **F-B** filed #4105 (uac-r2). Dev-data audit #4103 (uac-r2).
> - **Adversarial review: SHIP**, no defect in 161's code.
> - Review test gaps closed: f82cb8fc5d.
> - **B (caller Read on C, P branch only) LANDED: a1b57cb407.** M5's caller-rights call on ("sprk_communications", C). Gates pass: Office 1585/0, filters 609/0, ArchTests 3331/0, leak check identical.
> - **A (add refusal) re-dispatched with a narrower trigger.** The first try refused about 30 ordinary add tests: the fake world's businessunit answer reads as "cannot be told", and the read ran on every add. Now: children team = resolved owner uses `IsSecureOwner`, no read; only a differing (copied) team calls `ResolveSecureOwnerTeamForCopyGateAsync`. The shared world defaults to "no Secure BU".
> - **PR #4112 OPEN** (head 25462c7fac; 237 behind master, merge-tree clean, no Office-path overlap). Commits: A f1a8c59fe4, #4106 e5cb66f53b, F2 tidy-ups 25462c7fac. uac-r2 ACCEPTED; adversarial review SHIP; code-review and adr-check clean; all gates pass. Also filed #4109 (the add-in retry hint for non-retryable OFFICE_014). The PR body answers uac-r2's OFFICE_014 nit.
> - **Next:** when woken, read CI (Tier 1 ArchTests + Tier 2 annotations); ask the owner for the merge go; on merge mark 161 done; send the SHA to uac-r2 for the next candidate; then start task 162 (#4105, owner go 2026-12-11, POML committed bcaaffbee0).
> - **Owner said (2026-12-11): include #4106 in 161's PR.** Queued to the implementer after A's gates: convert OfficeHostEmailFilingDecisionSmokeTests to the shared host, in its own commit with "fixes #4106".
> - A committed: f1a8c59fe4 (gates running).
> - **Owner said (2026-12-11): include #4106 in 161's PR.** Queued to the implementer after A's gates: convert OfficeHostEmailFilingDecisionSmokeTests to the shared host, in its own commit with "fixes #4106".
> - A committed: f1a8c59fe4 (gates running).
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
- **Live:** candidate 78 (master `a8eaba0ae6`, LIVE 2026-12-11 17:51Z; uac-r2 GATE PASS: 0 5xx, jobs normal). It includes #3987 (task 155). Our signed-in probe gave /healthz 200 and /api/office/search/matter-types 200. #4112 (161) is not in it.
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
