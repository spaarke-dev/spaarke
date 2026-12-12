# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-12 (uac-r2). LIVE 79 b2414faad9, GATE PASS 02:16Z; rollback = 78 a8eaba0ae6. OWNER QUESTION OPEN: build go for candidate 80. TODO: fix #4183 (assigned-access 400). Docketing role depth = Organization (owner, in rules session); expired outbox rows left (owner). 1.3.9.0 RELEASE-WINDOW HOLD on SpaarkeMaster/roles/role-config merges until provisioning-r1 says the publish is done.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF **a8eaba0ae6 (candidate 78)**, started 17:51:15Z, GATE PASS 18:22Z. Rollback 95f9c76302 (C:/wtdep77). |
| **Candidate 79** | **master b2414faad9** in `C:/wtdep79`. VERIFIED: Release 0/0, ArchTests 3409/3409, unit clean after starvation re-runs. Awaiting the owner deploy go. |
| **NEXT ACTION** | Waiting on the owner deploy go for 79 (b2414faad9). RUNNING: (1) the #4179 fix implementer (Opus, C:/wtqdv, branch fix/query-dataverse-node-caller-identity: QueryDataverse node impersonated as the run user, fail closed) → then two passes, PR; (2) IP 037b2b pass 1 (Opus). rules 413a-3 pass 2 = FIX sent; scoped check of the fix (+409a createdbyperson) owed. QUEUED: word-add-in 162 PR #4186 pass 1 (f692d5faeb); RUNNING: IP 038 design pass 2 (4ab90fd248); rules 418 pass 2 (b05ad65567, diff vs work/spaarke-rules-engine-r1). Pending heads: 418 (A.1 applied), 409a lone-member close (scoped), IP 038 design note, word-add-in 162 PR, #4173 refresh scoped check. 1.3.9.0 RELEASE-WINDOW HOLD on SpaarkeMaster/roles/role-config merges. Rulings log: notes/decisions.md 2026-12-12. |
| **Candidate 80 (next)** | master incl. intake #4120 (b5c06972fc; fix `fix/intake-evidence-withheld-drop` owed + scoped check), consolidation #4148 (83557829bd, accepted) + #4145 (9d06740afc, OK), field-mapping #4152 (accepted; merge waits for the owner's go in their session), maybe #4146 (065; review if access-relevant). |

## Gates in flight (rulings in decisions.md)
- **Rules:**
  - 422: closed (accepted 1984d1e836; route unmapped until the K1 token/HMAC).
  - 408/419 fix: accepted.
  - **408b part A:** pass 1 FIX sent (F1-a not-found code, F1-b chat message, F3 route test). Ruling: part B anchors only on IsEngineStamped rows. Pass 2 owed on the fix SHA.
  - **409a quick close:** pass 1 FIX sent (F1 sibling bound by createdby + source Action, F2 faults → 503 per item). Scoped check + pass 2 owed.
  - **413a-2:** registration accepted. 413a-2b (ForRulesChangeSet, restricted-content team) is coming: two passes.
- **IP:**
  - **037b1:** pass 1 FIX sent (F4-1 basis right must be in the run's family). b2 binding K1–K3. Run-id ruling = protected run token (b). b2a comes before b2b; pass 2 = b1+b2.
  - 046 live evidence; #4128/#4129.
- **word-add-in 162 (#4105):** plan accepted with changes (no-Read = no canonical, permanentDelete, tests); option (a) stands; test amendment OK. Code: two passes.
- **intake #4120:** OK; K1 drop-withheld-context-line fix + test owed (scoped check). #4155/#4156 filed.
- **field-mapping:** #4152 accepted; #4147 filed (UpdateRelatedButton PCF).
- **Consolidation:** 063g comes to me; #4146 if it's access-relevant.
- **Others pending:** onboarding 015 step 3b; intake 042 enqueue; provisioning S31 evidence.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, doc-twins 31d5d378, rules-engine d24ab78c, messaging-r4 8e5ba0a4.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Known gate noise:** the SECURE-CENSUS principals b8da… and bc067eb1; sprk_externalrecordaccesses 400; the assigned-access-reconciliation and secure-record-isolation-census "failed" runs (the same every gate).

## Worktrees
C:/wtdep79 = candidate 79 (keep); C:/wtdep78p = live (keep); C:/wtdep77 = rollback (keep); C:/wtdep76 can go (owner go to delete).

## Leave alone
- untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
