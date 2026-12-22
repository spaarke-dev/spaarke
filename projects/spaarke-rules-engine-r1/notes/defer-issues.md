# Deferred work and found issues (spaarke-rules-engine-r1)

Every entry has a GitHub issue, and every issue has an entry here (project CLAUDE.md §2).

| Date | Issue | Found in | What | Why deferred |
|---|---|---|---|---|
| 2026-12-22 | [#4436](https://github.com/spaarke-dev/spaarke/issues/4436) | 409c adversarial review | A forged Task source link reveals whether an `sprk_event` id exists on the close route: 422 `stamp_mismatch` for an absent row, 403 `source_action_not_writable` for one the caller cannot read. Pre-existing; fails closed; nothing written. | Not deferred after all: uac-r2 ruled it is fixed in 409c (PR #4437), by asking the caller check before the origin check. |
| 2026-12-22 | [#4435](https://github.com/spaarke-dev/spaarke/issues/4435) | 017 M1 benchmark | `ActionPlanEvaluator` passes every release rule to `Evaluator.Evaluate`; `CompiledRuleIndex.RulesFor` is unused. 173 evaluations/s at 5,000 rules against a 1,000/s target. | Outside 017 (measurement only). Fix before 414 and 415. |
| 2026-12-22 | [#4471](https://github.com/spaarke-dev/spaarke/issues/4471) | 016 M3 on DEV | Bulk writes to `sprk_event` fill the External-team access pass (500 rows per 2 minutes), so real access updates wait. A Mid docket build would be about 15 hours of backlog. | Needs a decision with uac-r2. Settle before 415. |
