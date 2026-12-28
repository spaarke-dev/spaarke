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
- **One zone check (uac-r2 K4, supersedes the first draft, which stored any id).** `OfficeZoneOf` returns the trimmed id only when `EngineEventColumns.ZoneIdProblem(trimmed)` reports no problem: the engine's own check (the one it asks before it writes the Task's stamp and when it reads one). So W3 stores only a zone the engine accepts: a control character inside an id (NUL, tab, newline; a trailing BEL or zero-width space, which `Trim` leaves), a space (a Windows id), a fixed offset, a wrong case and an unknown zone are all stored as null, and the period is still written without it. `IpOfficeLocalDate` still treats a null zone as "no zone".
- Length cap: `IpRenewalPeriodRules.OfficeZoneMaxLength = 64` (the column's maximum). A zone longer than that becomes null (`ZoneIdProblem` refuses it too; the constant equals `EngineEventColumns.OfficeTimeZoneMaxLength`). It is not truncated, because a cut-off id could name another zone, and no IANA id is that long. It is not refused either: a bad zone must not block the period (the rule key is refused, a zone is not worth that).
- A new row's zone is not logged. A change of a stored zone is (engine task 405w): both checked IANA ids, never a stored text that is not one.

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
- **Update of an open row:** the column is in `EngineColumns`, and an open row that matches in everything but the zone is now `Updated`, not `AlreadyWritten` (`IpRenewalPeriodRules.OfficeZoneMatches`, judged for open rows only). So a row written before the column existed is filled in on the engine's next send, a natively edited zone is restored on an undecided row. Since engine task 405w a decided row keeps its confirmed zone, edited or not, and a send without a zone keeps the stored one (contract §3.3).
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

- `IpRenewalPeriodRulesTests` (unit): trim, blank to null, the length cap (over it null, cap on the trimmed id), nine ids the engine refuses stored as null (unknown zone, Windows id, NUL, tab, newline, trailing BEL, zero-width space, fixed offset, wrong case) and six pinned zones kept, `Decide` for open rows (same zone: already written; none stored: update; edited: update; engine has none: update; empty stored zone is no zone) a recorded row not rewritten, and an Abandoned row not rewritten (K2).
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

## Final verification (branch head, every item including the uac-r2 review fixes)

- Build of `src/server/api/Sprk.Bff.Api/`: 0 warnings, 0 errors (the test builds carry no warnings either).
- **Full unit project `tests/unit/Sprk.Bff.Api.Tests`, no filter:** 70,399 passed, 1 failed, 47 skipped (30 m 55 s). The one failure is `ProvisionProjectIdempotencyTests.ProvisionProject_WhenRecordingTheContainerTimesOut_FailsLoudlyAndLogsTheContainerId` (external access, not IP): it advances a fake clock while a request is in flight and fails with a 1-minute `TimeoutException` when the full suite loads the machine; it passes alone (it is in the 311-test isolated run that passed) and it was also red in the first full run, before the review fixes. The code it exercises (`ProvisionProjectEndpoint`) is untouched by this branch. A load-sensitive timing test, not caused by this work. It was not in the coordinator's list of 3, so it may not fail in the coordinator's environment; not re-run at 832a536902 here.
- A second failure seen in the FIRST full run (before the review fixes): `IpOfficeNumberRungTests.APctNumberAndAMadridNumberAssociateWithTheirRights` (task 033; `madridMatches` empty). It passed in the second full run and in every isolated run, and `Services/Communication` is untouched by this branch. The rung uses regexes with a match timeout, which under full-suite load is the likely cause (a `RegexMatchTimeoutException` is caught and counted as no match). Intermittent under load, predates this work; not fixed, worth a ticket.
- **Full `Spaarke.ArchTests`:** 3,899 passed, 0 failed (11 m 41 s).
- Earlier checkpoint (before the K1, golden, Closed-right and review commits): the brief's unit filter 11,667 passed.
- Whitespace format check (`--folder`) on the changed `.cs` files: no findings other than the line-ending notice.
- Pester `Set-IpRenewalSchema.Tests.ps1`: 38 passed, 0 failed.
- **Fixed in this stretch (each its own commit):** K1 (both tests; 70 passed in `RecordProcedureDecisionJobTests`), the golden file (150 passed across the three tests that read it), the Closed-right backstop (107 passed in the W3 and rules tests; mutants 4 and 1 killed), the review fixes (F3 mutant: the guard fails on a W5 collection-initializer write; K4 mutant: `OfficeZoneOf` without the engine check fails 12).

## Pester fix: `sprk_createdbyperson` (follow-up commit)

The 3 failures were one omission, three ways: the closed column set, the RemoveLink-lookup list, and "documents every column".
- `tests/scripts/Set-IpRenewalSchema.Tests.ps1`: `sprk_createdbyperson` added to the expected column list; the RemoveLink lookup test now expects `sprk_createdbyperson`, `sprk_decidedbyid`, `sprk_invoiceid` (renamed to say so).
- `docs/data-model/sprk_iprenewal.md`: a row for `sprk_createdbyperson`, from the script: lookup to `systemuser`, RemoveLink, hidden; the person a row was created for (task 063, task 146 c1-r1 column), BFF-stamped, field-secured by `Set-ChildRecordCreatorPersonSchema.ps1`, empty for engine-written periods, provenance only.
- Result: Pester 38 passed, 0 failed (was 35 and 3).

## K1: the Signals job classifies `decision_ip_renewal_lookup_failed` (retryable)

- **Cause.** 064a (9e3b298872) added `DecisionRecordRefusalReason.IpRenewalDecisionLookupFailed`; `RecordProcedureDecisionJobHandler.RefusalClasses` did not list it, so both K1 tests failed on the work branch (the "every reason is classified" test, and the future-refusal control, which expects exactly the one added reason to be unclassified).
- **Class: Retryable.** The writer raises it in exactly two places, both before anything is written: (1) `FindKeyedRecordsAsync` wraps any fault of the keyed lookup (the catch around the query) with this reason; (2) `DerivedRecordIdNotAnswered`, when the derived id is already taken but the lookup does not find the record (the lookup lags, or the read faulted). Both are transient read faults, with the original exception kept inside; time clears them. That is the class of every sibling lookup refusal in the table (`BillingRecordLookupFailed`, `GateRecordLookupFailed`, `ConditionClearedLookupFailed`, `IpFamilyWizardLookupFailed`). Permanent would drop a message for a fault that a retry fixes. The job never takes an IP renewal code (a Procedure code only), so the entry sits with "Not raised on this path".
- Test result: `RecordProcedureDecisionJobTests` 70 passed, 0 failed (both K1 tests and the control).

## `RefuseAppOnlyWriteCharacterizationTests`: the golden file regenerated

- **Cause.** The golden file, the test and `InheritedAccessPermission` are byte-identical to master (master's golden is 898 lines and passes there). The test enumerates every table and every writer-only column of `RecordTableRules.All`; the IP module added 14 IP tables and 27 columns (`RecordTableRules.Ip.cs`), and nobody regenerated the golden. Expected 898 lines, got 1,117 (1,118 with the trailing newline).
- **Method.** Regenerated into the file, decoded both goldens into (table, column, identity) to answer maps, and compared; then restored and re-ran. Result: **every one of the 16,892 earlier single-column answers and all 402 earlier multi-column answers is unchanged** (0 changed or lost). Only additions: 3,030 single-column answers (of 19,929 now) and 105 multi-column calls; the reason dictionary grew from 264 to 337 entries (ids are first-seen order, so they renumber, which is why the textual diff touches many unchanged lines: 452 added and 232 removed lines).
- **Added tables (14):** `sprk_ipclosedreason_ref`, `sprk_ipdesignitem`, `sprk_ipfamily`, `sprk_ipfilingtype_ref`, `sprk_ipinventor`, `sprk_ipinventorlink`, `sprk_iplinktype_ref`, `sprk_ipownership`, `sprk_iprenewal`, `sprk_ipright`, `sprk_iprightlink`, `sprk_ipstage_ref`, `sprk_iptrademarkclass`, `sprk_ipwizardrun`. No table removed.
- **Added columns (27):** `sprk_decidedbyid`, `sprk_decidedon`, `sprk_decision`, `sprk_decisionactor`, `sprk_decisionreason`, `sprk_designnumbernorm`, `sprk_filingbatchid`, `sprk_importbatchid`, `sprk_lifecycle`, `sprk_localfields`, `sprk_nextrenewaldate`, `sprk_outcome`, `sprk_paidon`, `sprk_pipeline`, `sprk_referencenumber`, `sprk_referencenumberalias`, `sprk_referencenumbernorm`, `sprk_renewalinstruction`, `sprk_renewalinstructionfromperiod`, `sprk_renewalscope`, `sprk_sourceasof`, `sprk_sourceetag`, `sprk_sourceid`, `sprk_sourcesystem`, `sprk_st27stage`, `sprk_st27state`, `sprk_wizardmemberkey`. These are the writer-only columns of the IP table rules (`sprk_officetimezone` was already a column of another rule).
- **Categories of added single-column answers, each intended:**
  1. **IP tables, writer-only columns, `record_update.changed_only_by_its_writer.column`, 73 (table, column) pairs for each of the 3 identities.** Intended: the IP rules' `WriterOnlyColumns` (the 5 landing columns on every IP record table, plus the reference number and alias, lifecycle, next renewal date, the renewal's engine, decision and instruction columns, the design number norm). Per table: `sprk_ipdesignitem` 6, `sprk_ipfamily` 10, `sprk_ipinventor` 5, `sprk_ipinventorlink` 5, `sprk_ipownership` 5, `sprk_iprenewal` 14, `sprk_ipright` 18, `sprk_iprightlink` 5, `sprk_iptrademarkclass` 5. This is the 064h column in the 14 of the `sprk_iprenewal`.
  2. **IP tables, the same universal refusals every other record table already has:** malformed column key (`sdap.access.column_key_malformed`), the creator columns (`creator_server_only`), `ownerid` (`owner_server_only`), and, for `sprk_ipfamily` (a secure root), the secure-root columns (`secure_root_server_only`, 6). Same answers and wording as the existing tables.
  3. **Old tables with a new column, 1,674 + 108:** the table-level refusals that are the same for every column on that table (`access_table_server_only` on the access tables, `table_name_invalid` on the null and malformed table names). No old ordinary table gets a column-specific refusal for a new column: the new columns are writer-only on the IP tables only.
- **Multi-column additions (105):** the same codes on IP tables, in precedence order (owner or creator before writer-only, secure root first): `owner_server_only` 43, `changed_only_by_its_writer.column` 55, `secure_root_server_only` 6, `creator_server_only` 1. All follow the precedence the existing tables show.
- **Unexplained lines: none.** Regenerated with `SPAARKE_REGENERATE_GOLDEN=1`; the three tests that read it (`RefuseAppOnlyWriteCharacterizationTests`, `AccessColumnsParityTests`, `AppOnlyColumnRuleTests`) then pass (150 passed).
- **Noticed.** The golden is the one thing that records that a new IP writer-only column became refused; when a later task adds an IP writer-only column it must regenerate this file the same way (the failure message says so).

## 4. W3 refuses a Closed right (`ip_renewal.right_closed`)

Suggested by the rules engine; its own commit.

- **Before.** W3 loaded the right with `statecode` only, so an active right whose lifecycle (`sprk_lifecycle`) was Closed still received periods and a next renewal date. W5 already treats Closed (lapsed) in its own way.
- **After.** `ActiveRightFamilyAsync` also reads `sprk_lifecycle` (`IpStatusRules.LifecycleColumn`), and `RightFacts.Closed` is true for `IpStatusRules.ClosedLifecycle` (659490003). One private judge, `RightProblem(RightFacts?)`, gives `ip_renewal.right_unavailable` for no active right, `ip_renewal.right_closed` for a Closed one, null otherwise, and is used at both loads: the first (under the lease, before the scope check) and the re-read after a colliding create. So it holds on every path: a new period, an update, an unchanged re-send (refused, not AlreadyWritten) and the collision re-read. Refused is final, logs a Warning with the right id, row id and code only, and writes nothing.
- **Code to pass to rules-engine: `ip_renewal.right_closed`** (uac-r2 agrees with the name: final, from the app-only read, on every path) (`IpRenewalPeriodRules.RightClosedCode`; contract doc §3.3 result kinds and the Scope row updated, under 1.5.0).
- **Decisions.** A right with no lifecycle value, or Planned, Pending or In force, is NOT refused (only an exact Closed is). An inactive right that is also Closed stays `right_unavailable` (the state check comes first, one generic answer). Not fail-closed on a missing lifecycle: the scripted and real rights of the engine's flow carry one, but a missing value is not evidence of a close, and W5's check is the fail-closed one.
- **Tests** (`IpRenewalPeriodWriterTests.RightClosed.cs`, 10 cases): a new period refused with nothing written, the right's date untouched and one Warning with ids and code; an open period re-sent with new dates refused and not updated; an unchanged re-send refused; the collision re-read refused; Closed and inactive stays `right_unavailable`; must-not-fire: lifecycle null, Planned, Pending and In force are written; an In-force right's re-send with new dates is Updated.
- **Mutants (restored):** Closed never judged (`RightProblem` returns null): 4 fail; the re-read after a collision unchecked: 1 fails (the collision test).

## Binding conditions for the other tasks (uac-r2 review of 064h)

1. **Field security first.** Before the rules engine's 405a caller goes live on dev (allow-listed to W3), these get field security (DEF-40 in `defer-issues.md`, updated 2026-12-21). Live step, owner's go; nothing applied:
   - `sprk_ipright.sprk_lifecycle` (the derived status; the Closed-right backstop in W3 reads it as the application, and a native edit would move it);
   - `sprk_iprenewal.sprk_officetimezone`, `sprk_iprenewal.sprk_graceperiodend` and `sprk_iprenewal.sprk_duedate` (the zone, the grace end and the due date: the office-local lapse date W5 judges is the grace end read in the zone);
   - `sprk_event.sprk_intentkey` (the engine's claim key on its Tasks).
2. **064f (the Will Lapse sweep): skips scope-Off rights, coded and counted.** W3 and W5 now refuse Off; the sweep must not act on a right whose resolved `renewalScope` is OFF (it reads the same helper), and counts the skip with a code.
3. **405's review: the zone reaches `FromIntent` only from `PlanExecutor.OfficeZoneOf`, never from a payload.** The only trusted source is the engine's resolution from release data; a zone taken from a request body would let a caller choose the lapse date's day.

## Review fixes (uac-r2 review of 064h: F3, K4, K2)

- **F3: the zone guard missed a collection-initializer write.** A W5 mutant `new Entity(...) { Attributes = { { OfficeZoneColumn, null } } }` passed every ArchTest. `IpRenewalOfficeZoneColumnGuardTests.Written` now also matches a collection-initializer pair (a pair opened by `{ {` or `, {`, so a plain list `new[] { col, other }` and `new ColumnSet(col, ...)` do not fire) and, in the same family of holes, `.SetAttributeValue(col, v)` (with or without a type argument). Must-fire controls: the initializer pair with the bare constant, the qualified constant, the multi-line literal pair, `new AttributeCollection { { ... } }`, and `SetAttributeValue` (5 new, 12 problems in all, 8 W5-write ones). Must-not-fire: W3 writing in both new forms; W5 reading, a list of names and a `ColumnSet`. The real tree stays clean.
- **K4: one zone check.** See section 1 ("One zone check").
- **K2: the wording about Abandoned rows** corrected in "Live steps pending" 3 and 2 above, and an Abandoned case added next to the recorded-row case in both the rules unit tests and the W3 integration tests (an Abandoned row with no zone stays with none; nothing is written).

## Live steps pending (nothing here was applied)

1. **Create the column.** Run `scripts/Set-IpRenewalSchema.ps1 -Apply` on DEV, or import SpaarkeMaster with the solution version bumped. The unpacked source has the attribute, but the solution version was NOT bumped here, so the bump and the live import are still to do.
2. **Field security on `sprk_officetimezone`** (so a native edit cannot set it): add to DEF-40 / 064c's field-security list, next to the three instruction columns, `sprk_decisionactor` and `sprk_outcome`. Until then any IP user with Write on the table can edit it natively; W3 restores a natively edited zone on an undecided row at the engine's next send. On a decided, recorded or Abandoned row a native edit stands (W5 judges the lapse date on it with whatever zone it holds). Known limit under #4395 / DEF-40.
   **Binding condition (uac-r2 review of 064h): before the rules engine's 405a caller goes live on dev, field security is applied to the DEF-40 list below.** It is a live step and needs the owner's go; nothing was applied here. The list (real logical names), also written into DEF-40 in `defer-issues.md`:
   - `sprk_ipright.sprk_lifecycle` (the derived status; the Closed-right backstop in W3 reads it as the application, and a native edit would move it);
   - `sprk_iprenewal.sprk_officetimezone`, `sprk_iprenewal.sprk_graceperiodend` and `sprk_iprenewal.sprk_duedate` (the zone, the grace end and the due date: the office-local lapse date W5 judges is the grace end read in the zone);
   - `sprk_event.sprk_intentkey` (the engine's claim key on its Tasks).
3. **Back-fill:** nothing to run. An OPEN row is filled in by the engine's next send. A recorded or Abandoned row is history: W3 never rewrites it for a zone. This corrects the earlier wording ("closed rows are never judged"): W5 DOES judge the lapse date on an Abandoned row (a decision there can still move on the lapse date), so an Abandoned row with a null zone, written before the column existed or from a release with no calendar, **never closes on its lapse date** (W5's no-zone path: it never closes, and counts `ip_renewal.lapse_date_no_zone`). That is the intended fail-safe, not a defect; a row that needs a zone gets it by a person with the DEF-40 write path or a one-off repair, not by W3. Paid rows are recorded and have no lapse date left to decide.

## Noticed, not fixed

- `content/docketing/golden/facts/*.json` are contract 1.3.0 fixtures; they were not touched (rules-engine content).
