# Task 022 — native Message sender (FR-15): notes

> 2026-12-10. Rigor FULL, opus @ xhigh, steps directional. ADR-046 Amendment A1 (task 021, merged in #4010) is the governing rule.

## Option taken: rewrite `MessagingChannelSender` in place (no new file)

The POML preferred dropping the sender call for Messages over a new `NativeMessageChannelSender.cs`, "the new file is created only if
the seam needs an implementation". ADR-046 A1 rule 1 (merged) settles it: "the Message `ICommunicationChannelSender` transmits nothing
and returns no provider ids". So the seam keeps a Message sender (one send path through the dispatcher, ADR-045), and the assessment
(§6.4) says rewrite it in place. Result: same class, same single registration (`CommunicationModule.cs`), constructor takes only a
logger, so no ACS service, option or credential is resolved on the send path (net-zero DI, ADR-010; no credential site, ADR-028).
`NativeMessageChannelSenderTests.cs` was not created: the contract is covered by the service test that drives the REAL sender with no
ACS configuration (`CommunicationServiceMessageSendTests.SendAsync_ForMessageType_WithTheNativeSenderAndNoAcsConfiguration_...`).

## Owner decisions (2026-12-10, escalation triggers fired; see notes/decisions.md)

1. **Record-create failure fails the send.** 503 `sdap.communication.message_not_saved`, fixed detail, nothing stored. Under ACS the
   create was non-fatal because the inbound echo stored the message later; with no echo the old behaviour would report "sent" and lose
   the message. Non-Acs 001 test `WhenTheRecordCreateFailsAfterASuccessfulSend_ReturnsSuccessWithNoCommunicationId` rewritten to
   `WhenTheRecordCreateFails_Is503MessageNotSaved_AndRunsNoLaterStep`; the 004 attachment test of the same case rewritten too
   (`SendMessage_WhenTheRecordCreateFails_Is503MessageNotSaved_AndAttachesNothing`). `AttachmentNotAttached.MessageNotRecorded` is no
   longer emitted; kept because the client still names it (task 023 removes it with the client wording).
2. **Unfiled, unrouted send → new Direct thread.** The assessment's parity table (CreateNew for every internal send with no ThreadId)
   would break the non-Acs 001 test "no ThreadId + regarding record → the record's default thread", which the POML also requires; plain
   Skip would send an unfiled, unrouted Message (two recipients; respond on a message with no thread) to the sender's Tier-3 catch-all
   thread, which grants nobody else. Owner chose: `ThreadResolutionRequest.CreateWhenNoChannelKey` (set by `ResolveSentMessageThreadAsync`
   when `IsOutboundDirectSend`) → `MessagingThreadKeyStrategy` answers CreateNew; record-filed sends still Skip → Tier 2. New 001 test
   `SendMessage_UnfiledSendNotRoutedToAPair_CreatesANewDirectThread_NotTheSendersCatchAllThread`.

## What changed on the Message send path

- No `sprk_acsmessageid` / `sprk_acsthreadid` write, no echo-dedup mark (`MarkOutboundEchoProcessedAsync` deleted; its only caller).
- `ResolveOutboundMessageThreadAsync` lost its `acsThreadId` parameter (both callers passed null). The inbound ACS ingest still passes
  `AcsThreadId` to the strategy (dormant; task 023 deletes it).
- Dead "no record" branches removed (create now throws).
- Doc drift fixed (assessment §3.5): `IThreadKeyStrategy` Skip docs, `ThreadResolutionRequest.AcsThreadId`, strategy class doc.

## Tests

- 001 characterization: removed only the two `Acs`-named tests; rewrote the create-failure test (owner decision 1); added the
  unfiled-send test (owner decision 2). Every other 001 test unchanged.
- `CommunicationServiceMessageSendTests`: removed the echo-mark and two ACS-echo exactly-once tests and their inbound scaffolding (the
  path they guarded no longer runs for an outbound Message); the recording sender returns no ids, like the native sender; added the
  native/no-ACS test.
- `MessagingChannelSenderTests.cs` deleted: it tested the ACS transmit, token and thread-plane behaviour that no longer exists (not a
  KEEP path).
- `MessagingChannelRoutingTests`: constructor updated.
- `PrivateMessageSendTests` (KEEP, data-mutation): `sprk_acsmessageid` removed from the expected ordinary-row column set (no longer
  written). Modified, not deleted.
- Test scope beyond the contract: none.

## Known local limit

`ComposeHeadingListApplierSeamTests` fail in this worktree only: its `tests/fixtures/compose-corpus/*.docx` are un-smudged Git-LFS
pointers (fixture locator says so). Unrelated to this task.

## Review (one adversarial pass, Opus, 2026-12-10) and fixes

- **F1 fixed — internal-only floor for record-filed sends.** With no ThreadId, a message filed under a record now joins the record's
  default thread, which may be Private (under ACS this path never ran: the sender always returned a thread id). The row was written
  `sprk_isinternalonly=false` before its thread was known. Now such a row asked to be shareable is written `true` and lowered by
  `CommunicationInternalOnlyFloor.LowerWhenSafeAsync` once the joined thread reads Open (as the inbound writers do). Tests: Open →
  lowered, Private → stays, no privacy value → stays; asked internal-only → never lowered.
- **F2 corrected — owner decision 2 claim.** The new Direct thread has no participants, so, as under ACS, it grants nobody beyond the
  message's owner. Decision 2 gives each such send its own thread (not one catch-all thread per sender); it does not widen who can see
  the message. Comments in `IThreadResolver.cs` and `CommunicationService.cs` corrected; reported to the owner.
- **F2 fixed — stale ACS comments** in `SendMessageAsync` (topic, server-minted token, echo), `BuildMessageDataverseRecordAsync`,
  `CreatePreparedRecordAsync`, `ResolveSentMessageThreadAsync`; test comment in `ThreadResolverSeamTests`. The dead transport
  fallback line was removed: the sender gets the stored request with no document ids (NFR-03 kept); the 10-name bounded line is now
  only an attachment-only message's stored body. Three attachment tests updated to that.
- **F2 fixed — missing tests:** strategy CreateNew vs Skip on the flag (`ThreadResolverTests`), the external post never sets the flag
  (`ExternalMessageSendTests`), a 1:1 send whose pair thread is not a strict Open pair gets a new Direct thread.
- **K1 (known limit):** a 503 after a create that committed but whose response was lost can lead the caller to resend a duplicate.
  The same holds for any create-then-respond API; no orphan is written before the create.
- **K2 → task 023:** client `communicationApi.ts` still documents `MESSAGE_NOT_RECORDED`; 023 removes it with the server enum. The
  composer must keep the draft on a 503.
- **K3 (left):** `tests/integration/auth/Communication/MessageAttachmentSecureSourceRuleTests.cs` Message sender double still returns
  an ACS-style id; nothing reads it. Removed with the ACS code in task 023.
rework: review F1 (internal-only floor) + doc corrections, one round task 022

## Gate review (uac-r2, two Opus passes, 2026-12-10) and the F2 fix (2026-12-11)

Nothing widens access. **F2 (fix before merge):** an unfiled Message not routed to a pair (2+ recipients, an address that is not an
active Spaarke user, an ambiguous address, a pair thread that is Private or not a strict pair, a routing fault) was readable by NOBODY:
the message is app-owned (146 E1 `KeepCreator`) and the new Direct thread was app-owned with no shares, so the Direct grant reached no
one, while the arrived fan-out still notified the recipients. Under ACS this shape failed with `CHANNEL_SEND_FAILED`; 63 of the 64
app-owned Direct threads on DEV come from it.

**Owner decision (2026-12-11): "Sender owns it"**, plus "a notice that it didn't reach the recipient, and why". Fix:
- `ThreadResolutionRequest.DirectThreadOwnerSystemUserId` (set with `CreateWhenNoChannelKey`, to the sender). `ThreadResolver`
  `CreateThreadAsync` → `OwnDirectThreadBy` owns a new anchor-less thread by that systemuser. Census: `PerUser` row (E2), like
  `DirectThreadAccessService.FindOrCreateDirectThreadAsync`. The existing Direct grant (thread owner + shares) shares the message to the
  sender. The message row itself stays app-owned (E1 unchanged).
- No `communication-arrived` emit for such a send (`SentMessageThread.SenderOnly`): nobody else can read it.
- `SendCommunicationResponse.RecipientsNotReached` (omitted when empty): one entry per address with `Reason`
  (`SEVERAL_RECIPIENTS`, `NOT_A_SPAARKE_USER`, `AMBIGUOUS_RECIPIENT`, `CONVERSATION_UNAVAILABLE`, `DELIVERY_FAILED`) and `Detail`
  text. Mapped from the pair-routing skip reason; `FindDirectPairThreadAsync` now returns that reason on every path (faults included).
  The sender's own address alone names nobody.
- Tests: 2-recipient send → thread owned by the sender, Direct grant once, no arrived, both addresses `SEVERAL_RECIPIENTS`; external
  address → `NOT_A_SPAARKE_USER`; Private pair → `CONVERSATION_UNAVAILABLE`; pair route → no entries; resolver owner only when named.
  Field-mapping's `DirectMessageRecipientStampTests` assertions "create names no owner" now read "owned by the sender".
- **Client display is not in this PR** (follow-up): `communicationApi.ts` parse + `ConversationView` notice, as for `attachmentsNotAttached`.

Gate known limits (uac-r2):
- **G-K1:** no idempotency key on a Message send; a lost 503/200 response can lead to a resend duplicate (same as K1 above).
- **G-K2:** every record-create fault answers the same 503 `message_not_saved`, transient or not.
- **G-K3:** a record-filed message joining a Private default thread stays internal-only and notifies nobody (fail closed). DEV has 0
  such threads today.
- **K4 (left, pre-existing):** if the new Direct thread's create itself faults (thread resolution is non-fatal, NFR-02), the
  message has no thread and even its sender cannot read it; logged with the correlation id. The response still names the
  recipients not reached.

## Dev verification (2026-12-11)

Candidate 78 (master a8eaba0ae6, with #4100) live on dev 17:51:15Z, uac-r2 GATE PASS. The owner sent a Message on dev at 5:31:55 PM local (12/11/2026); it saved and shows in the conversation (owner screenshot in session). Native sender verified on dev: the task-023 gate (assessment §6.1 step 3: "022 deployed to dev and verified") is met. The send was 1:1 (owner to a test user) and joined their existing Direct conversation (the 12/6 message is in the same thread), so the pair route is verified too.
