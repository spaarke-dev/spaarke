# Current Task State — Spaarke Ontology Platform R1

> **Last Updated**: 2027-01-01, evening (onboarding 045 design answered) (by context-handoff). Current state only. The previous version, verbatim, with all review detail up to
> 2026-12-23: `notes/handoff-history/current-task-archive-2026-12-24.md`. Standing rules: [`CLAUDE.md`](CLAUDE.md) §3 and §6.
> Decisions: `notes/decisions.md` (to D-243). Deferred work: `notes/defer-issues.md` (check the last DI number there before adding one).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Task** | None active. #5028, our part, is merged (below). R1 itself is closed (task 090, 2026-12-04). |
| **Role** | Review changes to `Services/Signals/**`, `Api/Signals/**`, `FinanceBaseValues.cs`, `Services/Signals/Billing/**`, the DecisionWizard UI, the AI notification seam and the `TodoRegardingBuilder` map. Answer peers. Peer messages are not owner approvals. |
| **Status** | PR 5078 (https://github.com/spaarke-dev/spaarke/pull/5078) merged 2026-12-31 as `d58e36e650e68470ec9503824cd8d81b1132038c`; uac-r2 agreed at `5dac9fef90`. Live in build 121; **checked on dev 2026-12-31, PASS** (one decision and an identical repeat: one record, `replayed` true, no warnings). |
| **Next Action** | Nothing active, no open owner question of ours. Wait for, and then do: (1) onboarding PR 036a: review before the merge; (2) the measured pass of one record on dev, with the live check of 046; (3) notice of a new dev build: compare our files with the list under "Reviewed since build 121" and move the baseline. |

## Onboarding 046 (set and clear Don't Monitor): design answered 2026-12-31, check these in the PR

- **A, OK:** server compares `confirm` with the full result; codes the person may not see are shown as a number; `PastDue` shown; the confirmed numbers (no policy codes) in the clear's Decision Record.
- **C, OK:** own 90 s limit told apart from a caller who went away; time of one record measured on dev before the live step (no cursor: a repeat starts at the first policy).
- **D, changed:** look for the keyed record FIRST (a late repeat must not set the flag again); everything that can refuse the record runs before the flag write; flag written with the row version; derived record id; "newest decision" compares the value; the record does not say who set a flag that was already there (the "newest decision" part is replaced by A below).
- **E, agreed by all three: in the WRITER** (our topology version is withdrawn). Only `sprk_regardingbudget` becomes a stamp source, Decision Record only. Budget with matter and project is not refused; no core, no budget, or a revision whose own matter differs = refused before the flag. Accepted limit: the stamp does not follow a later move of the budget.
- **E, check in the PR:** (1) the budget's result is handed on with `For` set to the revision, otherwise `StampAsync` ignores it and writes no stamp, without an error; test through the real `StampAsync`. (2) a `sprk_recordtype_ref` row for `sprk_budgetrevision` (none on dev 2026-12-31), for every environment, in the owner's request; the stamp job leaves typed and untyped records alone.
- **Also check:** the request leaves `AssigneeSystemUserId` empty (all ten tables), with a test on a budget with matter and project. The `monitoring.flag.*` records are not listed in the Decided tab; no reader of ours treats an empty core pair as "no restriction" (read 2026-12-31).
- **uac-r2 agreed to the `For` change 2026-12-31:** only in that one place of the writer, after its checks, with a comment; no helper and no change of the resolver's behaviour. Listing `monitoring.flag.*` in the Decided tab later goes to uac-r2 first (it would show the person's reason).
- **Changed after their first review, agreed 2027-01-01:** (A) no shortcut any more: every new request id writes a record, also when nothing changes ("the flag already had this value when this request ran"; facts say `flagChanged: false`; a clear with the flag already off holds no numbers). (B) a second number for one record, "stand as baselined when the flag was cleared"; `Baselined` stays (the cap uses it). Check in the diff: `baselinedSubjects` in `BaselinePolicyAsync` is built only from subjects in `notLive` (today it holds live ones too, harmless because `PastDue` filters again).
- **On dev since 2027-01-01 02:37Z WITHOUT the owner's yes** (their script run by mistake without `-DryRun`): both lookups on `sprk_decisionrecord` and the `sprk_budgetrevision` type row. Seen read only: settings like the other subject lookups, no record uses them. The owner decided 2027-01-01: keep them.
- **Writer role:** we agreed to `prvAppendTosprk_BudgetRevision` (Global) in the role SOURCE. Live on dev since 2027-01-01 (see Next Action). Any other environment needs it before the build that writes these records.

## #5028: "who is the caller" not answered says "try again"

- **Our part is merged:** `CallerRecordAccessProbe.GetCallerIdentityAsync` (known / nobody / not answered), used by the commit's first question, the revise-budget
  plan and the replay. ebilling's part, PR 5065 (https://github.com/spaarke-dev/spaarke/pull/5065), merged as `14e19b9639` on our method. **#5028 is closed.**
- **uac-r2's ruling:** 403, 404 and an empty id = nobody; 401, 429, 5xx, a fault, a failed exchange, `{}` or non-JSON = not answered; no token = no.
  A further caller of the method on a write path asks before its first write.
- Local branch `fix/ontology-5028-caller-not-answered` is merged; its worktree is removed.

## #5004: an unanswered access check says "try again" (503), not "no permission" (403)

- **Decision route: done.** PR 5016 (https://github.com/spaarke-dev/spaarke/pull/5016) merged as `6213dafac1c73328b70c4d460c59f3a17562b16d`, all checks green;
  uac-r2 and ebilling agreed. Live on dev in build 117; checked there 2026-12-30, PASS in the Console and on the Record Decisions page.
- **#5004 is closed.** The billing part is PR 5045 (below); the caller's identity is #5028 (above).
- **ebilling PR 5017 (#3859, two dates to Date Only):** agreed for `Services/Signals` at `79dc579977`. No change in our code.
- **ebilling PR 5022 (#4300, job lock):** merged as `4bd3dc2e1f`; our four job files are as agreed. Live since build 118.
- **ebilling PR 5045 (#5004, billing part):** merged as `003c176341`; `DecisionCallerRights.cs` is as agreed. Live since build 119.
- **IP module PR 5024 (#4948, after-create step):** merged as `bd57b61692`. Its change in `DecisionRecordWriter.cs` and `SignalWriter.cs` is as agreed at `e3745bbe15`.
  Live since build 120; **checked on dev 2026-12-31, PASS**: a new Signal on an event got its matter link in the same second from the shared step (the
  reconcile job set it about five minutes later before); a new Decision Record had the right matter at create and the step wrote nothing. No warnings. Test records deleted.
- **Tip for a live decision check:** assign the test task to a person first. An unassigned one is re-owned to the team by the repair job and is then nobody's own
  work (404 by D-141). The "no answer" case of #5028 cannot be produced on dev; tests cover it.

## Dev BFF

- **Live: build 121** = `b9906fcb8a1f1ebb86d90bacd930a9cb1b2c708f` (2026-12-31 06:13:57Z; the coordinator's watch runs to 06:44Z). In our files only PR 5078 since 120
  (`4bd8b74469`). ebilling's PR 5065 comes with build 122.
  In our files 117 to 120 has only PRs 5022, 5024, 5045 and 5048 (IP classes moved out); all read, no problem.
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
  Our conditions: batch term as a POSITIVE list (null OR in ids that `ImportBatchStatuses.EndOf` calls Released or Rolled back, each with its person; uac-r2 ruling 2026-12-31), refuse on a read fault; neither batch nor flag term in `notExists`; flagged rows
  keep counting in `FinanceBaseValues`, the batch part there is ebilling's decision; planner: Baselined like Acted in Decide, checked before CoreChanged, rows hidden by a guard
  term go into `unjudged` (else the ClearedObserved stamp floods at release), resolvedon = lastevaluated. They accepted all of it.
  An open Signal whose record gets flagged is closed as Baselined, no record for the Signal; they tell the owner and report if the owner wants it otherwise.
  They ask ebilling about unreleased invoices in `FinanceBaseValues`. Their Signals PR comes to us at a full SHA, after the columns are on dev and exported.
  Closing rules answered 2026-12-31: visible subject whose only `exists` row is flagged = closes ConditionCleared; only hidden by an unreleased batch = `unjudged` (second
  query without the batch term, open non-hit Signals only; a fault plans nothing), because a Do-lane item would not rise again and would get a false Decision Record.
  Supersede of a hidden subject stays; a FLAGGED subject closes Baselined BEFORE the supersede step. PR must show reads and time for one trigger and one on-demand run,
  and that a missing column is not redelivered. Six tests named in the message.
  They accepted it all. Added 2026-12-31: a history event (`sprk_event.sprk_source` = Migration) never counts, as subject or in `exists`; our points: null-safe term, on
  `sprk_event` only, not in `unjudged`, an open Signal on one closes Baselined; a batch without its person = hidden batch (Signal stays open), logged once per batch per run.
  - **041 part C, split 2026-12-31:** PR C1 = evaluator, planner, reads; PR C2 = SignalBaseline (used by 045, 046). Our answers, check in review:
    C1: Decided keeps a Signal with a person's record even when later Baselined (DecidedFetch drops the whole Baselined filter);
    `SystemClosedSince` gets Baselined in the first branch only, never `clearedSince`; preview "suppressed" for Baselined is a stated limit;
    label "Closed - before monitoring" (owner, 2026-12-31). C2: all witness lines in a separate field, not Evidence;
    codes compared through the mapping's `matchColumn` (`sprk_projecttype_ref` has no code column), an undeterminable column fails the pass;
    `BaselineRecordAsync` exempts one id from the flag term and from the flagged-close step, plans only its own subjects, repeat = no change.
    `sprk_resolutiontype` has no 100000005 on dev: schema first (owner's go, in their session), then BFF, then the worklist configuration.
  - **PR C1 (5114) is merged:** `8ebd0689bbb799d1046e51137c497b45b37d8393`, our files equal the agreed head `872d76c1be`. After the BFF deploy: worklist configuration row, dev times.
    Known limits, stated or asked to be stated in their note: id list without a cap (2 x 20,000 ids accepted on dev through the SDK); a closure whose record write failed gets no
    record when an open batch holds its subject for longer than the retry window (7 days).
    Still to come: times on dev (one trigger, one on-demand run); PR C2.
  - **PR C2 (5134) is merged:** `d5ad0a454a9343e07cbc145fa480c8e48c76b9d2`, our files equal the agreed head `38fac5030e`. Nothing calls the pass until 045 and 046.
    Conditions for 045/046, check there: measure one policy of ~10,000 hits on dev (evaluation, per write, same policy in the nightly), choose the
    cap from it; `ran_too_long` with nothing written is reported, not retried; show WillRaise, Refused and PassedOver to the person before going on.
    **Risk, not measured:** the evaluator reads the core record per hit, one by one, also in the nightly job; baselined conditions stay true, so a large import could push the nightly
    run over the scheduler's limit for a run and stop Signal evaluation for the whole environment.
  - **PR C2: four more answers, 2026-12-31 (check in review; built at 260daa3531, local, not read).** (1) Policy codes = the match column's text (choice: option number);
    validation resolves each to exactly one reference row and stores the table's spelling (translator ignores case, policy compares Ordinal); same form for `MonitoringOf`,
    the 044 stamp and the docket build (415). (2) Match column goes into the stored policy under the hash, only when a rule tests a lookup code; refused when missing;
    each code re-checked at the pass; BFF before job. (3) Past-due Do item with a LIVE subject RAISES (D-ON-22 (1)); only a not-live subject's is baselined and listed;
    Delta baselines nothing. (4) Pass takes the nightly's lease; 045 runs one catch-up when a nightly was skipped, also after a failed or stopped pass, with retry and log.
    (3) must be in C2; 1, 2, 4 before task 045, and until then the pass refuses a policy with a code on a lookup column.
- **Reviewed since build 121** (the last live build we confirmed; the count on dev is past 122 and we got no notice): PRs 5100 (IP close, read after the merge), 5114, 5134, 5173, 5199, 5209, 5212, 5208 (IP, read after the merge), 5215, 5221. All no objection.
  - 5173 (onboarding 046) merged 2027-01-01 as `4b8b0e898eff88d0997ff03e6eec4c795f6638c1`, equal to our agreed head `0cfb9f6f20`.
  - 5199 (onboarding 044) merged as `90423c67994d97e248b74eca60e4ba6d4fc8d7b4`, read after the merge. Open for their task 062: the key of `onboarding.batch.dontmonitor` is batch plus policy hash and other counts are refused for good, so a second load of a batch must be impossible or get its own key.
- **Onboarding 041 live check on dev: PASS, reported 2027-01-01 (build 129), not checked by us.** Unflagged overdue To Do raised one Signal, its flagged twin none. One manual `signal-reevaluation`, 22:40:43Z to 22:41:35Z, 50.9 s: 8 policies, 196 hits, 3 written (2 on other records), 1 closed as ConditionCleared, 182 unchanged, 11 noDatedEvidence, 0 refused, 0 failures. First nightly on build 129 (reported): 2027-01-02 02:30:00Z, 53 s, 195 hits, 2 written, 2 closed, 0 failures. Few writes, so neither says anything about the ~10,000-hit pass of 045.
- **Onboarding PR 5209 (045a, codes on lookups)** (https://github.com/spaarke-dev/spaarke/pull/5209): merged 2027-01-02 00:19Z as `ad3b4ef008216585960f9b1e3e63402238b10c0c` from our agreed head `82cc000386`. Not on dev yet. They took over all three points: check before the live pass that the BFF's user can read the reference tables (a missing grant needs the owner's yes); 045b handles an exception of the pass (cursor kept, limited attempts, skipped-run check); the docket condition goes into the POML of 071.
- **Onboarding PR 5212 (045b, the pass of a batch)** (https://github.com/spaarke-dev/spaarke/pull/5212): merged 2027-01-02 07:48Z as `5799b047d168e7583dcf90d633851dad1aa2ed4c` from our agreed head `93c64c846d`; CI clean. Not on dev yet, nothing starts a pass, `BaselineCap` unset. Before the live check they read the access on dev; the measurement and the cap value need the owner's yes, and we get the numbers (longest call, counting call over all policies).
- **IP PR 5208 (change the decision on a renewal period)** (https://github.com/spaarke-dev/spaarke/pull/5208): merged 2027-01-02 05:52Z as `1cfb9b531936f7357805412fd5fb88e0b3c5440c`, read after the merge, no objection. In our files: code `ip-renewal-decision-changed`, `WriteIpPeriodDecisionChangeAsync`, `IsIpRightUnderOneFamilyAsync`. Switched off (`TakesDecisionChange` false).
- **IP PR 5215 (record kind `ip-renewal-lapsed`, no writer)** (https://github.com/spaarke-dev/spaarke/pull/5215): merged 2027-01-02 11:40Z as `9393f5759b49efa6205308c4ce08ece9dd775a52` from our agreed head `8f7d039b94`; CI clean. Later PR with the writer: own entry, pinned callers, a repeat finds the first record.
- **Onboarding PR 5223** (merged as `855295b525`, only a comment of ours): `sprk_importbatch` now names the batch that CREATED a row. Open question to them, for slice 5 and 062: an existing record that a batch updates is not held back, not baselined and not counted; they decide and tell the approver.
- **IP PR 5221 (#5101, a reinstatement found stored runs the steps after its commit)** (https://github.com/spaarke-dev/spaarke/pull/5221): merged 2027-01-02 14:59Z as `0d89b4ae548fbd635008f9b985520be684074dd9` from our agreed head `6bf7420fb0`. Next from them, for our look before the merge: codes `ip-right-closed` and `ip-right-reopened` (own closed set, Routine), one shared sender for the four IP commits.
- **Ebilling PR 5192** (https://github.com/spaarke-dev/spaarke/pull/5192, minus sign on reductions, page only): OK at `166173d64af65bac8a5896e9ae455f594ab0a35e`; CI was still queued, merge not reported.
- **Owner decided 2027-01-01 (this chat):** the two budget columns and the `BDRV` row stay on dev; the service role gets `prvAppendTosprk_BudgetRevision`, read as DEV only (another environment needs its own yes). Live on dev since 17:01:56Z, our own read: 70 privileges. The worklist configuration row on dev was updated 21:24Z (reported, not checked by us).
- **Onboarding 045, left for task 062:** their POML holds our conditions (newest run Completed on the recorded row version; a policy published or enabled, or a flag cleared, after the count stops the release; M worded for all records). Design, brief and answer are in the shared notes (`onboarding-045*`, `ontology-onboarding-045-answer-2027-01-01.md`).
- **Data onboarding** (verify): PR 036a comes to us before merge; conditions are in the archive (D-240 to D-242).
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
