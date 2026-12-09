# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09, before an owner-requested computer restart. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR. After the restart, re-check that the PR is still bound and Auto-fix is still on (`mcp__ccd_pr__get_status`).

> **Owner direction 2026-12-09 (latest, overrides the earlier phase plan where they differ):** (1) use the FULL migrated rule set — promote every migrated draft, all jurisdictions, into a release the engine runs (gaps flagged; unverified rules run with a warning, not held back) — new task 213; (2) get the end-to-end process working on DEV directly via a thin vertical slice instead of waiting for the full Phase 1 PR/CI gates: 301, 305, 401 → 402 → 403 → 700 schema on DEV → slice BFF to DEV (via the uac-r2 gate session) → import the full release → smoke test. Each live DEV step still gets the owner's OK. Content split to a private repo was REVERSED: everything stays in spaarke, pushed as before. Auto-fix stays on for PR #3971.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–3b; 4a; 113, 114, 202, 205–209, 212, 507, 512, **302 (541233783d), 303 (eabe25620b), 304 (a8b88634b1)**. Owner APPROVED U-06 2026-12-09 with reviewer conditions (b0755667fe). Wave 4c fixes R4c-1..7 done. ebilling-r1 AGREED 302/303 (91c5847b2e). provisioning-r1 no conflict; guide + skill updated (0da09d18e0). ArchTest guard #2833 fixed for relative module paths (6c3a7df037) |
| Running | **Task 210** agent (sonnet/xhigh): release import, rule store, compiled index, BFF skeleton; ALSO extend BFF StoredFileSchema for purposes 100000005/6 + parents sprk_ruleset/sprk_rulesimulation and refuse them on GET /api/finance/files/{id}/content (ebilling-r1 note 2; send that diff to ebilling-r1 for review). Its uncommitted BFF edits may not compile mid-task |
| Next action | 1) PR 3971 ci-monitor event: Arch Tests (full) failed at 0da09d18e0 - read job 148355983460 log (gh api repos/spaarke-dev/spaarke/actions/jobs/148355983460/logs), fix only that, commit only the fix. 2) On 210 report: commit by path, mark done, fold hand-offs (401, 700, 702), message ebilling-r1 for the StoredFileSchema review. 3) Startable query. Awaiting: ontology-r1 review of 302 Signals code (offline, message queued) |
| Blocked (owner) | 305 (#3933 HOLD), 006 (U-10), 015, 211 (U-13). New owner questions: Q-302-1, Q-303-1..4, Q-304-1/2 (row owner: Restricted Content vs Configuration Owners), Q-507-1/2, Q-512-1..7, R4c-7 |
| Dispatch rules | Agents run `task-execute`; never commit / TASK-INDEX / current-task / `.claude/` / `Spaarke.sln`. Main session: commit BY PATH with PATH prefixed `C:\code_files\spaarke\node_modules\.bin`; if the index shows pre-format copies ("MM"), `git restore --staged -- <paths>` and check `git diff --ignore-cr-at-eol --stat`. Mark ✅ in TASK-INDEX + POML status; `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`; fold hand-offs with scratchpad `fold-*.ps1` (`Add-Hand`, head copied from `fold-fixD.ps1`; the restart may clear the scratchpad — the function inserts `<constraint source="...">` right after `<constraints>`); `scripts/Validate-TaskPoml.ps1`; push. Format changed .cs before commit (CI Tier 1 blocks) |

Startable-tasks query (PowerShell, from `projects/spaarke-rules-engine-r1/tasks`): load every POML, map id → status and `metadata/deps`, print open tasks whose deps are all `completed`.

## Uncommitted right now

- Nothing (line-ending-only entries are noise).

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
