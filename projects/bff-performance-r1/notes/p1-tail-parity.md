# P1 — post-send tail parity: inline vs `CommunicationPostSend` job (task 020)

> Base: `work/bff-performance-r1` @ 6c55b44b63. Inline tail = `CommunicationService.SendAsync` (shared mailbox) and
> `SendAsUserAsync` (user mode), steps 5c–8. Job = `CommunicationPostSendJobHandler`. "Before" is the job as it was;
> "after" is this task. Task 021 (not this task) decides which sends defer and moves the enqueue after the attachment rows.

## Stage by stage

| Stage | Inline (reference) | Job before | Job after (task 020) | Caller token? |
|---|---|---|---|---|
| Thread | `ResolveOutboundThreadAsync(request)`: explicit `ThreadId` → stamp it; else find-or-create | Skipped when the row has a thread; else find-or-create **without** the send's `ThreadId` (a respond-into-thread send would join/mint another thread) | Skipped when the row has a thread (unchanged); else the payload's `ThreadId` is stamped, as inline | No (app-only Dataverse) |
| .eml archive decision | `ShouldArchiveOutgoing` (ArchiveToSpe or D-217 filed) && sender opt-in | Payload `Archive` (same decision, made in the request) | Unchanged | No |
| .eml embed | The bytes just sent (`sentAttachments`), narrowed by their source documents | Row-based embed (`FetchEmlAttachmentsForEmbedAsync`) reads `sprk_graphitemid` on the attachment rows; an outgoing send's rows carry only `sprk_document`, so the .eml had **no attachments** | **Review fix (#archive-pin):** the payload's `SentAttachments` — document ids in send order, each with the file version it sent — read again at exactly those versions through the send's own `DownloadAndBuildAttachmentsAsync` (app-only SpeFileStore, same pointer check), same narrowing. The attachment rows are not read. A recorded version that cannot be read → 409 `ATTACHMENT_VERSION_UNAVAILABLE` → poisoned → the archive bell at once, nothing archived. **Task 022 (#4044):** each pin also records the drive item the send read (`DriveItemId`); a row that points at another item by job time, or a pin with no item id (queued before the member existed), is the same 409 before any byte is read | No (app-only SPE + Dataverse) |
| On-demand attachment pass (`ArchiveExistingAttachmentsAsync`) | Never runs | Always ran (a no-op for outgoing rows, which already name a document, but not the inline rule) | Not run for a sent email (on-demand route unchanged) | — |
| Attachment documents (copies) | Only when `ArchiveToSpe` and the .eml archived: `ArchiveOutboundAttachmentsAsync`, on `CancellationToken.None` | **Never** | Only when the payload's `ArchiveAttachments` (= request `ArchiveToSpe`): the same `ArchiveOutboundAttachmentsAsync`, of the recorded versions. **Review fix F4:** on `CancellationToken.None` as inline; a redelivery that finds the .eml archived creates only the copies not made yet (counted per name from the existing copy documents) | No |
| D-217 filed send without ArchiveToSpe | .eml (embedding the sent attachments) alone; no attachment documents | .eml without attachments | .eml embedding the sent attachments; no attachment documents | No |
| Requester (ownership, `CreatedByPerson`) | Shared mailbox `RecordRequester.OfCaller(user)`; user mode `OfObjectId(oid)` — both `(SystemUserId: null, ObjectId: caller oid)` | `RecordRequester.Of(objectId: payload oid)` — the same `(null, oid)` | Unchanged; now proven by test, and passed to the copies too | No |
| Archive failure signal | `archivalWarning` in the response (to the caller = the sender) | One bell to `sprk_sentby` (else payload sender, else oid lookup) after the final delivery (D-216, accepted 2026-12-08) | Unchanged | No |
| Document Profile enqueue | .eml + each copy | .eml | .eml + each copy (inside `ArchiveOutboundAttachmentsAsync`) | No |
| Enrichment | `EnrichAsync(..., archivedDocumentId)`; shared mailbox skips system mail; user mode skips a server send with `SkipEnrichment`/`OwnerFollows` | `Enrich` = no system mail and no server send | Unchanged (see note 2) | No |
| Participant index / arrived | Once | Idempotent / once per marker | Unchanged | No |

**Escalation check (POML trigger 1):** no stage needs the caller's token. Every tail step is app-only: the document reads
(`IDocumentDataverseService`), the SPE download and uploads (`SpeFileStore` app-only methods), the pointer check, ownership,
thread, enrichment and participant index. The only caller-token reads on the send path (`SendTimeFieldMapping`, the OBO
Graph send) run before the send and stay in the request.

**Escalation check (trigger 2):** today's deferred server senders (Assign Task, budget inquiry, decision send-email /
send-reminder) send no attachments and no thread (the `DeferPostSend` guard refuses both), so for them the new payload members
are `ArchiveAttachments` = their `ArchiveToSpe` (no attachment rows → no copies) and `ThreadId` = null (find-or-create, as
before). The archive embeds nothing, as before (review fix: `SentAttachments` is null for them, so no attachment query and no
download runs). Their tests pass unchanged; a literal pre-020 payload is tested to run as before.

## Notes for task 021

1. The enqueue must move after `CreateAttachmentRecordsAsync` (FR-01 acceptance; the job itself no longer reads the rows). Build
   the payload with `CommunicationService.PostSendPayloadFor` (the tests use it); the send passes its attachment sources, so the
   payload carries `SentAttachments`. The send records each version only when `DeferPostSend` is set (`recordVersions`): two
   extra app-only version reads per attachment, before and after its download. Lifting the guard in 021 makes that code live;
   021 adds the end-to-end test that a deferred send's payload carries the versions it read.
1a. In-memory server attachments (`ServerSend.Attachments`) have no source document and cannot be pinned; a send with them must
   keep its tail inline.
2. `Enrich` follows the shared-mailbox rule (no system mail, no server send). If 021 ever defers a user-mode server send
   without `SkipEnrichment`/`OwnerFollows`, the inline path enriches it and the payload says no; today the guard refuses any
   server send, so nothing differs.
3. A source document deleted between the send and the job fails the job's archive (retried, then the bell), where inline
   the bytes were already in memory. A recorded version that is gone (or was not recorded) bells at once. Known limit; fails
   visible. The .eml's attachment file NAME is the file's current name (only the content is pinned; the payload carries ids
   and versions only).
4. Redelivery: a redelivery that finds the .eml archived makes only the copies still missing; the copy uploads also refuse an
   existing file (`ConflictBehavior.Fail`). The copies run on `CancellationToken.None`, so a host stop does not cut them short.
5. Merge note: master's #3907 (task 158) changed `ArchiveExistingAsync`'s row read and removed `filedCommunication:` from the
   same `ArchiveToSpeAsync` call this task extends — a one-line textual conflict when master is merged into the project branch.
