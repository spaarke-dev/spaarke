# #3880 — chat/message attachments filed like their Resolved message

Worktree `C:\wt3880`, branch `task/wai-3880-message-attachment-filing`, from origin/master 537e6849ae (2026-12-14). Owner 2026-12-14: "We build it now" (word-add-in-r1 builds it; split with messaging-r4 unchanged: we own the filing in the materializer's create block, the source type, the classifier and the 158 create-time helper; r4 owns the caller, byte read, UI and AllowedContentTypes). messaging-r4: nothing of theirs on the materializer is unmerged (their 002–005 PR merged: 9d85964bf4, 50cc32ce05, 6f115e2d96). After it is live on dev, r4 runs its task 030 UAT incl. "a Resolved message's attachment appears on its record's documents".

Status: **map + plan done; waiting on owner (schema value, Direct messages) and uac-r2 (conditions). No code yet.**

**Owner answers 2026-12-14:** schema "Yes, add it": 659490007 "Message Attachment" goes in the SpaarkeMaster solution file in the PR and is added on dev before the dev deploy. Direct messages "Don't file them": attachments of Direct/private (1:1) messages keep the message's own owner and audience and are not filed to a record; confirmed group/thread messages are filed.

**uac-r2 plan ruling 2026-12-15: ACCEPTED with conditions** (reuse of `AtCreate` + `HasFollowers` is right; the re-file side effect is accepted, and its refusals use the email route's bodies exactly, D6 shape: no C noun/id/name):
- U1 (rule c): run the pinned tests (`MessageAttachmentSecureSourceRuleTests` :642 `OwnNarrowing(Restricted)`, :550) THROUGH the new `AtCreate` path for a Message source. Add: a Message attachment Restricted on its own stays Restricted after the max() re-decision when the parent loosens (round 87 floor).
- U2 (Direct): not filed (owner). The attachment's audience must never be wider than the message's. Test: a Direct message's attachment gets no record-team ownership and no mirrored secure sharees.
- U3 (task 160 veto): test that a filed attachment of a Restricted communication stays hidden from a contact holding a grant on the filing record. Nothing on the filing path may clear `sprk_relatedcommunication`.
- U4 (container): accepted as K, same as email (byte access is broker-only, round 69). Confirm the email path's JIT writer grants follow the document's record, not the container; if not, file it, don't copy it.
- U5 (CompensateAsync): the retry treats "document not found" as resolved (test). The marker entry on C holds ids and codes only, never the document's name or title; trim it in this change if it does.
- Two Opus passes on the code.

## 1. Master today (537e6849ae, under `src/server/api/Sprk.Bff.Api/Services/Communication/`)

- `MessageAttachmentMaterializer.cs`:
  - Before any write: policy gate, then the container from C's regarding record (186-225), then the owner as content of the message (230-247, 409 on refusal, no upload), then the upload (266-277).
  - Create block 284-320: name, file name, `sprk_relatedcommunication`, SPE pointers, drive (288-296), `owner.ApplyTo` (297), rule (c) pair `StageEmbeddedAttachmentNarrowing` (298), direct `_genericEntityService.CreateAsync` (300), then the link row (303-313). It writes NO `sprk_sourcetype` and no record lookups.
  - `CompensateAsync` (394-456) finds a committed row by item id + C (460-472), deletes it, then the SPE item.
  - `UndoAsync` (349-372, #4219): link row → compensate (document, SPE item); then the caller deletes C (`CommunicationService.cs:6129`).
- `EmailDocumentClassifier.cs:59-81`: a document linked directly to C follows only with source type 659490003 / 659490004 (72-75), so a chat attachment is `LinkedOnly`.
- `EmailDocumentFilingMirror.IsEmail` (1125-1126) = `CommunicationType.Email` only. Every gate uses it:
  - `IsParked` 254, the plain writer 369, the backfill 610, the alignment passes 1236 / 2393, the secure exit 2303;
  - `CreateFiling.cs` decision 386, "unfiled at create" writer 775;
  - the manual backfill lists Email only (`EmailDocumentFilingAlignmentJob.ManualRun.cs:304-316`).

  So a Message (100000004) is parked or skipped everywhere.
- Confirmation: `TargetsOf` / `IsConfirmed` (243-258) = Resolved only. Messages already become Resolved when the sender files them (`MarkFiledBySender`, `CommunicationService.cs:3950`; called at 3914, 1500, 4064). Direct (1:1) messages have no status and stay unconfirmed. No new confirmation rule is needed.

## 2. Source type

`sprk_document_sprk_sourcetype` (`src/dataverse/solutions/SpaarkeMaster/Entities/sprk_Document/Entity.xml:5741-5810`) has 659490000-006; there is no Message Attachment value. Proposed: add **659490007 "Message Attachment"** to the solution XML plus a live add on dev. **Schema change → owner go** (messaging-r4 design.md:167 records the owner's "new value" ruling; the dev add still needs a go).

## 3. Change

1. `EmailDocumentClassifier`: `SourceTypeMessageAttachment = 659490007` accepted at :74. Add `internal static bool HasFollowers(Entity communication)` = Email or Message only (not TeamsMessage / SMS / Notification).
2. `EmailDocumentFilingMirror.IsEmail` body → `HasFollowers` (keep call sites). `BuildEmailQuery` (ManualRun.cs:311) → `In(Email, Message)`. `CreateEntryOutcome.CommunicationNotEmail` unchanged (log text only).
3. Materializer create block (inside the existing try):
   - add `["sprk_sourcetype"] = new OptionSetValue(659490007)`;
   - keep `owner.ApplyTo` and `StageEmbeddedAttachmentNarrowing`;
   - line 300 → `_filingMirror.AtCreate.CreateAsync(document, request.CommunicationId, current: null, request.RequestedBy, ct)`;
   - inject `EmailDocumentFilingMirror` (Scoped, `CommunicationModule.cs:555`; as `OfficeService.cs:2293`);
   - precedent: the outbound .eml stages narrowing (`CommunicationService.cs:4292`), then creates through the helper (4333-4349); the helper keeps max(own, inherited) (`CreateFiling.cs:678-683`).
4. Mapping: `TargetsOf` → `EmailDocumentFilingMap.TargetsFor`, as email (governing record direct, others `sprk_related*`; owner re-decided via `ForChild` on the Filed path). A message that isn't Resolved gives `NotYetConfirmed`, with the helper's one post-create race check.
5. Re-file follow comes with step 2. Side effect: re-filing a Message now runs the Read + AppendTo pre-check and the secure-exit rules for its attachments, so a re-file can now be refused where today it isn't.
6. 158 backfill / safety net: existing chat attachments have no source type, so they stay hand-linked and never pending; dev has 0 (Attach is hidden). Widening stops parking Message communications in the marked-retry job.

## 4. UndoAsync / compensation

- No index entries at create; secure-sharee shares go with the row.
- New: the helper can write a pending or "unfiled at create" marker entry naming the document on C (`CreateFiling.cs:615`, 845).
  - Under `UndoAsync`, C is deleted next: harmless.
  - Under `CompensateAsync`, C survives and its marker names a deleted document: the retry must treat "document not found" as resolved (test it).
- `AfterCreateAsync` never throws (286), so the try/catch and `FindCreatedDocumentAsync` are unchanged.
- Cost: 2–3 extra reads of C per file, up to 5 files per message.

## 5. Conditions for uac-r2

1. Rule (c): the own-Restricted value and its own-narrowing record survive the helper's re-decision (`MessageAttachmentSecureSourceRuleTests.cs:642` `OwnNarrowing(Restricted)`; record-filed case 550).
2. Private/Direct messages filed to a record: `ForChild` may hand the attachment to the record team and mirror the secure record's sharees (541), which is wider than the message's Direct audience. Proposal: skip filing (keep the message's owner) when the audience is Direct/internal-only. **Owner decision too.**
3. Restricted C veto (task 160): the attachment keeps `sprk_relatedcommunication`, so the communication leg still hides it externally after filing; confirm.
4. Container: placement still comes from `CommunicationContainerResolver` at upload. A re-file between upload and create leaves the bytes in the old container (same as email); accept, or require the container migration job to cover it.
5. Rule (a): the materializer never stamps a record link, so "already linked, leave as built" never applies.

## 6. Recommendations

- Value 659490007 (owner go for the dev add).
- Types: Email and Message only (existing tests use TeamsMessage 100000001 as "not an email").
- Reuse `EmailDocumentClass.EmailAttachment` (backfill/report schemas unchanged).
- Mirror as an optional constructor parameter (7 existing constructions compile); null with a Resolved message → refuse; pin production wiring with a DI test.
- Direct messages: skip filing.

## 7. Tests (new files; integration rigs compile into `tests/unit/Sprk.Bff.Api.Tests`)

- Must fail before:
  - a Resolved Message's attachment is created with its lookups + per-document owner + Access Permission in one create;
  - a re-file of the message moves it;
  - classifier: 659490007 on a Message follows;
  - the backfill lists Message communications;
  - missing mirror + Resolved message → refused.
- Must not fire:
  - unresolved / Direct message → created unfiled, with only the race check;
  - a hand-linked document on a message is never moved;
  - TeamsMessage stays parked;
  - a Restricted source's copy keeps `OwnNarrowing(Restricted)`;
  - Compensate / Undo still delete link row → document → item;
  - a marker naming a deleted document doesn't stall the retry.
- ArchTests:
  - `EmailDocumentFilingMirrorSessionGuardTests.cs:253,280`: add 659490007 / `SourceTypeMessageAttachment`;
  - reason text in `RecordOwnerAssignmentCensusTests.cs:213`, `DocumentAccessPermissionWriterGuardTests.cs:88`;
  - verify `InboundIngestionCreatorsGuardTests` C7 (270-272);
  - `EmailDocumentFilingApplyCallerGuardTests.ApprovedCallers`: no change.
