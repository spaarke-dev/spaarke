# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09, before an owner-requested computer restart. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR. After the restart, re-check that the PR is still bound and Auto-fix is still on (`mcp__ccd_pr__get_status`).

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–3b; 4a (200, 201, 203, 400); 113, 114, 202, 205, 206, 207, 208, 209, 212 (bundle 2027.Q1-draft, 57d84a4f25), 507 (18b2c49697, dc6e2abc60). Reviews `notes/review-wave-3b.md`, `-4a.md`, `-4b.md`, `-4c.md`. Wave 4c fixes R4c-1..6 and K-4c-2 committed (a8c68bb2e6, 64311cc3d9, aa79bdb7ec) |
| Interrupted by restart | **R4c-7 agent** (opus, stopped mid-work, "updating the five cases"): new informational plan diagnostic `NotStarted` for a cycle start refused by its stage gate, golden runner expectation, `CycleText.cs` wording per grace origin. Its edits are UNCOMMITTED on disk (list below); build/test state unknown. **Task 512 agent** (top-10 jurisdiction signal maps): stopped before writing any file; restart from scratch |
| Next action | 1) Start a fresh opus/high implementer for R4c-7 with the same brief (R4c-7 in `notes/review-wave-4c.md`; decision (a): `NotStarted` informational kind; golden can expect it; update G207-15 negative cases; CycleText per `graceAndWindowFrom`), telling it to CONTINUE from the uncommitted edits listed below: review them, finish, run Spaarke.Rules.Tests, Cli.Tests, ArchTests Rules filter, BFF Rules tests + BFF build, `dotnet format whitespace --folder --include <changed .cs>`, CLI validate/analyze/golden; append the R4c-7 fix-status line; hand-off for 401/405/601. 2) Re-launch task 512 (sonnet/xhigh, same brief as before: US maps are the pattern; unverified codes marked, not guessed; no Helios credentials). 3) Then run the startable-tasks query |
| Blocked (owner) | 302/303 (U-06 HOLD), 305 (#3933 HOLD), 006 (U-10 Excel report), 015 and 211 (U-13); most remaining tasks chain behind 302 or 305 |
| Dispatch rules | Agents run `task-execute`; never commit / TASK-INDEX / current-task / `.claude/` / `Spaarke.sln`. Main session: commit BY PATH with PATH prefixed `C:\code_files\spaarke\node_modules\.bin`; if the index shows pre-format copies ("MM"), `git restore --staged -- <paths>` and check `git diff --ignore-cr-at-eol --stat`. Mark ✅ in TASK-INDEX + POML status; `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`; fold hand-offs with scratchpad `fold-*.ps1` (`Add-Hand`, head copied from `fold-fixD.ps1`; the restart may clear the scratchpad — the function inserts `<constraint source="...">` right after `<constraints>`); `scripts/Validate-TaskPoml.ps1`; push. Format changed .cs before commit (CI Tier 1 blocks) |

Startable-tasks query (PowerShell, from `projects/spaarke-rules-engine-r1/tasks`): load every POML, map id → status and `metadata/deps`, print open tasks whose deps are all `completed`.

## Uncommitted right now (R4c-7 work in progress — do not commit until finished and green)

- Core: `src/server/shared/Spaarke.Rules/Evaluation/Cycles/CyclePlanner.cs`, `Evaluation/RuleRun.cs`, `Evaluation/RuleTypes/CycleScheduleEvaluator.cs`, `Explanation/CycleText.cs`, `Explanation/IntentText.cs`, `Plans/OutcomePlan.cs`, `Timeline/ProjectionRun.cs`
- CLI: `src/server/tools/Spaarke.Rules.Cli/Golden/RuleGoldenSuite.cs`; `content/docketing/README.md`
- Golden: `content/docketing/golden/US/PAT-MAINT/US-PAT-MAINT-FEE.json`, `golden/US/TM/US-TM-RENEWAL.json`, `golden/US/TM/US-TM-S71-TEN-YEAR.json`
- Tests: `tests/unit/Spaarke.Rules.Cli.Tests/**/RuleGoldenSuiteTests.cs`; `tests/unit/Spaarke.Rules.Tests/` `Evaluation/Cycles/CycleScheduleTests.cs`, `Explanation/ExplanationCoverageTests.cs`, `Explanation/IntentSnapshotTests.cs`, `Explanation/RuleSnapshotTests.cs`, four `Explanation/Snapshots/rule.*.txt`, new `Explanation/Snapshots/plan.not-started.txt`, `Plans/OutcomePlanValidationTests.cs`, `Timeline/TimelineProjectionTests.cs`
- Line-ending-only "M" entries (empty `git diff --ignore-cr-at-eol`) are noise; ignore them.

## PR 3971 CI state

- Fixed earlier: Tier 1 Format, scoped-publish-lint, Owner-teams Pester. Content check passed.
- Advisory, not ours (from master via the merge ref): Prettier on `src/client/**`, markdown links in other projects' notes, a `.claude/skills` length cap.

## Coordination state

- **IP module** (session `local_0fe0494b…`): contract 1.4.0; generic-shadow refusal d6a70624aa on `ip-r1/task-022` (merges into their work branch after IP 030; they will send the merge commit). Allowed generics at US: XX-DES-HD, XX-TM-TRANS, XX-TM-MD. Awaiting: G-1, IP 031 before any engine write, 061 `IIpFactSource`, 050 columns, `parentChain` order confirmation.
- **ebilling-r1**: our 303 adds purposes 5 and 6 on top of their 100000004 (folded into 303).
- **Onboarding**: D-ON-23 folded; `ImportTriggerPolicy` with onboarding 040. **uac-r2**: §14/§14.1 folded.

## Owner questions

`notes/owner-questions.md`. Blocking: U-06, #3933, U-10, 015, U-13. Working decisions to confirm: section B incl. Q-507-1 (free-string action code + facade check); AWAITING_STATEMENT_OF_USE added to TM renewal start stages; NotStarted informational diagnostic. Later (counsel/content): section C incl. Q-205..Q-209, R4c-3 (29-Feb trademark grace), Q-507-2 (509 may change model tier for logprobs). Security: rotate the Helios hard-coded credentials at the source.

## Standing rules

No `git stash`; no `python -` heredocs; prefer Grep/Glob over Bash repo scans; live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model + effort on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*; Helios credentials never copied or quoted.
