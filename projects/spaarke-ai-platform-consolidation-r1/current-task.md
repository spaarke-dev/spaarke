# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-24 (afternoon)
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin; master `3ebc5a3fdb` merged in) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | **063c** (IntakeRunStore delegates its run writes to the runner core) in progress, and 026 (D7-4 rule list) waiting for the accelerator. 015 done. Owner 2026-12-24: "let's continue with substantive work". |
| **026 state** | Draft with intake's two corrections committed (a `conflicts:` form for fallback-passes; no-outside-authority/Replan missing). The D7 rule-list tests pass on it. Merge needs acclerator-r1's answer for the skill side (session offline). |
| **Next action** | (1) Read the adversarial review of 063c and its ArchTests result; fix, commit and push `work/063c-store-delegation`. (2) Publish size, then send intake the diff for agreement. Results so far: the new stored-row tests pass on the old code (9/9); the intake suites give 2,353 passed / 4 skipped on both the old and the moved code. |
| **063c** | Worktree `C:\code_files\spaarke-wt-063c`, branch `work/063c-store-delegation` from master `b2f4973fe0` (**uncommitted**: `IntakeRunStore.cs`, `IntakeRunContracts.cs`, new `tests/integration/data-mutation/Intake/IntakeStoredRunShapeTests.cs`). Intake agreed 2026-12-24: write it now; **no merge and nothing on dev before its "Phase 1 closed"**, its agreement on the final diff, a rebase over any `Intake/**` change, and design §9. Never re-drive or change dev runs 085f888e, f323449b, dddd6e7f. Phase 1 still needs the owner's two sign-in checks as the external test contact (new Front Door NDA with email updates on; requester view of RQST-0025). No existing intake test file may be edited. After the move, 063b's byte-equal tests compare the core with itself; the pin tests and the new stored-row tests carry the proof. |
| **034 / 044 on dev** | Read-only check 2026-12-24: run-row columns exist (`sprk_triggersource`, `sprk_onbehalfofuser`, `sprk_triggeredby` optional). `RecordSync__Enabled` = true. The catch-up job and `SystemRunRecordsEnabled` are not set (off by default); switching either on needs the owner's go through the release coordinator. Reading the search indexes gives 403 for this sign-in: do not work around it. RecordSync run times: Log Analytics workspace `spe-logs-dev-67e2xz`, table AppTraces (query API works; the CLI extension is not installed). |
| **Filed 2026-12-24** | #4635 (chat dispatch runs leave no AI Run record; confirmed in code) and #4636 (restored tabs return saved data without a fresh access check). Record sync keeps its run history in memory: `sprk_backgroundjobruns` is empty on dev and its Information logs do not reach the workspace, so 044's run times must come from the admin job page. |

## Open owner questions

- C2: should the server leave a clause alone when it meets the standard's Fallback, as the Copilot skill does (recommended: yes)?
- #4233 (chat messages over 2,000 characters); does a search tab take focus from Compose; #4528; #4544 (replace or remove web search).
- Durable Task trial Step B: ask only when `projects/spaarke-durable-workflow-host-r1/notes/step-a-results.md` §6 holds. The contract change (§3 there) follows the 063c move.
- State rule in the NDA review (intake's proposal): replace the Model language's state only with a party's home state, and only where the topic's Preferred or If missing line calls for it. A legal reading, so the owner confirms before either text changes. Intake already asked the owner in its session on 2026-12-24 and will pass the answer on: do not ask again.

## Small items

- `docs/guides/COPILOT-AGENT-CUSTOMER-IT-ONBOARDING.md:8` points at the retired per-customer steps; #3173 (provisioning-r1) owns the removal.
- Runner comments that name rules-engine-r1 as host owner (`DurableWorkflowContract.cs`, `NoThirdDurableHostGuardTests.cs`): correct with the next runner change.
- Remove with `Remove-WorktreeSafe.ps1`: `C:\code_files\spaarke\.claude\worktrees\agent-a671c574dc41e0f8a`. Leftover `C:\tmp\wt-c3-v140` and local branch `docs/register-c3-v140-live`. Keep `C:\code_files\spaarke-wt-durable-host-trial` until Step B.
- Gated tasks: 027, 063–068, 070, 090.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
