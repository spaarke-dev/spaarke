# Lessons learned — Spaarke Ontology Platform R1

Written at project close (task 090, 2026-12-04). Each lesson names the evidence it rests on. Criteria verdicts are in
[`success-criteria-verification.md`](success-criteria-verification.md); the test diet is in
[`test-diet-report.md`](test-diet-report.md).

## 1. What the four /design-to-spec decisions (D-9 to D-12) cost to find out late

D-9 to D-12 were settled when the spec was written (spec §9), so none of them was literally late. Each still hid a
question that only surfaced in build or at close, and the cost came from that hidden question.

| Decision | What it settled | What surfaced later, and what it cost |
|---|---|---|
| **D-9** — ADR-039 path A, ADR-040 path B (Policy decides what is true, Binding what executes; `SessionGate` and the Decision Record are siblings) | Where decisions live and who writes them | Append-only did not bind the writer principal. Task 002 escalated it, task 006 was added to resolve it (owner option A), and ADR-040 needed an amendment (task 003). The question "which identity writes a Decision Record, and can it be stopped from editing one" was not asked at spec time. It cost one escalation and two extra tasks. |
| **D-10** — classifier recall ≥ 80% on ≥ 50 labelled items | The exit gate for the classifier | The gate was right; the spec did not say who labels the set or what the classifier reads. Runs 1 and 2 failed (21.8%, 34.5%) and run 3 was ruled invalid, before D-117 moved both classification steps onto one editable taxonomy and run 4 passed (89.1%). D-64 → D-116 then changed the labeller from the owner to Claude. That cost four measurement runs, two owner decisions and a classifier rework. **The pass also rests on a synthetic, AI-labelled set**, which is weaker than the criterion's wording suggests. |
| **D-11** — 3 dismissals suppress for 30 days | Suppression | The grain was wrong as written. Criterion 4 says "per matter", `sprk_dedupekey` is per subject, and D-34, D-36 and D-39 re-cut it three times in one day (per core record; all four core types; per item when there is no core). The cross-wall stamp fix #1661 (D-123) followed. Criterion 4 then went **unproven until close**: dev never held a suppressed Signal before task 090, and UAT never walked R23. Most of the cost was the rework; the rest was that nobody planned a live proof. |
| **D-12** — one evaluator, cadence by lane, two event hooks | The evaluator's shape | The on-filing trigger was missing (v4 reconciliation M-13), and spend and budget Thresholds later needed a roll-up recalculation on raise (D-230, D-235). The single-evaluator decision held; the trigger list did not. |

**Lesson:** a decision that names a mechanism (a grain, a gate, a writer) should name, at spec time, the live check
that will prove it, and who runs it, against what data. D-10 had a gate and got measured four times. D-11 had no named
check and was not proven for two months.

## 2. Plan success-criteria proofs as tasks, not as a close-out read

At close, six of the eleven criteria (1, 4, 5, 7, 8, 9) had no recorded proof, and task 090's escalation rule fired.
The work behind them was built and unit-tested; nobody owned the end-to-end check. One criterion (5) turned out not to be
met at all: the threshold column exists, nothing reads it, and the in-force value was chosen by reasoning (DI-198,
[#3672](https://github.com/spaarke-dev/spaarke/issues/3672)).

**Lesson:** `task-create` should emit one verification task per success criterion, with the data it runs on and the
query that shows the result, scheduled before UAT. A criterion with no task is a criterion nobody checks.

## 3. "Passed on seeded data" and "works" are different claims

Criterion 2 passed only on rows written for the check (`seed-data-state.md:7-13` says so itself). In UAT the
cross-source rule fired only on Communications written for the test. The risk the criterion exists to retire, that the
rule finds real situations, is still open. Criterion 10 is also seeded, as its own "verify by" allows.

**Lesson:** record seeded vs unseeded next to every live proof, and plan at least one run on data nobody wrote for it
(for example, a report-only pass over real matters) before calling a rule proven.

## 4. Test-data clean-up needs a manifest, not a time cut-off

On 2026-12-04 a clean-up keyed on "created after 13:55Z" missed a second zz-198 set created at 13:48Z, and the main
session first misjudged one of its Signals as not test data (`uat-v4-log.md`, correction entry). The live tests that
clean up by name or code (`zz-101-…`, `ZZ-101-…`) did not have this problem.

**Lesson:** every zz run writes its created ids to a manifest (or uses a unique code) and cleans up from that, then
confirms zero by query.

## 5. Caches decide what a live check proves

UAT item 7 ON first failed to prove anything: the switch changed inside the 5-minute cache of send-enabled accounts, so
the send read the old value. It passed only on a send more than 6 minutes after the change.

**Lesson:** before a live check of configuration, find every cache between the row and the code that reads it, and wait
out its TTL (or test a fresh row).

## 6. Public-repo hygiene

Live-test comments and progress notes carry environment identity ids. One writer-principal id appears in 32 files across
several projects. Already tracked: DI-145 [#2639](https://github.com/spaarke-dev/spaarke/issues/2639).

**Lesson:** live tests read ids from environment variables only, and the comment names the variable, never a value.
