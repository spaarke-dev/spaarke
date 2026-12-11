# Task 422: held field change accept endpoint (uac-r2 K1)

> spaarke-rules-engine-r1 task 422. Implements uac-r2's binding precondition K1 from its access review of task 404 (notes/task-404-field-writes.md section 11, 2026-12-11). Branch `work/spaarke-rules-engine-r1-t422`. The diff goes to uac-r2 before merge (the main session sends it).

## 1. What was built

| Piece | Where | What |
|---|---|---|
| Route | `src/server/api/Sprk.Bff.Api/Api/Rules/RulesFieldOutcomesEndpoints.cs` | `POST /api/rules/events/{targetId:guid}/held-changes/{heldChangeId:guid}/accept` under the `/api/rules` group (`RequireAuthorization()`). |
| Filter 1: internal callers | same file, `RulesEndpoints.RequireInternalCallerAsync` | The one externality definition, `CallerExternality.ClassifyCallerAsync`: a flagged `sprk_isexternal` systemuser, or no active systemuser for the token's `oid` (every contact), is a 403 `sdap.access.deny.internal_callers_only`. A fault or timeout is a 403 `sdap.access.error.system_failure`. Publishes the caller's `systemuserid` in `HttpContext.Items` (the `acceptedBy`). |
| Filter 2: Read on the held change | `.AddRecordRouteAccessAuthorizationFilter("read", "sprk_events", "heldChangeId")` | The shared caller-identity record check (OBO `RetrievePrincipalAccess`, gate form). No Read, an absent row, a fault or a timeout: the uniform 404. |
| Filter 3: Write on the target | `.AddRecordRouteAccessAuthorizationFilter("write", "sprk_events", "targetId")` | Same check. No Read, absent, fault or timeout: the uniform 404. Read without Write: 403 `sdap.access.deny.insufficient_rights`. |
| Handler | `RulesEndpoints.AcceptHeldChange` | Resolves `AcceptHeldChangeService` AFTER the filters (503 if it cannot be built), calls `AcceptAsync(heldChangeId, targetId, acceptedBy)`. |
| Answer mapping | `RulesEndpoints.HeldChangeAcceptResult` | Written: 200 `{heldChangeId, targetId, field}`. NotFound, `not_a_held_change`, `held_change_target_mismatch`: the uniform 404 (`ProblemDetailsHelper.UniformRecordNotFound`, the filters' own 404). `held_change_closed`, `held_change_stale`, Conflict: 409 with `errorCode`. Any other refusal: 422 with its code. An outcome the acceptance never returns (Held): 500. |
| ArchTest | `tests/Spaarke.ArchTests/AcceptHeldChangeCallerGuardTests.cs` | IL scan: the only caller of `AcceptHeldChangeService.AcceptAsync` in the BFF is `RulesEndpoints.AcceptHeldChange` (pinned by metadata identity). Controls: must fire on a direct call, a lambda, a method group and a same-named method on another type; must not fire on `nameof` and a code constant. |
| Route ledger | `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs` | `GovernedFile` for `RulesFieldOutcomesEndpoints.cs`; `ExpectedEndpointFileCount` 165 → 166 (expect a one-line merge conflict with any other branch that bumped it). |
| Unit tests | `tests/unit/Sprk.Bff.Api.Tests/Api/Rules/RulesFieldOutcomesEndpointsTests.cs` | Filter 1 (internal passes and publishes; flagged external, contact, lookup-failed, resolver timeout, flag-read fault refuse) and the answer mapping. |
| Auth tests | `tests/integration/auth/Rules/HeldChangeAcceptAuthTests.cs` | The real route, the three real filters and the real `AcceptHeldChangeService` → `UpdateFieldHandler` → `EngineEventWriter` chain over an in-memory `sprk_event` table. Host local to the file. |

## 2. Decisions

- **D-422-1 Home: the existing `RulesFieldOutcomesEndpoints.cs`, not a new `RulesHeldChangeEndpoints.cs`.** It is the FieldOutcomes area's empty slot (task 210: "the task that owns this area implements `RegisterFieldOutcomesRoutes` here"), and `AcceptHeldChangeService` lives in that area (`Services/Rules/Execution/Outcomes/Fields`, registered in `RulesModule.FieldOutcomes.cs`). A new file would need a new partial slot in `RulesEndpoints.cs`, which is pinned "never change again". The unit test is therefore named after the file (`RulesFieldOutcomesEndpointsTests.cs`), a deviation from the POML's `RulesHeldChangeEndpointsTests.cs`.
- **D-422-2 Route shape.** Both ids are in the route, so both record checks are the shared route filter (ADR-008), not handler code: `/events/{targetId}/held-changes/{heldChangeId}/accept`.
- **D-422-3 Filter order.** Internal caller first (no record is asked about for a contact), then Read on the held change, then Write on the target (the POML order). A held change the caller cannot read answers 404 before the target is asked.
- **D-422-4 One answer.** "No such held change" covers an unknown id (filter 2: the uniform 404), an event that is not a held change and a held change that vanished before the handler (service: NotFound / `not_a_held_change`); "another row" is `held_change_target_mismatch`. All are `ProblemDetailsHelper.UniformRecordNotFound`, byte-identical apart from `correlationId`. No change to `AcceptHeldChange.cs` was needed.
- **D-422-5 The internal-caller check is a small filter local to the route, not a new shared filter.** Existing: `FinanceAuthorizationFilter` step 0 (Finance-only metadata and denial modes) and `InternalPlaneDocumentNarrowing.ClassifyCallerAsync` (a narrowing, and no systemuserid). Both use the same definition this filter uses, `CallerExternality.ClassifyCallerAsync`; a shared "internal callers only" filter can be extracted when a second route needs it. `Services.Ai.Context` is allowed outside the AI namespace (ArchTest D-66 bans only `Services.Ai.Handlers.Dataverse`).
- **D-422-6 Timeout.** No new timer: the record checks' probe uses a typed `HttpClient` with a 15 s timeout (`ExternalAccessModule.cs`, `AddHttpClient<CallerRecordAccessProbe>`), whose expiry is an exception the route filter turns into a denial; the externality lookup's timeout is an exception filter 1 turns into a 403. Both are tested with `TaskCanceledException`.
- **D-422-7 The service is resolved after the filters** (as the Interactive area does), so an environment that cannot build the field-write path answers 503 to an authorized caller and never turns a 403/404 into a 500.

## 3. K1 clauses, where each is met

(Line numbers: `RulesFieldOutcomesEndpoints.cs` at the commit below.)

| K1 clause | Met by |
|---|---|
| Write on the TARGET row, as the caller, ADR-008 filter | `RulesFieldOutcomesEndpoints.cs:59`, filter 3 (`.AddRecordRouteAccessAuthorizationFilter(HeldChangeTargetWriteOperation, HeldChangeEventSet, "targetId")`); the probe asks with the request's own bearer token |
| Fail closed on fault or timeout | `RecordRouteAccessAuthorizationFilter.cs:282` catch → None → uniform 404 (both record checks); `RulesFieldOutcomesEndpoints.cs:90-97` filter 1 catch → 403 system_failure |
| Refuse contact and external callers | `RulesFieldOutcomesEndpoints.cs:57` (attachment) and `:99-105` (refusal), filter 1 |
| Read on the held-change Task, as the caller | `RulesFieldOutcomesEndpoints.cs:58`, filter 2 |
| One answer for no-such-held-change and another row | `RulesFieldOutcomesEndpoints.cs:138-140`: `HeldChangeAcceptResult` maps NotFound, `not_a_held_change`, `held_change_target_mismatch` to `UniformRecordNotFound`, the same 404 filter 2 gives an unknown id |
| ArchTest pinning `AcceptHeldChangeService`'s callers | `AcceptHeldChangeCallerGuardTests.cs:32` (guard) and `:46` (controls), with must-fire and must-not-fire controls |

## 4. Placement justification (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

The BFF: the route's only work is the caller-identity record checks (OBO, `CallerRecordAccessProbe`) and the engine's field-write path, both already in the BFF. No package, no DI registration (the service was registered by task 404; the filter is a static method), no background work. One new route in an existing Rules area file.

## 5. Component justification (section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| The accept route | none (CAPABILITY-INDEX has no held-change row; `AcceptHeldChangeService` had no caller) | the route is new; the service, the record filter and the writer behind it are reused | a held change can never be accepted; K1 has no home |
| `RequireInternalCallerAsync` | Finance step 0, the document narrowing (D-422-5) | reuses `CallerExternality.ClassifyCallerAsync`, the one definition | a contact or external user with Write on an event could overwrite a docket date |
| `HeldChangeAcceptResponse` | none | the endpoint's answer | the 200 has no typed shape for the client |

## 6. Known limits (K-class)

- K1 Timing: an unknown held change id is answered by filter 2 after the probe's equalised not-found schedule; a held change for another row (which the caller CAN read) after one more Dataverse read. The two can differ in time, but the caller can already read the second one, so the time discloses nothing it cannot see. Not a defect on a real path.
- K2 A licensed core user who signs in through the A9 multitenant SPA client resolves to a systemuser only through the stored home link; if `CallerSystemUserResolver` does not follow that link for them, they are refused (fails closed, never opens).

## 7. Tests (scope)

Unit: filter 1 (6 cases) and the answer mapping (4 cases). Auth: AC1, AC2 (403 and 404), AC3, AC4 (contact, external), AC5 (fault and timeout on each record check, and on the caller check), AC6, AC7. Nothing beyond the POML criteria, except the closed/stale 409 mapping cases (the only non-404 refusals a caller can reach; one line each in the unit file).

## 8. Seeding proof

Each mutation was applied to `RulesFieldOutcomesEndpoints.cs`, the tests rebuilt and run, and the file restored from a copy (restore checked by `git diff --stat`).

| Mutation | Tests that failed (of the 13 auth tests, or the 23 auth + unit tests) |
|---|---|
| Remove filter 3 (Write on the target) | 5 of 13: AC2 Read-without-Write (403), AC2 no rights (404), AC5 target fault, AC5 target timeout, AC1 (probe-call order). Without the target check the write runs. |
| Remove filter 2 (Read on the held change) and filter 1 (internal callers), and give `held_change_target_mismatch` its own answer | 9 of 23: AC3, AC4 contact, AC4 external, AC5 caller-check fault, AC5 held fault, AC5 held timeout, AC6, the unit one-answer test, AC1. |
| ArchTest guard | the controls test asserts it fires on a direct call, a lambda, a method group and a same-named method on another type, and not on `nameof` or a code constant; `OnlyTheAcceptEndpoint_CallsTheAcceptance` also asserts the endpoint's own call is found (the guard is armed). |
| Route ledger pin for filter 1 | `NonDecidingPins_NegativeControl_FailWhenTheFilterDecides`: a fixture of the file whose filter 1 asks a record right fails the pin. |

## 9. Verification

| Gate | Result |
|---|---|
| BFF build | succeeded, 0 warnings |
| New tests (`RulesFieldOutcomesEndpointsTests` + `HeldChangeAcceptAuthTests`) | 23 / 23 pass |
| Rules filter (`FullyQualifiedName~Rules`, Sprk.Bff.Api.Tests) | 2342 pass, 16 fail: all 16 are `tests/integration/auth/Rules/InteractiveAuthTests.cs` (task 408), failing at host start with "Body was inferred … provenance": that host does not register `ProvenanceService`, which the Provenance area's `GetTaskProvenance` binds. Present at base f0ca97708a; this change touches neither file. The fix agent reworking that host owns it. |
| Route and caller ArchTests (`RouteAuthorizationGuardTests` + `AcceptHeldChangeCallerGuardTests`) | 120 / 120 pass |
| Full ArchTests | 3388 / 3388 pass (9 m 41 s) |
| `dotnet format whitespace --verify-no-changes` on the 6 changed files | clean |
| `dotnet list package --vulnerable --include-transitive` (BFF) | no vulnerable packages |
| Publish-size delta | fresh worktrees, `dotnet publish -c Release src/server/api/Sprk.Bff.Api/ -o deploy/api-publish/` (framework-dependent), `Compress-Archive -CompressionLevel Optimal`, PDBs included as published (5 in both). Master 75b7978ab2: zip 43.10 MB, unzipped 142.28 MB, 188 files. Branch 2407229c3a: zip 43.14 MB, unzipped 142.38 MB, 188 files. Delta +0.04 MB zip (it includes the rest of the rules-engine branch not yet on master); no new package. Temp worktrees removed with `Remove-WorktreeSafe.ps1`. |

Route ledger: the internal-caller filter's attachment form `AddEndpointFilter(RequireInternalCallerAsync)` is classified as a `NonDecidingAttachment` (identity precondition, owning task "-"), pinned in `PassThroughStillPresent` (asks `CallerExternality.ClassifyCallerAsync`, passes to `next`, consults no record-level token) with a `WithDecision` negative-control fixture.

## 10. uac-r2 answer

Pending: the main session sends the diff to uac-r2 before merge and records its answer here.

rework: none task 422
