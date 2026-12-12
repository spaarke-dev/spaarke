> **ACTIVE 2026-12-10: task 404** (UpdateField allow-list, trust order, held changes + 403 hand-offs: sprk_duedate via EventStateColumns, CloseTask, undo cancel write, OwnedSets row). FULL, opus/high. U-05 ANSWERED: Option A + admin Never/Auto (Auto never over Human). Delegated in two sequential implementer parts (both touch EngineEventWriter): part 1 = Events hand-offs, part 2 = Fields. DEV: full release imported 11:18Z; smoke 5/5 at 13:55Z; SyntheticPortfolio settings set.

# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09 evening (context at 85%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR. After the restart, re-check that the PR is still bound and Auto-fix is still on (`mcp__ccd_pr__get_status`).

> **Owner direction 2026-12-09 (latest, overrides the earlier phase plan where they differ):** (1) use the FULL migrated rule set — promote every migrated draft, all jurisdictions, into a release the engine runs (gaps flagged; unverified rules run with a warning, not held back) — new task 213; (2) get the end-to-end process working on DEV directly via a thin vertical slice instead of waiting for the full Phase 1 PR/CI gates: 301, 305, 401 → 402 → 403 → 700 schema on DEV → slice BFF to DEV (via the uac-r2 gate session) → import the full release → smoke test. Each live DEV step still gets the owner's OK. Content split to a private repo was REVERSED: everything stays in spaarke, pushed as before. Auto-fix stays on for PR #3971.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Through 403; Q-301-1 picker filter (0c8d1b8223); DEV synthetic IP portfolio (6abc01dab9); master merged 4bb002d177 (#4009 single event-state owner, merged + live on DEV in candidate 71); #4009 guard extended to engine stamps (1c20f6b0b2, ArchTests 3185/3185). **DEV applied with owner OK 2026-12-09:** task 700 steps 1–6 (event, policy-store, simulation+storedfile, event-type schemas; sprk_jobtype option 9; rules-files container + role) — notes/task-700-dev-apply-plan.md |
| Running | **uac-r2 F1 fix agent** (opus): run-row tampering on sprk_processingjob type 9 — take RunId/ActionEventId/RightId/PassKey/asOf from payload, refuse createdby != app user, modifiedby != app user → Failed rules.run.tampered, UndoService treats foreign/tampered run as not complete, deleted row handled; keep CompletionActionEnqueuer without caller; known limits into notes/task-401. On report: commit by path, send SHA to uac-r2 |
| Next action | DEV server deploy is owned by uac-r2 (session local_54acf7b0…): owner gives, IN uac-r2's session, the go for candidate 72, then build+deploy go for 73 = 72 + our branch (incl. the F1 fix — required before the smoke test enqueues rules.evaluate), then owner sets Rules__Facts__SyntheticPortfolio__Enabled=true and __AllowedEnvironmentUrls__0=https://spaarkedev1.crm.dynamics.com. uac-r2 access-reviewed 210/213/401/synthetic/305/402/403/Q-301-1: OK. Then ask owner: import 2027.Q1-full-draft (POST /api/rules/releases, SystemAdmin) + the two event-type view filters on DEV, then smoke test (synthetic Actions per notes/dev-synthetic-portfolio.md). Merge gates for PR #3971: SpaarkeMaster export (700 step 10) IN #3971; option-9 -Verify before every BFF deploy (provisioning-r1). ACME held by provisioning-r1 until it imports that SpaarkeMaster |
| Merge note | When merging master after uac-r2 PR #4025 lands: delete the four "OPEN, NOT RULED" Office sprk_ProcessingJob entries in tests/Spaarke.ArchTests/FeatureRolePrivilegeGuardTests.cs IN THAT MERGE COMMIT (else the ratchet fails stale). If #3971 lands first, uac-r2 deletes them in #4025. F1 fix a89ec50c9a + writer-only 1cf9e2560e both ACCEPTED by uac-r2; candidate 73 = 72 + branch @1cf9e2560e awaiting owner build go in uac-r2 |
| Blocked (owner) | 006 (U-10), 015, 211 (U-13). Open: Q-301-2, Q-302-1, Q-303-1..4, Q-304-2, Q-305-2/3, Q-402-1..3, Q-403-1/2, Q-507-1/2, Q-512-1..7, R4c-7. Pester 5.7.1 Pester.ps1 in owner's OneDrive was overwritten+reconstructed (owner told) |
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
