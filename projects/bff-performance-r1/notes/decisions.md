# bff-performance-r1 — decision log

One entry per decision: date, decision, who, rationale, where it binds. Superseded entries are marked, never deleted.

## 2026-12-08 — R1: queue the post-send tail for all interactive sends {#r1}
- **Who:** owner. **Binds:** FR-01, design.md §3.
- Includes sends with attachments and sends into existing threads, under four constraints: thread step inline, enqueue after
  the attachment rows, archive parity with the inline `ArchiveToSpe` rule, archive failure visible (the existing D-216 bell).
- Rationale: ~14 s of the 19.2 s send is tail work the user does not wait for (verification "Revised savings").
  The fallback (enrichment concurrency) is not built.

## 2026-12-08 — R2: wizard indexing in the app-only background job {#r2}
- **Who:** owner. **Binds:** FR-02.
- Enqueued by the attach endpoint with the document id. Files become searchable a few seconds after Finish. The identity
  question is settled in code (the inline route already reads app-only with a document id).

## 2026-12-08 — R3: back off the `by-regarding` poll and pause it under a modal {#r3}
- **Who:** owner. **Binds:** FR-04, NFR-04; amends NFR-07 of `projects/messaging-communication-app-r1/spec.md`.

## 2026-12-08 — design-to-spec clarifications {#clarifications}
- **P2 failure surface:** one bell to the uploader on the job's final failed delivery, at most one per document (new
  notification kind, mirrored in `Spaarke.Notifications`).
- **P1 contract:** `archivedDocumentId` / `archivalWarning` stay in the response, null when queued; no "queued" flag.
- **P8 scope:** call-count guard (ratchet) + step-timing metrics on an existing Meter. The nightly App Insights p95 alert is a
  follow-up, because it needs a CI read identity (new infrastructure).
- **P3:** overlapping Create Matter's "distribute summary" and "send email" sends is part of P3.
