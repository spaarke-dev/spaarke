# Task 040 - email compose and send: notes and decisions

## Start (2026-12-02)
- Master 05398a235e merged first (0901d48f5c). r1 gate released (D-r1-gate); 011, 021, 023, 035 done. 039: Phase 2 is live on dev (2fe93e583f, gate passed);
  only its signed-in checks remain, so 040's code proceeds. 040's own deploy is 049 (owner go per SHA).
- Conflict check: soft pass (open PRs on the hot files are a stale DO-NOT-MERGE spike #2615 and dependabot bumps #883/#947).

## D-040-1 Retry key store: the existing one, made atomic (#3231). Escalation trigger "needs a new store" does NOT fire.
`McpIdempotency` (task 031) keeps retry entries in `ITenantCache` (Redis). Its in-flight lock is get-then-set (#3231, r2's own deferred bug), and
a cache fault fails open. For the one irreversible write that is not enough (POML: "reserve the key atomically so two overlapping sends with one key
deliver once"). Fix in this task: an atomic set-if-absent on `ITenantCache` (Redis SET NX PX; an atomic in-process equivalent where Redis is not
configured), used by `McpIdempotency` and `IdempotencyFilter` (closes #3231). `spaarke_send_email` fails CLOSED when the key cannot be reserved or
read (a cache fault): nothing is sent, 503, try again. Other tools keep today's fail-open.
§11: Existing = ITenantCache + McpIdempotency + IdempotencyFilter; Extension = one method on the existing abstraction, same Redis store;
Cost of doing nothing = two overlapping sends with one key both deliver (a duplicate external email).

## D-040-2 Key semantics (011 D4 + POML)
Stored under the key: a successful send (its communicationId) and an OUTCOME-UNKNOWN attempt (a failure that is not a definite refusal: 5xx,
timeout, transport fault after the send started). A definite 4xx refusal stores nothing (the user can correct and resend with the same key).
The key is bound to a fingerprint of the payload (to, cc, subject, body, bodyFormat, regarding, sorted attachment ids): same key + same payload
replays the first result (an outcome-unknown replay is an isError that says it may have been sent, never a resend); same key + different payload
is refused (`mcp.idempotency_key_reused`, 409).

## Tool contract (fixed here; server and widget both build to it)
- `spaarke_send_email` (011 D4): arguments `{ to: string[], cc?: string[], subject, body, bodyFormat: 'HTML'|'Text', regardingEntityType: 'sprk_matter',
  regardingId, attachmentDocumentIds?: string[], idempotencyKey }`; success `structuredContent.communicationId`; failure isError with
  `structuredContent = { reasonCode, message, status (int 400-599), correlationId? }`. Visibility `["app"]`.
- `spaarke_compose_email`: model-visible, readOnlyHint true, no write. Arguments `{ matterId (required), to?: string[], cc?: string[], subject?, body?,
  suggestedDocumentIds?: string[] }`. Result `_meta.ui.resourceUri = ui://spaarke/email-compose.html` and
  `structuredContent = { draft: { to: string[], cc: string[], subject: string, body: string, bodyFormat: 'HTML',
  regarding: { entityType: 'sprk_matter', id, name }, suggestedDocuments: [{ id, name }] } }`.
  `suggestedDocuments` keeps only ids that are documents of that matter the caller can read (others dropped, never named).
