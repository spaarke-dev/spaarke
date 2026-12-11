# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Previous state: `notes/handoff-history/current-task-2026-12-06-archived-2026-12-09.md` (and `current-task-archive-2026-12-05.md`), git history.

> **Last Updated**: 2026-12-09 ~22:30Z. **NEXT ACTION:** #3973 (P2) waits on master's dependency audit (#4006, ebilling-r1: Microsoft.Identity.Web 4.14.2 → 4.16.1) and a re-run of the Ontology Pester job (Pester install glitch, run 48405193578). When every check is green: merge master in again if needed, read the Tier 2 shard logs (not just `gh pr checks`), then ask the owner "Merge #3973?".
>
> **P2 status:** uac-r2 APPROVED (K2 re-probe `239253f1fb`, K1 re-read wording `4223aeb01a`, round-trip test). Branch tip `4dbb6c095d` = master merged in (picks up #3962). ControlPlane 4933/0/1 locally. Timing flake ISS-083 #3984 filed (not P2). Sidecar SARIF fix PR #3982 open (copy of #3981).

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05). Close dev→stamp parity gaps. Build the Billing Administrator automation P1/P2/P3 (owner "Yes, automate it", "Yes, build all three"; External Collaborators unit on EVERY stamp — "Yes follow recommendation"). |
| **Session** | Desktop session; main worktree here (branch `work/customer-provisioning-orchestration-r1`, pushed). |
| **SpaarkeMaster 1.3.8.0** | PR #3966 MERGED as `994d4e9940` (owner "Yes, merge #3966"). PUBLISHED (owner "Yes, publish 1.3.8.0"): run 48211640393; `dataverse-solutions-latest.json` read back = 1.3.8.0, managed sha256 `037d20a0…`, manifest `dataverse-solutions-2026.12.09-417-1.json`. Contents: MatterHeader PCF REMOVED, theme r3 command bars, Billing Admin #3818 grants (only role change; uac-r2 + ebilling-r1 approved), #1709 views, audit on `sprk_documentfilingpending`, 36 code pages + 10 PCF from master `d2b48b089e`. NOT in it: 3 dev-only tables, IP tables, data-onboarding batch columns. Release worktree `C:\tmp\wt-sm136` (branch release/spaarkemaster-1.3.8.0) can now be removed. Follow-up: record publish run 48211640393 in the 1.3.8.0 release-log row (next docs PR / next release). |
| **P1** | MERGED #3925 `d2b48b089e` (`config/billing-admin-role-grants.json`). |
| **P2** | MERGED 2026-12-10 as `0d7242556a` (PR #3973, owner "Yes, merge #3973"; head `432a81cc02`, every check green, every Tier 2 test shard 0 failed, uac-r2 approved). H7b step 17 (External Collaborators unit/team/role), H11b (guest external flag + other-directory review gate). Not deployed: L2 is deployed by hand. Before any Worker deploy with P2, the owner grants the Worker `CrossTenantInformation.ReadBasic.All` (agents never grant it). Existing-stamp upgrade runs (ACME) stop at owner-go until §7.7 steps 5–8 are done; fresh stamps hit the field-security gate until #3940 (ISS-079). P2 worktree `C:\code_files\spaarke\.claude\worktrees\agent-a91bfbdb816d439a0` can be removed (Remove-WorktreeSafe.ps1). |
| **P2 pre-merge flags (in PR body)** | Existing-stamp upgrade runs (ACME too) stop at owner-go until §7.7 steps 5–8 are done; fresh stamps always hit the field-security gate until #3940 (ISS-079); the Worker needs `CrossTenantInformation.ReadBasic.All` granted (live owner OK; agents never grant it) before any Worker deploy with P2. |
| **P3** | MERGED 2026-12-11 `6daeeef559` (PR #4102, owner "Yes, merge on green"; uac-r2 gate accepted; Tier 2 clean apart from the pre-existing skill-length ratchet that #4090 clears). H11c Billing Administrator role step + BFF manifest `requiredAncestors` (config/bff-required-ancestors.json) + H13 `h13-dependencies-incomplete`. Not deployed: the L2 Worker deploy needs the P2 Graph grant `CrossTenantInformation.ReadBasic.All` first (owner). ACME: runs stop at `h11c-bff-placement-job-ancestry` until a BFF published with the new workflow from a master commit containing #3786 is deployed there; master now also carries #3971, so that needs ACME on a SpaarkeMaster with the rules-engine schema first (rules-engine hold). Worktree `C:\tmp\wt-p3` can go (Remove-WorktreeSafe.ps1). |
| **ACME** | 2026-12-09, all owner-approved: run `5043e849` imported SpaarkeMaster **1.3.8.0** (H13 Cost Management 429 → one resume → Completed); BFF published `2026.12.09-256` = master `e5c2fe84e9` (uac-r2 ruled: candidate 69 minus the dev-only spike chain; 69 is not on master) and run `126857ae` moved ACME to it (prod hashes match, `/healthz` 200, staging back 21:14Z, #3722 count 0, the two settings unset); `Deploy-EbillingBillingAdminRole.ps1` applied (O-6 only, `-Verify` PASS, condition 6 confirmed for that run only). Registry: Ready / 1.3.8.0 / 256 / provisionedOn `2026-12-09T20:53:51Z`. Rollback build 159 on staging. Reports `runs/5043e849…md`, `runs/126857ae…md`. **After EVERY ACME run:** `-Verify` the billing admin script (O-6 is not in the role source). Next BFF move: a master SHA uac-r2 gated (candidate 70+). Plan S1 at 55–99 % CPU / ~88 % memory after swaps (U2-L03, owner). |
| **Peers told** | uac-r2, ebilling-r1, word-add-in-r1, data-onboarding-r1: 1.3.8.0 merged + published. |

## Coordination items (live)

- **data-onboarding-r1**: #3965 = **ISS-080** (H9 + deploy-bff-api.yml skip the edge-column probe; build after #3963 merges; send uac-r2 the design first). HOLD: no BFF carrying the import-batch edge goes to ACME until ACME has a SpaarkeMaster with the batch columns AND `Setup-OnboardingBatchSchema.ps1 -VerifyOnly` passes there. Their batch columns go into SpaarkeMaster source by their own PR (no version bump), shipped by the next release; they rebase on 994d4e9940.
- **uac-r2**: dev BFF live candidate 73 `98b63bd83c` (gate PASS 2026-12-10; carries rules-engine, so the #3971 hold applies: not for ACME). Candidate SHAs are NOT on master — publish only master SHAs for stamps. ACME role cleanups DONE 2026-12-10, each on its own owner go, at master 18cfb1ac3c: #4013 AI tables (re-verify at #4025: full PASS) and #4025 processing job (`Remove-ProcessingJobEndUserWritePrivileges.ps1` -Apply + -Verify PASS). `Set-FeatureRolePrivileges.ps1 -Verify` (plain) PASS on ACME. ACME's installed SpaarkeMaster 1.3.8.0 predates both: after any re-import of a pre-#4025 SpaarkeMaster, re-run both scripts' -Verify. The script's evidence files list role-holder ids: never commit them; keep them only outside any repo. Role changes go through its gate.
- **CI**: Tier 2 `rest` / `api-seam` near their 40-min cap (ISS-081 #3972). Master's dependency audit red on Microsoft.Identity.Web (#4006, ebilling-r1). **rules-engine-r1**: rules columns (sprk_rulesimulation + two sprk_storedfile lookups) ship in SpaarkeMaster; no BFF with its task 210 goes anywhere until it sends the SpaarkeMaster version; H12b gains `docketing-settings` (Deferred when schema absent; owner question: seed on every stamp?).

- Product content owner team (H7b S31): PR #4108 (branch `feat/l2-h7b-product-content-owner-team`, worktree `C:\tmp\wt-h7b-pco`, head `3031fafc1d`, master with P3 merged in), **MERGED 2026-12-11 `42b1e2e9f9`** (owner "Yes, merge on green"; uac-r2 gate accepted; Tier 2 clean apart from the pre-existing skill-length ratchet #4090 clears). Two adversarial passes + re-check, 3 F fixed. L2 5175 passed. NEXT: after + an L2 dev deploy (owner go): confirm S31 does ZERO writes on DEV (rules-engine's script already made the team and role) and send uac-r2 the evidence (counts, no ids). uac-r2 would sign off a follow-up to persist created team/role ids for resume (resume strips only what it recorded creating, re-read against live, quarantine on any difference; ids are server-written run state, never input): not filed yet. ACME: S31 runs on its next H7b apply run (memberless team); flag it in that run's plan.

## Ordering rules (live)
- Nothing goes to ACME past a uac-r2-gated SHA.
- **rules-engine hold (#3971):** no master build containing #3971 goes to ACME (or any stamp) until it has imported the SpaarkeMaster version rules-engine-r1 sends (sprk_eventtype_ref.sprk_catalogkind, sprk_event engine columns, sprk_storedfile.sprk_ruleset + sprk_rulesimulation, sprk_rulesimulation table, sprk_jobtype option 9). Option 9 is not covered by the edge-column probe.
- `Ebilling__StoredFileReconcileEnabled` is never true. Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots. Never apply the intake policies on ACME. No Readers profile on the Ontology Writer or External Collaborators unit's default team.
- L2 never writes `ExternalAccess__FlaggedOfficeEdit__Enabled` or `EmailDocumentFilingAlignment__WritesEnabled`; a person sets each with the owner's go.
- Public-text rule: never describe a security mechanism in a PR, commit or issue.

## Owner decisions open
1. Plan sizing for ACME (U2-L03). Who gets the Billing Administrator role on ACME.
2. Delete the 3 dev-only tables (sprk_patentclassification, sprk_technologyarea, sprk_workassignmenttype; 0 rows, unreferenced) from dev.
3. Worker Graph grant `CrossTenantInformation.ReadBasic.All` (before any Worker deploy with P2).
4. ACME BFF move: ask uac-r2 to gate a pure master SHA now (brings the .NET 10.0.16 Bcl.Cryptography pin; #3971 rules-engine not on master yet) OR wait until P3 merges and move once (P3 build adds the requiredAncestors map ACME's build 256 lacks). Asked 2026-12-10, unanswered.
5. Merge go: #3982 (sidecar SARIF, all green; owner said "Wait"). #4090 MERGED 2026-12-11 `604e525e59` (owner go; the skill-length check passes on the merged result). Temp worktrees wt-p3, wt-h7b-pco, wt-skill-len removed (Remove-WorktreeSafe.ps1).
6. Older: POL-COMMIT-BUDGET severity; seed inactive playbooks; ISS-074 action mirrors; ISS-072 per-key; DirectMessage settings on ACME.

## Issues
ISS-079 #3940, ISS-080 #3965, ISS-081 #3972; earlier: ISS-069 #3753, ISS-070 #3754, ISS-072 #3756, ISS-074 #3763, ISS-075 #3764, ISS-076 #3775, ISS-077 #3779.

## Temp worktrees (remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`)
`C:\tmp\wt-sm136` (release done), `C:\tmp\wt-acme-run`, `wt-l2-fd94`, plus older ones listed in the archived state file; agent worktrees `agent-a4e21a54…`, `agent-abcb08db…`, `agent-a91bfbdb…` (after P2 merges).

## Leftover processes (not ours; owner may stop them)
Six idle leftovers from other sessions (an old `next dev -p 3144` tree, tail/grep watchers) — `py -3 -I scripts/quality/runaway-processes.py` lists them; stop only on the owner's yes.
