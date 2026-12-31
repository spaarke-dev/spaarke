# Current Task State — Spaarke Ontology Platform R1

> **Last Updated**: 2026-12-31 (#5028 in progress; dev on build 117) (by context-handoff). Current state only. The previous version, verbatim, with all review detail up to
> 2026-12-23: `notes/handoff-history/current-task-archive-2026-12-24.md`. Standing rules: [`CLAUDE.md`](CLAUDE.md) §3 and §6.
> Decisions: `notes/decisions.md` (to D-243). Deferred work: `notes/defer-issues.md` (check the last DI number there before adding one).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | #5028: "who is the caller" not answered says try again (owner: "Yes fix both", 2026-12-31; ebilling has the same go). R1 itself is closed (task 090, 2026-12-04). |
| **Role** | Review changes to `Services/Signals/**`, `Api/Signals/**`, `FinanceBaseValues.cs`, `Services/Signals/Billing/**`, the DecisionWizard UI, the AI notification seam and the `TodoRegardingBuilder` map. Answer peers. Peer messages are not owner approvals. |
| **Status** | Our part is written and committed in worktree `C:\wt5028`, branch `fix/ontology-5028-caller-not-answered`, local HEAD `5dac9fef90` (master `4bd8b74469` merged in). Pushed so far: only `453a3312b5`. No PR yet. |
| **Next Action** | 1. Read the full ArchTests result for `5dac9fef90` (it was running; if lost, run it again, one run at a time on this PC). 2. Re-check the fix diff `453a3312b5..b74432231e` (one scoped Sonnet review). 3. Push, open the PR, bind it with ccd_pr. 4. Send the full SHA to uac-r2 (reviews all) and ebilling (merges it into PR 5065). |

## #5028: our part

- **Split, agreed with ebilling:** ours = `CallerRecordAccessProbe.GetCallerIdentityAsync` plus the commit's first question, the revise-budget plan and the replay.
  ebilling = billing routes in PR 5065 (https://github.com/spaarke-dev/spaarke/pull/5065), on our method. Ours merges first. Review PR 5065 where it touches our files.
- **uac-r2's ruling (relayed by ebilling):** 403, 404 and an empty id = nobody (403 to the person); 401, 429, 5xx, a failed exchange, `{}` or non-JSON = not answered
  (503 `ontology.decision.access_not_checked`). No token = nobody. The PR text must list the replay: the only place that asks again after a write; it stays a
  success, items stay open with `signal_close_not_checked`.
- **Independent review done** on `453a3312b5`: no fix-now finding. Fixed since: the replay lost the first run's other warnings (also on a successful repair);
  a budget read that got no answer said "not found"; tests for a resumed or already recorded review and for an unconfigured server.
- **Tests on `5dac9fef90`:** Signals 6,844 and the other affected groups 6,231 passed, 0 failed. ArchTests: no result yet.
- **Also for the PR:** publish-size delta against a fresh master build. After the merge: remove `C:\wt5028` with `Remove-WorktreeSafe.ps1`.

## #5004: an unanswered access check says "try again" (503), not "no permission" (403)

- **Decision route: done.** PR 5016 (https://github.com/spaarke-dev/spaarke/pull/5016) merged as `6213dafac1c73328b70c4d460c59f3a17562b16d`, all checks green;
  uac-r2 and ebilling agreed. Live on dev in build 117; checked there 2026-12-30, PASS in the Console and on the Record Decisions page.
- **#5004 is closed.** The billing part is PR 5045 (below). The rest, the caller's identity (`GetCallerSystemUserIdAsync` cannot tell "not answered"
  from "no such user"), is #5028: ours and billing's, not started, no owner go yet. Agreed shape:
  https://github.com/spaarke-dev/spaarke/issues/5004#issuecomment-8230611457. uac-r2 reviews at a full SHA; agree with ebilling who builds the shared probe method.
- **ebilling PR 5017 (#3859, two dates to Date Only):** agreed for `Services/Signals` at `79dc579977`. No change in our code.
- **ebilling PR 5022 (#4300, job lock):** merged as `4bd3dc2e1f`; our four job files are as agreed. Not in build 117.
- **ebilling PR 5045 (#5004, billing part):** merged as `003c176341`; `DecisionCallerRights.cs` is as agreed. Not in build 117.
- **IP module PR 5024 (#4948, after-create step):** merged as `bd57b61692`. Its change in `DecisionRecordWriter.cs` and `SignalWriter.cs` is as agreed at `e3745bbe15`.
  The other difference in `DecisionRecordWriter.cs` is PR 5048 (IP data classes and the record-id formula moved out). Not in build 117. From
  that build on, a directly created Signal or Decision Record runs the shared after-create step; check that on dev.

## Dev BFF

- **Live: build 117** = `1e85f4a259104b1c35aee0ea4e3ee0cf6f7b41fe` (server 2026-12-30 21:03Z, Console 21:05Z, `sprk_recorddecisions` 21:06Z; watch result not reported yet).
  In our files only PR 5016 changed since 116 (`e81be54b7c`).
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

- **ebilling PRs 5002 (#4003) and 5006 (#4351)**: agreed at `7a87267a63` and `4aa8bb37dd`, on green CI (5006 also on uac-r2's agreement).
- **ebilling #4470**: the Billing Administrator role step is in uac-r2's session, on the owner's go.
- **IP module writer profile (#4551)**: done in source. SpaarkeMaster 1.5.0.0 ships it and #4559 (H7b procedure version 19) merged
  2026-12-25. Securing the IP columns in the source is #4554, still open, not ours.
- **ebilling #4841** (#4482, who published or retired): merged as `5c23b8f816`. The follow-up **#4939** (release order where D-185 applies,
  comment in `ProcedureResolver.ReadVersionsAsync`, a CI step for three Pester suites): merged as `771bf933dc`.
- **ACME update**: answered provisioning-r1 on 2026-12-27 (nothing of ours to wait for; do not run `Deploy-NotificationPlaybooks.ps1`).
  #1493 and #1507 (clean-up of the retired bell notifications) are still open, with no owner or date.
- **Data onboarding task 034, slice 10a** (#4972): merged 2026-12-30 as `9480c4d9ca`.
- **Data onboarding task 041** (Signals baseline, Don't Monitor, batch term): four questions answered 2026-12-31 by message; we review their PR C in `Services/Signals/**`.
  Our conditions: batch term as a POSITIVE list (null OR in Released ids), refuse on a read fault; neither batch nor flag term in `notExists`; flagged rows
  keep counting in `FinanceBaseValues`, the batch part there is ebilling's decision; planner: Baselined like Acted in Decide, checked before CoreChanged, rows hidden by a guard
  term go into `unjudged` (else the ClearedObserved stamp floods at release), resolvedon = lastevaluated. Open: what closes an open Signal when its record is
  flagged (our proposal: as Baselined, no record; to the owner if it changes D-241).
- **Data onboarding** (verify): their PRs 045, 046 and 036a come to us before merge; conditions are in the archive (D-240 to D-242).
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
