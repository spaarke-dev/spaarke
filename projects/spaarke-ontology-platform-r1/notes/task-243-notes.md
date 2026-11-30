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
