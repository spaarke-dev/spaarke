# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§6. Decisions → `notes/model1-dedicated-remediation-plan.md`. Narrative → commit messages. Older detail: `notes/handoff-history/current-task-archive-2026-11-06.md` and git history of this file.

> **Last Updated**: 2026-12-01 ~15:00Z (Desktop session checkpoint at 85% context; ACME upgrade to master in progress; owner question open: import 1.3.4.0 on ACME).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | **ACTIVE: bring the ACME demo to the full solution (owner 2026-11-26: "whatever is required so that demo is running the full solution"; "Yes adopt the plan recommendations"; "Proceed with other required updates to bring current"; "approved for the PRs").** DONE today: PR #3217 merged `9d2bf853d7`; dev L2 deployed; ACME run `7a7cbda1` Completed 12:50Z after one owner-approved resume (H13 Cost Management 429 -> ISS-048 #3222); operator client `ec3c52c1-...` now pre-authorized on ACME BFF app b4882848; handoff runs/7a7cbda1-....md + lessons committed `7e32112a0e`; PR #3236 (S29 wording, ebilling-r1 hand-off) merged `18ff1ac4d9`; demo plan decisions 2-5 adopted (recorded in notes/demo-environment-plan.md). STATE: ACME SpaarkeMaster 1.3.3.0 = newest published; BFF 2026.10.16-2 = newest PUBLISHED (latest.json unchanged since 2026-10-16; publish-bff-artifact.yml is manual, publish:true). Gates for a master BFF on ACME: 095a CLEAR (sprk_sourceemaildocument IsSecured=True live), #2724 CLEAR (1.3.3.0), A9 home sign-in OPEN (asked uac-r2 2026-11-26 ~13:05Z, awaiting reply), contact security schema script -Verify not yet run. |
| **Next Action** | **ACME -> master upgrade (owner 2026-12-01: "Update the bff.api and other latest threads from dev (confirm and coordinate with uac-r2)"; "eBilling on for ACME"; "build into provisioning--and also these need to be deployed to ACME").** ORDER (uac-r2 checklist, adopted): (1) SpaarkeMaster 1.3.4.0 import on ACME -> (2) schema scripts each dry/-Apply/-Verify, ALWAYS pass -SolutionUniqueName(s) SpaarkeMaster on stamps (#3495): Test-RolePrivilegeExpectations (spaarkemaster-1.3.4.0.json), Set-DocumentRelocationSchema then Set-DocumentPointerFieldSecurity -ClientNoLongerWritesPointers, Set-RecordNumberingSchema, -Verify only: Set-InvoiceFamilyFieldSecurity / Set-AccessMarkerFieldSecurity / Set-ThreadFlagFieldSecurity; Set-ExternalFlagForB2BGuests -CustomerTenantIds <ACME dir id> (dry run -> owner review -> -Apply -> -Verify; NEVER -AllGuestsExternal); NOT Set-ExternalCollaboratorRole without owner go -> (3) BFF settings both slots (ExternalAccess__CustomerBusinessUnitId c3f22cfd REQUIRED; leave the off-list off) -> (4) ACME upgrade run via /provision-environment with ebillingEnabled=true and the master BFF (H9 staging+swap) -> (5) after BFF: Set-BffDecisionRecordReaderRole (dry/-Apply/-Verify; BffApplicationIds b4882848,c21420a8), Invoke-DocumentItemIdBoundBackfill then DocumentPointer__ItemIdBoundBackfillComplete=true, Set-FieldMappingRuleSyncMode, #3421 refresh check, W5 Load-DemoSampleData -Billing -WhatIf then real. DONE 2026-12-01: ACME read-only: 0 contacts with sprk_externalobjectid (guest #2128 safe, uac-r2 agreed); Set-ExternalAccessContactSecuritySchema -Verify PASS and Set-DocumentAccessPermissionSchema -Verify PASS (with SpaarkeMaster); Remove-EbillingRateCardCoreLookups report ALREADY RETIRED; ACME already has the 5 invoice Actions, 44 consumers, billing codes. PR #3504 SpaarkeMaster 1.3.4.0 MERGED 30c3880a96 (34 code pages + 13 PCFs rebuilt from master, #3499 ISS-018 columns, sprk_invoicereviewpage + sprk_recordfamily added, 38 prvAssign removed -> managed stage-and-upgrade); dev SpaarkeMaster set 1.3.4.0; PUBLISHED (latest manifest 1.3.4.0). Import-SpaarkeMasterPackage.ps1 -EnvironmentUrl https://spaarke-acme.crm.dynamics.com -PackageType managed -WhatIf = stage-and-upgrade 1.3.3.0->1.3.4.0. ISS-054 #3505 filed (code pages missing deps). BFF TARGET: plain master (uac-r2 dev GATE PASS on 2e81b4f844); publish-bff-artifact builds master HEAD at dispatch, so re-check server commits after 2e81b4f844 before publishing. eBilling PROVISIONING: branch feat/stamp-ebilling-provisioning (agent worktree C:\code_files\spaarke\.claude\worktrees\agent-a8902707b36d7b2d7, head a54996719a + follow-ups pending: H2a name probe, H0 quota, ArchTest count 3->4) - intake ebillingEnabled (Model 1 only), customer.bicep file store (malware scan on prod) + content-understanding.bicep (westus, gpt-5.2 100 + text-embedding-3-large 50; roles CU Reader 379c52cb for stamp UAMI, CU Contributor 59a2dba3 for L2 - both confirmed), H5 org id, H12a CU defaults+analyzers, H4b six settings. ACME westus quota OK. Skill /provision-environment now forwards ebillingEnabled (uncommitted .claude edit). NEXT: owner answer on ACME import; agent follow-ups -> adversarial review x2 (security roles) -> PR -> merge -> deploy L2 Worker to dev (owner OK) -> ACME steps. Peers: uac-r2 (checklist owner), ebilling-r1 (per-env list adopted). |
| **PRs** | **#3188 ISS-041 MERGED `c3a42ad85a`** (guard widened; issue #3090 closed). **#3187 ISS-044 MERGED `178fa6d08d`** (2026-11-26, all 36 checks green after an LFS-flake rerun; #3183 closed). Temp worktree `wt044` can be removed. |
| **Intake engine** | ISS-046 #3210 accepted from intake-pipeline-r1 (2026-11-26): H2a/H4b/H1/H13 wiring for the opt-in Bicep intake engine. Starts after their Phase 0/1 PRs merge. Owner item: a constrained L2 grant on the platform ACR (AcrPull assignments). Our open points were sent to them. |
| **Filed today** | ISS-044 #3183 (PR #3187), ISS-045 #3189 (stamps lack 17 grid configs / 2 layouts / 1 playbook hard-coded by dev id; after #3188). |
| **Peer: ebilling-r1** | Owner approved: `Set-BffDecisionRecordReaderRole.ps1 -Verify` tolerates the 9 S29 platform-added privileges (their branch `e714592cb2`, not on master). When it merges (they will message): reword `SecureRecordSetupProcedure.cs:1541` and `SecureRecordSetupRejectionCodes.cs:314`. Until then never run that script's `-Apply` on ACME. |
| **Temp worktrees** | `C:\code_files\wtcp2` (detached, used for runs), `C:\code_files\wt044` (PR #3187 branch), `C:\code_files\wt041` (merged; remove) — remove only with `scripts/worktree/Remove-WorktreeSafe.ps1` (`-Force` when only `.husky/_` differs). `wtd4c`, `wt3107` locked: owner deletes by hand. |

## 🔔 Owner questions open

0. Full demo environment plan `notes/demo-environment-plan.md` (2026-11-26, W1–W9, ~12–17 d): six decisions in its §5. Decision 1 (user token for the loader) is security-sensitive.
1. ISS-040 #3089: retire the dead "Communication" event-type entry or add the row on dev.
2. #3173: remove the retired Copilot agent's Bicep param + registry column, or keep dormant.
3. ISS-038 #3018 decisions (`notes/iss038-upgrade-mode-design.md`: approve, Cosmos failover, CI hot path).
4. ACME BFF upgrade blocked on A9 home sign-in; guest Console sign-in; stamp plan sizing (S1 saturates after every swap).
5. From before: `version-compat-matrix.json` stale v1 cell; #2443/#2532 go-live gates; L56 AI content for ACME; demo accounts; dev BFF secrets rotation; ISS-026; D3, D5, D8.

## Ordering rules (live)

- No stamp BFF with ebilling 092+ before SpaarkeMaster 1.3.0.0 is installed there AND 091 eBilling storage + `Finance:FileStore` settings are live (#2232).
- No BFF with ebilling 095a on any stamp before `sprk_invoicesubmission.sprk_sourceemaildocument` is field-secured.
- No stamp gets a master BFF containing ebilling 116 / #2724 before SpaarkeMaster 1.3.1.0 is INSTALLED there (ACME now has 1.3.3.0).
- ACME BFF upgrade gated on A9 home sign-in; any BFF from master needs `Set-ExternalAccessContactSecuritySchema.ps1 -Apply` + `-Verify` first.
- Never remove System Administrator from the BFF identities.
- Before ANY stamp's next SpaarkeMaster MANAGED UPGRADE: run `scripts/ebilling/Remove-EbillingRateCardCoreLookups.ps1` in report mode (done for ACME before 1.3.3.0: READY).
- Upgrade runs send `upgradeOfProvisionedOn` = the row's current `sprk_provisionedon` (now 2026-11-25T23:51:44Z for ACME) and pin `buildId` when the BFF must not change.

## 📋 Remaining (detail in the archive file)

- H7c (#2429) `wip/h7c-customer-owner-teams` (`8ca1c13911`, unreviewed): merge master, review, resume (owner go).
- field-mapping 054 (Direct unit): reserved-list + reader-profile membership when it ships.
- #2232 eBilling storage per stamp; #2584; #2594; PR #2536 review (skill restructure); T186 close-out; ACME `AiSearch__AllowedIndexes__N` (owner OK); builds D36, D37, T240c, T240d, A9 H3, 203d, wrap-up 090.
- spaarkeai-mcp-bff-api-r1 stamp work when Copilot goes to customers: H3 connector registration + pre-auth, `Mcp:Enabled` per stamp.

## 🐞 Open defects

Checked 2026-11-24, plus today: #1543 · #1484 · #1485 · #1487 · #1499 · #1500 · #1523 · #1561 · #1562 · #1564 · #1570 · #1590 · #1803 · #1811 · #1504 · #1432 · #1376 · #1377 · #2584 · #2594 · #2725 · #3018 (ISS-038) · #3089 (ISS-040) · #3105 (ISS-042) · #3183 (ISS-044) · #3189 (ISS-045) · #3173. ISS-032 #2942, ISS-041 #3090, ISS-043 #3109 closed.
