# IP Filing Type (`sprk_ipfilingtype_ref`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpReferenceSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 010 (FR-04, NFR-08). Design: `projects/spaarke-ip-module-r1/design.md` section 5.5.2
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpReferenceSchema.ps1 -Verify` checks every column below.

## Purpose

One row is **one filing type a user can choose** for an IP right, named the way practitioners speak ("Continuation", "Madrid designation"). A right stores only its filing type. The row carries everything that follows from it: where it is valid, its hidden route, filing kind and subtype codes, its parent rule, the links and facts it requires, its child rows and its form sections. Reports, imports and the rules engine read the **code**; nobody re-derives it.

Filing types are **Spaarke reference data** (FR-04). A firm may rename a filing type, hide it or change its number suffix, in the three firm columns. The BFF refuses every other change. Validation lives in the BFF write path (ADR-002); this table has no plugin and no plugin-backed Custom API. Rows are seeded by task 016 and exported to `scripts/seed-data/reference/sprk_ipfilingtype_ref.json`.

The table holds **no annuity or renewal rule** (FR-21).

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipfilingtype_ref` / `sprk_ipfilingtype_refs` |
| Ownership | Organization-owned (reference data) |
| Primary name | `sprk_name` |
| Alternate key | `sprk_ipfilingtype_code` on `sprk_code` (unique; index Active) |

## Columns

Columns marked **Spaarke** are written only by a reference-data release. Columns marked **Firm** are the only ones a firm may change; a release never overwrites them.

| Display name | Logical name | Type | Edited by | Notes |
|---|---|---|---|---|
| Name | `sprk_name` | Text (200), required | Spaarke | Primary name; "Continuation". Shown to users unless a firm override exists |
| Code | `sprk_code` | Text (50), required | Spaarke | Stable identity, e.g. `US-PAT-CON`, `XX-TM-MD`. **Alternate key** |
| IP type | `sprk_iptype` | Choice (global `sprk_iptype`), required | Spaarke | Patent, Utility model, Design, Trademark, SPC |
| Offices where valid | `sprk_officecodes` | Multiline text (4,000) | Spaarke | Comma-separated WIPO ST.3 office codes. Codes, never labels, so `Export-ReferenceData.ps1` can carry them and rules name codes. Empty with treaty group None means any national office (task 016 applies this) |
| Treaty group | `sprk_treatygroup` | Choice (local) | Spaarke | Any PCT national office, Any EPC state, Any Madrid member, Any Hague member, Any EU member state, None. Read from the office treaty flags |
| Route | `sprk_route` | Choice (local) | Spaarke | National, PCT international, PCT national phase, Regional, Regional phase of a PCT, Unitary, Validation, Madrid IR, Madrid designation, Hague IR, Hague designation, EU-wide. Hidden code for broad rules |
| Filing kind | `sprk_filingkind` | Choice (local) | Spaarke | Original, Provisional, Continuation, CIP, Divisional, Reissue, Transformation, Conversion, Re-registration, Branch-off. Hidden code |
| Subtype | `sprk_subtype` | Choice (local) | Spaarke | Utility, Plant, Design patent, Utility model, SPC. Hidden code |
| Parent rule | `sprk_parentrule` | Choice (local) | Spaarke | None, Optional, Required. Enforced by the BFF |
| Allowed parent filing types | `sprk_allowedparentcodes` | Multiline text (4,000) | Spaarke | Comma-separated filing-type codes the parent may have |
| Parent must be at the same office | `sprk_parentsameoffice` | Yes/No (default No) | Spaarke | |
| Required link types | `sprk_requiredlinktypes` | Multiline text (4,000) | Spaarke | Comma-separated link-type codes (seeded by task 017). Enforced |
| Required facts | `sprk_requiredfacts` | Multiline text (4,000) | Spaarke | Comma-separated fact codes needed before the right can leave Planned. Enforced |
| Expected child rows | `sprk_expectedchildrows` | Choice (local) | Spaarke | None, Classes, Design items |
| Form sections | `sprk_formsections` | Multiline text (4,000) | Spaarke | Comma-separated section names the form and Console show |
| Number suffix | `sprk_numbersuffix` | Text (10) | Spaarke | Letter added to the reference number (P, C, D). The firm value is `sprk_firmsuffixoverride` |
| Identity discriminator part | `sprk_identitydiscriminator` | Text (10) | **Spaarke only; not firm-editable** | Fixed first part of the identity discriminator (design 5.3): `UP` on `EP-PAT-UP`, empty on every other R1 filing type |
| Creating Action code | `sprk_creatingactioncode` | Text (50) | **Spaarke only; not firm-editable** | Rules engine catalog code of the Action raised when a right of this type gets its base date (task 062): `ASSET.NATIONAL_PHASE_ENTRY.RECORDED` (base date `sprk_nationalphaseentrydate`) for US-PAT-NS, XX-PAT-NP, XX-UM-NP, EP-PAT-EPCT, XX-PAT-REGPCT, XX-UM-REGPCT; `NONE` (the explicit sentinel: this type creates no Action, no base date needed) for EP-PAT-UP; a null or empty value is a missing value and fails closed (the stage change answers 500 `ip_check_failed`, the raise logs `ip_creating_action.no_code` and raises nothing); `ASSET.FILING.RECORDED` (base date `sprk_filingdate`) for every other type |
| Content version | `sprk_contentversion` | Text (50) | Spaarke | Reference-data release that wrote the row (NFR-08) |
| Source note | `sprk_sourcenote` | Multiline text (4,000) | Spaarke | Where the content comes from (NFR-08) |
| Firm name override | `sprk_firmnameoverride` | Text (200) | **Firm** | The firm's display name. `sprk_name` is never overwritten |
| Hidden | `sprk_ishidden` | Yes/No (default No) | **Firm** | The firm hides the filing type from its pickers |
| Firm suffix override | `sprk_firmsuffixoverride` | Text (10) | **Firm** | The firm's number suffix. `sprk_numbersuffix` is never overwritten |

The display name a user sees is `sprk_firmnameoverride` when set, else `sprk_name`. The number suffix is `sprk_firmsuffixoverride` when set, else `sprk_numbersuffix`.

## Global choices shared with the other IP tables

Created once so every IP table uses one value set (option values start at `659490000`):

| Global choice | Labels (in order) |
|---|---|
| `sprk_iptype` | Patent, Utility model, Design, Trademark, SPC |
| `sprk_iplifecycle` | Planned, Pending, In force, Closed |
| `sprk_ipst27state` | Active, Not active, Terminated, Unspecified |
| `sprk_ipst27stage` | Filing, Examination, Pre-grant challenge, Grant, Post-grant challenge, Termination, Unspecified |

Later IP tables (`sprk_ipfamily`, `sprk_ipright`, the link-type table) bind their IP type column to `sprk_iptype` instead of defining their own.

## Relationships

None in this task. `sprk_ipright` (task 012) holds a lookup to this table. List columns (`sprk_requiredlinktypes`, `sprk_requiredfacts`, `sprk_allowedparentcodes`) hold codes, not N:N rows.

## Related

- [`sprk_ipstage_ref.md`](sprk_ipstage_ref.md): stages and closed reasons
- Design: `projects/spaarke-ip-module-r1/design.md` sections 5.5.2 and 5.5.4 (the 47 first filing types)
- Seed task: 016. Export: `scripts/seed-data/reference/Export-ReferenceData.ps1`
- Creating-Action codes on filing types that were seeded before the column existed: `scripts/Set-IpFilingTypeCreatingActions.ps1`

## How office validity is read (task 016, 2026-12-08)

An office is valid for a filing type when it is in **Offices where valid** or it matches the **Treaty group**. A treaty group other than None matches an office whose flag is Yes **and whose kind is National**: regional rows (EP, EA, AP, OA, EM, BX) carry flags too, so a rule that means them names them in the office list (for example EM, BX and OA on the Madrid and Hague designation types). Treaty group None with an empty list means any National office; with a list, only those offices. Sets with no office flag (divisionals, utility models, series marks, re-registration) are explicit office lists. A parent filing type is allowed only when listed in **Allowed parent filing types**. Seed content and decisions: `projects/spaarke-ip-module-r1/notes/task-016-notes.md`.