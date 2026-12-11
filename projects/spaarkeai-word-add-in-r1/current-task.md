# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives and gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log and `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 162 (#4105), FULL, opus @ high, directional — started 2026-12-11 on the owner's "Yes start".** POML `tasks/162-copy-of-secure-canonical-placement.poml`. Worktree `C:\wt162`, branch `task/wai-162-copy-secure-canonical` from origin/master 93d0b2e7e6 (contains #4112). Not pushed.
> - **Done:** map + plan (`C:\wt162\projects\spaarkeai-word-add-in-r1\notes\162-notes.md`); commit `5b11f4934e` in C:\wt162 = `Services/Documents/SpeQuickXorHash.cs` + `tests/unit/domain/Documents/SpeQuickXorHashTests.cs` (70 rclone vectors, 70/70 pass). DEV read-only count: 0 active copy rows. Filed #4157 (ISS-049, Compose copy link, label spaarkeai-compose-r7, board Type=Bug).
> - **uac-r2 ACCEPTED the plan with 3 changes:**
>   1. Caller WITHOUT Read on a matching canonical (asked as the caller, M5): treat as NO canonical: independent document, container it would otherwise get, never link `sprk_canonicaldocument`, same answer shape as a non-copy. Undecided = M5's retryable refusal naming nothing. The same rule applies to the post-upload detector (today it links app-only with no caller check, so fix it here and add a test).
>   2. The fallback deletion of our own unreferenced upload uses the driveItem `permanentDelete` (new step-4 guard AND the existing V-fix 3 refusal). Verify on a DEV SPE container with a test item first; if it fails, recycle-bin delete + purge of that item, log ids/codes only, raise an alert. Never permanently delete anything but this request's own upload.
>   3. Must-fire tests: secure canonical + Read + non-secure pick; secure canonical + no Read → independent, no link; C and canonical disagree → OFFICE_014; the detector never links to an unreadable canonical; permanent delete only on the request's own item.
> - **uac-r2 CONFIRMED (2026-12-11):** option (a) stands; their must-fire 1 was misstated. Read + verified secure container → placed (a), Secure-owned, 202 (add a must-fire for it); Read + not verifiable (no drive / no secure claimant / C disagrees) → OFFICE_014, not retryable, nothing written. Permanent delete waits on the owner's go; until then recycle-bin delete + ids-and-codes alert.
> - **BUILT (2026-12-11):** C:\wt162 commits da5dbaed52, dcc4de0780, 700e2766c3, ee2fd45f10, c3421a49f9, 9836db78b1 on top of 5b11f4934e; 13 files; merge-tree with origin/master clean. Agent gates: build 0/0; Office filter 1611 passed / 0 failed / 7 skipped; ArchTests 3412/0; hash 70/70; leak IDENTICAL; host budget PASS; format clean except a pre-existing imports-order finding in `OfficeDocumentPersistence.cs` (on master). Deviations listed in `notes/162-notes.md`. Publish size +0.0238 MB vs fresh master 93d0b2e7e6 (C:\wt162m removed). **My adversarial pass (opus) found 10 F-class items** (pointer check before the app-only placement; robust non-cancellable removal plus a not-removed alert; deterministic canonical order; pre-upload fault fails closed; rule-4 skip removed; hash re-read before the permanent delete; extra reference columns; post-upload undecided test; ArchTest Graph hop; small cleanups). **Fix round 1 sent to the implementer agent (resumed).** **uac-r2 RULED:** K1 = option (b) minimal: every PassedThrough/Unsupported create with no target record runs the caller token exchange first and unconditionally; a failure gives the retryable refusal whether or not the bytes match (tests: fails+no match, fails+match, same body). K2 split: canonical decided non-secure + rights undecided → save unlinked, default container, log code; canonical secure status undecided → retryable refusal; secure + undecided → refusal; no Read → unlinked. Both added to the agent's fix round. Next: fix report → re-check the fix diff → push + PR → uac-r2's two passes.
> - **Implementer agent (opus) DISPATCHED** in C:\wt162 with the full rule set and the closed test list; awaiting its report. Do not edit C:\wt162 while it runs.
> - Agent stopped once, before any code: uac-r2's `OfficeCopyOfCanonicalOwnershipTests.ACopyOfASecureCanonical_IsCreatedOwnedByTheSecureTeam_AndLinked` asserted the #4105 misplacement. **uac-r2 APPROVED (2026-12-11):** amend it (real hash + a secure record claiming `b!doc-drive`, assert the upload lands there, rename after the behaviour); keep its old world as a separate must-fire refusal test (OFFICE_014, upload deleted, no row); opt-in real-hash switch on `OfficeVersionSaveWorld` (off by default); hash-glitch rule (pre-upload accepted, post-upload finds none → keep the secure container and owner, link nothing, log id + code, test it). The agent was resumed with these.
> - **DEV delete test DONE (owner go 2026-12-11 "Yes test it"):** via the BFF SPE admin endpoints (same BFF identity as SpeFileStore), config Spaarke PAYGO 1, secure gate-test container zz-175-gate-M1. Upload 201 → normal DELETE 204 → item LISTED in the container recycle bin (restorable) → purge of that one recycle-bin id 200 verified → gone (recycle bin re-list clean, item read 404). NOT proven: the driveItem `permanentDelete` action (no deployed endpoint calls it). **uac-r2 APPROVED** SpeFileStore `PermanentDeleteAsync` (driveItem permanentDelete) with conditions: ids only from this request's upload; re-check unreferenced right before (fault = no delete); container ownership guard as for other writes; any failure → recycle-bin delete + alert (ids/codes only); ArchTest pinning callers to the 162 path (must-fire/must-not-fire); tests (referenced never deleted, fallback, request cannot name the item); live DEV check only after deploy with the owner's go, confirm gone from drive + recycle bin. No purge-by-recycle-bin in the save path. Sent to the implementer agent. Record this in `notes/162-notes.md` once the agent is done.
> - **Next:** once uac-r2 answers: tests first (new `tests/integration/data-mutation/OfficeVersionSave/OfficeCopyOfSecureCanonicalPlacementTests.cs`, shared host), then a ContentDedupDetector bytes-identity method, the hoisted stamp, the pre-upload owner question with the canonical, caller Read, the container check through `ResolveOwningRecordAsync`, the post-upload guard, and `SpeFileStore` permanentDelete. Two uac-r2 review passes before the PR.

> **TASK 161 ✅ MERGED.** PR [#4112](https://github.com/spaarke-dev/spaarke/pull/4112) merged 2026-12-11T19:31:47Z as merge commit `b2414faad9` (head 25462c7fac), on the owner's "yes merge".
> - What it does (ISS-048, #3988, option P from uac-r2): on the Office save's pick path, a secure-owned document is stored in its communication's secure container (the filing stays as picked); refusals before any write; caller Read on C; attachment adds accept the secure container and refuse a mismatched one; #4106 smoke class moved to the shared host.
> - CI: all green. Tier 1 ArchTests passed; every Tier 2 shard annotated "All tests passed on first run". The two advisory warnings (prettier in 3 shared UI test files, provision-environment SKILL.md length) are not from this PR.
> - Reviews: adversarial SHIP; code-review + adr-check clean; uac-r2 ACCEPTED incl. the delta re-check.
> - TASK-INDEX and POML 161 marked done; drift check clean (162/162). Notes `notes/161-notes.md` on master.
> - Filed alongside: #4103 (dev-data audit, uac-r2), #4105 (= task 162), #4109 (add-in retry hint for non-retryable OFFICE_014, ours).

## After the merge (task 161)
- **Told:** uac-r2 (merge SHA b2414faad9, for their next BFF candidate).
- **Dev deploy:** in uac-r2's next candidate, with the owner's go per SHA. After the LIVE notice, run our signed-in probe and record it.
- **WritesEnabled:** `EmailDocumentFilingAlignment__WritesEnabled=true` on dev only with a SEPARATE owner go.
- **Worktree C:\wt161:** removed with `Remove-WorktreeSafe.ps1`; the branch stays (never delete).

## NEXT ACTIONS

1. **#4105: task 162, ACTIVE** (see top).
2. **#3880 (Message Attachment source type):** needs the owner's go first.
   - It rebases onto messaging-r4's 002–005 PR (which merges first): route the document create through `CreateFiling.CreateAsync` inside their try block, and keep the `StageEmbeddedAttachmentNarrowing` pair on the entity.
   - Pinned by `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs` (rule c).
3. **#3879 follow-up (DI-062):** `Services/Office/ReconciledEmailFiling.cs` filing through `CreateFiling`, as a new task via task-execute.

## Dev BFF
- **Live:** candidate 78 (master `a8eaba0ae6`, LIVE 2026-12-11 17:51Z; uac-r2 GATE PASS: 0 5xx, jobs normal). It includes #3987 (task 155). Our signed-in probe gave /healthz 200 and /api/office/search/matter-types 200. #4112 (161) is not in it.
- #4112 (161, b2414faad9) is in candidate 79 (re-cut at master b2414faad9; build and tests running; deploy waits for the owner's go). Not on dev yet. WritesEnabled is OFF.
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
