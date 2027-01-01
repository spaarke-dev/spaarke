# IP Family (`sprk_ipfamily`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpRecordSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 012 (FR-02, FR-09, FR-14, FR-15, FR-16, FR-28, NFR-05). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2, 5.7, 9.4, 10.2, 10.3
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpRecordSchema.ps1 -Verify` checks every column, relationship and key below.

## Purpose

One row is **one family of rights managed together**: a patent family, the same mark across countries, or the same design across countries. It is called "Family" for patents and "Mark" or "Design" in the trademark and design areas.

- **Every right belongs to exactly one family** (D-IP-03, FR-09). A single right gets a one-member family created with it, so family logic never has a special case. The BFF creates that family in the same change set; the schema makes the right's family lookup required.
- **The family is the core record for access** (D-IP-05, FR-16). Granting a family grants its rights and everything under them. The family itself is the stamp target: a right carries `sprk_regardingipfamily` (see [`sprk_ipright.md`](sprk_ipright.md)), and the registry entries (`CoreAncestorLookups`, `CORE_RECORD_ENTITIES`) are task 030.
- The family is **user-owned, not derived from office data**. DOCDB and INPADOC family ids are stored on rights for matching only.

Every invariant here is enforced by the BFF write path (ADR-002): this table has no plugin and no plugin-backed Custom API. Forms and wizards preview; the BFF writes. The table holds **no annuity or renewal rule** (FR-21): the standing renewal instruction below is a client instruction, not a rule.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipfamily` / `sprk_ipfamilies` |
| Ownership | User-owned (the family is a core record; a secure family is owned by a named team) |
| Primary name | `sprk_name` (text 400, required): the title of the invention, or the mark or design name |
| Audit | Enabled at table level |
| Business unit | The platform's `owningbusinessunit` (a user-owned table has it automatically); there is no custom business-unit column. `sprk_securitybu` below is the secure-record business unit |
| Alternate keys | `sprk_ipfamily_refnumber` on `sprk_referencenumbernorm`; `sprk_ipfamily_source` on `sprk_sourcesystem` + `sprk_sourceid` (both indexes Active) |

## Columns

Columns written only by the BFF are marked **BFF**. Required levels: only the primary name and IP type are application-required (a form refuses; the API does not). The BFF write path enforces the rest.

| Display name | Logical name | Type | Written by | Notes |
|---|---|---|---|---|
| Name | `sprk_name` | Text (400), required | User | Title or mark |
| IP Type | `sprk_iptype` | Choice (global `sprk_iptype`), required | User | Patent, Utility model, Design, Trademark, SPC |
| First Filing Right | `sprk_firstfilingrightid` | Lookup to `sprk_ipright` | BFF | The owner's "parent" application: one of the family's own rights, or empty. Set as the caller through the typed key-field change (`PATCH /api/ip/sprk_ipfamily/{id}/key-fields`); every generic create, update and mapping is refused. A cross-reference: it files nothing, gives no access and decides no owner. Delete: remove link |
| Earliest Priority Date | `sprk_earliestprioritydate` | Date | User | A summary for lists: the earliest priority date over the family's ordinary rights only, empty when none of them has one. The BFF does not write it yet; its writer goes to uac-r2 first (`ip-fact-contract-v1.md`, 1.3.0). No rule reads it |
| Client | `sprk_clientid` | Lookup to `sprk_organization` | User | Inherited by rights |
| Matter | `sprk_matterid` | Lookup to `sprk_matter` | User | Optional; set by hand or by choosing an existing matter (FR-28). Never created automatically in R1 |
| Reference Number | `sprk_referencenumber` | Text (100) | BFF / user | The firm's docket number as displayed (design 5.7). A user may type it when creating the family (it must be unique); otherwise the BFF assigns it in the create write from the firm's pattern (`IpReferenceNumberAllocator`, `IpNumberPattern`; stored in the `sprk_IpFamilyNumbering` environment variable, default `{type}{yyyy}-{seq:4}`). Never changes automatically; no update may change it |
| Reference Number (Normalised) | `sprk_referencenumbernorm` | Text (100) | BFF | **Alternate key.** A slash in the printed number breaks key retrieval, so the key is on this copy: letters and digits in upper case, each run of any other character one dash (`IpNumberPattern.Normalize`) |
| Reference Number Alias | `sprk_referencenumberalias` | Text (500) | BFF | Earlier numbers kept after an audited renumber, for search and intake matching |
| Renewal Scope | `sprk_renewalscope` | Choice (global `sprk_iprenewalscope`) | Administrator | Engine-managed, Monitor only, Off (rules engine administrator scope) |
| Standing Renewal Instruction | `sprk_renewalinstruction` | Choice (global `sprk_iprenewalinstruction`) | User | Pay automatically, Ask each time, Do not renew, Paid by another channel. The family value is the default for its rights |
| Instruction Applies From Period | `sprk_renewalinstructionfromperiod` | Whole number (1 to 200) | User | Optional first period the instruction governs |
| Renewal Service Start Date | `sprk_renewalservicestartdate` | Date | User | Optional: earlier periods are paid by another channel |
| Instruction Set By | `sprk_renewalinstructionsetby` | Lookup to `systemuser` | BFF | Audit |
| Instruction Set On | `sprk_renewalinstructionseton` | Date and time | BFF | Audit |
| Source System | `sprk_sourcesystem` | Text (50) | Import | Landing contract. Null for records created in Spaarke |
| Source Id | `sprk_sourceid` | Text (100) | Import | Landing contract; URL-safe. **Alternate key** with Source System |
| Source ETag | `sprk_sourceetag` | Text (100) | Import | Landing contract |
| Source As Of | `sprk_sourceasof` | Date and time | Import | Landing contract |
| Is Secure | `sprk_issecure` | Yes/No (default No) | BFF | Secure record flag |
| Access Permission | `sprk_accesspermission` | Choice (global `sprk_accesspermission`, default Standard) | BFF | Standard, Limited, Restricted |
| Security Business Unit | `sprk_securitybu` | Lookup to `businessunit` | BFF | Business unit holding a secure record |

`sprk_importbatchid` (lookup to onboarding's `sprk_importbatch`, delete behaviour Restrict, so an import batch that has rows cannot be deleted (`projects/spaarke-ip-module-r1/notes/import-batch-restrict.md`), hidden from the batch's Related menu) was added to dev on 2026-12-10 by the `-Apply` re-run of task 050, because onboarding's table now exists there (`projects/spaarke-ip-module-r1/notes/defer-issues.md` DEF-1).

## Standing renewal instruction (design 9.4, Helios review R-07)

Only the next renewal period is a row, so an instruction about future periods cannot sit on a renewal row. The family carries the **default**; a right carries an **override**. The BFF resolves it when a period becomes the next row: the right's own instruction, its procedural parent's, the family default, then Ask each time. There is no per-period instruction table.

## Landing contract (onboarding)

`sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag` and `sprk_sourceasof` are optional (null for records created in Spaarke), and the BFF write path never requires them. The alternate key on `sprk_sourcesystem` + `sprk_sourceid` is unenforced while either is null. Agreed with `spaarke-data-onboarding-r1` (ontology ISS-007 / #1381).

## Relationships

| Relationship | Column | Behaviour |
|---|---|---|
| `sprk_ipfamily_ipright_family` (family 1:N right) | `sprk_ipright.sprk_familyid` | Required on the right; delete is restricted, so a family with rights cannot be deleted |
| `sprk_ipfamily_ipright_regardingipfamily` | `sprk_ipright.sprk_regardingipfamily` | The core-ancestor stamp; delete is restricted |
| `sprk_ipright_ipfamily_firstfilingright` (right 1:N family) | `sprk_ipfamily.sprk_firstfilingrightid` | Delete removes the link |
| `sprk_organization` / `sprk_matter` / `systemuser` / `businessunit` lookups | `sprk_clientid`, `sprk_matterid`, `sprk_renewalinstructionsetby`, `sprk_securitybu` | Remove link on delete; no cascade of assign or share; hidden from the target's Related menu |

## Behaviour owned elsewhere

- Create, number allocation, the one-member family and the renumber: BFF write path (tasks 021, 024).
- Core-record registration, restamping on a move, ethical walls and external grants: tasks 030 and 031. **Field-level security on `sprk_issecure` and the access columns is not applied by task 012**; it comes with the registry work in task 030.
- Typed regarding lookups on events, documents and communications: task 015.
- Forms and views: task 040.

## Related

- [`sprk_ipright.md`](sprk_ipright.md): the right
- [`sprk_countryregion_ref.md`](sprk_countryregion_ref.md), [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md), [`sprk_ipstage_ref.md`](sprk_ipstage_ref.md)
- [`access-inheritance.md`](access-inheritance.md): how the access columns are used
- Design: `projects/spaarke-ip-module-r1/design.md`. Spec: FR-02, FR-09, FR-15, FR-16, FR-28
