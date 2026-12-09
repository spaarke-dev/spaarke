# Current Task State — `customer-provisioning-orchestration-r1`

> **Format**: CURRENT state only, REWRITTEN at each checkpoint (≤ 10 KB) — never prepend. Standing rules → project `CLAUDE.md` §2/§3/§4/§6. Previous state: `notes/handoff-history/current-task-2026-12-06-archived-2026-12-09.md` (and `current-task-archive-2026-12-05.md`), git history.

> **Last Updated**: 2026-12-09 ~04:30Z (checkpoint at 85% context). **NEXT ACTION:** wait for the implementer agent (K2 + K1 + round-trip test on the P2 branch); verify its commit; send it to uac-r2 for the scoped diff check; confirm #3973 CI (ArchTests + every check terminal/green, read job logs); then ask the owner "Merge #3973?". Owner question OPEN: "Start the ACME run that imports SpaarkeMaster 1.3.8.0, keeping its current BFF?" (asked, unanswered).
>
> **P2 status update:** uac-r2 gate on `5c28ab7476..d58bed1368` = all 5 PASS, **APPROVED with 2 conditions before the owner's merge go**: K2 — when a flag was written this pass, re-probe freshness right before the switch write (failed probe = not fresh), with tests; K1 minimum — the `h11b-other-tenant-guests-review` remedy tells the operator to re-read the list right before advancing (the stronger fix is ISS-082 #3978); plus one serialization round-trip test (AdvanceRequestedAt + the two new InterStepState fields). An implementer agent (opus) is doing all three on the P2 branch now. Fix commits so far: `a07eaecd61` (5 gate items), `d58bed1368` (guide + skill). PR body updated. ACME pre-checks for uac-r2 (b) #3722 0 unknown / (c) no sprk_ip* tables / (d) both person-set settings unset on both slots — PASS, sent; (a) the edge probe runs after the ACME import.

## 🎯 Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Keep the ACME demo current with dev (owner 2026-12-05). Close dev→stamp parity gaps. Build the Billing Administrator automation P1/P2/P3 (owner "Yes, automate it", "Yes, build all three"; External Collaborators unit on EVERY stamp — "Yes follow recommendation"). |
| **Session** | Desktop session; main worktree here (branch `work/customer-provisioning-orchestration-r1`, pushed). |
| **SpaarkeMaster 1.3.8.0** | PR #3966 MERGED as `994d4e9940` (owner "Yes, merge #3966"). PUBLISHED (owner "Yes, publish 1.3.8.0"): run 48211640393; `dataverse-solutions-latest.json` read back = 1.3.8.0, managed sha256 `037d20a0…`, manifest `dataverse-solutions-2026.12.09-417-1.json`. Contents: MatterHeader PCF REMOVED, theme r3 command bars, Billing Admin #3818 grants (only role change; uac-r2 + ebilling-r1 approved), #1709 views, audit on `sprk_documentfilingpending`, 36 code pages + 10 PCF from master `d2b48b089e`. NOT in it: 3 dev-only tables, IP tables, data-onboarding batch columns. Release worktree `C:\tmp\wt-sm136` (branch release/spaarkemaster-1.3.8.0) can now be removed. Follow-up: record publish run 48211640393 in the 1.3.8.0 release-log row (next docs PR / next release). |
| **P1** | MERGED #3925 `d2b48b089e` (`config/billing-admin-role-grants.json`). |
| **P2** | PR **#3973** (branch `feat/l2-p2-external-collaborators`, worktree `C:\code_files\spaarke\.claude\worktrees\agent-a91bfbdb816d439a0`, tip `5c28ab7476` + fixes in progress). H7b step 17 (External Collaborators unit/team/role), new H11b (guest external flag; switches only on proven-fresh stamps, else owner-go gate; never writes FlaggedOfficeEdit / EmailDocumentFilingAlignment__WritesEnabled — guard test + runtime refusal in ArmAppServiceSettingsWriter), intake key `customerStaffSystemUserIds`, Worker Graph role `CrossTenantInformation.ReadBasic.All`, skill lines added. History: 2 adversarial reviews → fixes A–H → re-check → fix `24f0fb1aff` → uac-r2 gate: **CHANGES REQUESTED** (5 items). An implementer agent (opus) is fixing them: (1) wholesale guard counts only domain-resolved Customer rows; (2) step 8 required whenever ANY guest has sprk_isexternal=true on a not-proven-fresh stamp; (3) `upgradeOfProvisionedOn` = not fresh; (4) new gate `h11b-other-tenant-guests-review` before the first write on not-fresh stamps (ids+counts only); (5) reject non-ASCII before lowercasing. Then: verify the commit, add the new gate to the skill's manual-gate list, add the "classified by domain, not home tenant" known limit to the PR body, send the commit to uac-r2 for its scoped re-check. Merge = uac-r2 PASS + every check green + owner go. |
| **P2 pre-merge flags (in PR body)** | Existing-stamp upgrade runs (ACME too) stop at owner-go until §7.7 steps 5–8 are done; fresh stamps always hit the field-security gate until #3940 (ISS-079); the Worker needs `CrossTenantInformation.ReadBasic.All` granted (live owner OK; agents never grant it) before any Worker deploy with P2. |
| **P3** | Not started: the role step + CI manifest SHA / `requiredAncestors` check; builds on the P2 branch after P2 settles. |
| **ACME** | Last run `da05e524` Completed 2026-12-06 (BFF 582fa06fa7, SpaarkeMaster 1.3.6.0, H7b 14). Next, EACH with its own owner go, in order: (1) import SpaarkeMaster 1.3.8.0 — an ACCESS CHANGE (held "Restricted when saved" email documents drop to the inherited level); Matter forms already checked (managed layer only); Remove-EbillingRateCardCoreLookups report already done; (2) BFF move to a uac-r2-gated SHA — `87838be08e` (candidate 69) or `4db44d0870` (68) — in the SAME run as the import (#3777 (c): a BFF containing 154 only with ≥ 1.3.7.0); before it re-run the #3722 unknown-access count; (3) `Deploy-EbillingBillingAdminRole.ps1` (after the BFF, before `Ebilling__Enabled=true`). Runs go through `/provision-environment`; confirmation phrase typed by the owner. **uac-r2 needs before (2), read-only, results sent to it:** (a) edge-column probe `Deploy-BffApi.ps1 -ProbeOnly -DataverseUrl <acme> -PublishPath <build api-publish>` from branch `fix/bff-deploy-edge-column-probe` @ `4e8ca365e5` (#3963 not merged), builds `C:/wtdep69` (87838be08e) / `C:/wtdep68` (4db44d0870), own user sign-in, every column present or (2) stops — run AFTER the import; (b) #3722 unknown-access count; (c) ACME has no `sprk_ipfamily` / `sprk_ipright` tables (#3955); (d) `EmailDocumentFilingAlignment__WritesEnabled` and `ExternalAccess__FlaggedOfficeEdit__Enabled` unset/false on ACME (names + whether true only; never print other settings). |
| **Peers told** | uac-r2, ebilling-r1, word-add-in-r1, data-onboarding-r1: 1.3.8.0 merged + published. |

## Coordination items (live)

- **data-onboarding-r1**: #3965 = **ISS-080** (H9 + deploy-bff-api.yml skip the edge-column probe; build after #3963 merges; send uac-r2 the design first). HOLD: no BFF carrying the import-batch edge goes to ACME until ACME has a SpaarkeMaster with the batch columns AND `Setup-OnboardingBatchSchema.ps1 -VerifyOnly` passes there. Their batch columns go into SpaarkeMaster source by their own PR (no version bump), shipped by the next release; they rebase on 994d4e9940.
- **uac-r2**: dev BFF live `87838be08e` (candidate 69; rollback 4db44d0870). It runs every dev BFF deploy. Role changes go through its gate.
- **CI**: Tier 2 `rest` / `api-seam` shards run at their 40-min cap → **ISS-081 #3972** (needs an owner outside this project). `DataverseEntitySchemaTests` ×2 fail on master (#2060, fix PR #3962 by the quality-alert owner).

## Ordering rules (live)
- Nothing goes to ACME past a uac-r2-gated SHA.
- `Ebilling__StoredFileReconcileEnabled` is never true. Keep `WorkforceIdentity__CustomerTenantIds__0` on both slots. Never apply the intake policies on ACME. No Readers profile on the Ontology Writer or External Collaborators unit's default team.
- L2 never writes `ExternalAccess__FlaggedOfficeEdit__Enabled` or `EmailDocumentFilingAlignment__WritesEnabled`; a person sets each with the owner's go.
- Public-text rule: never describe a security mechanism in a PR, commit or issue.

## Owner decisions open
1. ACME steps (1)–(3) above.
2. Delete the 3 dev-only tables (sprk_patentclassification, sprk_technologyarea, sprk_workassignmenttype; 0 rows, unreferenced) from dev.
3. Worker Graph grant `CrossTenantInformation.ReadBasic.All` (before any Worker deploy with P2).
4. Older: POL-COMMIT-BUDGET severity; seed inactive playbooks; ISS-074 action mirrors; ISS-072 per-key; DirectMessage settings on ACME.

## Issues
ISS-079 #3940, ISS-080 #3965, ISS-081 #3972; earlier: ISS-069 #3753, ISS-070 #3754, ISS-072 #3756, ISS-074 #3763, ISS-075 #3764, ISS-076 #3775, ISS-077 #3779.

## Temp worktrees (remove only with `scripts/worktree/Remove-WorktreeSafe.ps1`)
`C:\tmp\wt-sm136` (release done), `C:\tmp\wt-acme-run`, `wt-l2-fd94`, plus older ones listed in the archived state file; agent worktrees `agent-a4e21a54…`, `agent-abcb08db…`, `agent-a91bfbdb…` (after P2 merges).

## Leftover processes (not ours; owner may stop them)
Six idle leftovers from other sessions (an old `next dev -p 3144` tree, tail/grep watchers) — `py -3 -I scripts/quality/runaway-processes.py` lists them; stop only on the owner's yes.
