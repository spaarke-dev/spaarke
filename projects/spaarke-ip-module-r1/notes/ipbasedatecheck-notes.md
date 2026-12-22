# IpBaseDateRequiredCheck: the base-date rule in the shared registry (DEF-40, data-onboarding D-ON-25)

Branch `ip-r1/basedate-check`, from 2b74fa1f7b. Written for data-onboarding-r1 (its slice 4f, the IP bulk import) and the IP module owner.

## Why

The bulk import path runs only the shared registry (`IpInvariants.Entries`). The BFF's "an active right needs its base date" rule
(`IpBaseDateRule.CreateRule`, rule code `IpActiveCreateBaseDate`) was BFF-only, so an import would have written active rights the BFF refuses, and
the rules engine would never have docketed them. Owner decision D-ON-25: an import refuses such a row per row at validate and preview, writes
nothing of it, and lets the batch go ahead. There is no warn preset.

## Name: `IpBaseDateRequiredCheck`, not `IpBaseDateCheck`

The brief called the entry `IpBaseDateCheck`. The rules engine already has an internal enum of that name
(`Sprk.Bff.Api.Services.Rules.Evaluation.Ip.IpBaseDateCheck`, in `IpActionEntry.cs`: `NotIpAction`, `Matches`, `Mismatch`, `Unavailable`). With the
shared type public in `Spaarke.Dataverse.Ip`, every file that imports both namespaces (`IpActionEntryTests.cs` does) failed with CS0104.
Renaming the engine's enum would edit another project's files, so the shared type is `IpBaseDateRequiredCheck`. Say so if you want the other
name; the rename is mechanical.

## What changed

| File (all under `src/server`) | Change |
|---|---|
| `shared/Spaarke.Dataverse/Ip/IpBaseDateMap.cs` (new) | The one map from creating Action code to base-date column, public and frozen |
| `shared/Spaarke.Dataverse/Ip/IpBaseDateRequiredCheck.cs` (new) | The pure `IRowCheck` |
| `shared/Spaarke.Dataverse/Ip/IpInvariants.cs` | `new(RightTable, 400, IpBaseDateRequiredCheck.Instance)` after the classification check |
| `shared/Spaarke.Dataverse/Ip/IpRuleFacts.cs` | New fact `FilingTypeCreatingAction` (keyed by filing type id) and `IpCreatingActionCode` |
| `shared/Spaarke.Dataverse/Ip/Registration/IpRuleFactLoaders.cs` | Its loader, through the host's reader (reuses `IpFilingTypeReader.ReadRowAsync`) |
| `shared/Spaarke.Dataverse/Ip/IpStatus.cs`, `Registration/IpFilingTypeReader.cs` | `IpStatus.PlannedLifecycle` (the core namespace cannot reference `Registration`); the reader's constant forwards to it |
| `shared/Spaarke.Dataverse/Invariants/RowInvariants.cs`, `IRecordInvariantRegistry.cs`, `RecordInvariantRegistry.cs` | `CheckResult.Details` and `InvariantRowDecision.Details` (additive; see "The result shape") |
| `api/Sprk.Bff.Api/Services/Ip/IpBaseDateRule.cs` | `Decide` and `BaseDateColumns` read the shared map; the rule name is `IpBaseDateRequiredCheck.RuleCode` |
| `api/Sprk.Bff.Api/Services/Ip/Engine/IpCreatingActionRaiser.cs` | The code and column constants forward to the map; `BaseDateColumnOf` is `IpBaseDateMap.Resolve(code).Column` |

No second copy of the map remains in the BFF or the shared library. Known copies elsewhere, not touched: the wizard's TypeScript mirror
(`ipRightService.ts`, noted in its own comment) and the rules engine's `IpCreatingActionBaseDate.RightDateColumnOf` (`IpActionEntry.cs`, its own
base-date match check; rules-engine-owned). Both name the same two codes today.

## The map (verified against the code, no difference found)

`IpBaseDateMap.ColumnByActionCode` (frozen, ordinal keys):

| Creating Action code | Base-date column |
|---|---|
| `ASSET.FILING.RECORDED` | `sprk_filingdate` |
| `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` | `sprk_nationalphaseentrydate` |
| `NONE` | exempt (`null`) |
| anything else | refused (fail closed) |

`IpBaseDateMap.Resolve(code)` adds the trim and the fail-closed answers: `IpBaseDateMapKind.NoCode` (null, empty or whitespace: a missing value, never the
exemption), `Exempt`, `Column` (with `.Column`), `Unknown` (wrong case, extra text, any other code; refused even when the right has a date).
`IpBaseDateMap.BaseDateColumns` is the two columns. It is the same instance the BFF's `IpBaseDateRule.BaseDateColumns` returns.

It matches the earlier `IpCreatingActionRaiser.BaseDateColumnOf` switch and `IpBaseDateRule.Decide` exactly, and the filing-type seed's creating Action codes
(`ASSET.FILING.RECORDED`, `ASSET.NATIONAL_PHASE_ENTRY.RECORDED`, `NONE` for EP-PAT-UP).

## When the check applies (same as `IpBaseDateRule.CheckCreateAsync`)

1. Only `sprk_ipright`. A right with no stage, in a Planned stage or in a Closed stage is admitted: no filing type or date is asked for.
2. A stage that is neither Planned nor Closed is ACTIVE. The stage comes from the existing `StageStatus` fact (`IpStageFacts.Lifecycle`).
3. Active and no filing type: refused `ip_filing_type_required`.
4. Active: the filing type's `sprk_creatingactioncode` decides. `NONE` is admitted with no date. A known code needs its column; the other date never counts;
   a blank text value counts as no value. A missing column refuses `ip_base_date_required` with `Column` set. A null, empty or whitespace code, an
   unlisted code, a filing type that does not exist, cannot be read, or whose code is not text is refused `ip_check_failed` (fail closed, never exempt).
5. **Updates (registry only; the BFF rule is create-only).** An update is judged only when its payload names the stage, the filing type or a base-date
   column, on the merged row. An update that names none of them cannot change the verdict and is admitted (a stored dateless active right is not
   refused for an unrelated edit). This mirrors the BFF's typed stage move, base-date clear and filing-type change, which decide the same way on the row
   as it will be. A payload that clears a date with null does not clear it on the merged row (the registry's own merge rule: a blank payload value never
   hides a stored one).

## The result shape

The registry's existing shape (`CheckResult` / `InvariantRowDecision`: `Code`, `Column`, `Reason`) has no slot for the filing type id, the creating
Action code or the stage id, so both gain an optional `Details` (`IReadOnlyDictionary<string, string>?`, null by default, copied and frozen). Existing
hosts that read `Code`, `Column` and `Reason` are unchanged; the registry passes a check's details through to the decision (`RecordInvariantRegistry`).
Justification (CLAUDE.md section 11): existing = code/column/reason only; extension = no other way to carry three ids and codes without parsing text;
cost of doing nothing = onboarding would parse the `Reason`.

Refusal codes are the BFF's own (`IpRefusalCodes`; no new code):

| Case | `Code` | `Column` | `Details` keys set |
|---|---|---|---|
| Active, matching date missing | `ip_base_date_required` | the required column | all five |
| Active, no filing type | `ip_filing_type_required` | `sprk_filingtypeid` | `rule_code`, `stage_id` |
| No code, unlisted code, unreadable or missing filing type, stage fact not read | `ip_check_failed` | none | `rule_code`, `stage_id`; `filing_type_id` when the row has one; `creating_action_code` for an unlisted code only |

`Details` keys (constants on `IpBaseDateRequiredCheck`): `RuleCodeKey` = `rule_code` (value `IpBaseDateRequiredCheck.RuleCode` = `IpActiveCreateBaseDate`, the
BFF rule's name), `FilingTypeIdKey` = `filing_type_id`, `CreatingActionCodeKey` = `creating_action_code`, `RequiredColumnKey` = `required_column`,
`StageIdKey` = `stage_id` (the stage that made the right active). Ids use format `D`. Ids and codes only: no name, number or date, in `Details` or in
`Reason`.

## What onboarding's 4f calls

No new call. Register the shared list as it already does and read the decision:

```csharp
// Entries: the shared list, which now includes the check (RightTable, order 400).
var entries  = IpInvariantRegistration.Entries;                          // IReadOnlyList<InvariantEntry>
var loaders  = IpInvariantRegistration.Loaders(reads);                   // now includes the FilingTypeCreatingAction loader
var registry = new RecordInvariantRegistry([.. otherEntries, .. entries], [.. otherLoaders, .. loaders]);

InvariantRowDecision d = decisions[i];                                   // from registry.EvaluateAsync("sprk_ipright", rows, context, ct)
if (!d.IsAccepted && d.Details is { } details
    && details.TryGetValue(IpBaseDateRequiredCheck.RuleCodeKey, out var rule)
    && rule == IpBaseDateRequiredCheck.RuleCode)
{
    // d.Code: IpRefusalCodes.BaseDateRequired | IpRefusalCodes.FilingTypeRequired | IpRefusalCodes.CheckFailed
    // d.Column: the required base-date column (BaseDateRequired)
    // details[IpBaseDateRequiredCheck.StageIdKey], [FilingTypeIdKey], [CreatingActionCodeKey], [RequiredColumnKey]
}
```

To derive the date programmatically, read the same map the check read: `IpBaseDateMap.Resolve(code)` (`.Kind`, `.Column`) or
`IpBaseDateMap.ColumnByActionCode`. A host that already registers `IpInvariantRegistration.Entries` and `.Loaders(reads)` needs no other change; the
completeness test (`IpInvariantRegistrationTests`) pins that the loaders and the host-supplied kinds still cover every fact kind exactly once.
Type names: `Spaarke.Dataverse.Ip.IpBaseDateRequiredCheck`, `IpBaseDateMap`, `IpBaseDateMapKind`, `IpBaseDateMapping`, `IpRuleFacts.FilingTypeCreatingAction`,
`IpCreatingActionCode`; `Spaarke.Dataverse.Invariants.CheckResult.Details`, `InvariantRowDecision.Details`.

## Parity and tests

`tests/unit/domain/Ip/IpBaseDateRequiredCheckTests.cs` (KEEP path `tests/unit/domain/**`):

- **Parity matrix (320 cases):** stage (none, Planned, active, Closed) x filing type (none; each code; `NONE`; padded `NONE` and filing code; wrong-case
  filing code and `none`; unknown; null, empty and blank code; record missing; row unreadable; column absent; code not text) x dates (none, filing only,
  entry only, both, blank filing). Each case runs `IpBaseDateRule.CheckCreateAsync` and the shared check through the real `RecordInvariantRegistry`
  (built from `IpInvariantRegistration.Entries`: the status derivation and the check), the real loaders and one in-memory reader, and asserts the same
  verdict (admit, filing-type-required, base-date-required naming the same column, or undecided).
- Anchors (15) so two sides agreeing on a wrong verdict still fails; filing-type-required on both sides; the refusal's details; the update rules; the fact
  requests; the registry list; the loader; the map (14 resolve cases, frozen, exactly three codes); the BFF reading the one map.

Mutants (full suite filter: `IpBaseDate`, `IpInvariantRegistration`, `Domain.Ip`, the record-creation pipeline seam tests; 1,588 tests; "new" = the two new
test classes, 370 tests):

| Mutant | Failing, whole filter | Failing, new tests |
|---|---|---|
| Map entry swapped (each code to the other's column) | 55 | 17 |
| Unknown code accepted by the check | 18 | 18 |
| Check missing from `IpInvariants.Entries` | 80 | 79 |

## Run results

Head 80957fbc71, 2026-12-22, build 0 errors.

| Run | Result |
|---|---|
| `Sprk.Bff.Api.Tests`, full | 70,806 passed, 31 failed, 47 skipped |
| The failed classes, rerun | 514 passed, 0 failed |
| `Spaarke.ArchTests`, full | 3,915 passed, 0 failed |

The full run shared the machine with other sessions' suites (CPU at 100%). 30 of the 31 failures were a cancelled host start (`TaskCanceledException`) and one was a timeout. One was an IP test (`IpFactEndpointsContractTests`, a cancelled host start). All passed on the rerun. There is no single full run with 0 failures at this head.

The environment needs `-p:NuGetAudit=false` to restore the test projects: NU1903 (YamlDotNet 8.1.0, a known high advisory) fails restore as an error;
that predates this branch.

## Known limits

- The check reads the filing type's code through the host's reader; an import host's app-only reader sees the reference row as it is. A filing type
  changed between preview and import is judged at import (as every fact).
- The import's staged right is not read: a right in an active stage whose filing type or date arrives only in a second pass is refused. The second pass
  may set only `sprk_parentrightid` (`IpSecondPassColumns`), so neither column can arrive late.
- The engine's own `IpCreatingActionBaseDate` and the wizard's TypeScript mirror are separate copies of the same two-code map (see "What changed").

## Lookups supplied without an id

A lookup a row supplies must carry an id for an IP registry rule to decide on it. A supplied value with no id (an `EntityReference` bound by alternate
key, an empty reference, `Guid.Empty`, or any other value that yields no id) is UNDECIDED and the row is refused. A null or absent lookup, and a
lookup with an id, keep their meaning.

- One helper beside `Id`: `IpNumberingRowValues.SuppliedWithoutId(row, column)`, read on the merged row.
- The stage is refused by each rule that reads it: `IpStatusDerivation` (`ip_status_undecided`, column `sprk_stageid`) and `IpBaseDateRequiredCheck`
  (`ip_check_failed`, `Details` = `rule_code` only, there being no `stage_id` to name). The two codes are each rule's existing undecided code. With the
  shared list the derivation runs first, so a host sees `ip_status_undecided`.
- The other lookups are refused by `IpLookupIdCheck` (`ip_check_failed`, naming the column), registered at order 900, last on `sprk_ipright`,
  `sprk_iprightlink`, `sprk_ipinventorlink` and `sprk_ipownership`, so a row another rule refuses keeps that rule's code. It reads no fact; the
  registry runs a check whether or not it asks for facts.
- A host must give each of these lookups with its id (a lookup bound by alternate key is resolved before the registry judges the row).

Result of a row with the lookup supplied without an id (`IpLookupWithoutIdTests` pins the table through the real registry, the shared entries and
loaders).

| Lookup (row shape) | Result |
|---|---|
| Right: family | `ip_family_missing` |
| Right: filing type, active stage | `ip_filing_type_required` |
| Right: filing type, Planned stage (also no stage or Closed) | `ip_check_failed` |
| Right: office, with a filing type | `ip_filingtype_office_invalid` |
| Right: office, with no filing type | `ip_check_failed` |
| Right: stage | `ip_status_undecided` |
| Right: closed reason, closing stage | `ip_close_without_reason` |
| Right: closed reason, open stage | `ip_check_failed` |
| Right: procedural parent (filing type takes none or an optional one) | `ip_check_failed` |
| Right: import batch, imported closed right | `ip_import_close_not_allowed` |
| Link: from-right | `ip_link_target_incomplete` |
| Link: type | `ip_link_type_not_applicable` |
| Link: to-right, no outside filing | `ip_link_target_incomplete` |
| Link: to-right, beside an outside filing | `ip_check_failed` |
| Link: outside office, no to-right | `ip_link_target_incomplete` |
| Inventor link / ownership: right or family, alone | `ip_party_row_target_invalid` |
| Inventor link / ownership: right or family, beside the other | `ip_check_failed` |
| Ownership: organization or contact, alone | `ip_party_row_target_invalid` |
| Ownership: organization or contact, beside the other | `ip_check_failed` |
| Class row / design item: right | `ip_record_not_found` |
| Family: client, number named (no rule reads it) | accepted |

Not listed in `IpLookupIdCheck`, because no rule's verdict depends on them in a row it would admit: a link's outside office beside a to-right, the
import batch of a right that is not closed, and a family's client (a numbering pattern that uses the client already refuses a row without one).

Run results (2026-12-22, on e1669084e8 plus this change):

| Run | Result |
|---|---|
| New tests and `IpBaseDate*`, before the change | 73 failed, 521 passed |
| IP, invariant-registry, `IpActionEntry` and record-creation tests, after | 3,445 passed, 0 failed (includes the 320-case parity) |
| `Spaarke.ArchTests`, full | 3,915 passed, 0 failed |
| Mutant: the check's stage refusal removed (613 tests) | 12 failed |
| Mutant: the derivation's stage refusal removed | 27 failed |
| Mutant: `SuppliedWithoutId` never true | 73 failed |
