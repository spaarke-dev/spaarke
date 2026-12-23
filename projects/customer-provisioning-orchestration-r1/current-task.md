# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Previous state: git history of this file (last full version at `b6933e3133`), `notes/handoff-history/`.

> **Last Updated**: 2026-12-23 (#4203 item 2 design agreed by uac-r2; build started; last push `62f90c179f`).
>
> **NEXT ACTION:** finish #4203 item 2 in `C:\code_files\wt-4203` (branch `work/provisioning-4203-document-pointer-settings`, from master `b52043428c`; WIP commit there, not pushed). Code, wiring and tests are written (H9b, `Handlers/DocumentPointerSettings/`; new `ISlotStickyNameWriter`; `InterStepState.OwedItems`; H13 logs owed items). Left: full control-plane tests + ArchTests; a serializer round-trip test for `OwedItems`; docs (guide §5 step table, §5.1 order, §6.5 both settings, change log; skill: step count, gate list, hand-off report; `provisioning.md` if it lists steps); one independent review; then the PR (neutral wording) and a note to uac-r2. For uac-r2: H9's staging rebuild drops a non-sticky staging-only value, which is why ACME lost the setting on both slots (its sticky list has only `Scheduling__RunScheduledJobs`); H9b makes both names sticky. No ACME step is in progress; each needs the owner's go.

## 🎯 Quick Recovery

| Field | Value |
|---|---|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05); close dev→stamp parity gaps; #4203 item 2 design. |
| **Session** | Desktop session, worktree here, branch `work/customer-provisioning-orchestration-r1`, pushed to `7b507a1303` on 2026-12-18. Branch is far behind master. |
| **Machine notes (new account)** | az signed in as ralph.schroeder@spaarke.com. Installed 2026-12-12: pac 2.17.1 (dotnet global tool, `%USERPROFILE%\.dotnet\tools` — add to PATH), powershell-yaml 0.4.12. Dataverse MCP not working: use Web API with az tokens. Old account's temp/scratch dirs are not readable. |
| **Master scripts** | This branch lacks the master versions of the role/lock scripts and the expectations files. The release worktree `C:\code_files\wt-sm1401` was found missing on 2026-12-23 (not removed by this session; git still lists it as prunable; its 4 untracked evidence files are gone with it). Run master scripts from a fresh worktree or `git show origin/master:<path>`. |

## ACME (stamp) state

- **SpaarkeMaster 1.4.0.1 Managed**, BFF 2026.12.09-256, Ready, provisionedOn `2026-12-17T20:34:15Z` (next upgrade's `upgradeOfProvisionedOn`). Run `942c2c09`; report `runs/942c2c09-e825-4970-abd7-1bee037cc0fc.md`.
- O-6 re-applied 2026-12-17, `-Verify` PASS. Access-marker lock re-applied from `5bb8c0d819` 2026-12-18: 12 columns, 24 grants, `-Verify` exit 0 (p1 INFO, #4228). uac-r2 closed the 1.4.0.1 follow-up.
- **After EVERY ACME import** (each `-Apply` needs the owner's go): O-6 `-Verify`, access-marker `-Verify`, #4013/#4025 `-Verify`, `Set-FeatureRolePrivileges -Verify`, role expectations. The import resets O-6 and the lock until #4228 ships the lock.
- Known limit shipped: #4379 (Procedure form button).

## ACME next steps (each a separate owner go)

1. **BFF move** (when the owner asks). First: `Set-AccessInheritanceSchema.ps1 -Apply` on ACME (#4311); uac-r2's check against the A9 home sign-in condition (project `CLAUDE.md` §3); a stamp publish of a uac-r2-gated master SHA; the #3722 unknown-access count; the import-batch hold check. Dev baseline per uac-r2: build 95 `e78fd50b83`, rollback 94. **If the BFF carries #4443 (master `6dac9a3139`), in this order:** (a) deploy a control plane that also carries it (it embeds `config/restricted-content-owner-role.json`; an older one removes the two new Reads at its next H7c run; the Worker grant rule below applies); (b) `Set-CustomerOwnerTeams.ps1 -Apply` then `-Verify` on ACME for each customer unit; (c) the BFF. Otherwise creating a Procedure fails there.
2. **Next SpaarkeMaster release:** #4228 (package carries the lock; the ordering change is the owner's decision). #4470 (ebilling) merged 2026-12-23 (`ca078b4984`), so: deploy a control plane with it BEFORE importing the release (an H11c without it refuses the role's three new rate card Creates, `BillingRoleExtraPrivilege`), and list those Creates in the release's role expectations.

## Coordination (live)

- **uac-r2** (`local_94feedd9-4df1-43b0-b64b-8f530ca3626a`): owns dev BFF deploys and access reviews. Agreed the #4203 item 2 design on 2026-12-23, with rulings (in the design file). Nothing more is needed on the ids already in git history.
- **#4203 item 2 (ours):** new step H9b after H9; H13 waits for it. Design and rulings are outside git: `provisioning-4203-item2-design-2026-12-23.md` in the shared side-session notes folder. ACME, read-only 2026-12-23: both settings absent on both slots; `Invoke-DocumentItemIdBoundBackfill.ps1 -Verify` 18 documents, 0 empty, 0 different. The first was set on 2026-12-13; the last customer deployment ran 2026-12-17T16:56Z.
- **ip-module-r1** (`local_81160a7a-39e8-4363-82bb-3c1491cfb17d`): the owner's hold on the IP branch (no merge until a published SpaarkeMaster carries the IP tables and every stamp has it) is met on the table side: ACME, the only registered stamp, has 1.4.0.1 and all 9 `sprk_ip*` tables of their `config/secure-record-owner-role.json` at `58ff32b4f3` (checked 2026-12-23; they were told). Recheck if they add a table. The merge itself needs the owner's go and their other conditions. Their DEV-only 038b owner-team run: dry run → plan to us + uac-r2 → owner go; never on stamps.
- **rules-engine-r1**: #4168 is live on ACME with 1.4.0.1; the duedate result was sent 2026-12-23. #4176 on DEV by hand only with the owner's go.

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
- Temp worktrees to remove (only with `scripts/worktree/Remove-WorktreeSafe.ps1`): `C:\tmp\wt-rel139`, `C:\tmp\wt-sm136`, `C:\tmp\wt-acme-run`, `wt-l2-fd94`; agent worktrees `agent-a4e21a54…`, `agent-abcb08db…`, `agent-a91bfbdb…`. Worktrees at `C:\` root are not git-trusted for this Windows user yet.
