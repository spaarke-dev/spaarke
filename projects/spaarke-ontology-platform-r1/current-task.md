# Current Task State — Spaarke Ontology Platform R1

> **Last Updated**: 2026-12-30 (#5004 in progress; dev on build 109) (by context-handoff). Current state only. The previous version, verbatim, with all review detail up to
> 2026-12-23: `notes/handoff-history/current-task-archive-2026-12-24.md`. Standing rules: [`CLAUDE.md`](CLAUDE.md) §3 and §6.
> Decisions: `notes/decisions.md` (to D-243). Deferred work: `notes/defer-issues.md` (check the last DI number there before adding one).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | Issue #5004, decision route part (owner: "Fix it here", 2026-12-30). R1 itself is closed (task 090, 2026-12-04). |
| **Role** | Review changes to `Services/Signals/**`, `Api/Signals/**`, `FinanceBaseValues.cs`, `Services/Signals/Billing/**`, the DecisionWizard UI, the AI notification seam and the `TodoRegardingBuilder` map. Answer peers. Peer messages are not owner approvals. |
| **Status** | In progress in worktree `C:\code_files\wt5004`, branch `fix/ontology-5004-unanswered-rights` (from `fc66cb4352`). Code done and built (0 errors) as a local, unpushed wip commit; no test changed or run; no PR. |
| **Next Action** | Update the tests and continue with the steps under "#5004" below. |

## #5004: an unanswered rights check answers "no permission" (403) instead of "try again" (503)

- **Code (4 files):** `DecisionExec.CallerHoldsOrUnknownAsync` (null = not answered; no caller token = false); `CallerHoldsAsync` and
  `CallerHoldsPrivilegeAsync` throw `CallerCheckNotAnsweredException` when not answered, which the existing check-fault path turns into 503
  `StepFailed` with nothing written; `DecisionCallerRights.CheckAsync` takes `Task<bool?>`, null gives `Unavailable`; `CallerMayDecideAsync`
  uses the new form; one line in `HumanDecisionSignalClose.cs` for the delegate type only.
- **Billing stays as it is in our PR** (its token form still answers "no"). ebilling was told 2026-12-30: they need a nothing-written answer
  first, because their page can read `Unavailable` as "saved in part". Their part follows our merge.
- **Left:** (1) outside the access window the executors now ask the probe's "or unknown" forms, so `DecisionAccessWindowTests.ARequestWithNoWindow_...`,
  the `Probe(...)` helper in `DecisionActionExecutorsTests`, `IntakeApprovalTestBed` and the MCP and auth test probes may need them (call
  `Rig.AnswerAccessWindowFormsFromThePlainQuestions`); (2) new tests: route rights check, executor record right, create privilege, replay
  repair, no token still 403, billing unchanged, each shown to fail on the old code; (3) `Sprk.Bff.Api.Tests` in parallel parts, then ArchTests in
  turn; (4) publish size against master; (5) message uac-r2 the scope; code-review and adr-check; two adversarial passes (auth);
  (6) replace the wip commit (made without hooks) with a normal one, open the PR, uac-r2 reviews, ebilling checks the Finance line;
  (7) after the merge remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`.

## Dev BFF

- **Live: build 109** = master `edbca08cb3` (since 2026-12-29 02:19Z; watch passed, reported by the release coordinator). Previous: build
  108 `7d5e4db55a`. No ontology-owned file changed in 109. The shared code we call was read; the intake, docketing, onboarding and
  Outlook changes themselves were not reviewed.
- **First night on 109, from telemetry (coordinator):** `signal-reevaluation` ran once (02:30Z, success); `system-alert-sweep` 38 of 38;
  `notification-playbook-scheduler` 9 of 9. `todo-assignee-owner-reconciliation` (ours, every 5 minutes) 115 of 115.
- **Job run history is in memory only** (`SchedulingModule`, checked in code): `sprk_backgroundjobrun` is empty by design and history is
  lost on restart. Check job runs in telemetry, not in that table.
- **For the next build check:** master `2a0efe2a6b` has IP changes to `DecisionRecordWriter.cs` and `DecisionActionCatalog.cs` (withdrawal of a
  standing renewal decision; a taken record id that cannot be read now answers `CreateFailed`). Diff read once, no problem seen.
- Builds 101 to 107: the smaller ontology changes were read, no problem found. The large IP and onboarding additions to
  `DecisionRecordWriter.cs` were not reviewed in full at the build check.
- #4566 needs the BFF **before** the Console and the rebuilt Create Matter / Create Project wizards. A BFF rollback to 99 or older must take
  the Console back too.
- #4534 needs `sprk_spaarkeai` and `sprk_recorddecisions` before the BFF, in every environment. On dev both are live per the coordinator's log.
- Still watch, for #4534: 503 on the decision plan of intake approval items; log line "the caller's external flag could not be read".
- **Deployer:** the release coordinator session, no longer uac-r2 (`docs/procedures/release-coordination.md`; owner decision 2026-12-23).
  This replaces the "deploys are uac-r2's" bullet in `CLAUDE.md` §5. We never deploy the BFF.

## Open reviews and waits

- **ebilling PRs 5002 (#4003) and 5006 (#4351)**: agreed 2026-12-30 at `6919c08188` and `6a29554e3a`, on green CI (5006 also on uac-r2's agreement).
- **ebilling #4470**: the Billing Administrator role step is in uac-r2's session, on the owner's go.
- **IP module writer profile (#4551)**: done in source. SpaarkeMaster 1.5.0.0 ships it and #4559 (H7b procedure version 19) merged
  2026-12-25. Securing the IP columns in the source is #4554, still open, not ours.
- **ebilling #4841** (#4482, who published or retired): merged as `5c23b8f816`. The follow-up **#4939** (release order where D-185 applies,
  comment in `ProcedureResolver.ReadVersionsAsync`, a CI step for three Pester suites): merged as `771bf933dc`.
- **ACME update**: answered provisioning-r1 on 2026-12-27 (nothing of ours to wait for; do not run `Deploy-NotificationPlaybooks.ps1`).
  #1493 and #1507 (clean-up of the retired bell notifications) are still open, with no owner or date.
- **Data onboarding task 034, slice 10a** (#4972): merged 2026-12-30 as `9480c4d9ca`.
- **IP module #4948** (stamp step after the create in `DecisionRecordWriter` and `SignalWriter`): approach agreed with conditions,
  2026-12-30, by message. `InquiryReplyTodoCreator.cs` stays unchanged, listed as a guarded exemption (option A). Waiting for their PR number and head; read the diff before the merge. `SignalWriter` stamps nothing at create
  today (#1872, open), so for Signals the step sets the first stamp. `TaskActionCore` is not ours.
- **Data onboarding** (verify): their PRs 041, 045, 046 and 036a come to us before merge; conditions are in the archive (D-240 to D-242).
- **Older ebilling and mcp-r1 sign-off conditions** (verify, before relying on one): in the archive under "Open items".

## Open for the owner

- #1709 (Event modal form and column removal), #3542 and DI-197 #3639, section B checks (#1648, #1718, #2006), test-diet moves,
  ebilling 095f part 2 options. All carried from the archive (verify).
- Leftovers, not deleted: branch `fix/ontology-4367-closure-log` (local and remote); temp folders `C:\t191m`, `C:\t191p`, `C:\t198` (verify).

## Ours, deferred (verify)

DI-144 #2632, DI-145 #2639, DI-146 #2650, DI-147 #2653, DI-148 #2671, DI-149 #2672, DI-154 #2813, DI-155 #2814, DI-198 #3672, DI-199 #3674.

## Working notes

- Branch `docs/ontology-platform-design` has no upstream. Two old `lint-staged automatic backup` stashes are not ours; leave them.
- The repo is public: private access-control detail goes by message only, never on a branch, issue or PR.
- Read CI job logs, not only the check colour, and look for tests elsewhere that pin the changed files.
