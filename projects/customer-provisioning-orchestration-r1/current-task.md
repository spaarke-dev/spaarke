# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§6. Decisions → `notes/model1-dedicated-remediation-plan.md`. Narrative → commit messages. Older detail: `notes/handoff-history/current-task-archive-2026-11-06.md` and git history of this file.

> **Last Updated**: 2026-12-04 ~05:50Z (W5 billing loaded on ACME: 8/8 invoices In Review).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | **ACTIVE: bring the ACME demo to the full solution** (owner 2026-11-26: "whatever is required so that demo is running the full solution"; 2026-12-01: "eBilling on for ACME"). |
| **ACME state** | **SpaarkeMaster managed 1.3.5.0 + BFF `2026.12.04-134`** (prod slot dll `1.0.0+15c1044b66…`, the gated commit). Registry row `721bce03` Ready, `sprk_provisionedon` **2026-12-04T04:04:48Z**, no current run. Run `b5101456` **Completed** (report `runs/b5101456-83b5-4c0d-8a56-c16e1f1dfa01.md`); H13 7g verified the External record Documents grid row. Browser hand checks 2026-12-04 (read-only, at 1440×900) PASS: Console (worklist 10 Decide items, decision wizard opens), Email Review, matter form, Semantic Search, DRV grid and graph, email compose (From: user + shared mailbox). `/notifications/negotiate` 503 is by design (no SignalR on stamps). **W5 billing loaded 2026-12-04 05:39Z** (owner "Yes, dry run first" → `-WhatIf` clean → "Yes, submit them"): `Load-DemoSampleData -CustomerId acme -Billing` from `C:\tmp\wt-acme-run`, operator sign-in, preflight OK (BILL-SYSTEM-SUBMISSION in force; 161 billing codes). Summary Submitted=8 Accepted=8 Rejected=0 Errors=0. Dataverse readback: 8 `sprk_invoice` rows, all `statuscode` In Review, on MTR-DEMO-001/002/003/004/005/007/008; each has 1 `sprk_storedfile` (the PDF) and 1 `sprk_invoicesubmission`; 60 `sprk_billingevent` lines; 1 `sprk_signal` from the system policy. The intake has no delete; a re-run never resends. Console view of Invoices / Pending Spend / invoice files not yet looked at in the browser. Still not testable: Claim/Approve/Reject (ACME has no service requests). uac-r2 gated master `1b79e1090a` (2026-12-04, informational; ACME stays on 15c1044b66). |
| **Dev L2** | API + Worker = master `ebfa9e58a4`, deployed 2026-12-03 18:37Z (owner OK; `Deploy-ControlPlane.ps1 -Environment dev -Target Both -Swap -Confirm:$false`, exit 0, all checks OK, both `/healthz` 200). Contains ISS-061 (#3582, `8aaef71dd0`: H0 credits a stamp's own catalog deployments), ISS-062/#3426 (#3598, `7836853598`: H12b `external-record-documents` scope + H13 step 7g), ISS-057 (six VisualHost chart rows, #3548) and #3521 (search-index-catalog scope). |
| **SpaarkeMaster** | 1.3.5.0 published (`dataverse-solutions-latest.json` → 1.3.5.0). Not imported on spaarkedev1 or ACME. 1.3.5.0's `src/client` changes need a uac-r2 gate or an owner ruling before ACME — else pin 1.3.4.0 in the run. Next release must carry `sprk_processingjob.sprk_stagestatus` MaxLength 20000 (intake-r1 changed Entity.xml on its branch, task 021 PR). |
| **BFF for ACME** | Owner 2026-12-03: **new publish** (not 126). `publish-bff-artifact.yml` builds master HEAD only; `f4fb293635` was a dev candidate (live `c2bcac4773` + master `96feab87c9`), and master has since gained ungated BFF changes (#2686/#3602, #3595 footer, uac-r2 #3606/#3608, soon mcp-r2 #3616, maybe intake #3610). uac-r2 (2026-12-03): e0ed366617 NOT gated; after #3616 lands it deploys the next dev candidate (owner go in its session) and runs the 30-min gate; its GATE notice names the covered master SHA. Publish only when `git diff --quiet <gated sha> origin/master -- src/server/api src/server/shared src/client/widgets src/client/shared` holds; otherwise ask uac-r2 to gate the delta. Spike content (SpecialistProfileSpikeAi.cs) is dev-only, not in the artifact (agreed). |
| **BFF gate** | uac-r2 GATE PASS 2026-12-03 22:56–23:40Z: dev BFF `8bd9d9aa4f` = live `f4fb293635` + master **`15c1044b66`** (gated master SHA). Master HEAD `a42f174dd6` already differs in BFF/shared trees (intake 021, DataGrid #3612; 57 files) → publish **pinned** with the workflow's existing `sha` input (ef4fa65320; workflow file identical at both commits). Dry run dispatched: run 47231330500 (publish=false, sha=15c1044b66bd6762168b1b2f6c8a8b1af175a0e0). Delta vs 96feab87c9: #2686, #3595 footer, #3606, #3608, mcp #3616 descriptions, SprkModal #2707. |
| **BFF published** | Owner OK 2026-12-03 ("Yes, publish it"). Dry run 47231330500 green; publish run 47233276191 green. `latest.json` = buildId **`2026.12.04-134`**, sha `15c1044b66…`, blob `bff-api-2026.12.04-134.zip` (42,467,758 B, sourcesha 15c1044b66), all r3 gates Passed. Rollback pointer `latest.previous.json` = `2026.12.02-126` (e4c53c0001). |
| **ACME run** | **`b5101456-83b5-4c0d-8a56-c16e1f1dfa01` RUNNING** — submitted 2026-12-04 ~00:40Z after owner typed "Proceed with provisioning" (this run only; phrase removed from the intake again). Pins buildId 2026.12.04-134, ebilling on, upgradeOfProvisionedOn 2026-12-02T14:27:52Z; SpaarkeMaster latest = 1.3.5.0. All prereqs PASS (0 failed). Poll: scratchpad `poll-run.ps1` → `acme-run-134.json`. Never auto-resume a Failed run. H0–H5 done; H3 stopped at `admin-consent` (missing delegated `Mail.ReadWrite`, catalog #3542). **Owner OK 2026-12-04 ("Yes proceed")**: added `Mail.ReadWrite` to the AllPrincipals Graph grant `Xf7tCa-…KoWpA` on ACME BFF SP `09edfe5d` (app b4882848; delegated only, no app role), then `POST gates/admin-consent/advance` → 202. Undo = PATCH the grant scope without it. H3 Verified 02:14Z; H10, H8, H6 (SpaarkeMaster 1.3.5.0 imported 03:32Z), H4b done. **FAILED at H7b 03:33Z** `secure_setup.message_access_lock_incomplete` (Resumable, nothing written): the 1.3.5.0 managed upgrade removed the hand-applied BFF-managed grants on the four unpackaged message columns (ISS-055 #3512 addendum). `Set-ThreadFlagFieldSecurity.ps1 -SolutionUniqueName SpaarkeMaster` dry run: 8 WOULD grants only (log: scratchpad `threadflag-dry-acme.log`). **Owner OK 2026-12-04 ("Yes, apply and resume")**: `-Apply` (8 grants, published both tables) → `-Verify` PASS (0 FAIL) → `POST …/resume` 202 (resume #1 of this run). ACME now runs SpaarkeMaster 1.3.5.0 with BFF 110 until H9. |
| **Next Action (was)** | **(owner 2026-12-03 "Start the run")**: `/provision-environment acme` — Step 0 checks (scratchpad `acme-step0.ps1`, `acme-prechecks2.ps1`; submit via `dispatch2.ps1` pattern, intake via `intake-upgrade-110.py` pattern: buildId `2026.12.04-134`, ebillingEnabled true, upgradeOfProvisionedOn 2026-12-02T14:27:52Z, no confirmation until the owner types it). SpaarkeMaster has no intake pin: H6 imports `dataverse-solutions-latest.json` (= 1.3.5.0) — re-check just before submit. Owner types "proceed with provisioning". After the run: the 1.3.5.0 hand checks, then the after-BFF steps. SpaarkeMaster for ACME: owner 2026-12-03 "1.3.5.0, ask uac-r2" — uac-r2 ACCESS PASS 2026-12-03 for blob `dataverse-solution-SpaarkeMaster-1.3.5.0-managed.zip` (MD5 2wxW/kddnh6LXVzIqo3OSQ==): 228/260 bundles = dev; 31 differ (6 PCFs + 25 code pages; never run on dev in this build, 3 older than dev: spaarkeai, communication_send, DRV); `sprk_invoicefiles` never run anywhere. **Owner 2026-12-03: "Accept, check after run"** → pin 1.3.5.0; after the run, hand-check on ACME: Record Decisions (Claim/Approve/Reject), invoice pages incl. invoice files, email send, Console, DRV. Intake pieces need the gated-master BFF (Claim route). No 1.3.5.0 import on spaarkedev1 (would roll dev back). Then the ACME upgrade run via `/provision-environment` (owner types "proceed with provisioning"). |

## Next ACME run — checklist

1. Remove `confirmationAcknowledgment` from `runs/acme-intake.json` (never print or commit its personal data).
2. `upgradeOfProvisionedOn` = 2026-12-02T14:27:52Z unless the row changed; pin `buildId` and the SpaarkeMaster version.
3. Expect H0 to pass now (gpt-5.2 100 − 100 + 100 ≤ 100); H12b seeds the Documents row; H13 7g checks it. Possible resumes: H9 Kudu 504 (ISS-058), H13 Cost Mgmt 429 (ISS-048) — each resume needs the owner's OK.
4. The run moves 3 profiles and 20 rules to the customer team (W2).

## After-BFF ACME steps (uac-r2 checklist; each needs owner OK, pass `-SolutionUniqueName(s) SpaarkeMaster`)

1. ~~`Set-BffDecisionRecordReaderRole.ps1` dry → `-Apply` → `-Verify`~~ — not needed: 2026-12-04 dry run (owner "Yes, dry run it") showed both BFF users (b4882848, c21420a8) already hold the role, nothing to assign or strip; `-Verify` PASS, exit 0. No `-Apply` run. Logs: scratchpad `drreader-dry-acme.log`, `drreader-verify-acme.log`.
2. `Invoke-DocumentItemIdBoundBackfill`, then `DocumentPointer__ItemIdBoundBackfillComplete=true`. **Backfill not needed** (2026-12-04, owner "Yes, dry run it"): dry run + `-Verify` PASS — 18 documents with an item id, all 18 copies equal, 0 empty, 0 different. **Done 2026-12-04 with owner OK ("Yes, set it")**: `-Verify` re-run immediately before (PASS), then `DocumentPointer__ItemIdBoundBackfillComplete=true` set on production and staging (not slot-sticky, so it survives a swap); readback true on both; `/healthz` + `/ping` 200 after restart. Undo = remove the setting from both slots. Script: scratchpad `acme-itemid-setting-apply.ps1`.
3. `Set-FieldMappingRuleSyncMode`; #3421 refresh check.
4. ~~W5 `Load-DemoSampleData -CustomerId acme -Billing -WhatIf`, then the real run~~ — done 2026-12-04 with owner OK (8/8 accepted, In Review).
5. `Set-ExternalFlagForB2BGuests -CustomerTenantIds <ACME dir id>`: dry → owner review → `-Apply` → `-Verify` (NEVER `-AllGuestsExternal`).
6. AccessMarker / `Set-ExternalCollaboratorRole`: only with an explicit owner go.
7. ~~Mail.ReadWrite admin consent on ACME BFF app b4882848~~ — done 2026-12-04 with owner OK (run b5101456 H3 gate).

## 🔔 Owner questions open

1. BFF and SpaarkeMaster version for ACME (above). Import 1.3.5.0 on spaarkedev1?
2. external-spa / add-ins redeploy for the theme/scrollbar rollout (scrollbar session asked).
3. #1562 Model 1 mail model (which mailbox per customer; only Spaarke-tenant shared mailboxes are reachable) — spa-r4 waits on it.
4. Earlier: demo plan §5 decisions; ISS-040 #3089; #3173; ISS-038 #3018; ISS-046; stamp plan sizing; A9; DEF-005; `version-compat-matrix.json`; #2443/#2532; ISS-026; D3/D5/D8.

## Ordering rules (live)

- Before ANY stamp's next SpaarkeMaster managed upgrade past 1.3.4.0: `scripts/ebilling/Remove-EbillingRateCardCoreLookups.ps1` report mode (ACME: done 2026-12-02, already retired).
- Nothing past `3e619c5ed0` goes to ACME without a new uac-r2 gate or the owner's ruling; any `src/server/api|shared`, `src/client/widgets|shared` change needs a gate.
- `Ebilling__StoredFileReconcileEnabled` must never be true (DEF-044). Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots. Never apply the intake policies on ACME.
- Never remove System Administrator from the BFF identities. Dev BFF deploys belong to uac-r2.

## 📋 Remaining

- ISS-058 (H9 504 retry); ISS-048 (H13 429 retry); ISS-059; ISS-060; ISS-054/055/056, ISS-051/052, #3459; field-mapping 054; #2232; #2584; #2594; PR #2536 review; T186 close-out; builds D36, D37, T240c, T240d, A9 H3, 203d; wrap-up 090.
- Notify spa-r4 when #1562 is scheduled (done for #3426: merged + told).
- Temp worktrees: `C:\tmp\wt-sm135`, `C:\tmp\wt-iss061`, `C:\tmp\wt-iss3426` (detached at master `ebfa9e58a4`, the L2 deploy source), `C:\tmp\wt-acme-run`, `C:\code_files\wtcp2`, `wt044`, `wt041` — remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`. `wtd4c`, `wt3107` locked: owner deletes by hand.

## 🐞 Open defects

#1543 · #1484 · #1485 · #1487 · #1499 · #1500 · #1523 · #1561 · #1562 · #1564 · #1570 · #1590 · #1803 · #1811 · #1504 · #1432 · #1376 · #1377 · #2584 · #2594 · #2725 · #3018 · #3089 · #3105 · #3189 · #3173 · #3222 · #3540 · #3541 · #3552 · #3459.
