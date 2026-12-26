# Task 502: USPTO Open Data Portal poller (FR-30)

## What was built

A BFF scheduled job (`rules-uspto-odp-poller`, ADR-036) that reads the transaction history of watched US patent and design
applications and hands each new event to `CandidateIntake.SubmitAsync`. Candidates are never green; the gate decides the band.
Owner decision for this task: no Connect contract and no `Sprk.Connect.*` code. This overrides the POML's Connect goal.

| Piece | File (`Services/Rules/Connectors/`) |
|---|---|
| Shared shape task 503 (TSDR) reuses | `ConnectorContracts.cs`, `ConnectorPoller.cs`, `ConnectorCursor.cs`, `WatchedRightReader.cs` |
| ODP | `Odp/OdpClient.cs`, `Odp/OdpEventMapper.cs`, `Odp/OdpPollerService.cs`, `Odp/OdpPollerJob.cs`, `Odp/OdpPollerOptions.cs`, `Odp/OdpPollerSwitch.cs` |
| Registration | `Infrastructure/DI/RulesModule.Connectors.cs` |

## Switches (all must allow a poll)

1. `Rules:Connectors:Odp:Enabled` (deployment), default `false`.
2. Schedule registered disabled (cron `15 */4 * * *`). The scheduler's admin enable/trigger is per instance and not durable, so
   task 704 either uses it for the first observed cycle or changes the registration.
3. Tenant settings `killSwitches.engine` and `killSwitches.usptoOdpPoller`, fail closed.

## Configuration (`Rules:Connectors:Odp`)

`Enabled` (false), `ApiKeySecretName` (none: the Key Vault secret NAME of this environment's key), `MaxRequestsPerRun` (200),
`MinRequestIntervalMilliseconds` (1000), `MinRetryDelaySeconds` (5, floor 5), `MaxInlineRetryWaitSeconds` (60),
`InitialLookbackDays` (183), `MaxConsecutiveFailures` (3). None of these is an office quota.

## Cursor: no schema

Per right: the first window start and the set of events the intake has taken; per connector: where an early-stopped run resumes and
the 429 wait. Held in `ITenantCache` with no expiry (the existing watermark precedent, `RecordSyncJob`). No Dataverse column or table.
A flushed cache restarts each window; the intake's candidate key and source reference stop duplicates.

While the candidate store is the fail-closed stand-in, a run stops at the first event it would submit and records nothing for that
right, so its window is fixed only once the store accepts an event.

## Placement Justification

BFF (`.claude/constraints/bff-extensions.md`, `.claude/rules/bff-hygiene.md`; design 16.3; ADR-052): the job needs the candidate intake,
the rules store, the application's Dataverse identity and the scheduler lease, all of which are in the BFF. Scheduled work is an ADR-036
`IScheduledJob`. No endpoint, no NuGet package, no AI dependency.

## Component justification (CLAUDE.md section 11)

Each type carries the three answers in its doc comment or is covered here.

| New surface | Existing | Why not extend | Cost of doing nothing |
|---|---|---|---|
| `OdpPollerJob`, `OdpPollerService` | Other rules-engine sweeps (ADR-036 jobs) | None polls an outside feed | No automatic US patent docketing (FR-30) |
| `ConnectorPoller`, `ConnectorContracts` | `OfficeNoticeProcessor` handles one email | No cursor or back-off to extend | 503 copies the loop and the rules drift |
| `ConnectorCursorStore` | `RecordSyncJob` watermark, per-instance job cursors | A per-instance cursor is lost on restart | Every poll resubmits whole histories |
| `WatchedRightReader` | `IpRightNumberMatcher` (one printed number), `IpFactSource` (one right) | Neither lists rights | Nothing to ask the office about |
| `OdpClient` | No patent office client | None | Cannot read the feed |
| `OdpEventMapper` | `SignalMapResolver` (used unchanged) | It reads no office response | Events cannot become signals |
| `OdpPollerSwitch` | `MissSweepSwitch` | Another area's file and switch | The declared kill switch would do nothing |
| `OdpPollerOptions` | No options for a feed | None | No ships-off flag or limits |

## To confirm against the live service (task 704, with the owner's key)

No office host was contacted by this task. Shapes come from a third-party mirror of the specification.

1. Host, path (`GET /api/v1/patent/applications/{n}/transactions`) and the `X-API-KEY` header.
2. Envelope `patentFileWrapperDataBag[].eventDataBag[]` with `eventCode`, `eventDate` (`yyyy-MM-dd`) and `applicationNumberText`.
3. Whether the history is complete in one answer (no paging is implemented).
4. The number form the path takes (the normalised digits of the right's application number are sent).
5. 404 means "no record"; 429 behaviour and whether `Retry-After` is sent.
6. The quota, and whether one key may serve a product (U-12). The key is per environment; the defaults are cautious, not a quota.

## Not covered

- A right whose application number is not digits only (some international forms) is not watched.
- Events older than `InitialLookbackDays` at a right's first poll are never submitted.

## Verification

- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Services.Rules`: 6394 passed, 0 failed. No test calls an office host.
- Break-and-restore checks (each turned a test red): flag ignored; secret-read fault logged with its exception; HTTP client request
  logging left on; request queue allowing parallel sends; five-second wait floor removed; unavailable store recording the event as taken.
- Publish size (framework-dependent Release, `Compress-Archive` Optimal, PDBs included, fresh worktrees at short paths):
  merge-base `85c236d745` 45.181 MB, this change 45.201 MB, delta +0.020 MB; 185 files on both sides.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.
- ArchTests and the full suite: not run by this task (run by the coordinating session).
- No ArchTest baseline or job census row was needed by any edit here; if the guards say otherwise, that is still open.
