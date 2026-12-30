# Task 002 notes — route call profile

Rigor STANDARD (tags testing, integration-test; test code only). Model tier sonnet, effort high. Step mode directional.
`conflict-check`: the task changes only `tests/integration/data-mutation/**` (no BFF, SpaarkeAi, CI or skill path), so no watchlist glob matches.

## What changed (tests only; nothing under `src/`)

- `tests/integration/data-mutation/Signals/RouteCallProfile.cs` (new, same folder family): the route-agnostic profile. It is the
  existing `DecisionCommitCallProfile` mechanism moved up, not a second one. Added: `CallBoundary` (Dataverse, Graph, ServiceBus) on every
  `Call`; `Wrap<T>(inner, seam, boundary)`; `GraphWire` (counting `HttpMessageHandler` under a `GraphServiceClient` or any `HttpClient`);
  `JobQueue()` (a `Mock<JobSubmissionService>` whose four queue methods record at ServiceBus, target = job type); `Count(boundary, operation, target)`;
  `Counts()` (per boundary, per `"{boundary}/{operation}"`, plus duplicates); `DuplicateMetadataReads`.
- `DecisionCommitCallProfile.cs`: now `: RouteCallProfile`, keeping only the per-step executor wrapper (`Staged`), the decision `Summary()` and
  `ProfiledProbe`. Public surface its consumers use is unchanged (`Wrap`, `CallerWire`, `Calls`, `MetadataReads`, `WriteTranscript`, `Table`, `Clear`, `Latency`, `Tokenize`).
- `SecureChildOwnershipAiToolTests.DecisionCommitLatency.cs`: the "each metadata path read once" assertion now reads `DuplicateMetadataReads` (same assertion and message content), so the new API is exercised on real data.
- `RouteCallProfileTests.cs` (new): one contract test (counts by boundary and operation) and the two controls.

## Boundaries observed without changing `src/`

- Dataverse: unchanged (SDK interfaces by `DispatchProxy`, caller Web API by `CallerWire`, probe wire).
- Graph: `GraphWire` at the HTTP handler. Kiota's `GraphServiceClient` accepts a request adapter built over an `HttpClient`, as `SpeContainerPagingTests` does. A Graph-facing interface can also be wrapped with `Wrap(..., CallBoundary.Graph)`.
- Service Bus: `JobSubmissionService` is a class with virtual queue methods (the pattern `CommunicationPostSendTests` and `InboundSameNameAttachmentsTests` already use), so `JobQueue()` counts there. A `ServiceBusSender` used directly (`ServiceBusSenderCache`) is not counted by this helper.
- The escalation trigger did not fire.

## Decisions

- A "request" is one profile instance (or the window between `Clear()` calls); `Recording` still switches it off for warm-up.
- A duplicate metadata read is the same normalised path (ids replaced by `{id}`, query kept) read more than once, as the ISS-010 assertion already defined it. A table's sub-path (`/Attributes`) is a different read.
- SDK `RetrieveEntity` requests (app-only `MetadataService`) are counted as Dataverse operations but are not `EntityDefinitions(` reads, so they are not in `MetadataReads` (the pinned 21-path count of the decision test depends on that). Task 003 can count them with `Count(CallBoundary.Dataverse, "RetrieveEntity")`.
- Test scope beyond the stated contract and the two controls: none.

## Out-of-scope defects found

None.

## Verification

See the completion section below.

- Build: `Sprk.Bff.Api.Tests` builds with 0 errors on the changed files.
- Tests (filter `RouteCallProfileTests` + `SecureChildOwnershipAiToolTests`, which holds every consumer of the profile): 889 passed, 0 failed, 0 skipped. The three new tests and `Iss010_OnTheRoute_TheFourCreates_ReadEachMetadataPathOnce` (now on `DuplicateMetadataReads`, still pinning 21 distinct paths) pass.
- `git status`: only `tests/` and `projects/bff-performance-r1/` changed; no file under `src/`.
- Quality gates (self-run; independent review pending for the coordinator): code-review of the diff found no F-class finding (the shared counting path was moved, not rewritten; the consumers' pinned outputs pass). adr-check: ADR-038 satisfied (each new test names a count or a duplicate list; files under the KEEP path `tests/integration/data-mutation/`), no ADR touched in `src/`.
- Known limit (K-class, none a defect on a real path): `JobQueue()` records the four `JobSubmissionService` queue methods but the contract test drives only two of them; a direct `ServiceBusSender` send is outside it.

rework: none task 002
