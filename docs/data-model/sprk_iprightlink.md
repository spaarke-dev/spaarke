# IP Right Link (`sprk_iprightlink`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpLinkSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 013 (FR-05, FR-11). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2 and 6; fact contract `notes/ip-fact-contract-v1.md` section 1.10
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpLinkSchema.ps1 -Verify` checks every column below.

## Purpose

One row is **one relationship from an IP right to another right, or to a filing outside the system**: a Paris priority claim, a US provisional benefit claim, a seniority claim, a terminal disclaimer, a Madrid replacement, a filed-together sibling. A right has any number of links; the one **procedural parent** stays on the right itself (`sprk_ipright.sprk_parentrightid`, the table's only hierarchical relationship). **Links are rows, never a second hierarchical relationship** (design 6.1, project rule).

This is also the **priority-claim table**. An outside target is first-class: a priority claim to a first filing the firm does not manage still carries office, number and date. Cross-type links are allowed (a design claiming priority from a utility model; a 3D mark and a design for one shape). The link type ([`sprk_iplinktype_ref`](sprk_iplinktype_ref.md)) carries the flags the rules engine reads; the row itself holds no claim text and no rule.

Rules for links (applicable right types, required links, at most one parent, no link to itself) are BFF validators (task 025, ADR-002). The table has no plugin and no plugin-backed Custom API.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_iprightlink` / `sprk_iprightlinks` |
| Ownership | User-owned; audit enabled |
| Primary name | `sprk_name` (text 400, application-required): the BFF writes a readable title, e.g. "Priority claim: US 62/123,456" |
| Alternate key | `sprk_iprightlink_source` on `sprk_sourcesystem` + `sprk_sourceid` (onboarding landing contract; index Active; not applied while either is null) |

## Columns

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (400), required | Primary name |
| From Right | `sprk_fromrightid` | Lookup to `sprk_ipright`, **SystemRequired** | The right the link starts at. Delete behaviour Restrict |
| To Right | `sprk_torightid` | Lookup to `sprk_ipright` | The right at the other end, when it is in the portfolio. **Empty** when the other end is an outside filing |
| Link Type | `sprk_linktypeid` | Lookup to `sprk_iplinktype_ref`, **SystemRequired** | Priority, seniority, terminal disclaimer, filed together ... Restrict |
| Outside Target Office | `sprk_outsideofficeid` | Lookup to `sprk_countryregion_ref` | Office of the outside filing. Restrict |
| Outside Target Number | `sprk_outsidenumber` | Text (100) | Number of the outside filing as printed |
| Outside Target Number (Normalised) | `sprk_outsidenumbernorm` | Text (100) | Normalised form (the shared normalisation function, FR-10). BFF-written. Not a key |
| Outside Target Date | `sprk_outsidedate` | Date only | The priority or benefit date of the outside filing |
| Claimed | `sprk_claimed` | Yes/No (default No) | The priority or benefit is asserted. A flag, never claim text |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | The family core-ancestor stamp (ADR-034): the family of the from right. **Written by the BFF; task 030 stamps it and adds the registry entries.** Restrict |
| Created By (Person) | `sprk_createdbyperson` | Lookup to `systemuser`, **field-secured** | The person the link was made for: the caller of a link created through `RecordCreationService`, or the requester of the family wizard run whose job wrote it (task 037b b3a). **Provenance only: never used for access** (uac-r2; `RecordCreatorPerson.ProvenanceOnlyTables`). Written by the BFF only (`scripts/Set-ChildRecordCreatorPersonSchema.ps1` secures it). RemoveLink |
| Source System | `sprk_sourcesystem` | Text (50) | Landing contract. Null for records created in Spaarke |
| Source Id | `sprk_sourceid` | Text (100) | Landing contract, URL-safe |
| Source ETag | `sprk_sourceetag` | Text (100) | Landing contract |
| Source As Of | `sprk_sourceasof` | Date and time | Landing contract |

The four landing columns are optional; the BFF write path never requires them. The lookup `sprk_importbatchid` (to onboarding's `sprk_importbatch`) is **not** present because that table does not exist in dev; it is a later column-only change (`projects/spaarke-ip-module-r1/notes/defer-issues.md`).

A link's date, as the rules engine reads it, is the to-right's filing date, or `sprk_outsidedate` when there is no to-right (fact contract 1.10).

## Relationships

| Relationship | From | To | Delete | Related menu on target |
|---|---|---|---|---|
| `sprk_ipright_iprightlink_from` | `sprk_iprightlink.sprk_fromrightid` | `sprk_ipright` | Restrict | Shown (collection name) |
| `sprk_ipright_iprightlink_to` | `sprk_iprightlink.sprk_torightid` | `sprk_ipright` | Restrict | Hidden |
| `sprk_iplinktype_ref_iprightlink_linktype` | `sprk_iprightlink.sprk_linktypeid` | `sprk_iplinktype_ref` | Restrict | Hidden |
| `sprk_countryregion_ref_iprightlink_outsideoffice` | `sprk_iprightlink.sprk_outsideofficeid` | `sprk_countryregion_ref` | Restrict | Hidden |
| `sprk_ipfamily_iprightlink_regardingipfamily` | `sprk_iprightlink.sprk_regardingipfamily` | `sprk_ipfamily` | Restrict | Hidden |
| `sprk_systemuser_sprk_iprightlink_createdbyperson` | `sprk_iprightlink.sprk_createdbyperson` | `systemuser` | RemoveLink | Shown (collection name) |

None is hierarchical. `sprk_ipright` keeps exactly one hierarchical relationship, `sprk_ipright_parentright`; `-Verify` fails if that count changes. A right with links cannot be deleted (Restrict): rights are closed, not deleted, and the BFF removes a right's links first when a wizard run is rolled back.

## Access

The link is a child of the right and reaches the family through the stamp `sprk_regardingipfamily`, like the right itself (design 10.2, ADR-034). The stamp column exists; registering the table with `CoreAncestorLookups` and the secure lists is task 030 and the access harness (unified-access-control-r2). **No IP write path to this table merges before that** (project merge-order rule).

## Related

- [`sprk_iplinktype_ref.md`](sprk_iplinktype_ref.md): the link types and their flags
- [`sprk_ipright.md`](sprk_ipright.md), [`sprk_ipfamily.md`](sprk_ipfamily.md): the right and the family
- Reuse scan: `notes/reuse-scan.md` row 2 (no record-to-record link table exists; Dataverse connections are untyped for the BFF, design 12.1)
