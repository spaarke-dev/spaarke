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
