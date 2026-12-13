# Task 420 - Timeline endpoint (projected on read)

Branch `work/spaarke-rules-engine-r1-t420` (from the rules branch at 97de940450). FULL rigor, Sonnet 5.5 @ high, directional steps. Reads only: nothing is written, no run is recorded, no job is queued.

## What shipped

| Piece | Where |
|---|---|
| `GET /api/rules/rights/{id}/timeline?includeProjected=` and `GET /api/rules/families/{id}/timeline?includeProjected=` | `Api/Rules/RulesTimelineEndpoints.cs` (the task 210 `RegisterTimelineRoutes` slot) |
| DI | `Infrastructure/DI/RulesModule.Timeline.cs` (`AddTimeline` slot): `ActualEventReader`, `TimelineService` scoped, concrete (ADR-010); `IFamilyMemberSource` `TryAddSingleton` of the unavailable source |
| Service, reader, merger, settings reader, models, family port | `Services/Rules/Timeline/` |
| Tests | `tests/unit/Sprk.Bff.Api.Tests/Services/Rules/Timeline/` (33), `tests/integration/auth/Rules/TimelineAuthTests.cs` (25), route-authorization ledger entries in `tests/Spaarke.ArchTests/RouteAuthorizationGuardTests.Ledger.cs` (file count 167 -> 168 on the merged rules branch, one GovernedFile, two HandlerDecisions) |

Response: `entries` (actual Actions/Tasks and projected items in one date-ordered list; each entry has `source` Actual/Projected, `kind`, `status` (`Projected` for a projected item), `date`, `rightId`, rule/member for engine rows and projected items, the item's canonical `projected` JSON, `dateBasis`), `suppressedProjected`, and `projection` (horizon end, steps, release, engine version, calendar versions, `nextSteps`, `diagnostics`, all as `TimelineJson` wrote them). A projected entry has no event id and no intent field.

## Design decisions

1. **Authorization: the internal-caller filter, then the caller-scoped reads (no record-route filter).** Both routes carry `.AddEndpointFilter(RequireInternalCallerAsync)` exactly as the closure routes do (coordinator follow-up, uac-r2: the rules engine is an internal docketing feature and these routes return rule outcomes and projections): a contact, a flagged external or an unresolvable caller, and a lookup fault, is a 403 before any fact, event or family member is read. There is no entity set for an IP right on this branch (the IP module is not merged) and no Action id, so no `RecordRouteAccessAuthorizationFilter` fits. The right's facts are read `FactCaller.ForUser` (task 400/408 seam: unreadable == absent == uniform 404 via `ProblemDetailsHelper.UniformRecordNotFound`, before any event is read, even with `includeProjected=false`), then its Actions and Tasks through `IDataverseUserClient` (caller's own Dataverse security: unreadable events are in no entry or count; refusals are 403 `rules.timeline.user_context_required` / `events_forbidden`). Declared in the guard ledger as two `HandlerDecision`s (seam `IDataverseUserClient`, hops `TimelineService.Get*Async` then `ActualEventReader.ReadAsync`).
2. **Family source is a port.** No IP family-member listing exists here. `IFamilyMemberSource` (answers Found/NotFound/Unavailable, as the caller) is `TryAdd`ed with an unavailable implementation: the family route is a stable 503 `rules.timeline.family_unavailable` until the IP module registers its own. A family with no member the caller can read is the uniform 404; unreadable members are silently omitted with no count (task 400 hand-off).
3. **One events query for a family** (`or` over `_sprk_regardingipright_value`, paged by `@odata.nextLink`, `$expand` of the event type's catalog kind); whole-or-nothing: a fault, throttle, bad shape, unaddressable next page or more than 5,000 rows is a refusal (503 / 422 `actual_too_large`), never a partial timeline.
4. **Settings** come from the `projection` section of the settings in force (task 418; embedded defaults before the first change). Unusable settings (unparsable, no projection section, a limit the projector refuses) are 503 `settings_unavailable`, never a silent default.
5. **Open blocks and recorded Actions** for the projection are built from the caller's recorded events (engine-stamped Tasks grouped by block; an open block has a Task that is not Completed/Closed/Cancelled/Transferred/NoFurtherAction; Action rows with a type code and base date). The window opening comes from the projection's trace, never recomputed here.
6. **A real Task wins** (task 114 hand-off): a projected item is dropped when a recorded engine-stamped Task has the same rule key and member key; the count is returned as `suppressedProjected`.
7. `includeProjected` defaults to **false** (opt-in; the actual-only call is cheaper and needs no release or settings).
8. `ExpectedMilestoneRecorded` (and every other diagnostic kind) is carried by passing the canonical `TimelineJson` through unchanged; a test pins it.

## §11 component justification

- `ActualEventReader`: Existing: `ReportByVersionService` (caller-scoped read of engine Tasks, returns counts only) and the events list route (no engine columns). Extension: widening either would put engine columns on a person's list or turn an aggregate into a row read. Cost of nothing: no actual Tasks beside the projection (FR-20).
- `IFamilyMemberSource`: Existing: `RecordFamilyReader` (generic record walk over registry edges, no IP tables) and `IIpFactSource` (one right by id). Extension: neither lists an IP family. Cost of nothing: no family timeline (FR-37).
- `TimelineService`: Existing: `InteractiveRulesService` (one Action's plan) and `TimelineProjector` (pure). Extension: neither assembles a right's recorded and projected rows; this is the host side the 114 hand-off names.

## Placement Justification (CLAUDE.md §10, `.claude/constraints/bff-extensions.md`)

BFF (`Sprk.Bff.Api`) is the placement: it is a request-path read for a user, in the rules area the design puts in the BFF (design 16.3), over the already-registered `RuleStore`, `IFactResolver`, `DocketingSettingsStore` and `IDataverseUserClient`. No new package, no background work, no new Dataverse column, no new DI beyond three registrations in the existing Timeline slot. Not an AI path (no `PublicContracts` facade needed).

## Budget (NFR-02 / M9)

Dataverse latency cannot be measured here (the caller's Dataverse client is a fake). The compute side, measured by `Family_Of30_IsWithinTheBudget` (real release, real projector, real default settings, 30 members, one fake events page): **38 ms warm** for the whole family call, against the 5 s budget. The real cost is 30 sequential fact reads (the IP source) plus one events query; the member cap (30) refuses anything larger with 422. No cache was added (not needed by M9). The escalation trigger ("family timelines exceed the budget") did not fire on what can be measured; the fact-read latency of the future IP source is the open item.

## Seeding proofs (mutation -> failing tests -> restored)

| # | Mutation | Failing tests |
|---|---|---|
| S1 | `ResolveAsync` keeps an unreadable right (empty facts) instead of leaving it out | 5 (the uniform-404 service and auth tests for the right and the family, family omission) |
| S2 | the real-Task suppression disabled | 1 (`Right_RecordedEngineTask_SuppressesTheProjectedOne`) |
| S3 | a failed events read ignored | 4 (the 403/503 refusal tests, service and auth) |
| S4 | the 5,000-row cap disabled | 1 (`Events_OverTheCap_Is422`) |
| S5 | date order reversed | 3 (date order, paging, family merge) |

## Gates

See the report (format, build 0 warnings, Rules unit 3669 passed, ArchTests, publish-size).

## Publish size and CVEs

Measured with `dotnet publish -c Release` (framework-dependent, default RID), `Compress-Archive -CompressionLevel Optimal` over the publish folder (PDBs included). Fresh master worktree (`C:\wt420m` at bb431b5ed6): **44,966,368 B = 42.88 MB**, 185 files, 5 pdb. This branch (rules branch + task 420): **45,559,788 B = 43.45 MB**, 188 files, 5 pdb. **Delta +0.57 MB** (under +5 MB; total under 55 MB). The three extra files are `NodaTime.dll`, `Spaarke.Rules.dll` and `Spaarke.Rules.pdb`, which the rules branch already brought in (task 400 notes); task 420 itself adds a few KB of managed code. The delta is the whole rules branch against master, not 420 alone. Worktree removed with `Remove-WorktreeSafe.ps1`. `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.

## Known limits (K) and open questions

- K: the suppression key is (rule, member), not the occurrence: a recorded Task of an earlier occurrence of a repeated non-cycle member hides a projected later one. Cycle members carry the period in the key, so they are not affected.
- Resolved (was open question 4): external callers. Both routes now carry the shared internal-caller filter (403 `InternalCallersOnlyReasonCode`, nothing read). Pinned by `TimelineAuthTests` must-fire (contact / external / lookup fault x both routes: 403, no fact request, no events GET, no family source call) and must-not-fire (internal caller reaches 200 on both); removing the filter fails 6 of the 23 auth tests.
- Open: the IP module must register an `IFamilyMemberSource` (and make the family read as the caller); until then the family route is 503. Hand-off to IP 061.
- Open: `sprk_regardingipright` is live on DEV but not in SpaarkeMaster on this branch; a Dataverse 400 on that column surfaces as 503 `actual_unavailable`.
- Open: `includeProjected` default (false) and the 5,000-event / 30-member caps are choices the owner may want to change.
- Open: O-114-1 / O-114-3 (expectation table owner questions) stay with 114; the table is read from settings.
- Guard ledger reasons cite `TimelineService.cs:179` and `ActualEventReader.cs:140`; keep those lines in step if the files move.

## uac-r2 pass 1 (FIX, small)

Fixed in one commit:

- **F3a**: `Family_MergesMembersInDateOrder_AndOmitsUnreadableMembers` now asserts the single events query names rights A, B and C and NOT the hidden member: events are read only for fact-resolved rights, never for everything `IFamilyMemberSource` listed. Seeded: reading events for the listed ids fails it.
- **F3b**: `Right_TaskTheCallerCannotRead_SuppressesNothing`: the OBO read returns no Task row, so `suppressedProjected` is 0, the projected entry stays, and the only read is the one caller-scoped events GET.
- **F1**: the shared internal-caller filter's 403 detail (`RulesFieldOutcomesEndpoints.cs`) now reads "Only internal users can use this feature." / "Whether you may use this feature could not be verified, so this operation is refused." (neutral for read and write routes); pinned for the timeline route by `InternalCallerRefusal_UsesFeatureWording`. No existing test asserted the old text.
- **Constant caveat**: whenever `includeProjected=true` every response (right and family) carries exactly one diagnostic, code `rules.timeline.caller_scoped_facts`, message "Computed from the rights you can see; the docket is set by the background run.", identical for every caller and never conditional on what is hidden; absent (empty list) when `includeProjected=false`. Tests: identical with all members visible, with a hidden member and with a hidden link; empty without projection; present in the HTTP body. Seeded: returning no diagnostic fails them.
- **K**: the family route description says "more than 30 members the caller may read"; `IFamilyMemberSource` documents that `RightIds` holds caller-readable rights only and the 30-member 422 counts over it.

Hand-off for IP 061:

1. `IFamilyMemberSource.ListMembersAsync` must return caller-readable rights only (the 30-member 422 counts over the list, and the timeline never asks about a member the source did not return).
2. The timeline is a consumer of `FactCaller.ForUser`'s caller check: the fact source's access decision is what makes an unreadable right the uniform 404 and omits an unreadable family member; the timeline adds no access check of its own on the facts.

rework: fix-round-1 task 420
