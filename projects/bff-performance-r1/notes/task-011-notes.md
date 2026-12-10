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

## Review fixes (review-011: F4, F2, F2)

1. **Sharing test proved nothing (F4).** The delete tool's pre-change read was `?$select=EntitySetName` and the describe tool's was
   `?$select=EntitySetName,PrimaryIdAttribute`, so counting one exact path passed on the parent commit (28c0498a90). The sharing
   tests now count every GET whose path starts with `EntityDefinitions(LogicalName='account')` (`CountingWire.MetadataReads`) and
   expect exactly one per table. Added: two creates on one table in one request (one entity-set read, one relationships read, two
   POSTs) and two `read_query` calls on one table (one metadata read, two list queries). Every call asserted as the caller's token.
   - Fail-before proof: `ChatToolMetadataReads.For` temporarily returned `CallerMetadataReadMemo.For(caller, null)` (a memo per call,
     i.e. no sharing, the per-read cost of the parent) — see the result line below; restored afterwards.
2. **Guard weakened (F2).** `ChatToolMetadataReads.For` is `internal static`, so any BFF file could open the request's store through it
   without the `RequestScope.Of` scan firing. `RequestMetadataScopeCallerGuardTests` now also fails on `ChatToolMetadataReads.For(`
   in any `src/server` file outside `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/` (the handlers live there and one level
   below it), with a must-fire and a must-not-fire control, and a lost-signal check (at least one caller exists).
3. **Stale docs (F2).** `CallerMetadataReadMemo.RequestScope` remarks no longer say a chat client in a request never touches the store;
   they list the two callers that open it (the child-records route's creates, the chat tool handlers' metadata reads). The guard
   class remarks no longer say "every create". Comment-only changes; no production behaviour change.

### Review-fix results

- Fail-before (sharing disabled via `CallerMetadataReadMemo.For(caller, null)`, tests `ChatToolMetadataReadsTests`): 3 failed / 2 passed.
  describe + 2 deletes: expected 1 metadata GET of `account`, found 3; two creates: expected 1 entity-set read, found 2; two
  read_query calls: expected 1 metadata GET, found 2. The two negative tests (404 stops before the write; a failure is not kept) pass either way, as they should. Restored; with sharing, 5/5 pass.
- Guard fail-before: a temporary `Services/Jobs/ZzTempProbe.cs` calling `ChatToolMetadataReads.For(` made
  `OnlyTheChatToolHandlers_CallChatToolMetadataReads` fail ("1 call(s) ... outside .../Services/Ai/Handlers/"); file removed; 6/6 pass.
- After: unit scoped run (ChatToolMetadataReadsTests + create/update/delete/describe/read_query/email-draft/grid/memo suites)
  549 passed / 0 failed; `RequestMetadataScopeCallerGuardTests` 6/6 passed (3 existing + 3 new). BFF and test projects build with no errors.

## uac-r2 conditions

Conditions from the uac-r2 access review of the request-scoped metadata store (`ChatToolMetadataReads.For`).

1. **Nothing that outlives the request may call `ChatToolMetadataReads.For` with a captured accessor.** A detached runner, a job or a
   continuation has no `HttpContext` (or an ended one), so `For` gives it a memo of its own: no shared store, nothing from an earlier
   request's store reused. Do not hand such code the request's accessor to "borrow" the store.
2. **A cached metadata answer only replaces a metadata read, never an access check.** Only a successful `EntityDefinitions(...)` answer
   is kept (never a row, an access answer or a failure). Write paths keep their own access check before the write; a table the caller
   cannot read still fails at its own first read in the request.

Pinned in `ChatToolMetadataReadsTests` (no production change):
- `WithNoHttpContext_EachCall_GetsAMemoOfItsOwn_SoTwoCallsBothReadDataverse`: two `For` calls with an accessor whose `HttpContext` is null
  give different memos and both read Dataverse (2 GETs).
- `WithNoHttpContext_NothingFromAnEarlierRequestsStore_IsReused`: after a request populated its store (control: its second call is
  answered from the store, 1 GET), a no-`HttpContext` call asks again (2 GETs).
- `TwoDifferentHttpContexts_NeverShareAnAnswer`: request B does not reuse request A's answer (2 GETs; each request shares its own).

Harness note: a real `DataverseUserClient` fails closed without an ambient `HttpContext`, so it cannot send for truly detached code.
The tests keep the AMBIENT request (the client's bearer source, so the read reaches the counted wire) separate from the accessor passed
to `For` (which picks the store); a null-`HttpContext` accessor is what a continuation outliving its request holds.

Fail-before proof: see the result lines below.

### uac-r2 conditions: results

- Fail-before (a): `ChatToolMetadataReads.For` temporarily used `RequestScope.Of(requests?.HttpContext ?? SharedStaticContext)` (a no-`HttpContext`
  call shares one static store). Scoped run: 2 failed / 6 passed. Failed: `WithNoHttpContext_EachCall_GetsAMemoOfItsOwn...` (expected 2
  GETs, found 1) and `WithNoHttpContext_NothingFromAnEarlierRequestsStore_IsReused` (expected 2, found 1; the static store already held
  the answer). The request-sharing and two-HttpContexts tests pass, as they should. Restored.
- Fail-before (b): `For` temporarily used `RequestScope.Of(SharedStaticContext)` (every call, every request, one static store). Scoped
  run: 5 failed / 3 passed. All three new tests failed (`TwoDifferentHttpContexts_NeverShareAnAnswer` on its control step: the static
  store kept answers from earlier tests, so even request A found 0 GETs), plus two pre-existing sharing/negative tests that the leak
  also breaks. Restored (`git checkout` of the production file; no production change in the commit).
- After: `ChatToolMetadataReadsTests` 8/8 passed (5 existing + 3 new).
