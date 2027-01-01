# Renewal planner: the fixed inputs of the planner number

`rules.json` (one cycle rule per renewal slot, the next-period rule of one, a made-up one for a part of a European patent that came through the PCT, and one for an entry from the PCT that asks whether priority is claimed) and `calendar.json` are what `RenewalPlannerPairTests` (tests/unit/Spaarke.Rules.Tests) plans its fixed cases with. The test pins the hash of those plans beside `RenewalInputsFingerprint.PlannerNumber`.

- These files are **not content**. A change of `content/docketing` never touches them: a new release is told from the old one by its content hash, not by the planner number.
- They are not kept equal to the content. They only have to exercise the planner.
- A change here changes the hash, as a change of the planner does: it needs a new line in the test's history and the next number.
