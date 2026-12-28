# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-28
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin; master merged in 2026-12-27 at `2a9dcdd2a0`) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | **#4635** finished and checked, waits for the owner's yes to a PR. **#4636** taken by this project; shape agreed with uac-r2, no code yet. 026 agreed by both owners. 063c waits for "Phase 1 closed". |
| **026 state** | 25 rules on this branch, guard `D7ReviewRuleListGuardTests` passes with the accelerator's corrected skill (spaarke-dev/spaarke#4785 merged). Prompt fixes land in intake's PR. This session saw one line of the nda-01 expected file, so it does not judge that check. |
| **Next action** | (1) Owner answers: PRs for #4635 and for this branch's finished docs and rule list; how generated results behave in a reopened tab. (2) `fix/session-by-analysis-lookup` (worktree `C:\code_files\spaarke-wt-byanalysis`): the lookup of a session by Analysis asks for the caller's Read on the Analysis and returns the caller's own session; one Opus review, then the full SHA to uac-r2. (3) #4636: send uac-r2 the remaining rows. Shape and conditions are in the shared notes folder, `4636-private-shape.md`. **The repository is public: keep that detail out of git, issues and PRs.** #4635: head `cfda695486`, ArchTests 5,008 passed, publish +2,744 bytes compressed against master. |
| **063c** | Worktree `C:\code_files\spaarke-wt-063c`, branch `work/063c-store-delegation`, head `1cbaab5ea4`, pushed, no PR. Intake AGREES at this head (2026-12-27); 8,493 affected tests and 5,008 ArchTests passed. More `Services/Intake` work is coming (`work/intake-041-accept`, maybe 044): do ONE merge at the end and ask intake again at that head. When intake says "Phase 1 closed" (needs the owner's two sign-in checks on dev): merge master, re-run suites and guards, tell uac-r2 about the eight entries removed from `ExternalDocumentNarrowingGuardTests`, open the PR, merge under the merge rule, tell intake which dev build carries it. **No merge and nothing on dev before that; 063d must not merge before intake's synthetic NDA passes.** Never re-drive or change dev runs 085f888e, f323449b, dddd6e7f. No existing intake test file may be edited. |
| **034 / 044 on dev** | Read-only check 2026-12-24: run-row columns exist (`sprk_triggersource`, `sprk_onbehalfofuser`, `sprk_triggeredby` optional). `RecordSync__Enabled` = true. The catch-up job and `SystemRunRecordsEnabled` are not set (off by default); switching either on needs the owner's go through the release coordinator. Reading the search indexes gives 403 for this sign-in: do not work around it. RecordSync run times: Log Analytics workspace `spe-logs-dev-67e2xz`, table AppTraces (query API works; the CLI extension is not installed). |
| **Filed 2026-12-24** | #4635 (chat dispatch runs leave no AI Run record; confirmed in code) and #4636 (restored tabs return saved data without a fresh access check). Record sync keeps its run history in memory: `sprk_backgroundjobruns` is empty on dev and its Information logs do not reach the workspace, so 044's run times must come from the admin job page. |

## Open owner questions

- #4233 (chat messages over 2,000 characters); does a search tab take focus from Compose; #4528; #4544 (replace or remove web search).
- Durable Task trial Step B: ask only when `projects/spaarke-durable-workflow-host-r1/notes/step-a-results.md` §6 holds. The contract change (§3 there) follows the 063c move.

## Small items

- Task 070's map is on this branch only; its register-only PR is not opened.
- Filed 2026-12-27: #4782 (four FR-08 baseline entries without an owner), #4784 (three chat paths outside the dispatcher write no run row; owner decides record or narrow ADR-039).
- Answered provisioning-r1 on the ACME update 2026-12-27: nothing of ours to wait for; `Add-PlaybookRunColumns.ps1` and the two files-index fields go in before the BFF.
- #3970 (RecordMatchService removal) still waits for open PR #1507.
- `docs/guides/COPILOT-AGENT-CUSTOMER-IT-ONBOARDING.md:8` points at the retired per-customer steps; #3173 (provisioning-r1) owns the removal.
- Runner comments that name rules-engine-r1 as host owner (`DurableWorkflowContract.cs`, `NoThirdDurableHostGuardTests.cs`): correct with the next runner change.
- Remove with `Remove-WorktreeSafe.ps1`: `C:\code_files\spaarke\.claude\worktrees\agent-a671c574dc41e0f8a`. Leftover `C:\tmp\wt-c3-v140` and local branch `docs/register-c3-v140-live`. Keep `C:\code_files\spaarke-wt-durable-host-trial` until Step B.
- Gated tasks: 027, 063–068, 090.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
