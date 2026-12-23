# IP Trademark Class (`sprk_iptrademarkclass`)

> **Last Updated**: 2026-12-10
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpClassDesignSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 050 (FR-12). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2, 5.5.6 and 11; fact contract `notes/ip-fact-contract-v1.md` section 1.7
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpClassDesignSchema.ps1 -Verify` checks every column, relationship and key below.

## Purpose

One row is **one Nice class on one trademark right**. A trademark right is per office, not per class, so a US application for classes 9, 35 and 42 is one `sprk_ipright` with three class rows. Each class row carries its **own filing basis** (US 1(a), 1(b), 44(d), 44(e), 66(a)) and its **own use dates**, because the basis can differ between the classes of one application (a class filed on use in commerce next to a class filed on a foreign registration). It also carries its own status, because one class can be refused, abandoned or surrendered while the others proceed.

At an office flagged "one class per application" (task 011), each class is its own right and has exactly one class row; the refusal of a second class row on such a right is a BFF rule (task 051, ADR-002). The table has no limit column, no plugin and no plugin-backed Custom API.

The rules engine reads the class number, Nice edition, filing basis, status and the two use dates (fact contract 1.7). **The goods and services text is never sent** (fact contract 6); it is stored for users only.

The table holds **no renewal, fee or rule column** (FR-21). Renewal rows for a class-based office come from the rules engine through the BFF, not from here.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_iptrademarkclass` / `sprk_iptrademarkclasses` |
| Ownership | User-owned; audit enabled |
| Primary name | `sprk_name` (text 400, application-required): the BFF writes a readable title, e.g. "Class 9" |

## Alternate keys

| Key | Columns | Purpose |
|---|---|---|
| `sprk_iptrademarkclass_rightclass` | `sprk_rightid` + `sprk_niceclass` | One row per class per right. A second row for the same right and class number is refused with HTTP 412 (`0x80060892`). Retrieve by key uses `_sprk_rightid_value=<id>,sprk_niceclass=<n>` |
| `sprk_iptrademarkclass_source` | `sprk_sourcesystem` + `sprk_sourceid` | Onboarding landing contract; not applied while either is null. Created while the table was empty |

Both key members of the first key are **SystemRequired** (the right and the class number), because a key with a null column is switched off. The class number is limited to 1 to 45 by the column itself.

## Columns

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (400), required | Primary name |
| Right | `sprk_rightid` | Lookup to `sprk_ipright`, **SystemRequired** | The trademark right. Delete behaviour Restrict; the Related menu on the right shows the classes |
| Nice Class | `sprk_niceclass` | Whole number 1 to 45, **SystemRequired** | The class number |
| Nice Edition | `sprk_niceedition` | Text (20) | The Nice edition the class was filed under, e.g. `12-2024`. Optional |
| Goods and Services | `sprk_goodsservices` | Multiline text (20,000) | The text as filed. Never sent to the rules engine |
| Filing Basis | `sprk_filingbasis` | Choice (5, local) | See the table below. Empty where the office has no basis |
| First Use Date | `sprk_firstusedate` | Date only | First use anywhere, where the country needs it |
| First Use In Commerce Date | `sprk_firstuseincommercedate` | Date only | First use in commerce (US), where the country needs it |
| Status | `sprk_status` | Choice (7, local) | Pending, Registered, Refused, Abandoned, Surrendered, Cancelled, Expired |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | The family core-ancestor stamp (ADR-034): the family of the right. Written by the BFF. Restrict |
| Source System | `sprk_sourcesystem` | Text (50) | Landing contract. Null for records created in Spaarke |
| Source Id | `sprk_sourceid` | Text (100) | Landing contract, URL-safe |
| Source ETag | `sprk_sourceetag` | Text (100) | Landing contract |
| Source As Of | `sprk_sourceasof` | Date and time | Landing contract |
| Import Batch | `sprk_importbatchid` | Lookup to `sprk_importbatch` | Landing contract: the onboarding import batch that created the record. Optional |

The four landing columns are optional; the BFF write path never requires them. The lookup `sprk_importbatchid` (to onboarding's `sprk_importbatch`, delete behaviour Restrict, so an import batch that has rows cannot be deleted (`projects/spaarke-ip-module-r1/notes/import-batch-restrict.md`), hidden from the batch's Related menu) is also present: onboarding's table existed in dev when this table was created, so the script added it (acceptance criterion 5).

### Filing basis choice

The local option values start at 100000000 in the order shown. The engine's code for each is in the second column (fact contract 1.7 `filingBasisCode`); the BFF maps option to code (task 051).

| Label | Engine code |
|---|---|
| Use in commerce (1(a)) | `US-1A` |
| Intent to use (1(b)) | `US-1B` |
| Priority claim (44(d)) | `US-44D` |
| Foreign registration (44(e)) | `US-44E` |
| Madrid extension (66(a)) | `US-66A` |

The option sets (basis and status) are local to the column. Editing an option needs an owner decision (the script stops with an escalation if an existing column's options differ).

## Relationships

| Relationship | From | To | Delete | Related menu on target |
|---|---|---|---|---|
| `sprk_ipright_iptrademarkclass_right` | `sprk_iptrademarkclass.sprk_rightid` | `sprk_ipright` | Restrict | Shown (collection name) |
| `sprk_ipfamily_iptrademarkclass_regardingipfamily` | `sprk_iptrademarkclass.sprk_regardingipfamily` | `sprk_ipfamily` | Restrict | Hidden |
| `sprk_importbatch_sprk_iptrademarkclass_importbatchid` | `sprk_iptrademarkclass.sprk_importbatchid` | `sprk_importbatch` | Restrict | Hidden |

Neither is hierarchical. `sprk_ipright` keeps exactly one hierarchical relationship, `sprk_ipright_parentright`; `-Verify` fails if that count changes. A right with class rows cannot be deleted (Restrict): rights are closed, not deleted, and a wizard rollback deletes the right's class rows first.

## Access

The class row is a child of the right and reaches the family through the stamp `sprk_regardingipfamily`, like the right itself (design 10.2, ADR-034). Registering the table in the secure lists (`SecureChildLineage.Children`, `config/secure-record-owner-role.json`, the owner-assignment census) is the access plumbing of this task's criterion 6; see `projects/spaarke-ip-module-r1/notes/task-050-notes.md`. The IP User and IP Administrator roles hold their privileges on the table through `scripts/Set-IpPartySchema.ps1 -ApplyRoles` (task 014).

## Behaviour owned elsewhere

- Single-class office refusal, the filing-basis-to-engine mapping, the title written on create, the family stamp: BFF (task 051, ADR-002).
- Forms and views for trademark rights (a Classes tab on the right): task 054.
- Source sync of the unpacked solution: task 046.

## Related

- [`sprk_ipright.md`](sprk_ipright.md), [`sprk_ipfamily.md`](sprk_ipfamily.md), [`sprk_ipdesignitem.md`](sprk_ipdesignitem.md) (the design equivalent), [`sprk_countryregion_ref.md`](sprk_countryregion_ref.md) (the office flag for one class per application)
- Spec: FR-12. Reuse scan: `notes/reuse-scan.md` row 1 (no class table exists)
