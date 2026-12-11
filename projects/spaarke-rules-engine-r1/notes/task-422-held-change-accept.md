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
| Answer mapping | `RulesEndpoints.HeldChangeAcceptResult` | Written: 200 `{heldChangeId, targetId, field}`. NotFound (vanished after the filters): the uniform 404 (`ProblemDetailsHelper.UniformRecordNotFound`, the filters' own 404). `not_a_held_change`, `held_change_target_mismatch`, `held_change_not_intact`: one 409 `held_change_not_acceptable` (D-422-10). `held_change_closed`, `held_change_stale`, Conflict: 409 with `errorCode`. Any other refusal: 422 with its code. An outcome the acceptance never returns (Held): 500. |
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
- **D-422-8 A held change must be intact (uac-r2 first pass, required).** The engine columns are not field-secured, so a person with create access can make a row that looks like a held change, and a person with write access can edit the app's one. `AcceptHeldChangeService.AcceptAsync` now reads `createdby`, `modifiedby`, `createdonbehalfby` and `modifiedonbehalfby` with the held change (as the app, after the route filters) and applies the rules run's rule unchanged, `RunRecorder.IntegrityOf` against `GetCurrentIdentityIdAsync`. Anything but `Intact` (a person's create or edit, on-behalf-of either, no creator, no app identity) is refused with `rules.field.held_change_not_intact` before the key is read (the endpoint's answer: D-422-10). A fault reading the app identity throws (500, nothing written). Consequence: a held change a person last wrote (including closing it through their own identity) is refused as not acceptable, not as `held_change_closed`. It checks the LAST writer only, so it is a filter, not the bound (section 6, K1).
- **D-422-9 No accept route before the handler is registered (uac-r2 first pass, required).** `UpdateFieldHandler` is registered only as a concrete service today; it is not an `IOutcomeHandler` (D-404-1), so the engine raises no held changes. The new `RulesModule.AddUpdateFieldOutcomeHandler` is the ONE registration of it as an `IOutcomeHandler`, and it also adds the marker `RulesModule.UpdateFieldOutcomeHandlerRegistered`; `RegisterFieldOutcomesRoutes` maps the accept route only when the marker resolves. Nothing calls the helper in R1, so the route is not mapped in any environment today. The task that gives the handler a writable target (405 / 413) calls the helper, which turns both on together. Registering the handler any other way leaves the route off (fails safe).
- **D-422-10 Post-filter refusals are one 409 (uac-r2 second pass, decided; supersedes the post-filter half of D-422-4).** After filter 2 the caller can already read the held-change row, so a 404 hides nothing and misleads. A row that is not a held change (`not_a_held_change`), one a person created or last wrote (`held_change_not_intact`) and one whose key names another row (`held_change_target_mismatch`) are all a 409 with errorCode `rules.field.held_change_not_acceptable` and one fixed detail: the same body for all three, so the answer never says which. A closed held change stays 409 `held_change_closed`; a stale one stays 409 `held_change_stale`. The filters' refusals are unchanged: no Read on the held change, an unknown id, a fault or timeout, or no Read on the target is the uniform 404; Read without Write on the target is the 403. A held change that vanishes between filter 2 and the service read (NotFound) is the uniform 404.

## 3. K1 clauses, where each is met

(Line numbers: `RulesFieldOutcomesEndpoints.cs` at the fix-round commit.)

| K1 clause | Met by |
|---|---|
| Write on the TARGET row, as the caller, ADR-008 filter | `RulesFieldOutcomesEndpoints.cs:67`, filter 3 (`.AddRecordRouteAccessAuthorizationFilter(HeldChangeTargetWriteOperation, HeldChangeEventSet, "targetId")`); the probe asks with the request's own bearer token |
| Fail closed on fault or timeout | `RecordRouteAccessAuthorizationFilter.cs:282` catch → None → uniform 404 (both record checks); `RulesFieldOutcomesEndpoints.cs:98-105` filter 1 catch → 403 system_failure |
| Refuse contact and external callers | `RulesFieldOutcomesEndpoints.cs:65` (attachment) and `:107-113` (refusal), filter 1 |
| Read on the held-change Task, as the caller | `RulesFieldOutcomesEndpoints.cs:66`, filter 2 |
| One answer for no-such-held-change and another row | As decided by uac-r2 (D-422-10): before filter 2 passes, an unknown id and an unreadable held change are the same uniform 404 (filter 2); after it, `HeldChangeAcceptResult` maps `not_a_held_change`, `held_change_target_mismatch` and `held_change_not_intact` to one 409 `held_change_not_acceptable` with one body (`RulesFieldOutcomesEndpoints.cs:156-159`) |
| ArchTest pinning `AcceptHeldChangeService`'s callers | `AcceptHeldChangeCallerGuardTests.cs:32` (guard) and `:46` (controls), with must-fire and must-not-fire controls |

## 4. Placement justification (CLAUDE.md section 10, `.claude/constraints/bff-extensions.md`)

The BFF: the route's only work is the caller-identity record checks (OBO, `CallerRecordAccessProbe`) and the engine's field-write path, both already in the BFF. No package, no DI registration (the service was registered by task 404; the filter is a static method), no background work. One new route in an existing Rules area file.

## 5. Component justification (section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| The accept route | none (CAPABILITY-INDEX has no held-change row; `AcceptHeldChangeService` had no caller) | the route is new; the service, the record filter and the writer behind it are reused | a held change can never be accepted; K1 has no home |
| `RequireInternalCallerAsync` | Finance step 0, the document narrowing (D-422-5) | reuses `CallerExternality.ClassifyCallerAsync`, the one definition | a contact or external user with Write on an event could overwrite a docket date |
| `HeldChangeAcceptResponse` | none | the endpoint's answer | the 200 has no typed shape for the client |
| `RulesModule.AddUpdateFieldOutcomeHandler` + `UpdateFieldOutcomeHandlerRegistered` (D-422-9) | the comment in `RulesModule.FieldOutcomes.cs` told the later task to call `TryAddEnumerable` directly | the helper is that same `TryAddEnumerable` plus the marker; no options flag exists to reuse | the route would be served where the engine raises no held changes (uac-r2 first pass) |
| `HeldChangeNotIntactCode` (D-422-8) | `RunRecorder.IntegrityOf` (reused, not copied) | the code only names the refusal in logs; the client sees the 409 not_acceptable | a person-made row passes for a held change |
| `HeldChangeNotAcceptableCode` (D-422-10) | the filters' uniform 404 | a 404 after filter 2 would mislead (uac-r2) | a readable row is reported as absent |

## 6. Known limits (K-class)

- K1 The writer check sees the last writer only (uac-r2 second pass). `RunRecorder.IntegrityOf` compares `createdby` and `modifiedby` (and the on-behalf-of columns) with the app. A person's edit followed by any later app-only write to the held change (a re-file through `CoreAncestorRestamper.TryWriteAsync` / `RefreshInheritedAccessPermissionAsync`, the secure-child or stamp jobs) leaves `modifiedby` = the app, and the row passes again. So it refuses rows a person created or last wrote; it does not prove a row was never edited. The bound is the caller's Write on the target (filter 3), the key's target = the authorized targetId, the stale check (the target still holds the raised-over value) and the field allow-list: an edited key can at worst write an allow-listed date of a row the person may already write, over the value they were shown. Revisit when: (a) the engine columns get Dataverse field security; (b) Q-305-2 stops persons writing `sprk_finalduedate`; (c) 413c's opaque token, or an HMAC over the key, makes the key unforgeable. (c) is the lasting fix and MUST land before the accept route is mapped in any environment (today it is mapped nowhere, D-422-9).
- K3 Timing: an unknown held change id is answered by filter 2 after the probe's equalised not-found schedule. Every slower answer comes after filter 2, about a row the caller can already read (and now says so by status, D-422-10), so the time discloses nothing it cannot see. Not a defect on a real path.
- K2 A9 callers: the `/api/rules` group authenticates with the single-tenant scheme, so a licensed core user who signs in through the A9 multitenant client (Teams, the browser SPA) is refused with a **401 at the group**, before any filter runs (fails closed, never opens). Product note: under A9, licensed users on Teams or the browser SPA cannot accept a held change; only the model-driven app or the Console can.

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
| Second pass: disable the integrity refusal (`AcceptHeldChange.cs`) and the route gate (`RulesFieldOutcomesEndpoints.cs`) together, `&& false` on each condition (the failing sets are disjoint) | 9 of 90 (`HeldChangeAcceptAuthTests` + `RulesFieldOutcomesEndpointsTests` + `UpdateFieldHandlerTests`). Integrity: the 6 unit cases (created by a person, modified by a person, created on a person's behalf, modified on a person's behalf, no creator, no app identity) and the 2 auth cases (created by a person, modified by a person). Gate: the route-absent auth test. Restored from copies; `&& false` count 0 after. |
| Fix round 2 (D-422-10): map the three post-filter codes back to the uniform 404 | 4 of 91: the unit not-acceptable test, the auth AC6 / D-422-10 test and both auth not-intact cases. Restored from a copy. |
| Fix round 2 (K3): give `AddUpdateFieldOutcomeHandler` a caller in `AddFieldOutcomes` (the ADR-032 scan reads source) | `ScanCoversTheCompositionRoot` fails: "UnreachableRegistrars row(s) whose registrar the walk from Program.cs now reaches … RulesModule.FieldOutcomes.cs::AddUpdateFieldOutcomeHandler". Restored from a copy. Controls: `Control_ListedButReachable_FiresWhenTheRegistrarGetsACaller` (must fire with a caller, must not fire without). |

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

Fix round 1 (uac-r2 first pass), at the fix-round commit:

| Gate | Result |
|---|---|
| BFF build | succeeded, 0 warnings |
| 422 tests | `HeldChangeAcceptAuthTests` 16/16, `RulesFieldOutcomesEndpointsTests` 10/10, `UpdateFieldHandlerTests` 64/64 (90 total) |
| Rules filter | 2351 pass, 16 fail: the same 16 `InteractiveAuthTests` (16 of 16 in that class), pre-existing as above |
| Full ArchTests | 3388 / 3388 pass (9 m 35 s; an earlier run had one snapshot-vs-disk failure because files were reformatted while it ran, gone on the clean re-run) |
| `dotnet format whitespace --verify-no-changes` on the 8 changed code files | clean |

Fix round 2 (uac-r2 second pass): 422 tests 91/91 (`HeldChangeAcceptAuthTests` 16, `RulesFieldOutcomesEndpointsTests` 11, `UpdateFieldHandlerTests` 64); full ArchTests 3389 / 3389 (16 m 40 s, the machine loaded; +1 is the new ADR-032 control); `dotnet format whitespace --verify-no-changes` clean on the 5 changed code files.

Two guards fired on the new route gate before it was finished, as designed: ADR-032 F.1 (a registrar the walk from Program.cs never reaches: `AddUpdateFieldOutcomeHandler`, now a reasoned `UnreachableRegistrars` row) and task 167 f2-v2 (the scanner rules on the accept route but the booted app did not map it: `BootedBff` boots with every mapping gate on, so it now calls `AddUpdateFieldOutcomeHandler` too).

Route ledger: the internal-caller filter's attachment form `AddEndpointFilter(RequireInternalCallerAsync)` is classified as a `NonDecidingAttachment` (identity precondition, owning task "-"), pinned in `PassThroughStillPresent` (asks `CallerExternality.ClassifyCallerAsync`, passes to `next`, consults no record-level token) with a `WithDecision` negative-control fixture.

## 10. uac-r2 answer

First pass on 2407229c3a: ACCEPT, no F-class finding, with three changes required before the second pass: (1) the held change must be intact, and no accept route before `UpdateFieldHandler` is registered (D-422-8, D-422-9); (2) limit (b) is a 401 at the group, with the A9 product note (section 6, K2); (3) the stale "no endpoint is added" doc comment in `AcceptHeldChange.cs` now names the endpoint and the caller guard. All three are in the fix-round commit (3ef780f548).

Second pass on f0ca97708a..3ef780f548: FIX, wording only, no access hole. (F4) the INTACT contract was overstated: `IntegrityOf` sees the last writer only, so the comments now say what it does and section 6 records it as K1 with its revisit triggers. (K2, decided) post-filter refusals are one 409 `held_change_not_acceptable` (D-422-10). (K4) "Accepting again writes no new value" (a repeat still bumps the target's version and modifiedby). (K3) the ADR-032 `UnreachableRegistrars` check now fails a row whose registrar the walk reaches, with a must-fire control. All four are in fix round 2. Third pass: pending.

rework: fix-round-2 task 422
