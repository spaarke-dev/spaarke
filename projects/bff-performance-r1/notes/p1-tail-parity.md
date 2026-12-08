# P1 — post-send tail parity: inline vs `CommunicationPostSend` job (task 020)

> Base: `work/bff-performance-r1` @ 6c55b44b63. Inline tail = `CommunicationService.SendAsync` (shared mailbox) and
> `SendAsUserAsync` (user mode), steps 5c–8. Job = `CommunicationPostSendJobHandler`. "Before" is the job as it was;
> "after" is this task. Task 021 (not this task) decides which sends defer and moves the enqueue after the attachment rows.

## Stage by stage

| Stage | Inline (reference) | Job before | Job after (task 020) | Caller token? |
|---|---|---|---|---|
| Thread | `ResolveOutboundThreadAsync(request)`: explicit `ThreadId` → stamp it; else find-or-create | Skipped when the row has a thread; else find-or-create **without** the send's `ThreadId` (a respond-into-thread send would join/mint another thread) | Skipped when the row has a thread (unchanged); else the payload's `ThreadId` is stamped, as inline | No (app-only Dataverse) |
| .eml archive decision | `ShouldArchiveOutgoing` (ArchiveToSpe or D-217 filed) && sender opt-in | Payload `Archive` (same decision, made in the request) | Unchanged | No |
| .eml embed | The bytes just sent (`sentAttachments`), narrowed by their source documents | Row-based embed (`FetchEmlAttachmentsForEmbedAsync`) reads `sprk_graphitemid` on the attachment rows; an outgoing send's rows carry only `sprk_document`, so the .eml had **no attachments** | Source documents named by the attachment rows, downloaded again through the send's own `DownloadAndBuildAttachmentsAsync` (app-only SpeFileStore, same pointer check and limits), same narrowing | No (app-only SPE + Dataverse) |
| On-demand attachment pass (`ArchiveExistingAttachmentsAsync`) | Never runs | Always ran (a no-op for outgoing rows, which already name a document, but not the inline rule) | Not run for a sent email (on-demand route unchanged) | — |
| Attachment documents (copies) | Only when `ArchiveToSpe` and the .eml archived: `ArchiveOutboundAttachmentsAsync` | **Never** | Only when the payload's `ArchiveAttachments` (= request `ArchiveToSpe`) and this call archived the .eml: the same `ArchiveOutboundAttachmentsAsync` | No |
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
before). The archive reads one attachment query instead of two and embeds nothing, as before. Their tests pass unchanged.

## Notes for task 021

1. The enqueue must move after `CreateAttachmentRecordsAsync` (the job reads the rows). Build the payload with
   `CommunicationService.PostSendPayloadFor` (the tests use it).
2. `Enrich` follows the shared-mailbox rule (no system mail, no server send). If 021 ever defers a user-mode server send
   without `SkipEnrichment`/`OwnerFollows`, the inline path enriches it and the payload says no; today the guard refuses any
   server send, so nothing differs.
3. A source document deleted between the send and the job fails the job's archive (retried, then the bell), where inline
   the bytes were already in memory. Known limit; fails visible.
4. Redelivery: the copies run only in the call that archived the .eml; a redelivery finds the .eml and stops. The copy
   uploads refuse an existing file (`ConflictBehavior.Fail`), so even two concurrent archives cannot make a second copy
   document. Crash between the .eml and the copies loses the copies — the same exposure as inline.
5. Merge note: master's #3907 (task 158) changed `ArchiveExistingAsync`'s row read and removed `filedCommunication:` from the
   same `ArchiveToSpeAsync` call this task extends — a one-line textual conflict when master is merged into the project branch.
