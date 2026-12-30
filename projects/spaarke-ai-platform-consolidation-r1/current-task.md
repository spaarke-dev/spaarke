# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-28
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin; master merged in 2026-12-28) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | **#4635** in a pull request (owner 2026-12-28). **#4636** (reopened chat tabs) being built on `work/4636-restored-tabs`; shape agreed with uac-r2. 026 agreed by both owners. 063c waits for "Phase 1 closed". |
| **026 state** | 25 rules on this branch, guard `D7ReviewRuleListGuardTests` passes with the accelerator's corrected skill (spaarke-dev/spaarke#4785 merged). Prompt fixes land in intake's PR. This session saw one line of the nda-01 expected file, so it does not judge that check. |
| **Next action** | (1) Merge the #4635 and docs pull requests under the merge rule. (2) Two small changes agreed by uac-r2, full ArchTests passed, no pull request yet (needs the owner's yes): `fix/session-by-analysis-lookup` at `cd06e8d47c` and `fix/playbook-run-starter-check` at `da78019958`. A conflict when merging master goes back to uac-r2. (3) #4636: browser part and two Opus reviews, then the full SHA to uac-r2. Working notes for it are in the shared notes folder of this session group. |
| **063c** | Worktree `C:\code_files\spaarke-wt-063c`, branch `work/063c-store-delegation`, head `1cbaab5ea4`, pushed, no PR. Intake AGREES at this head (2026-12-27); 8,493 affected tests and 5,008 ArchTests passed. More `Services/Intake` work is coming (`work/intake-041-accept`, maybe 044): do ONE merge at the end and ask intake again at that head. When intake says "Phase 1 closed" (needs the owner's two sign-in checks on dev): merge master, re-run suites and guards, tell uac-r2 about the eight entries removed from `ExternalDocumentNarrowingGuardTests`, open the PR, merge under the merge rule, tell intake which dev build carries it. **No merge and nothing on dev before that; 063d must not merge before intake's synthetic NDA passes.** Never re-drive or change dev runs 085f888e, f323449b, dddd6e7f. No existing intake test file may be edited. |
| **034 / 044 on dev** | Read-only check 2026-12-24: run-row columns exist (`sprk_triggersource`, `sprk_onbehalfofuser`, `sprk_triggeredby` optional). `RecordSync__Enabled` = true. The catch-up job and `SystemRunRecordsEnabled` are not set (off by default); switching either on needs the owner's go through the release coordinator. Reading the search indexes gives 403 for this sign-in: do not work around it. RecordSync run times: Log Analytics workspace `spe-logs-dev-67e2xz`, table AppTraces (query API works; the CLI extension is not installed). |
| **Filed 2026-12-24** | #4635 and #4636. Record sync keeps its run history in memory: `sprk_backgroundjobruns` is empty on dev and its Information logs do not reach the workspace, so 044's run times must come from the admin job page. |

## Open owner questions

- #4233 (chat messages over 2,000 characters); does a search tab take focus from Compose; #4528; #4544 (replace or remove web search).
- Durable Task trial Step B: ask only when `projects/spaarke-durable-workflow-host-r1/notes/step-a-results.md` §6 holds. The contract change (§3 there) follows the 063c move.

## Small items

- Filed 2026-12-27: #4782 (four FR-08 baseline entries without an owner), #4784 (three chat paths outside the dispatcher write no run row; owner decides record or narrow ADR-039). Filed 2026-12-28: #4791 (a chat turn drops the saved workspace tabs; fixed with #4636).
- Answered provisioning-r1 on the ACME update 2026-12-27: nothing of ours to wait for; `Add-PlaybookRunColumns.ps1` and the two files-index fields go in before the BFF.
- #3970 (RecordMatchService removal) still waits for open PR #1507.
- `docs/guides/COPILOT-AGENT-CUSTOMER-IT-ONBOARDING.md:8` points at the retired per-customer steps; #3173 (provisioning-r1) owns the removal.
- Runner comments that name rules-engine-r1 as host owner (`DurableWorkflowContract.cs`, `NoThirdDurableHostGuardTests.cs`): correct with the next runner change.
- Remove with `Remove-WorktreeSafe.ps1`: `C:\code_files\spaarke\.claude\worktrees\agent-a671c574dc41e0f8a`. Leftover `C:\tmp\wt-c3-v140` and local branch `docs/register-c3-v140-live`. Keep `C:\code_files\spaarke-wt-durable-host-trial` until Step B.
- Gated tasks: 027, 063–068, 090.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
