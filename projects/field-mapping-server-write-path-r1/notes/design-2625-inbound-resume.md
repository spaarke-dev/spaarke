# #2625 (DI-020): inbound mail, resume after a stop. Design notes, 2026-12-25

Status: input gathered, not yet a design, no code. messaging-communication-app-r4 owns the code and agreed that this project does it; it reviews. Asked on 2026-12-25: unified-access-control-r2 (owner, container), word-add-in-r1 (document filing). Its branch has no real difference in this file.

## Defects (read on master, nothing run)

1. `IncomingCommunicationProcessor.ProcessAsync`: a stop, throw or cancel after the create leaves the row; the retry returns at step 1 (Graph id exists), or at step 3.5. Attachments, .eml archive and later steps never run. The backup poll and the delta reconciliation only enqueue the message again.
2. A blank internet message id has no unique key; the Graph id check is check-then-act and passes on a fault: two concurrent deliveries can create two rows.
3. Related: a failed attachment or .eml upload is only a Warning, then the message is marked read and the job reports success.

## Direction (messaging-r4's advice)

- No new column. Copy `CommunicationPostSendJobHandler`: `IIdempotencyService` markers and a processing lock.
- "Started" marker before the create, "finished" at the end; resume only on started without finished. Rows without markers (older mail, lost cache) are left as today, perhaps with a Warning.
- Lock for the whole run, keyed on mailbox and Graph id. It fails open on a cache fault: it narrows defect 2, it does not remove it.
- Step 3.5 needs the same check as step 1.
- Owner and filing on resume from the stored row, no new association decision.
- Not safe to repeat: attachment rows and documents, the .eml document (names repeat, uploads overwrite), communication-arrived, the email-received notification, enrichment (at most once: it can create a second task).
- An absent document proves nothing: signature images are filtered, accounts can opt out of archiving, a verified server send files nothing, a refused container is skipped on purpose.

## Tests

Stop after the create, after the first attachment, after the archive, each with a redelivery; two deliveries at once with a blank internet message id; an old row without markers is left alone; enrichment runs once.

## Open

- uac-r2 and word-add-in-r1's answers. Whether defect 3 is in scope.
