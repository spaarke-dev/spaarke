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
  (IP type, route, filing kind, code not starting `XX-`); a paged or throwing sibling query is `null` (fails closed).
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
