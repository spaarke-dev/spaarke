# IP Inventor (`sprk_ipinventor`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpPartySchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 014 (FR-13, NFR-04). Design: `projects/spaarke-ip-module-r1/design.md` sections 5.2 and 5.6
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpPartySchema.ps1 -Verify` checks every column, key, secured column and the profile below.

## Purpose

One row is **one inventor or designer as a person**. An inventor is **not a contact** (owner decision D-IP-06, design 5.6): most inventors are people the firm never writes to, they need HR and privacy handling, an inventor can have left or died (a legal representative is then named), and national law can require remuneration records. Putting them in `contact` would clutter every user's contact list. The contact lookup is optional and only set when the firm also corresponds with the person; it is never required.

The same person is reused across families. The wizard and import find existing inventors by **employer and name** before creating one (spec FR-13; the lookup endpoint is task 028). An inventor on a right or family is a row in `sprk_ipinventorlink` (see [`sprk_ipownership.md`](sprk_ipownership.md)).

Every invariant here is enforced by the BFF write path (ADR-002, task 026): this table has no plugin and no plugin-backed Custom API.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipinventor` / `sprk_ipinventors` |
| Ownership | User-owned |
| Primary name | `sprk_name` (text 400, required): the inventor's name |
| Audit | Enabled at table level |
| Alternate key | `sprk_ipinventor_source` on `sprk_sourcesystem` + `sprk_sourceid` (index Active) |

## Columns

Columns marked **Secured** are column-secured (see below). Required levels: only the primary name is application-required. Nothing else is required; the BFF enforces the rest.

| Display name | Logical name | Type | Secured | Notes |
|---|---|---|---|---|
| Name | `sprk_name` | Text (400), required | | The inventor's name |
| Name in Original Script | `sprk_nameinoriginalscript` | Text (400) | | For example Japanese or Chinese characters, where the filing needs it |
| Nationality | `sprk_nationality` | Text (100) | **Yes** | |
| Residence | `sprk_residence` | Text (100) | **Yes** | Country of residence |
| Mailing Address | `sprk_mailingaddress` | Multiple lines (2000) | **Yes** | |
| Employee or HR Id | `sprk_employeeid` | Text (100) | **Yes** | The id at the employer |
| Employer | `sprk_employerid` | Lookup to `sprk_organization` | | Remove link on delete; used with name to find the person again |
| Inventor Status | `sprk_inventorstatus` | Choice (local): Active, Left, Deceased | | |
| Legal Representative | `sprk_legalrepresentative` | Text (400) | | Named when the status is Deceased |
| Contact | `sprk_contactid` | Lookup to `contact` | | **Optional**; never required |
| Name Withheld From Publication | `sprk_namewithheld` | Yes/No (default No) | | Privacy flag: the inventor asked not to be named in the published application |
| Privacy Restricted | `sprk_privacyrestricted` | Yes/No (default No) | | Privacy flag: personal data not shown outside the IP team |
| Source System | `sprk_sourcesystem` | Text (50) | | Landing contract; null for records created in Spaarke |
| Source Id | `sprk_sourceid` | Text (100) | | Landing contract; URL-safe; **alternate key** with Source System |
| Source ETag | `sprk_sourceetag` | Text (100) | | Landing contract |
| Source As Of | `sprk_sourceasof` | Date and time | | Landing contract |

Names of the two privacy flags, the status labels and the legal-representative column are this task's choices: design 5.2 names the concepts ("status (active, left, deceased with legal representative)", "privacy flags") but gives no column names.

Not present yet: `sprk_importbatchid` (lookup to onboarding's `sprk_importbatch`). That table does not exist in dev, so the column is a later column-only change recorded in `projects/spaarke-ip-module-r1/notes/defer-issues.md`; re-running `scripts/Set-IpPartySchema.ps1 -Apply` adds it once the table exists.

## Column security (NFR-04, ADR-015)

Inventor personal data is column-secured. Six columns in total: the four secured columns above, and `sprk_asfiledaddress` and `sprk_asfilednationality` on `sprk_ipinventorlink`.

- All six belong to one profile, **Spaarke IP Inventor Personal Data** (id `ab28458b-2b8d-4662-bc08-81ba96f62389`, in SpaarkeMaster), with read, create and update on exactly those six columns. No other profile may grant them (`-Verify` fails if one does); the platform System Administrator profile is excused.
- A user who does not hold the profile sees these columns **empty**, and cannot write them. A column value never appears in logs (ADR-015).
- **A field security profile is held by users or teams, not by a security role.** Holding a role does not by itself unmask the columns. Members (owner decision 2026-12-08, `notes/decisions.md`): the owner team **Spaarke IP Users** (the customer's top business unit; `-ApplyRoles` places it there, and in the root only when no customer unit exists, then without the role), and the BFF's two application users added **directly**. People get the IP User role and the profile together by joining the team. The profile is never put on a business unit's default team: that would unmask the columns for every user, and `-Verify` fails if it is. The BFF application users are never team members and never hold the role.
- The BFF's identity must hold the profile or it cannot write the six columns. Writing a secured column without the profile fails with a column-security error, not an empty value.
- A user outside the team who holds no IP role cannot read the table at all (403 on `prvReadsprk_ipinventor`). A user who holds the IP User role but is not in the profile reads the six columns as empty.

## Security roles and the team

`Spaarke IP User` and `Spaarke IP Administrator` (names decided by the owner, 2026-12-08) and the team are created by `scripts/Set-IpPartySchema.ps1 -ApplyRoles`. IP User holds Create, Read, Write, Append and AppendTo at Deep on the IP record tables (as Spaarke Core User holds on `sprk_matter`) and Read at Global on the IP reference tables (except `sprk_iprenewal`: Read, Write, Append and AppendTo only, no Create, task 063). IP Administrator holds the same plus Write at Global on `sprk_ipfilingtype_ref`. Neither holds Delete, Assign or Share. The administrator's actual powers (filing-type rename, numbering pattern, renumber) are enforced in the BFF (task 027). IP User is held by the team **Spaarke IP Users** only. IP Administrator is assigned to users directly (unified-access-control-r2 K-1), AND each administrator is added to **Spaarke IP Users** (task 038, F1-2): the team gives them the IP User depth and the inventor-data profile, and `-Verify` fails on an administrator who is not a member. Tables other tasks create later (`sprk_iptrademarkclass`, `sprk_ipdesignitem`, `sprk_iprenewal`) are added by re-running `-ApplyRoles`. Both roles are additive to Spaarke Core User.

## Relationships

| Column | Target | Behaviour |
|---|---|---|
| `sprk_employerid` | `sprk_organization` | Remove link on delete; hidden from the target's Related menu |
| `sprk_contactid` | `contact` | Remove link on delete; hidden from the target's Related menu |
| `sprk_ipinventorlink.sprk_inventorid` | this table | Required on the link; delete restricted, so an inventor on a right or family cannot be deleted |

## Behaviour owned elsewhere

- Create, update, match by employer and name, and the duplicate check: BFF (tasks 026, 028).
- Inheritance of inventor links from family to rights: BFF (tasks 026, 035).
- Forms and views: task 040. The family wizard copies inventors onto new rights (tasks 036, 037).

## Related

- [`sprk_ipownership.md`](sprk_ipownership.md): ownership rows and the inventor link
- [`sprk_ipfamily.md`](sprk_ipfamily.md), [`sprk_ipright.md`](sprk_ipright.md)
- Design: `projects/spaarke-ip-module-r1/design.md`. Spec: FR-13, FR-27, NFR-04
