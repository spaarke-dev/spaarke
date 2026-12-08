# Task 011 — chat tool metadata reads through CallerMetadataReadMemo (FR-07 / P7)

Rigor FULL · opus @ high · step mode directional · parallel run (worktree agent branch, based on `work/bff-performance-r1` 28c0498a90).

## Step 1 — inventory (re-grep of `EntityDefinitions(` in `Services/Ai/Handlers`)

Every handler gets its caller client by constructor injection (`IDataverseUserClient`, the transient typed `DataverseUserClient`,
which takes its bearer token from the ambient request via `IHttpContextAccessor`). All handlers run inside the chat request (SSE
stream, or the confirm request that resumes a gated write), so every one has a request scope; the POML escalation trigger did not fire.

| Handler | Caller-token metadata reads | Changed |
|---|---|---|
| DataverseCreateRecordHandler | `EntitySetName,PrimaryIdAttribute,OwnershipType`; write mapper (relationships, related entity sets); the "for"-person re-map | memo |
| DataverseUpdateRecordHandler | pre-confirm `EntitySetName` (aligned to `EntitySetName,PrimaryIdAttribute`); execute `EntitySetName,PrimaryIdAttribute`; write mapper | memo |
| DataverseDeleteRecordHandler | `EntitySetName` (aligned to `EntitySetName,PrimaryIdAttribute`) | memo |
| DataverseDescribeHandler | schema (`…&$expand=Attributes`); record `EntitySetName,PrimaryIdAttribute` | memo |
| DataverseReadQueryHandler | `EntitySetName,PrimaryIdAttribute&$expand=Attributes(LogicalName,AttributeType)` | memo |
| EmailDraftToolHandler | `sprk_communication` `EntitySetName,PrimaryIdAttribute`; write mapper | memo |
| GridOverviewHandler | `EntitySetName,PrimaryIdAttribute` | memo |
| DataverseDescribeHandler `tables/` list | `EntityDefinitions?$select=…` (no `(`: not a per-table read; the memo passes it through) | no |
| DataverseSearchDataHandler, SendWorkspaceArtifactHandler | no `EntityDefinitions(` read | no |

## Decisions

- **One seam file**: `Services/Ai/Handlers/Dataverse/ChatToolMetadataReads.cs` (`For(client, IHttpContextAccessor?)` =
  `CallerMetadataReadMemo.For(client, RequestScope.Of(accessor?.HttpContext))`). Reason: the ArchTest
  `RequestMetadataScopeCallerGuardTests` allow-lists the callers of `RequestScope.Of`; one file for the chat handlers keeps that list
  at two entries with one stated reason, instead of seven. No DI registration, no interface (ADR-010).
- **Only metadata reads go through the memo.** The memo is a local per call; every row read, access check (WhoAmI, AppendTo), and
  write keeps the handler's own `_dataverse`, so downstream type gates (`CallerMetadataReadMemo.For`, the decision access window) still
  see the `DataverseUserClient`. The write mapper is passed the memo (it issues only `EntityDefinitions(` GETs).
- **Paths aligned**: delete and update pre-confirm read `?$select=EntitySetName,PrimaryIdAttribute` (was `EntitySetName`), the shape
  describe-record, update, grid and email-draft already read, so the tools share one read per table per request. Same round trip,
  one more small column. Remaining distinct shapes per table: create (`+OwnershipType`), describe schema and read_query (with
  `$expand=Attributes`) — unifying them would mean reading attributes on every write; not done (no measured need).
- **`IHttpContextAccessor` as an optional last constructor parameter** on create, update, delete and grid (describe, read_query and
  email-draft already inject it). Registered by `AddToolFramework` (`AddHttpContextAccessor`), so DI fills it; existing test
  compositions keep compiling and, without it, each call keeps a memo of its own (no sharing, behaviour as before).
- **ArchTest edited** (`tests/Spaarke.ArchTests/RequestMetadataScopeCallerGuardTests.cs`): allow-list now ChildRecordEndpoints.cs +
  ChatToolMetadataReads.cs; both must be seen (lost-signal check kept for each). Must-fire/must-not-fire controls unchanged.
- **Doc**: `CallerMetadataReadMemo.RequestScope` "Who gets it" paragraph names the chat handlers' seam (doc only, so the comment
  does not contradict the code).

## Tests

`tests/unit/Sprk.Bff.Api.Tests/Services/Ai/Handlers/ChatToolMetadataReadsTests.cs` — the real `DataverseUserClient`
(`RealCallerClientRig`) over a counting wire, because the request store is shared only for that concrete type (a Moq client
would prove nothing about sharing). Scope = the contract plus the two negatives:
1. describe-record + two deletes on one table in one request → one metadata GET, two DELETEs, every call with the caller's token;
2. negative: metadata 404 → tool fails, no DELETE;
3. negative: a failed (503) read is not kept → the next call asks again.
The other handlers use the same one-line seam; their existing suites (mocked client, so a memo per call) prove their behaviour is
unchanged.

## Known limits (K-class)

- K4: a handler invoked with no request (none today — the client fails closed without one) gets a memo per call, not shared.

- Test placement: the new tests sit in `tests/unit/...` as the POML names, and use the `RealCallerClientRig` wire (the pattern of
  `tests/integration/data-mutation/Signals/CallerMetadataReadMemoRequestScopeTests.cs`) rather than a mocked
  `IDataverseUserClient`, because the share is gated on the concrete type and the caller's token is visible only on the wire.

## Results

- Commit `32234a0f1e` (implementation, tests, ArchTest allow-list, notes).
- Build: `dotnet build src/server/api/Sprk.Bff.Api/` — succeeded, 0 warnings, 0 errors.
- Tests: scoped run (new tests, create/update/delete/describe/read_query/email-draft/grid handler suites, memo request-scope tests)
  555 passed / 0 failed; ArchTest `RequestMetadataScopeCallerGuardTests` 3/3 passed.
- Must-fire control: reverting the delete handler's read to the raw client fails the sharing test (1 failed / 2 passed); restored.
- Publish size (Release, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`, fresh worktrees at short paths):
  master `d2b48b089e` 44,258,987 bytes (42.209 MB, 186 files); master + this commit (cherry-picked cleanly) 44,259,341 bytes
  (42.209 MB, 186 files). Delta **+354 bytes**.
- CVE: no package added or changed (N/A).
- Quality gates: code review and ADR check run in-session (ADR-009 request scope only, no access answer or failure kept; ADR-010 no
  new registration or interface; ADR-028 reads stay OBO on the caller's client; ADR-038 tests + ArchTest controls kept). The
  independent adversarial review could not be launched (concurrent subagent limit) — **pending for the coordinator**.

## Same-pattern sites outside this task's folder (listed, not changed — operator's call)

Caller-token-looking `EntityDefinitions(` reads in `Services/Ai` outside `Handlers/` (not verified whether each is caller or app-only):
`Services/Ai/ConstrainedFieldResolver.cs:237`, `Services/Ai/ScopeResolverService.cs:788`, `:852`,
`Services/Ai/Insights/RecordTopicReader.cs:266`, `Services/Ai/WorkProductRecordPersister.cs:424`. Helpers the handlers call with
their raw client also read metadata (`OwnedChildWrite`, `ParentLineage`, `CallerWriteAuthorization`) — left on the raw client so their
own type gates still see the `DataverseUserClient`.
