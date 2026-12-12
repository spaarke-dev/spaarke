# Task 003 notes — per-route call-count budget tests

Rigor STANDARD (tags testing, integration-test, bff-api; test code and one JSON file only). Model tier sonnet, effort high. Step mode directional.
`conflict-check`: the task changes only `tests/**` (no BFF, SpaarkeAi, CI or skill path); no watchlist glob matches.

## What changed (tests only; nothing under `src/`)

- `tests/integration/data-mutation/RouteBudgets/route-call-budgets.json` (new): the ratchet baseline. Per route: `dataverse`, `graph`, `serviceBus`,
  `metadataReads`, `duplicateMetadataReads` (reads of the same normalised path beyond the first). A header line says how to change it.
- `tests/integration/data-mutation/RouteBudgets/RouteCallBudgets.cs` (new): loads the baseline, turns a `RouteCallProfile` into the same five numbers,
  returns the violations (any number above the baseline). Lowering passes, raising fails.
- `tests/integration/data-mutation/RouteBudgets/RouteCallBudgetTests.cs` (new): the attach and send budget tests, plus the ratchet's controls
  (must-fire: one extra call at each boundary, one extra metadata read of a table already read; must-not-fire: at or below the baseline; a theory that the
  baseline names all four routes).
- `tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.RouteCallBudget.cs` (new, a partial of the existing harness class): the
  matter-create and document-create budget tests.
- Shared helpers, small: `tests/integration/Shared/Dataverse/TestRecordContainerResolver.cs` gets two optional `init` seams on `DocumentPointerWorld`
  (`EntitySeam`, `ItemReaderSeam`, default null = unchanged) and `DocumentContainerRelocatorTests.Environment(...)` passes them through, so the attach test
  can count the document-pointer world's reads. `Sprk.Bff.Api.Tests.csproj` gets one `Content` item copying the baseline next to the test assembly.

## Placement (deviation from the POML's path, one line)

The POML names `tests/integration/performance/`. That folder is not a KEEP path and has no `Compile Include`, so a file there would compile nowhere
(tests/CLAUDE.md: a test that fits no KEEP path is the wrong shape; a second identical glob breaks the build). The tests and the baseline are in
`tests/integration/data-mutation/RouteBudgets/` (the folder the route profile already lives next to). **Task 010 (and any later task) edits
`tests/integration/data-mutation/RouteBudgets/route-call-budgets.json`**; the coordinator should correct the path in 010's POML and in TASK-INDEX "hot files".

## How each route is driven (ADR-038: the real route, module boundaries doubled)

| Route | Driven through | Counted boundaries |
|---|---|---|
| matter-create (`POST /api/v1/child-records/sprk_matter`) | the real handler `ChildRecordEndpoints.CreateAsync` over the real `RecordCreationService` and the real transient `DataverseUserClient` of the ISS-010 four-action world; an unfiled matter with matter type and practice area binds | caller wire, owner resolver, app-only writer, stamp and share seams, the caller-access probe |
| document-create (`POST /api/v1/child-records/sprk_document`) | same world; a document filed under an ordinary matter | same |
| document-attach (`POST /api/v1/documents/{id}/file`) | the real documents mapper, filters and handler on a TestServer host (the host of `DocumentFileAttachContractTests`), the real relocator and resolver | caller rights (`IAccessDataSource`), the world's entity service, the SPE facade (Graph) |
| communication-send (`POST /api/communications/send`) | `WebApplicationFactory<Program>` of `CommunicationRecordAuthorizationHost` (real route, filters, `CommunicationService`); an email filed to a matter, no attachments | every Dataverse double, the email channel sender (Graph sendMail), the job queue (Service Bus), the caller-access probe |

The matter and document creates are driven in-process through the handler, as the repo's existing create suites do (they call the same handler; the HTTP-bound
filters on that route group are not what the budget guards). No new production seam was needed; the escalation trigger did not fire.

A budget is one request on a host that has served nothing before it (no warm cache), so it is an upper bound on a steady-state request.

## Budget numbers (today's code, recorded as the ratchet baseline)

| Route | Dataverse | Graph | Service Bus | Metadata reads | Duplicate metadata reads |
|---|---|---|---|---|---|
| matter-create | 20 | 0 | 0 | 7 | 0 |
| document-create | 14 | 0 | 0 | 4 | 0 |
| document-attach | 7 | 1 | 0 | 0 | 0 |
| communication-send | 22 | 1 | 1 | 0 | 0 |

Observations the baseline does not hide (none is a defect on a real path found by this task; they are facts for tasks that lower the numbers):
- matter-create reads `EntityDefinitions(LogicalName='sprk_matter')`, `sprk_mattertype_ref` and `sprk_practicearea_ref` twice each, and document-create reads
  `sprk_document` twice, each pair with DIFFERENT query strings. By the profile's definition (same normalised path, query kept) these are not duplicates, so
  `duplicateMetadataReads` is 0; the `metadataReads` number (7 and 4) is what stops a third read. FR-07's memo task can lower them.
- communication-send: the one Service Bus job is `GateDecisionRecord`; the thread, enrichment, participants and arrived steps run inline (most of the 22
  Dataverse calls), which is what tasks 020 and 021 move to the post-send job. Task 021 will raise `serviceBus` and lower `dataverse`: a reviewed baseline edit.
- document-attach: task 030 will add one Service Bus job (`RagIndexing`) to this route: a reviewed baseline edit.

## Known limits (K-class, none a defect on a real path)

- K2: the send host's `IDataverseService` double cannot back the SPE archive step (`SecurableEntityRegistry` needs the real client), so the `.eml` archive
  fails non-fatally there (the frozen contract body already carries an `archivalWarning`). The send budget therefore does not count the archive's calls, nor
  a send with attachments. Counting them needs a real-client-backed Dataverse double: a separate piece of test infrastructure, not done here.
- K2: the attach budget counts the SPE facade's calls from the facade double's recorded invocations (a class, not an interface a proxy can wrap), so each has
  no call-site name in the profile table.
- K4: `RouteCallProfile` counts a probe batch (`GetCallerRightsForRecordsAsync`) as one call.

## Ratchet demonstration (acceptance: raising a count fails)

1. First run with all baselines at 0: every route test failed and printed its counts (attach: "7 Dataverse calls, the baseline allows 0", and so on).
2. Then with the baseline filled and attach lowered 7 → 6: `DocumentAttach_OfTheUploadersOwnFile_StaysWithinItsCallBudget` failed with
   `document-attach: 7 Dataverse calls, the baseline allows 6`; restored to 7, it passes. The restored file is the committed one.
3. Controls in the suite itself (no file edit needed): `OneCallAboveTheBaseline_ReportsAViolation` (three boundaries), `OneExtraMetadataRead_OfATableAlreadyRead_ReportsAViolation`
   (the spec's must-fire: one extra `EntityDefinitions(` read fails), `ARequestAtOrBelowItsBaseline_ReportsNoViolation` (must-not-fire).

## Out-of-scope defects found

None.

## Verification

- Build: `Sprk.Bff.Api.Tests` builds with 0 errors, 0 warnings.
- Tests (filter: the new tests, `RouteCallProfileTests`, `DocumentContainerRelocatorTests`, `DocumentFileAttachContractTests`, `CommunicationSendContractBaselineTests`,
  i.e. everything that uses a file this task touched): 164 passed, 0 failed, 0 skipped. The 13 new tests are in that count.
- `git status`: only `tests/` and `projects/bff-performance-r1/` changed; no file under `src/`.
- Quality gates (self-run; independent review pending for the coordinator): code-review of the diff found no F-class finding. adr-check: ADR-038 satisfied
  (real route, doubles only at module boundaries, no `Mock<HttpMessageHandler>` of the BFF's own HTTP, KEEP path `tests/integration/data-mutation/`, names state scenario and
  result); no `Stopwatch`/`Task.Delay`/`DateTime.UtcNow` in the new tests. ArchTests run: see the commit message / report.

rework: none task 003
