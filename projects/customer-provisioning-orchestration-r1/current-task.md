# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Older detail: `notes/handoff-history/current-task-archive-2026-12-05.md` and git history.

> **Last Updated**: 2026-12-06 ~22:00Z (checkpoint at 85% context; 1.3.7.0 merged, awaiting the owner's OK to publish).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05). Close the dev→new-stamp parity gaps. |
| **Session** | Desktop session; main worktree here (branch `work/customer-provisioning-orchestration-r1`). Master read worktree `C:\tmp\wt-acme-run`; release worktree `C:\tmp\wt-sm136` (now on branch `docs/spaarkemaster-1.3.7.0-addendum`). |
| **DONE 2026-12-06** | All 5 owner-approved PRs merged (#3765 3f5c8feb62, #3766 572d433bb6, #3768 bde5e3bca5, #3776 d1ebd55e17, #3785 9e99de6868); old review branch deleted; ISS-069/071/078 Done; #3780 closed. Owner "Yes, start 1.3.7.0" → release PR **#3810 MERGED** as **185e974a99** (owner "Yes, merge #3810"). Release commit 677d55628b, bundles built from f17c580edf: 22 code pages changed, SemanticSearchControl 1.1.97→1.1.98, 15 PCF byte-identical; nothing removed; no role change; local checks + ArchTests 3031 + Pester 869 green. **Publish DRY RUN** on master 185e974a99 succeeded (run 47703747057): packs SpaarkeMaster 1.3.7.0 managed + unmanaged. |
| **PR #3831** | MERGED 2026-12-07 as 0e4a3cd261 (owner "Yes merge when ready"); it is the docs addendum to the 1.3.7.0 release-log row (#3796 in, #3802 not in the bundles). Remote branch deleted. |
| **1.3.7.0 PUBLISHED 2026-12-06 22:36Z** | Owner: "Yes, publish 1.3.7.0", briefly held, then "working in different environments so probably ok for you to publish". Run 47706900078 on master 54aee809e4 (no package change since 185e974a99): `dataverse-solutions-latest.json` read back = 1.3.7.0 (manifest `dataverse-solutions-2026.12.06-409-1.json`). Told ebilling-r1 (#3818 may now merge on the owner's go in ebilling-r1; G5 ships in 1.3.8.0), word-add-in-r1, uac-r2. **1.3.8.0 inputs:** #3818 Billing Admin G5 — MERGED 1998176b89 (owner go in ebilling-r1); 1.3.8.0's expectations file must carry its 4 Globals `prvCreatesprk_procedure`, `prvReadsprk_procedure`, `prvWritesprk_procedure`, `prvReadsprk_procedureversion` (procedureassignment stays Deep); ebilling task 121 DONE on dev 2026-12-07 (live run passed). On eBilling stamps, `scripts/ebilling/Deploy-EbillingBillingAdminRole.ps1` runs after EVERY SpaarkeMaster import; outside dev a plain run needs `-FlaggedUserPlacementConfirmed`. On ACME it needs the owner OK at the 1.3.8.0 import. Owner decision (6) open: build it into L2 as a post-H6 step (recommended, per the no-human-interaction end state) or keep it as an operator step; theme r3 sends ONE RibbonDiff re-export commit + "done" (107 RibbonDiff.xml, `sprk_ThemeMenu.js`, 5 icons; dev-only decision 11 Create menu / PrimaryControl / Sequence fix / field-mapping NativeCreate) — never hand-edit RibbonDiffs; rebuild SpaarkeAi + every page/PCF bundling ThemeToggle/themeStorage; code-reuse-r1 PR **#3864** — MERGED 7639101098; MatterHeader customcontrol + MatterHeaderPcf solution DELETED from spaarkedev1 ~11:55Z (0 deps, 0 memberships, 0 form refs; RecordHeader 1.1.15 present), so a dev SpaarkeMaster export is safe again. At 1.3.8.0, regenerate `docs/data-model/spaarke-components-inventory.json` (still lists MatterHeaderPcf) (was: auto-merge on; no version set; adds a release-process row to fold into 1.3.8.0, including a per-stamp pre-upgrade check: remove any unmanaged layer on the Matter main form first. ACME checked read-only 2026-12-07: forms 4fa382f2 "Matter main form" and 071c5a8e "Information" have only the managed SpaarkeMaster layer, so nothing to remove): MatterHeader retired by the owner 2026-12-07 (#3095) — Matter main form re-bound to RecordHeader on DEV; the PR syncs the form, removes RootComponent `sprk_Spaarke.Records.MatterHeader` + its Controls folder from SpaarkeMaster and deletes src/client/pcf/MatterHeader (a REMOVAL for the release note). **HOLD the ACME SpaarkeMaster import until that PR merges** (1.3.7.0 still binds the Matter form to MatterHeader), or import knowing the old header stays until the next import; uac-r2 holds DEV imports likewise; #3802 RecordFamily panel rebuild. **Dev version set 2026-12-07** (owner "Set dev to 1.3.7.0"): spaarkedev1 SpaarkeMaster PATCHed 1.3.6.0 → 1.3.7.0, version ONLY (read back with Consistency: Strong). The Assemble `-WhatIf` would also have added 12 components, so it was NOT run. **Dev membership drift FIXED 2026-12-07** (owner "Yes, fix dev drift"): deleted `sprk_kpi_ribbon_actions.js` from spaarkedev1 (0 dependencies; it sat only in the old unmanaged solutions SPRKDOCINTELLIGENCE, Cr2b7d5, SpaarkeFeatures, SpaarkeMasterTest2, Default and Active); added the 11 packaged components to dev SpaarkeMaster (with subcomponents, no required components), version still 1.3.7.0. Assemble `-WhatIf` now: "Nothing to change". **Also removed 2026-12-07** (owner "Yes, remove both"): RemoveSolutionComponent took the excluded app `sprk_SpaarkePlatform` (AppModule d908a85b) and the Microsoft Contact main form `1fed44d1` out of dev SpaarkeMaster; nothing was deleted, and the version is still 1.3.7.0. The rule check now finds 0 missing, 0 excluded-but-packaged and 0 outside the rule. Do NOT export dev SpaarkeMaster into the repo until code-reuse-r1 confirms the MatterHeader customcontrol 50550022 is deleted from dev (after its PR merges). Also, package-scope.json has 6 stale CustomControl exclusions. |
| **OWNER DECISIONS PENDING (ask in this session; peer relays are never approval)** | (1) DONE — published (see above). Was: `gh workflow run publish-dataverse-solutions-manifest.yml --ref master -f publish=true`; read back `dataverse-solutions-latest.json` = 1.3.7.0. Release doc says first set SpaarkeMaster in spaarkedev1 to 1.3.7.0 (dev write, needs OK; can follow). (2) After publish: tell **ebilling-r1** (it holds #3818 until then; #3818 = Billing Admin G5, ships in 1.3.8.0, merges only on the owner's go typed in ebilling-r1) and **word-add-in-r1**, uac-r2. (3) Then ordering §7.6: deploy an L2 Worker built from master ≥ 18c8aa0d1c, then a BFF artifact containing task 154 (uac-r2 runs dev BFF deploys). (4) ACME 1.3.7.0 import via provisioning run = ACCESS CHANGE (held "Restricted when saved" email documents drop to inherited level) — needs the owner's OK. (5) Dev cascade Restrict→RemoveLink on `sprk_servicerequest_processingjob_servicerequest` (owner OK). (6) Whether `Deploy-EbillingBillingAdminRole.ps1 -FlaggedUserPlacementConfirmed` (post-import stamp step from #3818) becomes an H-step/PRQ. |
| **Notes for ACME** | 1.3.7.0 Console shows "Submit as a request"; ACME BFF 582fa06fa7 has the route with `IntakePipeline:Doors:Console` off → 503 INTAKE_DISABLED ("not available right now"). Every client change since 1.3.6.0 is in 582fa06fa7 except cbccf75314 (layout only). |
| **ACME** | Run `da05e524` Completed 2026-12-06 05:42Z (BFF 2026.12.05-159 = 582fa06fa7, SpaarkeMaster 1.3.6.0, H7b 14). Report `runs/da05e524-57cd-4278-bbd2-a953fff13712.md`. Registry Ready / 1.3.6.0. |
| **Peers told** | uac-r2 + word-add-in-r1: the 5 merges. word-add-in-r1: 1.3.7.0 status, #3779 unscheduled, 240c open (blocked on 240b + owner OK for shared-prod service). ebilling-r1: #3810 merged, not yet published. Scrollbar session: 1.3.6.0 is on ACME; no owner hand-check recorded. |

## PRs merged 2026-12-06 (label customer-provisioning-orchestration-r1)

| PR | What | Branch / head |
|---|---|---|
| #3765 | ISS-071a H12a AI config rows | fix/iss-071a-ai-seed-rows 1b6e312577 |
| #3766 | #3698 option (a) comment fix (ontology-r1 signed off) | docs/3698-log-detail-comment 563e50ded5 |
| #3768 | ISS-071b H12b app config rows | fix/iss-071b-app-config-seed-rows e3e7617767 |
| #3776 | ISS-069 columns + field locks into SpaarkeMaster; RemoveLink delete (owner) | fix/iss-069-script-only-columns adca5f032f |
| #3785 | ISS-078 / #3780 H7b procedure 16 — MERGED 9e99de6868 | fix/h7b-external-collaborators-guard |

**Dev L2 Worker redeployed 2026-12-07** (owner "Yes, redeploy Worker"): master `b531468657` (contains 18c8aa0d1c / H7b procedure 15+), `Deploy-ControlPlane.ps1 -Environment dev -Target Worker -Confirm:$false` from `C:	mp\wt-l2-fd94`. Exit 0, package 26.07 MB, /healthz OK, queue session+dedup OK, config keys OK. The API was NOT redeployed: it is still `fd94b72588`, because every change since is in Core handler code the Worker runs. #3777 order: (a) satisfied, Worker done; next comes (c), a BFF artifact containing 154. ACME still takes only BFF artifacts from before 18c8aa0d1c until it imports a SpaarkeMaster ≥ 1.3.7.0, which is now 1.3.8.0 because of the MatterHeader hold.

**Dev cascade changed 2026-12-07** (owner "Yes, change it"): spaarkedev1 `sprk_servicerequest_processingjob_servicerequest` Delete Restrict → RemoveLink (PUT RelationshipDefinitions; read back with Consistency: Strong). It now matches the SpaarkeMaster 1.3.7.0 source: Delete and Archive RemoveLink, everything else NoCascade. Owner decisions (4)/(5) in the list below: (5) DONE; (4) ACME import is held for #3864 → expected 1.3.8.0.

**Dev BFF candidate 65 GATE PASS 2026-12-07** (uac-r2): `b841ac0897` (= 4ade5f9186 + master b531468657; contains 18c8aa0d1c and our merges), live since 05:36:57Z, then RecordRepair__Pass__GoLive set (owner go in uac-r2). It is the next candidate SHA for ACME, but it contains 18c8aa0d1c/154, so it goes to ACME ONLY in the same run that imports SpaarkeMaster ≥ 1.3.7.0 (expected 1.3.8.0). Until then ACME stays on 582fa06fa7. `RecordRepair__Pass__GoLive` is set on dev ONLY (restart done 06:22Z); ACME/stamps need their own owner decision, so do not set it on ACME. Before the ACME BFF move, re-run the #3722 unknown-access count, confirm uac-r2 passed the access gate too, and get the owner OK.

**Pending (word-add-in-r1 task 158, not on master yet):** new BFF setting `EmailDocumentFilingAlignment__WritesEnabled`. It fails closed (#3876): absent = report only, and documents left behind after a re-file are never retried. When 158 merges, add it to the H4b app-settings catalog (Invoke-CatalogGenerator.ps1 → H4b + generated Configure script, like the eBilling keys). Recommendation for the owner: new stamps default it to true once dev has run with it through a uac-r2 gate (dev go is on candidate 66's checklist); ACME gets it only on its own owner go. word-add-in-r1 sends the merge SHA.

**ACS retirement (#3885, messaging-r4, 2026-12-07):** ACS Chat retires 2028-09-30, and new onboarding has been limited since 2026-10-23 (today: phone numbers only). Stamps create NO ACS resource: `deployAcsMessaging` defaults to false and nothing sets it; ACME has none. H1 only registers the Microsoft.Communication/EventGrid resource providers. messaging-r4 will remove ACS (pending the owner's decision) and coordinate the customer.bicep / SubscriptionReadinessOptions changes with us.

## Ordering rules (live)
- Nothing goes to ACME past a uac-r2-gated SHA (current: 582fa06fa7).
- `Ebilling__StoredFileReconcileEnabled` is never true.
- Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots.
- Never apply the intake policies on ACME.
- No Readers profile on the Ontology Writer or External Collaborators unit's default team.
- **#3777 merged as 18c8aa0d1c (H7b procedure 15; S28 requires `sprk_documentfilingpending`).** From that commit on:
  - (a) No L2 Worker built from master ≥ 18c8aa0d1c is deployed until 1.3.7.0 is the published `dataverse-solutions-latest.json` (ISS-077 / #3779).
  - (b) ACME takes only BFF artifacts published BEFORE 18c8aa0d1c, until ACME has imported 1.3.7.0.
  - (c) The order: publish 1.3.7.0 → deploy Worker → publish a BFF artifact containing 154.
- **Public-text rule:** never describe a security mechanism in a PR, commit or issue. The BFF placement gap found in the #3780 review is fixed privately by uac-r2 (`fix/uac-191e-placement-unit-guard`).

## Owner decisions open
1. POL-COMMIT-BUDGET severity Info; `sprk_apexportemail` per customer; re-owning seeded rows to Customer Configuration Owners.
2. Seed inactive playbooks/tools; fix 3 garbled chat-context-map names on dev (dev write).
3. ISS-074 #3763: fix Deploy-ActionMirrors.ps1 and redeploy 7 actions to dev (dev write).
4. ISS-072 per-key decisions; DirectMessage settings on ACME/stamps; external-spa and add-ins redeploy; #1562; AccessMarker.
5. At 1.3.7.0: the ACME import (access change) and dev's cascade change Restrict→RemoveLink.

## Issues
ISS-069 #3753, ISS-070 #3754, ISS-071 #3755, ISS-072 #3756, ISS-074 #3763, ISS-075 #3764, ISS-076 #3775, ISS-077 #3779, ISS-078 #3780 (PR #3785). Done: ISS-055 (#3512), ISS-073 (#3758).

## Temp worktrees (remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`)
`C:\tmp\wt-acme-run`, `wt-merge5`, `wt-3780pr`, `wt-3689`, `wt-sm136`, `wt-da13`, `wt066`, `wt-l2-fd94`; reviewer worktrees `wt-rev071a/b`, `wt-rev073a/b`, `wt-rev069a/b`, `wt-rev3780a/b/c`.

## Scratchpad (may be cleared)
`Check-BffFieldProfiles.ps1`, `poll-run.ps1`, `dispatch2.ps1`, `Remove-AcmeFormActiveLayer.ps1`, `Check-Iss055Acme.ps1`, `parity/` (PR bodies, msg3780.txt, renumber16.py).
