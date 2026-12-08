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

## Results

(filled at completion)
