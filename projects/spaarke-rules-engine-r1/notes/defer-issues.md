# Deferred work and found issues (spaarke-rules-engine-r1)

Every entry has a GitHub issue, and every issue has an entry here (project CLAUDE.md §2).

| Date | Issue | Found in | What | Why deferred |
|---|---|---|---|---|
| 2026-12-22 | [#4436](https://github.com/spaarke-dev/spaarke/issues/4436) | 409c adversarial review | A forged Task source link reveals whether an `sprk_event` id exists on the close route: 422 `stamp_mismatch` for an absent row, 403 `source_action_not_writable` for one the caller cannot read. Pre-existing; fails closed; nothing written. | Not deferred after all: uac-r2 ruled it is fixed in 409c (PR #4437), by asking the caller check before the origin check. |
| 2026-12-22 | [#4430](https://github.com/spaarke-dev/spaarke/issues/4430) | 306 | The reminder-set loader accepts two reminders with the same offset in one set; they collapse onto one delivery key. | Loader change, outside the table task. |
| 2026-12-22 | [#4431](https://github.com/spaarke-dev/spaarke/issues/4431) | 306 | The reminder delivery log has no retention rule. | Not needed before the table is live. |
| 2026-12-22 | [#4472](https://github.com/spaarke-dev/spaarke/issues/4472) | 412 | No rule in the pack names a reminder set, so the reminder sweep has nothing to send. | Content work; the offsets and recipients are the owner's docketing decision. |
| 2026-12-22 | [#4473](https://github.com/spaarke-dev/spaarke/issues/4473) | 412 | Nobody can snooze, suppress or override a reminder: the routes do not exist. | Its own PR with two review passes (uac-r2, 2026-12-22). |
| 2026-12-22 | [#4477](https://github.com/spaarke-dev/spaarke/issues/4477) | 412 adversarial review | No app displays rules notices, so a delivered reminder is never seen. Pre-existing since 407a. | Client work outside this task. Must land before the engine's notices or the reminder sweep are switched on. |
| 2026-12-22 | [#4493](https://github.com/spaarke-dev/spaarke/issues/4493) | 412 uac-r2 review | The miss sweep reports a successful run when its settings cannot be read. Pre-existing (411). | Outside task 412's files. |
| 2026-12-22 | [#4494](https://github.com/spaarke-dev/spaarke/issues/4494) | 412 uac-r2 review | Conditions to meet before the reminder sweep is switched on: a Mandatory reminder that reaches nobody, one Task's fault stopping the run, the task 016 measurement. | The sweep ships off; needed before switch-on, not before merge (uac-r2). |
| 2026-12-22 | [#4495](https://github.com/spaarke-dev/spaarke/issues/4495) | 412 uac-r2 review | No guard stops a new class from updating reminder rows outside `ReminderStore`. | A new guard; no such class exists. |
| 2026-12-22 | [#4435](https://github.com/spaarke-dev/spaarke/issues/4435) | 017 M1 benchmark | `ActionPlanEvaluator` passes every release rule to `Evaluator.Evaluate`; `CompiledRuleIndex.RulesFor` is unused. 173 evaluations/s at 5,000 rules against a 1,000/s target. | Outside 017 (measurement only). Fix before 414 and 415. **Fixed by 414a (2026-12-23):** `RulesForAction` replaces `RulesFor`. |
| 2026-12-22 | [#4471](https://github.com/spaarke-dev/spaarke/issues/4471) | 016 M3 on DEV | Bulk writes to `sprk_event` fill the External-team access pass (500 rows per 2 minutes), so real access updates wait. A Mid docket build would be about 15 hours of backlog. | Needs a decision with uac-r2. Settle before 415. |
