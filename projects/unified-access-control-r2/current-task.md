# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md` (every 2026-12-09 ruling is there).
> - Private details only in `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (the run-table gap is in `private-access-gaps.md`).

> **Last Updated**: 2026-12-09 ~21:05Z (uac-r2; candidate 70 LIVE; run-table privilege fix in review).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers' PRs and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents at once; Opus for authorization work; two adversarial passes for auth or security work. |
| **Live** | Dev BFF **b929f9c416 (candidate 70)**, GATE PASS ~20:55Z. Rollback = 87838be08e (C:/wtdep69). Every failure seen predates 70 (assigned-access undecidable flags; membership sync IP faults until #3979; the census demo accounts, accepted). |
| **Active 1** | **Run-table privilege fix** (uac-r2 owns; gap reported by specialist-legal-agents). Worktree `C:/wtrun`, branch `fix/playbook-run-app-only-read`, commit **89ff9c0f4e**: removes 4 Read grants (Basic/Core User on sprk_playbookrun/sprk_playbooknoderun), guard `PlaybookRunRoleGuardTests`, script `scripts/Remove-PlaybookRunEndUserPrivileges.ps1`. NOT pushed. Two Opus reviews: the script review is DONE (F3 platform-member check, F2 Entra group teams, K no names in evidence); the implementer is fixing them now. The completeness review is still RUNNING. |
| **Next action** | 1. When the implementer reports: check its fix commit. 2. When the completeness review reports: fix its findings. 3. Push, open the PR (neutral title "align playbook run table privileges with app-only access"), and ask the owner for (a) the merge go and (b) the dev apply go: the script dry run, then `-Apply`. 4. Tell specialist-legal-agents when it's live on dev (their 021 storage waits on it). |
| **Next candidate 71** | master now has #4004 (9ad51dddfe, ebilling roll-up), and once merged #4008 (intake CORS; the Console bundle auto-publishes, so expect intake 400s until 71) and #4009 (#3933). **Needs the owner's deploy go in THIS session** (ebilling's relayed go doesn't count). Tell intake-r1 and ebilling when 71 is LIVE. |

## Gates in flight (peers)
- **rules-engine:** 402 + 403 fixes accepted (fe1113de5a). Deploy precondition: `sprk_sourceaction` must be live before any build with it. Q-403-2 (filing under the Task) comes back to me.
- **IP module:** C1 accepted. The search question (an M+F document must not reach a caller with Read on M only) is being answered on `ip-r1/task-030-search`; check that diff. The branch can't reach master before 046.
- **data-onboarding 048:** answers sent (a/b/c agreed; d conditional). Their diff → my check + one Opus pass.
- **word-add-in #3987:** 155g OK at head 8eaeff585f.
- **messaging-r4 005:** PASS; their PR is opening.
- **#4009 (#3933):** OK. **ebilling #4004:** merged. **theme-r3 065:** access OK; their secure-child smoke test is due.
- **Identity.Web GHSA-699m:** fixed in 4.16.1 (#4006); the bump needs owner review plus the auth checks.

## Owner questions open
- Candidate 71 deploy go (once built).
- Run-table fix: PR merge go, then the dev apply go.
- #3979 merge; delete the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents-r1, mcp-r2, field-mapping-r1, word-add-in-r1, intake-pipeline-r1, ebilling-r1, consolidation, bff-performance-r1, doc-twins-3093.
- **GATE only:** provisioning-r1.
- ontology-r1 is not live; skip it. Don't send to code-reuse-r1.
- Gate script: scratchpad `gate-now.ps1 <t0>`.

## Leave alone
- the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml.
