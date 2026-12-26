# Task 503: USPTO TSDR trademark poller (FR-30)

## What was built

A BFF scheduled job (`rules-uspto-tsdr-poller`, ADR-036) that reads the prosecution history of watched US trademarks and hands each new
entry to `CandidateIntake.SubmitAsync`. Candidates are never green; the gate decides the band. It is the trademark twin of task 502 and runs
on the same code. No Connect contract and no `Sprk.Connect.*` code (owner decision for 502).

| Piece | File (`Services/Rules/Connectors/`) |
|---|---|
| TSDR | `Tsdr/TsdrClient.cs`, `Tsdr/TsdrStatusMapper.cs`, `Tsdr/TsdrPollerJob.cs`, `Tsdr/TsdrPollerOptions.cs` |
| Moved from `Odp/` to shared code, ODP's behaviour unchanged | `ConnectorClient.cs`, `ConnectorOptions.cs`, `ConnectorSignal.cs`, `ConnectorSwitch.cs`, `ConnectorPollService.cs`, `ConnectorPollJob.cs` |
| Shared before, changed here | `ConnectorContracts.cs` (an event can carry its wording), `ConnectorCursor.cs` and `ConnectorPoller.cs` (cursor keys), `WatchedRightReader.cs` (parent rights, batches) |
| Registration | `Infrastructure/DI/RulesModule.Connectors.cs` |

## Switches (all must allow a poll)

1. `Rules:Connectors:Tsdr:Enabled` (deployment), default `false`.
2. Schedule registered disabled (cron `45 */4 * * *`, half an hour after ODP).
3. Tenant settings `killSwitches.engine` and `killSwitches.usptoTsdrPoller` (already in the settings schema), fail closed.

## Configuration (`Rules:Connectors:Tsdr`)

The settings, defaults and ranges of `Rules:Connectors:Odp` (task 502 note), with one difference: `MinRequestIntervalMilliseconds` is 1500,
so at most 40 requests a minute. `ApiKeySecretName` is the name of the Key Vault secret with this environment's TSDR key, which is not the
ODP key. The settings are checked at startup only when `Enabled`. None of them is an office quota.

## How a run behaves

As ODP's (task 502 note): the same limits, 429 handling, resume point, codes and heartbeat (`[RULES-TSDR]`). What differs:

- **Request.** `GET https://tsdrapi.uspto.gov/ts/cd/casestatus/sn{serial}/info` with `Accept: application/json` and the key in
  `USPTO-API-KEY`. 404 and 204 mean "no record".
- **Entries map by their wording.** The US trademark signal map (`content/docketing/signal-map/US-TM.json`) has title phrases, no entry codes.
- **Same code, same day.** An entry is known by code, date and a hash of its wording, so two entries that differ in wording only are both read.
- **Dates.** An entry's date arrives as an instant; its day is the day of that instant in the office's time zone (America/New_York). A plain
  date is taken as it is.
- An entry with no usable code, date or wording is counted as malformed and offered again by the next run.
- A response is read only when its case names the asked serial number.

## Watched rights (both connectors)

- The poller asks about a right only when its whole chain of parents is ordinary. The chain is the right, every parent right up to the top (at
  most 20) and every family one of them is filed under, by `sprk_familyid` or by `sprk_regardingipfamily`.
- Ordinary means: `sprk_issecure` is "No", the Secure Record owner team is not the owner, and the Access Permission is not Restricted. The flag
  and the permission count in an environment with no Secure Record business unit too.
- What cannot be told leaves the right out: an empty flag, a parent that is not found, a loop, a longer chain, a read that fails.
- An ordinary right and family hold "No": it is the column's default on both tables (`Entity.xml`), and no create path of the BFF writes
  another value there.
- Parents are read in batches of 200 ids for a page of 1000 rights. A page whose 1000 rights each have an own family and an own parent right
  with a family takes 15 reads of parents for this check.

## Cursor (both connectors)

- Kept under the right's id. The number's hash is inside the value, so no cache key holds it. A value kept for another number does not count.
- A right whose number is corrected starts a new window, and so does one whose number is set back. The window begins `InitialLookbackDays`
  before that poll, and only events from then on are offered again. One already taken changes nothing: the candidate cites its source
  reference, which still holds the hash. An event older than the new window is not offered again.

## Unmapped codes

As in task 502. The list holds the office's entry code, never the wording, because a wording can hold a proceeding number. The signal map
places entries by wording, so whoever curates it looks the code up in the office's own list.

What the US trademark map places today: non-final action, final refusal, notice of allowance, abandonment (failure to respond), published for
opposition, registered on the principal register. The map itself names suspension letters, post-registration actions and the notice of
publication as not mapped. No entries were added by this task.

## What leaves the environment

For each watched right (active, not closed, US trademark, digits-only number): its serial number, sent with the environment's key. Nothing
else from the right. The response also names the owner and the correspondent; only the entries and the serial number are read.

## Placement Justification

BFF (`.claude/constraints/bff-extensions.md`, `.claude/rules/bff-hygiene.md`; design 16.3; ADR-052): the job needs the candidate intake,
the rules store, the application's Dataverse identity and the scheduler lease, all of which are in the BFF. Scheduled work is an ADR-036
`IScheduledJob`. No endpoint, no NuGet package, no AI dependency.

## Component justification (CLAUDE.md section 11)

| New surface | Existing | Why not extend | Cost of doing nothing |
|---|---|---|---|
| `TsdrPollerJob` | `OdpPollerJob` | Its own feed, schedule, flag and kill switch | No automatic US trademark docketing (FR-30) |
| `TsdrClient` | `OdpClient` | Another host, path, key header and "no record" statuses; the transport is shared | Cannot read the feed |
| `TsdrStatusMapper` | `OdpEventMapper` | Another response | Entries cannot become signals |
| `TsdrPollerOptions` | `OdpPollerOptions` | An own section and key; the settings are shared | No ships-off flag for TSDR |
| `ConnectorFeed`, `ConnectorRequest` | Constants of the ODP job | They are what the shared run is told apart by | The run is written twice |

## To confirm against the live service (with the owner's key)

No office host was contacted by this task. Shapes come from a third-party mirror of the specification and its sample response.

1. Host, path, the `sn` prefix, the `USPTO-API-KEY` header, and that `Accept: application/json` gives JSON (the specification's default is XML).
2. Envelope `trademarks[]` with `status.serialNumber` (a JSON number in the sample) and `prosecutionHistory[]` with `entryCode`, `entryDate`
   and `entryDesc`.
3. The date form: the sample has midnight in US Eastern time written in UTC. Other forms count as malformed.
4. Whether the history is complete in one answer (no paging is implemented).
5. The meaning of 204, and of 400 for a serial number that is not eight digits.
6. The wording of the entries against the signal map's phrases (G209-05).
7. 429 behaviour and whether `Retry-After` is sent.
8. The terms and the rate for a product (U-12). No term that forbids commercial polling was found; none was found that allows it in so many words.

## Not covered

- A trademark whose number is not digits only (an international registration, for example) is not watched.
- Entries older than `InitialLookbackDays` at a right's first poll are never submitted.
- The unmapped codes are not yet shown on a screen (task 502 note).

## Verification

- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules`: 10436 passed, 0 failed, 0 skipped. No test calls an office host.
- Break-and-restore checks: 37 rules were taken out once, in four rounds, and each turned a test of its own red.
- ArchTests `IOptionsDriftTests` and `MigrationGuardConsumerGuardTests`: 22 passed, 0 failed. The complete ArchTests: the pull request's checks.
- Publish size (BFF hygiene §10, NFR-01): master `f2af4b17e0` 44.452 MB, branch `1e1e644d93` 44.458 MB, **+0.006 MB** (185 files both).
  `dotnet publish -c Release`, `Compress-Archive -CompressionLevel Optimal`, each side from a fresh copy.
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages.
