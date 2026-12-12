# Task 160 — dev dry run (R2-M2e): counts only

**Environment:** dev (`https://spaarkedev1.crm.dynamics.com`), 2026-12-04. **READ-ONLY**: Dataverse MCP `read_query` (SQL aggregates) plus one Web API GET that confirmed the MCP reads the same environment (both return 16 Restricted communications). Nothing was written. Counts only: no names, addresses, subjects or ids.

"Visible today" below means visible on the narrowing's legs as they stand on master (own value, internal-only flag, Open thread, ancestors). It does not evaluate any one contact's grants (the root rule); a document hidden by the narrowing is hidden for every external caller.

## 1. Communications by their own Access Permission

| Communication type | null | Standard | Restricted |
|---|---:|---:|---:|
| Email | 50 | 309 | 13 |
| Message (in-app chat) | 0 | 46 | 3 |
| (type not set) | 1 | 0 | 0 |
| **Total** | **51** | **355** | **16** |

No communication holds Limited or an unknown option.

## 2. Documents whose FIRST communication link is a Restricted communication

| Path to the communication | Documents | Own value Restricted (hidden today) | Visible today (the new leg would hide) |
|---|---:|---:|---:|
| Own `sprk_relatedcommunication` | 4 | 4 | **0** |
| Via `sprk_parentdocument` only (1 hop) | 0 | — | 0 |
| Via `sprk_parentdocument` only (2 hops) | 0 | — | 0 |
| Via `sprk_parentdocument` only (3 hops, the walk's `MaxHops`) | 0 | — | 0 |

Of the 4: 3 are linked to a communication that is not internal-only on an Open thread, 1 to an internal-only communication (also hidden by the existing communication leg). This matches uac-r2's spot count. **The leg changes nothing on dev today**: every document it would hide is already hidden by its own Restricted value.

## 3. Documents whose own value is weaker than their communication's

Own link (first link is the document's own `sprk_relatedcommunication`):

| Document own value | Communication own value | Documents |
|---|---|---:|
| Standard | Standard | 166 |
| Restricted | Standard | 8 |
| Restricted | Restricted | 4 |

Via `sprk_parentdocument` (attachments with no own link): 18 documents, every one under a Standard communication.

**Weaker than the communication's: 0.** No document linked to a communication with a null own value exists (the 51 null communications have no documents).

## 4. Documents reaching a communication only via `sprk_parentdocument`

| Breakout | Documents | Of which the communication is Restricted |
|---|---:|---:|
| All (1 hop; 2 and 3 hops found none) | 18 | 0 |
| ...whose communication is Email | 18 | 0 |
| ...whose communication is a chat / ACS Message | 0 | 0 |

Related breakouts:

| Breakout | Documents | Of which the communication is Restricted |
|---|---:|---:|
| `.eml` (`sprk_isemailarchive`) linked to a communication AND filed through a direct lookup (`sprk_matter` / `sprk_project` / `sprk_invoice` / `sprk_workassignment`) | 64 | 2 (both own Restricted, so hidden today) |
| Documents linked (own link) to a chat / ACS Message communication | 0 | 0 |

## 5. Does the leg apply to non-email communications?

**Yes.** The leg reads the first communication on the document's chain whatever its `sprk_communicationtype`: the communication read does not filter by type, and neither does the existing 065 communication leg it rides on. On dev today no document links to a non-email (Message) communication, directly or through a parent, so the answer has no effect on dev data; when a chat / ACS attachment is filed with `sprk_relatedcommunication`, a Restricted or unreadable Message communication hides it the same way.

## Queries (shape only)

1. `sprk_communication` grouped by `sprk_communicationtype`, `sprk_accesspermission` (count).
2. `sprk_document` JOIN `sprk_communication` ON `sprk_relatedcommunication`, `sprk_communication.sprk_accesspermission = Restricted`, LEFT JOIN `sprk_communicationthread`, grouped by the document's own value, the communication's `sprk_isinternalonly` and the thread's `sprk_privacystate`.
3. Same JOIN, grouped by the document's own value and the communication's own value (all communications).
4. `sprk_document` (no own link) JOIN parent `sprk_document` JOIN `sprk_communication` ON the parent's link, grouped by the communication's own value and type; the same at 2 hops and at 3 hops (`MaxHops`). Added in fix round 1: 93 documents on dev have a parent document and none has a grandparent, so the 2- and 3-hop chains are empty.
5. `.eml` (`sprk_isemailarchive = 1`) with any direct lookup set, JOIN `sprk_communication`, grouped by the communication's own value.
6. Every document with an own link, grouped by the communication's type and own value.
