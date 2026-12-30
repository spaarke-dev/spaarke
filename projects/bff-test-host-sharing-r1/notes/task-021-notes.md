# Task 021 notes — Api.Office quick-create adapter, fields, project, invoice-target refusal

Branch `claude/ths-p2-021`, from master `eb93b29a6a` (tasks 020 and 022 merged). Only files under `tests/` and this project's
`notes/` changed; `git diff --stat eb93b29a6a -- src` is empty.

## Fixture design per class

| Class | Fixture | Hosts |
|---|---|---|
| `OfficeQuickCreateProjectContractTests` | `OfficeQuickCreateSharedHost` (task 020, unchanged) | 1 |
| `OfficeQuickCreateAdapterContractTests` | `OfficeQuickCreateMakersContactHost` (new, below) | 1 |
| `OfficeQuickCreateFieldsContractTests` | `OfficeQuickCreateMakersContactHost` | 1 |
| `OfficeInvoiceTargetRefusalContractTests` | `InvoiceSaveRefusalWebAppFactory` (the class's own nested factory, now a shared-host fixture) for the save tests, plus `OfficeQuickCreateSharedHost` for the quick-create tests | 2 |

Every class derives from `SharedHostTest<TFixture>`; the per-test factory construction became `var factory = Fixture;`. No assertion,
test name, `[Theory]` row or attribute changed, and no test was added.

### OfficeQuickCreateMakersContactHost (new file)

Adapter and Fields called a `WithMakersContact(contactId)` helper that swapped `IIdentityNormalizationService` through
`WithWebHostBuilder` (the two ratchet entries). A shared host cannot do that, so the swap is an optional override slot, the same shape
as task 012's `OfficeVersionSaveOptionalSwapsHost`:

- `Slot<IIdentityNormalizationService>` created with `SharedHost.CreateSlot`; `WithMakersContact` sets it and returns the host, so a
  test keeps its `var host = WithMakersContact(...)` shape. It is reset at the end of every test with the other slots.
- Unset means the host's registered default: most tests never swapped the service (their old host kept `MembershipModule`'s
  registration and the contact is read through the other doubles), so the host must answer exactly as before.
- The default is not a fifth private copy of `Registered<T>`: `ConfigureWebHost` takes the last registration of the service, moves it
  to a keyed registration of the same implementation type and lifetime, and registers a singleton forwarder (`CurrentIdentity`) that
  consults the slot at call time and otherwise resolves the keyed original. Candidate for the shared helper in #4138.
- It is a singleton, so a consumer that captured it sees the current test's choice.

### OfficeInvoiceTargetRefusalContractTests: two hosts

The class has a save leg and a quick-create leg. `InvoiceSaveRefusalWebAppFactory` registers one `IDataverseService` composite as
both the dataverse service and `IGenericEntityService` (`Touches()` lists everything it saw) and a `ComposeServiceCollaborators.Probe`
as the record-access probe; the quick-create harness has a separate `Entities` mock as `IGenericEntityService` and an `AccessProbe`
that answers from `HeldPrivileges`. Each leg asserts its own doubles saw nothing, so merging the two would change what the tests
assert. They stay two hosts: 17 before, 2 after. Not an FR-05 start-up case and not a deferral (both factories have a shared mode);
see `host-budget/021.md`.

- The save factory now implements `ISharedHostFixture` (`SharedHost`), calls `EnableSharedHost(SharedHost)` and registers
  `ResetDoubles()`: `Dataverse.Reset()`, `_spe.Reset()`, `_sender.Reset()`, a new `Probe`, then `ApplyDefaults()` (the setups that
  were in the old constructor).
- The test class takes both fixtures (`IClassFixture` x 2), begins the quick-create fixture's test in its constructor
  (the save fixture is begun by `SharedHostTest`; if the second begin throws, the first is ended and the exception rethrown) and ends
  it in `OnTestEnd`. `SharedHostDerivationGuardTests` accepts a derived class with two class fixtures.

## Mid-test host rebuilds

Where an old test built a second factory inside one test, the shared host is reset with `Fixture.SharedHost.EndTest();
Fixture.SharedHost.BeginTest(GetType().FullName);` (task 012's `ResetSharedHost`), through a private `ResetSharedHost()` in
Adapter and in Fields (two copies of a four-line helper; same deviation as task 012/014 noted). Sites:

- Adapter `Post_WithANamedContactTheCallerCannotAppendTo...` (`gated`) and `GetDefaults_ThePrefill_IsTheContactTheCreateAssigns...`
  (`unlinkedFactory`).
- Fields `DeniedBodyAsync` (now an instance method that resets first), which covers the three sequential probes in
  `Post_DeniedAndNonexistentAndUncheckableContacts_AreIndistinguishable`.

## Deviations from the brief

1. **New file `OfficeQuickCreateMakersContactHost.cs`.** The brief lists no new fixture file; the override cannot live on
   `OfficeQuickCreateTestWebAppFactory` (task 020's file) and Adapter and Fields both need it.
2. **No mechanical "the swap took effect" check.** A first version of the host counted the identity service's calls and failed a test
   whose request never reached it. Under seed S3 (below) that check made 7 more tests fail on the converted classes than on the
   unconverted ones, i.e. the old tests had never proved the swap was consulted, and the brief requires the seeds to fail the same
   tests before and after. The check was removed (commit 4 of this task). **Review F3: the optional-slot rule is NOT met for 7 rows** (they set the slot but assert only "no prefill" / "blank"); the owner approved a named exception (decisions.md 2026-12-11), see the Review section. Original text: The optional slot rule ("tests that set it assert the swap took
   effect") is met by the tests that assert the contact itself (written as default, dropped with a warning, prefilled); the tests that
   set a contact (or none) and assert "no prefill", "left blank", "cannot be read" are unchanged and hold with the production service
   as well. They are listed here for review:
   - Adapter: `GetDefaults_WhenTheContactCannotBeRead_GivesNoPrefill_NeverThrows`,
     `Post_WhenTheMakerHasNoLinkedContact_LeavesAssignedToBlank_WithoutAWarning` (matter, project).
   - Fields: `GetDefaults_WhenTheAppendToCheckCannotComplete_ReturnsNoPrefill_FailClosed` (answers500, throws),
     `GetDefaults_WhenTheCallerHasNoAppendToOnTheirContact_ReturnsNoPrefill_SoTheCreateDropsTheMakerDefault`,
     `GetDefaults_WhenTheCallerHasNoLinkedContact_ReturnsNoPrefill`.
3. **Invoice stays at 2 hosts** (above).
4. K2 from task 020 (the base factory's virtual `EmailFiling` is not reset in shared mode): none of the four classes seeds or reads it,
   so no reset was added.

## Optional slots

One: `OfficeQuickCreateMakersContactHost` makers-contact override of `IIdentityNormalizationService` (unset = the registered
`MembershipModule` service). Used by Adapter and Fields only.

## Keeps-own-host tests, deferrals, ratchet

- Keeps-own-host tests: none (no test asserts start-up).
- Deferrals: none.
- `WithWebHostBuilderRatchetTests`: the Adapter and Fields entries (`(1, "021")`) removed with their reason and citation lines, blank
  lines kept. Project and Invoice had no entries.
- `tests/.reliability-registry.json`: no entries for these classes; nothing removed, nothing added.
- `host-budget.json`, `TASK-INDEX.md`, POML statuses and `current-task.md`: not touched. The budget proposal is in `host-budget/021.md`.

## Before / after

The before numbers come from the unconverted tree on the base commit in a throwaway worktree (built clean, run before any seed was
applied); the after numbers are the converted tree in this worktree. 75 tests before and after; the sorted test-name lists per class
are identical (diff empty for all four).

| Class | Tests | Hosts before | Hosts after | Test-seconds before | Test-seconds after |
|---|---|---|---|---|---|
| Adapter | 24 | 27 | 1 | 288.6 | 32.3 |
| Fields | 16 | 18 | 1 | 174.9 | 17.9 |
| Project | 17 | 17 | 1 | 163.7 | 11.2 |
| Invoice | 18 | 17 | 2 | 167.1 | 20.4 |
| Four classes, one run | 75 | 79 | 5 | wall 329.2 s | wall 56.5 s |

A later rerun on a busier machine (after the final edit) passed 75/75 with wall 80.1 s; host counts 1/1/1/2.

## Leak checks (`Invoke-TestLeakCheck.ps1`: normal order, reversed, each test alone)

All four classes: VERDICT IDENTICAL, 0 different, 0 failing in any run (Adapter 24, Fields 16, Project 17, Invoice 18 results). The
Fields and Adapter checks ran on the version that still had the (later removed) consulted check; the removal only deletes code
(counter and one assertion), and the same two classes were run again afterwards in normal order (75/75).

## Seeds (env-gated patches to `src` in the throwaway worktree only; never committed)

Each seed breaks one behaviour a class guards; the same tests must fail on the unconverted and the converted tree.

| Seed | Where | Breaks | Failing before | Failing after | Identical |
|---|---|---|---|---|---|
| S1 | `QuickCreateSourceAccessFilter`, invoice branch skipped | quick-create of an invoice is not refused | 5 | 5 | yes |
| S2 | `QuickCreateSourceAccessFilter.AuthorizeAssigneeAsync` returns null | an inaccessible named contact is not refused | 6 | 6 | yes |
| S3 | `OfficeService.ResolveMakerContactIdAsync` returns null | the maker's default contact is never resolved | 9 | 9 | yes |
| S4 | `OfficeEndpoints` missing-field validation answers 422 instead of 400 | wrong status for blank name / half a source context | 3 | 3 | yes |
| S5 | `EntityAccessFilter`, invoice save-target refusal skipped | a save to an invoice target is not refused | 7 | 7 | yes |

Notes: a first S4 (dropping the `sprk_projectnumber` protection in `RecordTableRules`) failed nothing in either tree, so it was
replaced by the status seed above. The first S3 after-run (with the consulted check) failed 16 tests instead of 9, which is deviation
2; after removing the check the lists are compared again (table above).

## Runs

- Four classes: before (base tree), after, after again (75/75 each side).
- Leak checks: four classes, three orders each.
- Seeds S1..S5 on the base tree and on the converted tree (S3 repeated after deviation 2).
- Whole `Sprk.Bff.Api.Tests.Api.Office.` namespace and the consumers of `OfficeQuickCreateTestWebAppFactory` outside it
  (`OfficeQuickCreateSourceFieldSecurityTests`, `AssignedAccessWriterTriggerTests`, `RecordCreatorPersonStampTests`,
  `OfficeInvoiceLegsRouteRetirementTests`): see the results line in the task report.
- `dotnet test tests/Spaarke.ArchTests/`: Passed 3409, Failed 0 (before the last edit; the edit touched no ArchTest input other than
  deleting test-project code, so the ratchet, derivation and process-local guards were run again, see the report).
- `dotnet format whitespace . --folder --verify-no-changes --include <changed .cs files>`: exit 0. All changed `.cs` files are CRLF.

## Review (opus adversarial, 2026-12-11)

- **F3 (owner approved the exception 2026-12-11, notes/decisions.md):** 7 rows set the optional `IIdentityNormalizationService` slot but their assertions do not
  show the swap took effect: Adapter `GetDefaults_WhenTheContactCannotBeRead_GivesNoPrefill_NeverThrows`,
  `Post_WhenTheMakerHasNoLinkedContact_LeavesAssignedToBlank_WithoutAWarning` (matter, project); Fields
  `GetDefaults_WhenTheCallerHasNoAppendToOnTheirContact_ReturnsNoPrefill_SoTheCreateDropsTheMakerDefault`,
  `GetDefaults_WhenTheAppendToCheckCannotComplete_ReturnsNoPrefill_FailClosed` (2 rows), `GetDefaults_WhenTheCallerHasNoLinkedContact_ReturnsNoPrefill`.
  The old per-test hosts swapped in all 7 too, so removing the swap is not allowed, and assertions may not change. Grounds: sibling
  tests on the same host and slot prove the swap (Adapter Drops, CanUse, ThePrefill; Fields WithoutAnAssignee,
  ReturnsTheCallersLinkedContact, MayAppendTo); seed S3 shows the swap path is live for 9 tests; the pre-conversion tests had the same property.
- **K2:** the slot's default is a keyed singleton re-registration plus forwarder, not `RegisteredDefault.Of<T>`; behaviour-equivalent
  (and keeps the singleton). Left for #4138 to unify (comment added there).
- **K2:** two more private `ResetSharedHost` copies (3 with `OfficeEmailReSaveFailClosedTests`); a protected method on
  `SharedHostTest<TFixture>` is the follow-up (#4138 comment).
- Clean: test bodies arrange-only; per-test resets; EmailFiling not seeded; invoice class's 2 hosts legitimate (two harnesses with
  different doubles behind the same seams); ratchet only 021's entries; merge with master clean.
