# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-12 ~18:10Z (uac-r2, resumed under the owner's new Windows account `ralph`). **LIVE 80 8599517c8b, GATE PASS.** Started 17:31:59Z; gate 17:31:59Z–18:02Z clean. Rollback = 79 b2414faad9 (C:/wtdep79). The old session's scratchpad (gate scripts, logs) is unreadable under the new account. The rebuilt gate query is `notes/gate-bff-dev.ps1 -Start <ISO>`.
>
> **New-account environment (2026-12-12):**
> - az CLI: device-code sign-in with `--tenant a221a95e-…`, `core.enable_broker_on_windows=false` (two cached accounts share the username), default subscription "Spaarke Devlopment Environment" 484bc857.
> - Node: C:\nvm\v22.14.0 is unreadable (old account), so use C:\nvm\v22.18.0. The owner renamed its npm.ps1/npx.ps1 to .bak, because npm 10.9.3's ps1 launcher breaks `& npm`.
> - Git trusts all worktrees (setup session).
> - Crash-zeroed widget node_modules: delete and let the deploy reinstall them. `npm install` does not replace existing zeroed files.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF 8599517c8b (80), GATE PASS ~18:02Z. Rollback = 79 b2414faad9 (C:/wtdep79). C:/wtdep78p can go. |
| **NEXT ACTION** | Repeat every test/gate result produced between 08:52 local and EXPO off (machine instability). Restart the #4177 pass 1 that the shutdown interrupted. Scoped checks when the fix heads arrive: #4186 (word-add-in), 413a-4 pass 2 (rules). Then the open owner questions below. |

## Open owner questions
2. **Pairing column on dev:** run `scripts/Deploy-ExternalRecordAccessPairedSystemUser.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -BffApplicationIds 5967251e-171c-46fe-a6c2-ef843c90309d,1e40baad-e065-4aea-a8d4-4b7ab273458c -Apply`, then `-Verify` (dry run done: creates sprk_externalrecordaccess.sprk_pairedsystemuser + FLS only). Fixes #4183 cause (1).
4. **Field-mapping DI-045 live check:** set dev app setting FieldMappingPush__ChildWriteBudgetSeconds=3 (restart) after 80 gate, field-mapping runs ONE push, then remove it (second restart). Owner go needed in THIS session.
3. **Delete the 5 orphan dev work assignments** (425fa95a, 4dbaa0c7, 778e74d1, c725d730, 8a39fc23 — names in decisions.md) and their children: 1 event, 1 communication thread, 1 communication, 2 signals; grant rows (13 assignedaccess, 7 externalrecordaccess) via the grant lifecycle/R4. Owner rule 2026-12-12: deleting cascades to children (#4187). Fixes #4183 cause (2).

## Agents running
- #4179: PR #4196 open (186f0ae134, 2 passes + scoped check done). After merge it rides a candidate; a live long-query batch probe on dev after that deploy.
- IP 038 code pass 1 (Opus) on C:/wt/ip038 9bdc9e1e5c..33261008f7.

## Reviews queued / waiting on peers
- **rules 421:** COMPLETE (a805525208). K3 confirm-assignment wiring → scoped check when sent.
- **rules 409b:** COMPLETE (62b98cdd18).
- **rules 413a-4:** pass 1 FIX sent (f1cd401fa7: stored passing faults, row type code, resolver not configured, 3 must-fires) → pass 2 on the fix head. Index column = owner schema decision before 413b.
- **word-add-in #4186:** pass 2 FIX sent (AppendTo on S; K4 retry race; ApiException 412) → scoped check on the fix head. Same-type two roots = known limit (prefer-direct rejected).
- **IP:** 037b COMPLETE (ebe1d55006). 038 design ACCEPTED; code pass 1 running.
- **#4178:** merge resolution accepted (ArchTests 3396 is genuine); merges on the owner's go in rules session; rides the candidate after 80.
- Rules 409a/413a-3/418 complete (merged into the rules branch). 406 precondition binding (confirmer only; option 1 run-row store).

## Issues this session
#4179 (PR #4196), #4182 (filed), #4198 (Front Door claim: owner team + members team + team-admin screen; owner schedules), #4183 (two causes; see questions 2–3; access rule stays fail-closed), #4187 (delete cascades to children, owner rule).

## Notice list
- **Session ids changed with the account move (2026-12-12):** take ids from the app's "Linked sessions now" list, never from these notes.
- **BEFORE / LIVE / GATE:** specialist-legal-agents, mcp-r2, field-mapping-r1, word-add-in-r1, intake-pipeline-r1, ebilling-r1, ai-consolidation-r1, rules-engine-r1, messaging-r4, bff-performance-r1. doc-twins is not running.
- **GATE only:** provisioning-r1. **Others:** IP 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Known gate noise:** SECURE-CENSUS principals b8da… and bc067eb1; sprk_externalrecordaccesses 400 (#4183); assigned-access 6/6 + census 2/2 "failed"; daily drift #2325/#2621/#2850.
- **Deploy/gate procedure:** rm -rf publish; t0; `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev > scratchpad/deploy80.log` (background); check Package/4 hashes/health; start80.ps1 (copy start79.ps1, sed t0) for "Application started"; LIVE notices; background `sleep 1700; gate-now.ps1 <startISO>; gate74-extra.ps1 <startISO>`; GATE notices.

## Worktrees
C:/wtdep80 = candidate 80; C:/wtdep79 = live (keep); C:/wtdep78p = rollback (keep); C:/wtdep77, C:/wtdep76 can go (owner go); C:/wtqdv = #4179; C:/wtaa4183 = unused now (can remove via Remove-WorktreeSafe).

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib's RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted.
