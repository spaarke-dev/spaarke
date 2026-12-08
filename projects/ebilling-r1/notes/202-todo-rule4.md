# Task 202: To Do Generation Rule 4 ("Invoice Pending")

## Decision

EB-D-278 (owner, 2026-12-08, "Keep and fix"). The issue is ISS-068 (#3935).

## The problem (master 8ac3a23122)

`TodoGenerationService` Rule 4 creates "Invoice Pending: {name}" for every `sprk_invoice` with statecode 0 and statuscode 1. Since D-41, statuscode 1 means In Review. The rule has three defects:

- It ignores `Ebilling:Enabled`. The `EnableEventSourcedGeneration` flag gates only Rules 1 and 3.
- It assigns the to-do to the core record's responsible contact (`AssignedToDefaults`), not to the invoice's approvers.
- It dedups by title only, so a second invoice with the same name gets no to-do.

## uac-r2 agreement (2026-12-08)

uac-r2 agreed to items 1–3. ebilling-r1 builds the fix, and the PR goes to uac-r2's gate. uac-r2 has nothing in flight on the files, and #3907 does not touch them.

Conditions:

1. **Create path.** Every to-do goes through `CreateTodoAsync`. Its owner comes from `RecordOwnershipContext.ForChild` over the invoice regarding (task 146; secure if any). There is no direct create.
2. **System work.** No `sprk_createdbyperson` and no RequestedBy, so the job stays a PersonLessWriter. The approver is never written as the creator.
3. **Approvers.**
   - Read app-only, at generation time, from the stored N:N `sprk_invoiceapproval_eligibleapprover_contact` on the Pending portion.
   - Assign only contacts in that set.
   - When the set is empty, fall back to `AssignedToDefaults`, unchanged.
   - Never a team, never an email match.
   - Add no grant or share for the assignee: their sight comes from the invoice family's grants.
4. **Dedup.** A to-do with regarding = the invoice and `sprk_assignedto` = the approver counts as existing in every statecode and statuscode (task 097 F6). This is a Rule 4 overload of `TodoExistsAsync`. Rules 1, 2, 3 and 5 keep the title dedup.
5. **Switch.** When `Ebilling:Enabled` is off, Rule 4 creates nothing and logs a skip. A test proves the switch is read before any query.
6. **Tests.**
   - Two invoices with the same name both get to-dos.
   - One to-do per eligible approver.
   - A dismissed to-do is not regenerated.
   - An empty set falls back.
   - The switch off creates nothing.
   - A secure invoice's to-dos are owned by the Secure team.

## Item 4: waiting on the owner

Should Rule 4 complete the other approvers' open Rule 4 to-dos once the invoice leaves In Review? uac-r2's access view is that this is right if it is scoped this way:

- touch only open to-dos that Rule 4 generated (regarding the invoice, assigned to an eligible approver, Rule 4's shape);
- never touch a person's own to-do;
- write state only;
- run as system work through the same owned-child path.

## Build and review (2026-12-08, C:\wt202, branch fix/ebilling-todo-rule4)

- Publish-size delta against fresh master at the same base (b7d4725341), zipped Release publish: +3,210 bytes, 186 files on both sides.
- One adversarial review (Opus). No runtime defect. Fixed in scope:
  - **F2:** the same-name test passed on the old title dedup. The to-do fake now holds the rows the run created, filtered by the query's conditions.
  - **F2:** the approver fakes ignored the query conditions. They now answer only a Pending-status query with the invoice in its In list, and an intersect query with the portion in its In list. A new test covers the second batch (101 invoices).
  - **K3, hardened:** the approver reads were paged with an order on the intersect columns, which no other reader of this N:N does. If paging hit the cap, approvers would be lost and those invoices would fall back to the default person. Both reads are now single unpaged reads in the resolver's shape. A cut-off result throws, so the batch fails closed.
  - **K:** the fallback test now asserts that no assignee is supplied.
- Known limits, recorded and not changed:
  - **Fallback dedup is broader than the condition's wording.** With no stored approver, any Rule 4 to-do on the invoice counts as existing. Example: an invoice whose approvers already have to-dos, and whose set is later emptied, gets no extra default-person to-do. This is deliberate. The PR asks uac-r2 to confirm it.
  - **After deploy, older to-dos stay open.** An In Review invoice that already holds a title-dedup to-do for the default person keeps it beside the new approver to-dos. Item 4 (completing them) waits on the owner.
  - **Several Pending portions are merged.** This is not a real path in R1: `EligibleApproverResolver` reads at most two portions and refuses when the count is not one, and multi-portion approval is out of R1.
  - **One dedup query per (invoice, assignee).** A per-batch read would conflict with uac-r2's condition that dedup is a `TodoExistsAsync` overload. R1 volumes are small.
  - ~~The batched approver read is a second reader of the stored N:N.~~ **Resolved (uac-r2 review, bd43ddd1e9):** the read moved into `EligibleApproverResolver.ReadStoredForPendingPortionsAsync`. It is static, app-only and fail-closed, and a cut-off case test was added. uac-r2 OK'd the fallback dedup and the old to-dos as known limits.
  - **`failed` counts mixed units.** A failed approver read counts invoices; a failed create counts to-dos.

## Section 11: the TodoExistsAsync overload

- **Existing:** `TodoExistsAsync(string title)` in the same service, the job's only dedup.
- **Extension:** extended with a Rule 4 overload keyed on (regarding invoice, assignee), as uac-r2 asked. No second helper.
- **Cost of doing nothing:** with the title key, a second invoice with the same name gets no to-do, and every approver of one invoice would collapse into one to-do.

## Task 202b: close the to-dos after review (owner "Yes, close them", 2026-12-08)

uac-r2 agreed the scope the same day:

1. **Match.** Open `sprk_todo` rows with regarding = the invoice, name BeginsWith "Invoice Pending: ", and `sprk_createdbyperson` null (Rule 4 writes no person; a person-made to-do has one), whose invoice was read and is no longer Active / In Review. No assignee condition: the approver set may have changed since creation. A test proves a person-made "Invoice Pending: ..." to-do stays open.
2. **Write.** An Update with only statecode and statuscode. No owner, regarding or person change, so access is unchanged, secure invoices included. If a guard needs it, the write is listed as a PersonLess sprk_todo Update.
3. **Reads.** Behind `Ebilling:Enabled`, with the rest of Rule 4. Batched invoice reads; a cut-off or faulted read closes nothing for that batch and counts as failed. An invoice that cannot be read, or was deleted, closes nothing.
4. **Completed or Dismissed.** No access effect; the owner's product call, recorded in the PR.

One review pass at uac-r2's gate.

### 202b build and review (2026-12-08, C:\wt202b)

- Seeding proof: with the `sprk_createdbyperson` Null condition removed, `Rule4Close_PersonMadeTodoOnTheSameInvoice_StaysOpen` fails (the person's own to-do is closed); restored.
- Publish delta against fresh master at the same base (dfba1b9fd2), zipped Release publish: +3,034 bytes, 186 files on both sides.
- One adversarial review (Opus). Fixed in scope:
  - **F1, Superseded.** Superseded is the one status that can return to In Review (the supersede undo, `SubmissionCommitGate.ReopenSupersededAsync`, possibly days later). The Rule 4 dedup counts a closed to-do as existing, so closing them would leave a reopened invoice with no to-do for anyone. Superseded is no longer "settled": its to-dos stay open, as before 202b.
  - **F1, count.** A faulted in-review scan dropped the close step's failure count; now `failed + 1`.
  - **F2, tests.** The status-read fault and cut-off tests now fault only the status read and assert the exact count. A new test proves a dismissed to-do and a non-Rule 4 title on the same invoice are not touched. A new test pins the F1 count fix.
- Known limits, recorded and not changed:
  - **K2, scan cap.** The close scan reads open Rule 4 to-dos oldest first through the job's pager (5,000 rows). If the oldest 5,000 all belong to invoices still in review, newer to-dos of settled invoices wait; the cap warning is logged. Not reachable at R1 volumes. A link-entity filter to the invoice would remove it, but departs from the agreed shape.
  - **K1, person marker.** `sprk_createdbyperson` is stamped only on app-only creates; a to-do a person made on the native form has it null. Such a to-do titled exactly "Invoice Pending: ..." and regarding a settled invoice would be closed. This matches the rule uac-r2 set; it is rare.
  - **K1, job result.** The closed count appears in the log line, not in the job's result JSON.
  - **Superseded to-dos stay open.** A correction that is accepted leaves the superseded invoice's to-dos open. Closing them safely needs the supersede undo to reopen them (a second writer); not built.

### 202b decisions after the gate

- **Closing status: Completed** (owner, 2026-12-08, typed in this session). `SettledInvoiceTodoStatusCode` = 2, statecode Inactive; no code change.
- **uac-r2 gate on #3958 (head f24a775e34): changes requested, one item.** A to-do a person made in the native form has `sprk_createdbyperson` null. The close scan now also requires `createdby` = the job's own identity (`GetCurrentIdentityIdAsync`, WhoAmI, once per run); if it cannot be read, nothing is closed and one failure is counted. Superseded staying open was agreed. This closes the "person marker" known limit.
