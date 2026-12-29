# 172 - Filed emails stored in their record's container (design draft)

> Status: owner chose option B, both slices, on 2026-12-27 ("We need to build it"). Section 6 is the build design, read on master 8a1fcac69b; sent to uac-r2 before code.

## 1. Today
- An email Spaarke stores itself (sent, or captured from a mailbox) goes to `Communication:ArchiveContainerId`, unless a record above it is secure; then it goes to that record's own container. One decision: `CommunicationContainerResolver` -> `RecordContainerResolver.ResolveForRecordWithFixedFallbackAsync`.
- An email saved from Outlook goes to the container of its record's business unit.
- Messages (chat) use the same resolver for their attachments, before and after sending.

## 2. Where the two containers are the same
Provisioning creates ONE container per customer (H8). It is written to `Communication__ArchiveContainerId` and `EmailProcessing__DefaultContainerId` (H4b), to the root business unit and to the customer's business unit (H7, T227g, T259). `SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md`: the archive is "the customer's root container (owner D28)".

So in a standard customer environment a filed email is already in its record's container, and this change does nothing there. It matters only where an administrator gives a business unit its own container (optional), and on dev, which has several.

## 3. Access
The two containers can have different standing members (`SpeContainerMembershipSync`: every enabled internal user who isn't flagged external). So where a unit has its own container, the choice of container is also an access decision. uac-r2 confirmed this on 2026-12-27 and corrected its earlier ruling. Detail: private notes folder, `filed-email-container-rulings-2026-12-26.md`.

## 4. The change, if wanted
**Rule.** For an email whose filing is Resolved, with no secure record on any set link: the container of its governing record (`EmailSaveFiling.Governing`, the rule the Outlook save uses). Unfiled, not Resolved, no governing record, or a unit with no container: the archive. Two secure records, or a failed read: refused, as today. The secure answer is decided first and is not changed.

An email or record with a narrowed Access Permission stays in the archive (uac-r2, 2026-12-27).

**Slice 1, first write.** The rule goes into the one resolver, so the .eml and its attachments land together. While Resolved and ordinary, both the record's container and the archive are allowed for the email's documents and attachment rows (`DeriveCommunicationContainersAsync`, `DeriveCoreAsync`), so existing files stay valid. Messages keep the archive in this slice unless messaging-r4 agrees.

**Slice 2, later filing.** Most captured emails get their record after they are stored. The existing re-file pass (`SecureChildReconciliationJob`, purpose Refile) moves a file only when its container is NOT allowed. Because the archive stays allowed, it would never move these. It needs a "preferred container" answer beside "allowed", for email documents only, and must move the .eml and its attachments together. No second mover.

**Existing emails** stay where they are; moving them is a separate step (count, dry run, owner's go per environment).

**Attachments-only adds** (uac-r2, 2026-12-26): one check right before the write for every such add, allowing a unit's container that is also the archive. The comment on `MayStillStoreBesideEmlAsync` must state that it relies on the planner adding only under an .eml filed to the pick. If option A is chosen, this is a small PR of its own.

**Tests:** ordinary, secure, Suggested, unfiled, two units, faulted read, secure flag set between decision and write, archive = unit container (nothing changes), Messages unchanged.

## 5. Options
- **A. Do not build it.** Task 171 fixes the refused attachment. Standard customers already get the wished result. Emails in a unit with its own container stay in the shared one, reachable through Spaarke as now.
- **B. Build both slices.** The wish is met everywhere, at the cost in section 3 and a change to the file mover.
- **C. Slice 1 only.** Meets the wish mainly for emails sent from Spaarke; most captured emails stay in the archive.

**Decided 2026-12-27 (owner): B.**

## 6. Build design (task 172)
**One new answer in `RecordContainerResolver`: the preferred container of an email.** Asked only after the existing secure walk answered "ordinary". It gives the governing record's container (`EmailDocumentFilingMap.GoverningOf`, then `ResolveForRecordAsync`) when all of these hold: the communication is an email (`EmailDocumentFilingMirror.IsEmail`), its filing is Resolved (`IsConfirmed`), it has a governing record, neither it nor its records carry a narrowed Access Permission, and it was created on or after the switch-on date below. Otherwise there is no preferred container and the archive is used. If the governing record resolves secure, that secure answer wins. A failed read throws; it is never read as "ordinary".

**Switch-on date.** One setting, `Communication:FiledEmailContainerSince` (UTC). Unset: files are stored and moved exactly as today. It is needed because the re-file pass also lists any document that was merely edited, so without it old emails would drift out of the archive with no count, dry run or go. Setting it is a per-environment change with the owner's go. The "allowed" answers below do not depend on it, so turning it off strands nothing.

**Slice 0, own PR.** One check right before the write for every attachments-only add, and the comment on `MayStillStoreBesideEmlAsync`.

**Slice 1, first write.** `CommunicationContainerResolver.ResolveContainerAsync` returns the preferred container for emails. Sent emails and their attachment copies, and captured emails and their attachments, already share this call. Captured emails are matched to a record (step 4.5) before they are stored (steps 5 and 6), so those matched with confidence land correctly at once. `DeriveCommunicationContainersAsync` and `DeriveCoreAsync` allow both the preferred container and the archive. `ResolvePreparedContainerAsync` (Messages) is unchanged, and `IsEmail` keeps saved Messages on the archive.

**Slice 2, filed later.** `DocumentContainerDerivation` gets one more value: the container to move to when the file is in the archive. Two places decide "in place" today: `SecureChildReconciliationJob` (re-file pass) and `DocumentContainerRelocator.RelocateIfMisplacedAsync`. For purpose Refile only, both treat an email document (source type Email Archive or Email Attachment) in the archive as not in place when that value is set. The move, its checks, limits and attachment-row re-keying are the existing ones. Hand-linked documents never move. The .eml and each attachment are separate documents, so for a short time they can be in different containers; both are allowed meanwhile.

**Retries.** `EnsureContainerUnchangedAsync` already stops a capture whose container changed between the upload and the document row; the next run stores it in the new place.

**Component justification.** Existing: the resolver and the re-file mover. Extension: both are extended, no new service, job, table or column. Without it: a filed email stays outside its record's container.

## 7. uac-r2's answer (2026-12-27, on 56bd1ce8bc): design agreed, with conditions
Where this differs from section 6, this section wins.

- **Order** (secure walk first, unchanged; a secure governing record wins; a failed read throws): agreed.
- **Narrowed** = any level but Standard, Limited included; empty counts as Standard. Cannot be determined: the archive at the first write. Ask for the email, for EVERY record it is linked to and for the records above them, by the derived level, not only the stored column.
- **Setting**: compared with the communication's created-on. A value that is not a UTC time counts as unset and is logged as an error once at start. Owner's go per environment.
- **A. The way back.** An email in its record's container that becomes narrowed goes back to the archive, .eml and attachments, by the same pass, also when the setting is unset again. Until then it stays openable: allowed = both, preferred = the archive.
- **B. Primary.** With a preferred container, that is the derivation's primary; without one, the archive is. Test: re-file from unit 1 to unit 2.
- **C. Holds.** Every existing hold runs before the move (widening, checked out, source, size, confirmed lock). The level and the secure walk are asked again at the second check just before the re-point.
- **D. Scope.** Only documents whose derivation comes from the communication. A document also linked by hand to a record keeps today's rule; a test names the columns. To settle in slice 2: a filed email's documents carry the communication's own record links (task 154), so "by hand" means source type not Email Archive / Email Attachment, or a link the communication's filing does not have.
- **E. Reach.** The pass finds documents by modified date. Show by test, or state here, how a change of filing or level on the communication or on a record reaches it. If it does not, name it as a limit, except for A.
- **Slice 0**: agreed as built. The re-read must include the .eml's communication with its secure walk; one test per refusal, and one where the record becomes secure in between.
- **Reviews**: slice 0 one independent pass; slices 1 and 2 two each; uac-r2 reads each at a full SHA with complete ArchTests. Slice 2 is not live before slice 1. Moving existing emails stays separate.

## 8. Slice 1 as built (agreed with uac-r2, 2026-12-28)
Where this differs from sections 4 to 7, this section wins.

- **Emails only.** Section 6 names `EmailDocumentFilingMirror.IsEmail`; that is true for a Message too. The code asks for communication type Email. A Message, or a row with no type, keeps the archive.
- **Narrowed goes to the archive with the setting on or off.** This holds for the first write and for every mover. A file that is already in an allowed container is not refused because of it.
- **Every record on the way counts** for the level, not only the top one: the email, all its records, the records above them, and its thread. A document's own level counts too.
- **Level not known.** First write: the archive. Movers: the allowed containers are known but there is no primary, so the relocator reports `Undecidable` and moves nothing; the next run asks again.
- **The regarding pair.** An id that one of the row's own lookups names is complete without a type (the email sender writes none). An id no lookup names, an id that is no GUID, or a type without an id counts as narrowed.
- **A governing record whose filing cannot be verified** (`container_ancestor_unverifiable`, for example a work assignment made from the email itself): the archive. Its email files may be there too, within three limits: only the two email source types, only the email's own governing record, only when nothing on the document is secure. A refusal that carries a failed read is a fault and is thrown.
- **A refusal that carries a failed read is retried, not final** (second review): the mail capture and the job after a send ask again later, so no file is dropped.
- **A move asks for the primary again just before the re-point** (second review, brings condition C forward for the level): an email narrowed while its file is copied is not moved.
- **Service requests count for the level** (second review): the walk also follows the service request that an event, a thread, a to-do or a memo names. A personal mail thread names a user in its pair, which counts as narrowed: the archive.
- **A copy on the email that no longer fits its record** (stale, or it does not name the secure matter above its service request) is refused. It never falls back to the archive.
- **Order for a file's primary container:** narrowed: the archive; else setting on, email new enough and record has a container: that one; else the answer before this task.
- **Setting unreadable** (not a UTC time): unset, one error log at start. Files in the record's container stay openable after the setting is unset.

**Known limits of slice 1**
- No second check right before a sent email's rows are created. A record made ordinary between the decision and the store keeps its former container's file until the re-file pass.
- The extra reads for the derivations also happen while the setting is unset.
- The unlinked document of an unconfirmed email waits for the re-file pass (slice 2).
- A child document without own links takes its parent's primary (slice 2).

## 9. Slice 2 build plan (sent to uac-r2, 2026-12-28)
**One new value on `DocumentContainerDerivation`: `MovesTo`.** Set only for a filed email's own file (source type Email Archive or Email Attachment, no link to a record the email is not filed to) with more than one allowed container, and only while `Communication:FiledEmailContainerSince` is set:
- narrowed: the archive, whatever the email's date;
- else, email new enough and its record has a container: that container;
- else none, so the file stays where it is.

**Who uses it.** Only the re-file pass and `RelocateIfMisplacedAsync` with purpose Refile and no requested target. A file in an allowed container other than `MovesTo` is not in place. Every existing hold, limit, lock and second check stays; the second check already asks for the primary.

**Level not known.** While the setting is set the pass treats such a document as undecidable: carried and asked again, at most `MaxUndecidableRuns` times. Today it would count as in place and be forgotten.

**A child document without own links** takes its parent's answer. Its own level counts too, and `MovesTo` is given only when the child itself is an email file.

**A, the way back.** Narrowed goes to the archive while the setting is set. Difference from condition A: not when the setting is unset. Reason: Outlook saves are uploaded by the BFF identity into the record's container, so with "also when unset" a deploy alone would start to move their narrowed emails in environments where nobody switched this on. To stop storing new emails with their record and keep the way back, set the date in the future instead of unsetting it.

**MoveAlong.** A re-file moves another row along only into a secure container, so it cannot take a narrowed email along. The operator-run migration could. Fix in `SettleSourceAsync`: a row whose `MovesTo` is another container keeps the source.

**E, reach** (from the code; each gets a test)
- Filing of the email changed or confirmed: the mirror writes the documents' links, so they are in the window.
- Level of the email or a record above it changed: `ChildAccessPermissionReconciler` writes the documents' level, so they are in the window. Records that walk does not follow yet do not reach the documents (uac-r2's separate change).
- Governing matter, project or work assignment changed: the pass already lists the documents linked to it directly.
- Limits: a new container on a business unit, or on another kind of record, reaches a document only when the document next changes. Switching the setting on moves nothing by itself; a document is looked at when it changes.

**uac-r2 agreed (2026-12-28), "also when unset" withdrawn.** Added: an unknown level also keeps the source in MoveAlong; the setting's description and the configuration guide say how to stop.

**The slice 1 primary while the setting is unset** moves nothing by itself:
- Re-file pass, Make Secure and the operator's migration: a file in an allowed container is in place. The primary only names the target of a file that is in no allowed container and moves anyway; for a narrowed email that is the archive.
- Release record and its retry: only for a secure container, which a narrowed email's primary never is.
- Release check: a release for a secure container is dropped when the document no longer derives to it, with either primary. Nothing moves.
- Sent email's attachment copies: read the primary only when the answer is secure.

**Before the setting is set anywhere**
1. Slice 2 is live there.
2. The owner's go for that environment, with a dry-run count.
3. The owner knows the reach limits: a new container on a business unit, or on a record kind other than matter, project or work assignment, reaches a document only when it next changes.
4. To stop later: a date in the future, not unset.

### Changes after the two reviews (2026-12-28), agreed with uac-r2
- **Which documents are an email's files.** An Office save marks its `.eml` with `sprk_isemailarchive` only, without a source type. It counts as an email file now, also in slice 1's derivation. Without this no email saved from Outlook would have moved.
- **An email that is not Resolved** (its filing was undone, or it was saved from Outlook and not confirmed). While the setting is set, a future date included, the document's own stored Access Permission decides: stricter than Standard goes to the archive, Standard stays where it is and never moves to a record's container, not known is asked again. Loosened again, it stays in the archive.
- **A stored value that is no known level** is not known, for confirmed emails too (slice 1 read it as stricter).
- **Make Secure backstop.** Its "in place" only means "in an allowed container", so such a document still goes to the re-file pass.
- **Another email's attachment row** no longer follows a file into a record's container when that email is stricter or its level is not known.
- **The Office worker** reads the `.eml` where its document says it is, because the pass may have moved it since the save. The attachments still go where the save chose, and nowhere when that container is no longer allowed or is secure. Any fault before the first attachment of a first save is stored fails the job, which is retried and ends as Failed with the reason (before: reported as done, without attachments). This applies with the setting unset too.
- **The worker, after the third review.** It verifies the document's own pointer before it follows it, as every other app-only reader does. A retry checks which attachments an earlier attempt saved. On the last attempt the email's artifact and profile are still made. The artifact is made after the attachments, so a retry does not make another.
- **An attachment row of an older Standard email** no longer keeps another document's file in its old container.

**Known limits**
- No document is written, so nothing moves: an email filed by the system without a person that was not filed before; a document on which the person who files has no Write; an email edited directly in Dataverse.
- Files that can never move are tried again and use part of the 25 moves per run.
- An index job queued before a move can fail once for the old place; the move queues its own.
- The saved container is checked again on a first save only when the `.eml` has already moved. Otherwise the attachments are stored beside it and move with it (as before this change).
- A first save still ends Completed without attachments when no owner team is found, or when every attachment fails one by one (older behaviour, the job row says Completed; the add-in does name what is missing; fixed by #4848).
- When a first save's attachments fail for good, the pane has already said "saved": only the job row, the log and the dead-lettered message show it. Sending that message again runs it, and makes a second email artifact.
- Another email's attachment row whose level stays unreadable is asked again every run by the Make Secure backstop.
- A level that stays unreadable is dropped after `MaxUndecidableRuns` runs, until the document changes again.
