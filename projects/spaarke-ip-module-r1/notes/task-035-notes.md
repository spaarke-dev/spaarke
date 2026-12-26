# Task 035 notes: inherited vs local fields, family propagation with Confirm, party rows (FR-13, FR-20, DEF-6)

Branch `ip-r1/task-035` (cut from 49da173069). Rigor FULL. Nothing was pushed, deployed or written to Dataverse. Rework: none task 035.

## What was built

| Part | Where | What |
|---|---|---|
| Ownership core (pure) | `Services/Ip/IpFieldOwnership.cs` | Parse/format the list of local fields, `DecidePush` (inherited written, local kept + Confirm item, confirmed local written and flipped to inherited), `LocalMarksFor` (what an edit adds to the same write), `PlanParties` (pure planner for the family's inventor links and ownership rows). No I/O, no caller: onboarding (#4043) can call it as it is. |
| Column | `scripts/Set-IpFieldOwnershipSchema.ps1` | Adds `sprk_ipright.sprk_localfields` (Text 4000, optional). Dry run by default, `-Apply`, `-Verify`. NOT applied. |
| Push (preview) | `FieldMappingPushFamily.PreviewAsync` + `FieldMappingPushLocalFields.SplitPreview` | A local field is not a change; it is a Confirm item (`confirmItems`: record, name, column, old, new, token). Only for a table that tracks local fields (the right). |
| Push (apply) | `FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync` + `FieldMappingPushLocalFields.GateAsync` | Reads the right's list and the current values as the caller, asks `DecidePush`, drops the kept keys, writes a confirmed field and the shortened list in the same PATCH. A right that cannot be checked is not written (fail closed). |
| Contract | `PushFieldMappingsRequest.ConfirmedOverwrites`, `PushFieldMappingsResponse.ConfirmItems` | Additive optional members (task 040 precedent). No existing member changed; every other consumer is untouched, so the POML escalation trigger did not fire. |
| Edit marks local | `ChildRecordEndpoints.UpdateAsync` -> `IpEditMarksAsync` -> `OwnedChildWrite.RefileAsync(serverMarks)` | An edit of a right adds the edited columns to its list (read as the caller); an edit of an inventor link or ownership row clears `sprk_inheritedfromfamily`. Same write. The marks are returned apart from the caller's item and joined to the write after the core's refusals (uac-r2 review F1, below). |
| DEF-6 locks | `RecordTableRules.Ip.cs` | On `sprk_ipinventorlink` and `sprk_ipownership`: the target, the order, the share, the owner, the period and `sprk_inheritedfromfamily` are fixed after create. On the right: `sprk_localfields` is writer-only and mapping-protected. |
| DEF-6 typed change | `Services/Ip/IpPartyChange.cs`, route `PATCH /api/ip/{table}/{id}/party` | Reads the row as the caller, runs `IpPartyRules.CheckAsync` (which runs `CheckInventorOrders` over the right's links, this row in place of its stored form) on the row as it will be, version-conditional PATCH, clears the inherited flag. No-op writes nothing. |
| DEF-6 create | `IpRuleRow.PartySiblings`, `IpPartyRules.CheckCore` | A single create now sees the right's or family's links (as the caller): a duplicate order is refused; an unreadable list is `Undecided` (500), never "no siblings". A row with no reader (onboarding, unit tests) keeps the pure behaviour. |
| Small shared change | `OwnedChildWrite.WithColumnsSet` | Both overloads take a `bool` (the inherited flag). |

## Storage decision (decisions.md row added)

ONE text column on the right, not a flag per copied field (about sixty columns, and a schema change for every field added to a mapping). A field not on the list is inherited, so a wizard-created right starts blank and nothing is written at create. Party rows keep the flag task 014 already made (`sprk_inheritedfromfamily`). Which fields a mapping copies stays the admin's profile (task 034); this task decides only that every copied field is inherited until a user edits it.

## Deviations from the POML

1. **No `UpdateRecordFamily` / party executor.** The POML's outputs name only the three files plus the push files and `RecordTableRules.Ip.cs`. The party half of the criterion ("a divisional with fewer local inventors keeps its list") is met by the pure planner `IpFieldOwnership.PlanParties` and its tests; nothing yet WRITES party rows to the rights (it would be a new caller-side bulk writer; the wave rule says stop if an app-only write seems needed, and a caller-side one is rules-engine / task 037 work). See deferred item D1.
2. **"Inventor tables" in the DEF-6 criterion.** `sprk_ipinventor` (the person) has no family or right column, so only the inventor link and ownership tables are locked. The person row keeps its pre-write rule only.
3. **The typed change never moves a row** (`sprk_familyid` / `sprk_rightid` are not changeable): a row for another right or family is deleted and created again, so the family stamp never has to follow it. If the owner wants a move, it is the key-field change's reparent machinery.
4. **Edit hook in `ChildRecordEndpoints.UpdateAsync`**, not in `RecordTableRules`: the registry has no per-table update hook and the owner rejected a second update pipeline (E1, option A3). The hook is one call, gated by `IpFieldOwnership.TracksEdits` (three tables).
5. TASK-INDEX.md and current-task.md were not edited (wave rule); the POML status is set.

## Behaviour for consumers outside IP

Unchanged. `confirmItems` is null for every table but the right; `confirmedOverwrites` is ignored for them; the apply gate runs only when `IpFieldOwnership.TracksLocalFields(targetEntity)`. The existing push suites (preview, apply, authorization, typed writers, email documents, secure and restricted sources) pass without a change to a test; the only edit to an existing test file is one extra property on the scripted Dataverse fixture.

## E1 consequences the owner should know

- Locking the party rules' columns means a generic update of an inventor's order or an owner's share is now refused (`record_update.fixed_after_create`); the IP forms and wizards (tasks 036, 040) must use `PATCH /api/ip/{table}/{id}/party`. No client calls those columns today (grep of `src/`).
- A native model-driven form save bypasses the BFF entirely (DEF-15): it neither runs the party rules nor marks local. Same limit as every IP E1 lock.

## Schema change (not applied)

```
pwsh scripts/Set-IpFieldOwnershipSchema.ps1            # dry run
pwsh scripts/Set-IpFieldOwnershipSchema.ps1 -Apply     # needs the owner's OK in chat
pwsh scripts/Set-IpFieldOwnershipSchema.ps1 -Verify
```

Adds `sprk_ipright.sprk_localfields` (Text 4000, optional, not required) to SpaarkeMaster. Deploy order: the column ships to each environment before or with the BFF build (the push reads it on every right; the update hook reads it on every edit of a right). Until it exists in an environment, an edit of a right there fails closed (the read of the list fails) and a push into rights there fails each right closed: do not merge this branch to an environment before the column. Task 046 syncs the unpacked source (and `docs/data-model/sprk_ipright.md` already lists the column as not yet created).

## Placement Justification (CLAUDE.md §10, bff-extensions.md)

BFF placement: no new endpoint family, service, DI registration, package or background work. One new route in the existing `/api/ip` group (`PATCH .../party`, a static typed operation like `IpKeyFieldChange`); the rest extends existing files. AI `PublicContracts` facade: not touched.

## Component justification (CLAUDE.md §11)

- **`IpFieldOwnership`**: existing = nothing decides inherited vs local (`FieldMappingPushFamily` writes every planned column; `IpPartyRules.EffectiveInventors` reads inheritance but does not decide propagation). Extension = it is the pure rule both the push and onboarding call, so it cannot live in the push helper. Cost of nothing: a family push silently overwrites a value a user edited on a right (FR-20).
- **`FieldMappingPushLocalFields`**: existing = `FieldMappingPushFamily` (preview) and the apply loop. Extension = the decision is shared by both, and `FieldMappingPushFamily` already carries the whole preview; a second class keeps the apply loop's hunk to one call. Cost of nothing: preview and apply could disagree about what is kept.
- **`IpPartyChange`**: see its remarks (the key-field change is a right's field table, stored read and rule list). Cost of nothing: a party row's order, share or period can be written to a value the rules refuse (DEF-6).
- **`sprk_localfields`**: existing = a flag per field (rejected: sixty columns). Cost of nothing: no record of which field is local, so no Confirm.

## Publish size (bff-extensions.md, method of task 020)

`dotnet publish -c Release` of `Sprk.Bff.Api` (`-p:NuGetAudit=false`), zipped with `Compress-Archive -CompressionLevel Optimal`. Fresh build of `origin/master` (`ede929d09a`, throwaway worktree `C:\wt\ip035m`, removed with `Remove-WorktreeSafe.ps1`): **42.238 MB**, 185 files. This branch: **42.346 MB**, 186 files. Delta **+0.108 MB**, including the earlier IP-branch tasks (task 034 measured +0.027 MB for itself against its merge base). No package change, no new dependency.

## Tests (ADR-038: stated contract and negatives; one-line justification for anything beyond)

| File | Tests | Covers |
|---|---|---|
| `tests/unit/domain/Ip/IpFieldOwnershipTests.cs` | 27 | the list, the push decision, edit marks, the party planner (incl. divisional keeps its list, orphans, ownership by role) |
| `tests/integration/data-mutation/Ip/IpPartyChangeTests.cs` | 42 | typed change (order duplicate, share, period, owner swap, shape, 404, 409, no-op), the lock (13 columns refused; 4 negative controls), the create-path sibling reader (refuse / admit / undecided / pure core) |
| `tests/integration/data-mutation/Ip/IpLocalEditMarkTests.cs` | 12 | the edit hook: right list, party flag, 404/403, unreadable list, list too long, other tables untouched |
| `tests/integration/contract/Api/FieldMappings/FieldMappingPushFamilyContractTests.IpLocalFields.cs` | 9 | preview Confirm item, equal local value, apply keeps local, confirm overwrites + shortens list, last field clears the list, stale token not honoured, wrong record/column/token, fail closed, list not mappable |

Beyond the stated contract (justification): the stale-token case (a value changed between the preview and the confirm must be asked again: "Confirm showing old and new values" would otherwise be a lie); the list-too-long case (a truncated list would silently lose a local mark).

Each new behaviour test was shown to fail before: with the gate, the preview split and the edit marks switched off, 17 of the 48 new push, edit-mark and ownership tests failed; with the party locks reverted and the sibling reader removed, 13 of 42 party-change tests failed (restored after each run).

## Verification

| Run | Result |
|---|---|
| New tests (4 files above) + the existing push suites | 27 + 42 + 12 + 9 new (90); `FieldMappingPushFamilyContractTests` 71/71 (62 existing, unchanged, + 9 new) |
| Chunk 1: `.Ip.`, FieldMapping, ChildRecord, RecordTableRule, RecordCreation | 2953 passed, 0 failed |
| Chunk 2: all `Integration.DataMutation` | 5058 passed, 0 failed |
| Chunk 3: every other `Contract`-named suite | 6177 passed, 7 skipped, 1 failed: `ChatMessageStreamingContractTests.SendMessage_ModelThrowsAfterTwoTokens_...` timed out (`TaskCanceledException`, 2 m 24 s) on a machine running five other agents; the same class passes alone, 7/7. Not in this change's area. |
| ArchTests, first full run | 3127 passed, 8 failed: the 3 known (ISS-039 seed, Core User linking ratchet, 022b; #3954) and 5 caused by this change (below) |
| ArchTests, the five guards after listing | 243/243 passed. With the 3 known unchanged, the full suite has only the 3 known failures |
| Build | `dotnet build` of the BFF and both test projects: 0 errors |

### Guard listings this change needed (each with its reason in the entry)

The new typed party change and its route tripped five guards; each is a listing with the reason, none is a waiver of a rule:

- `RouteAuthorizationGuardTests.Ledger.cs`: a `HandlerDecision` for `PATCH /api/ip/{table}/{id:guid}/party` (decision in the handler, as the caller, citing `IpPartyChange.cs` lines) and a sentence on the `Api/Ip/IpEndpoints.cs` governed file. The endpoint-file count is unchanged (a route in an existing file).
- `RecordOwnerAssignmentCensusTests.cs`: `IpPartyChange.cs` in `RunAsUserWritesThatFileNothing` (the right and family are fixed, so the PATCH files the row under nothing).
- `InvoiceFamilyFieldLockGuardTests.cs`: `IpPartyChange.ApplyAsync` in `CannotCarryALockedColumn` (no invoice-family table).
- `CoreRecordPairUpdateCheckGuardTests.cs`: `IpPartyChange.ApplyAsync` in `FixedPayloadWriters` (a typed change of columns every generic update refuses).
- `ExternalDocumentNarrowingGuardTests.cs`: `IpPartyChange::EntitySetByTable` and `::Fields` in the other-purpose lists (a write path, not an external-visibility map).

### Mutation proof (each new behaviour test fails without its change)

With the push gate, the preview split and the edit marks switched off: 17 of the 48 new push, edit-mark and ownership tests failed. With the party locks reverted and the sibling reader removed: 13 of the 42 party-change tests failed. Sources were restored from copies after each run and the restore checked with `git diff --stat`.

## Adversarial self-check (one pass, by the author; no reviewer agent could be started: the concurrent-agent limit was reached)

Attacked, with the result:
- a local value overwritten without a Confirm: only `DecidePush` writes a local column, and only when the token matches the values now; the apply and the preview both go through it. No path found.
- a failed or missing read treated as "nothing local": no reader, an unreadable list, a missing row and a query error all return `Gate.Failed` and the child is not written (tested). The edit hook returns the caller's own failure or a 404, never an empty list.
- the mapping rule reaching `sprk_localfields` or `sprk_inheritedfromfamily`: writer-only and fixed-after-create, and the push refuses a rule target per rule before the gate runs; the gate adds only the list column (tested).
- a token replayed onto another record or column: bound to record, column and both values (tested: three wrong confirmations change nothing).
- the generic update changing a locked party column, or a body naming a column twice or by bind key: the lock runs on the body shape, the mapper lower-cases and keys by column, and the hook marks every column the mapper returns (lookups included).
- other tables: the gate and the preview split run only when `TracksLocalFields` (the right); the hook only for the three tracked tables (tested, including `sprk_iprightlink`).
- the family stamp, ownership and status columns: nothing here writes them; the push payload gains only `sprk_localfields`; no `ReparentAsync` bypass.
- the sibling reader: excludes the row itself by id, treats a paged or failed answer as undecided (500), and is absent (pure) only where there is no caller.

Found and fixed: the new `MarkIpEditLocalAsync` had been inserted between `UpdateAsync` and its XML doc comment, so the doc block of the re-file core described the wrong method (F4); moved. Five ArchTests guards also failed on the new route and operation (listed above). No F1 or F2.

## Known limits (K-class)

- K1: the list is read, extended and written without a version check on the generic update; two edits of one right in the same instant can lose one mark. The window is the PATCH round trip.
- K2: a confirmation is bound to the old and new value by its token, not to the row version; an edit that lands between the apply's read and its PATCH is overwritten by the confirmed value (the person confirmed an overwrite of a local value).
- K3: a Confirm item for a lookup shows the id as the new value on an apply (the preview shows the name); the apply has no display read for the source's lookup.
- K4: a local row the caller cannot read is invisible to the order check (the set rule reads as the caller).
- K4: a lookup edited through a navigation property whose lower-cased name differs from the column's logical name would be recorded under the navigation name; every IP right lookup is single-target with equal names, so none is affected today.
- K4: the key-field, stage and link typed operations of tasks 021, 023 and 025 write their own columns and do not mark them local; none is a column a family profile copies.
- K4: two changes to two different rows of one right, checked at the same moment, can both pass the order rule (see "uac-r2 review fixes", item 3: documented, not closed).
- K4: the apply reads each right once (one query per child) to decide; a family has few rights, and the preview batches its reads.
- K4: a Confirm item is not shown for a field whose family value equals the right's (nothing to overwrite).

## Deferred items (not filed as issues, wave rule: owner / uac-r2 to file)

| # | Title | Failure scenario | Owner |
|---|---|---|---|
| D1 | Party-row propagation executor (`UpdateRecordFamily` writes) | The planner says what to do, but nothing writes the inventor links and ownership rows to the family's rights: a new applicant or assignment on the family is not carried to rights that still follow it. | rules engine R4 / task 037 commit (a caller-side executor over `IpFieldOwnership.PlanParties`; no app-only write) |
| D2 | Other writers do not mark local | NOT a lock or access bypass (each of these writers still obeys every column lock and Dataverse's own security, unchanged). The effect is data loss under FR-20: the chat update tool, the playbook update actions (`DataverseUpdateRecordHandler`, `UpdateRecordActionCore`, `DataverseUpdateHandler`), the batch writer and a native form save edit a right without adding to its list, so a later family push silently overwrites that edit. | uac-r2 + IP forms task (040): route each through `IpFieldOwnership.LocalMarksFor` and the one mechanism of the review fixes below (`OwnedChildWrite.RefileAsync(serverMarks)` / `WithServerMarks`), or enforce it in the one Dataverse writer |
| D3 | Purpose-aware push | Task 034's notes say "purpose-aware push is task 035"; the 035 POML has no such criterion, so a push still reads only the blank-purpose profile. | main session: decide the owner of purpose-aware push |
| D4 | Apply for a column on Dataverse before the BFF | `sprk_localfields` must exist in an environment before this build (see Schema change). | task 046 / release (same class as DEF-9) |
| D5 | Native form save and a Dataverse-side edit bypass the BFF | A party row's order or a right's field can be changed in the model-driven form without the rules or the local mark. | IP forms task + security roles (DEF-15 class) |

## Live change (2026-12-10, owner OK in the main session)

Applied in DEV (spaarkedev1): `sprk_ipright.sprk_localfields` (String 4000, optional) with `scripts/Set-IpFieldOwnershipSchema.ps1 -Apply`; `-Verify` PASS, including membership in SpaarkeMaster. Rollback: delete the column (no data yet). SpaarkeMaster source sync is task 046.

## uac-r2 review fixes (2026-12-10)

Review findings F1 and F3 plus five small items. Branch `ip-r1/task-035`, nothing pushed, no live Dataverse write, no deploy.

### F1 (fixed): the edit-marks-local hook refused every ordinary edit

**Bug.** `ChildRecordEndpoints.UpdateAsync` merged the server's marks into the caller's item BEFORE `OwnedChildWrite.RefileAsync`, and `RefileAsync` re-runs `RefuseFixedAfterCreateColumns` and `RefuseWriterOnlyColumns` on the item it is given. On a right the mark is `sprk_localfields` (writer-only), on an inventor link or ownership row `sprk_inheritedfromfamily` (fixed after create). So every ordinary edit of a right, an inventor link or an ownership row came back 400 `child_record.invalid_payload` (`record_update.changed_only_by_its_writer.column` / `record_update.fixed_after_create`). Task 035's own tests called the hook directly, never the route, so none saw it.

**Fix: one mechanism, built once.**

| Part | What |
|---|---|
| `IpFieldOwnership.IsServerMark(table, column, value)` | The CLOSED list of what the server may add that a caller may not set: a right's `sprk_localfields` as a non-empty list in the form `Format` writes that fits its column; a party row's `sprk_inheritedfromfamily` set to `false` (never `true`). Nothing else, on any table. Pure. |
| `OwnedChildWrite.WithServerMarks(table, item, marks)` | The ONE way the marks join a write: throws `ArgumentException` for any column or value `IsServerMark` does not list, else `WithColumnsSet`. A future path cannot use it to write another column; a new mark is added to `IsServerMark` with its must-fire test. |
| `OwnedChildWrite.RefileAsync(..., serverMarks)` | New optional last parameter. The shape and column refusals (fixed after create, writer-only table, writer-only columns) run on the CALLER's item; the marks are joined right after them, so they are in the PATCH the core sends (also inside `ReparentAsync` for an edit that clears a lookup of a right). Null or empty: unchanged behaviour for every other caller. |
| `ChildRecordEndpoints.IpEditMarksAsync` (was `MarkIpEditLocalAsync`) | Computes and RETURNS the marks (still read as the caller; unreadable list fails closed; a list that would not fit refuses the edit). `UpdateAsync` keeps them apart, passes them to `RefileAsync`, and for an update that is no re-file adds them with `WithServerMarks` to the item `PlainUpdateAsync` writes. |

A caller's own value for either column is still refused: the route's early column checks and the core's checks both read the caller's item alone, and the marks cannot reach them. A caller who names `sprk_localfields` or `sprk_inheritedfromfamily` is refused whether or not the server also has a mark for it (must-fire tests below).

**Component justification (CLAUDE.md §11).** Existing: `WithColumnsSet` (the setter for server-derived columns, already used for the invoice resolver fields) and `IpFieldOwnership.LocalMarksFor`. Extension: both are used as they are; the new surface is the allow-list around them (`IsServerMark`, `WithServerMarks`) and one optional parameter. Cost of doing nothing: every ordinary edit of a right, an inventor link or an ownership row is answered 400 (the bug).

### F3 (done): tests through the real route

`tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.IpEditMarks.cs` drives the REAL `ChildRecordEndpoints.UpdateAsync` (route checks, mapper, edit hook, re-file core, the caller's PATCH) over the existing scripted Dataverse and ownership directory of `SecureChildOwnershipAiToolTests` (the same harness the other child-record route tests use; two IP entity sets added to its table map). There is no hosted (`WebApplicationFactory`) test that writes through this route: the hosted IP contract tests stop at the auth refusals.

- a right (`sprk_name`), an inventor link (`sprk_asfiledname`, `sprk_remunerationnotes`) and an ownership row (`sprk_recordedatofficedate`): each 204, with the list (or the cleared flag) in the SAME single PATCH;
- a right whose list already names a field (the new name is added), a field already local (no list written), a party column the family does not set (flag left alone);
- must fire: a caller who sends `sprk_localfields`, or `sprk_inheritedfromfamily` (set or cleared), alone or beside an ordinary edit, is 403 with nothing written; an actual party rule column (`sprk_sortorder`, `sprk_sharepercent`, `sprk_fromdate`) is refused by the generic update with nothing written.

`tests/integration/data-mutation/Ip/IpServerMarksTests.cs` covers the mechanism itself: the closed list (truth table, over-long list, wrong table, wrong value), every mark `LocalMarksFor` computes is one the core accepts, `WithServerMarks` (adds, refuses anything else), the core with and without marks (an ordinary edit with marks is not refused; a caller who names either column is refused even when the server has a mark for it), and the re-file path (a clear of a lookup of a right runs inside `ReparentAsync` and the marks are in that one PATCH). `IpLocalEditMarkTests` now asserts the returned marks.

**Fail before the fix:** the 14 route tests of `SecureChildOwnershipAiToolTests.IpEditMarks` of that first version were run against the unfixed source: **5 failed, 9 passed**. The 5 failures are exactly the ordinary-edit cases (right, right with a list, and the three party cases), each `Expected 204 ... found 400` with `record_update.changed_only_by_its_writer.column` (right) or `record_update.fixed_after_create` (party rows). The 9 that passed are the must-not-fire cases and the caller-supplied-column refusals, which hold before and after, as they should.

**Mutation proof (fixed source, one change each, then restored):** merging the marks before the core's refusals (the original bug) fails the 5 route tests and the 3 re-file core tests; dropping the closed-list check from `WithServerMarks` fails its 6 refusal cases; letting `IsServerMark` accept `true` for the flag fails its 2 truth-table rows. 16 failures with the three together, 0 after the restore (`git checkout` of the two files; no `MUTATION` text left).

### Small items

3. **Order check, concurrent and partial visibility: documented as known limits (not closed).** A re-read after the write was considered and rejected: it can only report a duplicate that has already landed (it cannot undo it; a compensating write is a second, equally racy write that can lose a user's edit), it does not close the window for the other writer, and as the caller it has the same blind spot as the first read. The real fix is a uniqueness constraint in Dataverse, a schema decision for the owner. Written in the `IpPartyChange` class remarks and on `CallerSiblings`, and in the route ledger's decision text; K4 in the list above. The create path's sibling reader (`IpRuleRow.PartySiblings`) has both limits too.
4. **Token comment.** `FieldMappingPushLocalFields.TokenFor` and `PushConfirmItem.Token` now say it is an UNKEYED hash of record, column, old and new value, so anyone can compute it; it grants nothing (the overwrite is written as the caller and Dataverse checks Write); it is a stale-confirm guard only, not an authorization, and no secret should be added to it. (The cited lines 410-425 are not in this file, which is 206 lines; the token code is at the top of `FieldMappingPushLocalFields.cs`.)
5. **Ledger wording.** The `PATCH /api/ip/{table}/{id:guid}/party` `HandlerDecision` in `RouteAuthorizationGuardTests.Ledger.cs` now says Dataverse decides Write and Append on the row and AppendTo on the organisation or contact it binds (not "Read on the owner"), and mentions the unreadable-link limit. Citations moved with the source (`IpPartyChange.cs:95, :175, :202, :268, :241`).
6. **Locked-column guard.** `CoreRecordPairUpdateCheckGuardTests.IpPartyLock_MustFireOnActualPartyColumns_AndMustNotFireOnAnEditableOne` (the guard that lists `IpPartyChange.ApplyAsync` as a writer of a closed locked column set): the registry refuses actual party rule columns of each table (must fire), every column `IpPartyChange` writes is also locked for the generic update (so the typed change is the only writer), and the as-filed and remuneration columns stay editable (must not fire). Plus the route-level case above.
7. **Notes recorded.**
   - A chat proposal the user confirms can set `sprk_localfields` directly: `UpdateRecordActionCore` skips the app-only writer-only refusal for a confirmed proposal written as the confirming user (`UpdateRecordActionCore.cs` about 211-213), and `RefuseFixedAfterCreateColumns` does not cover the list (it is writer-only, not fixed after create). The existing writer-only gap; it costs only push UX (a mark set or cleared by hand: the next push asks, or does not ask, about that field). Not changed here.
   - The party target is bound AS THE CALLER, so Dataverse checks AppendTo on the organisation or contact, not Read (as on create). The ledger text says so.
   - D2 wording corrected above: not a lock or access bypass; its effect is a later family push silently overwriting an edit made through chat, a playbook or a native form (FR-20 data loss).

## Note 7 filed (2026-12-10)

The chat-confirm gap from note 7 (writer-only columns not refused on the chat-confirm path, `UpdateRecordActionCore.cs` ~211) is filed as DEF-33 / #4076 at uac-r2's request. D2 is DEF-31 / #4072.
