# Issue #4333: engine Tasks on a right's timeline

An engine-created Task carries no `sprk_regardingipright` of its own (the engine files it under its source Action through `sprk_regardingevent`), so
a timeline that read events by the right column alone never showed it. `ActualEventReader` now reads, in ONE caller-scoped FetchXML request, the events
whose own right is asked for OR a Task whose regarding event is an Action whose right is asked for. The join is display only: an engine decision uses the
trusted run's right, never this read.

## The query (as of uac-r2 pass 1)

- Links, all OUTER and many-to-one (a row is never doubled, and an event with no match is not dropped): `et` (type row by the lookup
  `sprk_eventtype_ref`), `tc` (type row holding the event's `sprk_eventtypecode`, an alternate key), `act` (the regarding event); under `act`, `acet` and
  `actc` (the Action's own type, by lookup and by code), which select no column.
- Kind rule, one for the filter and for the label (`et ?? tc`): the row's type LOOKUP decides; only a row with no lookup takes the kind of the type row
  with its code. Arm 2 is `(et = Task) OR (sprk_eventtype_ref null AND tc = Task)`, so a Task code with an Action lookup is NOT pulled in, as it is not
  labelled a Task.
- Arm 2 also requires the linked row to be an Action by the same rule, so a Task regarding a Task (or a row of no type) is not shown through it.
- Engine-created Actions carry only the type code, so they are labelled `Action` through `tc` (before #4333 they were labelled `Event`). Pinned by
  `ActionKnownByCodeOnly_IsAnActionForTheJoin_AndLabelledAction`.
- A row that names none of the asked-for rights (its own, or its Action's) is a 503 for the whole read, never a silent drop or a row shown under a right the
  caller did not ask about (pinned both ways).

## Test fake (uac-r2 F3)

`FetchXmlEventStore` answers only what the query declares: a link resolves by its exact name/from/to (an unknown pair throws), an inner link with no match
drops the row, `alias.column` is emitted only for an attribute the link declares, and conditions are limited to in/eq/null/not-null. `FetchXml_DeclaresEachLink_...`
asserts the links' type, columns and attribute. Mutants that now fail tests: act link inner (M4), act attribute removed (M5), `requested.Contains(a)` dropped
(M6), et link inner (M8), and also the tc arm without the no-lookup guard, the Action arm without it, and no Action-kind check at all.

## Known limits (K)

- K: the join follows `sprk_regardingevent`, which is NOT in `EngineEventRegardingLock.LockedColumns` (right, family, type code, type lookup), so a person who
  can edit an engine Task can move its open block to another right's timeline. Display only; nothing the engine decides reads it. Listed for 700 section 8.
  `sprk_sourceaction` is writer-only (`EngineEventColumns.WriterOnly`) and the engine binds it to the same Action, so joining on it instead would close this: a
  one-line change of the link's `to` column (and the store's link table), but it would also stop a Task made by a person under an Action from appearing.
  Not switched; an owner choice.

## Live check before non-admin use beyond DEV (uac-r2)

1. Dataverse accepts the `tc` link on the non-relationship column `sprk_eventtypecode` (an alternate key on both sides), and the two nested links under `act`
   (outer links inside an outer link, filtered on through `entityname`).
2. The oracle case: the caller can read the Task, cannot read its Action, and can read the right. It must be 200 WITHOUT the Task. If it is 503 (the Task row
   comes back with no own right and a null Action link, so the reader cannot attribute it), fix by excluding an arm-2 row with no own asked-for right and a null Action
   right (counted and logged) instead of 503.
3. The join's security: the caller's read applies to the linked Action rows, and an unreadable Action reads as a null link.
4. The key spelling of a linked column in the answer (`act.sprk_regardingipright`, or the escaped / `_value` forms the reader also accepts).
5. The paging cookie: the single page of `MaxRows`; a full page is refused (422), not paged.

## uac-r2 (2026-12-15): AGREE at 08d2b89210 after two full passes and a scoped check
- Live check (vi), added: the response key for the type lookup value (`_sprk_eventtype_ref_value`). If it is spelled differently live, hasLookup reads false and the label falls back to the code (label only, not what is returned).
- Live checks (i)-(vi) must be recorded here before the timeline is shown to non-admin users beyond DEV.
