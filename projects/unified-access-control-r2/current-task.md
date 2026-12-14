# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (none exist under the new account).

> **Last Updated**: 2026-12-13 late (uac-r2). **LIVE 83 d05d1c3e10 (contracts-r2 + master 432693bf2f), GATE PASS** (started 21:14:03Z, gate to 21:46Z). Rollback = 82 6f3618bc63 (C:/wtdep82). **Candidate 84 = d9ca29afae** (contracts-r2 + master 263989db3a: #4261, #4263, #4268 407a, #4271), owner go given ("Yes include and then proceed build 84"); build and tests running in C:/wtdep84 (log: scratchpad c84-test.log, trx in scratchpad c84trx). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`.
>
> **New-account environment:**
> - az: device-code sign-in with `--tenant a221a95e-…`, `core.enable_broker_on_windows=false`, default subscription 484bc857 (dev).
> - Node: prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.
> - pac is signed in (owner). Never change Entra consent.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes). Don't merge other sessions' PRs. |
| **Live** | 83 d05d1c3e10. Rollback 82 (C:/wtdep82). C:/wtdep81 and older, and C:/wtrole84 (role script worktree), can go (Remove-WorktreeSafe). |
| **NEXT ACTION** | When the c84 build/test background job finishes: read c84-test.log; re-run failed classes alone; BEFORE notices (12 sessions incl. contracts via specialist-legal-agents) → remove publish, t0, Deploy-BffApi.ps1 from C:/wtdep84 in background → find "Application started" after t0 → LIVE notices → background Start-Sleep 1700 + gate → compare 7 days → GATE notices. Tell consolidation-r1 the SHA (it asked) and that the Console deploy is the owner's call. |

## Done today on DEV (owner go in this session)
- NOTIFICATIONOUTBOX-4177 applied (Basic User Read Basic on sprk_notificationoutbox); NOTIFICATIONOUTBOX-4168 removed (Core User Create/Write/Delete/Append/AppendTo/Share). -Verify PASS. Rollback: `Set-FeatureRolePrivileges.ps1 -Restore -Gap NOTIFICATIONOUTBOX-4168 -Apply`. 10 pre-existing depth drifts → #4276.

## Open owner questions
1. ACME B (DocumentContainerMigration -Verify): blocked on a token.
2. Pairing column on dev (#4183 cause 1) and deleting 5 orphan dev work assignments (#4187).
3. Console deploy for #4271 (consolidation-r1 asks the owner who runs it).

## Reviews in flight
- **IP 037b2c** (completion by a non-starter, C:\wt\ip037): pass 1 FIX (F1-1 confirm fault/mismatch must refuse with nothing written; F2-1 never shrink the member list; F4-1 completer via progress). Awaiting fix head → pass 2.
- **rules 407b** (email draft): design rulings D2–D4 plus the External marker ruling given; code later → two passes.
- **word-add-in 156** (email doc re-file moves C): plan rulings given; code later → two passes.
- **rules notice groups**: new task later → two passes.
- **onboarding 063**: census waiver accepted; createdby + modifiedby checks on the claim required.
- Accepted today: #4220, #4240/#4261, #3971/#4263, 407a/#4268, IP 061, IP 038a fallout, #4271 (BFF part).

## Issues this session
#4233, #4234, #4247, #4259, #4260, #4269 (Graph HTML 503 → Kiota exception), #4276 (dev role depth drift).

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5…, specialist-legal-agents (runs contracts-r2) local_4b9e6f54…, mcp-r2 local_78d748ef…, field-mapping local_ea19e2cc…, word-add-in local_d857e298…, intake-pipeline local_2df7a54d…, ai-consolidation local_f1dc2d00…, rules-engine local_4d54f7e0…, messaging-r4 local_200a8a1d…, bff-performance local_64365049…, ontology local_b4304758…. **GATE only:** provisioning local_c07833dc…. Also data-onboarding local_88c89de6… (peer, not on the deploy list).
- **Known gate noise:** SECURE-CENSUS (25 per run); /healthz/catalog 503 signal-reevaluation until the 2026-12-14 02:30Z nightly (ontology confirms); ai-catalog Degraded (contracts-r2's 4 unseeded consumer rows); start-up Polly timeout; Organization.svc 500; externalrecordaccesses 400 (#4183).

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib's RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; C:\wt\ip037, C:\wt\ip061, C:\wt156 (peers' worktrees; read-only).
