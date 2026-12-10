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
| Edit marks local | `ChildRecordEndpoints.UpdateAsync` -> `MarkIpEditLocalAsync` | An edit of a right adds the edited columns to its list (read as the caller); an edit of an inventor link or ownership row clears `sprk_inheritedfromfamily`. Same write. |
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
- K4: the apply reads each right once (one query per child) to decide; a family has few rights, and the preview batches its reads.
- K4: a Confirm item is not shown for a field whose family value equals the right's (nothing to overwrite).

## Deferred items (not filed as issues, wave rule: owner / uac-r2 to file)

| # | Title | Failure scenario | Owner |
|---|---|---|---|
| D1 | Party-row propagation executor (`UpdateRecordFamily` writes) | The planner says what to do, but nothing writes the inventor links and ownership rows to the family's rights: a new applicant or assignment on the family is not carried to rights that still follow it. | rules engine R4 / task 037 commit (a caller-side executor over `IpFieldOwnership.PlanParties`; no app-only write) |
| D2 | Other writers do not mark local | The chat update tool, the playbook update actions (`DataverseUpdateRecordHandler`, `UpdateRecordActionCore`, `DataverseUpdateHandler`), the batch writer and a native form save edit a right without adding to its list, so a later family push overwrites that edit silently. | uac-r2 + IP forms task (040): route each through `IpFieldOwnership.LocalMarksFor`, or enforce it in the one Dataverse writer |
| D3 | Purpose-aware push | Task 034's notes say "purpose-aware push is task 035"; the 035 POML has no such criterion, so a push still reads only the blank-purpose profile. | main session: decide the owner of purpose-aware push |
| D4 | Apply for a column on Dataverse before the BFF | `sprk_localfields` must exist in an environment before this build (see Schema change). | task 046 / release (same class as DEF-9) |
| D5 | Native form save and a Dataverse-side edit bypass the BFF | A party row's order or a right's field can be changed in the model-driven form without the rules or the local mark. | IP forms task + security roles (DEF-15 class) |

## Live change (2026-12-10, owner OK in the main session)

Applied in DEV (spaarkedev1): `sprk_ipright.sprk_localfields` (String 4000, optional) with `scripts/Set-IpFieldOwnershipSchema.ps1 -Apply`; `-Verify` PASS, including membership in SpaarkeMaster. Rollback: delete the column (no data yet). SpaarkeMaster source sync is task 046.
