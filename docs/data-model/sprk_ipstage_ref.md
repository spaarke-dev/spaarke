# IP Stage and Closed Reason (`sprk_ipstage_ref`, `sprk_ipclosedreason_ref`)

> **Last Updated**: 2026-12-08
> **Solution**: SpaarkeMaster (created in dev by `scripts/Set-IpReferenceSchema.ps1`; the unpacked solution source and version are synchronised once, in spaarke-ip-module-r1 task 046)
> **Project**: spaarke-ip-module-r1, task 010 (FR-06, NFR-08). Design: `projects/spaarke-ip-module-r1/design.md` section 5.5.5 (v0.4.2, Helios review R-03)
> **Source of truth**: live Dataverse metadata (`spaarkedev1`); `scripts/Set-IpReferenceSchema.ps1 -Verify` checks every column below.

## Purpose

Status follows the WIPO model of **state + stage + detailed event** (ST.27 for patents; ST.61 and ST.87 take the same approach for marks and designs). Users see the Spaarke **lifecycle** and **stage**; the office's own status is kept as detail.

- `sprk_ipstage_ref`: one row per stage of an IP type. Each stage maps to a **lifecycle** (Planned, Pending, In force, Closed) and to an ST.27 state and stage. **Lifecycle is derived from the stage and never written directly** (FR-14); the BFF enforces that.
- `sprk_ipclosedreason_ref`: one row per reason a right is closed. A close needs a closed reason. A **non-routine** reason (an abandonment) needs a Decision. The reason carries the ST.27 **state** of a Closed right, because one Closed stage cannot tell a restorable right from a terminated one, and a **continued in later filings** flag that reports use to tell a completed route from a loss.

Both tables are Spaarke reference data. Stages are data, so an office-specific stage is a new row, not a schema change. Rows are seeded by task 017 and exported to `scripts/seed-data/reference/sprk_ipstage_ref.json` and `sprk_ipclosedreason_ref.json`. Neither table holds any annuity or renewal rule (FR-21).

## `sprk_ipstage_ref`

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipstage_ref` / `sprk_ipstage_refs` |
| Ownership | Organization-owned (reference data) |
| Primary name | `sprk_name` |
| Alternate key | None (see the note on `sprk_code`) |

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (200), required | Primary name; "National phase" |
| Code | `sprk_code` | Text (50), required | Stable stage code, e.g. `NATIONAL_PHASE`. **Not keyed** because the same code may be seeded for each IP type; task 017 decides whether stage codes are unique across types and whether to add a key |
| IP type | `sprk_iptype` | Choice (global `sprk_iptype`), required | The IP type the stage applies to |
| Lifecycle | `sprk_lifecycle` | Choice (global `sprk_iplifecycle`), required | Planned, Pending, In force, Closed. Also the rules engine's volume bucket |
| ST.27 state | `sprk_st27state` | Choice (global `sprk_ipst27state`) | Active, Not active, Terminated, Unspecified |
| ST.27 stage | `sprk_st27stage` | Choice (global `sprk_ipst27stage`) | Filing, Examination, Pre-grant challenge, Grant, Post-grant challenge, Termination, Unspecified |
| Order | `sprk_order` | Whole number (0 to 10,000) | Display order within the lifecycle |
| Content version | `sprk_contentversion` | Text (50) | Reference-data release that wrote the row (NFR-08) |
| Source note | `sprk_sourcenote` | Multiline text (4,000) | Where the content comes from (NFR-08) |

Stage values to seed (design 5.5.5): Planned, Pending, In force and Closed stages for patents, trademarks and designs, including the patent Pending stage **National phase** (`NATIONAL_PHASE`, ST.27 Active and Filing, `[Counsel]`).

## `sprk_ipclosedreason_ref`

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_ipclosedreason_ref` / `sprk_ipclosedreason_refs` |
| Ownership | Organization-owned (reference data) |
| Primary name | `sprk_name` |
| Alternate key | `sprk_ipclosedreason_code` on `sprk_code` (unique; index Active) |

| Display name | Logical name | Type | Notes |
|---|---|---|---|
| Name | `sprk_name` | Text (200), required | Primary name; "National phase filed" |
| Code | `sprk_code` | Text (50), required | Stable identity, e.g. `NATIONAL_PHASE_FILED`. **Alternate key** |
| Non-routine | `sprk_nonroutine` | Yes/No (default No) | Yes when closing for this reason needs a Decision (abandoned, withdrawn, surrendered, Stop prosecution) |
| ST.27 state | `sprk_st27state` | Choice (global `sprk_ipst27state`) | The state of a Closed right: **Not active** where the office may still restore the right, **Terminated** where it cannot, **Unspecified** where the right never reached an office `[Counsel]` |
| Continued in later filings | `sprk_continuedinlaterfilings` | Yes/No (default No) | Yes when the route was completed by later filings (National phase filed, PCT filed, Non-provisional filed, Validations filed); reports then do not count it as a loss |
| Content version | `sprk_contentversion` | Text (50) | Reference-data release that wrote the row (NFR-08) |
| Source note | `sprk_sourcenote` | Multiline text (4,000) | Where the content comes from (NFR-08) |

The seven closed reasons added in v0.4.2 are `NATIONAL_PHASE_FILED`, `PCT_FILED`, `NON_PROVISIONAL_FILED`, `VALIDATIONS_FILED`, `NOT_FILED`, `STOP_PROSECUTION` and `NO_EXAM_REQUEST`, beside the existing reasons of design 5.5.5. `LAPSED_ANSWER` (an answer to the office was missed) is a reason of its own: only `LAPSED` says that the fee of a period was not paid. It is in the file, and it comes to an environment in a step of its own (`projects/spaarke-ip-module-r1/notes/release-order.md`). The ST.27 stage of a Closed right is Termination for every reason except Not filed (Unspecified); it comes from the Closed stage row, not from this table.

## Global choices

`sprk_iptype`, `sprk_iplifecycle`, `sprk_ipst27state` and `sprk_ipst27stage` are global choices shared by every IP table. Their labels are listed in [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md).

## Relationships

None in this task. `sprk_ipright` (task 012) holds lookups to a stage and a closed reason.

## Related

- [`sprk_ipfilingtype_ref.md`](sprk_ipfilingtype_ref.md): filing types
- Design: `projects/spaarke-ip-module-r1/design.md` section 5.5.5
- Seed task: 017. Export: `scripts/seed-data/reference/Export-ReferenceData.ps1`
