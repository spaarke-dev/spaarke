# Task 036 notes: family wizard preview endpoint (FR-19, NFR-02)

Branch `ip-r1/task-036` (cut from 0d8949a4a0). Rigor FULL, opus at high. Nothing was pushed, deployed or written to Dataverse. No live step.

## What was built

| Part | Where | What |
|---|---|---|
| Routes | `Api/Ip/IpFamilyWizardEndpoints.cs` (mapped from `IpEndpoints.MapIpEndpoints`) | `POST /api/ip/family-wizard/preview` and `POST /api/ip/family-wizard/commit`, own group, `RequireAuthorization` + `dataverse-query` rate limit. Filters in order: shape (400, no I/O) then `AddRecordRouteAccessAuthorizationFilter("read")` on the basis right's FAMILY, read off the right as the caller (a right the caller cannot read, an unknown right and a denied family are one 403). Commit is 501 `ip_wizard_commit_not_available` until task 037. |
| Service | `Services/Ip/IpFamilyWizardService.cs` | `PreviewAsync` reads as the caller: the basis right, then in parallel the IP type's filing types, the offices, the family's rights, the basis's links, the link types and the family's own inventor and ownership rows. A carried claim to a right outside the family is kept only when the caller can read that right. `Compose` (pure) decides each member; copied fields (app-only profile read, as the create pipeline does) and the engine's tasks are read in parallel and are advisory (a failure is a warning, not an error). Writes nothing. Logs ids, counts and elapsed ms only. |
| Action map | `Services/Ip/IpWizardActionMap.cs` | Six actions (paris-filing, pct-national-phase, ep-validation, unitary-effect, divisional, continuation) as filing route + filing kind sets; purpose key per action (pct-national-phase splits national/regional entry by route); `DuplicateRefused` for routes 02/04/05/06; `Choose` runs the shared `IpClassification.Evaluate` per candidate, prefers office-specific over generic (R4c-1), and never proposes a generic type the shadow rule refuses. |
| Engine seam | `Services/Ip/IpEngineTasksPreview.cs` | `IIpEngineTasksPreview` (a real seam, ADR-010) + `NoEngineTasksPreview` (TryAdd default, no tasks). Task 062's `IIpRulesEngineGateway` may absorb it. |
| Contracts | `Services/Ip/IpFamilyWizardContracts.cs` | Request, member request, preview, member preview (status, run key, member key, ordinal, duplicate, links, inventors, owners, copied fields, facts, approval facts, target filing date, tasks), notices. Shaped so task 037 commits exactly what was previewed. |
| Codes | `IpRefusalCodes` + `IpErrorCodes` | Added (additive): `ip_member_filingtype_ambiguous`, `ip_wizard_request_invalid`, `ip_wizard_commit_not_available`. |
| Reuse | `IpLookupEndpoints` | `ListRead`, `ReadAsync`, `Unreadable`, `Problem` made `internal` (were private) so the service reuses the caller-read helpers instead of copying them. |
| DI | `IpModule.AddIpModule` | `AddScoped<IpFamilyWizardService>()`, `TryAddSingleton<IIpEngineTasksPreview, NoEngineTasksPreview>()`. |

## Member statuses

`ready`, `needs-confirmation` (possible duplicate, not yet confirmed), `cannot-evaluate-yet` (a required fact or link missing: `canCreatePlanned` true), `cannot-create` (filing type invalid at the office, unknown office, ambiguous filing type, parent rule refused, or a refused duplicate), `already-created` (a right of the family carries this run id and member key: FR-19's retry creates only the missing members).

## Decisions (owner may want to look at the flagged ones)

1. **Run key** = `{runId}|{memberKey}`, member key = `{parent:N or -}|{purpose}|{OFFICE}[|n]`. The ordinal is given only to the second and later members at the same office and filing type, so the first member's key is stable across retries. Class/design parts come with task 053.
2. **Duplicate check**: same parent, office and filing type, against earlier creatable members of the run and the family's open (not Closed) rights the caller can read. Refused (`ip_member_duplicate_open`) on routes PCT national phase, PCT regional phase, validation and unitary; warned (`ip_member_possible_duplicate`, confirm per member) otherwise.
3. **Links carried (FLAG)**: a Paris member claims PRIORITY on the basis; every other action carries the basis's CLAIMED PRIORITY links (not the unclaimed ones, not other link types). The procedural parent is the parent column (design §6.1), not a link.
4. **Party rows**: `IpFieldOwnership.PlanParties(familyRows, [], ...)` - every family inventor link and ownership row is copied, marked inherited (task 035's flag). A divisional with fewer inventors is an edit after create (task 035).
5. **Copied fields**: the right-to-right profile for the member's purpose key, column pairs only (no values: the values are the basis's own, which the caller already reads).
6. **Matter** (FR-28): echoed, not read. Task 037 must check AppendTo on it.
7. **Number preview** (task 024): not included; not in the criteria. Task 037/046 can add it.
8. **No continuation-in-part action**: FR-19 does not name one; the map takes one line to add.
9. **Ambiguity**: if more than one office-specific filing type is valid, the member is `cannot-create` `ip_member_filingtype_ambiguous` rather than a guess. None in the seed today.

## Placement Justification (bff-extensions.md)

The preview is a read-as-caller composition over Dataverse rows the BFF already reads and the IP rules the BFF already runs (shared `Spaarke.Dataverse/Ip` cores): it belongs in the BFF beside the IP write path (ADR-052: request-scoped, no background work). No new package, no new background work.

Publish size (zip of `dotnet publish -c Release`, Optimal): fresh master `604e525e59` 45,174,948 B; this branch 44,689,298 B; delta -485,650 B (-0.46 MB). The branch is cut from the work branch, which trails master, so the delta is mostly master drift; this task adds five source files and no package. `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.

## Component justification (CLAUDE.md §11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IpFamilyWizardEndpoints` (2 routes) | `IpEndpoints` (typed change of one record), `IpLookupEndpoints` (pickers) | Neither previews or commits N new rights; own group keeps one authorization shape per file for the route guard | No route previews a wizard run (FR-19) |
| `IpFamilyWizardService` | `RecordCreationService` (one record's create), `IpLookupEndpoints` read helpers (reused) | The create pipeline creates one record and has no preview of N members with a duplicate check | FR-19 preview and NFR-02 cannot be met |
| `IpWizardActionMap` | `IpClassification` (validity of ONE given filing type) | Classification decides validity, not which filing type an action implies; the map feeds it | Members could not get a filing type automatically |
| `IIpEngineTasksPreview` + `NoEngineTasksPreview` | none in the BFF (task 062's gateway not built) | Task 062 may absorb it | Ownership split's "preview shows the engine's tasks" has no seam |
| 3 refusal/error codes | `IpRefusalCodes` | Additive constants | The code-literal guard refuses inline codes |

## Guard, ledger and access changes (for uac-r2)

- `RouteAuthorizationGuardTests.Ledger.cs`: `GovernedFile("Api/Ip/IpFamilyWizardEndpoints.cs", RouteLevelGate)`; `ExpectedEndpointFileCount` 165 -> 166 (recount at merge); `NotAuthorizationForm("AddEndpointFilter(ValidateWizardRequestAsync)")` (shape only, before the record filter). Both routes are credited by `AddRecordRouteAccessAuthorizationFilter`, so no `HandlerDecision`.
- No secure-list, `RecordTableRules`, census or access-probe change.

## Review results

- **Adversarial reviewer (opus, one pass)**: three fix-now findings, all fixed with fail-before tests:
  - F1: fact names equal ignoring case passed the shape check and threw in `Compose` (500): now a 400 (`ShapeProblem`).
  - F1: the 501 commit and the wizard's 500s were titled "Lookup failed": `IpLookupEndpoints.Problem` now titles 501 "Not implemented" and takes an optional 500 title; the wizard passes "Preview failed".
  - F3: every outside link target was read for access, though only claimed PRIORITY claims are carried; one 429 on an unused link failed the whole preview. Now only claimed PRIORITY targets are read.
- **code-review**: one further fix: `Confirmed` was echoed true on a member with nothing to confirm; now only when confirmation is required. Other findings are known limits (below).
- **adr-check**: compliant on ADR-001, 002 (preview only, no write), 007 (no Graph), 008 (endpoint filters), 009 (no cross-request cache; the 3 s target is met without one, so the escalation trigger did not fire), 013 (no AI dependency), 015 (logs), 019 (ProblemDetails with errorCode/reasonCode/correlationId), 032 (null-object engine default), 038 (test paths), 044 (ids parsed and written as `D`), 052 (request-scoped, no background work). Warning ADR-010: `IIpEngineTasksPreview` has one implementation; kept as the engine seam the owner directed ("build the seam against a stub engine", 2026-12-07) and that task 062 implements; recorded here rather than as an exception.

## Known limits

- **K1 walled duplicate**: an open duplicate the caller cannot read is absent from the preview (uac-r2 §3c), so the member shows `ready`; task 037's commit, which checks the alternate key and wizard key, refuses it then. Deliberate: telling the caller would reveal the walled right.
- **K2 checks are a snapshot**: rights read for the preview can change before the commit; task 037 re-runs every check in the write.
- **K3 commit filter**: the 501 commit route carries only the family READ filter; task 037 must raise it to write/create and check the matter's AppendTo and the approver ids, which the preview echoes unchecked.
- **K4 member-key order**: the ordinal follows request order. A retry that drops or reorders same-office members can match the wrong member as already created; task 037 and the wizard UI must resend the member list unchanged (or give members an order-free identity).
- **K4 carried outside-filing claims** are not checked against `IpLinks` shape rules in the preview; an incomplete legacy outside claim previews ready and the commit refuses it.
- **K4 duplicate check requires the same parent** (spec wording): imported national stages with no parent are not caught.
- **K4 timing test** calls the service directly; the hosted filter adds two round trips (basis read, access probe), well inside 3 s.
- **K4 commit stub** sits in the endpoint, not in `IpFamilyWizardService.CommitAsync` (task 037 adds that method).
- **K4 a Dataverse 400 on a list read** (a query bug) still gets the shared reader's "Lookup failed" title.

## Deferred items (main session files them)

- D1: number preview per member (task 024 allocator preview) is not in the wizard preview; decide whether task 037 or 046 shows it.
- D2: a continuation-in-part action is not offered (FR-19 silent); owner decision.
- D3 (low): Services -> Api dependency: the service calls `Api/Ip/IpLookupEndpoints` read helpers; moving `ReadAsync`/`ListRead`/`Problem`/`Unreadable` to a `Services/Ip` reader is a small follow-up refactor (out of scope here).

## Tests

| Suite | File | Tests |
|---|---|---|
| Domain (pure, seed data) | `tests/unit/domain/Ip/IpFamilyWizardPreviewTests.cs` | 15 |
| Contract (hosted routes + service) | `tests/integration/contract/Api/Ip/IpFamilyWizardEndpointsContractTests.cs` | 14 |
| Auth (walled items) | `tests/integration/auth/Ip/IpFamilyWizardWalledItemsTests.cs` | 2 |

Fail-before (mutation, then restored): dropping the office-specific preference, the in-run duplicate check, the outside-target access filter or the preview's record filter fails 6 tests (one or more per mutation); the review fixes fail 3 tests before and the Confirmed fix 1. All 31 pass after; all 823 IP-filtered BFF tests pass; full ArchTests: 3 known failures only (ISS-039, Core User linking ratchet, 022b), 3419 pass.

## Deviations from the POML

1. Extra new files beyond the POML list: `IpFamilyWizardContracts.cs`, `IpEngineTasksPreview.cs` (the engine seam the criteria require), the contract test, the auth test, and the shared fake `tests/integration/contract/Api/Ip/Support/IpWizardDataverse.cs`.
2. `IpLookupEndpoints` helpers made internal (reuse instead of copy).
3. TASK-INDEX.md and current-task.md were not edited (wave rule); the POML status is set.
