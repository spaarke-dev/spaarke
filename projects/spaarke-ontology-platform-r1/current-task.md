# Current Task State — Spaarke Ontology Platform R1

> **Last Updated**: 2026-12-24 ~01:45Z (by context-handoff). Current state only. The previous version, verbatim, with all review detail up to
> 2026-12-23: `notes/handoff-history/current-task-archive-2026-12-24.md`. Standing rules: [`CLAUDE.md`](CLAUDE.md) §3 and §6.
> Decisions: `notes/decisions.md` (to D-243). Deferred work: `notes/defer-issues.md` (check the last DI number there before adding one).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | None. R1 is closed (task 090, 2026-12-04). This session reviews and answers peers. |
| **Role** | Review changes to `Services/Signals/**`, `Api/Signals/**`, `FinanceBaseValues.cs`, `Services/Signals/Billing/**`, the DecisionWizard UI, the AI notification seam and the `TodoRegardingBuilder` map. Answer peers. Peer messages are not owner approvals. |
| **Status** | Waiting. No PR, worktree build or background run of ours is in flight. |
| **Next Action** | When the release coordinator reports master `35ec5014ab` live on dev and its watch passed: move the baseline below, commit, `git push origin HEAD:docs/ontology-platform-design`. |

## Dev BFF

- **Live: build 97** `edd015abb0` (since 2026-12-23 13:13:26Z, GATE PASS). Rollback: build 96 `677b7e8079`.
- **Next: master `35ec5014ab`.** We answered OK on 2026-12-24, on the condition that its CI finishes green ("CI" was still running at the last
  check). Read: the Signals and Decide-lane server diff (#4450, #4463, #4534). Not read: #4550 and #4397's own code. No tests run by us.
- #4534 needs `sprk_spaarkeai` and `sprk_recorddecisions` before the BFF, in every environment. On dev both are live per the coordinator's log.
- After that deploy, watch: 503 on the decision plan of intake approval items; log line "the caller's external flag could not be read".
- **Deployer:** the release coordinator session, no longer uac-r2 (`docs/procedures/release-coordination.md`; owner decision 2026-12-23).
  This replaces the "deploys are uac-r2's" bullet in `CLAUDE.md` §5. We never deploy the BFF.

## Open reviews and waits

- **ebilling #4506** (ISS-083): AGREE at `af350909bf` on 2026-12-24 (clean merge of master `35ec5014ab`), if its CI is green. Re-review only if the head changes. Waits for
  uac-r2 and the owner's go.
- **ebilling #4470**: the Billing Administrator role step is in uac-r2's session, on the owner's go.
- **IP module writer profile**: agreed in design; #4551 is merged and we have not checked it against our conditions: Read and Update, no
  Create, on `sprk_stageid`, `sprk_lifecycle`, `sprk_closedreasonid`, `sprk_keychangebyid` of `sprk_ipright`; only the writer as member; a
  test ties the list to `IpStageChange.NonRoutineCloseColumns`; profile and member exist before the columns are secured.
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
