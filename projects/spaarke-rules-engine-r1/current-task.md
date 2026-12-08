# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08 (after Wave 2). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535 (Board #2, label `spaarke-rules-engine-r1`).

## Quick recovery

| Field | Value |
|---|---|
| UPDATE 2026-12-08 (late) | **Done since:** 104, 105, 106, 110, 112, 115, 204 (all committed + pushed); wave 2 review fixes; wave 3a review (opus) done: findings A-D fixed (one shared signal-map overlap rule), findings 1/2 + coverage diagnostic + diagnostics-only tier sent to the 107 agent; OQ-104-1 working decision (excess fiction after the period; RV033 relaxed for excess kind, done inside 107). **Owner answered:** U-06 HOLD (302/303 blocked), 305 HOLD (#3933), 005 schema gaps ACCEPTED, D-DK-17 = JPS YES, U-11 gate YES (design §17, spec U-02, `notes/owner-questions.md`). **Running:** 107 evaluator (opus; also carries review fixes), 005 migration spike 8-10 (opus). **Next:** commit 107 (check review findings 1/2 + RV033 relaxed + worked example test), then 111 (deps 105,107) and whatever 107 unblocks; commit 005 then 203. Re-list startable tasks with the POML deps query. |
| Activity | `/project-pipeline` Step 5 — **Wave 3 starting**. Wave 1 DONE (9/9, reviewed, fixed). Wave 2 DONE (004, 008, 009, 013, 101, 102, 103, 300; committed + pushed; BFF build 0/0; ArchTests 3106/3106; Rules tests 719, Migration tests 128) |
| Wave 2 review | One adversarial pass (opus) done: no fix-now defect on a live path; F1 (int > 2^53 accepted by RuleJsonConverters but refused by CanonicalJson), F2 (ContentReader throws on lone surrogate instead of diagnostic), K1–K8 latent. **All being fixed by one implementer agent (sonnet high)** — files: Model/CatalogReader.cs, Model/RuleJsonConverters.cs, Canonical/CanonicalJson.cs, Dates/DateChain.cs, Spaarke.Rules.csproj (CA1305/1304/1310 as errors), Canonical/CultureScope.cs (test), Migration/Assemble/{SignalMap,Block,Cycle}Assembler.cs, scripts/rules/Deploy-RulesEventSchema.ps1 + Pester |
| Wave 3 running (background agents) | review-fix agent · **105** validator (sonnet high, new `Validation/`) · **106** plan model + derivation trace (sonnet high, new `Plans/`) · **115** signal-map resolver (sonnet high, new `SignalMap/`) |
| Wave 3 still to start | **104** calendars/roll/fictions (opus high) — start AFTER the review-fix agent lands (K7 touches `Dates/DateChain.cs`; 104 extends the Dates corpus runner). W03b 302/303/305 blocked on U-06 owner sign-off. W03c 005 needs owner acceptance of schema gap decisions |
| Dispatch rules | Concurrent agent cap = **4**. Agents run `task-execute` in this worktree and never commit / never edit TASK-INDEX or current-task. Main session: read report, `git status`, commit task files by path, mark ✅ in TASK-INDEX **and set POML `<status>completed</status>`**, run `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`, fold hand-offs into later POMLs as `<constraint source="task NNN">` (insert after `<constraints>`), re-lint (`scripts/Validate-TaskPoml.ps1`), push |
| Next action | On each completion: commit routine. Review-fix agent → commit "fix(rules-engine): wave 2 review findings", then start 104. After Wave 3a (104/105/106/115): BFF build + full ArchTests, ONE adversarial review of the wave diff, fix, push, checkpoint; present the owner questions below |

## Uncommitted right now

- Agent work in progress only (do not commit until each reports).

## Coordination state

- **IP module** (`IP module design review (spaarke-ip-module-r1)`): fact contract 1.2.0 agreed; U-18 split agreed. Sent task-011 gaps (G-2, Q-1, Q-2, OQ-6, Q-6). Awaiting reply. Pending: 1.3.0 (W5), OQ-2 (blocks 405).
- **ontology-r1**: U-06 review recorded (`notes/policy-store-fit.md` §10.1). Wants the 302 PR and the §3 terminology PR.
- **uac-r2**: `sprk_rulesimulation` review recorded (§10.2). Wants the 305 diff.
- **ebilling-r1**: review recorded (§10.3; storedfile purposes 100000005/6). Wants 302/303/304 + storedfile/bicep PRs.
- **Onboarding**: WP-7 amendment awaits field-mapping-r1 review + owner approval (blocks 416). `sprk_source` Engine = 5 ours.
- Filed **#3933** (pre-existing multi-owner `sprk_event` status/due writes).

## Open owner questions (collected; tell the owner at the end of the wave)

**New from Wave 2:** D-DK-17 = JPS structured outputs over Azure OpenAI, no Content Understanding for R1 (task 013; closes U-02) · U-11 calibration numbers (299 notices zero-error R1 gate, ≥30/type; 598/type for auto-accept; token-probability thresholds 0.999/0.90) · optional CU comparison (needs a dev resource, < $1) · task 102 schema gaps CM-1..CM-6 (`notes/task-102-content-models.md`) · task 101: four STJ-bound duplicate types (decide in 105).
**Carried:** U-05 trust order (A recommended) · U-06 policy-store sign-off (reviews in `notes/policy-store-fit.md` §10) · U-09 `sprk_blockid` · U-17 ADR-038 KEEP paths (`Spaarke.Rules.Tests`, `Spaarke.Rules.Migration.Tests`) · U-21 assign email for engine Tasks · U-22 secure-record aggregate in simulation counts · SV-10 `authored-draft` · task 300 confirmation-state option set + optional columns (values permanent) · task 008 Q1–Q3 · golden cases 011/012/017/030/031/032 · volume Q1–Q6 · task 103 anniversary semantics + months-then-days order · task 004 counsel questions (`notes/migration-spike.md` §14; MS-12 3921/3922 2 days vs 2 months) · confirm live `sprk_eventset` = 0 rows · U-03, U-04, U-07, U-08, U-10, U-12–U-15, U-19 (OQ-2), U-20 · Helios credentials at six locations (`notes/review-helios-docketing-2026-12.md` §6.6).

## Standing rules

No `git stash`; no `python -` heredocs (Bash hangs — PowerShell + script files); live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*.
