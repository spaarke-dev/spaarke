# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-12 ~14:15Z (uac-r2, context-handoff). LIVE 79 b2414faad9 (unchanged). **Owner GO for candidate 80 (8599517c8b) given in this session.** First deploy attempt 13:58Z FAILED in the widget build before upload (a node_modules file zero-filled by the 13:52Z unclean shutdown). Shared .git/config was zero-filled too: REBUILT on owner go 14:01Z (working copy .git/config.good-2026-12-12; zeroed copy deleted per owner); all sessions told. NEXT: clear zero-filled files in C:/wtdep80 (widget node_modules), re-run the deploy, LIVE, gate.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF b2414faad9 (79), GATE PASS 02:16Z. Rollback = 78 a8eaba0ae6 (C:/wtdep78p). |
| **Candidate 80** | master **8599517c8b** in C:/wtdep80 (57+ commits past 79). Contains #4120 #4162 #4145 #4146 #4148 #4160 #4152 #4151 #4166 #4181 #4173(source). Edge check: no new Dataverse names vs 79. Config check: only ACS settings removed. Background build/test (task b3e35rf88): logs in scratchpad build80.log, arch80b.log/arch80.log, unit80.log (exit lines appended). Re-run starvation failures by class. Then ask the owner for the DEPLOY go for 8599517c8b. BEFORE notice: include messaging-r4's ACS dead-letter note; notice list incl. bff-performance-r1. |
| **NEXT ACTION** | Owner go for 80 given. Read the wtdep80 zero-file scan (task bhj6o5vwg), delete zeroed widget node_modules in C:/wtdep80/src/client/widgets/*/node_modules, re-run Deploy-BffApi.ps1 (BEFORE notices already sent 13:58Z), then start80.ps1, LIVE notices, gate. Restart #4177 pass 1 (interrupted by the shutdown). Tell bff-performance-r1: invalid reflog entry ff008d7b51 on work/bff-performance-r1. |

## Open owner questions (ask together with the 80 result)
1. **Deploy go for candidate 80 (8599517c8b).**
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
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, doc-twins 31d5d378, rules-engine d24ab78c, messaging-r4 8e5ba0a4, bff-performance-r1 e7d45967.
- **GATE only:** provisioning-r1 5ce4ec98. **Others:** IP 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Known gate noise:** SECURE-CENSUS principals b8da… and bc067eb1; sprk_externalrecordaccesses 400 (#4183); assigned-access 6/6 + census 2/2 "failed"; daily drift #2325/#2621/#2850.
- **Deploy/gate procedure:** rm -rf publish; t0; `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev > scratchpad/deploy80.log` (background); check Package/4 hashes/health; start80.ps1 (copy start79.ps1, sed t0) for "Application started"; LIVE notices; background `sleep 1700; gate-now.ps1 <startISO>; gate74-extra.ps1 <startISO>`; GATE notices.

## Worktrees
C:/wtdep80 = candidate 80; C:/wtdep79 = live (keep); C:/wtdep78p = rollback (keep); C:/wtdep77, C:/wtdep76 can go (owner go); C:/wtqdv = #4179; C:/wtaa4183 = unused now (can remove via Remove-WorktreeSafe).

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib's RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted.
