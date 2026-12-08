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

## Section 11: the TodoExistsAsync overload

- **Existing:** `TodoExistsAsync(string title)` in the same service, the job's only dedup.
- **Extension:** extended with a Rule 4 overload keyed on (regarding invoice, assignee), as uac-r2 asked. No second helper.
- **Cost of doing nothing:** with the title key, a second invoice with the same name gets no to-do, and every approver of one invoice would collapse into one to-do.
