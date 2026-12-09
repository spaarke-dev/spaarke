# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09, before an owner-requested computer restart. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR. After the restart, re-check that the PR is still bound and Auto-fix is still on (`mcp__ccd_pr__get_status`).

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–3b; 4a (200, 201, 203, 400); 113, 114, 202, 205, 206, 207, 208, 209, 212 (bundle 2027.Q1-draft), 507, 512 (befd24a54d). 44 of 109 tasks done. Wave 4c fixes R4c-1..7 and K-4c-2 all committed (last: 1727f6a65a NotStarted) |
| Running | Nothing. **Autonomous work is exhausted**: the only startable tasks are owner-blocked (006, 015, 211, 302, 303, 305) plus 090 (wrap-up, last) |
| Next action | Wait for owner answers (U-06 unblocks 302/303 and the import/executor chain; #3933 unblocks 305; U-10 006; 015; U-13 211). On an answer: run the startable query and dispatch. PR 3971 CI: GitHub Actions jobs are not starting (account billing / spending limit) - owner fixes billing, then re-run checks; nothing of ours failed |
| Blocked (owner) | 302/303 (U-06 HOLD), 305 (#3933 HOLD), 006 (U-10 Excel report), 015 and 211 (U-13); most remaining tasks chain behind 302 or 305 |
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
