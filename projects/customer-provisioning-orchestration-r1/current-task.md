# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Older detail: `notes/handoff-history/current-task-archive-2026-12-05.md` and git history.

> **Last Updated**: 2026-12-06 ~08:00Z (checkpoint at 85% context; merging five PRs on owner OK).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05). Close the dev→new-stamp parity gaps. |
| **Session** | Desktop session; main worktree here (branch `work/customer-provisioning-orchestration-r1`). Master worktree for reads: `C:\tmp\wt-acme-run`. |
| **OWNER APPROVED 2026-12-06 (this session)** | "1. Yes merge all 5  2. Yes delete old branch": merge #3765, #3766, #3768, #3776, #3785; delete the remote branch `fix/h7b-external-collaborators-no-profile`. |
| **NOW (2026-12-06)** | All 5 PRs merged (#3785 = 9e99de6868); ISS-069/071/078 Done. Owner: "Yes, start 1.3.7.0" → release PR **#3810** (branch `release/spaarkemaster-1.3.7.0`, worktree `C:\tmp\wt-sm136`, commit 677d55628b, built from master f17c580edf; 22 pages changed, SemanticSearchControl 1.1.98, checks all green locally). NEXT: once #3810's CI is terminal and green, ask the owner to merge; then each of (dev version set, publish dry run + publish, Worker deploy, BFF 154 artifact, ACME import = access change) needs its own OK. **Collision with ebilling-r1 #3818** (Billing Admin role XML + G5 ratchet raised against 1.3.6.0): whichever of #3810/#3818 merges second fails `NewestExpectationsFileCarriesTheRuledSet`. DECIDED (owner in ebilling-r1, relayed 2026-12-06): #3810 merges and 1.3.7.0 publishes first; #3818 re-raised G5 against 1.3.7.0 (80954f7a15) and merges after the publish (ships in 1.3.8.0, whose expectations file must carry the four Billing Admin Globals). Tell ebilling-r1 when #3810 merges and when 1.3.7.0 is published. #3810 CI all green (48) at 2026-12-06; merge needs the owner's go in THIS session. Also from #3818: post-import stamp step `Deploy-EbillingBillingAdminRole.ps1 -FlaggedUserPlacementConfirmed` (guide step; H-step/PRQ is an owner question; never on ACME without OK). |
| **DONE EARLIER** | Integration check before merging. Temp worktree `C:\tmp\wt-merge5` = origin/master + all five branches merged locally (no conflicts; never pushed). Running: ControlPlane tests, ArchTests, and BFF integration `ExternalDeleteServiceRequestTests`. If green, merge in order #3765 → #3766 → #3768 → #3776 → #3785 (`gh pr merge --merge`). For #3785, uac-r2 asked for a merge-tree re-check against master just before merging. Each PR's own CI is all green; #3785's CI was still finishing 6 "Tier 2 (Advisory)" jobs, so re-check that every check is terminal and green before merging it. |
| **THEN** | Delete the remote branch `fix/h7b-external-collaborators-no-profile` (owner OK). Mark ISS-069/071/078 Done in `notes/defer-issues.md` and close #3753/#3755/#3780 if the PRs didn't auto-close them. Tell uac-r2, word-add-in-r1 and ontology-r1 (#3766). Then cut SpaarkeMaster **1.3.7.0** (process of PR #3729): ISS-069 columns plus `sprk_communication.sprk_documentfilingpending` (memo, MaxLength 42000, IsSecured, 4/0/0 + 4/4/4), the role-privilege-expectations file and release notes. Afterwards, put the ACME 1.3.7.0 import (an access change) and dev's cascade change (Restrict→RemoveLink) to the owner. |
| **ACME** | Run `da05e524` Completed 2026-12-06 05:42Z (BFF 2026.12.05-159, SpaarkeMaster 1.3.6.0, H7b 14). Report `runs/da05e524-57cd-4278-bbd2-a953fff13712.md`. Form layers removed; #3512 closed. Registry Ready / 1.3.6.0. |

## PRs being merged (label customer-provisioning-orchestration-r1)

| PR | What | Branch / head |
|---|---|---|
| #3765 | ISS-071a H12a AI config rows | fix/iss-071a-ai-seed-rows 1b6e312577 |
| #3766 | #3698 option (a) comment fix (ontology-r1 signed off) | docs/3698-log-detail-comment 563e50ded5 |
| #3768 | ISS-071b H12b app config rows | fix/iss-071b-app-config-seed-rows e3e7617767 |
| #3776 | ISS-069 columns + field locks into SpaarkeMaster; RemoveLink delete (owner) | fix/iss-069-script-only-columns adca5f032f |
| #3785 | ISS-078 / #3780 H7b procedure 16 (External Collaborators team in no profile); uac-r2 gate PASS on 0b567bf213 | fix/h7b-external-collaborators-guard 0b567bf213 |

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
