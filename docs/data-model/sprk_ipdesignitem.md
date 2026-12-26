# IP Design Item (`sprk_ipdesignitem`)

> **Last Updated**: 2026-12-10
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpClassDesignSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 050 (FR-12). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2, 5.5.6 and 11; fact contract `notes/ip-fact-contract-v1.md` section 1.8
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpClassDesignSchema.ps1 -Verify` checks every column, relationship and key below.

## Purpose

One row is **one design within a design right**. One filing can hold up to 50 designs (EU) or 100 (Hague), and each is renewed or surrendered on its own, so each needs its own row: its number within the filing, its design number as printed and normalised, its Locarno class, the product it applies to, its own status and its representation (a document). A single-design filing has one item.

At an office flagged "one design per application" (task 011), each design is its own right with exactly one item; the refusal of a second item on such a right is a BFF rule (task 051, ADR-002). The table has no limit column, no plugin and no plugin-backed Custom API.

The rules engine reads the item number, Locarno class and status (fact contract 1.8). **The product indication text and the representation document are never sent** (fact contract 6).

The table holds **no renewal, fee or rule column** (FR-21). Per-design renewal rows come from the rules engine through the BFF, not from here.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipdesignitem` / `sprk_ipdesignitems` |
| Ownership | User-owned; audit enabled |
| Primary name | `sprk_name` (text 400, application-required): the BFF writes a readable title, e.g. "Design 1" |

## Alternate keys

| Key | Columns | Purpose |
|---|---|---|
| `sprk_ipdesignitem_rightitem` | `sprk_rightid` + `sprk_itemnumber` | One row per item number per right. A second row for the same right and item number is refused with HTTP 412 (`0x80060892`). Retrieve by key uses `_sprk_rightid_value=<id>,sprk_itemnumber=<n>` |
| `sprk_ipdesignitem_source` | `sprk_sourcesystem` + `sprk_sourceid` | Onboarding landing contract; not applied while either is null. Created while the table was empty |

Both key members of the first key are **SystemRequired** (the right and the item number), because a key with a null column is switched off. **No key sits on the printed or normalised design number**: a printed number can contain a slash or dash, and the design number is not unique across a right's history (an imported design may have none).

## Columns

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (400), required | Primary name |
| Right | `sprk_rightid` | Lookup to `sprk_ipright`, **SystemRequired** | The design right (the filing). Delete behaviour Restrict; the Related menu on the right shows the items |
| Item Number | `sprk_itemnumber` | Whole number 1 to 1000, **SystemRequired** | Number of the design within the filing |
| Design Number | `sprk_designnumber` | Text (100) | As the office prints it, e.g. `002345678-0001` |
| Design Number (Normalised) | `sprk_designnumbernorm` | Text (100) | Shared normalisation function (FR-10). BFF-written. Not a key |
| Locarno Class | `sprk_locarnoclass` | Text (20) | Class and subclass, e.g. `14-03` |
| Product Indication | `sprk_productindication` | Text (500) | The product the design is applied to. Never sent to the rules engine |
| Status | `sprk_status` | Choice (7, local) | Pending, Registered, Refused, Withdrawn, Surrendered, Cancelled, Expired |
| Representation Document | `sprk_representationdocumentid` | Lookup to `sprk_document` | The drawing or photograph. RemoveLink; hidden from the document's Related menu. Never sent to the rules engine |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | The family core-ancestor stamp (ADR-034): the family of the right. Written by the BFF. Restrict |
| Source System | `sprk_sourcesystem` | Text (50) | Landing contract. Null for records created in Spaarke |
| Source Id | `sprk_sourceid` | Text (100) | Landing contract, URL-safe |
| Source ETag | `sprk_sourceetag` | Text (100) | Landing contract |
| Source As Of | `sprk_sourceasof` | Date and time | Landing contract |
| Import Batch | `sprk_importbatchid` | Lookup to `sprk_importbatch` | Landing contract: the onboarding import batch that created the record. Optional |

The four landing columns are optional; the BFF write path never requires them. The lookup `sprk_importbatchid` (to onboarding's `sprk_importbatch`, delete behaviour Restrict, so an import batch that has rows cannot be deleted (`projects/spaarke-ip-module-r1/notes/import-batch-restrict.md`), hidden from the batch's Related menu) is also present: onboarding's table existed in dev when this table was created, so the script added it (acceptance criterion 5).

The status option set is local to the column and its values start at 100000000 in the order shown. Editing an option needs an owner decision (the script stops with an escalation if an existing column's options differ).

## Relationships

| Relationship | From | To | Delete | Related menu on target |
|---|---|---|---|---|
| `sprk_ipright_ipdesignitem_right` | `sprk_ipdesignitem.sprk_rightid` | `sprk_ipright` | Restrict | Shown (collection name) |
| `sprk_document_ipdesignitem_representation` | `sprk_ipdesignitem.sprk_representationdocumentid` | `sprk_document` | RemoveLink | Hidden |
| `sprk_ipfamily_ipdesignitem_regardingipfamily` | `sprk_ipdesignitem.sprk_regardingipfamily` | `sprk_ipfamily` | Restrict | Hidden |
| `sprk_importbatch_sprk_ipdesignitem_importbatchid` | `sprk_ipdesignitem.sprk_importbatchid` | `sprk_importbatch` | Restrict | Hidden |

None is hierarchical. `sprk_ipright` keeps exactly one hierarchical relationship, `sprk_ipright_parentright`; `-Verify` fails if that count changes. A right with design items cannot be deleted (Restrict): rights are closed, not deleted, and a wizard rollback deletes the right's items first.

The representation lookup is the only change this task makes that touches `sprk_document`: one new relationship, no column on the document. Whether a document filed as a representation is also linked to the right through the document link convention (`sprk_relatedipright`, task 032) is a BFF decision, not a schema one.

## Access

The item is a child of the right and reaches the family through the stamp `sprk_regardingipfamily`, like the right itself (design 10.2, ADR-034). Registering the table in the secure lists (`SecureChildLineage.Children`, `config/secure-record-owner-role.json`, the owner-assignment census) is the access plumbing of this task's criterion 6; see `projects/spaarke-ip-module-r1/notes/task-050-notes.md`. The IP User and IP Administrator roles hold their privileges on the table through `scripts/Set-IpPartySchema.ps1 -ApplyRoles` (task 014).

## Behaviour owned elsewhere

- Single-design office refusal, the number normalisation, the title written on create, the family stamp: BFF (task 051, ADR-002).
- Forms and views for design rights (an Items tab on the right): task 054.
- Source sync of the unpacked solution: task 046.

## Related

- [`sprk_ipright.md`](sprk_ipright.md), [`sprk_ipfamily.md`](sprk_ipfamily.md), [`sprk_iptrademarkclass.md`](sprk_iptrademarkclass.md) (the trademark equivalent), [`sprk_countryregion_ref.md`](sprk_countryregion_ref.md) (the office flag for one design per application)
- Spec: FR-12. Reuse scan: `notes/reuse-scan.md` row 1 (no design item table exists)
