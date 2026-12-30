# sprk_systemalert — System Alert

> **Project**: admin-monitoring-list-r1 (task 001; spec FR-01, NFR-05)
> **Created**: 2026-12-26
> **Status**: On dev since 2026-12-27, and in the SpaarkeMaster source; other environments get it with the package. Use and settings: [System Alerts List](../guides/MONITORING-AND-ALERTING-GUIDE.md#system-alerts-list)
> **Schema script**: [`scripts/Set-SystemAlertSchema.ps1`](../../scripts/Set-SystemAlertSchema.ps1) (dry run by default; `-Apply`; `-Verify`)

## Purpose

One shared list, "System alerts", for administrators: **one row per problem** in Spaarke's own operation. A repeat of a problem raises a counter on its row, and the row is closed when the cause is gone. The BFF writes the rows. The table is information only: nothing in the product decides anything from it.

## Table

| Property | Value |
|---|---|
| Logical name / entity set | `sprk_systemalert` / `sprk_systemalerts` |
| Ownership | Organization-owned |
| Primary name | `sprk_name` (Title, text 200) |
| Auditing | On for the table; per column as listed below |
| Change tracking | On |
| Row id | Calculated by the BFF from `sprk_key`, so the same problem always has the same row. No alternate key |
| State | `sprk_alertstatus` holds the status; the row stays Active (`statecode` / `statuscode` are not used) |
| Solution | SpaarkeMaster |

## Columns

"Handled by" and note belong to the administrator; the BFF only clears them when a closed problem opens again.

| Column | Display name | Type | Written by | Audited | Content |
|---|---|---|---|---|---|
| `sprk_name` | Title | Text 200 (primary) | BFF, from the alert code | Yes | The problem in one line |
| `sprk_key` | Key | Text 200 | BFF, from the alert code | Yes | `area:kind:subject`, for example `jobs:failed:{jobId}` |
| `sprk_area` | Area | Choice (local) | BFF, from the alert code | Yes | See Choices |
| `sprk_severity` | Severity | Choice (local) | BFF, from the alert code | Yes | See Choices |
| `sprk_alertstatus` | Alert Status | Choice (local) | BFF and administrator | Yes | See Choices |
| `sprk_firstseen` | First Seen | Date and time | BFF | Yes | First occurrence of this opening. For `communications:held-email`: when the message was put on the queue |
| `sprk_lastseen` | Last Seen | Date and time | BFF | No | Last occurrence; changes on every repeat |
| `sprk_timesseen` | Times Seen | Whole number | BFF | No | Occurrences in this opening |
| `sprk_affected` | Affected | Whole number, optional | BFF | No | A total only; may include records you can't open |
| `sprk_reasoncode` | Reason Code | Text 100 | BFF | No | A code from a closed list |
| `sprk_correlationid` | Correlation Id | Text 100 | BFF | No | To find the log entry or run. For `communications:held-email`: `message:{number}` and, when the e-mail is filed, `\|communication:{id}` |
| `sprk_whattodo` | What To Do | Text 1000, format Text Area | BFF, from the alert code | Yes | One or two fixed sentences |
| `sprk_link` | Link | Text 400, format URL | BFF, from the alert code | Yes | The full address of a list or view from a closed list, or empty |
| `sprk_handledby` | Handled By | Lookup `systemuser`, no cascade | Administrator | Yes | Who is handling the problem. Relationship `sprk_systemuser_sprk_systemalert_handledby` (delete: remove link) |
| `sprk_note` | Note | Multi-line 2000 | Administrator | Yes | Don't enter client or matter names |

## Choices

All three are local to their column. Value = 100000000 + position, so Critical sorts first.

| Value | `sprk_area` | `sprk_severity` | `sprk_alertstatus` |
|---|---|---|---|
| 100000000 | Jobs | Critical | Open |
| 100000001 | Queues | Warning | Acknowledged |
| 100000002 | Rules | Information | Closed |
| 100000003 | Communications | | |
| 100000004 | Documents | | |
| 100000005 | Azure | | |

## Life of a row

| Starting point | Problem occurs | Problem is gone |
|---|---|---|
| No row | Created: Open, counter 1, first seen = last seen | Nothing |
| Closed | Open, counter 1, new first seen; "Handled by" and note cleared | Nothing |
| Open | Counter + 1; last seen, affected, reason code, correlation id | Closed |
| Acknowledged | As Open; the status stays Acknowledged | Closed |

## Content rules

- Fixed texts, codes, technical ids and totals only: never the name of a client, matter, person or document, an exception's message, or content.
- A total is never split by matter, client or person.
- Keys and links never hold a business record's id.

## Related

- Project spec: `projects/admin-monitoring-list-r1/spec.md`
- The only relationship to another table is the "Handled by" lookup. The table has no plugin (ADR-002).
