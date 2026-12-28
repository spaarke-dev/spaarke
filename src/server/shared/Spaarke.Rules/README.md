# Spaarke.Rules

The pure core of the rules engine (`projects/spaarke-rules-engine-r1`, spec FR-01..FR-09, NFR-01).

Facts and a `LocalDate` or `Instant` go in; a deterministic plan comes out. The same inputs give byte-identical output.

## Purity rules (enforced)

`tests/Spaarke.ArchTests/RulesPurityTests.cs` fails the build when this project:

- references the Dataverse SDK, `Spaarke.Dataverse`, `Spaarke.Core`, ASP.NET, `System.Net.Http` or `Sprk.Bff.Api`;
- reads the clock (`DateTime.Now`, `UtcNow`, `Today`, `DateTimeOffset.Now`, `UtcNow`, `SystemClock`, `TimeProvider`);
- touches `System.IO.File`, `Directory`, `Environment` or `HttpClient`;
- gets zones from `TimeZoneInfo` or `DateTimeZoneProviders.Bcl` (use `PinnedTimeZoneData.Zones`);
- formats a NodaTime date or time with a culture-sensitive default (`ToString()`, `ToString(string)`, or interpolation). Use `LocalDatePattern.Iso` or another invariant pattern;
- references any package other than `NodaTime`, or any project.

## Layout

| Folder | Holds |
|---|---|
| `Bundles/` | A release bundle read as a whole, and the index a host evaluates it with |
| `Model/` | Rule, trigger, outcome and fact model types |
| `Canonical/` | Canonical JSON and content hashing |
| `Dates/` | Date arithmetic on `LocalDate` |
| `Calendars/` | Office holiday calendars |
| `Validation/` | Rule and bundle validation |
| `Plans/` | The plan a run produces |
| `Evaluation/` | The evaluator |
| `Analysis/` | Static analysis of a rule set |
| `Explanation/` | Why a date was computed |
| `Timeline/` | Timeline construction |
| `SignalMap/` | Engine outcome to Signal mapping |

Folders hold a placeholder `Namespace.cs` until their first real type lands; delete it then.

## Time zones

NodaTime 3.3.7 embeds TZDB 2026f (`PinnedTimeZoneData.PinnedTzdbVersion`). Bump NodaTime, NodaTime.Testing and the constant together, then re-run the golden corpus. See `projects/spaarke-rules-engine-r1/notes/nodatime-net10.md`.

Tests: `tests/unit/Spaarke.Rules.Tests/`.
