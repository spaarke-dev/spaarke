# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-17 evening (uac-r2). **LIVE 91 60a033bfa1** (GATE PASS). Rollback = 90.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner question (open)** | None here. Pending elsewhere: ACME access-marker re-lock from 5bb8c0d819 (owner go in provisioning-r1). |
| **NEXT ACTION** | Wait on: provisioning ACME re-lock counts; IP 063a/063b and the dateless-create slice (two passes each); the IP module PR (full review). Build 92 when asked: 884d3aa147 + master. |

## Live: build 91
60a033bfa1 = 884d3aa147 + master 126bbf399b. GATE PASS 2026-12-16 (started 16:08:56Z). Rollback 90 (C:/wtdep90). Worktree C:\wtdep91.

## Queued for build 92
#4381 (411c-4) 5c5a18eed4; #4380 (onboarding 4a) 01c71f12e5; #4387 (412-ip) 352e4e860d; #4392 (IP Action base-date check) 9b1ac1975b; plus anything merged since. Scripts only: #4391 b8d0609a2f, #4393 5bb8c0d819. Miss-sweep switches stay OFF until the owner's go here, after 92 is live.

## Reviews (state 2026-12-17 evening; details in notes/decisions.md)
- IP 062: AGREE at 6dfdafada9. Module-merge conditions: #4392 first (DONE, 9b1ac1975b; IP sync 68ed096f5e verified); column + seed (NONE for EP-PAT-UP) ship before the BFF; dateless active-create slice (owner said refuse) reviewed before merge; full module review.
- IP 063a (W3 writer): pass 1 CHANGES at 476cdc9d89 (fact-source LastPaid; 2b trust rules in the read model; IL pins; nextrenewaldate writer-only; provenance-only creator column; U1/U2 tests). Next: scoped check of the fix, then pass 2 with 063b (user paths + role Create removal on ip-r1/task-063-roles).
- IP 063 design: AGREE with conditions; renewal Tasks are the engine's; basis facts user-editable, never written by W3.
- rules #4392: merged 9b1ac1975b (= AGREE head 2c915e23fc), queued for build 92.
- contracts-r2 030/011: AGREE at 7b8aa47543 (external callers refused). Master merge = their owner.
- ACME 1.4.0.1: COMPLETE (O-6 restored, H13 passed). Access-marker lock still OFF on ACME: #4391 (IP tables) and #4393 (managed p1) merged; re-lock from 5bb8c0d819 needs the owner go in provisioning; then review its -Verify counts. #4228 widened (ship the lock in the release).
- 412-ip / #4380 / 411c-4: AGREE, merged, queued. ai-consolidation FR-10 chat check not yet exercised.
- Worktree C:/wtam (branch fix/access-marker-p1-managed, merged) is removable via Remove-WorktreeSafe.

## Gate baseline noise
SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old/new process ~20 s.

## Deploy procedure
BEFORE notices (11) → remove publish, t0 to scratchpad t90.txt → background `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (from C:\wtdep90, node on PATH) → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE (11) → background sleep 1700 + `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare baseline → GATE (12) → record.

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108 (pipe uds:\\.\pipe\LOCAL\cc-msg-496538c083b82f3e39377069f267f6db), field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3 (pipe uds:\\.\pipe\LOCAL\cc-msg-894ae1725b2ea4b24ba2a82eb406db26), intake local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f (pipe uds:\\.\pipe\LOCAL\cc-msg-9d0db3fb2da0841bde650c8f70da7785), messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, bff-performance local_64365049-ca0c-41ec-804a-61cfb9d97842, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. Others: ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d.

## Older owner items (unchanged)
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271.

## Worktrees
C:/wtdep90 (candidate), C:/wtdep89 (live), C:/wtdep88 (rollback), C:/wt4311 and C:/wt4311b (both merged; removable via Remove-WorktreeSafe). C:/wtdep83–87, C:/wtrole84 removable.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; peers' worktrees C:\wt\ip037, C:\wt\ip061, C:\wt156, C:\wt3880, C:\wt4331.
