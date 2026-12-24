# Current Task State — Spaarke Ontology Platform R1

> **Last Updated**: 2026-12-24 (dev on build 100) (by context-handoff). Current state only. The previous version, verbatim, with all review detail up to
> 2026-12-23: `notes/handoff-history/current-task-archive-2026-12-24.md`. Standing rules: [`CLAUDE.md`](CLAUDE.md) §3 and §6.
> Decisions: `notes/decisions.md` (to D-243). Deferred work: `notes/defer-issues.md` (check the last DI number there before adding one).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | None. R1 is closed (task 090, 2026-12-04). This session reviews and answers peers. |
| **Role** | Review changes to `Services/Signals/**`, `Api/Signals/**`, `FinanceBaseValues.cs`, `Services/Signals/Billing/**`, the DecisionWizard UI, the AI notification seam and the `TodoRegardingBuilder` map. Answer peers. Peer messages are not owner approvals. |
| **Status** | Waiting. No PR, worktree build or background run of ours is in flight. |
| **Next Action** | None of our own. When the release coordinator asks about the next dev build, compare it with build 100 for changes to our files and answer. When it is live and its watch passed, move the baseline below and push. |

## Dev BFF

- **Live: build 100** = master `437893234b` (#4566, #4555, #4584; since 2026-12-24 05:28:30Z; CI green, 30-minute watch passed, reported by
  the release coordinator). Previous: build 99 `d5723217e0`. The watch saw 49 requests, no 5xx and no 403, so little new code ran.
- #4566 moved the caller read in `DecisionLookupSearch.cs` into a shared helper; read by us, same results. Not reviewed by us: the Copilot
  record tools and #4555. Watch for failed lookups: log text "Lookup read:".
- #4566 needs the BFF **before** the Console and the rebuilt Create Matter / Create Project wizards. On dev the coordinator put the Console
  back to `35ec5014ab` (04:18:45Z) until build 100 was live; the new Console's deploy is not reported to us yet. A BFF rollback to 99 must
  take the Console back too. No matter or project was created on dev in between, so no links need repair.
- #4534 needs `sprk_spaarkeai` and `sprk_recorddecisions` before the BFF, in every environment. On dev both are live per the coordinator's log.
- Still watch, for #4534: 503 on the decision plan of intake approval items; log line "the caller's external flag could not be read".
- **Deployer:** the release coordinator session, no longer uac-r2 (`docs/procedures/release-coordination.md`; owner decision 2026-12-23).
  This replaces the "deploys are uac-r2's" bullet in `CLAUDE.md` §5. We never deploy the BFF.

## Open reviews and waits

- **ebilling #4470**: the Billing Administrator role step is in uac-r2's session, on the owner's go.
- **IP module writer profile (#4551)**: checked by reading, 2026-12-24. The merged part is right: fixed id, no rows, guard allows Read and
  Update only on the four `sprk_ipright` columns. On master the guard's column list is typed in; the tie to
  `IpStageChange.NonRoutineCloseColumns` (`IpFieldSecurityTargetsGuardTests`) and the script that checks the member first are on
  `work/spaarke-ip-module-r1` (`33cf7d048f`) and come with that merge. Open: provisioning step H7b does not add this member and refuses a
  writer that holds the profile until #4559 merges. The columns are not secured in the source.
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
