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
- `spaarke_send_email` (011 D4): arguments `{ to: string[], cc?: string[], subject, body, bodyFormat: 'HTML'|'PlainText' (the REST BodyFormat enum), regardingEntityType: 'sprk_matter',
  regardingId, attachmentDocumentIds?: string[], idempotencyKey }`; success `structuredContent.communicationId`; failure isError with
  `structuredContent = { reasonCode, message, status (int 400-599), correlationId? }`. Visibility `["app"]`.
- `spaarke_compose_email`: model-visible, readOnlyHint true, no write. Arguments `{ matterId (required), to?: string[], cc?: string[], subject?, body?,
  suggestedDocumentIds?: string[] }`. Result `_meta.ui.resourceUri = ui://spaarke/email-compose.html` and
  `structuredContent = { draft: { to: string[], cc: string[], subject: string, body: string, bodyFormat: 'HTML',
  regarding: { entityType: 'sprk_matter', id, name }, suggestedDocuments: [{ id, name }] } }`.
  `suggestedDocuments` keeps only ids that are documents of that matter the caller can read (others dropped, never named).

## Step 1 findings (2026-12-02)
- REST chain for `POST /api/communications/send` (`Api/CommunicationEndpoints.cs:111`): group `RequireAuthorization()` →
  `CommunicationAuthorizationFilter` (identity: authenticated, else 401 problem; no `oid`, else 403 `COMMUNICATION_NOT_AUTHORIZED`) →
  `CommunicationRecordAuthorizationFilter(Send)` (`CheckRequestShape` = nothing for Send; `CheckCallerPreconditionsAsync` = bearer token
  + resolvable systemuser, else 403 `sdap.access.deny.communication.send`; `AuthorizeSendAsync` → `AuthorizeSendBodyAsync`: >150 ids =
  400 `ATTACHMENT_LIMIT_EXCEEDED` before any query; every attachment readable (download decision + internal-plane narrowing); thread
  visible; AppendTo on every association, the thread's regarding (thread with no associations) and every regarding copied from the
  inherit-from communication; any deny = the one 403 `sdap.access.deny.communication.send`) → handler `SendCommunicationAsync`
  (`:546`), which only calls `CommunicationService.SendAsync(request, context, ct)` and returns 200 `SendCommunicationResponse`.
  Over REST the filter's own 401 problem is unreachable: an unauthenticated request is answered by the authentication challenge.
- How the Console sends (the shape `spaarke_send_email` mirrors):
  - **Associations**: `EmailComposer` state `associations` (`mapStateToSendRequest`, `EmailComposer.reducer.ts:426`), mapped by
    `sendCommunication` (`services/communicationApi.ts`) to `[{ entityType, entityId, entityName }]`. The Console's blank compose
    (`ConversationPane.tsx` → `SendEmailDialog`) starts with none; the user adds the record. Task 011's MCP host
    (`createMcpEmailComposeHandlers.ts:340`) pins exactly one: `{ entityType: 'sprk_matter', entityId: <regarding matter> }`, not removable.
  - **ArchiveToSpe**: `true`. The composer prop defaults to `true` (`EmailComposer.reducer.ts:187`), no host passes it and no control
    changes it (no `SET_ARCHIVE_TO_SPE` dispatch outside tests), so every Console send sends `archiveToSpe: true`. (Server side, a send
    filed to a record is archived either way, D-217 `ShouldArchiveOutgoing`; `true` additionally archives each outbound attachment as
    its own document.) Note `sendCommunication` itself defaults to `false` when a caller omits it (`DocumentEmailWizard` passes `false`).
  - **SendMode**: `SharedMailbox` (`toBffSendMode`: `'sharedMailbox'` → `"SharedMailbox"`). The Console composer defaults to the shared
    mailbox; the MCP host locks it (`sendMode: 'sharedMailbox'`) and refuses `User` client-side.

## Widget (2026-12-02, widget agent, sonnet)
- `src/client/widgets/spaarke-email-compose/`: EmailComposer through `useMcpEmailHostProps` over the shared transport with `timeoutMs: 45_000`
  (a timeout = no structuredContent = status 0 / NETWORK = "may not have been sent"; a retry reuses the key). Picker shows `{error, reference}`.
  After a confirmed send the composer is replaced by an "Email sent" bar. Jest 2 suites / 76 tests; build + size gate pass.
- Bundle: dist/index.html 1,410,071 bytes: over the 1 MB TARGET, under the 3 MB hard ceiling (NFR-03). Most of it is the composer's Lexical
  editor + Fluent through shared source. Stated in the PR; not trimmed in this task.
- Compose tool must return an HTML body (the editor drops plain-text line breaks): the server encodes a plain-text model body to HTML.
- Known limits (K-class, ui-test pass at 043): no loading state between "Link documents" and the picker opening (needs a shared-library
  change); screen-reader reachability of the picker dialog after the Attach menu closes is unverified outside jsdom.
