# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09 evening (context at 85%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR. After the restart, re-check that the PR is still bound and Auto-fix is still on (`mcp__ccd_pr__get_status`).

> **Owner direction 2026-12-09 (latest, overrides the earlier phase plan where they differ):** (1) use the FULL migrated rule set — promote every migrated draft, all jurisdictions, into a release the engine runs (gaps flagged; unverified rules run with a warning, not held back) — new task 213; (2) get the end-to-end process working on DEV directly via a thin vertical slice instead of waiting for the full Phase 1 PR/CI gates: 301, 305, 401 → 402 → 403 → 700 schema on DEV → slice BFF to DEV (via the uac-r2 gate session) → import the full release → smoke test. Each live DEV step still gets the owner's OK. Content split to a private repo was REVERSED: everything stays in spaarke, pushed as before. Auto-fix stays on for PR #3971.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–3b; 4a; 113, 114, 202, 205–209, 212, 507, 512, 302, 303, 304, **210 (4bbd7a69af; ebilling-r1 SIGNED OFF incl. b34527c165 gate), 213 full rule set 2027.Q1-full-draft (76700564df + 2aec2103d5, sha256:ac96b139…), 305 (233ec7719e; ebilling + uac-r2 OK), 401 (60f1b380b0 + review fixes ddce1870a5), 301 (2e2e229702)**. Owner answered Q-213-1..3 (deferred out, expiry allowed, renamed) |
| Running | **Task 402** agent (opus/high): executor core + Q-305-1 RecordCreationService refusal + uac-r2 conditions C1–C5 (caller guard on EngineEventWriter; narrow typed EngineRunRoute exemption; person-behind-run; secure/restricted tests) + Communication Create Task test + error codes ≤ 50 chars. On report: commit by path, send SHA to uac-r2 (it runs an Opus pass). **Task 700 prep** agent (sonnet): read-only DEV PlanOnly runbook → notes/task-700-dev-apply-plan.md; then ask the owner per live step. **CI fix**: local commit adding IntentOutcome to IPlanExecutor.cs (index-only, ddce1870a5's RulesRunState named it); verifying build in throwaway worktree C:\code_files\spaarke-wt-rules-verify (remove with scripts/worktree/Remove-WorktreeSafe.ps1 -Force) then push |
| Next action | After 402: 403 (opus/high) → DEV steps with owner OK (700 runbook; BFF via uac-r2 gate; import 2027.Q1-full-draft) → smoke test. Re-run dotnet test tests/Spaarke.ArchTests --filter FullyQualifiedName~ADR010 (301 raised ceiling to 177). Owner decisions to bring with the DEV runbook: Q-301-1 (event-type picker flood; recommend external readers filter catalog rows), DEV IP fact source (recommend synthetic portfolio behind DEV-only switch), Q-305-2/3. Escalated: import trigger-policy gate (no import-batch link; onboarding 040) |
| Blocked (owner) | 006 (U-10), 015, 211 (U-13), #3933 (old 305 hold superseded? check). Open: Q-301-1/2, Q-302-1, Q-303-1..4, Q-304-2, Q-305-2/3, Q-507-1/2, Q-512-1..7, R4c-7 |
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
