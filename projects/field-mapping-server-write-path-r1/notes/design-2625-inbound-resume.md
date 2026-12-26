# #2625 (DI-020): inbound mail, finish what was started. Design v2, 2026-12-25

Status: v2.3, code written (branch `fix/2625-inbound-mail-resume`); "Changes after the code review" at the end wins over the text above it. Design v2.2 was agreed by all four reviewers: messaging-communication-app-r4 (code owner), word-add-in-r1 (storage step), intake-pipeline-r1, unified-access-control-r2 (access; its AGREE on the final head is needed before the merge). Start from master after PR #4702. Two Opus reviews of the code. Everything here comes from reading master; nothing was run. Access-related conditions are kept in the shared side-session notes.

## Defects

1. `IncomingCommunicationProcessor.ProcessAsync`: anything that ends the run after the create leaves the row; the retry returns at step 1 or 3.5 and the later steps never run.
2. Failures in steps 5 and 6 are caught and logged; the message is marked read and the job reports success. **This is the main cause of missing files.** It includes attachments that Graph returned without content.
3. A blank internet message id has no unique key, and the Graph id check passes on a fault: two concurrent deliveries can create two rows.
4. `IncomingCommunicationJobHandler.IsRetryableException` knows few types; any other exception is dead-lettered on the first delivery, so a resume would never get its turn.

## Design

### Markers (`IIdempotencyService`, no new column or service), keyed on the Graph message id

All kept 14 days, so that a dead-lettered email that an administrator resubmits is still resumed: `serversend:yes|no`, `started`, `file:{key}`, `arrived`, `notified`, `alerted`, `finished`. Enrichment keeps the markers and times of `CommunicationPostSendJobHandler`.

- `serversend` is written before `started`, and `started` just before the create, so `started` implies that the answer is known.
- `file:{key}` is written after the document, its attachment row (not for the `.eml`) and its analysis and index enqueues, or when the file was filtered out. It also keeps a document that a person deleted from coming back.
- `container:{key}` is written before an upload, so that bytes left without a row can be found and logged.
- The stored name is hashed in the marker keys: no file name in the cache.
- `finished` is the LAST write of the run; the code comment says so (intake task 040 runs its step before it).

### Lock

- Held for the whole run: 5 minutes, owner = job id plus a per-run id, so a redelivery of the same job can't take it over while the first run works. Renewed before every file and every long step, enrichment included.
- Ownership is read back right after the acquire (it reads, then writes, so it isn't atomic).
- Not acquired: retry later. Deliveries wait 1, 2, 4 and 8 minutes (`JobContract.RetryDelay`), 15 minutes in all, so a dead run's lock expires in time.
- A renewal that answers false: ask `IsProcessingLockHeldAsync`. True: another run holds it, stop and retry. Otherwise go on; the per-file checks hold without the lock.

### Which way a delivery goes

| Row for this Graph id | Markers | What happens |
|---|---|---|
| none | any | first run |
| exists | `finished` | skip, as today |
| exists | `started`, not `finished` | **resume** |
| exists | neither | skip, as today, with a log line (older mail is never resumed) |
| the lookup failed | any | retry (today: treated as "none") |

Step 3.5 and the lost create race use the same table when the row they find carries THIS Graph id. When it carries another, the delivery is a copy in another mailbox: merge the mailbox and stop, as today.

### Storage step, the one point both paths reach

`StoreFilesAsync` holds steps 5 and 6. It returns `Complete` with the number of permanently refused files (0 = all stored), or `Incomplete` with the names.

**The plan** is made once per run, over the whole list, with the same result on every run: filtered files take no name (as today, so the " (n)" suffixes don't change), the fallback `attachment_{n}` uses the position in the list, and a file listed without content or size stays in the plan.

**Fixed ids.** `sprk_documentid` is derived from (communication id, step, planned stored name), on the first run too; the attachment row's id likewise. `InquiryReplyTodoCreator` does the same for its To Do. A repeated create then fails on the id instead of making a second row.

Per file, in this order:

1. Marker: skip.
2. **The document by its fixed id.** Only a real "does not exist" answer is absent; any other fault is `Incomplete`. Present counts as stored only when the row belongs to this email (`sprk_relatedcommunication`, or this email's attachment row names it); otherwise write nothing, `Incomplete`. Stored: nothing is uploaded or created, wherever its file is now (a refile moves it later, as a new item, and may rename it). A missing attachment row is added, looked up by `sprk_document`, never by item id; its owner is the email's owner at that moment if that is a team, else as created. Then the enqueues.
   Absent: look at the attachment row by its fixed id. If it already names a document (the on-demand archive makes documents without the fixed id), the file is stored.
3. Only then: the container from the row's present filing, through `ResolveContainerForContentAsync`. A permanent refusal (`IsPermanentContainerRefusal`) counts as done, as today; anything else is `Incomplete`.
4. `GetDriveItemByPathAsync` on the planned path. Null means Graph's 404 only; every fault, a container that is not ours included, is `Incomplete`, never "no item". An item without a row gets its rows only, after both checks of the on-demand archive (`CommunicationAttachmentItemRefusalAsync`, and `ItemAlreadyBoundAsync` with its repair); a refusal is `Incomplete`, not done. The same for the `.eml`. No item: upload with `ConflictBehavior.Fail`, never replace. After a conflict: wait briefly for the other run's document, else `Incomplete`.
5. `CreateEmailDocumentAsync`, unchanged, once. Owner and filing are read from the row again just before.

**Content.** An attachment listed without content is fetched on its own. Fails: `Incomplete`. Really 0 bytes: done, logged.

**`.eml`.** Step 6 takes the lock of the on-demand archive (`AcquireArchiveLockAsync`). An archive the server made for this communication counts as done (its stored name starts with the communication id); the user's own saved `.eml` doesn't.

### Other steps on a resume

| Step | On a resume |
|---|---|
| 3.6 to 3.8, 4.5 association and owner | not decided again. Exception: the row was never judged (association status and all regarding fields empty); then 3.6 to 3.8 and 4.5 run, conditional on the row version; a changed version means somebody else decided, no second try. With the server-send answer unknown, the attachment text stays out of the match |
| 4.6 thread | only when the row has none; a new thread is private when the email is under a service request |
| 4.6b internal-only | never lowered on a resume; logged |
| verified server send | from the marker. Unknown: store nothing, log an Error, tell the administrators once, finish; no retry |
| mailbox merge, archive link, participants, inquiry To Do, mark as read | repeat. The To Do's id is derived from the service request, checked |
| arrived signal, "email received" notice | once, by marker |
| enrichment | once, by marker plus the existing review-row check. If it still has to run, the attachment text is extracted again for it (not for association; the verified server send exception stays) |

### Failures and end states

- One neutral exception type, "inbound email unfinished", with a reason: storage incomplete, lookup failed, lock not acquired, or any other failure after the create except cancellation. The handler answers `Failure` until `IsFinalDelivery`. A host stop is redelivered, not dead-lettered.
- Storage incomplete is thrown at the very end, after enrichment: a file that can't be stored must not hold back the email. The message is then NOT marked read.
- Last delivery: the email stays filed, the job is dead-lettered with an Error naming the communication and the number of missing files, and the administrators in `OwnershipHoldAlertUserIds` are told once per email (`alerted`); not for "lock not acquired". With no administrators configured, the Error is the only alert, as for the hold today. **A file that can never be stored ends as "filed, with a visible gap", never as silent success.**
- A row lookup that still fails on the last delivery means the email is not in Spaarke at all: the administrators are told, with its own text.
- Alert and dead-letter text: fixed wording, the count and the communication's id; no subject, sender, file name or record name. A link only through the existing check that the recipient can read the email. Log lines: ids and counts, no file names.
- The backup poll normally doesn't list such an email again. The delta reconciliation does when the message changes; that gives one more bounded series of tries, without a second alert.
- The message is gone from the mailbox on a resume: Error in the log, finish, no retry.

## Changes after the code review (v2.3, 2026-12-26)

- **Markers per row.** `file`, `container`, `arrived`, `notified` and `alerted` also carry the communication id, so an email whose row was deleted and that is delivered again starts over. Before the create, `finished` and the opposite `serversend` answer are cleared; a clearing that fails is a retry (reason `NotStarted`), nothing is created.
- **Unreadable is not absent.** When neither state marker is seen, the cache must answer with this run's own lock before "none" is believed, after one more read; otherwise the delivery is retried (reason `StateUnknown`). The same for `serversend`. A run that ends unfinished writes its start markers again.
- **Consequence:** while the cache is down, new inbound mail is retried and then dead-lettered with an alert, instead of being filed without a way to resume it.
- **Message gone** is only Graph's `ErrorItemNotFound`, and the administrators are told once. Any other 404 is retried.
- **Attachment list.** A message that says it has attachments but lists none, or whose list is cut, has its list read on its own, page by page. A list that cannot be read stores nothing: `Incomplete`. Files are handled in the order of their attachment ids, so names are the same on every run.
- **The `.eml` is archived whole.** Attachments still without content are fetched first; one that cannot be fetched leaves the `.eml` for the next run.
- An email archive whose file is gone does not count as an archive.
- The number of missing files is told as "up to n".

## Not covered

- A lost cache entry gives today's behaviour for that email.
- Two deliveries at the same moment with a blank internet message id can still make two rows in a very small window.
- Bytes uploaded without a row stay in the old container when the email was refiled in between; logged with ids.
- A person who deletes a stored document while its marker is lost gets it back once.
- Attached emails and links (`ItemAttachment`, `ReferenceAttachment`) are not stored today and still aren't; now logged.

## Component justification (CLAUDE.md §11)

New: one exception type and methods in the existing processor. Existing: the hold's exception is about ownership and says nothing was written, which would be untrue here. Without them a missing file keeps being reported as success.

## Tests

- A stop after each step from the create on, then a redelivery; a stop between the `.eml` document and its enqueues; a host stop is redelivered.
- An unknown exception after the create is retried and resumed.
- With the file marker missing: refiled and not yet moved; moved under a changed name; renamed document; file edited between the runs. No second document, nothing overwritten.
- The fixed id passes through `CreateFiling` unchanged; two files with one name; a kept file that shares a name with a filtered one.
- Refiled between the runs; made internal-only between the runs.
- Container unreadable, then readable; permanent refusal finishes and is counted; a 0-byte attachment finishes without an alert.
- One failing file: `Failure`, others stored once, not marked read; last delivery dead-letters and alerts once, also when listed again.
- A second delivery during the first; the same job redelivered during a long step; a renewal that fails on a cache fault; two deliveries with a blank internet message id; a copy in another mailbox only merges.
- A resubmission after 4 days resumes; an old row without markers is left alone; a row lookup fault retries.
- Notice, arrived signal and enrichment run once; a resume where enrichment had not run still finds an attachment-only task.
- An on-demand archive between the runs gives no second archive; a user's own `.eml` doesn't stop step 6.
- "Not owned" and a Graph 403 on the path lookup are both `Incomplete`; all markers lost plus refiled or renamed stores no second copy; never judged with the server-send answer unknown; alert, dead-letter and log text hold no names.
- A row under the fixed id that belongs to another email is not taken as stored; an on-demand archive of an attachment between the runs, then a refile, makes no second document.
- A normal email behaves as before.

## Other branches on this file (checked 2026-12-25)

- spaarke-ip-module-r1 (PR #4702, not merged): one more code in `IsPermanentContainerRefusal` and a log text. Fits; a small merge.
- spaarke-legal-ai-accelerator-r1, unified-access-control-r2: only merges of master. intake-pipeline-r1: planned tasks 040 and 042 build on this fix.
