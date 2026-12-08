# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08 (after task 201 and wave 3b fix B). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535 (Board #2, label `spaarke-rules-engine-r1`).

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency"; "Yes continue when ready") |
| Done | Waves 1–3a; wave 3b tasks 107, 108, 005, 111, 109 (reviewed: `notes/review-wave-3b.md`); 200, 203, 400, 201 (wave 4a, NOT yet adversarially reviewed as a set) |
| Running | **Fix A** (wave 3b core, opus high): R3b-1..7, 9–11, single public entry point `Evaluator.Evaluate` (Q-108-1), K2 RV warning; also told to update `CycleScheduleTests.UsTrademark_GoldenFixture_1_2_0_Missing` (pinned the 1.2.0 fixture) and `FieldDerivationEvaluatorTests.RepeatedField_GetsDistinctKeys` |
| Next action | On fix A: commit by path (its files: `src/server/shared/Spaarke.Rules/Evaluation/**`, `Plans/PlanIntent.cs`, `Validation/**`, new `Evaluation/MemberDateOrder.cs`, `tests/unit/Spaarke.Rules.Tests/{Evaluation,Validation,Dates}/**`), run Rules + Migration + Cli tests + RulesPurity, scoped re-check of the fix diff, mark R3b rows fixed in review-wave-3b.md, push. Then: R3b-13 fix (cycleDate dimension per parameter set, `ConditionNormalForm.cs`), start 113 + 114, ONE adversarial review of wave 4a (200, 201, 203, 400 + the IpFactMapper link/nationalPhaseEntry changes) |
| Blocked (owner) | 302/303 (U-06 HOLD), 305 (#3933 HOLD), 006 (U-10 Excel report), 015 (push OK + onboarding 002) |
| Dispatch rules | Agents run `task-execute` here; never commit / never edit TASK-INDEX or current-task / never `.claude/` / never `Spaarke.sln`. Main session: read report, `git status`, commit BY PATH with PATH prefixed `C:\code_files\spaarke\node_modules\.bin` (else prettier hook fails, stale index), mark ✅ in TASK-INDEX + POML `<status>completed</status>`, `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`, fold hand-offs as `<constraint source="task NNN">` after `<constraints>` (XML-escape; scratchpad `fold-*.ps1` pattern), `scripts/Validate-TaskPoml.ps1`, push |

Startable-tasks query (PowerShell, from `projects/spaarke-rules-engine-r1/tasks`): load every POML, map id → status and `metadata/deps`, print open tasks whose deps are all `completed`.

## Uncommitted right now

- Fix A's work only (core Evaluation/Validation/Plans + tests). Line-ending-only "M" entries with empty diffs are ignored.

## Coordination state

- **IP module** (`IP module design review (spaarke-ip-module-r1)`, session local_0fe0494b…): fact contract now **1.4.0** (their 88b46465dc; MINOR, our MAJOR-1 gate holds): `dates.allowance`, `dates.nationalPhaseEntry` (PCT national + regional phase only, never falls back to filing); columns arrive with IP task 050 (dev write, owner OK) and are served by 061 — until then both read null (Unknown). IP 061 implements our `IIpFactSource` unchanged; our port must reach master first or 061 carries it byte-for-byte. linkDate: `claimed` only on PRIORITY / US_PROVISIONAL_BENEFIT (done, 20875fb229). G-1 still on the owner's later list (we keep fail-safe Unknown). No "Priority" filing code (relational: incoming claimed link or `family.firstFilingRightId`). Sent them `notConvertedOffices` lists (UM 152 rules / 99 offices; provisionals: recommend AU/IN/NZ/ZA only, verified) — awaiting code widening (seed write needs owner OK), then re-run migration. **Awaiting:** IP task 017 lists (wave 5, needs owner go); IP 031 before any engine write.
- **Onboarding**: D-ON-23 trigger policy confirmed by owner, folded into 401, 415, 416, 608; `ImportTriggerPolicy` lands with onboarding task 040.
- **uac-r2**: absent-record rules and change-set partition ruling folded (notes/ip-contract-alignment.md §14, §14.1).
- **ontology-r1 / uac-r2 / ebilling-r1**: reviews in `notes/policy-store-fit.md` §10; they want PRs for 302/303/304/305 (held). Filed **#3933**.

## Owner questions

Ranked list: `notes/owner-questions.md`. Answered: U-06 HOLD, 305 HOLD, 005 gaps ACCEPTED, D-DK-17 = JPS, U-11 gate YES, U-22, IMP-1/D-ON-23. Working decisions to confirm in section B (incl. Q-203-1 88.6% conversion). Section C holds per-task questions (108, 109, 111, 200, 201, 203, 400, R3b-1).

## Standing rules

No `git stash`; no `python -` heredocs (PowerShell + script files, `python -I`); Bash `git ls-files`/`find` over the repo can time out while agents build — prefer Grep/Glob; live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model + effort on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*; Helios credentials never copied or quoted.
