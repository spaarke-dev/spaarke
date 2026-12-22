# Task 064h: office time zone on the renewal row, W3 scope Off refusal, fact document `renewalScope`

Branch `ip-r1/task-064h`, cut from `work/spaarke-ip-module-r1` at 832a536902. Not pushed. No live Dataverse writes: the schema change is in source only.

Three commits, one per item: (1) the office zone, (2) W3 refuses scope Off, (3) the fact document's `renewalScope` and contract 1.5.0.

## 1. The office zone on the renewal row

### Before and after

| | Before | After |
|---|---|---|
| `IpRenewalPeriod` | no zone | `string? OfficeZoneId` |
| `IpRenewalPeriod.FromIntent` | `(intent, rightId, releaseId, runId)` | `(intent, rightId, releaseId, runId, string? officeZoneId)` |
| `sprk_iprenewal` | no zone column | `sprk_officetimezone`, text 64 |
| W3 | writes no zone | writes it on create and on an update of an open row |
| W5 reader (`RowAsync`) | `OfficeZoneId = null` always | reads `sprk_officetimezone` into `OfficeZoneId` |
| Lapse-date check | every row took the no-zone path | rows with a stored zone are judged office-local; rows without one still never close on the lapse date, coded and counted |

### The signature (rules task 405 calls this)

```csharp
internal static IpRenewalPeriod FromIntent(RaiseRenewalIntent intent, Guid rightId, string releaseId, Guid runId, string? officeZoneId)
```

The zone is the rules engine's, resolved from trusted release data. Null means the release has no calendar for the office.

### What W3 stores

- `IpRenewalPeriodRules.OfficeZoneOf`: trimmed; blank becomes null.
- Not validated as IANA at write time. `IpOfficeLocalDate` already treats an invalid or Windows id as no zone, so an invalid id is stored and acts as no zone.
- Length cap: `IpRenewalPeriodRules.OfficeZoneMaxLength = 64` (the column's maximum). A zone longer than that becomes null. It is not truncated, because a cut-off id could name another zone, and no IANA id is that long. It is not refused either: a bad zone must not block the period (the rule key is refused, a zone is not worth that).
- The zone is never logged (ids and codes only).

### The column

- Name, type and length follow the engine Task's stamp: `sprk_event.sprk_officetimezone`, text 64 (`scripts/rules/Deploy-RulesEventSchema.ps1`, `EngineEventColumns.OfficeTimeZone`).
- `scripts/Set-IpRenewalSchema.ps1`: one `S 'sprk_officetimezone' 'sprk_OfficeTimeZone' 'Office Time Zone' 64 ...` line after the engine reference columns. It does not trip the FR-21 rule-column detector.
- `src/dataverse/solutions/SpaarkeMaster/Entities/sprk_iprenewal/Entity.xml`: the attribute is declared like the Event's (nvarchar, MaxLength 64, Length 128, `IsSecured` 0), in alphabetical position. `IntroducedVersion` 1.3.7.0, as every attribute in the file.
- `docs/data-model/sprk_iprenewal.md`: one row in the column table.
- The Pester closed-column-set test (`tests/scripts/Set-IpRenewalSchema.Tests.ps1`) lists it.
- **The solution version was not bumped.** The unpacked source holds the column, but it reaches Dataverse only with a SpaarkeMaster solution version bump and a live import (or `Set-IpRenewalSchema.ps1 -Apply`). That is a later live step.

### W3: create and update

W3 has both paths, so it writes the zone on both:
- **Create:** `SetEngineColumns` writes it with the other engine columns.
- **Update of an open row:** the column is in `EngineColumns`, and an open row that matches in everything but the zone is now `Updated`, not `AlreadyWritten` (`IpRenewalPeriodRules.OfficeZoneMatches`, judged for open rows only). So a row written before the column existed is filled in on the engine's next send, a natively edited zone is restored, and a zone the engine no longer has clears the column.
- **Closed rows** (recorded, not payable, cancelled) are history: never rewritten for a zone, and the zone alone never refuses them.
- Visible effect on callers: a re-send of an open period after 405 starts passing zones returns `Updated` once, then `AlreadyWritten`.

### W5: reading it

`RowColumns` gains the column and `RowAsync` reads it into `IpRenewalDecisionRow.OfficeZoneId` (no normalising; `IpOfficeLocalDate` handles blank and invalid).

### Writer-only and mapping-protected

`RecordTableRules.Ip.cs`: `IpRenewalPeriodWriter.OfficeZoneColumn` is in the renewal's `WriterOnlyColumns` and `MappingProtectedColumns`. `IpRenewalRules.NotUserEditableColumns` classifies it (the user-editable guard requires every Entity.xml column to be classified). The generic user update was already closed (allow-list); this adds the playbook, mapping and push refusals.

### Guards

- `IpRenewalOfficeZoneColumnGuardTests` (new ArchTest, source scan): the column is named only by W3 (write and read), W5's decision writer (read only, a write form fails), the classification (`IpRenewalRules`) and the registry. Controls: a new file in each naming form; W5 writing it in three write forms; must-not-fire for W3 writing, W5 reading, the Event's column in the rules engine's files, and a comment. It also pins writer-only, mapping-protected, `EngineColumns` membership and the classification.
- `IpRenewalPeriodWriterCallerGuardTests`: the pinned `FromIntent` signature has the new string parameter; the allow-list is still empty.

### Tests

- `IpRenewalPeriodRulesTests` (unit): trim, blank to null, invalid ids kept, the length cap (at the cap kept, over it null, cap on the trimmed id), `Decide` for open rows (same zone: already written; none stored: update; edited: update; engine has none: update; empty stored zone is no zone) and a closed row not rewritten.
- `IpRenewalPeriodWriterTests.OfficeZone` (integration, scripted Dataverse): a zone stored; blank and null stored as null; trimmed; same re-send is `AlreadyWritten`; a row from before the column is filled in with only engine columns written; a native edit is restored and a missing zone cleared; a recorded row is untouched; the zone is not logged.
- `IpRenewalDecisionWriterTests.Changes`: the New York pair end to end through W5's row reader with the zone only on the stored row (grace end 2026-12-20): 23:30 local is accepted, 00:00:30 local is refused; a row with no zone keeps the never-close path and still counts `ip.renewal.lapse_date_no_zone`.
- `IpRenewalOfficeZoneColumnWriterOnlyTests` (integration, shaped like `IpRenewalInstructionColumnsWriterOnlyTests`): registry membership; a playbook update of the column (set and cleared) refused with nothing written; a field-mapping push rule aimed at it refused; a generic app-only write refused as writer-only; must-not-fire for an editable renewal column and the same name on another table.

### Mutants (all caught, then restored)

| # | Mutant | Result |
|---|---|---|
| M1 | The W5 reader returns `OfficeZoneId = null` again | 2 fail: both New York cases of `LeavingAbandon_ClosesAtTheOfficesLocalMidnight_WithTheZoneReadFromTheRow` |
| M2 | W3 stops writing the zone (`SetEngineColumns` line removed) | 7 fail in `IpRenewalPeriodWriterTests` (stores, trims, re-send, back-fill, restore, the engine-columns key check, one older paid-other-channel test) |
| M3 | The column removed from `WriterOnlyColumns` | 3 fail in `IpRenewalOfficeZoneColumnWriterOnlyTests`: registry membership, the writer-only refusal and the field-mapping push refusal |

M3 note: `TheUpdateRecordNode_IsRefused` still passes on M3, because the renewal's update allow-list (`IpRenewalRules.RefuseNotUserEditable`) refuses the column first. That is the layered design, not a gap: the registry entry is what the generic app-only and mapping paths read.

### Verification (zone commit; items 2 and 3 are below)

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Ip|FullyQualifiedName~DecisionRecordWriter|FullyQualifiedName~OntologyWriter"`: 11,628 passed, 0 failed, 10 skipped.
- `dotnet test tests/Spaarke.ArchTests`: 3,899 passed, 0 failed.
- `tests/scripts/Set-IpRenewalSchema.Tests.ps1` (Pester): 35 passed, 3 failed at the zone commit. The 3 failures predated this task (`sprk_createdbyperson`, task 063, was in the script but not in the test or the data-model doc); fixed in the follow-up commit below: now 38 passed, 0 failed.

## 2. W3 refuses provider scope Off (`ip_renewal.scope_off`)

Requested by rules task 405 (coordinator, 2026-12-21); its own commit.

- **Rule.** Under W3's lease, after the right is reloaded as the application, W3 resolves the right's provider scope with the one helper, `IpFactCodes.ResolveRenewalScope(rightScope, familyScope)`, exactly as W5's standing path does: the right's own value, else its family's, else Engine-managed; an unknown option value is Off (the helper fails closed). Off is refused, final, nothing written: `IpRenewalPeriodRules.ScopeProblem(rightScope, familyScope)` returns `ip_renewal.scope_off`. The constant is W5's (`IpRenewalPeriodRules.ScopeOffCode = IpRenewalDecisionRules.ScopeOffCode`), one spelling.
- **Engine-managed and Monitor only both write.** Monitor only still records the period; it decides nothing (W5) and plans no instruction Task (the engine).
- **One read.** W3 reuses W5's read of the scope columns: `IpRenewalDecisionWriter.StandingFactsAsync` is now `internal` and W3 takes `RightScope` and `FamilyScope` from it. It also reads the procedural parent (one extra read per write that W3 does not use); that was preferred to a second scope read.
- **Every path.** Create, update of an open row, an AlreadyWritten re-send and a closed-row re-send are all refused when the scope is Off, so a re-send after the scope is switched to Off is refused and the right's next renewal date is not touched. A read fault is Unavailable (the existing catch), not a refusal.
- **Logged** as the other refusals: right id, row id, run id and the code.

Tests: `IpRenewalPeriodWriterTests.Scope` (Off on the right; Off on the family only; an Off family with an Engine-managed or Monitor-only right, which wins and writes; Off right with an Engine-managed family; an unknown value on the right and on the family only; Engine-managed, Monitor only and no scope write; an open period re-sent after Off is refused and not updated) and a theory over `ScopeProblem` in `IpRenewalPeriodRulesTests`.

Mutants: (a) the check dropped: 6 fail in `IpRenewalPeriodWriterTests`; (b) family resolved over right (`ResolveRenewalScope(familyScope, rightScope)`): 8 fail (4 in the rules theory, 4 in the writer tests).

## 3. The fact document exposes the resolved `renewalScope` (contract 1.5.0)

Pulled forward from 064c at the coordinator's request (rules task 405 reads it); its own commit.

- **Shape.** `renewalScope { code: ENGINE_MANAGED | MONITOR_ONLY | OFF, source: RIGHT | FAMILY | DEFAULT }`, a new top-level member of the fact document (`IpFactReadModel.RenewalScope`). The code comes from the same helper as W3 and W5, `IpFactCodes.ResolveRenewalScope` (right wins, then family, then Engine-managed), mapped by the new `IpFactCodes.RenewalScopeCode`. An unknown option value is `OFF`, with the source of the level that held it. The source is `RIGHT` when the right holds any value, else `FAMILY` when the family does, else `DEFAULT`. The procedural parent is not a scope level (unlike the instruction).
- **Reads.** `IpFactSource` selects `sprk_renewalscope` on the right and the family (`IpFactRight.RenewalScope`, `IpFactFamily.RenewalScope`; the family record gets it as an optional last positional parameter so existing constructions compile).
- **Version.** `IpFactReadModel.ContractVersion` is now `"1.5.0"` (tests that pinned `1.4.0` were updated).
- **Contract doc** `notes/ip-fact-contract-v1.md` is MINOR 1.5.0: header and status; §1.12 new "Provider scope" table (and the section 1.13 example); §2.4 what scope does to the completion raise; §3.3 the Scope row (W3 refuses Off with `ip_renewal.scope_off`, Monitor only writes) and the result kinds; §3.6 W5's standing entry uses the same helper (Off refused, Monitor only decides nothing) and the error list; a 1.5.0 change-log row (awaiting the rules engine session's acknowledgement).
- **Not in 1.5.0.** `task-064-notes.md` also lists, for 1.5.0, the engine-side `StandingDecision` cross-check and `renewalInstruction.belowFromPeriod`, and the `IpRenewalCompletion` gateway work. Those belong to other 064 slices and were not done here; the change-log row says so. The `content/docketing/golden/facts/*.json` fixtures (contract 1.3.0, rules-engine content) were not touched.

Tests: `IpFactReadModelTests` (a theory over the 13 combinations of right and family value, including each code, each source and the unknown value on either level; and a loop that checks the document against `ResolveRenewalScope` and against W3's `ScopeProblem` for every input pair, so the document and the W3 refusal cannot disagree); the document key list and version; `IpFactSourceRowMappingTests` (the right's and the family's `sprk_renewalscope` columns are selected and mapped; the right wins) and the endpoint contract test's version.

Mutants (all caught, then restored): family resolved over right (6 fail); unknown value not OFF (7 fail); source resolved family-first (5 fail); right's column unmapped in the source (2 fail); family's column unmapped (1 fail).

## Final verification (branch head, all three items)

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors.
- The brief's unit filter (`~Ip|~DecisionRecordWriter|~OntologyWriter`): 11,667 passed, 0 failed, 10 skipped.
- Full `Spaarke.ArchTests`: 3,899 passed, 0 failed.
- `dotnet format whitespace` on the changed `.cs` files: no findings other than the line-ending notice the LF working copy gives every untouched file.

## Pester fix: `sprk_createdbyperson` (follow-up commit)

The 3 failures were one omission, three ways: the closed column set, the RemoveLink-lookup list, and "documents every column".
- `tests/scripts/Set-IpRenewalSchema.Tests.ps1`: `sprk_createdbyperson` added to the expected column list; the RemoveLink lookup test now expects `sprk_createdbyperson`, `sprk_decidedbyid`, `sprk_invoiceid` (renamed to say so).
- `docs/data-model/sprk_iprenewal.md`: a row for `sprk_createdbyperson`, from the script: lookup to `systemuser`, RemoveLink, hidden; the person a row was created for (task 063, task 146 c1-r1 column), BFF-stamped, field-secured by `Set-ChildRecordCreatorPersonSchema.ps1`, empty for engine-written periods, provenance only.
- Result: Pester 38 passed, 0 failed (was 35 and 3).

## Live steps pending (nothing here was applied)

1. **Create the column.** Run `scripts/Set-IpRenewalSchema.ps1 -Apply` on DEV, or import SpaarkeMaster with the solution version bumped. The unpacked source has the attribute, but the solution version was NOT bumped here, so the bump and the live import are still to do.
2. **Field security on `sprk_officetimezone`** (so a native edit cannot set it): add to DEF-40 / 064c's field-security list, next to the three instruction columns, `sprk_decisionactor` and `sprk_outcome`. Until then any IP user with Write on the table can edit it natively; W3 restores a natively edited zone on an open row at the engine's next send, and a closed row's zone is not re-read for judgement beyond W5's own check. Known limit under #4395 / DEF-40.
3. **Back-fill:** nothing to run. Open rows are filled in by the engine's next send; closed rows keep no zone and are never judged (a closed period has no lapse date left to decide).

## Noticed, not fixed

- `content/docketing/golden/facts/*.json` are contract 1.3.0 fixtures; they were not touched (rules-engine content).
