# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Older detail: `notes/handoff-history/current-task-archive-2026-12-05.md` (verbatim previous file) and git history.

> **Last Updated**: 2026-12-05 ~23:10Z (checkpoint at 86% context).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Keep the ACME demo at the full solution and current with dev (owner 2026-11-26 + 2026-12-05 "keep demo up to date with dev; coordinate builds/deploys with uac-r2"). Plus: close the dev→new-stamp parity gaps (owner 2026-12-05 "Yes, run the audit", then "Yes, start both"). |
| **Session** | Desktop session; main worktree here (branch `work/customer-provisioning-orchestration-r1`). |
| **In flight (background agents, opus, own worktrees, push branch, NO PR)** | (1) `fix/iss-069-script-only-columns` — ISS-069 #3753: script-only columns + 2 document field locks into SpaarkeMaster source (copy 2ecaba4b80 + bd704247dd; no version bump). (2) `fix/iss-071a-ai-seed-rows` — ISS-071 #3755 part A: H12a AI rows (SYS-DEFAULT persona, topic registry, chat context map, action types table+21 rows, missing playbooks+nodes, SYS-* tools, KNW-001..010, edit-plan actions, Review Summary Memo; explain why ACME lacks seeded summarize-document playbooks). (3) `fix/iss-071b-app-config-seed-rows` — ISS-071 part B: H12b rows (ebilling Default setting, communication rule, 4 email-update fields, 2 app-role module maps, reporting entities/views, 3 Attorney Matrix mapping profiles+rules, 1 policy, 2 search-index rows). Rules for agents: scratchpad `parity/IMPL-RULES.md`. |
| **NEXT ACTION** | When each agent reports: review its diff (git show; no checkout in main worktree), run/inspect tests, one adversarial review per change set (opus), then open a PR each (label `customer-provisioning-orchestration-r1`, body ends with the Claude Code line), `ccd_pr` bind. Merge only with every check green AND owner OK. Then a SpaarkeMaster **1.3.7.0** source release carrying ISS-069 (same process as 1.3.6.0 / PR #3729). |
| **ACME BFF — READY, waiting for owner go** | uac-r2 GATE PASS 2026-12-05 22:01Z: dev BFF `4890f7f3fb` = live 82100e5dfb + **master `582fa06fa7`** (gated SHA; contains #3722, #3698, and 1.3.6.0's build 5639990fe7). Master HEAD 4dd3153167 has no BFF-tree diff past it. BFF publish **dry run 47578364141 green** (pinned `sha=582fa06fa75c576217188de25176ec8a771363d7`). #3722 precheck re-run on ACME 22:4xZ: 0 unknown. NEXT on owner go: `publish-bff-artifact.yml` publish=true with that sha → then `/provision-environment acme` upgrade run (buildId = new one, SpaarkeMaster latest = **1.3.6.0**; includes H3 + H6); owner types the confirmation phrase. |
| **SpaarkeMaster** | **1.3.6.0 merged (#3729, 8b48be83f8) + published** (run 47547253486; latest.json 1.3.6.0). spaarkedev1 unmanaged version = 1.3.6.0 (PATCH 17:21Z). uac-r2 access PASS on 1.3.6.0. |
| **After the ACME run (owner approved 2026-12-05 step 5)** | (a) read-back for uac-r2: scratchpad `Check-BffFieldProfiles.ps1` — expect Readers on 3 of 4 default teams (NOT the Spaarke Ontology Writer unit — intended, H7b S24), Writers = BFF app b4882848 + BFF UAMI c21420a8 (mi-spaarke-acme-prod), 0 humans; report counts to uac-r2. (b) remove ACME's unmanaged layer on Message form {b58ec3d8-0982-f111-8076-7ced8ddc4cc6} and Thread form {de9ae67b-ee81-f111-8076-7ced8ddc4a05}. (c) browser hand checks (InvoiceFiles cold sign-in, Worklist "Last checked" moves after nightly job). (d) close #3512 after checking the 4 columns on ACME. |
| **ACME state now** | SpaarkeMaster managed 1.3.5.0 + BFF `2026.12.04-134` (sha 15c1044b66). Registry row `721bce03` Ready. Last run b5101456 Completed. Direct messages OFF on ACME by design (no DirectMessage:* settings, no DM unit) — owner decision pending (also: should new stamps get the DM unit/settings?). |
| **Dev L2** | API + Worker = master `fd94b72588` (deployed 2026-12-05 ~11:10Z). Contains #3695 + #3703 H3 page URLs. |

## Parity audit 2026-12-05 (done, filed)

Report `notes/parity-audit-2026-12-05/README.md` (+ A/B/C/D). Filed: ISS-069 #3753 (columns/locks), ISS-070 #3754 (side-solution ribbons ThemeSwitch + global SprkChat/SidePane, view, web resources, PCFs; + recurring parity script), ISS-071 #3755 (config rows), ISS-072 #3756 (152 dev-only BFF keys + 4 model deployments — owner per-key decisions). Candidates to close after owner review: #3075, #3189 (rows present on ACME). Not in scope yet (owner classifies): 15 optional charts, practice-area×doctype rows, Semantic Search Documents grid row, Invoice Line record type, 3 tables + 4 site maps (ISS-070).

## Done today (2026-12-05) — for reference
- ISS-064..068 merged (#3698 #3695 #3696 #3697 #3703); dev pages + redirect URIs; ACME redirect URIs (3).
- D-A13 Legal for Cowork off: #3739 merged a40a16fe57 (guide §7.13 + skill checklist); #3737 box ticked.
- Release 1.3.6.0 (above). Dev L2 deploy (above).

## 🔔 Owner questions open
1. **Go for ACME**: publish BFF 582fa06fa7 + start the ACME upgrade run (owner types the phrase).
2. **#3698 log content (ontology-r1 F1)**: (a) keep validator detail in log 50301, change the doc line to "may quote a value from the rule body", note on #3689 (recommended) or (b) log only column/table names (then send ontology-r1 the diff).
3. ISS-072 per-key decisions; classify the out-of-scope audit items; Direct Messages on stamps.
4. Older: external-spa / add-ins redeploy for theme/scrollbar; #1562 Model 1 mail model; AccessMarker / Set-ExternalCollaboratorRole on ACME (explicit go only).

## Ordering rules (live)
- Nothing goes to ACME past a uac-r2-gated SHA without a new gate or the owner's ruling (current gated: 582fa06fa7).
- Re-run `Count-AcmeUnknownAccess.ps1` right before any ACME BFF deploy containing #3722 (done 22:4xZ: 0).
- `Ebilling__StoredFileReconcileEnabled` never true (DEF-044). Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots. Never apply the intake policies on ACME. Never remove System Administrator from BFF identities. Dev BFF deploys belong to uac-r2. Do not add the Readers profile to the Ontology Writer unit's default team.

## Temp worktrees (remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`)
`C:\tmp\wt-sm136` (release 1.3.6.0, merged), `C:\tmp\wt-da13` (#3739, merged), `C:\tmp\wt066`, `C:\tmp\wt-l2-fd94`, plus older ones listed in the archive. Agent worktrees for ISS-069/071a/071b are created by the Agent tool.

## Scratchpad scripts (session scratchpad, may be cleared)
`Count-AcmeUnknownAccess.ps1`, `Check-BffFieldProfiles.ps1`, `Wait-DevImport.ps1`, `parity/RULES.md`, `parity/IMPL-RULES.md`.
