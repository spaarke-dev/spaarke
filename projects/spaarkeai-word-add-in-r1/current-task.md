# Current Task State — `spaarkeai-word-add-in-r1`

> **Format (2026-10-06):** CURRENT state only, REWRITTEN at each checkpoint. Standing directives and gotchas: project `CLAUDE.md` → "Standing directives & gotchas". History: git log and `notes/handoff-history/` (do not load on recovery).

> **ACTIVE: TASK 162 (#4105), FULL, opus @ high, directional — started 2026-12-11 on the owner's "Yes start".** POML `tasks/162-copy-of-secure-canonical-placement.poml`. Worktree `C:\wt162`, branch `task/wai-162-copy-secure-canonical` from origin/master 93d0b2e7e6 (contains #4112).
> - **Step:** 1 (map) done. Plan written to `C:\wt162\projects\spaarkeai-word-add-in-r1\notes\162-notes.md` (uncommitted) and SENT to uac-r2 for review; **no code until uac-r2 answers**.
> - **Findings:** the canonical is identified only by the uploaded item's SPE quickXorHash; Document creates are stamped with a fresh id, so only PassedThrough / Unsupported bytes can be copies. DEV read-only count: 0 active copy rows (0 misplaced).
> - **Plan:** compute quickXorHash locally before the upload (published algorithm; rclone vectors as unit tests), pre-upload owner question with the canonical, caller Read on the canonical (M5, sprk_documents), container = canonical row's drive verified by `ResolveOwningRecordAsync`, post-upload delete-and-refuse guard for a differing canonical.
> - **Open with uac-r2:** (i) Graph DELETE leaves the item in the shared container's recycle bin (existing V-fix 3 refusal too); (ii) Compose create-on-save has the same post-upload pattern (listed, not changed).
> - **Next:** on uac-r2's answer, tests first (new `tests/integration/data-mutation/OfficeVersionSave/OfficeCopyOfSecureCanonicalPlacementTests.cs`, shared host), then the fix.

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
