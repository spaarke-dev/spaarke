# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-12 ~02:45Z (uac-r2, context-handoff). LIVE 79 b2414faad9 (GATE PASS 02:16Z). OWNER QUESTIONS OPEN: (1) build go for candidate 80; (2) #4183 deleted-parent rule (code fix "confirmed-deleted parent = no parent", recommended, vs clean 5 dev rows). 1.3.9.0 RELEASE-WINDOW HOLD on SpaarkeMaster/roles/role-config merges until provisioning-r1 says the publish is done.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF **b2414faad9 (candidate 79)**, t0 01:21:25Z, started 01:45:36Z, GATE PASS 02:16Z (scratchpad gate79.log). Rollback = 78 a8eaba0ae6 (C:/wtdep78p). |
| **Candidate 80 (next, owner build go needed)** | Cut from current origin/master (43+ commits past 79): intake #4120 (b5c06972fc) + #4162 (6d4215e498, merged), consolidation #4148/#4145/#4146?, field-mapping #4152/#4151, maybe messaging #4181 (ACS removal, accepted, if merged). Notices also to bff-performance-r1 e7d45967. BEFORE notice: include messaging-r4's ACS dead-letter note if #4181 is in. |
| **NEXT ACTION** | Wait for agent results: (a) #4179 implementer (C:/wtqdv, branch fix/query-dataverse-node-caller-identity; commits 5a7572694b + ea9550e1e3; now removing LookupUserMembership's userId fallback) → then TWO Opus adversarial passes → push + PR (neutral wording, see private-querydataverse-node file); (b) IP 038 design pass 2 (C:/wt/ip038 4ab90fd248). QUEUED: word-add-in 162 PR #4186 pass 1 (f692d5faeb) → pass 2. |

## Agents running
- #4179 implementer (Opus): LookupUserMembership fallback removal; then report SHA.
- #4179 pass 1 (Opus, C:/wtqdv 159cd3ed1a). word-add-in 162 PR #4186 pass 1 = FIX sent (F1 pointer hop, F4 reclaim delete); pass 2 on the fix head. IP 038 design pass 2 = FIX sent (scoped check owed on the revised head).

## Gates in flight (rulings in decisions.md 2026-12-12)
- **Rules (all access reviews COMPLETE; merges under hold + owner go):** 409a (5c66134a4a), 413a-3 (f58beece1e), 418 (f9ed9bb1e0), 413a-2b. 700/701 binding conditions recorded (Org-depth census exception per privilege; 701 smoke with a user holding neither admin role).
- **IP:** 037b2b pass 1 FIX sent (forgeable run key F4, silent re-read F2, seam tests F3) → pass 2 on whole slice incl. e80ef55134. 038: option C accepted; pass 2 running. Q6 = owner (in IP session). Q7 go-live condition.
- **#4173 (1.3.9.0):** refreshed head 0c8373a242 ACCEPTED. Merge + publish = owner go in provisioning's session. Then re-raise NOTIFICATIONOUTBOX-4168 gap with #4178.
- **#4178/#4168:** accepted; merge after window. #4176 (lower live Core User outbox Read per env, owner go). #4177 follow-up.
- **Messaging #4181:** ACS removal ACCEPTED (scoped). Rides candidate after merge; messaging task 031 (delete dev ACS) in their session.
- **word-add-in 162 #4186:** two passes queued.
- **intake #4120:** OK; K1 drop-withheld fix (scoped check if sent).

## Issues filed this session
- #4179 QueryDataverse node identity (uac-r2 fixing).
- #4182 secure-child-reconciliation one-off DI failure at start (filed, not ours to fix now).
- #4183 assigned-access "failed": (1) dev schema gap `_sprk_pairedsystemuser_value` (resolves with 1.3.9.0 import); (2) deleted parent leaves 5 WAs' flags unreadable — OWNER QUESTION. Worktree C:/wtaa4183 (branch fix/assigned-access-era-400, unchanged) waits on the answer.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, doc-twins 31d5d378, rules-engine d24ab78c, messaging-r4 8e5ba0a4, bff-performance-r1 e7d45967.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Known gate noise:** SECURE-CENSUS principals b8da… and bc067eb1; sprk_externalrecordaccesses 400 (#4183); assigned-access-reconciliation 6/6 + census 2/2 "failed"; daily drift faults #2325/#2621/#2850.
- **Gate procedure:** start79.ps1 pattern (sed t0) for "Application started"; then background `sleep 1700; gate-now.ps1 <startISO>; gate74-extra.ps1 <startISO>`.

## Worktrees
C:/wtdep79 = live (keep); C:/wtdep78p = rollback (keep); C:/wtdep77 can go (owner go); C:/wtdep76 can go (owner go); C:/wtqdv = #4179 fix; C:/wtaa4183 = #4183 (empty).

## Leave alone
- untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
