# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-09 (after 64311cc3d9, wave 4c content fix). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535. **Draft PR #3971** (owner said "Open draft PR"), bound to this session, **Auto-fix ON** (owner said "Turn on Auto-fix"): fix CI failures / conflicts / review comments on `<ci-monitor-event>` without asking; merge base in on conflicts (never rebase/force-push); never merge the PR.

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–3b; wave 4a (200, 201, 203, 400); 113, 114, 205, 206, 207, 208, 209, 202 (202 hosted CI run passed on PR 3971). Reviews: `notes/review-wave-3b.md`, `-4a.md`, `-4b.md`, `-4c.md`. Fixes in: C, D, R4a-8 (MG-17, 145 drafts), R4b-1 (earliest ancestor), R4b-2/3, D-206-1/2, G208-08/14, R4c-1 (no change; IP refuses shadowed generics, IP d6a70624aa), R4c-2 (TM renewals at lagging stages) |
| Running | **Wave 4c core fix agent** (opus): R4c-3 core (per-cycle grace origin `anchor`/`due`, default unchanged), R4c-4 (projection duplicate open period), R4c-5 (FromAnchor comment + RV/SA check day-offset+month-grace), K-4c-2 (earliest ancestor also min with parent.dates.filing), then R4c-6 (SA: rule ipTypes within trigger Action scope) and R4c-7 (stage-gate refusal visible in trace). It must NOT touch content; it reports the content change for R4c-3 |
| Next action | On core report: commit by path (Spaarke.Rules/**, tests, schema if changed), `dotnet format whitespace --folder --include <changed .cs>` (CI blocks on it), push. Then dispatch a content agent for R4c-3 content: trademark cycles (US-TM-RENEWAL(-NEXT), S71-TEN-YEAR(-NEXT)) use grace origin `due`; S8 sixth-year grace member per the core report; 29-Feb trademark golden cases (2000-02-29 registration -> period 3 grace end 2030-08-28). Then next startable tasks (run the startable query) - most remaining are blocked (below) or later waves; check 210, 212 deps |
| Blocked (owner) | 302/303 (U-06 HOLD), 305 (#3933 HOLD), 006 (U-10 Excel report), 015 and 211 (U-13) |
| Dispatch rules | Agents run `task-execute`; never commit / TASK-INDEX / current-task / `.claude/` / `Spaarke.sln`. Main session: commit BY PATH with PATH prefixed `C:\code_files\spaarke\node_modules\.bin`; if index shows pre-format copies ("MM"), `git restore --staged -- <paths>` and check `git diff --ignore-cr-at-eol --stat`. Mark ✅ in TASK-INDEX + POML status; `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`; fold hand-offs with scratchpad `fold-*.ps1` (`Add-Hand`, head copied from `fold-fixD.ps1`); `scripts/Validate-TaskPoml.ps1`; push. Format changed .cs before commit |

Startable-tasks query (PowerShell, from `projects/spaarke-rules-engine-r1/tasks`): load every POML, map id → status and `metadata/deps`, print open tasks whose deps are all `completed`.

## Uncommitted right now

- The core fix agent's work only (Spaarke.Rules/**, tests). Line-ending-only "M" entries with empty `--ignore-cr-at-eol` diffs are ignored.

## PR 3971 CI state

- Fixed: Tier 1 Format (six .cs whitespace), scoped-publish-lint and Owner-teams Pester (dropped the tenant-wide publish name from `tests/scripts/Deploy-RulesEventSchema.Tests.ps1`). Content check passed.
- Advisory (not ours, from master via the merge ref): Prettier on `src/client/**`, markdown links in other projects' notes, a `.claude/skills` length cap. No action.

## Coordination state

- **IP module** (session `local_0fe0494b…`): contract 1.4.0; `dates.filing` is the right's own date; `parentChain` to confirm (order, filingDate on every ancestor) when 061 serves it; generic-shadow refusal d6a70624aa on `ip-r1/task-022` (merges after IP 030; they send the merge commit). Allowed generics at US: XX-DES-HD, XX-TM-TRANS, XX-TM-MD. Awaiting: G-1, IP 031 before any engine write, 061 `IIpFactSource`, 050 columns.
- **ebilling-r1**: purpose 100000004 added by data-onboarding; our 303 must add 5 and 6 on top in `$PurposeChoice.Labels` (folded into 303; acked).
- **Onboarding**: D-ON-23 folded; `ImportTriggerPolicy` with onboarding 040. **uac-r2**: §14/§14.1 folded.

## Owner questions

`notes/owner-questions.md`: section B working decisions; section C per-task incl. Q-205-1, Q-206-1..6, Q-207-1..5, Q-208-1..6, Q-209-1..5, G208 follow-ups (MISSING-PARTS unknown filing type, 1.53(g) provisionals, MS-08), R4c-3 trademark grace counsel question, R4b-1 CIP outside chain. Content agent added AWAITING_STATEMENT_OF_USE to renewal start stages without asking (fail-safe) - mention to owner.

## Standing rules

No `git stash`; no `python -` heredocs; prefer Grep/Glob over Bash repo scans; live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model + effort on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*; Helios credentials never copied or quoted.
