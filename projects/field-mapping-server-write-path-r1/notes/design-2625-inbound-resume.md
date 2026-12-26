# #2625 (DI-020): inbound mail, finish what was started. Design v1, 2026-12-25

Status: out for review, no code. v1.1: intake-pipeline-r1's four remarks are in (no objection). Code owner: messaging-communication-app-r4 (agreed that this project does it; reviews). Also asked to read: unified-access-control-r2 (AGREE needed before the merge), word-add-in-r1, intake-pipeline-r1. Everything here comes from reading master; nothing was run. Access-related conditions agreed with unified-access-control-r2 are part of this design and are kept in the shared side-session notes, not here.

## Defects

1. `IncomingCommunicationProcessor.ProcessAsync`: anything that ends the run after the create leaves the row; the retry returns at step 1 or 3.5 and the later steps never run.
2. Failures in steps 5 and 6 are caught and logged; the message is marked read and the job reports success. **This is the main cause of missing files.** It includes attachments that Graph returned without content.
3. A blank internet message id has no unique key, and the Graph id check passes on a fault: two concurrent deliveries can create two rows.
4. `IncomingCommunicationJobHandler.IsRetryableException` knows few types; any other exception is dead-lettered on the first attempt. Letting step 5 or 6 throw is therefore not enough.

## Design

### Markers and lock (`IIdempotencyService`, no new column or service), keyed on the Graph message id

| Marker | Set | Kept |
|---|---|---|
| `started` | just before the create | 3 days |
| `serversend:yes` / `serversend:no` | with `started` | 3 days |
| `file:{storedName}` | after the file's document, its attachment row (not for the `.eml`) AND its analysis and index enqueues, or when it was filtered out | 7 days |
| `arrived`, `notified` | just before sending | 7 days |
| `enrich-started`, `enriched` | as in `CommunicationPostSendJobHandler` | 15 and 7 days |
| `finished` | the LAST write of the run, only when storage is complete; the code comment says so (intake task 040 runs its step before it) | 7 days |
| `alerted` | when the administrators were told | 7 days |

- Lock for the whole run, owner = job id, 10 minutes, renewed between files. Not acquired: the job fails and is retried, never completed.
- The lock and the markers fail open on a cache fault, so the per-file checks below must hold without them.

### Which way a delivery goes

| Row for this Graph id | Markers | What happens |
|---|---|---|
| none | any | first run |
| exists | `finished` | skip, as today |
| exists | `started`, not `finished` | **resume** |
| exists | neither | skip, as today, with a log line (older mail is never resumed) |
| the lookup failed | any | fail and retry (today: treated as "none") |

Step 3.5 and the lost create race use the same table when the row they find carries THIS Graph id. When it carries another, the delivery is a copy in another mailbox: merge the mailbox and stop, as today.

### Storage step, the one point both paths reach

`StoreFilesAsync(communicationId, ...)` holds steps 5 and 6 and returns `Complete` with the number of permanently refused files (0 = all stored), or `Incomplete` with the names. First run and resume call the same code. Before each file, in this order:

1. Marker `file:{storedName}`: skip.
2. Container from the row's present filing, through `ResolveContainerForContentAsync`. A permanent refusal (`IsPermanentContainerRefusal`) counts as done, as today; anything else is `Incomplete`.
3. `GetDriveItemByPathAsync` on the path the first run used.
   - Item and document row (by `sprk_graphitemid`): nothing is uploaded or created; a missing attachment row is added.
   - Item, no document row: create the rows only.
   - No item: upload with `ConflictBehavior.Fail`, never replace. A conflict means another run got there first: look up again.
4. Create the document through `CreateEmailDocumentAsync`, unchanged. Owner and filing are read from the row again just before.

Names are planned for the whole list up front, so " (n)" suffixes don't depend on what is already stored. The document's name is never used as a key. The user's own saved `.eml` doesn't count as step 6's archive. For intake-pipeline-r1: the loop knows "created now" from "already there", and the analysis and index enqueues are reached for both when the marker is missing (their keys make a repeat safe).

An attachment listed by Graph without content is fetched on its own; if that fails, it is `Incomplete`, not absent.

### Other steps on a resume

| Step | On a resume |
|---|---|
| 3.6 to 3.8, 4.5 association and owner | not decided again. Exception: the row was never judged (association status and all regarding fields empty); then 4.5 runs, conditional on the row version |
| 4.6 thread | only when the row has none |
| 4.6b internal-only | never lowered on a resume; logged |
| verified server send | from the marker. Unknown: store nothing, log an Error, finish |
| mailbox merge, archive link, participants, inquiry To Do, mark as read | repeat. The To Do's id is derived from the service request (`InquiryReplyTodoCreator`), checked |
| arrived signal, "email received" notice | once, by marker |
| enrichment | once, by marker plus the existing review-row check |

### End states

- `Incomplete`: a new exception type; the handler answers `Failure` until `IsFinalDelivery`, through the path `HoldAsync` already uses. The message is NOT marked read. The backup poll is not a further retry: it moves past what it enqueued and lists an unread message again only after a restart, a lost cursor or on another instance (intake-pipeline-r1's reading).
- Last delivery and still incomplete: the email stays filed. The job is dead-lettered with an Error naming the communication and the count of missing files, and the administrators in `OwnershipHoldAlertUserIds` are told, once per email (`alerted`), also when the poll lists it again. **So a file that can never be stored ends as "filed, with a visible gap", never as silent success.** An intake step may start at that point if its own rules allow it.
- The message is gone from the mailbox on a resume: Error in the log, finish, no retry.
- The arrived signal, notice, To Do and enrichment don't wait for storage: a file that can't be stored must not hold back the email.

## Not covered

- A lost cache entry gives today's behaviour for that email.
- Two concurrent deliveries with a blank internet message id during a cache fault can still make two rows.
- Bytes uploaded without a row stay in the old container when the email was refiled in between; logged with ids.
- Attached emails and links (`ItemAttachment`, `ReferenceAttachment`) are not stored today and still aren't; now logged.

## Component justification (CLAUDE.md §11)

New: one exception type and one method in the existing processor. Existing: `HoldAsync`'s exception is about ownership and says nothing was written, which would be untrue here. Without them a missing file keeps being reported as success.

## Tests

- A stop after each step from the create on, then a redelivery.
- Two files with one name; a file edited between the runs is not overwritten; a renamed document is not duplicated.
- Refiled between the runs; made internal-only between the runs.
- Container unreadable, then readable; permanent refusal finishes.
- One failing file: `Failure`, others stored once, not marked read; last delivery dead-letters and alerts.
- A stop between the `.eml` document and its enqueues; a permanently refused file is counted in the result.
- A dead-lettered email listed again alerts once.
- Second delivery during the first; two deliveries with a blank internet message id; a copy in another mailbox only merges.
- Old row without markers is left alone; row lookup fault retries.
- Notice, arrived signal and enrichment run once.
- Existing behaviour for a normal email is unchanged.

## Other branches on this file (checked 2026-12-25)

- spaarke-ip-module-r1 (PR #4702, not merged): one more code in `IsPermanentContainerRefusal` and a log text. Fits; a small merge.
- spaarke-legal-ai-accelerator-r1, unified-access-control-r2: only merges of master. intake-pipeline-r1: planned tasks 040 and 042 build on this fix.
