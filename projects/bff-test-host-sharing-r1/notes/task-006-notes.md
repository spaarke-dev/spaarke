# Task 006 notes - authoring template in tests/CLAUDE.md and TEST-ARCHITECTURE.md

## Delivered
- `tests/CLAUDE.md`: the "Authoring Template — Integration-First (PREFERRED)" heading is unchanged; the per-test
  `using var factory` example is replaced by a fixture (`ISharedHostFixture` + `SharedHostFixture`, `Register`, `CreateSlot<T>`) and a
  test class (`SharedHostTest<TFixture>` + `IClassFixture`), plus four bullets: per-test state, different configuration = different
  fixture (ratchet), keeps-own-host (FR-05), leak check. Maintainer comment kept. Size 13.1 KB -> 16.5 KB (target ~12 KB is not a cap:
  the two code blocks are the template; stated in the PR).
- `docs/standards/TEST-ARCHITECTURE.md`: rule 7 in section 1; new subsection "One host per class; per-test state through the fixture's reset"
  at the end of section 2; stamps (Last Updated / Last Reviewed 2026-12-09, reviewer line); cross-reference row reworded.

## Verification
- The fixture and test snippets were compiled against the real API in a scratch file inside Sprk.Bff.Api.Tests (real `ICallerSystemUserResolver`,
  `IGenericEntityService`; placeholders stubbed): Build succeeded, 0 warnings. The scratch file was deleted, not committed.
- Every identifier resolves on the branch: ISharedHostFixture, SharedHostFixture, SharedHostTest, Slot, SlotNotSetException,
  SharedHostOverlapException, ReverseOrderTestCaseOrderer, Invoke-TestLeakCheck.ps1, WithWebHostBuilderRatchetTests.cs,
  CommunicationRecordAuthorizationHost.cs, CustomWebAppFactory.cs, AdminJobsIntegrationFixture (X-Test-Role), InMemoryTenantCache.Clear.
- `.claude/constraints/testing.md` untouched (task 007).

## Deviations
- POML step 4 (TASK-INDEX, POML status, drift script) not done: the main session owns them for this wave.
- `notes/conversion-procedure.md` section 3 said `-Classes`; the script parameter is `-Class` (a longer name than the parameter fails). Fixed.
- Standards doc does not link the project folder (projects get archived).

## Known limits
- K4: the snippets use placeholders (`ApplyDefaults`, `FixedCallerResolver`, `GetRepository()`), as the old template did; stated under the snippet.
- Task 007 must mirror the template in `.claude/constraints/testing.md`; the FR-11 derivation guard (task 003) is not named in the docs because its file name is not final.

rework: none task 006
