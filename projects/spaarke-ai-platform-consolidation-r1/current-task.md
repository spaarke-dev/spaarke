# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-27
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin; master merged in 2026-12-27 at `2a9dcdd2a0`) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | **#4635** (chat-started AI runs write no `sprk_playbookrun` row): being written, see the next row. Also waiting: 063c on intake's "Phase 1 closed"; 026 on accelerator-r1. 070 done 2026-12-27. |
| **026 state** | Draft on this branch with 21 rules, including the owner's state rule (2026-12-25, relayed by intake: a party's home state only, and only where Preferred or If missing calls for it). C2 decided by the owner 2026-12-25: the server accepts a clause at the Fallback; intake corrects its prompt. Merge needs acclerator-r1's answer for the skill side: asked 2026-12-27 (`local_733112e7-19ce-4e32-bf88-fa257400f6a8`, session is live). This session saw one line of the nda-01 expected file, so it does not judge that check. |
| **Next action** | Worktree `C:\code_files\spaarke-wt-4635`, branch `fix/4635-chat-run-records` (from master `5dec955e46`, no commit yet). In `Services/Ai/Chat/SessionDispatchOrchestrator.cs`: move the body of `DispatchAsync` to a private iterator and wrap it in try/finally; one row per run, written ONCE at the end through `PlaybookRunRecordStore.TryWriteRunAsync` (Person, kind Prompted or Coded, Binding, Action, host record with its table logical name, correlation id; no arguments and no content). Starter from `ICallerSystemUserResolver` and `IHttpContextAccessor`; all three are optional constructor parameters. The run begins right before the executor, so rejected, suspended and input-failure dispatches write nothing. States: stored = Completed; output not stored = Completed + `playbook.run-save-failed`; failure = Failed + `playbook.run-failed`; client gone = Cancelled. Decision: ADR-039 says every run is recorded, so no switch; one write (not two) keeps volume and delay down, and a crash mid-run leaves no row. Then: seam tests (prompted, coded, failed, cancelled, suspended, rejected, failed write), full affected suites, ArchTests, publish size, one adversarial review, notice to mcp-r2 (run rows are its table), push. Ask the user before opening the PR. |
| **063c** | Worktree `C:\code_files\spaarke-wt-063c`, branch `work/063c-store-delegation`, head `1cbaab5ea4`, pushed, no PR. Master `5dec955e46` is merged in (intake 041 and 043). Source patch line for line the one intake agreed at `aa4d832c3d`; at this head Intake, runner and Communication tests 8,493 passed / 0 failed / 6 skipped; full ArchTests were started and their result was not read yet. **To do: send intake the new head**, because master changed `Services/Intake`. When intake says "Phase 1 closed": merge master, re-run the intake suites and guards, tell uac-r2 about the eight entries removed from `ExternalDocumentNarrowingGuardTests`, open the PR, merge under the merge rule, tell intake which dev build carries it. **No merge and nothing on dev before that; 063d must not merge before intake's synthetic NDA passes.** Never re-drive or change dev runs 085f888e, f323449b, dddd6e7f. Phase 1 needs the owner's two sign-in checks as the external test contact (new Front Door NDA with email updates on; requester view of RQST-0025). No existing intake test file may be edited. |
| **034 / 044 on dev** | Read-only check 2026-12-24: run-row columns exist (`sprk_triggersource`, `sprk_onbehalfofuser`, `sprk_triggeredby` optional). `RecordSync__Enabled` = true. The catch-up job and `SystemRunRecordsEnabled` are not set (off by default); switching either on needs the owner's go through the release coordinator. Reading the search indexes gives 403 for this sign-in: do not work around it. RecordSync run times: Log Analytics workspace `spe-logs-dev-67e2xz`, table AppTraces (query API works; the CLI extension is not installed). |
| **Filed 2026-12-24** | #4635 (chat dispatch runs leave no AI Run record; confirmed in code) and #4636 (restored tabs return saved data without a fresh access check). Record sync keeps its run history in memory: `sprk_backgroundjobruns` is empty on dev and its Information logs do not reach the workspace, so 044's run times must come from the admin job page. |

## Open owner questions

- #4233 (chat messages over 2,000 characters); does a search tab take focus from Compose; #4528; #4544 (replace or remove web search).
- Durable Task trial Step B: ask only when `projects/spaarke-durable-workflow-host-r1/notes/step-a-results.md` §6 holds. The contract change (§3 there) follows the 063c move.

## Small items

- Task 070's map is on this branch only; its register-only PR is not opened.
- Four FR-08 baseline entries (`McpAndAssistantFacadesOnlyRatchetTests.cs:84-91`) name finished task 050 as their remover; they need an owning issue.
- #3970 (RecordMatchService removal) still waits for open PR #1507.
- `docs/guides/COPILOT-AGENT-CUSTOMER-IT-ONBOARDING.md:8` points at the retired per-customer steps; #3173 (provisioning-r1) owns the removal.
- Runner comments that name rules-engine-r1 as host owner (`DurableWorkflowContract.cs`, `NoThirdDurableHostGuardTests.cs`): correct with the next runner change.
- Remove with `Remove-WorktreeSafe.ps1`: `C:\code_files\spaarke\.claude\worktrees\agent-a671c574dc41e0f8a`. Leftover `C:\tmp\wt-c3-v140` and local branch `docs/register-c3-v140-live`. Keep `C:\code_files\spaarke-wt-durable-host-trial` until Step B.
- Gated tasks: 027, 063–068, 090.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
