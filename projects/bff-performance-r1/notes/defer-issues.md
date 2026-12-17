# Defer / Issue Tracking — bff-performance-r1

> **Source of truth** for deferred work + newly-discovered issues in this project.
> Each entry has a paired GitHub Issue. See `/project-defer-issue-tracking` skill for the protocol.
>
> **Rollup view**: `gh issue list --label bff-performance-r1`

---

## Open (in priority order)

### ISS-001 — Grid overview chat tool skips the table-name check the other chat tool handlers apply

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-12-08 |
| **Source** | Task 011 review (request-scoped chat metadata reads) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3977 |

**Description**

Pre-existing and outside this project's scope. In `GridOverviewHandler.cs` the root entity name is taken from a saved grid's FetchXML and used to build a Dataverse metadata read without the logical-name check and normalisation that the other chat tool handlers apply to table names before they read metadata. The behaviour gap: an unexpected name in a saved grid configuration does not produce the same clear "unknown table" outcome as it does in the other handlers. Severity: low; no user-visible fault known.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/GridOverviewHandler.cs:335` (target entity chosen from the FetchXML root)
- `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/GridOverviewHandler.cs:347` (metadata read built from that name)

**Suggested fix** (if known)

Route the name through the same validation the other handlers use, and add a test for the unexpected-name case.

**Estimated effort**: 1-2 hours
**Blockers**: none
**Related**: task 011 (`notes/task-011-notes.md`)

### ISS-002 — "Save to SharePoint" on a sent email archives an .eml without its attachments

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | soon |
| **Filed** | 2026-12-09 |
| **Source** | Task 021 independent review (finding 1) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3986 |

**Description**

Pre-existing (master has the same code) and outside task 021's touched path. The on-demand archive of a communication
(`ArchiveExistingAsync` without sent attachments, used by "Save to SharePoint") builds the `.eml` attachments from the
`sprk_communicationattachment` rows and skips any row without `sprk_graphitemid`. The rows an outgoing send creates carry only
`sprk_document`, so for a sent email every attachment is skipped and the `.eml` is saved without them, with no message.
Scenario: a queued archive of an interactive send with attachments fails at once (a recorded version cannot be read); the bell
says "Open the email and choose Save to SharePoint"; the user does, and gets an `.eml` without the attachments that were sent.
Since task 021 every interactive send with attachments can reach this bell, so the path is used more.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` `FetchEmlAttachmentsForEmbedAsync` (the `sprk_graphitemid` skip)
- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` `CreateAttachmentRecordsAsync` (outgoing rows name the document only)

**Suggested fix** (if known)

For a row with `sprk_document` and no `sprk_graphitemid`, read the document's drive and item and embed it (the pointer check already
takes the document id); add a test for an outgoing send's on-demand archive. Decide with the owner whether that archive should use the
current file (the version sent may be gone; that is why the bell fired) and say so in the archived record.

**Estimated effort**: 2-4 hours
**Blockers**: none
**Related**: task 020 (#archive-pin), task 021 (`notes/task-021-notes.md`)

### ISS-003 — Document telemetry metrics are never exported to Application Insights

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-12-09 |
| **Source** | Task 004 (found while registering the communication meter) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3994 |

**Description**

Pre-existing and outside this project's scope. The document telemetry class creates its own metrics meter, but the telemetry setup never registers that meter for export, so every metric recorded on it is created and dropped. The document metrics never appear in `customMetrics`, so nobody can chart or alert on them. Task 004 fixed the same gap for the communication meter (commit 21e43ea31a). Severity: low.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Infrastructure/DI/TelemetryModule.cs` (the list of registered meters)
- `src/server/api/Sprk.Bff.Api/Telemetry/DocumentTelemetry.cs` (meter name "Sprk.Bff.Api.Document"; the name constant is private)

**Suggested fix** (if known)

Register the meter (make the name constant accessible, as the other telemetry classes do), after checking that its tags carry no user data and have bounded values; add a test that the meter is registered.

**Estimated effort**: under 1 hour
**Blockers**: none
**Related**: task 004 (`notes/task-004-notes.md`)

---

### ISS-004 — Communication send responses still carry exception text outside the post-send pinned path

| Field | Value |
|---|---|
| **Status** | Open (owned by #3903) |
| **Urgency** | soon |
| **Filed** | 2026-12-10 |
| **Source** | Task 022 (see #4044), found while removing exception text from the post-send job's pinned path |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/3903 (comment 7577113430 lists the sites) |

**Description**

Pre-existing and outside this project's scope. Several details and warnings in `CommunicationService.cs` put the exception message into the response or send result: `ArchiveExistingAsync`'s not-configured detail, the send's "Unexpected error" details, and the attachment-record and archival warnings. This is the same class as #3903 (messaging-communication-app-r4), so the sites were added there rather than filed as a new issue.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` (lines as of 6edc0baee4: 461, 1189, 3061, 3469, 2842, 2950, 3247, 3357; :5582 was fixed in task 022's review round)

**Suggested fix** (if known)

Use a fixed text plus the correlation id and keep the exception in the log, as task 022 did for the pinned path.

**Estimated effort**: 1–2 hours
**Blockers**: none
**Related**: #3903, #4044, task 022 (`notes/task-022-notes.md`)

---

### ISS-005 — Nightly p95 latency check for the budgeted BFF routes

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | soon |
| **Filed** | 2026-12-10 |
| **Source** | Task 090 (spec follow-up; owner moved it out of scope 2026-12-08) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4064 |

Needs a read-only CI identity for Application Insights; full text in `notes/followups-draft.md` §1.

---

### ISS-006 — Trace the three measured-but-untraced slow routes

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-12-10 |
| **Source** | Task 090 (spec Out of Scope: untraced routes) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4065 |

`external/notifications`, `records/{table}/{id}/family`, the Office suggestion route; full text in `notes/followups-draft.md` §2.

---

### ISS-007 — Email send with attached files still ~8 s server time (NFR-02 Run B dropped)

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | someday |
| **Filed** | 2026-12-10 |
| **Source** | Task 041 result, dropped under the stop rules |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4066 |

Full text in `notes/followups-draft.md` §3; numbers in `notes/results-2026-12.md`.

---

### ISS-008 — Bulk email send downloads the same attachments once per recipient

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-11 |
| **Source** | Task 023 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4163 |

**Description**

The bulk endpoint calls the single send for each recipient with the same attachment document ids, and each send downloads every
attachment again: N recipients × M attachments = N × M storage reads (about 2 s per attachment on dev). Since task 023 an unapproved
sender or one at its daily limit fails each recipient without downloading anything; an approved sender still pays N × M.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/CommunicationEndpoints.cs:833-855` (per-recipient loop)
- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` `DownloadAndBuildAttachmentsAsync`

**Suggested fix**

Download once per bulk request and pass the prepared attachments into each recipient's send; keep the post-send pin per communication.

**Estimated effort**: about a day with tests
**Blockers**: none
**Related**: task 023

### ISS-009 — MCP send-email tool treats a failed attachment read as "outcome unknown"

| Field | Value |
|---|---|
| **Status** | Open |
| **Urgency** | next-round |
| **Filed** | 2026-12-11 |
| **Source** | Task 023 adversarial review |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4164 |

**Description**

A 502 `ATTACHMENT_LOOKUP_FAILED` / `ATTACHMENT_DOWNLOAD_FAILED` from the download (before anything is sent) carries no send-outcome
marker, so the tool classifies it as "may have sent" and holds the idempotency key; a retry with the same key never sends.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Email/SendEmailTool.cs:405`; doc comment `:393-396`

**Suggested fix**

Mark the download's own pre-send failures as not sent, or document the conservative choice and close.

**Estimated effort**: hours with a test
**Blockers**: none
**Related**: task 023; MCP send tool owners

---

### ISS-010 — Shared-mailbox send proceeds without the daily limit when the sender account cannot be read

| Field | Value |
|---|---|
| **Status** | Won't Fix (owner 2026-12-12: keep current behaviour; #4167 closed) |
| **Urgency** | next-round |
| **Filed** | 2026-12-11 |
| **Source** | uac-r2 review of #4166 (task 023) |
| **GitHub Issue** | https://github.com/spaarke-dev/spaarke/issues/4167 |

**Description**

A fault reading the sender account logs and sends without the daily limit; the other sender checks refuse on a failed read. Owner to
decide: refuse (503) or keep and document.

**Entry-points**

- `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationService.cs` SendAsync shared-mailbox Step 2b

**Estimated effort**: hours with a test
**Blockers**: none — owner decided 2026-12-12: keep the current behaviour (proceed without the limit, warning logged); no code change
**Related**: task 023, #4166

---

## In Progress

*None.*

---

## Closed (Done / Won't Fix / Superseded)

*None.*

---

## Notes

- IDs are sequential per kind: DEF-001, ... ISS-001, ...
- ID never gets reused after closure.
