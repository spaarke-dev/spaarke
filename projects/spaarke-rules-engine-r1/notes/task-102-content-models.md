# Task 102: catalog, signal-map and parameter models

> Written by the main session from the task 102 agent's report (2026-12-08). Code: `src/server/shared/Spaarke.Rules/Model/{Catalog*,SignalMap*,Parameters*}.cs`; tests: `tests/unit/Spaarke.Rules.Tests/Model/{Catalog*,SignalMap*,Parameters*}.cs` (51 tests).

## What was built

| Type | Role |
|---|---|
| `CatalogLoader`, `CatalogDocument`, `CatalogSet` | Load one catalog file; `CatalogSet` is the release-wide lookup (`FindActionType`, `FindTaskType`, ordinal and case-sensitive) and checks codes are unique across files and every completion Action exists |
| `CatalogTriggerKind` | Open value, not an enum. Only `actionTypeCode` is accepted; `schedule` and `recordEvent` give `TRIGGER-KIND-RESERVED` |
| `SignalMapLoader`, `SignalMapDocument`, `SignalMapCatalogCheck` | Load a signal map; the check reports unknown target Action types and undeclared facts (SV-24) |
| `ParametersLoader`, `ParametersDocument`, `ParametersPeriod` | Load parameters; `ParametersDefinition.Resolve(office, date)` returns the office value in force on the date, else the `ANY` value, else null |
| `ParametersCycleSchedule`, `ParametersCycleScheduleLoader` | All 14 Helios CycleSchedule parameters as typed members; `Load(JsonElement cycle, source, pointer)` reads a rule's `cycle` element |
| `ContentReader`, `ContentDiagnostic`, `Content*` enums | Shared JSON-to-diagnostics reader; stable diagnostic ids (`CATALOG-*`, `SIGNALMAP-*`, `PARAMS-*`, `CYCLE-*`, `UNKNOWN-VALUE`, `PATTERN`, `REQUIRED-PROPERTY`). Match on `Id`, never on the message |

Records holding a `LocalDate` override `PrintMembers` to print ISO text (the synthesized one calls culture-sensitive `LocalDate.ToString()`, which the purity guard bans).

## Checks beyond the schema

The loaders add three checks the schema does not state: an inverted effective window, a repeated fact name on one Action type, and a repeated fact name on one signal entry. Regex patterns use `\z`, not `$` (.NET `$` accepts a trailing newline; JSON Schema does not).

## Seams with task 101 (to reconcile when 101 lands)

- **Cycle:** 101 has its own `RuleCycle`. Either `RuleDocument.Cycle` holds `ParametersCycleSchedule`, or 101 maps to it. One cycle type only.
- **Shared names:** `Content*` types (diagnostic, result, gate / task class / close mode / assurance / IP type enums, `ContentSourceCitation`, `ContentEffective`, `ContentScope`) are prefixed to avoid collisions with 101's `Rule*` types. If one shared set is wanted, adopt these.
- **Period:** `ParametersPeriod` accepts only the canonical schema spelling; task 103's `DatePeriod` also accepts weeks. Convert with `DatePeriod.Parse(period.Text)`.

## Schema gaps (owner / schema v1.x decisions)

| Id | Gap |
|---|---|
| CM-1 | `baseDate` enum has no registration-date or filing-receipt value (task 012 gap; noted on `SignalMapBaseDate`). Additive |
| CM-2 | The signal-map schema allows two entries for the same signal with overlapping scope and dates; nothing detects the conflict. Task 115 must choose a rule (or 105 must flag it) |
| CM-3 | No fee type in the parameters schema: fees are plain `integer`; `feeDependsOn` is only a label |
| CM-4 | Schema length limits count code points; the loader counts UTF-16 units (content is ASCII in practice) |
| CM-5 | JSON `1.0` is rejected as an integer; JSON Schema accepts it |
| CM-6 | Action codes and Task codes are separate namespaces; a code used in both is not flagged |

## Not run

`dotnet format` was not run by the agent.
