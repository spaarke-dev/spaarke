# Current Task State: spaarke-ai-platform-consolidation-r1

> **Last Updated**: 2026-12-24 (afternoon)
> **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1` · **Branch**: `work/spaarke-ai-platform-consolidation-r1` (tracks origin; master `3ebc5a3fdb` merged in) · **Board**: Issue #3667 under Epic #421

## Quick Recovery

| Field | Value |
|---|---|
| **Task** | 026 (D7-4, one NDA review-rule list) in progress; 015 (three AI documents) written and reviewed. Owner 2026-12-24: "let's continue with substantive work". |
| **026 state** | Files: `src/accelerators/core/shared-references/nda-review-rules.md` (20 rules), `tests/Spaarke.ArchTests/D7ReviewRuleListGuardTests.cs`, `notes/026-d7-4-rule-inventory.md`. Builds; a separate script found all 52 quotes. Its ArchTests run was queued behind another session's run (testhost of `C:\code_files\wt-4203`). **Do not merge** before intake and acclerator-r1 agree the list and settle the five differences in the note §"Differences nobody had recorded". Intake was asked on 2026-12-24; acclerator-r1's session is offline. |
| **Next action** | (1) Run `dotnet test tests/Spaarke.ArchTests --no-build --filter "FullyQualifiedName~D7"` in the ArchTests turn, then commit 026. (2) Read intake's two replies (063c on a branch now; the rule list). (3) Finish the check below on unrecorded chat runs. (4) 044 and 034 evidence. No pull request without the owner's word. |
| **063c** | Blocked on intake's "Phase 1 closed". Left: the owner signs in as the external test contact for (1) a fresh Front Door NDA with email updates on and (2) the requester view of RQST-0025; then record 018 closes with intake's 029. Done: the non-NDA triage check and record 008. Asked intake whether 063c may be written on a branch now and merged after. Keep unchanged through the move: `HoldUnsentRunAsync(..., isSameSubmission)`, `IsThisRequestsRun`, the renamed pin test, the concurrent-submit test. 063g rebases over #4534. |
| **034 / 044 on dev** | Read-only check 2026-12-24: run-row columns exist (`sprk_triggersource`, `sprk_onbehalfofuser`, `sprk_triggeredby` optional). `RecordSync__Enabled` = true. The catch-up job and `SystemRunRecordsEnabled` are not set (off by default); switching either on needs the owner's go through the release coordinator. Reading the search indexes gives 403 for this sign-in: do not work around it. RecordSync run times: Log Analytics workspace `spe-logs-dev-67e2xz`, table AppTraces (query API works; the CLI extension is not installed). |
| **To verify** | The 015 review says chat dispatch (Click, Text) and event runs write no `sprk_playbookrun` row, although ADR-039 says every AI run must. Writers found: `PlaybookOrchestrationService`, `AppOnlyAnalysisService`, `DetachedPlaybookRunner`, the contract engine. Confirm in `Services/Ai/Chat/SessionDispatchOrchestrator.cs`; if true, file it (`defer-issues.md` and a GitHub issue). |

## Open owner questions

- C2: should the server leave a clause alone when it meets the standard's Fallback, as the Copilot skill does (recommended: yes)?
- #4233 (chat messages over 2,000 characters); does a search tab take focus from Compose; #4528; #4544 (replace or remove web search).
- Durable Task trial Step B: ask only when `projects/spaarke-durable-workflow-host-r1/notes/step-a-results.md` §6 holds. The contract change (§3 there) follows the 063c move.

## Small items

- To file: a tab's widgetData is restored without a fresh access check.
- ADR-039 still says "Schema extension pending" for the run record; the columns exist (`.claude/` edit, main session).
- `docs/guides/COPILOT-AGENT-CUSTOMER-IT-ONBOARDING.md:8` points at the retired per-customer steps; #3173 (provisioning-r1) owns the removal.
- "Only routing surface" wording remains in `AI-ARCHITECTURE.md` and `playbook-architecture.md`.
- Runner comments that name rules-engine-r1 as host owner (`DurableWorkflowContract.cs`, `NoThirdDurableHostGuardTests.cs`): correct with the next runner change.
- Remove with `Remove-WorktreeSafe.ps1`: `C:\code_files\spaarke\.claude\worktrees\agent-a671c574dc41e0f8a`. Leftover `C:\tmp\wt-c3-v140` and local branch `docs/register-c3-v140-live`. Keep `C:\code_files\spaarke-wt-durable-host-trial` until Step B.
- Gated tasks: 027, 063–068, 070, 090.

## Standing directives

See the project `CLAUDE.md` §2–§6 (binding rules, owner directives, coordination, environment, gotchas).
