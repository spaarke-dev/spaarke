# Task 063a notes: parity baseline and runner-core guards

Design: `notes/task-063-design.md` §3.3, §5 and §7 (row 063a). No product code changes in 063a.

## 1. Base-SHA parity run

**Base.** `origin/master` at `604e525e59` (the design's baseline SHA). Run on branch `task/consolidation-063ab` at `6b7ee3bc16`, which adds only the design note on top of the base (no code), on 2026-12-11, `-p:NuGetAudit=false`, Debug, `--no-build` after one build of `tests/unit/Sprk.Bff.Api.Tests`.

| Suite | Test classes | Passed | Failed | Skipped | Total |
|---|---|---|---|---|---|
| Intake parity set (design §5, all paths below) | 63 classes in 42 files | **1132** | 0 | 0 | 1132 |
| Run-record set (below) | 23 classes in 19 files | **553** | 0 | 1 | 554 |
| `tests/Spaarke.ArchTests/Intake*Tests.cs` (4 files) | 4 | **13** | 0 | 0 | 13 |

The one skip is `PlaybookRunWidgetResourceTests.ResourcesRead_WhenTheWidgetIsBuilt_…`, which skips when the MCP widget bundle is not built locally (it is the same on every run).

Every later 063 PR records the same three counts, from the same filters.

### How the filters are built

Every test class (namespace + class name) declared in a file of the set below becomes one `FullyQualifiedName~{ns}.{class}` term; the terms are joined with `|` and passed to `dotnet test tests/unit/Sprk.Bff.Api.Tests/Sprk.Bff.Api.Tests.csproj --filter …`. All these paths compile into `Sprk.Bff.Api.Tests` (the csproj globs `integration/{contract,auth,regression,seam,data-mutation}/**` and `unit/domain/**`). The ArchTests set runs as `dotnet test tests/Spaarke.ArchTests/Spaarke.ArchTests.csproj --filter FullyQualifiedName~Spaarke.ArchTests.Intake`.

Intake parity set (design §5):
- `tests/integration/data-mutation/Intake/**`, `tests/integration/seam/Intake/**`, `tests/integration/auth/Intake/**`
- `tests/integration/contract/Api/Intake/**`, `tests/unit/domain/Intake/**`
- `tests/integration/regression/Issue3688_IntakeRunClaimAfterSenderMarkerWriteTests.cs`, `tests/integration/regression/Intake10_1_*.cs`
- `tests/integration/regression/RouteAuthorization/IntakeClaimRouteRetirementTests.cs`
- `tests/integration/contract/Api/Admin/IntakeRuns*.cs`, `tests/integration/contract/Api/ExternalAccess/ExternalIntake*.cs`
- `tests/integration/contract/Api/Office/OfficeJobStatusIntakeRunContractTests.cs`, `tests/integration/contract/Catalog/IntakeHarnessBindingContractTests.cs`

Run-record set (`PlaybookRunRecordStore` and its readers):
- `tests/integration/data-mutation/PlaybookRuns/**`
- `tests/integration/auth/Ai/PlaybookRun*.cs`, `tests/integration/auth/Ai/DetachedPlaybookRunnerTests.cs`, `tests/integration/auth/Mcp/Playbooks/PlaybookRun*.cs`
- `tests/integration/contract/Api/Mcp/Playbooks/PlaybookRun*.cs`, `tests/integration/contract/Api/Ai/PlaybookRun*.cs`
- `tests/integration/regression/Issue3615_PlaybookRun*.cs`, `tests/integration/regression/Issue3757_PlaybookRun*.cs`
- `tests/unit/Sprk.Bff.Api.Tests/Api/Ai/PlaybookRunEndpointsTests.cs`, `tests/unit/Sprk.Bff.Api.Tests/Services/Ai/PlaybookRunIdentityTests.cs`

The filter builder (a 60-line script that reads the namespace and the `class` declarations of each file with a `[Fact]` or `[Theory]`) was run from the session scratchpad; the globs above are its whole input. A filter term is a substring match, so a class whose name extends a listed one is also run; the filter is the same on every run, so the counts compare.

## 2. The guards (all in `tests/Spaarke.ArchTests`, the blocking tier)

| Guard | Pins | Must fire | Must not fire |
|---|---|---|---|
| `RunnerCoreDependencyDirectionTests` | No type in `Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner` or `…Ai.PlaybookRuns` references a type in `Sprk.Bff.Api.Services.Intake*`: signatures (base, interfaces, constraints, fields, properties, events, parameters, returns, attributes) and IL (method, field and type tokens, with generic arguments). A source check over the two folders (comments removed by Roslyn) catches a `Services.Intake` qualifier or `using`, or a leading `Intake.` qualifier, because a `const` leaves no IL token. Passes trivially today: the Runner namespace is empty, `PlaybookRuns` names `Intake` only as an enum member | planted core types (field, call, static field load, cast, a generic base `List<IntakeRunClaim>`); planted source with `using`, alias, `global::` and leading `Intake.` (4 hits) | a clean core type; comments, doc comments, `PlaybookRunTriggerSource.Intake`, `IntakeLike.Value` |
| `OnBehalfOfProducerGuardTests` | uac-r2's `\bOnBehalfOf\s*=(?!=)` over every `.cs` under `src/` (comments removed by Roslyn, strings kept, so text in a string fails closed), plus an explicit `new RunIdentity(…)` whose on-behalf-of argument (2nd positional, or named) is not `null`/`default`, plus any other `RunIdentity(` that is not the record's declaration. Producers pinned as `{file}::{member}`, one site each: `PlaybookOrchestrationService.cs::BuildRunRecord`, `PlaybookRuns/DetachedPlaybookRunner.cs::WriteBindingRunRecordAsync`. **Compiled twin**: every IL call of an `OnBehalfOf` setter and every `newobj` of `RunIdentity`'s positional constructor, pinned by caller: the same two setters, plus `DurableStepContext::.ctor` (its `= new(null, null)` default; IL cannot tell a null argument apart, so it is pinned with that reason). Stale entries fail | planted text: initializer, `with`, member assignment (no spaces), expression-bodied `OnBehalfOf =>`; `new RunIdentity(a, b)`, qualified with named args, reversed named args, a bare `RunIdentity(b)`; compiled: a target-typed `new(a, b)`, a `with`, an initializer, an initializer inside an async method | `==`, `!=`, `==` without a space, line/block/doc comments, `OnBehalfOfScope =`, `new RunIdentity(a, null)`, `OnBehalfOf: default`, `default(Guid?)`, `nameof`, the record declaration |
| `RunnerCoreConsumerCensusTests` (draft; final in 063j) | Two exact, shrink-only sets read from the BFF's IL by outermost type. **Claim writers** (constructs `DurableRunRowStore<>`, by name, or calls `UpdateIfRowVersionMatchesAsync` and loads `"sprk_processingjob"`): `IntakeRunStore`, `Rules.Evaluation.RunRecorder`. **Table writers** (the claim writers, plus `IGenericEntityService` create/update/upsert/bulk/delete with the table name, plus `IProcessingJobService` create/update): those two plus `OfficeJobStatusService`, `IndexingWorkerHostedService`, `ProfileSummaryWorker`, `UploadFinalizationWorker` | a planted handler with its own If-Match claim on the table; a planted `DurableRunRowStore<string>` construction; a planted plain create (table writer only); a planted `IProcessingJobService` writer | an If-Match write on `sprk_document`; a type that only reads the job table |

**Census findings (063a).**
- The table's writers are exactly the six typed writers above. `RecordTableRules` refuses every generic create, update and delete of `sprk_processingjob` (`CreatedOnlyByItsWriter`), so the generic paths are not writers.
- `OnboardingStageRunCreator` (job type 8), which `RecordTableRules`'s comment lists, is not in this repository's BFF, so it is not in the census.
- `WorkforceRoleCeilingGate`, `RecordCreatorPerson` and `RecordTableRules` name the table but write nothing.

**Design deltas, recorded here.**
- §3.3 lists `DurableRunRecorder.cs` and `RunOnBehalfOfResolver.cs` as producers. Neither file exists yet, and a pinned entry with no site fails as stale, so 063a pins today's two (as §7 says). 063g adds the recorder; the resolver assigns nothing and is never listed.
- §3.3 says "positional `new RunIdentity(` or `RunIdentity(`". A target-typed `new(a, b)` never names the type in source, so the compiled twin was added. That twin is why `DurableStepContext`'s default appears in the compiled list.
- §5 names the census `RunnerCoreConsumerCensusTests` and scopes it to claims. 063a also drafts the wider "who writes the table" set, because §5 asks to census "the Office and rules writers". The Office writers do not use If-Match, so they appear only in the table-writer set.

## 3. Seeding proofs (2026-12-11)

One probe file, `src/server/api/Sprk.Bff.Api/Services/Ai/DurableWorkflows/Runner/SeedProbe.cs` (namespace `…DurableWorkflows.Runner`), was added, the BFF and ArchTests were rebuilt, and the three guard classes were run. The file held:
- `using Sprk.Bff.Api.Services.Intake;` and `IntakeRunStore.RunIdFor(…)`;
- `const string Code = IntakeRunCodes.HarnessDisabled`;
- a `PlaybookRunRecord` initializer with `OnBehalfOf = requested`;
- `RunIdentity identity = new(a, b)`;
- `entities.UpdateIfRowVersionMatchesAsync("sprk_processingjob", …)`.

Six guard tests failed, each naming the probe:
- direction, compiled: `SeedProbe: IL method IntakeRunStore.RunIdFor in Run -> Sprk.Bff.Api.Services.Intake.IntakeRunStore`;
- direction, source: `SeedProbe.cs:4: 'Services.Intake'`;
- on-behalf-of, source: `NEW PRODUCER …/SeedProbe.cs::Record at …SeedProbe.cs:16`. The target-typed `new(a, b)` is not seen in source, as designed;
- on-behalf-of, compiled: `NEW PRODUCER new RunIdentity: …SeedProbe::Identity` and `NEW PRODUCER set_OnBehalfOf: …SeedProbe::Record`;
- census, claim writers: `NEW …SeedProbe (ClaimAsync -> IGenericEntityService.UpdateIfRowVersionMatchesAsync)`;
- census, table writers: the same line.

The probe was then deleted (with its folder) and the build rerun. `git status` was clean apart from the new test files, and all 20 new tests plus the 13 Intake ArchTests passed.
