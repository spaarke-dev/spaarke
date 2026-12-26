# IP Link Type (`sprk_iplinktype_ref`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpLinkSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 013 (FR-05, FR-11, NFR-08). Design: `projects/spaarke-ip-module-r1/design.md` sections 6.1 to 6.3; fact contract `notes/ip-fact-contract-v1.md` section 1.10
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpLinkSchema.ps1 -Verify` checks every column below.

## Purpose

One row is **one kind of relationship between IP rights**: a Paris priority claim, a US provisional benefit claim, EUTM seniority, a terminal disclaimer, a Madrid replacement, Spaarke's own **filed together** link. A link row ([`sprk_iprightlink`](sprk_iprightlink.md)) stores only its link type; this row carries what follows from the type. **The type is data, not code** (design 6.2): a new relationship type is a reference row, not a schema change.

The rules engine reads four yes/no flags from the row (fact contract 1.10) and nothing else. The flags say *whether* a link matters to a deadline or a term; they are not rules. The table holds **no annuity or renewal rule** (FR-21): `sprk_renewalhandledatparent` is a yes/no flag and the only renewal-named column. Rows are seeded by task 017 from design 6.3 and exported to `scripts/seed-data/reference/sprk_iplinktype_ref.json`. This task creates the schema only.

Validation (a link of a type not applicable to the right's IP type is refused; required links of a filing type) lives in the BFF write path (task 025, ADR-002). This table has no plugin and no plugin-backed Custom API.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_iplinktype_ref` / `sprk_iplinktype_refs` |
| Ownership | Organization-owned (reference data) |
| Primary name | `sprk_name` (text 200, application-required) |
| Alternate key | `sprk_iplinktype_code` on `sprk_code` (unique; index Active) |

## Columns

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (200), required | Primary name, e.g. "Priority claim" |
| Code | `sprk_code` | Text (50) | Stable identity for rules, import and integration: `PRIORITY`, `US_PROVISIONAL_BENEFIT`, `SENIORITY`, `TERMINAL_DISCLAIMER`, `FILED_TOGETHER`. **Alternate key** |
| Affects Term | `sprk_affectsterm` | Yes/No (default No) | The link changes the term of the right |
| Affects Filing Deadline | `sprk_affectsfilingdeadline` | Yes/No (default No) | The link moves a filing deadline. `FILED_TOGETHER` carries no deadline flag |
| Inherits Dates From Parent | `sprk_inheritsdatesfromparent` | Yes/No (default No) | The right takes its term dates from the other end of the link |
| Renewal Handled At Parent | `sprk_renewalhandledatparent` | Yes/No (default No) | Renewal of the right is handled at the other end of the link, so the right has none of its own. A flag the engine reads, not a rule |
| Applicable Right Types | `sprk_applicablerighttypes` | Multi-select choice, **global `sprk_iptype`** | Patent, Utility model, Design, Trademark, SPC. The BFF refuses a link of a type not applicable to the right. No local copy of the value set exists |
| Content Version | `sprk_contentversion` | Text (50) | Reference-data release that wrote the row (NFR-08) |
| Source Note | `sprk_sourcenote` | Multiline text (4,000) | Where the content comes from (NFR-08) |

The code is the contract: filing types name required link types by code (`sprk_ipfilingtype_ref.sprk_requiredlinktypes`), and the rules engine reads `linkTypeCode`.

## Relationships

One incoming relationship: `sprk_iplinktype_ref_iprightlink_linktype` from `sprk_iprightlink.sprk_linktypeid` (delete behaviour **Restrict**: a link type in use cannot be deleted; retire it instead). Nothing hierarchical.

## Reuse

`notes/reuse-scan.md` row 2: no record-to-record link type table exists. Dataverse connections are untyped for the BFF (design 12.1), so they cannot carry these flags.

## Related

- [`sprk_iprightlink.md`](sprk_iprightlink.md): the link row
- [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md): names required link types by code
- Seed task: 017. Export: `scripts/seed-data/reference/Export-ReferenceData.ps1`
