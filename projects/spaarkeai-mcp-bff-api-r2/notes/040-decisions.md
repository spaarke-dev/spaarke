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
  regardingId, attachmentDocumentIds?: string[], idempotencyKey, acknowledgedLinks?: { text, target }[] }`; success `structuredContent.communicationId`; failure isError with
  `structuredContent = { reasonCode, message, status (int 400-599), correlationId? }`. Visibility `["app"]`.
  - A drafted email's formatting is limited to text: an HTML body is replaced with `DraftedEmailHtml.Reduce`'s output before the fingerprint,
    the key and the authorization. The body is at most 100,000 characters in both formats (`sprk_communication.sprk_body`).
  - Five refusals about the body, each a 400 that sends nothing and keeps nothing under the key: `mcp.email_body_reduced` (something was left
    out), `mcp.email_links_not_acknowledged` (a link's words are not its address and the call does not name it in `acknowledgedLinks`),
    `mcp.email_body_too_large` (HTML past a limit, or a review that does not fit in one result), `mcp.email_body_unreadable` (HTML that cannot
    be read) and `mcp.email_body_too_long` (plain text over the limit).
  - The first two carry `structuredContent.review = { reducedBody?, links: [{ text, target }] }` for the widget to show. `acknowledgedLinks`
    is what the caller states it has shown, not evidence that a person looked; the server works the links out again and refuses when one is missing from it.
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

## D-040-3 Send time bound vs FR-14 — DECIDED 2026-12-02: recorded exception (owner)
FR-14: "every tool answers within 30 s". `spaarke_send_email` bounds the work it hands to the service at `SendTimeLimit` = 5 min and holds
its key lock 15 min. A typical send answers in a few seconds (p95 is what NFR-01 measures), but a send with many attachments (up to 150,
owner 2026-11-25: "the matter's documents as attachments") can exceed 30 s, and a 25 s bound would make large attachment sets
impossible to send from Copilot. A start + status pair does not fit an irreversible user Send well either. Provisional: keep the 5 min
bound (the widget waits 45 s, then shows "may not have been sent"; a retry with the same key never sends twice and answers
"still sending" until the first finishes). Owner to confirm, or choose the 25 s bound.
**Owner decision (2026-12-02, in this session): "Yes record as exception".** `spaarke_send_email` is exempt from FR-14's 30 s rule: it may run up to `SendTimeLimit` = 5 min (lock 15 min). Every other tool keeps the 30 s rule and the start + status pattern. Task 042 measures send latency and reports it against this bound, not against 30 s.

## D-040-4 REST send route: an app-only token is now refused (intended)
uac-r2 review: the shared send method refuses `CallerIdentity.FromPrincipal(http.User).IsApplication` (idtyp=app or the structural
sub == oid shape) as 401 `DATAVERSE_USER_CONTEXT_REQUIRED`, before any Dataverse call. The REST route runs the same method, so
`POST /api/communications/send` with an app-only token changes from "record checks (allowed with no records)" to 401. This is the one
intended REST byte change of 040, frozen in `CommunicationSendContractBaselineTests.Send_AnAppOnlyToken_Returns401UserContextRequired_AndSendsNothing`.
No server, script or infra caller of the route sends with an app token (grep of src, infrastructure, scripts).

## Publish size and CVEs (2026-12-02)
Fresh builds, `dotnet publish -c Release`, `Compress-Archive`, widgets unbuilt on both sides: master 1d22ef7b7d = 43,837,863 B / 186
files; branch e615a197cc = 43,865,922 B / 186 files; delta +28,059 B (+0.03 MB), same paths (only `Sprk.Bff.Api.dll`/`.pdb` grow).
Built, the email-compose page (1.41 MB raw) adds a few hundred KB compressed. `dotnet list package --vulnerable --include-transitive`:
none on either side. No PackageReference change (one conditional EmbeddedResource).

## §11 answers for the remaining new surfaces
- `CommunicationSendAccess` + `CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync`. Existing: the REST send filters'
  checks. Extension: those checks moved verbatim into one method the REST filter now calls (REST bytes frozen). Cost of doing nothing:
  the MCP tool would copy the send authorization (spec MUST NOT) and drift from REST.
- `ListDocumentsTool.ReadMatterDocumentsAsCallerAsync`. Existing: `spaarke_list_documents`' read. Extension: extracted unchanged, the list
  tool calls it. Cost of doing nothing: compose would copy the caller-scoped matter read and its narrowing.
- `McpIdempotency.RunOnceAsync(lockDuration)`. Existing: the fixed 2 min lock. Extension: one optional parameter. Cost of doing nothing:
  a send longer than 2 min loses its lock and a same-key retry sends a second email.

## Known limits (K-class)
- ADR-009 metrics: `TenantCache.TrySetIfAbsentAsync` / `RemoveIfValueAsync` call the multiplexer directly, so lock calls skip the cache
  meter (`cache.redis_call_duration_ms`). Locks are not cached reads; the lock outcome is logged. Smoke-test the Redis transaction on dev
  Redis at task 049 (the unit fake cannot evaluate the condition).
- Compose suggestions: first 50 list rows (#3206); related-link documents (#3533). Replay re-authorizes first (#3534).
- Draft "Related to" chip has no matter name (D-023-3, owner/uac-r2 decision pending).

## Retry and duplicate-send fixes (2026-12-02, adversarial review B)
- Fail-closed `RunOnceAsync` takes `pendingEntry` and writes it before the send. Same fingerprint + lock held → 409
  `mcp.idempotency_in_progress`; lock gone → replay of the pending entry (outcome unknown), never a second send. Pending write
  fails → 503 `mcp.idempotency_unavailable`, nothing sent. A faulted lock take removes its own token (both modes).
- `SendEmailTool.ClassifyFailure`: `sendOutcome` "Unknown" (any status, incl. 408) or a 5xx with none → kept as outcome-unknown;
  4xx without "Unknown" → refusal, nothing kept; "NotSent" or a raw exception (only possible before the Graph send,
  `CommunicationService.cs:2723`/`:3010`) → nothing kept, new reason code **`mcp.email_not_sent`** (503, fixed text). The widget
  has its own text for it ("nothing was sent. Try sending again"; the key is kept, which is safe because nothing is stored under it).
- `IdempotencyFilter` (REST) re-reads its response cache after taking the lock.
- Verified: every step after a successful Graph send on this tool's path catches its own failures (count, record, Message-Id stamp,
  thread, archive, attachment rows, enrichment, participant indexer, arrived producer); `DeferPostSend` is not set by the tool. So a
  post-send step cannot surface a 4xx that would free the key for a sent email.
- Known limit: the REST filter's lost-reply lock (#3535, D-040-4 in defer-issues).
