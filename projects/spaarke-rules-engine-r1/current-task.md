# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09 evening (context at 85%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR. After the restart, re-check that the PR is still bound and Auto-fix is still on (`mcp__ccd_pr__get_status`).

> **Owner direction 2026-12-09 (latest, overrides the earlier phase plan where they differ):** (1) use the FULL migrated rule set — promote every migrated draft, all jurisdictions, into a release the engine runs (gaps flagged; unverified rules run with a warning, not held back) — new task 213; (2) get the end-to-end process working on DEV directly via a thin vertical slice instead of waiting for the full Phase 1 PR/CI gates: 301, 305, 401 → 402 → 403 → 700 schema on DEV → slice BFF to DEV (via the uac-r2 gate session) → import the full release → smoke test. Each live DEV step still gets the owner's OK. Content split to a private repo was REVERSED: everything stays in spaarke, pushed as before. Auto-fix stays on for PR #3971.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–3b; 4a; 113, 114, 202, 205–209, 212, 507, 512, 302, 303, 304, 210, 213 (2027.Q1-full-draft), 305 (re-confirmed by a fresh review 60cd61318e), 401 (+ fixes), 301, **402 (b2fa9118c1), 403 (fe1113de5a; uac-r2 accepted 402 F4/F3/K)**. Master merged (eea1d60962). #3933 fixed in separate PR #4009 (uac-r2 approved; owner merges). **DEV (owner OK 2026-12-09): task 700 steps 1–4 applied + verified** (event schema, policy store, simulation table + stored-file purposes, event-type columns) — see notes/task-700-dev-apply-plan.md |
| Running | Nothing |
| Next action | Ask owner per live step: (5) `scripts/rules/Deploy-RulesProcessingJobType.ps1 -Apply` (option 9), (6) rules-files container Bicep + Test-EbillingFileStoreRole.ps1, then IP-facts DEV switch (recommend synthetic fixture portfolio behind a DEV-only setting: code task), Q-301-1 picker filter (code task, before import), (11) slice BFF via uac-r2 gate (precondition: sprk_sourceaction live = met), (12) import 2027.Q1-full-draft, smoke test. Pester 5.7.1 `Pester.ps1` in the owner's OneDrive modules was overwritten by the 700-script agent and reconstructed (`param($ScriptBlock) . $ScriptBlock`) — told owner |
| Blocked (owner) | 006 (U-10), 015, 211 (U-13). Open: Q-301-1/2, Q-302-1, Q-303-1..4, Q-304-2, Q-305-2/3, Q-402-1..3, Q-403-1/2, Q-507-1/2, Q-512-1..7, R4c-7 |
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
