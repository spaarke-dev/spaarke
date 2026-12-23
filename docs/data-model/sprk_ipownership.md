# IP Ownership (`sprk_ipownership`) and IP Inventor Link (`sprk_ipinventorlink`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpPartySchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 014 (FR-13, NFR-04). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2, 5.6 and 10.2
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpPartySchema.ps1 -Verify` checks every column and key below.

## Purpose

There is **no generic party table** (owner decision D-IP-06, design 5.6). Contacts and organisations stay the people and companies. Roles that are many per right and change over time are link rows:

- `sprk_ipinventorlink`: one inventor or designer on one right or family, with order, as-filed details, share and remuneration facts. The person is `sprk_ipinventor` (see [`sprk_ipinventor.md`](sprk_ipinventor.md)).
- `sprk_ipownership`: one applicant or owner of one right or family for a period. The dated rows are **the ownership chain**; recordal deadlines compare against the recorded-at-office date. Assignment documents and recordal deadlines are documents and tasks, not columns.

Agent, annuity provider and billing party are single-valued: they are organisation lookups on the right (task 012), not rows here.

**Inheritance (FR-13).** A link or ownership row can sit on the **family** and be inherited by its rights, or sit on a **right** when that right differs (a divisional with fewer inventors, a country where the assignment is not yet recorded). `sprk_inheritedfromfamily` marks a row copied from the family that has not been changed locally; a local edit clears it. The family wizard copies the rows onto new rights, and `UpdateRecordFamily` propagates later changes with a Confirm, never overwriting a local value silently (tasks 026, 035). The schema stores the flag and the family stamp; it does not enforce the rules (ADR-002: no plugin).

**Exactly one of family and right** is set on every row, and exactly one of organisation and contact on an ownership row. Both pairs are optional columns in the schema; the BFF write path enforces them and fails closed (task 026).

## `sprk_ipownership`

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipownership` / `sprk_ipownerships` |
| Ownership | User-owned |
| Primary name | `sprk_name` (text 400, required) |
| Audit | Enabled |
| Alternate key | `sprk_ipownership_source` on `sprk_sourcesystem` + `sprk_sourceid` (index Active) |

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (400), required | Label of the row |
| Organisation | `sprk_organizationid` | Lookup to `sprk_organization` | Applicant or owner when an organisation. Remove link on delete |
| Contact | `sprk_contactid` | Lookup to `contact` | Applicant or owner when a person who is a contact. Remove link on delete |
| Role | `sprk_ownershiprole` | Choice (local): Applicant, Owner | |
| Share (%) | `sprk_sharepercent` | Decimal (2 places, 0 to 100) | |
| From Date | `sprk_fromdate` | Date | First day of the period |
| To Date | `sprk_todate` | Date | Empty while current |
| Recorded at Office Date | `sprk_recordedatofficedate` | Date | Date recorded at the office |
| Family | `sprk_familyid` | Lookup to `sprk_ipfamily` | Row sits on the family. Delete restricted |
| Right | `sprk_rightid` | Lookup to `sprk_ipright` | Row sits on a right. Delete restricted |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | **Family stamp** (ADR-034): the family, or the right's family. BFF-written. Delete restricted |
| Inherited From Family | `sprk_inheritedfromfamily` | Yes/No (default No) | Copied from the family and not changed locally |
| Source System / Source Id / Source ETag / Source As Of | `sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag`, `sprk_sourceasof` | Text 50 / Text 100 / Text 100 / Date and time | Landing contract; optional; Source System + Source Id is the alternate key |

## `sprk_ipinventorlink`

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipinventorlink` / `sprk_ipinventorlinks` |
| Ownership | User-owned |
| Primary name | `sprk_name` (text 400, required) |
| Audit | Enabled |
| Alternate key | `sprk_ipinventorlink_source` on `sprk_sourcesystem` + `sprk_sourceid` (index Active) |

| Display name | Logical name | Type | Secured | Notes |
|---|---|---|---|---|
| Name | `sprk_name` | Text (400), required | | Label of the row |
| Inventor | `sprk_inventorid` | Lookup to `sprk_ipinventor`, **required** | | Delete restricted |
| Family | `sprk_familyid` | Lookup to `sprk_ipfamily` | | Row sits on the family. Delete restricted |
| Right | `sprk_rightid` | Lookup to `sprk_ipright` | | Row sits on a right. Delete restricted |
| Regarding IP Family | `sprk_regardingipfamily` | Lookup to `sprk_ipfamily` | | **Family stamp** (ADR-034). BFF-written. Delete restricted |
| Order | `sprk_sortorder` | Whole number (1 to 1000) | | Position as filed |
| Name as Filed | `sprk_asfiledname` | Text (400) | | |
| Address as Filed | `sprk_asfiledaddress` | Multiple lines (2000) | **Yes** | |
| Nationality as Filed | `sprk_asfilednationality` | Text (100) | **Yes** | |
| Share of Contribution (%) | `sprk_sharepercent` | Decimal (2 places, 0 to 100) | | |
| Employee Invention | `sprk_employeeinvention` | Yes/No (default No) | | Remuneration fact |
| Invention Reported On | `sprk_inventionreportedon` | Date | | Remuneration fact |
| Invention Claimed On | `sprk_inventionclaimedon` | Date | | Remuneration fact |
| Remuneration Agreed On | `sprk_remunerationagreedon` | Date | | Remuneration fact |
| Remuneration Notes | `sprk_remunerationnotes` | Multiple lines (2000) | | Facts only, where national law requires them (for example DE employee inventions); no rule or computation lives here |
| Inherited From Family | `sprk_inheritedfromfamily` | Yes/No (default No) | | Copied from the family and not changed locally |
| Source System / Source Id / Source ETag / Source As Of | `sprk_sourcesystem`, `sprk_sourceid`, `sprk_sourceetag`, `sprk_sourceasof` | Text 50 / Text 100 / Text 100 / Date and time | | Landing contract; optional; alternate key on System + Id |

The remuneration column names are this task's choice: design 5.2 says only "remuneration facts where national law requires them".

Secured columns use the profile **Spaarke IP Inventor Personal Data**; the rules, and the fact that its members are an owner decision, are under "Column security" in [`sprk_ipinventor.md`](sprk_ipinventor.md).

## Landing contract (onboarding)

All three tables carry `sprk_sourcesystem` (text 50), `sprk_sourceid` (text 100, URL-safe), `sprk_sourceetag` (text 100) and `sprk_sourceasof` (date and time), plus an alternate key on source system + source id, created while the tables were empty. The columns are optional (null for records created in Spaarke) and the BFF write path never requires them (ontology ISS-007 / #1381, agreed with `spaarke-data-onboarding-r1`). All three also carry the lookup `sprk_importbatchid` to onboarding's `sprk_importbatch`, Delete = Restrict: a batch with rows here cannot be deleted. The schema script adds it only where that table exists.

## Relationships

| Column | Target | Behaviour |
|---|---|---|
| `sprk_ipinventorlink.sprk_inventorid` | `sprk_ipinventor` | Required; delete restricted (`sprk_ipinventor_ipinventorlink_inventor`) |
| `sprk_familyid` (both tables) | `sprk_ipfamily` | Delete restricted; a family with rows cannot be deleted |
| `sprk_rightid` (both tables) | `sprk_ipright` | Delete restricted |
| `sprk_regardingipfamily` (both tables) | `sprk_ipfamily` | The family stamp; delete restricted |
| `sprk_ipownership.sprk_organizationid`, `.sprk_contactid` | `sprk_organization`, `contact` | Remove link on delete; hidden from the target's Related menu |

## Behaviour owned elsewhere

- Create, update, the exactly-one rules, inheritance flag and propagation: BFF (tasks 026, 035).
- Core-record registration of the family stamp for these children (the resolver reads the right's or family's stamp): task 030. Field-level security on access columns: task 030.
- Forms and views: task 040. The family wizard copies inventor and ownership rows (tasks 036, 037).

## Related

- [`sprk_ipinventor.md`](sprk_ipinventor.md): the inventor, column security and the roles
- [`sprk_ipfamily.md`](sprk_ipfamily.md), [`sprk_ipright.md`](sprk_ipright.md)
- Design: `projects/spaarke-ip-module-r1/design.md`. Spec: FR-13, FR-27, NFR-04
