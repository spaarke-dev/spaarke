# Task 502: USPTO Open Data Portal poller (FR-30)

## What was built

A BFF scheduled job (`rules-uspto-odp-poller`, ADR-036) that reads the transaction history of watched US patent and design
applications and hands each new event to `CandidateIntake.SubmitAsync`. Candidates are never green; the gate decides the band.
Owner decision for this task: no Connect contract and no `Sprk.Connect.*` code. This overrides the POML's Connect goal.

| Piece | File (`Services/Rules/Connectors/`) |
|---|---|
| Shared with TSDR (task 503) | `ConnectorContracts.cs`, `ConnectorPoller.cs`, `ConnectorCursor.cs`, `WatchedRightReader.cs`; since task 503 also `ConnectorClient.cs`, `ConnectorOptions.cs`, `ConnectorSignal.cs`, `ConnectorSwitch.cs`, `ConnectorPollService.cs`, `ConnectorPollJob.cs` |
| ODP | `Odp/OdpClient.cs`, `Odp/OdpEventMapper.cs`, `Odp/OdpPollerJob.cs`, `Odp/OdpPollerOptions.cs` |
| Registration | `Infrastructure/DI/RulesModule.Connectors.cs` |

## Switches (all must allow a poll)

1. `Rules:Connectors:Odp:Enabled` (deployment), default `false`.
2. Schedule registered disabled (cron `15 */4 * * *`). The scheduler's admin enable/trigger is per instance and not durable, so
   task 704 either uses it for the first observed cycle or changes the registration.
3. Tenant settings `killSwitches.engine` and `killSwitches.usptoOdpPoller`, fail closed.

## Configuration (`Rules:Connectors:Odp`)

| Setting | Default | Range when `Enabled` |
|---|---|---|
| `Enabled` | `false` | |
| `ApiKeySecretName` | none | required: the Key Vault secret NAME of this environment's key |
| `MaxRequestsPerRun` | 200 | 1 to 5000 |
| `MinRequestIntervalMilliseconds` | 1000 | 200 to 60000 |
| `MinRetryDelaySeconds` | 5 | 5 to 3600 (5 also holds in code) |
| `MaxInlineRetryWaitSeconds` | 60 | 0 to 600 |
| `InitialLookbackDays` | 183 | 1 to 3650 |
| `MaxConsecutiveFailures` | 3 | 1 to 100 |
| `MaxRunMinutes` | 30 | 1 to 60 |

An enabled connector with a setting out of range does not start the host (ADR-018). With `Enabled` false or absent the other settings
are not read. None of these is an office quota.

## How a run behaves

- One right that cannot be read, mapped or stored is counted and the run goes on. `MaxConsecutiveFailures` in a row end it. A right with
  nothing to submit neither adds to nor clears the "not stored" count.
- The resume point (the last right tried) is saved after every right, and again, under its own short token, when a run is cancelled.
- A run starts no further right after `MaxRunMinutes` (code `connector.time_limit`). The scheduler's own limit is two hours
  (`ScheduledJobHostOptions.MaxRunDuration`).
- A response is read only when a bag names the asked number. Five or more requests all answered "no record" end the run as not successful
  (`connector.all_no_record`).
- An answer is written only when the row's Access Permission can be told. The poller asks this after the office answered and before anything of
  the answer is kept or logged. Otherwise the right is counted in `waiting`, its cursor stays, and the next run asks the office again. A question
  that could not be asked (a read that faults, a table without the column) counts as a right that could not be read, so the run does not succeed.
  An empty answer for a right with no cursor is not asked about: only its first window is written.
- An answer the candidate store cannot take leaves nothing of itself either: no unmapped code and no count. The row's owner is decided before the
  candidate's register entry is opened, so a right whose owner cannot be decided leaves no entry, however often it is offered.
- A 429 wait is kept for at most 24 hours; a wait asked for over one hour is logged as a warning.
- Calls to the office's host are left out of HTTP traces, because the request path carries the application number. They therefore do not
  appear as dependencies in Azure Monitor; the job's heartbeat carries the counts.

## Cursor: no schema

Held in `ITenantCache` with no expiry (the existing watermark precedent, `RecordSyncJob`). No Dataverse column or table.

- Per right, kept under its id with the number's hash inside the value: the first window start and the set of events the intake has taken; and the keys of unmapped events already counted.
- Per connector: the resume point, the 429 wait, the unmapped-codes list, and the list of rights whose answer could not be written.

**Answers that could not be written.** The list holds the right's id, the number's hash and the first day, at most 2,000 rights, the oldest kept.
A right that fails after the office answered is on it too. A right leaves it when an answer was written, when it is no longer watched or when its number changed; a new number starts its own day. A right with no
cursor keeps the first window of that day while it waits, and its cursor starts there. When the list is full a run logs it once, and the administrators'
list says that not everything is shown. After more than 7 days the right is a case (`officeAnswerWaiting`) on the docketing
administrators' list, for those who can read it. A flushed cache starts the days again.

**A corrected number** starts its own window, so its events are offered even when the earlier number had one with the same code and date:

- An open candidate from the earlier number stays until a person decides it; a person can dismiss it. A new event with the same code and date
  joins it as a second source. It stays open: nothing is confirmed without a person.
- When a person had already dismissed that candidate, or changed it to another code or date, the new event joins it and nobody is asked again.
  The run then counts it (`decidedForEarlierNumber`), logs the right and candidate ids and is not successful. Once per event.
- A number set back to the earlier one starts a new window. What was already taken is offered again and changes nothing: its candidate cites it.

A flushed cache restarts each window; the intake's candidate key and source reference stop duplicates.

While the candidate store is the fail-closed stand-in, a run stops after `MaxConsecutiveFailures` rights it could not store and fixes no
right's first window.

## Unmapped codes

A candidate needs an Action code, so an event the signal map does not place cannot become one. Each such code is kept per connector
(`ConnectorCursorStore.ReadUnmappedAsync`): the office code, the number of events (each counted once while the right keeps its number), the first and last day a run met it,
and the kinds of right (IP type and filing type code) it was not placed for. No right id and no number. At most 200 codes. A warning is
logged when a code is new to the list; a code leaves the list once it maps for every kind of right it was listed for.

## What leaves the environment

For each watched right (active, not closed, US patent or design, digits-only number): its application number, sent with the
environment's key. Nothing else from the right. The USPTO pollers may ask about every active right.

## Placement Justification

BFF (`.claude/constraints/bff-extensions.md`, `.claude/rules/bff-hygiene.md`; design 16.3; ADR-052): the job needs the candidate intake,
the rules store, the application's Dataverse identity and the scheduler lease, all of which are in the BFF. Scheduled work is an ADR-036
`IScheduledJob`. No endpoint, no NuGet package, no AI dependency.

## Component justification (CLAUDE.md section 11)

Each type carries the three answers in its doc comment or is covered here.

| New surface | Existing | Why not extend | Cost of doing nothing |
|---|---|---|---|
| `OdpPollerJob`, `ConnectorPollJob`, `ConnectorPollService` | Other rules-engine sweeps (ADR-036 jobs) | None polls an outside feed | No automatic US patent docketing (FR-30) |
| `ConnectorPoller`, `ConnectorContracts` | `OfficeNoticeProcessor` handles one email | No cursor or back-off to extend | 503 copies the loop and the rules drift |
| `ConnectorCursorStore` | `RecordSyncJob` watermark, per-instance job cursors | A per-instance cursor is lost on restart | Every poll resubmits whole histories |
| `WatchedRightReader` | `IpRightNumberMatcher` (one printed number), `IpFactSource` (one right) | Neither lists rights | Nothing to ask the office about |
| `OdpClient`, `ConnectorClient` | No patent office client | None | Cannot read the feed |
| `OdpEventMapper`, `ConnectorSignal` | `SignalMapResolver` (used unchanged) | It reads no office response | Events cannot become signals |
| `ConnectorSwitch` | `MissSweepSwitch` | Another area's file and switch | The declared kill switch would do nothing |
| `OdpPollerOptions`, `ConnectorOptions` | No options for a feed | None | No ships-off flag or limits |

## To confirm against the live service (task 704, with the owner's key)

No office host was contacted by this task. Shapes come from a third-party mirror of the specification.

1. Host, path (`GET /api/v1/patent/applications/{n}/transactions`) and the `X-API-KEY` header.
2. Envelope `patentFileWrapperDataBag[].eventDataBag[]` with `eventCode`, `eventDate` (`yyyy-MM-dd`) and `applicationNumberText`.
3. Whether the history is complete in one answer (no paging is implemented).
4. The number form the path takes (the normalised digits of the right's application number are sent).
5. 404 means "no record"; 429 behaviour and whether `Retry-After` is sent.
6. The quota, and whether one key may serve a product (U-12). The key is per environment; the defaults are cautious, not a quota.

## Not covered

- The unmapped codes are not yet shown on a screen. FR-29's "unmapped signals" list still needs one; task 501's signal-resolution
  constraint names that list.
- A right whose application number is not digits only (some international forms) is not watched.
- Events older than `InitialLookbackDays` at a right's first poll are never submitted.

## Verification

- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Services.Rules`: 6492 passed, 0 failed. No test calls an office host.
- Break-and-restore checks: each behaviour was taken out once and turned a test red.
- Publish size (BFF hygiene §10, NFR-01): merge base `9aad3e9ac4` 45.44 MB, branch `07893ec7f7` 45.48 MB, **+0.04 MB** (185 files both). `dotnet publish -c Release`, framework-dependent linux-x64, `Compress-Archive -CompressionLevel Optimal`, PDBs included, each side from a fresh worktree.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.
- Complete unit tests and ArchTests: the pull request's checks.
