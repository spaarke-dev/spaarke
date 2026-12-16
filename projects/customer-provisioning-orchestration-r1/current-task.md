# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Previous state: git history of this file (last full version at `b6933e3133`), `notes/handoff-history/`.

> **Last Updated**: 2026-12-12 ~23:00Z (restarted session after the owner's account loss; new Windows user `ralph`, old transcript in `C:\Users\ralph\old-claude-backup`).
>
> **NEXT ACTION (2026-12-16 ~16:30Z):** SpaarkeMaster **1.4.0.0 PUBLISHED** (owner go 2026-12-13 here; PR #4378 merged 383e428ca1; publish run 49845174473, buildId 2026.12.16-535; latest.json = 1.4.0.0). Owner chose to ship #4379 (Procedure form button opens missing sprk_procedurespage) as a known limit. Next: plan the ACME 1.4.0.0 import (stage-and-upgrade; release step 6a since Core User loses 6 outbox privileges), send the plan to uac-r2, then ask the owner. After the import: lock -Verify (p1 FAIL known until #4228), O-6 re-apply (owner go), #4013/#4025/feature-role -Verify against spaarkemaster-1.4.0.0.json. When 1.4.0.0 is on every H7b stamp, tell ip-module-r1 (clears the IP branch). ACME lock DONE 2026-12-13 (uac-r2 accepted; p1 known). Report B on hold (owner). Dev BFF baseline: build 90 573d0f6953; any ACME BFF from 90 needs Set-AccessInheritanceSchema.ps1 -Apply on ACME first (#4311).

## 🎯 Quick Recovery

| Field | Value |
|---|---|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05); close dev→stamp parity gaps; #4203 item 2 design. |
| **Session** | Desktop session, worktree here, branch `work/customer-provisioning-orchestration-r1`. **2 local commits NOT pushed**: `b6933e3133` (#4203 conditions), `d3763f12cc` (run daab17b3 report); plus this checkpoint. Branch is far behind master (~3175). |
| **Machine notes (new account)** | az signed in as ralph.schroeder@spaarke.com. Installed 2026-12-12: pac 2.17.1 (dotnet global tool, `%USERPROFILE%\.dotnet\tools` — add to PATH), powershell-yaml 0.4.12. Dataverse MCP not working: use Web API with az tokens. Old account's temp/scratch dirs are not readable. |
| **Master scripts** | This branch lacks the #4013/#4025 scripts, the 1.3.9.0 expectations, the new billing-admin flag and the master role XML. Run checks from a read-only export of origin/master: `git archive origin/master scripts config src/dataverse/solutions/SpaarkeMaster/Roles` into the session scratchpad (`…\scratchpad\master-export`, master `94e9c68488`). Evidence files stay outside the repo. |

## ACME (stamp) state

- **2026-12-12: run `daab17b3` imported SpaarkeMaster 1.3.9.0 managed** (owner "Yes, run the import" + typed phrase; Completed 22:43:57Z, ~89 min, no retries). BFF unchanged 2026.12.09-256 (intake `buildId` pin). Registry: Ready / Managed 1.3.9.0 / 256 / provisionedOn `2026-12-12T22:43:57Z` (next upgrade's `upgradeOfProvisionedOn`). Report `runs/daab17b3-19b3-452f-b277-3dbfff5b58d3.md`.
- After-run checks: 1.3.9.0 expectations PASS; #4013 and #4025 -Verify PASS; event key Active; formula column reads; prod `/healthz` 200 (staging slot timing out after the swap at 22:47Z, the known U2-L03 load pattern).
- **Expected gaps:** `Set-FeatureRolePrivileges -Verify` = 6 #4168 outbox removals (next release). Billing-admin -Verify = 2 O-6 gaps (Core User Read Global on sprk_procedure/sprk_procedureversion; the import resets them; flagged users 0).
- **After EVERY ACME import:** billing-admin `-Verify` (O-6 is not in role source) and #4013/#4025 `-Verify`.
- Deployed L2 is pre-P2/P3/S31 (API 2026-12-05, Worker 2026-12-07), deployed by hand. `latest.json` BFF = 256.

## ACME next steps (each a separate owner go)

1. **O-6 apply** — DONE 2026-12-12 (owner go + uac-r2 one-time confirmation).
2. **§7.7 step 5 access-marker lock** (`Set-AccessMarkerFieldSecurity.ps1` dry run → `-Apply` → `-Verify`; uac-r2 ruled: after the import, same window). First establish `-BffApplicationIds` READ-ONLY: exactly the app users the ACME BFF authenticates as for app-only Dataverse calls (setting NAMES + ACME application users, never values); send the list to uac-r2, then ask the owner for the exact command.
3. **BFF move:** candidate 80 = master `8599517c8b` (uac-r2 gate PASS 2026-12-12; dev live since 17:31:59Z, rollback 79 `b2414faad9`). Needs a stamp publish of that commit (publish workflow; manifest gains `requiredAncestors`), the #3722 unknown-access count, and the data-onboarding import-batch hold check (`sprk_importbatch` not in 1.3.9.0). Rules-engine hold is now satisfied. Note: once the L2 with P3 is deployed, ACME stops at `h11c-bff-placement-job-ancestry` until such a BFF is there.
4. #4168/#4176 on ACME ride the next SpaarkeMaster release's stage-and-upgrade.

## Coordination (live)

- **uac-r2** (`local_94feedd9-4df1-43b0-b64b-8f530ca3626a`): owns dev BFF deploys and access reviews. DEV live = candidate 80. Asked: re-confirm flag for O-6 apply. Owed: the -BffApplicationIds list; #4203 design.
- **#4203 item 2 (ours):** make both `DocumentPointer__*` settings H4b-managed, gated on a backfill check (lean: L2 counts empty/differing `sprk_graphitemidbound` itself). uac-r2 conditions: (1) full paged per-row compare, empty AND differing (ordinal), pass only at 0/0; (2) refusal says "cannot read the bound copy" when the Worker cannot read the field-secured column; (3) StrictDerivedContainer only after ItemIdBoundBackfillComplete, both slots, slot-sticky, re-asserted every H4b run; (4) legacy rows: refuse and point to the backfill runbook, L2 never writes the backfill. H4b keeps unmanaged settings but never re-checks them. ACME: both absent, 18 docs, 0 empty bound copies. **Send uac-r2 the design next (it was due after the ACME import).**
- **ip-module-r1** (`local_81160a7a-39e8-4363-82bb-3c1491cfb17d`): reviewed 038a (`0c1c088ad2`): F1 = 9 `sprk_ip*` entries in `config/secure-record-owner-role.json` (from the IP work branch) make H7b S5 refuse on any stamp lacking those tables. **Owner decided: hold the whole IP branch off master until a published SpaarkeMaster carries all 10 IP tables** (their decisions.md `2c2bdcdc5f`); K1 stated deliberate in the PR body; K2 comment fix later. Route I gave them: DEV schema applies + add tables to the dev SpaarkeMaster solution → source-only PR (Entity.xml etc.; uac-r2 reviews role/FLS) → release cut by us on the owner's go (template #3966/#4173; cumulative expectations incl. #4168) → import on every stamp → IP branch merges. Their DEV-only 038b owner-team run: dry run → plan to us + uac-r2 → owner go; never on stamps.
- **rules-engine-r1**: #4178 (#4168) merged `057873fd8d`; next release's expectations must carry Core User outbox Read present at Basic and 6 absent. #4176 (Deep→Basic on existing envs) is ours: stamps via next release; DEV by hand only with the owner's go.

## Ordering rules (live)

- Nothing goes to ACME past a uac-r2-gated SHA; publish only master SHAs for stamps.
- Never roll the SpaarkeMaster manifest back below 1.3.9.0. The 413a-2b control-plane deploy waits until 1.3.9.0 is imported on every H7c stamp (ACME: done).
- Before any Worker deploy with P2: owner grants the Worker `CrossTenantInformation.ReadBasic.All` (agents never grant it).
- `Ebilling__StoredFileReconcileEnabled` is never true. Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots. Never apply the intake policies on ACME. L2 never writes `ExternalAccess__FlaggedOfficeEdit__Enabled` or `EmailDocumentFilingAlignment__WritesEnabled`.
- Public-text rule: never describe a security mechanism in a PR, commit or issue.

## Owner decisions open

1. Plan sizing for ACME (U2-L03, S1 at high CPU/memory after swaps). Who gets the Billing Administrator role on ACME.
2. Delete the 3 dev-only tables (sprk_patentclassification, sprk_technologyarea, sprk_workassignmenttype) from dev.
3. Worker Graph grant (before any Worker deploy with P2).
4. Set dev's SpaarkeMaster version to 1.3.9.0 (reads 1.3.7.0; dev write).
5. Push the 2+ local commits.
6. Merge go: #3982 (sidecar SARIF; owner said "Wait"). Draft #2536 (skill restructure) owes review + dev dry run.
7. Older: POL-COMMIT-BUDGET severity; seed inactive playbooks; ISS-074; ISS-072; DirectMessage settings on ACME.

## Follow-ups / issues

- Record publish runs 48928533482 (1.3.9.0) and 48211640393 (1.3.8.0) in the release log. ISS-084 #4174, ISS-085 #4175, ISS-086 #4180; ISS-079 #3940, ISS-080 #3965, ISS-081 #3972.
- Quality alert open: #4046 nightly-health/host-budget (the scheduled triage task owns it).
- Temp worktrees to remove (only with `scripts/worktree/Remove-WorktreeSafe.ps1`): `C:\tmp\wt-rel139`, `C:\tmp\wt-sm136`, `C:\tmp\wt-acme-run`, `wt-l2-fd94`; agent worktrees `agent-a4e21a54…`, `agent-abcb08db…`, `agent-a91bfbdb…`. Worktrees at `C:\` root are not git-trusted for this Windows user yet.
