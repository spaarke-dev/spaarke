# Task 002 notes — reverse-order orderer and leak-check runner

## Delivered
- `tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/SharedHost/ReverseOrderTestCaseOrderer.cs` — assembly-wide `[assembly: TestCaseOrderer]`; reverses only when `SPRK_TEST_ORDER=reverse`, otherwise delegates to xUnit's `DefaultTestCaseOrderer`.
- `.../ReverseOrderTestCaseOrdererTests.cs` — controls: unset/empty/other value keeps default order; `reverse` (any case) reverses it; setting is read per call; the assembly carries the registration.
- `scripts/quality/Invoke-TestLeakCheck.ps1` — normal / reversed / each-method-alone runs, TRX compare, exit 0 identical, 1 different, 2 could not run.

## Evidence (2026-12-09, machine under load)
Must-not-fire — `Sprk.Bff.Api.Tests.Api.Communication.CommunicationRecordAuthorizationContractTests` (class fixture, 69 methods, 192 results; run 3 took ~27 min wall under load):

    Compared: 192 test(s); passed in all three: 192; failed in all three: 0; DIFFERENT: 0
    VERDICT: IDENTICAL ...   exit=0

Must-fire — scratch class (not committed): `First_WritesSharedState` sets a static flag, `Second_PassesOnlyAfterFirstRan` asserts it:

    Test                                   Normal Reversed Alone
    ...ScratchLeakPairTests.Second_PassesOnlyAfterFirstRan Passed Failed  Failed
    VERDICT: DIFFERENT - state leaks between tests, or a test depends on another.   exit=1

Could-not-run path: a class name matching nothing prints "LEAK CHECK COULD NOT RUN: no tests matched ..." and exits 2.

The reversed leg is real: the must-fire pair passes in the default order and fails reversed, which cannot happen unless the orderer applied.

## Deviations
- The orderer tests pass a setting delegate to an `internal` constructor instead of setting the process environment variable (every test in the run shares the environment). The environment path is covered by the must-fire run above.
- "Fails before the change": the orderer and its tests are new files, so the before state is a compile failure; the behavioural proof is the must-fire run (default order passes, reversed fails).
- Status cells (TASK-INDEX, POML, current-task.md) left to the main session by instruction for this wave.

## Known limits (K-class)
- Run 3 starts one `dotnet test` per method: slow for large classes (27 min for 69 methods under load). `-MaxTests` exists but is not for PR evidence.
- Theories with random data in the display name show as NotRun and report DIFFERENT (loud, documented in the script help).
- Only the order inside a class is reversed; classes still run in parallel.

rework: none task 002
