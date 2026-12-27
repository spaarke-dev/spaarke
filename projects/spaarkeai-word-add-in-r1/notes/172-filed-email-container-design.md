# 172 - Filed emails stored in their record's container (design draft)

> Status: draft 2026-12-26, read on master 5d2bb252cb. Nothing built. Owner asked for the change on 2026-12-26; section 2 and 3 are new facts the owner has not yet decided on. Not yet reviewed by uac-r2.

## 1. Today
- An email Spaarke stores itself (sent, or captured from a mailbox) goes to `Communication:ArchiveContainerId`, unless a record above it is secure; then it goes to that record's own container. One decision: `CommunicationContainerResolver` -> `RecordContainerResolver.ResolveForRecordWithFixedFallbackAsync`.
- An email saved from Outlook goes to the container of its record's business unit.
- Messages (chat) use the same resolver for their attachments, before and after sending.

## 2. Where the two containers are the same
Provisioning creates ONE container per customer (H8). It is written to `Communication__ArchiveContainerId` and `EmailProcessing__DefaultContainerId` (H4b), to the root business unit and to the customer's business unit (H7, T227g, T259). `SPAARKE-ENVIRONMENT-RESOURCE-INVENTORY.md`: the archive is "the customer's root container (owner D28)".

So in a standard customer environment a filed email is already in its record's container, and this change does nothing there. It matters only where an administrator gives a business unit its own container (optional), and on dev, which has several.

## 3. Who can reach a business unit's container
`SpeContainerMembershipSync` makes every enabled internal user of a business unit a standing WRITER on that unit's container (uac-r2 task 171, owner rounds 69-70), so that Office can open its files. That role is on the container, not on the document, so it does not follow Spaarke's per-record or per-email rules. The external path grants no container role.

Moving an email from the archive to a unit's container therefore adds that unit's internal users to the people SharePoint itself would let open or change the file. How much this adds depends on whether the archive is itself a unit's container (then that unit's users have it already). This corrects the premise that no access reason separates the two. Ordinary documents already carry the same exposure.

Not verified: the live roles on dev's containers (needs a read-only check with the owner's go).

## 4. The change, if wanted
**Rule.** For an email whose filing is Resolved, with no secure record on any set link: the container of its governing record (`EmailSaveFiling.Governing`, the rule the Outlook save uses). Unfiled, not Resolved, no governing record, or a unit with no container: the archive. Two secure records, or a failed read: refused, as today. The secure answer is decided first and is not changed.

**Slice 1, first write.** The rule goes into the one resolver, so the .eml and its attachments land together. While Resolved and ordinary, both the record's container and the archive are allowed for the email's documents and attachment rows (`DeriveCommunicationContainersAsync`, `DeriveCoreAsync`), so existing files stay valid. Messages keep the archive in this slice unless messaging-r4 agrees.

**Slice 2, later filing.** Most captured emails get their record after they are stored. The existing re-file pass (`SecureChildReconciliationJob`, purpose Refile) moves a file only when its container is NOT allowed. Because the archive stays allowed, it would never move these. It needs a "preferred container" answer beside "allowed", for email documents only, and must move the .eml and its attachments together. No second mover.

**Existing emails** stay where they are; moving them is a separate step (count, dry run, owner's go per environment).

**Attachments-only adds** (uac-r2, 2026-12-26): one check right before the write for every such add, allowing a unit's container that is also the archive. The comment on `MayStillStoreBesideEmlAsync` must state that it relies on the planner adding only under an .eml filed to the pick.

**Tests:** ordinary, secure, Suggested, unfiled, two units, faulted read, secure flag set between decision and write, archive = unit container (nothing changes), Messages unchanged.

## 5. Options
- **A. Do not build it.** Task 171 fixes the refused attachment. Standard customers already get the wished result. Emails in a unit with its own container stay in the shared one, reachable through Spaarke as now.
- **B. Build both slices.** The wish is met everywhere, at the cost in section 3 and a change to the file mover.
- **C. Slice 1 only.** Meets the wish mainly for emails sent from Spaarke; most captured emails stay in the archive.

Recommendation: **A**, until a customer is to have more than one container.
