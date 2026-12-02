# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§6. Decisions → `notes/model1-dedicated-remediation-plan.md`. Narrative → commit messages. Older detail: `notes/handoff-history/current-task-archive-2026-11-06.md` and git history of this file.

> **Last Updated**: 2026-12-02 ~14:40Z (ACME upgrade run e054b844 Completed; BFF 2026.12.02-110 live on ACME).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | **ACTIVE: bring the ACME demo to the full solution** (owner 2026-11-26: "whatever is required so that demo is running the full solution"; 2026-12-01: "Update the bff.api and other latest threads from dev (confirm and coordinate with uac-r2)", "eBilling on for ACME"). |
| **State** | ACME = SpaarkeMaster managed 1.3.4.0 + BFF `2026.12.02-110` (master `3e619c5ed0`, uac-r2 dev-gated; prod dll sha256 `d2d020d2…54fc`, readback sent to uac-r2). Upgrade run `e054b844` **Completed 14:27:52Z** with eBilling provisioning; two owner-approved resumes (H9 Kudu 504 → ISS-058 #3540; H13 Cost Mgmt 429 → ISS-048 #3222). Registry row `721bce03` Ready, no current run. Handoff `runs/e054b844-….md`, INDEX row added. Dev L2 API+Worker = master `3e619c5ed0` (deployed 2026-12-02). |
| **Chart fix** | Six VisualHost chart rows (matter/project health+budget, tasks & events, due-date card list) written to ACME under dev ids (owner OK). Provisioning fix ISS-057 #3539 = commit `6f4bffdb0a` on the work branch (fixed-id keyed upsert in H12b + 6 seed files in `infrastructure/dataverse/charts/`), pushed, **no PR yet, not deployed to L2**. Owner has not yet visually confirmed the ACME cards. Also filed ISS-059 #3541 (Currency option 1000005 vs VisualHost 100000005). PROJECT BUDGET drill-through page missing everywhere (#1951); TASKS & EVENTS needs event-type rows (ISS-039). |
| **Next Action** | Ask owner: (a) PR `6f4bffdb0a` to master; (b) after-BFF ACME steps below, each with owner OK. |

## After-BFF ACME steps (uac-r2 checklist; each needs owner OK, pass `-SolutionUniqueName(s) SpaarkeMaster`)

1. `Set-BffDecisionRecordReaderRole.ps1` dry → `-Apply` → `-Verify` (BffApplicationIds b4882848, c21420a8). Never `-Apply` without the owner's OK.
2. `Invoke-DocumentItemIdBoundBackfill`, then `DocumentPointer__ItemIdBoundBackfillComplete=true`.
3. `Set-FieldMappingRuleSyncMode`; #3421 refresh check.
4. W5 `Load-DemoSampleData -CustomerId acme -Billing -WhatIf`, then the real run.
5. `Set-ExternalFlagForB2BGuests -CustomerTenantIds <ACME dir id>`: dry → owner review → `-Apply` → `-Verify` (NEVER `-AllGuestsExternal`).
6. AccessMarker / `Set-ExternalCollaboratorRole`: only with an explicit owner go.

## Demo W2 release order

Merge #3521 (owner OK, all checks green) → publish a BFF containing it (needs a new uac-r2 gate) → deploy L2 Worker with the search-index-catalog scope → import a SpaarkeMaster release with `sprk_worktype` option 100000006 → ACME re-own run. Nothing past `3e619c5ed0` goes to ACME without a new uac-r2 gate or the owner's ruling.

## 🔔 Owner questions open

0. Demo plan `notes/demo-environment-plan.md` §5 decisions (decision 1, loader user token, is security-sensitive).
1. ISS-040 #3089; #3173 (retired Copilot agent param); ISS-038 #3018 decisions; ISS-046 intake engine ACR grant.
2. Stamp plan sizing (S1 saturates after every swap); A9 decisions; DEF-005.
3. From before: `version-compat-matrix.json` stale v1 cell; #2443/#2532 go-live gates; demo accounts; ISS-026; D3, D5, D8.

## Ordering rules (live)

- Before ANY stamp's next SpaarkeMaster MANAGED UPGRADE past 1.3.4.0: run `scripts/ebilling/Remove-EbillingRateCardCoreLookups.ps1` in report mode.
- Upgrade runs send `upgradeOfProvisionedOn` = the row's current `sprk_provisionedon` (now **2026-12-02T14:27:52Z** for ACME) and pin `buildId` when the BFF must not change.
- `Ebilling__StoredFileReconcileEnabled` must never be true (DEF-044). Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots.
- Never remove System Administrator from the BFF identities.

## 📋 Remaining

- ISS-057 PR + L2 redeploy (owner OK) so new stamps get the six chart rows; ISS-058 (H9 504 retry); ISS-048 (H13 429 retry); ISS-059.
- ISS-054/055/056, ISS-051/052, #3459; field-mapping 054; #2232; #2584; #2594; PR #2536 review; T186 close-out; builds D36, D37, T240c, T240d, A9 H3, 203d; wrap-up 090.
- Temp worktrees: `C:\tmp\wt-acme-run`, `C:\code_files\wtcp2`, `wt044`, `wt041` — remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`. `wtd4c`, `wt3107` locked: owner deletes by hand.

## 🐞 Open defects

#1543 · #1484 · #1485 · #1487 · #1499 · #1500 · #1523 · #1561 · #1562 · #1564 · #1570 · #1590 · #1803 · #1811 · #1504 · #1432 · #1376 · #1377 · #2584 · #2594 · #2725 · #3018 · #3089 · #3105 · #3189 · #3173 · #3222 · #3539 · #3540 · #3541.
