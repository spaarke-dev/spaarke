# Task 029f — IP registration and fact loaders in Spaarke.Dataverse (DEF-24, #4043)

Asked by data-onboarding-r1 (2026-12-16) for its task 015 step 4. Branch `ip-r1/task-029f` (from `e851dbaa36`). Onboarding's import job
references `Spaarke.Dataverse` and cannot reference the BFF (LayerDependencyTests), so the IP entries, loaders and host-supplied kinds
now live in the library. Behaviour, refusal codes and rule order are unchanged.

## What moved

All to `src/server/shared/Spaarke.Dataverse/Ip/Registration/`, namespace `Spaarke.Dataverse.Ip.Registration` (a child namespace, not
`Spaarke.Dataverse.Ip`: `IpRuleCoreGuardTests` holds every type in `Spaarke.Dataverse.Ip` pure, and loaders are async readers).

| Type | From | Note |
|---|---|---|
| `IpInvariantRegistration`, `IpInvariantReads` | `Services/Ip` | public; `IpInvariantReads` now carries library seams only; new `FromQuery` |
| `IpRuleFactLoaders` | `Services/Ip` | public; `ToResult`/`ToRefusal` left in the BFF (they need `PreWriteResult`); takes the write context instead of building a principal |
| `IpNumberingFactLoaders` | `Services/Ip` | public; `ScanLimit` (5000) moved with it; takes the write context instead of building a principal |
| `IpRegistrySetLoaders` | `Services/Ip` | stays `internal` (reached through `IpInvariantRegistration.Loaders`; tests by InternalsVisibleTo) |
| `IpFilingTypeReader` (pure half), `IpRecordRead<T>`, `IpParentRight` | `Services/Ip` | the brief assumed the loaders used only SDK types; they also stood on this reader (same BFF namespace, so no `using` showed it). Moved so there is ONE parser; its caller-side list read (`CallerSiblings`, `ToEntities`) stays in the BFF |
| `IpNumberSettings` | `Services/Ip` | the numbering loader reads the family pattern through it |
| `IpNumberReads` | `IpReferenceNumberAllocator.cs` | record of two delegates; was typed on the BFF's `RecordLookup` |
| stage and closed-reason reads, link-type `ParseLinkApplicable` | `IpStatusRules`, `IpLinkRules` | now `IpFilingTypeReader.ReadStageAsync`, `.ReadClosedReasonAsync`, `.ParseLinkApplicable`; they return the shared `IpStageFacts` / `IpClosedReasonFacts` directly |
| `IpRuleRow.ReadState`, `IpRuleRow.ReadAsync` | `IpRuleRow` | now `IpRecordReadState`, `IpFilingTypeReader.ReadRowAsync` |

## Names an external host calls (all `Spaarke.Dataverse.Ip.Registration`)

- Entry point: `IpInvariantRegistration.Entries` (the IP entries in pipeline order), `IpInvariantRegistration.HostSuppliedKinds`
  (`StagedLinkTypes`, `StagedInventorOrders`, `StagedClassDesignRows`, `ImportBatch`: the host loads these), and
  `IpInvariantRegistration.Loaders(IpInvariantReads)` (a loader for every other IP fact kind, exactly once).
- Reads seam: `IpInvariantReads(IpRecordLookup Records, IpFilingTypeReader.FilingTypeSiblings Siblings, IpNumberReads Numbers, DateTimeOffset Now)`.
  `IpNumberReads(IpRecordLookup Record, Func<QueryExpression, CancellationToken, Task<EntityCollection>> Query)`; `Query` also serves the set loaders.
- Build it with an app-only query function: `IpInvariantReads.FromQuery(query, now)`. A record by id is one `TopCount = 1` query on
  `{table}id`; a Web API lookup name `_column_value` is asked as `column`; the siblings are one query on `sprk_ipfilingtype_ref`
  (IP type, route, filing kind, code not starting `XX-`); a paged or throwing sibling query is `null` (fails closed). A by-id read that throws, or answers `null`, is not caught: the exception
  propagates out of the loader and the registry fails the chunk closed (it never reads as "not found" or "unreadable" for one key).
- Principal: nothing here builds one. The registry passes the host's own `InvariantWriteContext` (its Migration principal) to each loader;
  none reads it. `IpRuleFactLoaders.LoadAsync`/`RunAsync` and `IpNumberingFactLoaders.LoadAsync` are the BFF's run path and need a context
  passed at construction, otherwise they throw.
- Staged from-rights (review K4) is unchanged: `IpRuleFacts.RightIpType` reads stored rights only; a host that checks links before their
  from-rights land merges its staged rights' IP types itself.

## Adapters the BFF uses (`Services/Ip`)

- `IpRuleFactAdapters`: `Loaders(read, siblings, classRows)` (re-types the BFF `RecordLookup` and `IpClassDesignRules.Siblings` to the
  library seams, adds the BFF's `ip-write-path` system context), `NumberingLoaders(reads, now)` (`ip-numbering` context), and
  `ToResult`/`ToRefusal` (finding to `PreWriteResult`). The re-typing only wraps the delegate; reads and their order are the reader's.
- `IpCallerFilingTypeReads`: `CallerSiblings(user)` and `ToEntities` (the caller's Web API list read), split from `IpFilingTypeReader`.
- `IpFilingTypeReader.FilingTypeSiblings` is the library's delegate; `CallerSiblings` returns it, so no adapter is needed there.

## Visibility

The BFF is not InternalsVisibleTo the library (and `DataverseAccessRightsMapper` records why), so what the BFF calls is public:
`IpFilingTypeReader` (parsers, by-id reads, column lists), `IpRecordRead<T>`, `IpRecordReadState`, `IpParentRight`,
`IpNumberSettings`, `IpRuleFactLoaders` and `IpNumberingFactLoaders`. More than an onboarding host strictly needs; narrowing it needs an
InternalsVisibleTo decision for the owner.

## Guards and tests

- `IpMigrationPrincipalGuardTests` already scanned the whole `Spaarke.Dataverse.Ip*` prefix; it now also asserts the Registration
  namespace is in the scan, and a new guard pins that nothing in `Spaarke.Dataverse.Ip*` constructs ANY `InvariantPrincipal`
  (must-fire: builds a system principal; must-not-fire: reads one).
- `IpRuleCoreGuardTests` (purity of the cores) needed no change: it selects the exact namespace `Spaarke.Dataverse.Ip`, and the loaders are
  in the child namespace. No ArchTest named the moved types or paths.
- Tests stay under `tests/unit/domain/Ip/`, where every `Spaarke.Dataverse.Ip` test lives (compiled into `Sprk.Bff.Api.Tests`). Re-pointed:
  `IpInvariantRegistrationTests` (the completeness pin), the 029e concurrency test (now no BFF type), and the files that used the moved
  names. New: `FromQuery` by-id and sibling shape and fail-closed, a filing type loaded through the registration with no BFF type, a
  run without a context refused.

## Results

- Build: `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings (warnings are errors); `Spaarke.Dataverse`, the test project and ArchTests build.
- Unit and data-mutation: `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip`: 9,738 passed, 0 failed, 10 skipped (the live-tenant tests). Targeted: `IpInvariantRegistrationTests`, `IpRuleFactLoadersConcurrencyTests`, `IpClassDesignCoreTests`: 22 passed (4 of them new).
- ArchTests, full run: 3,622 passed, 0 failed, 0 skipped (11 min; `ReferencePackContentTests` D4 did not time out). Includes `LayerDependencyTests`, `IpMigrationPrincipalGuardTests` (4 tests, 2 new) and `IpRuleCoreGuardTests`.
- Not run: the rest of `Sprk.Bff.Api.Tests` outside the `Ip` filter (the change touches only IP types and the numbering reads `RecordCreationService` hands the allocator; one seam test file that names `IpNumberSettings` is inside the filter). A new test cannot fail "before" for the new code (it calls `FromQuery`, the no-context refusal and the any-principal scan, none of which existed); the moved tests are unchanged in what they assert.
- Format: `dotnet format whitespace . --folder --include <changed .cs files>` clean (verify run exit 0).
- Publish size (§10; Release, framework-dependent, PDBs included, `Compress-Archive` Optimal; each from a clean `git archive` of the commit, widgets `dist` absent in all three): this branch 45,686,093 B (43.57 MiB); base `e851dbaa36` 45,677,943 B; `master` (`b5b356aade`) 45,191,199 B. Task delta +8,150 B (+0.008 MB); delta against master +494,894 B (+0.47 MB, the unmerged IP branch). Raw publish folder: 150,690,950 / 150,658,870 / 149,193,914 B. No package change, so no new CVE exposure. Well under +5 MB, 55 MB and 60 MB.

## Known limits

- K1: `FromQuery` is checked against a fake query function only; the real Dataverse answer (the `{table}id` convention, `DoesNotBeginWith`) is not run live. Onboarding's task 015 should exercise it.
- K2: the library's public surface is larger than a host needs (see Visibility).
- K3: the moved loaders still carry "BFF write path" wording in older remarks where the behaviour is the BFF's; no behaviour depends on it.
- K4: the full-solution `dotnet format` check was run on the changed files only.

## uac-r2 pass 1 fixes (2026-12-16)

Branch `ip-r1/task-029f`, on `426242fe88`. Commits: `7316d1dc9b` (F2, F3 and the by-id null answer) and `443ca6f2c4` (the BFF guard and the principal-guard hardening).

| Finding | Fix | Where |
|---|---|---|
| F2 closed reason | `sprk_nonroutine` was accepted only as Web API text, so through `FromQuery` (a `bool`) every closed reason read Unreadable and every closed right was refused undecided. Now a `bool`, or text that parses as one, is an answer (`HasFlag`); a missing column, a null value or any other value is now Unreadable. On the BFF path this is a tightening (see "uac-r2 pass 2": before 029f, any string in `sprk_nonroutine` read as routine). | `IpFilingTypeReader.cs:170` (use), `:387` (`HasFlag`) |
| F2 other parsers | Checked each against SDK typed values: stage and office choices (`OptionSetValue`), flags (`bool`), link-type applicable types (`OptionSetValueCollection`), lookups (`EntityReference`, `Guid`, text), `statecode` all already parsed. The one other gap: a filing type or office row that carries its id only as the `{table}id` `Guid` column (the row's own `Id` unset) lost its id; `PrimaryIdOf` falls back to the column. Money and `DateTime` are not read by any IP loader. | `IpFilingTypeReader.cs:400` (`PrimaryIdOf`), `:269`, `:292` |
| F2 remark | The class remark now lists the typed values the parsers take, and says `IpInvariantRegistrationTests` pins each on typed rows. | `IpFilingTypeReader.cs:49-53` |
| F3 null answer | A `null` answer to a by-id read throws `InvalidOperationException` (table and id only) instead of reading as "not found", so the numbering `RecordTextLoader` cannot silently drop the office code or suffix from a number. | `IpInvariantRegistration.cs:77-78` |
| F4 comments | "makes the key unreadable" is replaced: a throwing by-id read is not caught by `CallerLoader`; it propagates and the registry fails the chunk closed. | `IpInvariantRegistration.cs:27-29`, `IpFilingTypeReader.cs:123-126`, notes line 33 |
| Ruling Q3 condition | New guard: nothing in `Sprk.Bff.Api` references `IpInvariantReads.FromQuery` or `IpInvariantRegistration.Loaders`. The BFF's `IpRuleFactAdapters` uses only the `IpRuleFactLoaders` and `IpNumberingFactLoaders` constructors, so the guard holds as worded and the BFF needed no change. | `tests/Spaarke.ArchTests/IpBffAppOnlyRegistrationGuardTests.cs` |
| Guard hardening | The no-principal guard also flags a method (a lambda included) in `Spaarke.Dataverse.Ip*` that returns an `InvariantPrincipal`, and a call to a principal's `<Clone>$`. | `IpMigrationPrincipalGuardTests.cs` (`PrincipalReturners`, `PrincipalClones`) |

New tests:
- `IpInvariantRegistrationTests`: `FromQuery_ReadsTheClosedReasonStageOfficeLinkTypeAndParentRight_FromTypedSdkValues` (bool, `OptionSetValue`, `OptionSetValueCollection`, `EntityReference`, `Guid` primary id column), `AClosedReason_ThatDoesNotSayWhetherItIsNonRoutine_IsUnreadable_NeverRoutine`, `AClosedReason_FromTheWebApisText_StillReads` (2 cases), `AClosedReason_WithATextThatIsNotAYesNo_IsUnreadable`, `AFilingTypeRow_WithOnlyThePrimaryIdColumn_KeepsItsId`, `FromQuery_ANullAnswerToAByIdRead_IsAFailure_NeverNothingFound` (the read and the `RecordText` loader).
- `IpFilingTypeReaderParseTests` (new file): known values parse; an unknown parent rule and an unknown treaty group are each undecided (parse, read and the sibling list). Mutation check: removing `!Enum.IsDefined((IpParentRule)p)` fails 3 of these 5; removing `!Enum.IsDefined((IpTreatyGroup)g)` fails 2. The treaty-group guard already existed; neither guard is missing.
- ArchTests: `IpBffAppOnlyRegistrationGuardTests` (3: real BFF assembly empty; must-fire for `FromQuery` and for `Loaders`; must-not-fire for the loader constructors), and in `IpMigrationPrincipalGuardTests` the return and clone scans (real assembly empty; must-fire and must-not-fire controls, each fixture tripping only its own scan).

Fail-before evidence: with the new tests added and the source at `426242fe88`, the two registration and parse test classes ran 22 tests: 4 failed, 18 passed. The failures: `FromQuery_ReadsTheClosedReasonStageOfficeLinkTypeAndParentRight_FromTypedSdkValues` (closed reason `Unreadable`, expected `Read`), `AClosedReason_WithATextThatIsNotAYesNo_IsUnreadable` (the old check took any string), `AFilingTypeRow_WithOnlyThePrimaryIdColumn_KeepsItsId` (id was empty), `FromQuery_ANullAnswerToAByIdRead_IsAFailure_NeverNothingFound` (no exception). After the fix: 22 passed. The enum-guard tests passed before (the guards existed); their evidence is the mutation run above.

Known limits (added by this pass):
- The fake query differs from live Dataverse: `MoreRecords` is set only at the 5,000 limit; a timeout propagates and fails closed; activity tables would use `activityid`, but none are read.
- `now` feeds only the year token of the family number; no refusal depends on it.
- The no-principal guard does not cover reflection, or `with` on a principal a method was given (that only copies, so it cannot widen anything; the clone scan flags it in `Spaarke.Dataverse.Ip*` anyway).
- K (guard scan reach): the scan for methods that return a principal sees a return type of `InvariantPrincipal` only; it misses `Task<InvariantPrincipal>` and an `out` parameter. Construction is the control (the scan for `newobj` of any `InvariantPrincipal` in `Spaarke.Dataverse.Ip*` has no such gap).

Results after the fixes: `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip` 9,750 passed, 0 failed, 10 skipped (was 9,738: +12 new); full ArchTests 3,626 passed, 0 failed (was 3,622: +4 new; `ReferencePackContentTests` D4 did not time out); `dotnet format whitespace . --folder --include <changed .cs files>` clean.

Rulings recorded: Q3 keeps the registration's members public, on condition of `IpBffAppOnlyRegistrationGuardTests` (the BFF checks as the user and never reaches the app-only reads); Q4 confirms the `Spaarke.Dataverse.Ip.Registration` sub-namespace.

## uac-r2 pass 2 fixes (2026-12-16)

Branch `ip-r1/task-029f`, on `104a7a81ad`. Commits: the null-flag and office-id tests, the library-wrapper guard, the reader remark.

| Finding | Fix | Where |
|---|---|---|
| F3 null nonroutine flag | A present-but-null `sprk_nonroutine` is Unreadable, pinned on the BFF reader shape (every asked column present, null when empty, as `OwnedChildWrite.CallerDisplayRecords` builds it) and on `FromQuery` with a typed row whose attribute is present with a null value. | `IpStatusRulesTests.AClosedReason_WhoseNonRoutineColumnIsPresentButNull_IsUnreadable_NeverTakenAsRoutine`; `IpInvariantRegistrationTests.AClosedReason_WhoseNonRoutineColumnIsPresentButNull_IsUnreadable_NeverRoutine` |
| F3 office id fallback | An office row whose `Entity.Id` is empty and whose id is only `sprk_countryregion_refid` keeps that id (the parent-same-office check compares office ids). | `IpInvariantRegistrationTests.AnOfficeRow_WithOnlyThePrimaryIdColumn_KeepsItsId_ForTheParentSameOfficeCheck` |
| "maybe" on the BFF path | The text `maybe` in `sprk_nonroutine` is undecided (`ip_check_failed`) on the BFF reader shape. **BFF behaviour change, a fail-closed tightening:** before 029f any string in the column read as routine; now only a bool or `true`/`false` text is an answer. | `IpStatusRulesTests.AClosedReason_WhoseNonRoutineColumnIsATextThatIsNotAYesNo_IsUnreadable_OnTheBffPath` |
| F4 wording | Notes line 90 says "now Unreadable" and says it is a tightening; the `IpFilingTypeReader` class remark says exactly what the tests pin on typed rows (closed reason, stage, office, link type, parent right, a filing type's choice columns, the primary id of a filing type and an office) and that a filing type's code lists and flags are not pinned on typed values. | `IpFilingTypeReader.cs:49-55` |
| Optional guard | Nothing in `Spaarke.Dataverse` outside `Spaarke.Dataverse.Ip.Registration` references `FromQuery` or `Loaders`; must-fire control (a caller outside the namespace) and must-not-fire control (the same caller treated as inside its own namespace). | `IpBffAppOnlyRegistrationGuardTests` (+2 tests) |

Mutant evidence (each applied to `IpFilingTypeReader.cs`, run, reverted):
- `HasFlag` `_ => false` changed to `_ => true`: the two null-flag tests fail (`IpStatusRulesTests` and `IpInvariantRegistrationTests`); 2 failed, 56 passed in the three Ip reader test classes. The older absent-key tests pass under this mutant (a missing key never reaches the `switch`), which is why the present-null cases were needed.
- `ParseOffice` `PrimaryIdOf(row)` changed back to `row.Id`: `AnOfficeRow_WithOnlyThePrimaryIdColumn_KeepsItsId_ForTheParentSameOfficeCheck` fails (1 failed, 57 passed); every other test passed before the new test existed.

Known limits (added by pass 2):
- The `PrimaryIdOf` fallback is narrow: `Entity.Id` wins when it and the `{table}id` column differ.
- `ReadByIdAsync` (the `FromQuery` by-id read) does not check the id of the row it gets back; the `QueryExpression` enforces it (`{table}id = id`, `TopCount = 1`).
- The set loaders use `row.Id`, which fails closed (an unset id reads as not found or unreadable, never as another record).
- The BFF guard does not catch a future `Spaarke.Dataverse` wrapper that the BFF calls with the app-only reads inside the `Registration` namespace, or reflection. (The library guard added here closes the wrapper case for code outside the `Registration` namespace only.)

Results after pass 2: `dotnet build src/server/api/Sprk.Bff.Api/` 0 errors, 0 warnings; `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Ip` 9,754 passed, 0 failed, 10 skipped (was 9,750: +4 new); `IpBffAppOnlyRegistrationGuardTests` alone 5 passed; full ArchTests 3,628 passed, 0 failed (was 3,626: +2 new; `ReferencePackContentTests` D4 did not fail); `dotnet format whitespace . --folder --include <changed .cs files>` clean.
- DEF-27 #4383 filed (NFR-01 parent-right answer, pre-existing; uac-r2 K).

Completed 2026-12-16: merged into work/spaarke-ip-module-r1 at 411d51a46e (owner go). The merged src and tests match the reviewed tree; BFF build 0 errors, 0 warnings.

rework: fix-round-2 task 029f
