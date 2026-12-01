# Task 243 notes: a sent email's Internet-Message-Id is stored (DI-184, #3414)

## Graph finding (Microsoft Learn), and the option chosen

Question: does Graph accept and KEEP a client-set `internetMessageId` on `POST /sendMail`, or on a draft that is then sent (Option A)?

What Learn says, and what it does not:

- Message resource, properties table (https://learn.microsoft.com/en-us/graph/api/resources/message?view=graph-rest-1.0): `internetMessageId` is "The message ID in the format specified by RFC2822" with no writability note. Its neighbours `id` and `internetMessageHeaders` are marked "Read-only"; this one is not, so the table neither confirms nor denies that a client value is kept. The same page says custom headers must start with `x-`.
- sendMail (https://learn.microsoft.com/en-us/graph/api/user-sendmail?view=graph-rest-1.0): the body is a `message` object and `saveToSentItems`; nothing about the id.
- Create message (https://learn.microsoft.com/en-us/graph/api/user-post-messages?view=graph-rest-1.0): the request body is "a JSON representation of message object"; nothing about the id.
- How a send is processed (https://learn.microsoft.com/en-us/graph/outlook-things-to-know-about-send-mail): Graph returns 202 at step 1, when the message is a draft in the sender's Drafts folder, and "Most of the steps (steps 2 to 7) take place after the method response is returned". Transport "serializes the message properties to construct MIME content" (step 3) and only then moves the message to Sent Items (step 4).
- Outlook add-in docs (https://learn.microsoft.com/en-us/javascript/api/outlook/office.messageread, `internetMessageId`): "In the Sent Items folder, the internetMessageId may not be available yet on recently sent items." This is the same lag, from the Exchange side.

Conclusion: Learn is silent on whether a client-set id is accepted and kept, and the send-processing page shows transport builds the MIME after the 202. Option A is NOT proven, so the result must not rely on it.

**Option B chosen**: repeat the existing Sent Items lookup only when it misses. This also explains the dev evidence (202 at 15:30:33.573Z, lookup 0.22 s later, empty): step 4 had not happened yet.

Schedule (`EmailChannelSender.SentItemsRetryDelays`, `SentItemsCaptureBudget`):

- Three attempts: the first immediately, then after 1 s, then after 1.5 s. Waiting is at most 2.5 s.
- Budget: a repeat starts only if its wait ends within 3 s of the first lookup, so slow Graph lookups cannot stretch the request. The only unbounded part is one in-flight lookup, as before.
- A Graph error is not a miss: it ends the capture at once (no wait, no retry), with the existing "capture failed (non-fatal)" warning.
- A capture that finds nothing logs ONE warning ("not found in Sent Items"), not one per attempt.
- Same query on every attempt (task 214's `sentDateTime ge ... and subject eq '...'`, `$orderby sentDateTime desc`, `$top 3`); subject escaping unchanged.
- System mail (not saved to Sent Items) still does no lookup and no wait.
- Both paths: `sendMail` (`/me` and `/users/{sender}`) and the threaded reply's draft send share `TryCaptureInternetMessageIdAsync`.

The 3 s limit of the task's escalation rule holds (2.5 s of waiting, 3 s budget). The wait is a guess at Exchange's move to Sent Items: the main session confirms on dev that the id is stored. If dev still misses at 2.5 s, the answer is not a longer wait on this route (the 3 s limit) but a different design; see below.

## Deferred post-send (ISS-010 part E)

`DeferPostSend` is set by `BudgetInquiryExecutor`, `DecisionActionExecutors` and `AssignTaskNotifier`. It defers only the tail after the send: thread, archive, enrichment, participant index, arrived. `CommunicationService` still calls the channel sender inline and stamps `sprk_internetmessageid` inline (step 5b); `CommunicationPostSendJobHandler` says the stamp "already ran in the request". The job is app-only and has no sender context. A user-mode (`/me`, OBO) send could not be read back from a queue job, and an app-only read of the sender's mailbox would need mailbox access the user-mode path does not use. So the retry stays in `EmailChannelSender`, inline, and its wait (at most 2.5 s, only when Sent Items lags) is added to the decision commit route's latency (ISS-010 #3184). Moving the capture into the job is a separate design (a new job payload and mailbox access), not done here.

## Tests

`tests/unit/domain/Communication/EmailChannelSenderInternetMessageIdCaptureTests.cs` (28 cases). The sender takes an optional `TimeProvider` (DI supplies `TimeProvider.System`, already registered by the Communication module; no new registration). The tests' clock advances only when the sender waits, so the retry schedule is asserted as data and nothing sleeps.

## Fix round 1

- F2: tests that build the real `EmailChannelSender` over a Graph fake whose Sent Items read finds nothing now pass `InstantTimeProvider` (a clock whose timers fire at once): `CommunicationChannelTestFactory`, `ServerSendMarkerTests`, `EmailChannelSenderSendOutcomeTests`. Before: 279 tests of the `Communication` filter took 2 s or more, 182 of them 2.4 to 3.3 s on the retry's real wait (`CommunicationServiceTests` 22 tests, 25.9 s total; `AssociationMappingTests` 42, 109.2 s; `CommunicationIntegrationTests` 24, 22.4 s; `DataverseRecordCreationTests` 78, 201.2 s). After: the same classes take 1.9 s, 2.0 s, 1.3 s and 4.8 s, and no test is left in the 2.4 to 3.3 s band.
- F1: once the channel sender returns success, `CommunicationService` writes the send count, the `sprk_communication` record and the Internet-Message-Id stamp on `CancellationToken.None` (shared-mailbox and user paths), so a caller that cancels during the capture's wait cannot leave a delivered email with no row.
- The 2.5 s cap is PER EMAIL: a bulk send of 50 emails with Sent Items lagging on each waits up to 50 x 2.5 s.

## Finding 3 (same-subject sends), tagging each send: stopped here, BUILT in round 3 (below)

Owner direction was to tag each send with one single-value extended property and match on it. Microsoft Learn (checked 2026-11-30):

- Reading/filtering: https://learn.microsoft.com/en-us/graph/api/singlevaluelegacyextendedproperty-get documents `GET /me/mailFolders/{id}/messages?$filter=singleValueExtendedProperties/Any(ep: ep/id eq '{id}' and ep/value eq '{value}')` (string type: eq, ne, contains, startswith) with Mail.Read. Every example uses it alone; combining it with `sentDateTime`/`subject` or with `$orderby` is not documented.
- Setting: https://learn.microsoft.com/en-us/graph/api/singlevaluelegacyextendedproperty-post-singlevalueextendedproperties documents creating the property on a NEW message with `POST /me/messages` (a draft) and on an existing one with `PATCH`, and lists the permission as **Mail.ReadWrite** (delegated and application), not Mail.Send. The sendMail page (https://learn.microsoft.com/en-us/graph/api/user-sendmail) lists Mail.Send only and says nothing about extended properties in its `message`.

So: carrying the property in the `sendMail` payload is not documented, and the documented permission to create it is Mail.ReadWrite. The documented route is a draft created with the property and then sent (`POST /messages` then `POST /messages/{id}/send`), which changes the send itself (task 191's classification of a sendMail failure, who creates what in the mailbox). Stopped and reported to the coordinator per the escalation rule.

## Fix round 3: per-send tag (D-239, owner option A)

Owner decision 2026-11-30: "Tag in sendMail, verify on dev". Option A is built: the tag goes in the sendMail payload. **This relies on undocumented behaviour, accepted by the owner and verified on dev after deploy.** What Microsoft Learn says, for the record:

- https://learn.microsoft.com/en-us/graph/api/singlevaluelegacyextendedproperty-post-singlevalueextendedproperties documents creating a single-value extended property on a new message (`POST /me/messages`, a draft) and on an existing one (`PATCH`). It lists Mail.ReadWrite.
- https://learn.microsoft.com/en-us/graph/api/user-sendmail lists Mail.Send and does not mention extended properties in its `message`. So whether sendMail keeps `singleValueExtendedProperties` is not documented; the dev check decides it.
- https://learn.microsoft.com/en-us/graph/api/singlevaluelegacyextendedproperty-get documents the read filter `singleValueExtendedProperties/Any(ep: ep/id eq '{id}' and ep/value eq '{value}')` with Mail.Read. Every example uses it alone, so the lookup uses it alone: `$select=internetMessageId`, `$top=1`, no `$orderby`, no `sentDateTime`, no `subject`.

Built (all in `EmailChannelSender`):
- One constant `SendTagPropertyId = "String {b73a9cb9-6354-40d9-87e7-71ae88fcae81} Name SpaarkeSendTag"` (the GUID is a namespace generated once; the name is `SpaarkeSendTag`). The value is `Guid.NewGuid()` per send and nothing else: no record id, user, address or correlation id.
- sendMail, both modes (`/me`, `/users/{from}`): the tag is on `message.singleValueExtendedProperties`. Reply path: the tag is on the draft **PATCH** the code already makes (an extended property on a draft is the documented PATCH), not on createReply, so no new Graph call, and a reply sends the tag on exactly one request. System mail: no tag, no lookup (unchanged).
- Lookup: filters on the tag's id and value. FAIL SAFE: if Graph or Exchange drops the tag, the lookup finds nothing and the capture returns null with one warning; there is no subject fallback. The bounded retry (0 s, +1 s, +1.5 s) and the 3 s budget per email are unchanged.
- Removed: `BuildSentItemsFilter(subject, sendStartedUtc)`, `SentItemsLookupMargin` and the `sendStartedUtc` plumbing (nothing else used them), with the task-214 filter tests that asserted the `sentDateTime ge ... and subject eq` shape and the fake's InefficientFilter rule (the rule applies to `$orderby`, which the lookup no longer uses). The new filter is `BuildSendTagFilter`.
- No new permission: sendMail stays on Mail.Send; the read uses the Mail.Read already consented.
- The existing exact-payload regression (`Intake10_1_Item7`, "same sendMail request as before") now checks the one tag and removes it before the exact comparison.

Dev check (after deploy), as set in fix round 4: see "Dev check" at the end of this file.

## Fix round 4: a refused tag must not cost the email

Risk found by review: if Graph answers sendMail (or the reply's draft PATCH) with a settled 400 because of the extended property, nothing is delivered and every non-system email would fail with GRAPH_SEND_FAILED, so the best-effort capture would break the send.

- Fix (`EmailChannelSender`): a 400 that task 191's classification calls settled (SendOutcome NotSent), on a request that carried the tag, is retried ONCE without the tag, on a fresh `NoTransientRetryOption`. One Warning says the tag was refused (correlation id, Graph error code and mode; no address or other id). The capture lookup is then skipped (no tag to find) and the result has no id. If the untagged attempt fails too, that failure is classified and thrown exactly as today.
- Reply path: the 400 can only come from the draft PATCH (nothing is sent before it), so the PATCH is repeated once without the tag on the same draft (the draft is kept, createReply is not repeated).
- Not retried: 401, 403, 429, any 5xx, 408 and any unknown outcome. The task 191 classification (`NoTransientRetryOption`, `SendOutcome`) is unchanged for everything else.
- Existing test change: `A400OnSendMail_IsNotSent` now sees two sendMail requests (tagged, then untagged) and the same NotSent failure.
- Doc nit: the "Relocated verbatim" comment on `TryCaptureInternetMessageIdAsync` said the code was unchanged; it now says what changed.

## Dev check (owner option A relies on undocumented behaviour)

After deploy, on dev:
- (a) sendMail answers 202 in BOTH `/me` (OBO) and `/users/{sender}` (app-only) modes, for a tagged send.
- (b) `sprk_internetmessageid` is stored on a sent budget inquiry's `sprk_communication` row, with no "Internet-Message-Id not found in Sent Items" warning for it.
- (c) The lookup's duration as observed (time from the 202 to the id found; the wait is at most 2.5 s inside a 3 s budget).
- (d) No "Graph refused the send tag" warning. If it appears, Graph refuses the property on sendMail: the send still goes out untagged, with no id, and the next step is the documented draft route (Mail.ReadWrite, which changes the send), an owner decision.
