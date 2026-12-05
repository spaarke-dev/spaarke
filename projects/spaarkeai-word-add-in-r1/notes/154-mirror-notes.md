# Task 154 — email filing mirror: working notes

> Task: `tasks/154-email-filing-mirror-in-reparent.poml`. Design: `notes/144-email-filing-alignment-design.md` §7.

## 1. Step 1 inventory (read-only, origin/master after #3700 and #3708, 2026-12-05)

Who writes a Communication's (C's) regarding lookups, and whether the write goes through `RecordOwnershipResolver.ReparentAsync` (interface `:162`, implementation `:2664`; the post-settle point is around `:3073-3077`, with no hook there today).

**Through `ReparentAsync` (the mirror runs on these):**

| Writer | Where |
|---|---|
| Filing PATCH `PATCH /api/communications/{id}/filing` | `CommunicationEndpoints.cs:144` → `ChildRecordEndpoints.UpdateAsync` (filing only) → `OwnedChildWrite.RefileAsync` (`ReparentAsync` `:2473`, `AfterReparentAsync` `:2519`) |
| Reconciled email filing | `ReconciledEmailFiling` → `IncomingAssociationResolver` (`ReparentAsync` `:541`) |
| Thread lookup | `ThreadResolver:576` |
| Field-mapping push | `FieldMappingEndpoints.cs:1959` |
| AI update node | `UpdateRecordActionCore:431` |
| Generic update handler | `DataverseUpdateHandler:235` |

Callers run `DirectMessageOwnerStep.AfterReparentAsync` and `SecureChildReconciler.AfterRefileAsync` after it.

**Not through `ReparentAsync`:**

| Writer | What it writes |
|---|---|
| `IncomingAssociationResolver.ApplyDecisionAsync`, plain branch (`ownerAlreadyResolved \|\| parentChanges.Count == 0`) | non-parent regarding lookups, the resolver pair, the status |
| Child-records PATCH, `NotARefile` branch (`ChildRecordEndpoints.cs:884-889`) | non-parent columns |
| `ReconciledEmailFiling:347` | status only |
| `InquiryDispositionService:565` | status only |
| `DirectMessageRecipient:262` | thread |
| `MessagingIngestor` | chat (out of scope) |

**Why the split:** `RecordReparent.ParentChangesIn` (`:1483`) keeps only `EntityReference`s whose table is in `RecordOwnershipResolver.OwnershipParentEntities` (`:2214`). C has 12 regarding columns (`RegardingFieldMap.AllRegardingFields`). Organization (`sprk_organization`), person (`contact`) and account are not ownership parents, so a change to only those never reaches `ReparentAsync`.

This fired escalation trigger 1.

## 2. Owner decision (2026-12-05)

- "B: parents now, rest via 158". The mirror runs only after `ReparentAsync`. When it runs it mirrors ALL of C's records (Q2), so organization and person are aligned then too. No mirror call sites go on the plain-write paths.
- "but task 158 needs to fast follow and be aligned with the parents". 158 is the next task after 154, ahead of 155, 156 and 157. Its non-parent alignment gives the same result as the mirror: the same column mapping (one shared mapping, built in 154), task 159's core, and the existing ~2-minute recent-changes cadence.

**Known limit (state it in the PR):** until 158 is on dev, a change to only C's organization, person or account lookup leaves its email documents on the old value. They are corrected by the next parent move, or by 158's pass once it ships.

## 3. Retry marker (new column) — §11 justification

Proposed: one nullable DateTime column on `sprk_communication`, provisional name `sprk_documentfilingunfinishedon`. Set means a re-file of C's documents is unfinished; the value is when that was found. Only 158's pass clears it, after alignment.

- **Existing:** no existing column fits. `sprk_retrycount` (int) and `sprk_errormessage` have no server writer, and the sweeps select by filing state.
- **Extension:** `sprk_retrycount` has no defined meaning on this table, and cannot carry the time 158's pass needs to order and age its work.
- **Cost of doing nothing:** an unfinished re-file is invisible to 158's pass, so the documents stay filed to the old record while C has moved.

Protection, copying the thread-flag pattern:
- add it to `InheritedAccessPermission.BffOwnedCommunicationColumns` (`ParentLineage.cs`, ~:747) so `RefuseAppOnlyWrite` (`:1455`) and the user-write refusal cover it;
- add it to the field-security profiles "Spaarke BFF-Managed Field Writers" (BFF app users: Read, Create, Update) and "Spaarke BFF-Managed Field Readers" (Read, on each business unit's default team) through a `scripts/Set-ThreadFlagFieldSecurity.ps1`-style script (dry run by default, `-Apply`, `-Verify`);
- `CommunicationBffOwnedColumnRefusalTests` keeps the script and the list equal.

Creating the column on dev needs the owner's go (`dataverse-create-schema`); uac-r2 reviews the schema first.

## 4. Finding (2026-12-05): the related-only rule rests on a false premise

The S13 rule ("the mirror writes only `sprk_related{type}`", settled 2026-12-04) assumed that readers follow both families through `DocumentLinkFields`. A read-only inventory of origin/master 846f383f63 (plus 154) shows many readers use only the direct lookup. Live dev confirms the relationships: `sprk_matter_document`, `sprk_Project_Document_1n`, `sprk_document_Invoice_n1` and `sprk_WorkAssignment_Document_1n` are the direct columns.

A re-filed email document that holds only `sprk_related{type}` would disappear from:

| Surface | Reads | Where |
|---|---|---|
| Project, Invoice, Work Assignment form Documents subgrids | direct | SpaarkeMaster form XML (relationships above) |
| Matter form Documents tab, semantic search "associated only" (the default) | direct | `SemanticSearchService.cs:1030`, `DataverseServiceClientImpl.cs:1528-1600` |
| External-access record document lists (scope dimensions) | direct; related twins used for refusal only | `ExternalDataService.cs:1020-1036`, `ExternalAccessModule.cs:549-562` |
| MCP `spaarke_list_documents` (also the email composer's attachment picker) | direct (matter) | `ListDocumentsTool.cs:222` |
| Related-document graph (matter, project, invoice) | direct | `VisualizationService.cs:454-542` |
| MCP get document "regarding" | direct (matter) | `GetDocumentTool.cs:209` |
| Add-in related-record card (`resolve-identity`) | direct, plus C's regarding | `DocumentUrlIdentityResolution.cs:102` |

Readers of both families: the AI Search index parent (`DocumentIndexParentResolver`), the container and ancestor resolvers, and the external secure-root refusal.

Today's create paths (Office save, inbound) write the direct family, so after a re-file an email document would also differ in shape from every email document that was never re-filed.

Escalated to uac-r2 and the owner. 154 is not merged until this is decided.
### uac-r2 re-ruling on S13 (2026-12-05): option A accepted, pending the owner's choice

uac-r2: their premise was wrong. A is the shape every create path already writes (direct = the primary record, related = the others), so it adds no new row shape. B is the later retirement migration. C is a real regression. Conditions for A:
1. **One owner.** The mirror is the only writer of both families on an email document. Field mapping keeps refusing every filing lookup (`EmailDocumentMappingTargets`, ISS-055 unchanged). K1 widens only for the mirror's own write: the direct column of C's primary type, with type and id taken server-side from C's primary regarding. The guard's must-fire control covers a direct column of another type and a direct id not equal to the primary.
2. **One write, no half state.** Setting the new direct value, moving the others to related and clearing stale direct and related values happen in one update (If-Match). A failure leaves the old filing whole.
3. **The secure-root refusal** checks the full set of records the write names (direct plus related), before the write.
4. **What follows from the parent** follows it through the existing write path: owner (ForRow), the access floor (rises to a more restrictive record; an explicit level is never lowered), secure-child status and the container. If the core does not already do this for direct moves, hold or refuse the move. Tests: Standard → Restricted (floor rises); Restricted → Standard (level stays); a business-unit move (owner follows).
5. **External lists.** The document appears on the new primary record's external list and leaves the old one, through the normal per-row narrowing. One test on each side.
## 5. Adversarial review, pass 1 (Opus, at 5f9f3a5db6)

Fix now:
- **R1-1 (F2)** `RecordOwnershipResolver.cs:2740`: only `RecordOwnerUnsettledException` triggers align + marker. Any other fault after C's parent write (an owner-write fault with a failed read-back, a failed put-back) leaves the documents on the old record, with no marker and no Warning. Fix: catch every exception `when (session.ParentMoveWritten)`, align, then rethrow.
- **R1-2 (F4)** The marker window is not a no-op for a Standard new record with C's thread Open: `CommunicationOpenThreadGate.cs:139-185` never checks C's current filing. Proposed: the narrowing hides a C that carries the marker. This is an ExternalAccess edit, so it was asked of uac-r2 first.
- **R1-3 (F1)** Direct-only readers lose email documents (also `LegalWorkspace queryHelpers.ts:404`, `DataverseService.ts:339`, `MatterSummaryWorkflow.cs:361`). See §4; option A/B/C is with the owner.
- **R1-4 (F1)** `EmailDocumentFilingMirror.cs:62-64`: the 409 text promises an automatic retry, but nothing retries until 158 ships. Reword it to promise nothing; 154 and 158 go to dev together.
- **R1-5 (F1, medium-low)** `EmailDocumentFilingMirror.cs:470-473`: `RefuseBeforeWriteAsync` ignores a Suggested C, so it asks for rights on records the mirror will not write. Return null when the resulting row is Suggested.

Known limits:
- **R1-K1** Confirming a Suggested filing is status-only, so the mirror does not run, and documents follow only via 158 (Q1). Added to 158's scope.
- **R1-K2** The M5 refusal on the AI and generic-update paths uses `TargetUnavailableReason`. Map it to `RecordNotFoundPhrase`, as `FieldMappingEndpoints.cs:1993` does (being fixed).
- **R1-K3** Documents may stay over-restricted until the reconciler sweep. Refresh C's value at the start of `AlignAsync` (being fixed).
- **R1-K4** Clears skip the stored-filing check, so a concurrent unfile can clear after another mirror aligned. The next pass corrects it, but a crash in between leaves no marker.
- **R1-K5** A deleted C logs a false CRITICAL.
- **Tests (F3):** the gaps are being closed by the test agent. The external-plane test proves `StripToReadableColumns` only. The route tests substitute the mirror's answer.
## 6. Fix round 1 (2026-12-05; branch at 568d801c81)

- Commits `73ee20fbd4` (R1-1, R1-4, R1-5, R1-K3), `d97b441f52` (R1-2 marker hide in `CommunicationOpenThreadGate`, document half only) and `568d801c81` (R1-K2). Gap tests are in `018511b55c`.
- Seeding proofs were done for R1-1, R1-2 and R1-5/K3/K2. ArchTests 3011/0; filtered BFF tests 2440/2.
- **Added beyond the brief, for review:** `CallerMayFileAfterSuggestedAsync`. When the before-write check was skipped for a Suggested row and C is found confirmed on re-read, the caller's rights are checked then. A "no" moves nothing and marks C.
- **R1-4 wording:** "The communication was re-filed, but some of its email documents could not be moved with it (refile_unfinished)." It does not say "try again": resending the same filing moves no parent lookup.
- **Open:** two `OutboundAttachmentArchiveTests` still assert direct `sprk_matter` on the archived .eml. They are settled by the owner's A/B/C choice.
- 🔴 **Deploy order:** `sprk_documentfilingunfinishedon` must exist in Dataverse (and the field-security script must be applied) BEFORE this BFF reaches an environment. Without the column the narrowing read faults and, failing closed, hides every communication-linked document from external callers.
## 7. Option A refinements (2026-12-05)

- **Which record takes the direct column:** the record master's `StageArchiveRecordLink` chooses (D-218): the primary if its type has a direct column, otherwise the first regarding, in `RegardingFieldMap.All` order, that has one. Budget inquiries (a service request with a matter) keep direct `sprk_matter`. One shared function serves the archive create, the mirror and K1. uac-r2 agrees.
- **Known limit, owned by uac-r2 (#3747):** `SecureChildLineage.DocumentPrimaryRank` ranks the direct `sprk_invoice` with the related links. A document whose primary is an invoice and that also has a related core record takes its owner from the related record. This is the same for every create path today, and uac-r2 fixes it with a dev count and an owner-gated re-own pass. Not changed in 154.
## 8. Component justification (root CLAUDE.md §11) for every new surface

| Surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `EmailDocumentFilingMirror` | `SecureChildReconciler` re-owns and re-shares children but compares no lookups; task 159's `DocumentRefileCore` moves one document | It calls 159's core for each document instead of adding a second re-file path; the reconciler must not become one | Re-filing an email leaves its .eml and attachments on the old record (E-1 broken) |
| `EmailDocumentFilingMap` (`TargetsFor`, `GoverningOf`, the filing builder) | `DocumentLinkFields` / `DocumentAssociationMap` define the columns | It extends those maps and asks `DocumentAssociationMap` for the governing record | The archive create, the mirror, K1 and task 158 would each choose columns, and filings would differ |
| Marker column `sprk_documentfilingunfinishedon` plus its one constant | No column fits: `sprk_retrycount` and `sprk_errormessage` have no server writer | `sprk_retrycount` has no defined meaning and cannot carry a time; one constant keeps 158's clear, the BFF-owned list and the narrowing read from drifting apart | An unfinished re-file is invisible to 158, and the old record's external audience keeps the documents |
| DI registration (scoped, concrete; `IServiceScopeFactory` cycle break) | `CommunicationModule` registers the association engine | It adds one registration to that module, with no interface (ADR-010) | The mirror cannot be resolved inside `ReparentAsync` without a constructor cycle |
| `scripts/Set-ThreadFlagFieldSecurity.ps1` change | The script already secures the thread flag with the two BFF-managed profiles | It adds the marker to the same script and profiles | A user could clear or set the marker from a form or Xrm.WebApi, defeating the retry and the external hide |
| 409 `refile_unfinished` | Existing 409 owner-refusal codes mean "nothing saved" | Those codes cannot say "saved, but documents not moved" | A partial re-file would answer 2xx while the documents differ from C (review M3) |
| Resolver and caller seams (`RecordReparent.ExpectParentsUnchanged`, `RecordOwnerResolution.DocumentFilingUnfinished` / `MirrorTargetUnavailable`, `SecureRemovalCaller.RecordRightsAsync`, `DocumentRefileCaller` `FilingGoverning` / `WhenUnfiled` / `FollowingRefileBy`, `DocumentUrlIdentityResolution.RelatedRecordIsDerived`) | `RecordOwnershipResolver` / `DocumentRefileCore` results and callers | Each is a field or flag on an existing type, carrying one review requirement (R2-S5, M3, M5, K1, R1) | Without them the review's must-fixes (no-op detection, unfinished outcome, caller rights, K1 bound, own-slot Read check) cannot be expressed |
## 9. Fix round 2 (aa1375a9de) and its scoped re-check

Fix round 2 is aa1375a9de, on top of 1ef1515d36. It fixes all seven pass-2 items:

1. The governing record now follows master's rule exactly, through `DocumentAssociationMap.AssociationFieldFor`. Event and contact go to their related columns only, with nothing direct. Service request, budget and organisation primaries fall through to the next mapped record.
2. The identity check now also reads `sprk_parentdocument`.
3. `ParentMoveAttempted` is set before `applyChange`.
4. The mirror is resolved with `GetRequiredService`.
5. The 409 has its own title, "Documents not moved". The field-mapping push reports the case per record inside its 200 response, which has no ProblemDetails title.
6. There is one `EmailDocumentFilingMap.FilingOf`, with a drift theory over seven shapes.
7. Archives are processed first.

Seeding proofs: set A gave 11 expected failures and set B gave 10. Both were restored. Tests: broad 4446/4446, ArchTests 3011/3011. `OutgoingFiledEmailArchiveTests` is unchanged from master and passes.

The scoped re-check (Sonnet) of 1ef1515d36..aa1375a9de found **no fix-now findings**. Known limits it recorded:

- **K: the invoice card is withheld.** An invoice-submission attachment (the only other writer of `sprk_parentdocument` on master) now hides the related invoice card from a user without Read on the invoice ("filed, not shown"). The document itself still opens. This is the same treatment as other derived records, and it fails closed.
- **K: a spurious marker.** If the write fails before it lands (an exception in the delegate, or a 412) and C's existing documents cannot be aligned, `MarkUnfinishedAsync` marks an unchanged communication. 158 clears it, and the original exception still propagates. Benign.
- **By design: the archive writes more than master did.** When the governing record is an event, the archive now also writes the matter into `sprk_relatedmatter`. Under option A the archive and the mirror agree.
- **Latent: `sprk_todo`.** It is mapped but absent from `RegardingFieldMap.All` and `RelatedColumnByTable`. It cannot occur today.