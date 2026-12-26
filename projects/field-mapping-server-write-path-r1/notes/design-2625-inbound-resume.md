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

## Decided with unified-access-control-r2 (2026-12-25; its full rules are in the shared side-session notes folder, `fm-2625-inbound-resume-uac-r2-rules-2026-12-25.md`)

- Defect 3 is in scope and is the main cause: "finished" only when every file is stored, filtered out or permanently refused; anything else fails the run, so it is retried.
- Everything on resume comes from the stored row as it is then. A file that has its document row is never uploaded again; never match on the document's name.
- Markers keyed on the Graph message id; "finished" lives at least as long as "started"; "started" a few days. A delivery that doesn't get the lock is retried, not completed; the per-file checks must hold without the lock.
- To check: is the inquiry To Do step idempotent?
- Review: messaging-r4 and word-add-in-r1 see the design; two Opus passes on the code; uac-r2's AGREE before the merge.

## Open

- word-add-in-r1's answer (a stable key per attachment document; running the filing step twice).
- intake-pipeline-r1 (lists the file in `projects/INDEX.md`): asked on 2026-12-25 whether it has work on it.

## Other branches on this file (checked 2026-12-25)

- spaarke-ip-module-r1 (PR #4702, not merged): one more code in `IsPermanentContainerRefusal` and a log text. The design uses `IsPermanentContainerRefusal` for "permanently refused" and adds no list of its own, so the two fit together; expect a small merge.
- spaarke-legal-ai-accelerator-r1 and unified-access-control-r2: only merges of master, no difference.
