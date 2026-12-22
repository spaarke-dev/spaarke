# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Previous state: git history of this file (last full version at `b6933e3133`), `notes/handoff-history/`.

> **Last Updated**: 2026-12-22 (after the PC restart; nothing was running, git clean at `7b507a1303`, pushed).
>
> **NEXT ACTION:** no ACME step is in progress. Send uac-r2 the #4203 item 2 design, tell rules-engine-r1 the ACME `sprk_event.sprk_duedate` result (DateOnly/DateOnly), and tell ip-module-r1 once every H7b stamp has 1.4.x. An ACME BFF move starts only when the owner asks.

## 🎯 Quick Recovery

| Field | Value |
|---|---|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05); close dev→stamp parity gaps; #4203 item 2 design. |
| **Session** | Desktop session, worktree here, branch `work/customer-provisioning-orchestration-r1`, pushed to `7b507a1303` on 2026-12-18. Branch is far behind master. |
| **Machine notes (new account)** | az signed in as ralph.schroeder@spaarke.com. Installed 2026-12-12: pac 2.17.1 (dotnet global tool, `%USERPROFILE%\.dotnet\tools` — add to PATH), powershell-yaml 0.4.12. Dataverse MCP not working: use Web API with az tokens. Old account's temp/scratch dirs are not readable. |
| **Master scripts** | This branch lacks the master versions of the role/lock scripts and the expectations files. Run them from the release worktree `C:\code_files\wt-sm1401` (detached at `5bb8c0d819`). Evidence files stay outside git. |

## ACME (stamp) state

- **SpaarkeMaster 1.4.0.1 Managed**, BFF 2026.12.09-256, Ready, provisionedOn `2026-12-17T20:34:15Z` (next upgrade's `upgradeOfProvisionedOn`). Run `942c2c09`; report `runs/942c2c09-e825-4970-abd7-1bee037cc0fc.md`.
- O-6 re-applied 2026-12-17, `-Verify` PASS. Access-marker lock re-applied from `5bb8c0d819` 2026-12-18: 12 columns, 24 grants, `-Verify` exit 0 (p1 INFO, #4228). uac-r2 closed the 1.4.0.1 follow-up.
- **After EVERY ACME import** (each `-Apply` needs the owner's go): O-6 `-Verify`, access-marker `-Verify`, #4013/#4025 `-Verify`, `Set-FeatureRolePrivileges -Verify`, role expectations. The import resets O-6 and the lock until #4228 ships the lock.
- Known limit shipped: #4379 (Procedure form button).

## ACME next steps (each a separate owner go)

1. **BFF move** (when the owner asks). First: `Set-AccessInheritanceSchema.ps1 -Apply` on ACME (#4311); uac-r2's check against the A9 home sign-in condition (project `CLAUDE.md` §3); a stamp publish of a uac-r2-gated master SHA; the #3722 unknown-access count; the import-batch hold check. Dev baseline per uac-r2: build 95 `e78fd50b83`, rollback 94. **If the BFF carries #4443 (master `6dac9a3139`), in this order:** (a) deploy a control plane that also carries it (it embeds `config/restricted-content-owner-role.json`; an older one removes the two new Reads at its next H7c run; the Worker grant rule below applies); (b) `Set-CustomerOwnerTeams.ps1 -Apply` then `-Verify` on ACME for each customer unit; (c) the BFF. Otherwise creating a Procedure fails there.
2. **Next SpaarkeMaster release:** #4228 (package carries the lock; the ordering change is the owner's decision). If #4470 (ebilling, open 2026-12-22) has merged: deploy a control plane with it BEFORE importing the release (an H11c without it refuses the role's three new rate card Creates, `BillingRoleExtraPrivilege`), and list those Creates in the release's role expectations.

## Coordination (live)

- **uac-r2** (`local_94feedd9-4df1-43b0-b64b-8f530ca3626a`): owns dev BFF deploys and access reviews. Owed by us: the #4203 design.
- **#4203 item 2 (ours):** make both `DocumentPointer__*` settings H4b-managed, gated on a backfill check (lean: L2 counts empty/differing `sprk_graphitemidbound` itself). uac-r2 conditions: (1) full paged per-row compare, empty AND differing (ordinal), pass only at 0/0; (2) refusal says "cannot read the bound copy" when the Worker cannot read the field-secured column; (3) StrictDerivedContainer only after ItemIdBoundBackfillComplete, both slots, slot-sticky, re-asserted every H4b run; (4) legacy rows: refuse and point to the backfill runbook, L2 never writes the backfill. H4b keeps unmanaged settings but never re-checks them. ACME: both absent, 18 docs, 0 empty bound copies. **Design still owed to uac-r2.**
- **ip-module-r1** (`local_81160a7a-39e8-4363-82bb-3c1491cfb17d`): reviewed 038a (`0c1c088ad2`): F1 = 9 `sprk_ip*` entries in `config/secure-record-owner-role.json` (from the IP work branch) make H7b S5 refuse on any stamp lacking those tables. **Owner decided: hold the whole IP branch off master until a published SpaarkeMaster carries all 10 IP tables** (their decisions.md `2c2bdcdc5f`); K1 stated deliberate in the PR body; K2 comment fix later. Route I gave them: DEV schema applies + add tables to the dev SpaarkeMaster solution → source-only PR (Entity.xml etc.; uac-r2 reviews role/FLS) → release cut by us on the owner's go (template #3966/#4173; cumulative expectations incl. #4168) → import on every stamp → IP branch merges. Their DEV-only 038b owner-team run: dry run → plan to us + uac-r2 → owner go; never on stamps.
- **rules-engine-r1**: #4168 is live on ACME with 1.4.0.1. Owed: the duedate result. #4176 on DEV by hand only with the owner's go.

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
4. Set dev's SpaarkeMaster version to match the release (last read 1.3.7.0 on 2026-12-12; dev write).
5. #4228 release fix and its ordering. Report B stays on hold.
6. Merge go: #3982 (sidecar SARIF; owner said "Wait"). Draft #2536 (skill restructure) owes review + dev dry run.
7. Older: POL-COMMIT-BUDGET severity; seed inactive playbooks; ISS-074; ISS-072; DirectMessage settings on ACME.

## Follow-ups / issues

- Record publish runs 48928533482 (1.3.9.0) and 48211640393 (1.3.8.0) in the release log. ISS-084 #4174, ISS-085 #4175, ISS-086 #4180; ISS-079 #3940, ISS-080 #3965, ISS-081 #3972.
- Quality alert open: #4046 nightly-health/host-budget (the scheduled triage task owns it).
- Public-text check: grep the whole unpushed diff for ids before every push; the repo is public.
- Temp worktrees to remove (`C:\code_files\wt-sm1401` later; only with `scripts/worktree/Remove-WorktreeSafe.ps1`): `C:\tmp\wt-rel139`, `C:\tmp\wt-sm136`, `C:\tmp\wt-acme-run`, `wt-l2-fd94`; agent worktrees `agent-a4e21a54…`, `agent-abcb08db…`, `agent-a91bfbdb…`. Worktrees at `C:\` root are not git-trusted for this Windows user yet.
