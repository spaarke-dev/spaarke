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
