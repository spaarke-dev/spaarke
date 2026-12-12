# Lessons learned — bff-performance-r1

> Appended at wrap-up (task 090). Each lesson: what happened, what to do next time. Project outcome: Finish 43.8 s to 10.5 s
> (17.8 s with both files on the email) on dev; `by-regarding` load addressed after a scope extension (task 035). Evidence:
> `notes/results-2026-12.md`.

## Deploy and environment

1. **A master merge deploys the Console before the BFF.** `deploy-spaarke-ai.yml` pushes the Console to dev as soon as a master
   change touches its trees, so the client half of a change (the wizards stop calling `index-file`) was live two hours before the
   BFF half (the attach route queues indexing). Next time: for a client change that relies on new BFF behaviour, check the gap
   window before merging (here the gap held 0 documents, `notes/deploy-log.md`), or land the BFF side first through the uac-r2 gate.
2. **Dev `customcontrols.version` stays stale after a successful PCF import.** The row kept the old version and `modifiedon`
   (panel still read 1.18.11) although the new code was live. Verify a PCF deploy through the `cc_<namespace>.<control>/bundle.js`
   web resource (modified time and a string only the new build contains), then hard-reload the form, because the browser caches the
   old bundle. Do not treat the control row as evidence either way.
3. **The page clears its resource-timing list.** Counting `by-regarding` calls with `performance.getEntriesByType` undercounts.
   Register a `PerformanceObserver` before the first poll and record each entry as it arrives.
4. **A hidden browser pane pauses visibility-gated polls.** Live-checking the poll cadence in a pane that is not on screen shows
   no calls at all, which looks like a pass for "pauses while hidden" and a fail for "polls every 5 s". Check the pane is shown
   (or simulate `visibilityState` explicitly, as the live check did) before reading a result.

## Process and review

5. **Measure the real caller before building the fix.** P4 built and tested the back-off in `useRegardingPoll`, but the control that
   uses it is on no dev form; the 23,561 calls a week came from the Conversation Panel's own fixed 5 s timer. Task 041 found it by
   looking at who actually polls. Next time: for a "reduce the load of route X" item, name the caller from the production data
   (client, form, control version) in the baseline task, not from the code that looks like the caller.
6. **Two guards, each green alone, red together on master.** The durable-host ArchTest (#4019) and this project's post-send job
   (#3999) each passed their own CI; once both were on master the guard flagged the job's instrumentation-only collaborator.
   Fixed by #4050 (guard change, no change to the post-send code, no baseline entry). Next time: when a PR adds a background
   handler with a new collaborator, merge master and run the ArchTests project before asking for merge, and when a new guard lands
   run it against open branches that add handlers.
7. **A paused poll must not block the read a modal waits for.** Task 035's first cut set `paused = modalOpen`; a modal asked for
   before the first read (notification deep link, grid request during auth, a failed first read) then froze the panel because the
   pause came before any data. The adversarial review found it (F1); the fix pauses only while `modalOpen && result !== null`, with
   a regression test that failed before. Next time: any "pause while X" rule gets a test for X being true before the first load.
8. **Tests added outside a KEEP path are deleted or moved at close.** Four new test files sat under
   `tests/unit/Sprk.Bff.Api.Tests/` (not a KEEP folder, and after the 2026-10-12 grandfathering date). Place new tests in
   `tests/unit/domain/**` or an `integration/*` folder when written; `/test-diet` then has nothing to move.
9. **One adversarial pass per task, with fix rounds.** Each task's review table is in its notes (020, 021, 022, 030, 032, 033,
   034, 035 each record review findings and fixes). Rounds were cheap because each finding named a file and line. Keep the pass, and keep the table.
10. **Owner decisions recorded as `#anchors` in `notes/decisions.md`** made the review rounds shorter: tasks cited the anchor
    (`#archive-pin`, `#d021`, `#enqueue-fail`) instead of re-arguing it.
11. **Known limits stay honest only if they are listed with a class.** The K-class lists in each task's notes were what the final
    review used to look for interactions; keep that format.

## Code

12. **Queued work needs the same rule as the inline path.** The post-send job reuses `ArchiveExistingAsync` with the send's recorded
    attachment versions and drive items; version labels ("1.0") are not unique across files, so the pin must name the item
    (#4044). Any future queued copy of an inline step should record identity (ids) at send time, never re-derive it from rows that
    can change.
13. **Exception text stays out of response details.** Task 022 removed it from the pinned path; the other sites are tracked in #3903
    (`notes/defer-issues.md` ISS-004).
