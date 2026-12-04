# Success criteria verification (task 090, 2026-12-04)

Spec §7 lists eleven success criteria. This note records a verdict and evidence for each, made at project close.
The owner declared UAT complete on 2026-12-04. Task 090's escalation rule fired because six criteria (1, 4, 5, 7, 8, 9)
had no recorded proof. The owner chose "Verify on dev": criteria 5, 7 and 9 were checked read-only, and criteria 1, 4
and 8 were proven on dev with temporary `zz-090` rows that were deleted afterwards.

Verdicts: **PASS**, **NOT MET** (checked, and the criterion does not hold), **DEFERRED** (owner decision, with an issue).
"Seeded" means rows written to make the check run. "Unseeded" means data nobody wrote for the check.

**How the task 090 live runs were done (criteria 1, 4, 8).** On 2026-12-04 (owner's go "Verify on dev"), against dev Dataverse, with code at `dcb6ee5cbd` run in-process (the live-test factory of `WorkAssignmentCreateLiveTests`, as the task 101 live test does) plus two scratch test files, run one criterion at a time with `--filter`, then deleted. IDs came from environment variables only. Every row was named `zz-090` and deleted afterwards; zero remain (policies, versions, Signals, Decision Records, categories, Communications; re-checked by the main session). No email was sent and nothing was deployed.

| # | Criterion (short) | Verdict | Data |
|---|---|---|---|
| 1 | Rule edit takes effect with no deployment | PASS | **Seeded** (zz-090, dev) |
| 2 | Cross-source rule fires only with both inputs | PASS | **Seeded** |
| 3 | Every authorize and deny writes a Decision Record, queryable per matter | PASS | Seam test + dev |
| 4 | Three dismissals stop the Signal | PASS (expiry by code only) | **Seeded** (zz-090, dev) |
| 5 | Confidence threshold set from the confirmed/dismissed distribution | **NOT MET** | Dev query |
| 6 | Second producer (`sprk_memo`) writes the same Signal shape | DEFERRED | — |
| 7 | Worklist membership and columns from a configuration row; one row component | PASS (component); membership on live rows still open | Code + dev |
| 8 | New taxonomy category changes classifier behaviour with no deployment | PASS | **Seeded** (zz-090, dev) |
| 9 | §0 differentiation: each rule reads the data its message names | PASS | Dev rule bodies |
| 10 | Confirmed Signal → Inquiry through the gate → reply resolves with a queryable disposition | PASS | **Seeded** |
| 11 | Classifier recall ≥ 80% on ≥ 50 labelled items | PASS (89.1%, 55 positives) | Labelled set |

## 1. A rule edit takes effect with no deployment — PASS

- Through the admin authoring routes, as a user holding Spaarke Ontology Administrator: saved a zz rule, version 1,
  holding for matter A; turned it On; the evaluator pass raised 1 Signal, on A.
- Dry run of version 2, holding for matter B instead: would supersede 1, re-raise 0, raise 1 new.
- Published version 2 (`POST …/authoring/policies/{id}/versions`, no deployment): `reevaluation = completed`,
  `supersededClosed = 1`, `raised = 1`. Read back: A's Signal Resolved / Superseded under version 1; a new open Signal
  on B citing version 2. A further evaluator pass raised 0 and changed nothing.
- **New membership** (A out, B in) from a rule-body edit alone. Earlier evidence: the task 101 live test (same body,
  template-only change).

## 2. The cross-source rule (POL-COMMIT-BUDGET) — passed on SEEDED data

- **Data:** seeded. Task 005 wrote the rows (`notes/seed-data-state.md:35-43`): a budget revision on the first
  negative-control matter, a second negative-control matter, and two Communications whose classification came from the
  live enrichment path. The note itself says seeded data proves only that the predicate evaluates
  (`seed-data-state.md:7-13`).
- **Positive case and both negative controls:** `seed-data-state.md:134-153`. The positive matter fires. NC1 (a budget
  revision inside the window) fails the `notExists` clause. NC2 (no qualifying Communication) fails the `exists` clause.
- **Gap against the criterion text:** the criterion names an "over-budget snapshot". The deployed rule (v2) reads
  `sprk_communication` and `sprk_budgetrevision` only, not spend snapshots (`seed-data-state.md:48-56`). So its first
  negative control is "a budget revision in the window", not "no over-budget snapshot". That is the rule as decided
  (D-12/D-16), not a defect.
- **Unseeded evidence:** none attributable. During UAT the rule fired only on Communications written for the test
  (zz-195, zz-197, zz-198). The risk "it fires on data nobody wrote" is **not retired**.

## 3. Every authorize and every deny writes a Decision Record — PASS

- Seam test `PublishAsync_ForOneMatter_BothOutcomesAreQueryablePerMatter_Criterion3` runs a FetchXML per matter over both
  outcomes (`notes/task-042-wire-writer-into-rulegated-consumer.md:102-109`; task 042, PR #1878).
- On dev, UAT round 5 (2026-12-04) recorded comms-gate denials and send judgements as Decision Records
  (`notes/uat-v4-log.md`, items 1-7 clean-up lists them).
- Known limit, by design: unfiled Communications are skipped and logged (DI-84,
  [#1876](https://github.com/spaarke-dev/spaarke/issues/1876)).

## 4. Three dismissals stop the Signal — PASS (expiry shown by code, not live)

- A zz rule on one matter with `quietWindowDays: 0` (an existing rule-body setting) so a dismissed Signal can come back
  on the next pass instead of after 14 days.
- Three dismissals through the real decision route (`POST /api/v1/signals/{id}/decision`, "not material", no action);
  each returned 200 and wrote a Decision Record.
- After dismissal 1: suppression count 1, next pass raised episode 2. After dismissal 2: count 2, episode 3 raised.
  After dismissal 3: count 3/3, `sprk_suppresseduntil` = third dismissal + 30 days (D-11), stamped on all three
  Signals; the next two passes raised **0**.
- **Expiry** needs 30 days to pass, so it was not shown live. The job treats a stamp as active only while its date is in
  the future (`SignalReevaluationJob.cs`, `StampedPartitions`).
- Harness note: the route's caller-rights probe needs a real user sign-in token, which a test cannot obtain. The scratch
  test answered it with Dataverse's own `RetrievePrincipalAccess` for the acting user (the `LiveUserClient` approach).
- Before task 090 no Signal on dev had ever carried `sprk_suppresseduntil`, and UAT never walked R23.

## 5. Confidence threshold set from data — NOT MET

- Query on dev, 2026-12-04: all nine ontology rule versions (`sprk_policyversion`, rule types Existence/Threshold/Switch/
  CoreRecordWindow/AiObservation) have `sprk_confidencethreshold` empty.
- The Signal evaluator has no reader for that column (`notes/v4-prototype-vs-solution.md:87`: "exists but has nothing to
  compare against").
- The only threshold in force is the communication gate's fallback, `CommsPolicyOptions.DefaultConfidenceThreshold = 0.45`
  (`src/server/api/Sprk.Bff.Api/Configuration/CommsPolicyOptions.cs:44`). It was set by reasoning about the scorer's
  range and a recall-first owner decision, not from a confirmed-versus-dismissed distribution.
- Data to derive one does not exist yet: action rate needs at least 5 resolved Signals per rule version (H-7, D-111), and
  dev holds test data only (D-122).
- Filed: DI-198 [#3672](https://github.com/spaarke-dev/spaarke/issues/3672).

## 6. A second producer — DEFERRED

Task 073 deferred by the owner on 2026-10-17 (D-157): "Email classification meets the R1 bar."
[#2051](https://github.com/spaarke-dev/spaarke/issues/2051) (DI-108).

## 7. Worklist from a configuration row; one row component

- **One row component — PASS.** `src/client/shared/Spaarke.UI.Components/src/components/Worklist/index.ts` exports
  `MatterCard` as the only row component (`IssueLine` is its own part, deliberately not exported).
  `WorklistLanePanel.tsx:199` renders every lane through `MatterCard`. The guard test
  `Worklist.test.tsx:416` ("the repo has exactly one worklist row component") fails if a second one appears.
- **Configuration from a row — code PASS, live membership open.** Task 050 applied the `sprk_gridconfiguration` row on
  dev; the BFF reads it by id and runs each lane's FetchXML verbatim (task 038). A change to which Signals appear is an
  edit of the row plus `Apply-WorklistGridConfiguration.ps1`, with no code change
  (`notes/task-050-worklist-gridconfiguration.md:100`). UAT rounds 1-5 used that worklist on dev.
  Membership proven on zz Signals is still open: [#1843](https://github.com/spaarke-dev/spaarke/issues/1843) (DI-72).

## 8. A new taxonomy category changes classifier behaviour — PASS

- A zz Communication describing a data breach, with no associations.
- **Before:** the capture-time AI classification chose "Client instruction", and `CommunicationEnrichmentService.EnrichAsync`
  stored `sprk_triagecategory` = Client instruction.
- Added one enabled `sprk_triagecategory` row, "zz-090 Data breach incident", with guidance. Category names and guidance
  are read from Dataverse on every run (no cache), so nothing was deployed or restarted.
- **After:** the same two steps chose and stored the zz category. No step logged a warning.
- Harness note: the classification graph was built in-process as `ClassifierRecallLiveHarness` builds it, with the
  rule-gate consumer replaced by a logging producer so no gate or Signal work fired.
- Found on the way: that harness no longer builds its graph since #2726 (DI-199,
  [#3674](https://github.com/spaarke-dev/spaarke/issues/3674)); a re-run of criterion 11 fails before the first model call.

## 9. §0 differentiation: the predicate reads the data the message names — PASS

The six rules in force on dev (query 2026-12-04, `sprk_inforceto` empty), all of type Existence:

| Rule | Message names | Predicate reads (`where`) |
|---|---|---|
| POL-TASK-OVERDUE v1 | an open task whose due date has passed | `sprk_event`: event type = Task, `statuscode` = Open, `sprk_duedate <= now-1d` |
| POL-TASK-DUESOON v1 | an open task coming due | `sprk_event`: event type = Task, `statuscode` = Open, `now <= sprk_duedate <= now+3d` |
| POL-WA-RESPONSE v1 | an active work assignment past its response date with no response | `sprk_workassignment`: `statecode` = Active, `sprk_responseduedate <= now-1d`, `sprk_respondedon` is null |
| POL-TODO-OVERDUE v1 | an open To Do past its due date | `sprk_todo`: `statuscode` in (Open, In progress), `sprk_duedate <= now-1d` |
| POL-MATTER-NOBUDGET v3 | a matter created more than 5 days ago with no active budget | `sprk_matter.createdon <= now-5d` AND no active `sprk_budget` on the matter |
| POL-COMMIT-BUDGET v2 | a fee-or-scope Communication in the last 30 days and no budget revision in that time | `exists sprk_communication` (category ∈ {fee change, scope change}, received ≥ now-30d, not dismissed in review) AND `notExists sprk_budgetrevision` (revised ≥ now-30d) |

No message claims more than its predicate reads. In particular POL-COMMIT-BUDGET makes no budget-comparison claim,
because it does not read spend or budget amounts (`seed-data-state.md:48-56`; task 004 criterion 4).

## 10. Something happens in the world — PASS on SEEDED data

- On dev, 2026-12-04, UAT round 5 with zz-197 data (`notes/uat-v4-log.md`): a fee-change Communication raised a
  fee-or-scope Signal; the budget inquiry went out through the commit route (service request, outgoing Communication,
  Decision Record); the reply was filed against the service request in about 78 s; the outcome To Do was created; the
  outcome was recorded in the inquiry outcome picker, which writes `sprk_disposition` on the service request
  (`InquiryDispositionService.RecordDispositionAsync`).
- Per matter and per outside firm: the service request regards the matter and the firm (`sprk_regardingorganization`),
  and `InquiryDispositionService.GetByMatterAsync` / `GetByOutsideFirmAsync` group on those columns. The grouped
  query was **not run live** before the zz data was deleted; its shape runs on dev (GROUP BY over `sprk_servicerequest`,
  2026-12-04). The one disposition left on dev (from 2026-10-13) regards neither a matter nor a firm.
- The SLA half was deferred after R1 (D-20).
- **Data:** seeded (zz-197), as the criterion's own "verify by" says.

## 11. Classifier recall — PASS

- Run 4, 2026-10-10: predicate recall (fee or scope) **49/55 = 89.1%**, Wilson 95% interval 78.2-94.9%
  (`notes/classifier-recall-measurement.md:593`). Floor: ≥ 80% on ≥ 50. Met.
- Set: 92 labelled items, 55 positives. **The set is synthetic and labelled by Claude** (D-64, D-116), not by the owner.
- Earlier runs failed (run 1: 21.8%, run 2: 34.5%); run 3 (81.8%) was ruled invalid.

## Open items and their issues

| Item | Issue | State |
|---|---|---|
| Criterion 5: threshold not set from data (DI-198) | [#3672](https://github.com/spaarke-dev/spaarke/issues/3672) | open |
| Criterion 6 / task 073 | [#2051](https://github.com/spaarke-dev/spaarke/issues/2051) | open |
| Criterion 7: worklist membership on live rows | [#1843](https://github.com/spaarke-dev/spaarke/issues/1843) | open |
| Recall harness no longer builds (re-run of criterion 11) (DI-199) | [#3674](https://github.com/spaarke-dev/spaarke/issues/3674) | open |
| Public-repo identity ids in notes and tests (DI-145) | [#2639](https://github.com/spaarke-dev/spaarke/issues/2639) | open |
