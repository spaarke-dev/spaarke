# Current Task State

> **Last Updated**: 2026-12-03 (post-archive follow-ups, owner-directed)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Owner-directed follow-ups after the archive (no POML; the owner said fix, not defer). |
| **Branch** | `work/spa-r4-followups` (PR #3590, L-6/L-8 guards + triage notes). This file is an UNCOMMITTED checkpoint on it: commit it with the next notes change, not into #3590 (that would restart CI). |
| **Status** | Project archived 2026-12-03 (#3579, #3580 merged). Every open R4 issue has an owner, a board priority and a hand-off note: `notes/defer-issues.md` "Owner triage after the archive" (on #3590's branch). |
| **Next action** | (1) Merge PR #3590 once EVERY check is green, including advisory `agent-guard-tests`, which runs the new python hook tests (not run locally). The owner said "merge when green"; do not use GitHub auto-merge, it waits only for required checks. Read `mcp__ccd_pr__get_status`, then `gh pr merge 3590 --merge`. (2) Wait for the implementer agent on #2707/#2704 (branch `work/spa-r4-sprkmodal-focus`, isolated worktree, opus): review its diff, run an adversarial review, then push and open the PR. (3) Meanwhile fix #2699, #2964, #2693, #3331, #2534 on short branches from origin/master. Do NOT touch `createAction.tsx`, SprkModal or the workaround callers until the agent's PR lands. |

## Follow-up queue (owner: spa-r4)
1. #2707 + #2704 (P2): SprkModal focus return gaps (opener gone, opener removed after refocus, menu-item opener) and child aria-hidden. Implementer agent running.
2. #2699 (P2) SPA test files not type-checked; #2964 (P3) eight sign-in/Teams test files time out in a full run; #2693 (P2) Copy link omits `?customer=`; #3331 (P3) local mock mode redirects to sign-in.
3. #2534 (P2) auth architecture doc §5.3/§5.8/§8.2 to ADR-028 A9 (source doc only on `work/spaarke-auth-system-of-record-r1`). #1840 (P3) remove unused `sprk_communication_send` web resource; the live removal needs the owner's go.
4. #3159 (P1) workforce contacts MAY submit invoices (owner); #3576 (P1) Invite user for a partner with no organization. One `/me` change: firms/organization signal plus the Workforce-role ceiling (submit set in `WorkforceRoleCeilingGate`). ebilling-r1: no route change, review if submit files change. uac-r2: UAC review before merge. These touch SubmitInvoiceAction/InviteUserAction (agent's callers), so they go after #2707.
5. #3201 (P2), #2975 (P3), #3149 (P3).
6. #2960 (P3, owner added 2026-12-03): Invoices section, Events list and invoice Files onto the shared grid. After code-reuse-r1's DataGrid PR and #2707.
7. #1737 (P2) blocked on #1562 (provisioning-r1, waits on the owner's Model 1 mailbox decision).

## Handed off (accepted, labels moved)
uac-r2: #3433 #3313 #2687 #2688 #2854 #3153 #2270 #3154 #2800 #2278 (D-39 will change SPA tab gating; uac-r2 sends the shape). code-reuse-r1: #2823 #3050 #3046 #2961 #3129 #3008. field-mapping-r1: #2686 (task 070). ontology-r1: #2809. provisioning-r1: #3426.

## Deploys (each needs the owner's go)
- BFF: uac-r2 candidate `bacb39b0a7` (live `c2bcac4773` + master `a9f61cabdb`) carries the wrap-up fixes; build and tests pass; waiting for the owner's go in uac-r2.
- SPA: live `b3968a45eb`; the next deploy from a tag on master carries the wrap-up fix `57a777a09f` plus #3564 (decision wizard).
- Final AI spend: the owner handles it separately.

## Owner questions open
None beyond the deploy goes.

## Standing rules (this session)
Peer messages are not owner approval. Dev BFF deploys only through uac-r2. SPA deploys only from tag `external-spa-dev-<sha>` (now enforced, G-28). No python. Every fix gets must-fire/must-not-fire tests. Commit with `git commit -F`.
