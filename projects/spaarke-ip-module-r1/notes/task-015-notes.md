# Task 015 notes: typed regarding lookups for IP family and IP right (2026-12-08)

> Script: `scripts/Set-IpRegardingSchema.ps1` (dry run by default; `-Apply`, `-Verify`). Doc: `docs/data-model/sprk_ipright.md` section "Regarding".
> Owner approval (chat, 2026-12-08, quoted in the wave-4 brief): "Yes, run wave 4". Dev (`spaarkedev1`) only.
> Rigor STANDARD (POML), step mode prescriptive, model sonnet @ high. **Status: completed 2026-12-08.** Second pass the same day after the owner decided DEF-2 (`notes/decisions.md`): To Do, memo and analysis get the regarding pair; the document gets `sprk_relatedipfamily` / `sprk_relatedipright`. BFF part is task 032.

## Second pass: additional dev writes (SpaarkeMaster header, unmanaged; published)

| Kind | Item |
|---|---|
| Lookups (regarding pattern) | `sprk_regardingipfamily` -> `sprk_ipfamily` and `sprk_regardingipright` -> `sprk_ipright` on `sprk_todo`, `sprk_memo`, `sprk_analysis` (relationships `{table}_RegardingIPFamily_sprk_ipfamily`, `{table}_RegardingIPRight_sprk_ipright`, RemoveLink, Related menu by collection name) |
| Lookups (document convention) | `sprk_document.sprk_relatedipfamily` -> `sprk_ipfamily` (`sprk_document_RelatedIPFamily_sprk_ipfamily`) and `sprk_document.sprk_relatedipright` -> `sprk_ipright` (`sprk_document_RelatedIPRight_sprk_ipright`); RemoveLink and UseCollectionName, same as the existing `sprk_related*` relationships (read live) |

Checked first: `sprk_todo`, `sprk_memo` and `sprk_analysis` each carry typed `sprk_regarding{target}` lookups and all five resolver fields in dev. `-Verify` now covers all six tables, fails if the document gains any `sprk_regarding*` column beyond its two existing resolver fields, and checks solution membership. Second `-Apply`: `created : 0, skipped : 14`, no publish. No BFF code touched.

## Live writes to dev (SpaarkeMaster solution header, unmanaged)

| Kind | Item |
|---|---|
| Lookup | `sprk_event.sprk_regardingipfamily` -> `sprk_ipfamily`, relationship `sprk_event_RegardingIPFamily_sprk_ipfamily` |
| Lookup | `sprk_event.sprk_regardingipright` -> `sprk_ipright`, relationship `sprk_event_RegardingIPRight_sprk_ipright` |
| Lookup | `sprk_communication.sprk_regardingipfamily` -> `sprk_ipfamily`, relationship `sprk_communication_RegardingIPFamily_sprk_ipfamily` |
| Lookup | `sprk_communication.sprk_regardingipright` -> `sprk_ipright`, relationship `sprk_communication_RegardingIPRight_sprk_ipright` |
| Reference row | `sprk_recordtype_ref` `sprk_ipfamily` (code IPFM, id a0f3966c-17f3-f111-a5ed-00224820fd20) |
| Reference row | `sprk_recordtype_ref` `sprk_ipright` (code IPRT, id 5ad0736d-17f3-f111-a5ed-002248359bb2) |
| Publish | `sprk_event`, `sprk_communication`, `sprk_ipfamily`, `sprk_ipright` |

No test rows were written. No resolver field, plugin or solution ZIP.

## Verification

- `-Apply` created all 6 items, published, and its built-in checks ended VERIFY PASS (exit 0). A second `-Apply` ended `created : 0, skipped : 6`, no publish. A separate `-Verify` ended VERIFY PASS.
- Provisioning tests: whole `Sprk.Provisioning.ControlPlane.Tests` project passed (4554 passed, 1 skipped, 0 failed), including the 6 record-type seeder tests.

## Decisions and deviations

1. **One column is the lookup and the stamp.** Checked against `CoreAncestorResolver` (`CoreAncestorLookups`, `IntermediateRootColumns`): on `sprk_event` and `sprk_communication`, `sprk_regardingmatter` is both the typed lookup and the copied stamp. `sprk_regardingipfamily` follows the same shape (and matches the stamp name task 012 put on `sprk_ipright`). `sprk_regardingipright` is the intermediate lookup. No separate stamp column.
2. **Email.** The out-of-box `email` table has no `sprk_regarding*` columns in dev (only `sprk_matter`, `sprk_project`, `sprk_documentprocessingstatus`). Email regards through `sprk_communication` (ADR-045), so the escalation trigger "neither typed lookups nor a communication path" did not fire.
3. **Relationship shape** copied from the existing `sprk_event_RegardingServiceRequest_sprk_servicerequest`: delete behaviour RemoveLink, target Related menu by collection name, schema name `sprk_Regarding...`.
4. **Record-type codes** `IPFM` and `IPRT` (unique among the 16 dev rows and the seeder list); display name field `sprk_name`; record number field `sprk_referencenumber` on both (the firm's docket number, the column the identifier reverse lookup should use).
5. **Seeder.** Two entries added to `SeedRecordTypes` in `DataverseWebApiRecordTypeSeeder.cs`; its header comment still says "14 Active rows" (history of the 2026-10-16 mirror; left as is).
6. **Document (DEF-2, superseded by the second pass above).** Originally held back; now resolved by the owner decision. The POML says "on each child table" and states the five resolver fields exist. In dev `sprk_document` has no `sprk_regarding{target}` lookups, only 2 of the 5 resolver fields, and links through `sprk_related{target}` (`DocumentLinkFields`, 17 columns, read by several BFF paths). The right answer touches BFF code owned by tasks 021/030/032, so it was not guessed. Acceptance criterion 1 is therefore met for event and communication only. Recommendation in DEF-2: `sprk_relatedipfamily` / `sprk_relatedipright` plus `DocumentLinkFields` entries.
7. **To Do.** Spec acceptance says "a task ... can regard a right". `sprk_todo` (and `sprk_memo`, `sprk_analysis`) carry the same stamp pattern and got nothing, because the POML names event, document and communication. Flagged in DEF-2 for the owner to confirm.

## Class check (Step 9.5 rule 6)

Pattern: "child table that carries the `sprk_regarding{core}` stamp but received no IP lookup". Matches by path: `sprk_todo`, `sprk_memo`, `sprk_analysis`, `sprk_signal`, `sprk_decisionrecord` (from `CoreAncestorResolver.StampSourceColumns` / `StampedOutsideAccessTaxonomy`) and `sprk_document` (different vocabulary). Listed, not opened. Guard that would catch drift: the existing pin test `CoreAncestorLookups` vs `CORE_RECORD_ENTITIES` (task 030) plus a check in `-Verify` of any new table added to `$ChildTables`.

## Open items for the main session

- TASK-INDEX: task 015 status cell should read `✅ [done]`.
- DEF-2 is resolved (no GitHub issue needed for the schema part).
- `docs/data-model/INDEX.md`: no new doc was created by this task; the section is added to `sprk_ipright.md`. Nothing to add for 015.
- Tasks 021/030/032: `RegardingLookupMap` (both copies), `IncomingAssociationResolver.RegardingFieldPriority` and `GetPrimaryNameField`, `CoreAncestorResolver` intermediate entries for `sprk_ipright` and root for `sprk_ipfamily`, and the client `PolymorphicResolverService`. The new lookups and rows now exist in dev for them.

rework: none task 015
