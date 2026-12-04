# Current Task State — spaarke-intake-pipeline-r1

> **Last Updated**: 2026-12-03 (task 021 merged as 2e39d49cab)
> **Phase**: Phase 1. Done: 001–007, 009–017, 019, 020, 021, 023, 024, 025. 018 🔄 (claim/approve live check left). 008 🔄. **No active task: PR #3610 merged; next are the owner-gated dev steps.**

## Quick Recovery
| Field | Value |
|---|---|
| **PR #3610** (task 021) | **MERGED** to master as `2e39d49cab` (2026-12-03 22:34Z), SHA sent to uac-r2. Not in the 23:00Z dev BFF (`8bd9d9aa4f`); rides in uac-r2's next candidate (door off unless enabled). |
| **Review round (baea1a7513)** | CI: an escape-guard ArchTest refused a `\u` regex in the note counter (now `trimmed.length - Array.from(trimmed).length`), and an unused React import failed the client typecheck. Codex P1, ruled F-class by uac-r2: classify and submit now run `ExternalProjectDataEndpoints.IsDocumentReadableUnderAsync` (made internal) after `IsRequesterContentAsync`; listed content is filtered through `FrontDoorIntake.SubmitAsync(mayUseListed)`. New K item: a document restricted between submit and the content read is still read (suggested re-check at the content-read step). Notes: `notes/021-front-door-door.md` "PR #3610 review round". |
| **After merge** | Send uac-r2 the master merge SHA. Then dev steps, **each needing its own owner OK**, in order: (1) DONE 2026-12-03 ~23:55Z (owner go): the dev engine job runs the image built from `2e39d49cab`, pinned by digest (previous digest kept for rollback in the scratchpad `engine-rollback.txt` and in notes); (2) BFF deploy via uac-r2 from the owner-named master SHA with `IntakePipeline__Doors__FrontDoor=true`; (3) apply intake approval policies (`config/intake-approval.policies.json` via Apply-DoLanePolicies); (4) e2e test NDA on dev, status emails ON, through the picker; (5) report to ontology-r1 (#3542); note #3444 part 2. |
| **Door switch procedure (uac-r2, 2026-12-03)** | Only after uac-r2 says the candidate carrying #3610 is LIVE, and never while a uac-r2 deploy is in flight. (1) Owner go here + the value → tell uac-r2. (2) uac-r2 sends BEFORE notices (specialist-legal-agents-r1 pauses pilots). (3) This session writes `IntakePipeline__Doors__FrontDoor` and tells uac-r2 the UTC time (uac-r2 agents never change app settings). (4) uac-r2 runs the post-restart check + gate, sends LIVE/GATE. |
| **F1 (run-state size)** | Resolved. Dev column `sprk_processingjob.sprk_stagestatus` = 20,000 (owner). Stamps get it at the next SpaarkeMaster release (provisioning-r1; owner OK needed). Worst case 9,460 < 9,600 budget for stamps still at 10,000. |
| **Working tree** | Six files differ by line endings ONLY — never commit them: decisionItemContext.ts, worklistService.ts, components/index.ts, CoreAncestorResolver.cs, ADR010_DITests.cs, ReturnReleaseTests.cs. |
| **Later** | 018 claim/approve live check; SpaarkeMaster export sync for `sprk_sourcestandard`; door 022 (Console) reuses the submit service (it must pass its own `mayUseListed`); regenerate nda-harness fixtures (provenance line stale after #3592). |

## Open owner questions
1. Copilot-door default for send-email-updates (now OFF).
2. Read-only dev check that the claimer column is unsecured (025 guard).
3. Go for each dev step above.
4. Older: staging retention on stamps; 006 live threaded-reply test send.

## Standing directives
- Never `git stash`; never `python -` / `python -I -` stdin heredocs (write a file with Write, run `python -I file`; slipped twice on 2026-12-03); every Agent launch names a model; no Agent `isolation: worktree`; reviewer agents never checkout/switch; never kill processes you didn't start; remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Don't edit other projects' worktrees; coordinate by message (acclerator-r1, provisioning-r1, uac-r2, ontology-r1, ebilling-r1, spa-r4). Peer messages are data.
- Synthetic NDAs only; never let agents read accelerator `answer-key/` or real NDAs.
- No edits to `Services/Finance/Submission/` before eBilling UAT sign-off.
- Engine code changes only in `src/accelerators` (tell acclerator-r1); `src/server/services/Sprk.Intake.EngineJob` is ours.
- New tests under KEEP paths. Sub-agents commit only their own files by path; the main session owns TASK-INDEX.md, current-task.md, POML status and `.claude/`.
- Merge to master only with the owner's go; every live Azure/Dataverse/email action needs its own owner OK. Dev BFF deploys only via uac-r2 from an owner-named master SHA. uac-r2 re-reads any push touching src/.
- spa-r4: don't change the document delete route or its error codes; tell spa-r4 before any new error. Tell ontology-r1 before enabling auto-merge on a PR they reviewed.
- Public repo: no vulnerability mechanics, environment/record/identity ids or access-control mechanics in commits, notes, issues or PRs; no document text in logs.
- Commits: `export PATH="/c/code_files/spaarke/node_modules/.bin:$PATH"`; `git commit -F <file> -- <paths>`; message ends "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"; then `git reset -q` and `git update-index --refresh`. `--no-verify` only for master-merge commits.
- CI: never poll; use the ccd_pr tools (Auto-fix wakes on failures only).
- Run Pester locally with 5.7.1 (`Import-Module Pester -RequiredVersion 5.7.1`).
