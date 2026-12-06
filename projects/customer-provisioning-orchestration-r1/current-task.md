# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Older detail: `notes/handoff-history/current-task-archive-2026-12-05.md` and git history.

> **Last Updated**: 2026-12-06 ~06:20Z (ACME run da05e524 completed; post-run steps done).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05). Close the dev→new-stamp parity gaps (owner "Yes, run the audit" / "Yes, start both"). |
| **Session** | Desktop session; main worktree here (branch `work/customer-provisioning-orchestration-r1`). Master worktree for runs/reads: `C:\tmp\wt-acme-run` (detached at origin/master). |
| **ACME run DONE** | Run `da05e524` **Completed** 2026-12-06 05:42Z: BFF 2026.12.05-159, SpaarkeMaster 1.3.6.0, H7b procedure 14. Report: `runs/da05e524-57cd-4278-bbd2-a953fff13712.md`. Post-run steps all done: profile counts sent to uac-r2; form Active layers removed and published (owner-approved); browser check; #3512 closed and ISS-055 Done. The registry reads Ready / 1.3.6.0. |
| **NEXT ACTION** | (1) PR **#3785** (#3780, H7b procedure 15; branch fix/h7b-external-collaborators-guard, be10f68435) is open, CI running, and with uac-r2 for its gate. Merge needs every check green plus the owner's OK. Owner question: delete the old review branch fix/h7b-external-collaborators-no-profile? (2) Owner question pending: merge #3765/#3766/#3768/#3776 (all green)? (3) After #3776, cut SpaarkeMaster 1.3.7.0 (154 column now memo sprk_documentfilingpending). |

## Open PRs (label customer-provisioning-orchestration-r1; merge only when EVERY check green AND owner OK)

| PR | What | State |
|---|---|---|
| #3765 | ISS-071a H12a AI config rows (branch fix/iss-071a-ai-seed-rows, 834f406be1 + master update) | reviewed+fixed; CI rerunning after master update |
| #3768 | ISS-071b H12b app config rows (fix/iss-071b-app-config-seed-rows, 974c67ec46 + master update) | reviewed+fixed; F3 metadata reads verified read-only on dev; CI rerunning |
| #3776 | ISS-069 columns + field locks into SpaarkeMaster (fix/iss-069-script-only-columns, adca5f032f) | 2 reviews done; owner decision: service request deletable → RemoveLink on sprk_servicerequest_processingjob_servicerequest; CI pending |
| #3766 | #3698 option (a) comment fix (docs/3698-log-detail-comment, 563e50ded5; worktree C:\tmp\wt-3689) | ontology-r1 signed off; CI pending |

Merged today: #3762 (ISS-073, f816144132) — H7b S28 requires all 8 message-access columns, procedure 13→14. NOT yet deployed to dev L2 (dev L2 = fd94b72588); deploying it needs owner OK, and only while latest manifest ≥ 1.3.6.0 (it is).

## After #3776 merges
SpaarkeMaster **1.3.7.0** source release (same process as 1.3.6.0 / PR #3729), carrying ISS-069 (+ word-add-in-r1 task 154's 9th column if merged first). **ACME access change to put to owner at that step**: once the 2 document link columns are secured, held email documents drop from "Restricted when saved" to their inherited level (dev already does this). Also ask owner: change dev's cascade Restrict→RemoveLink on sprk_servicerequest_processingjob_servicerequest (live dev metadata change).

## Owner decisions open
1. POL-COMMIT-BUDGET severity Info (#3768); sprk_apexportemail per customer?; re-own seeded rows to Customer Configuration Owners?
2. Seed inactive playbooks/tools (needs seeder support)?; fix 3 garbled chat-context-map names on dev (dev write).
3. ISS-074 #3763: fix Deploy-ActionMirrors.ps1 + redeploy 7 actions to dev (dev write needs OK).
4. ISS-072 per-key decisions; classify out-of-scope audit items; Direct Messages on stamps; external-spa/add-ins redeploy; #1562; AccessMarker (explicit go only).
5. Merge #3766 (owner choice came via ontology-r1 relay — get OK in this session).

## Issues filed today
ISS-069 #3753, ISS-070 #3754, ISS-071 #3755, ISS-072 #3756, ISS-073 #3758 (Done), ISS-074 #3763, ISS-075 #3764, ISS-076 #3775 (orphaned in-progress intake run after request delete; after #3776). Not filed (nit): BFF `DirectMessageRecipient.cs:73` still names Set-DirectRecipientSchema.ps1 as remedy.

## Coordination
- **word-add-in-r1 task 154** (PR #3777, not merged): 9th BFF-locked message column, renamed 2026-12-06 to `sprk_communication.sprk_documentfilingpending` and changed to a memo: ntext/textarea, MaxLength 42000, IsSecured, IntroducedVersion 1.3.7.0; #3777 head e2a8e3509b (was DateTime `sprk_documentfilingunfinishedon`; absent on dev under both names). Use the new name in the 1.3.7.0 release notes and the expectations file. H7b procedure: #3777 and our #3780 fix both want 15, and whichever merges second takes 16 (agreed with word-add-in-r1). BFF 154 hides communication-linked docs externally when the column is ABSENT → column must be on dev/ACME/stamps BEFORE any BFF with 154 deploys there. **Hold 154 out of ACME BFF builds** until the release with the column is imported on ACME. Answer sent: add column by hand to SpaarkeMaster source in its PR; 1.3.7.0 cut by us; they may edit S28 (procedure 14→15) following 2b667abc3f + e04a08d6e4; L2 Worker with procedure 15 must not deploy before that release is published.
- uac-r2 gates every ACME BFF SHA; dev BFF deploys belong to uac-r2.
- **#3780 PUBLIC-TEXT RULE:** the commit messages on `fix/h7b-external-collaborators-no-profile` (8e6c5efb5d, b25d318494, 893eda58f9) describe security mechanisms, including a BFF gap that uac-r2 is fixing privately on `fix/uac-191e-placement-unit-guard`. Do NOT open the PR from that branch, because a PR shows its commits. Instead, squash its tree onto a NEW branch from master with ONE neutral commit message, and open the PR from that. Deleting the old remote branch needs the owner's OK.
- **#3780 = ISS-078** (ours): branch `fix/h7b-external-collaborators-no-profile` at 8e6c5efb5d, H7b procedure 15. Two adversarial reviews are running (worktrees `C:\tmp\wt-rev3780a`, `wt-rev3780b`); after them, open the PR and send it to uac-r2 to gate. uac-r2's branch `fix/uac-191-external-team-no-reader-profile` probably merges first, with lines reading "H7b does not skip it yet; #3780" in the guide and the `scripts/common/OntologyWriterUnit.ps1` header. When we merge master in, DELETE those clauses.
- ontology-r1: #3766 signed off.

## Ordering rules (live)
- Nothing to ACME past a uac-r2-gated SHA (current gated 582fa06fa7). `Ebilling__StoredFileReconcileEnabled` never true. Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots. Never apply intake policies on ACME. No Readers profile on the Ontology Writer unit's default team.
- **#3777 merged 2026-12-06 as 18c8aa0d1c, with H7b procedure 15** (S28 requires the 9th column `sprk_documentfilingpending`). From that commit on:
  - (a) Do NOT deploy an L2 Worker built from master ≥ 18c8aa0d1c until SpaarkeMaster 1.3.7.0 is the published `dataverse-solutions-latest.json`. Every stamp's H7b would refuse; this is ISS-077 / #3779.
  - (b) ACME gets only BFF artifacts published BEFORE 18c8aa0d1c, until ACME has imported 1.3.7.0.
  - (c) The order per guide §7.6: publish 1.3.7.0 → deploy Worker ≥ 15 → publish a BFF artifact containing 154.
  - 1.3.7.0 needs #3776 merged first (owner OK).
- #3785 renumbered to procedure **16** after #3777 merged.

## Temp worktrees (remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`)
`C:\tmp\wt-acme-run`, `C:\tmp\wt-3689`, `C:\tmp\wt-sm136`, `C:\tmp\wt-da13`, `C:\tmp\wt066`, `C:\tmp\wt-l2-fd94`; reviewer worktrees `C:\tmp\wt-rev071a`, `wt-rev071b`, `wt-rev073a`, `wt-rev073b`, `wt-rev069a`, `wt-rev069b`.

## Scratchpad (may be cleared)
`Check-BffFieldProfiles.ps1`, `Count-AcmeUnknownAccess.ps1`, `poll-run.ps1`, `dispatch2.ps1`, `parity/` (IMPL-RULES.md, PR bodies, issue bodies, Probe-LookupTargets.ps1, Get-RequiredLevel.ps1).
