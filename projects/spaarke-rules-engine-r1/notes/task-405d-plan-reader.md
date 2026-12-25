# Task 405d: the reader ships first

A run keeps its plan, and any build in service may read it, also after a rollback. So the reader of the plan content that task 405d adds ships one
build before its writer (`PlanJson` remarks; the same step as for tasks 405c, 405k and 405f).

**What 405d adds to a stored plan:** two `PlanDiagnosticKind` values, `ReinstatementNotTrusted` and `ReinstatementDesignItems`. Nothing else in the
plan model changes. `OutcomePlan.PassedOver` of 405d is `[JsonIgnore]` and is never stored.

**In this step:** the two values and their validation, the two explanation headings, their run severity (review), the two fixtures, and the two values
in `UnwrittenPlanContentGuardTests`. No planner or writer code. `PlanExecutor.NeedsNewerBuild` is unchanged: a plan whose only new content is a
diagnostic kind is executed as before.

**For the change that brings the writer:** remove the two values from `UnwrittenPlanContentGuardTests`.

**The fixtures** were written by the 405d evaluator and are copied byte for byte. Their README rows are 405d's, "the merge that adds it" included. `.prettierignore` now lists the folder: without it the
pre-commit hook reformats a fixture that is staged, and its bytes no longer match its hash.
