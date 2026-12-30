# Task 062 notes: "on behalf of" column on the run row

FR-24a, FR-15. Column name agreed with mcp-r2 on 2026-12-08 (POML constraint; recorded in `decisions.md#reuse`). Owner's go 2026-12-10 ("Yes start them"). Branch `task/consolidation-062`, cut from the project work branch at `a8dc369520` (contains 030, 061 and 031). No push, no PR in this session: mcp-r2 gets the PR number when it opens, and the notice is logged in `coordination/coordination-map.md` then (FR-29). Nothing was run against Dataverse or Azure.

## What changed

| Area | Change |
|---|---|
| Schema (solution only) | `sprk_playbookrun/Entity.xml`: new lookup `sprk_onbehalfofuser`, display "On Behalf Of User", RequiredLevel `none`, IntroducedVersion 1.3.8.0 (the solution's current version; no version bump here), modelled on `sprk_triggeredby`. `Other/Relationships/SystemUser.xml`: its 1:N relationship (CascadeDelete RemoveLink: a run row is an audit row). **Renamed after uac-r2's review** to `sprk_systemuser_playbookrun_onbehalfofuser`, the name the script created on DEV (see "Fixed after the review"); listed in `Other/Relationships.xml` too. |
| Schema script | `scripts/dataverse/Add-PlaybookRunColumns.ps1`: one entry in `$Lookups` (target `systemuser`). The create loop (idempotent: an existing Lookup is skipped, another type stops the script), the `-WhatIf` listing and the post-publish verify all walk `$Lookups`, so the column is in all three. Parses clean (PowerShell parser). **Not run.** |
| Record | `PlaybookRunRecord.OnBehalfOf` (`Guid?`, init-only, optional). |
| Writer | `PlaybookRunRecordStore.WriteRunAsync` writes `sprk_onbehalfofuser` only when `EffectiveOnBehalfOf(run)` has a value. Still the only writer; `TryWriteRunAsync` is unchanged and still never throws. |
| Person-run producers | `PlaybookOrchestrationService.BuildRunRecord` (engine) and `DetachedPlaybookRunner.WriteBindingRunRecordAsync` (detached coded run) set `OnBehalfOf` to the same verified user as `TriggeredBy`. |
| Read seam | `PersonReaderColumns` = `[sprk_triggeredby, sprk_onbehalfofuser]`. Every read now selects the column; `DecideReadAsync` grants `OnBehalfOf` when the caller's oid is the on-behalf-of user's. |
| Run arguments (061) | `RunArgumentNames.IsReserved` also refuses any name containing `onBehalfOf` (so `sprk_onbehalfofuser` too; before, only a leading `onBehalfOf` and the listed names were reserved). |

## Design

### Value: only server code, from a verified source

- `PlaybookRunRecord` is built only by server code. The two producers above take the user from `context.UserId` (engine: the authenticated caller resolved by `PlaybookAuthorizationFilter`, the same value that feeds `sprk_triggeredby`) and `target.SystemUserId` (detached: WhoAmI over the caller's token).
- **Person-run invariant, in the writer.** `EffectiveOnBehalfOf`: for `TriggerSource = Person` the written value is always `TriggeredBy`, whatever `OnBehalfOf` says; for any other source it is `OnBehalfOf`. So "nothing new opens for a person's run" is true by construction, not by the producers' care. An empty Guid writes nothing.
- **The internal way for tasks 063 and 064**: set `PlaybookRunRecord.OnBehalfOf` on a non-person record (a schedule's owner, an intake requester). Neither producer is wired here. They will need to carry the value from their request type to `BuildRunRecord` (today `PlaybookRunRequest` and `PlaybookRunContext` have no such member, on purpose); that edit belongs to those tasks, with their own tests. `RunIdentity.OnBehalfOf` (061's `DurableStepContext.Identity`) is the contract-side twin of this value.
- **No request path can set it.** Evidence:
  - No REST body, MCP tool input, `PlaybookRunRequest` or `PlaybookRunContext` has an on-behalf-of member (reflection test: only `PlaybookRunRecord` and 061's server-built `RunIdentity` do).
  - Source guard: exactly two files set `OnBehalfOf =` (the two producers, from the verified user); only `PlaybookRunRecordStore.cs` names the column (and, since uac-r2's review, `RecordTableRules.cs`, which names it only to refuse it to every generic writer).
  - A parameter or run argument named `sprk_onbehalfofuser`, `onBehalfOf`, `onBehalfOfUserId`, any letter case, or `run.onBehalfOf` is refused by the global allow-list (`PlaybookParameterPolicy`) and is a reserved run-argument name (061's refusal mechanism, tightened here). Through MCP, `spaarke_run_playbook` with that parameter starts nothing and writes no row.
  - Run arguments only reach `sprk_inputcontextjson` (references and small values), never a column.
  - The escalation trigger "a caller-reachable path could set the column" did **not** fire.

### Reads: what the seam opens, and for whom

Rule from 031, read carefully (`DecideReadAsync` order: starter, **person reader columns**, admin, subject reader for unattended runs at Status scope):

| Run | On-behalf-of user | Effect of 062 |
|---|---|---|
| Person run | equals the starter (the writer forces it) | Nothing new: the starter matches first. When a non-starter calls, the loop sees the same user id as the starter and **skips the extra user lookup**. A third user, or a document reader, still gets the unknown-run answer. |
| Future non-person run (064, 063) with an on-behalf-of user | a person who did not start it | That person reads it **as a starter**: `PlaybookRunReadGrant.OnBehalfOf`, accepted for Status, and for `StarterOrAdmin` (the REST detail, the MCP results link) because 031's runner modes accept `OnBehalfOf` there. No document or record access check is made for them; the grant is the column. |
| Any run with no value, or a dangling reference | none | Reads as before (the lookup finds no oid; falls to admin and subject-reader steps). |

- **Cancel stays starter-only.** 031 does **not** treat `PersonReaderColumns` as cancel-capable: `RunReadMode.StarterOnly` "accepts nobody else", and the coded fallback compares `StartedByOid`. A test pins it: the on-behalf-of person reads a running run and `CancelAsCallerAsync` returns null.
- **Who can read a Person run after 062**: its starter and administrators only. The stop condition (the seam lets someone other than the run's own person or an admin read a Person run) did **not** fire; a test writes a person's run through the store with a third user named on-behalf-of, and that user, a stranger and a document reader all get the unknown-run answer.
- The column is **selected** by every owner read but **not projected** into `StoredPlaybookRun` / `StoredCodedRun` or any response: no REST body or MCP result carries the on-behalf-of user, so no identity is exposed. (The POML says "project it in the reads"; the seam needs the column in the row read, which it has. No consumer needs it on the DTOs; a later task can add it if one does.)

### Missing column, and the deploy order (plain answer)

**Yes: the same prerequisite as 030. The column must exist on an environment before a BFF build containing this change reaches it.**

- 030's `sprk_triggersource` is written on every row and selected on every read. 062's column is selected by **every** owner read (through `PersonReaderColumns` / `ReadColumns`), and written on **every person-started run** (engine and detached).
- On an environment without `sprk_onbehalfofuser`: a person run's row write fails (caught by the fail-safe: the run completes, no row is written, `playbook_run_persist_failed` is logged), and the owner reads that select the column fail (starter reads included), so run status, detail and results answer as for a read failure. Runs themselves keep working.
- There was no cheap way to tolerate a missing column: a retry that drops the column on a write or read fault would hide real failures and double the Dataverse calls on a fault path. Not done; the prerequisite stands.
- **Practical effect**: `Add-PlaybookRunColumns.ps1` creates both `sprk_triggersource` (030) and `sprk_onbehalfofuser` (062) in one run. If the owner has not run the script on an environment yet, one run covers both and adds no extra step. **If an environment already ran the script at 030's version, it needs a re-run (it is idempotent) before this BFF build.** **Update 2026-12-10:** the column now exists on DEV (the script was run with the owner's go; see "Not verified").
- A row written before the column existed, or by a run that has none, simply has no value and reads as before.

### Logs and identity

- Logs carry identifiers only: `TryWriteRunAsync` logs outcome code, operation, run id, kind, source, error type and elapsed time. A test asserts the failure log contains neither the on-behalf-of user's id nor the caller's user id.
- The column carries no token and authorizes nothing beyond FR-15 reads of this one row (ADR-028; D5 is intake's).

## Placement Justification (`.claude/constraints/bff-extensions.md`)

No new surface. The change extends the existing run-record writer (`PlaybookRunRecordStore`), its record type, the existing person-run producers, and 061's reserved-name check. No new endpoint, interface, DI registration, package, host, options class or background service. Solution XML and one script entry only.

## Publish size (NFR-01, `.claude/constraints/azure-deployment.md`)

Same method as task 030: `dotnet publish -c Release ... -p:NuGetAudit=false` from two fresh trees (`git archive HEAD` of `src/server` plus `Directory.Build.props`, `global.json`, `config/secure-record-owner-role.json`; the "after" tree overlays this task's 4 `src` files), framework-dependent linux-x64, PDBs included, `Compress-Archive -CompressionLevel Optimal` both sides. Trees removed after measuring.

| Side | Files | Compressed | `Sprk.Bff.Api.dll` |
|---|---|---|---|
| Before (HEAD `a8dc369520`) | 185 | 42.315 MB (44,370,429 bytes) | 32,045,568 bytes |
| After | 185 | 42.315 MB (44,370,718 bytes) | 32,046,592 bytes |
| Delta | 0 | **+0.000 MB (+289 bytes)** | +1,024 bytes |

42.32 MB against the 60 MB ceiling: pass; delta far below the +5 MB escalation.

## Tests

New: `tests/integration/data-mutation/PlaybookRuns/PlaybookRunOnBehalfOfTests.cs` (compiled into `Sprk.Bff.Api.Tests`): **26 cases, all pass.**

| Contract | Tests |
|---|---|
| A person run writes the caller (to the new column and to `sprk_triggeredby`) | engine person run (start and final writes); detached coded run |
| No value writes no lookup, the row still writes | `NoOnBehalfOf_WritesNoLookup_AndTheRowWrites`; the scheduled run (no producer wired) writes none |
| Internal way for server code | a non-person record carries the value its producer passes; `sprk_triggeredby` stays empty |
| A failed write never fails the run | engine person run with throwing and hanging stores (same events and outcome as the unwritten baseline; log has the outcome code and no user id); `TryWriteRunAsync` returns false and logs no on-behalf-of id |
| No request path can set it | allow-list and reserved-name refusal (5 spellings); MCP `spaarke_run_playbook` with the parameter starts nothing and writes no row; reflection guard (no request/body/tool-input type has the member); source guard (set sites and column references) |
| Read seam | `PersonReaderColumns` order; on-behalf-of person reads status (REST, MCP), detail and results; needs no access check; a stranger and a document reader unchanged; cancel refused; a person run opens nothing new; no extra lookup for the starter; no value and dangling reference read as before |
| Schema | Entity.xml column, RequiredLevel none, display name, no `sprk_onbehalfof`; the relationship; the script entry and its three loops |

Beyond the POML's named cases (one-line reasons): the Person-run invariant (the writer forces the starter; protects "nothing new opens"); the dangling reference (a deleted user must not break reads); cancel starter-only (the task asked to confirm it); the reflection and source guards (they are how "no request path" is proved rather than asserted).

**Seeding proof.** With `PersonReaderColumns` temporarily reverted to the starter only, 4 of the 26 failed (the seam, the read, the no-access-check read, and cancel's read); restored, all pass.

Existing test changed: `PlaybookRunReadAccessTests.OnBehalfOfSeam_*` (031's pin "no on-behalf-of column is read yet") now pins the two columns.

| Check | Result |
|---|---|
| `dotnet build` BFF, `Sprk.Bff.Api.Tests`, `Spaarke.ArchTests` (`-p:NuGetAudit=false`) | 0 errors |
| `Sprk.Bff.Api.Tests`, filter `PlaybookRun`, `RunPlaybookTool`, `GetPlaybookRun`, `PlaybookRunReadAccess`, `DetachedPlaybook`, `PlaybookOrchestration`, `Issue3178`, `Issue3615`, plus `RunArguments`, `PlaybookParameterPolicy`, `DetachedBinding` | **711 passed**, 1 skipped (pre-existing), 0 failed |
| `PlaybookRunOnBehalfOfTests`, `PlaybookRunReadAccessTests`, `PlaybookRunEveryKindTests` together (after the final whitespace fix) | 82 passed, 0 failed |
| `tests/Spaarke.ArchTests` (full, 8 m 56 s) | **3,324 passed**, 0 failed, 0 skipped |
| `dotnet format whitespace ... --verify-no-changes` over the 6 changed `.cs` files | exit 0 (the new test file was converted to CRLF to satisfy the repo's end-of-line rule) |

## Deviations

1. **`SystemUser.xml` edited** (not in the POML's file list): a lookup in the solution has its relationship there (`sprk_triggeredby` does); without it the solution XML would not show the relationship the script creates.
2. **`RunArguments.cs` edited** (061's file; not listed): the reserved-name check missed `sprk_onbehalfofuser`. One added condition. 061's tests still pass.
3. **`PlaybookOrchestrationService.cs` edited** (not listed): the engine's person-run builder is the REST/MCP person path; the POML named only the detached runner.
4. **Not projected onto the read DTOs** (see Reads).
5. **Writer forces the starter on a person's run** (design above): stricter than "set it to the caller".
6. **No change to `PlaybookRunRequest`, `PlaybookRunContext` or the scheduler/intake producers**, on purpose.
7. `IntroducedVersion` 1.3.8.0 (the solution's current version), as 030 did; no solution version bump.

## Not verified

- No Dataverse or Azure call was made from this task's sessions. **Update 2026-12-10:** the column now exists on DEV: `Add-PlaybookRunColumns.ps1` was run there on 2026-12-10 with the owner's go, and the metadata read back as a lookup to `systemuser`, RequiredLevel None. The script created the relationship `sprk_systemuser_playbookrun_onbehalfofuser` with auditing off; the solution XML now says the same (see "Fixed after the review"). No other environment has it.
- The XML was checked by tests that read it, not by importing the solution.
- The whole `Sprk.Bff.Api.Tests` project was not run (the named filters were).

## Known limits (uac-r2 review, 2026-12-10)

uac-r2's access review of PR #4096 found the decision and the writer clean. It asked for the fixes below and recorded these limits. Neither is fixed here.

- **K-a: a disabled user keeps reading.** A user disabled in Dataverse but still allowed by Entra keeps reading a run they are named on, the same as a starter does today: `DecideReadAsync` matches the lookup's `azureactivedirectoryobjectid` to the token oid and does not read `isdisabled`.
- **K-b: the on-behalf-of lookup is not bounded or caught.** The second user lookup in `DecideReadAsync` (the `ReadTriggeredByOidAsync(reader, ...)` call in the `PersonReaderColumns` loop, `PlaybookRunRecordStore.cs` ~:660) has no budget and no catch, so a slow or failing read there is the read's fault, not a refusal. It cannot fire until 063 or 064 write the column on a non-person run (a person run's value equals the starter, and the loop skips it). Fix it in 063 or 064, where a fault counts as `None`.

## Binding for 063 and 064 (uac-r2, 2026-12-10)

The same text is a `<constraint source="uac-r2, 2026-12-10">` in `tasks/063-*.poml` and `tasks/064-*.poml`.

- **Source.** The value comes only from a server-recorded principal: the request's server-stamped requester (063, intake), or the schedule owner read app-only at the tick (064). Never from request JSON, run arguments, input context, or a `RunIdentity` built from a request.
- **Who.** It must be an enabled, interactive person: no application user, not disabled. If the owner is a team, write nothing.
- **Scope.** Full scope only if that person can read the run's subject and documents, checked at start; otherwise status only. For 064, report who can reassign a schedule row.
- **Trigger source.** Set `TriggerSource` explicitly to a non-Person value.
- **Producer guard.** Move the producer guard to ArchTests, matching `\bOnBehalfOf\s*=(?!=)` anywhere plus positional `RunIdentity` construction, and pin the exact producer list.
- **Tests.** Spoofed input, an application user, a disabled user, a team owner.
- **Review.** Each of 063 and 064 goes to uac-r2 before merge.

## Fixed after the review (uac-r2, 2026-12-10)

- **Relationship name (schema).** On DEV the script created `sprk_systemuser_playbookrun_onbehalfofuser` (its formula: `sprk_{referenced}_{referencing}_{lookup}`, table names without `sprk_`), with auditing off; the XML said `sprk_systemuser_sprk_playbookrun_onbehalfofuser` and `IsAuditEnabled` 1, so an import would add a second relationship or fail. The XML now matches what the script creates, and the script is unchanged:
  - `SystemUser.xml`: `sprk_systemuser_playbookrun_onbehalfofuser`, the same block shape as the script's other lookups (`sprk_analysisaction_playbookrun_analysisactionid`). The script names no navigation property, so Dataverse's defaults apply: referencing `sprk_onbehalfofuser`, referenced `sprk_systemuser_playbookrun_onbehalfofuser`. No relationship description (the script sets none). Moved to its sorted place. `Other/Relationships.xml` lists it (062 had missed this).
  - `Entity.xml`: `IsAuditEnabled` 0 and the script's description, as DEV has them. Turning auditing on would be a change on DEV and in the XML together; not done here.
  - `sprk_triggeredby`'s relationship (`sprk_systemuser_sprk_playbookrun_triggeredby`) predates the script, which only makes it optional, so it is not the model; the script's own lookups are.
  - The schema test now computes the expected name from the script's `$Lookups` entry with the script's formula, pins the formula text, checks there is exactly one relationship on the column, its navigation properties, the audit flag and the description, and that `Relationships.xml` lists it.
- **Node writes to the run row.** `sprk_playbookrun` had no `RecordTableRules` entry, so an app-only Update Record node or output mapping of a System run could write `sprk_onbehalfofuser` or `sprk_triggeredby` and hand the run's full output to any user. The table is now registered with `WriterOnlyColumns = { sprk_triggeredby, sprk_onbehalfofuser }` (the 165d / DEF-061 rule kind, asked from `InheritedAccessPermission.RefuseAppOnlyWrite` for every identity, code `record_update.changed_only_by_its_writer.column`), as `Child`, with `GenericCreateOnlyRefused` (a run row was `table_unsupported` before; it stays uncreatable through the generic create and the chat create tool, which now has its own wording) and in `RecordCreationService.NotCreatedHereTables` (Repair and the repair pass do not touch it). `PlaybookRunRecordStore` writes through `IGenericEntityService`, which asks no refusal, so its writes are unchanged. New tests: `PlaybookRunDecisionColumnsWriterOnlyTests` (first named `PlaybookRunPersonColumnsWriterOnlyTests`; renamed when the set grew, below).
  - **Other decision inputs: resolved, added at uac-r2's direction, 2026-12-10.** `DecideReadAsync` also reads `sprk_triggersource`, `sprk_inputcontextjson` and the regarding pair (`sprk_regardingentitytype`, `sprk_regardingrecordid`). uac-r2: flipping the trigger source from Person to System moves a person's run into the unattended branch, and re-pointing the input context or the regarding pair picks whose document or record access reaches the status. All four are now in the same `WriterOnlyColumns` set, so it holds exactly the six columns `DecideReadAsync` reads from a row (`ReadAccessColumns`); a test pins that equality, so a new decision input cannot be left writable. Types, from the store: the trigger source is a local choice written as an `OptionSetValue` (100000000+); the input context is JSON text; the regarding pair is two text columns (the id as a `D` string).
    - No other writer: outside `PlaybookRunRecordStore`, nothing in `src/` writes any of the four columns on `sprk_playbookrun`. `DetachedPlaybookRunner`, `PlaybookOrchestrationService` and `PlaybookRunEndpoints` only pass the arguments and document ids into `PlaybookRunRecord`, which the store writes; `RunInputContext` serialises for the store. The other hits are the same names on other tables (the ADR-024 regarding pair of communications, events, todos, invoices, external projects), which the rule does not touch (it is per table), and the intake run store writes `sprk_processingjob`, not the run row.
- **Ledger and comments.** The three run-route reasons and the `GetOwnedRunAsync` seam reason in `RouteAuthorizationGuardTests.Ledger.cs`, and the two MCP reasons in `RouteAuthorizationGuardTests.Mcp.Playbooks.cs` (mcp-r2 agreed they follow the code), name the `sprk_onbehalfofuser` person (full scope, never cancel). The citations now point at the current lines (`DecideReadAsync` at `PlaybookRunRecordStore.cs:634`; the document and record checks at :771 and :784; `ReadOwnedStoredRunAsync` at `PlaybookOrchestrationService.cs:695`). Doc comments that said "starter and administrators only" now include the on-behalf-of person (store, engine, runner, `IPlaybookRunAi`).

Review-fix checks (2026-12-10, final code; nothing run against Dataverse or Azure):

| Check | Result |
|---|---|
| `PlaybookRunPersonColumnsWriterOnlyTests` (new, first fix) | **32 passed**: the refusal in 8 key forms x 3 identities; must-fire for the Update Record node (set, clear, lookup bind) and the output mapping (reference, string, clear), each column; must-not-fire (an ordinary column, other tables); the store's own write lands both columns; the registry entry; Repair skips the table |
| Seeding proof (by hand, first fix) | `WriterOnlyColumns` of the entry replaced by a dummy column: **27 of 32 red** (the 5 green are the must-not-fire, the store control and Repair); restored, all pass |
| `Sprk.Bff.Api.Tests`, filters `PlaybookRunOnBehalfOf`, `PlaybookRunReadAccess`, `PlaybookRun`, `RecordTableRules`, `UpdateRecord`, `DataverseUpdate`, `RunArgument(s)`, `WriterOnly`, `RecordRepair`, `DataverseCreateRecord`, `DetachedPlaybook`, `PlaybookOrchestration`, `GetPlaybookRun`, `Issue3178`, `RecordCreationService`, `WriterBuilderOwnershipParity` | **2,378 passed**, 1 skipped (the widget resource, pre-existing), 0 failed |
| Wider sweep (`RunPlaybookTool`, `Mcp.Playbooks`, `FieldMapping`, `ChildRecord`, `InheritedAccessPermission`, `ChatServerWrittenTable`, `SecureChildOwnershipAiTool`, `BulkRecordWriter`, `RecordInvariant`) | **2,384 passed**, 1 skipped (same), 0 failed |
| `tests/Spaarke.ArchTests` (full, 5 m 26 s) | **3,324 passed**, 0 failed. No ArchTest guard needed a change for the registration: the registry-create census does not count the store's upsert as a generic create, and the writer-only and registry guards accept the entry |
| `dotnet format whitespace --folder --verify-no-changes` on the 14 changed `.cs` files | exit 0 |
| XML parse (`Entity.xml`, `Relationships.xml`, `SystemUser.xml`, both POMLs) | parse |

Decision-columns follow-up (uac-r2's direction, 2026-12-10; nothing run against Dataverse or Azure):

| Check | Result |
|---|---|
| `PlaybookRunDecisionColumnsWriterOnlyTests` (renamed, extended) | **83 passed**: each of the six columns in 4 key forms (plain, case and spaces, `@odata.bind`, `_{column}_value`) refused for 3 identities, through the Update Record node (a value of the column's type, and a clear) and through the output mapping (typed, text and a clear: an `OptionSetValue` and an int for the trigger source); the lookup bind of either person column; a mixed node payload refused whole; must-not-fire (an ordinary column, the names on other tables); the logical names and the System option value; the set equals `ReadAccessColumns`; the store still writes all six (a person run and a Schedule run); the registry entry; Repair skips the table |
| Seeding proof (by hand) | the four new columns removed from the entry: **51 of 83 red** (the 48 new must-fire cases, the registry entry, the set-equals-decision pin and the mixed payload); restored, all pass |
| `Sprk.Bff.Api.Tests`, the same filters as above | **2,429 passed** (the 2,378 above plus the 51 new cases), 1 skipped (the same widget resource), 0 failed |
| Wider sweep (the same filters as above) | **2,384 passed**, 1 skipped (same), 0 failed |
| `tests/Spaarke.ArchTests` (full) | **3,324 passed**, 0 failed (4 m 52 s); no guard needed a change |
| `dotnet format whitespace --folder --verify-no-changes` on the 3 changed `.cs` files | exit 0 |

## Tell the other projects

- **mcp-r2**: the column name agreed on 2026-12-08 is in `Entity.xml` and the script exactly as `sprk_onbehalfofuser`; PR number to follow when it opens. The on-behalf-of person reads a run's status, detail and results as a starter does, and cannot cancel. No MCP tool schema, description or fingerprint changed. Deploy order: column first, then BFF (see above).
- **uac-r2**: no role or privilege change. End users still hold no privilege on `sprk_playbookrun`; the rule is in the BFF's app-only read. Their review (2026-12-10) is answered in "Fixed after the review". Their open question, whether the other decision inputs (input context, regarding pair, trigger source) join the writer-only set, is resolved: added at uac-r2's direction, 2026-12-10.
- Tasks 063 and 064 (this project): set `PlaybookRunRecord.OnBehalfOf` from your verified source on a non-person record, and carry it from your request type to `BuildRunRecord`.
