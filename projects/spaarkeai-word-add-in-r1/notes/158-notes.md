# Task 158 — email filing safety net and backfill: working notes

> Task: `tasks/158-email-filing-safety-net-and-backfill.poml`. Worktree `C:\wt158`, branch `task/wai-158-email-filing-safety-net` from master `d1ebd55e17` (includes #3777, 18c8aa0d1c).

## 1. Escalation at start (2026-12-06): the follows rule leaves the pass no prior for most of its cases

The POML has two sets of requirements that cannot both hold.

**What uac-r2's gate F1 constraint (2026-12-06) says:**
- The aligner moves only documents that follow C, judged against C's prior filing.
- The prior is the marker's stored `prior` (`sprk_documentfilingpending`).
- A communication with no marker has nothing to align. The aligner never uses C's current filing as the prior.

**Which acceptance criteria need alignment where no marker is ever set:**

| Criterion | Write path that changes C | Marker set? |
|---|---|---|
| Option B: C's organization or person lookup changes alone | `IncomingAssociationResolver.ApplyDecisionAsync` plain branch; child-records PATCH `NotARefile` branch | No (no `ReparentAsync`, no mirror) |
| S14: a Suggested C is confirmed (status only) | `ReconciledEmailFiling` (review panel Confirm, Office save); `InquiryDispositionService`; `CommunicationService.MarkFiledBySender` (send) | No |
| AC1: a document edited directly in Dataverse is re-aligned | none (the document changed, not C) | No |
| Backfill of legacy communications | none | No (POML: ask the owner) |

**Consequence if nothing changes:** the drift becomes permanent.
- After a non-parent-only change, the documents still hold the old organization or person.
- The next parent move reads C's prior filing, which already has the new value. The old value is therefore outside the prior, so the documents count as filed on their own and never move again.
- After a status-only confirm, documents filed to nothing follow only when C was Suggested before the write. The next write no longer sees C as Suggested, so they never follow.
- A pass with no person never vouches an empty filing anyway (`NoPersonScope.Vouched`).

**AC1 conflicts with F1 by design.** A document whose records were edited directly is filed on its own, and F1 forbids moving it. This criterion is superseded, and that needs the owner's sign-off (it is a spec change).

**Options put to the owner:**
- **A (recommended):** the writers that change C's filing without `ReparentAsync` run 154's mirror session the way `ReparentAsync` does: `Begin`, then `RefuseBeforeWriteAsync`, then the write, then `AlignAsync`. Where there is a person, the mirror runs with them. These are the non-parent change and status-only confirm paths in the table above.
  - The prior is known at write time, so the follows rule holds unchanged, and alignment happens at once.
  - 158's pass then retries marked communications, runs the backfill and stamps parent-only children.
  - Cost: this reverses the 2026-12-05 "no mirror call sites on plain-write paths" ruling, on about five paths. Those writes can now answer the same 403/409 refusals as the filing PATCH.
- **B:** those writers only stamp the marker (prior = C's filing before the write, pending = the documents that are vouched for). 158's pass aligns them on its next run, about two minutes later.
  - Writer-side reads are the same as in A.
  - C's email documents are hidden from external callers until the pass runs.
  - The pass gets no person's Write check.
- **C:** accept the limit. 158 aligns only communications that carry a marker. Non-parent changes and confirms leave documents behind for good, which contradicts the 2026-11-27 rule that the email's Document and its Communication are always aligned.
- **Not offered:** a new "last aligned filing" column on C. It needs new schema, packaging in a later SpaarkeMaster release and seeding, and it still cannot help the first change on a legacy communication.

**Recommended backfill rule for legacy communications (no marker):**
- A document filed to nothing gets C's current filing, provided C is confirmed, an email, not an invoice submission, and not hand-linked.
- A document filed to any record is left alone and counted, unless its records already equal C's records. In that case only the column shape differs, which is uac-r2's no-person vouching rule.
- The rule never removes a record a person chose.
- Today no inbound document carries a record, so most legacy documents are filed to nothing.
- The external-access owner's OK is still required before Apply (S18).

After the owner chooses, uac-r2 reviews the choice, because F1 is their gate.

## 2. Owner rulings (2026-12-06)

The owner chose all three recommendations:
1. **Option A.** The writers that change C's filing without `ReparentAsync` run 154's mirror session.
2. **Backfill: fill empty only.**
3. **AC1 is dropped.** A document whose filing was edited directly is left and counted.

Recorded in the project `CLAUDE.md` decision log. Next: uac-r2 reviews the design (F1 is their gate), then implementation.

## 3. uac-r2 design check (2026-12-06): no objection to the rulings; binding conditions a–n

**Ruling 1: plain writers run the mirror session.**
- **a.** Every plain writer takes C's `current` from the same read its write is based on, and calls `RefuseBeforeWriteAsync` before the write. G-1 and K-1 apply unchanged.
  - No writer calls `AlignAsync` without `Begin` and `RefuseBeforeWriteAsync`.
  - This is enforced by an ArchTest or source-scan guard that lists the allowed call sites, with must-fire and must-not-fire cases.
- **b.** The inbound writer (`ApplyDecisionAsync` plain branch) and the no-person service writers (`InquiryDispositionService`, `MarkFiledBySender`) treat `refile_unfinished` as non-fatal.
  - The email's own write still lands, or is retried as before. Nothing is dropped or held, and the mirror leaves its marker.
  - Each caller is tested with a 409 from the mirror.
- **c.** Person writers (review-panel Confirm and Office save through `ReconciledEmailFiling`, and the child-records PATCH) return the same 403/409 shape as the filing PATCH, with ids only.
- **d.** A person's status-only confirm of a Suggested C: documents filed to nothing follow, because the empty set is within any prior.
  - Each still needs the person's Write on the document and Read/AppendTo on C's targets (M5), as the filing PATCH does.
- **e.** A status-only confirm with no person: an empty set is never vouched, so unfiled documents are left and counted. Only the backfill moves them.

**Ruling 2: backfill, fill empty only.**
- **f.** Candidates are only C's own email documents, the set the mirror reads. C must be confirmed, an email, not an invoice submission, and not hand-linked.
- **g.** A document filed to any record is left and counted, unless its record set equals C's.
- **h.** Writes use the same create-path columns and the same stamp and ownership path as the mirror. No raw PATCH.
- **i.** Each write is conditional on the document's row version. A conflict skips the document and counts it.
- **m.** The dry-run report gives counts per target table and per outcome (filled, left-filed, left-equal, hand-linked, conflict), ids only. It goes to uac-r2 before any `-Apply`.
- **n.** `-Apply` on dev runs only with the owner's go given in uac-r2's session for that exact script SHA, after the S18 OK and in a window uac-r2 confirms. Every later environment needs its own go.

**The pass.**
- **j.** The marked-C retry is a no-person pass under G-1/K-1: `NoPersonScope` with the marker's pending ids. The marker's prior alone vouches for nothing.
- **k.** The `sprk_relatedcommunication` = C stamp is an identity link, not a filing. It is written only when the column is empty.
- **l.** The Warning for markers older than the retry window is fine.

**Tests.** Must-fire and must-not-fire tests for b, d, e, f and j.

**Consequence for the POML criteria.**
- Under ruling 1, non-parent-only changes and status-only confirms are aligned at write time, not by the recent-changes pass. That is stronger than "by the next pass".
- The pass's own triggers are the marker (regardless of recency), the parent-only child stamp, and the backfill.

## 4. Part 2B facts and the hand-linked rule (2026-12-06)

**Facts** (full sheet with file:line references in the session scratchpad; the summary is here):
- Inbound and outbound email attachments carry `sprk_relatedcommunication` = C. They are not archives and have no parent document. Only `sprk_sourcetype` (659490003 Email Archive, 659490004 Email Attachment) tells them apart from a document linked to C by hand.
- No BFF route links an existing document to a communication; the generic writers refuse the link columns. A hand link can come only from a Dataverse form or an import.
- No "Restricted" veto exists in the mirror or the refile core. A document filed on its own is left by `Follows`. A secure exit with no person is refused (`OwnerRefused`). The dry-run report states that no Restricted veto exists.
- A refile write can change `ownerid`: to the Secure team, or to the parents' ordinary team. The SPE file move happens later, through `DocumentContainerRelocator` on the reconcile job's recent-changes pass. The report counts owner changes.

**Backfill rule (uac-r2 accepted 2026-12-06):**
- Candidates are exactly the mirror's set.
- Written: archives, children of an archive, and directly linked documents whose source type is 659490003 or 659490004.
- Every other candidate is `linkedOnly`: counted, never written.
- Why this is safe under R2-S4: the backfill writes only a subset of what a mirror re-file of C would write. A source type edited to an email value would be written, but that edit needs Write on the document, and the write never leaves the mirror's set. `sprk_sourcetype` never grants and never widens.
- Tests: a must-not-write case for a hand-linked document, and a subset case.

**154 gap (owner Q5, open):**
- The mirror's set includes a hand-linked document D. If D is filed to exactly C's prior records and a person with Write on D re-files C, D follows.
- uac-r2 has no access objection to either option:
  - (i) document it as a known limit;
  - (ii) narrow the mirror by the same source-type rule. R2-S4 allows narrowing.
- uac-r2 prefers (ii) if the change is small and tested, so that the mirror and the backfill use one rule.
- **Owner chose (ii), 2026-12-06: "Narrow the mirror".** Built in part 2C1, so the mirror and the backfill share one classifier.

## 5. Part 3 findings and owner rulings (2026-12-06)

- **Gap 2 is done** (dc3843daaa). A non-parent regarding set or clear that reaches `ReparentAsync` now runs the mirror session.
- **Gap 1 is open.**
  - The panel Confirm (`advanceAssociationStatus`) and the Undo status clear (line ~350, `sprk_associationstatus` = null) write from the client.
  - No existing BFF route accepts a status-only write: the filing PATCH refuses it (round 36), the child-records PATCH refuses `sprk_communication` (round 28), and confirm-affinity always answers 200.
  - **Owner: widen the filing PATCH to accept a status-only body.** A body mixing status and filing stays 400. Needs uac-r2's agreement and their three pinning tests:
    - `CommunicationFiling_WithTheAssociationStatus_Is400_TheStatusIsTheCallersOwnUpdate`
    - `Filing_ABodyNamingAnythingButTheFiling_Is400_BeforeAnyRightsQuestion`
    - `CommunicationFiling_ARefusedReFile_400_...`
- **Status semantics.** The mirror (`TargetsOf`) treated only Suggested as unconfirmed. Dev email counts on 2026-12-06: Resolved 172, Suggested 80, Pending Review 22, Ambiguous 6, Unresolved 1, no status 92 (created 2026-04-04 to 2026-11-25).
  - **Owner: only Resolved is confirmed.** Every other status, including none, is unconfirmed. Nothing is written, and each status is counted.
- **Also found:**
  - A refused panel Confirm looks like success: `EmailConnectionsReview.confirmCandidate` ignores the result.
  - A pair-type-only change (`sprk_regardingrecordtype`, making another lookup the primary) runs no mirror.
  - The task 154 test `AfterANonParentOnlyChange_TheNextParentMove_...` no longer tests what its name says.
