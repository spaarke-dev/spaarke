# Task 049 - securing the import batch's status and approval columns

## Step 1: who writes the batch (map of 2026-12-25, from the code only; DEV not queried)

- Writers, all in the BFF and app-only: `OnboardingBatchCreateService` (create as Draft; policy request) and `OnboardingApprovalService` (Approved, with the four approval columns). No release route exists yet (062). The job writes nothing on the batch yet; stages 034 and 037 will.
- Every generic path found refuses the whole table (`RecordTableRules`, `CreatedOnlyByItsWriter`): create, chat tools, record update, playbook update nodes and mapping, child-record routes, field-mapping push, Repair, work products. The bulk writer does not admit the table. Playbook create nodes and the Office and workspace writers were not traced one by one.
- `ApprovedFieldsMatch` refuses null and empty on one or both sides. Text of spaces only is not treated as empty.
- The approval's Decision Record already names the setting (`fourEyes`), the creator and the approver.

## Decisions

1. **The table refusal stays the one mechanism.** It covers every column, so no second refusal is added. The column list is named once in shared code and each column is tested on create, update and field mapping. This is what uac-r2 asked for ("refuse every column above"), to be confirmed in their review.
2. **A separate script**, `Setup-OnboardingBatchSecurity.ps1`: dry run by default, `-Apply`, `-Verify`, `-Rollback`. The schema script writes without a switch and can only secure lookups; mixing the two conventions in one file invites a live run by mistake.
3. **`sprk_loadedby`** is created and secured by that script. Its writer is task 042.
4. **Restrict on delete** for the eight lookups waits for the helper of ip-module-r1 (`Set-LookupDeleteBehavior`), which is not on this branch. No second helper is written.
5. **Who voids an approval** (uac-r2, 2026-12-25): the BFF moves Approved to Staged, never the job; bound on 031, 042 and 049. The code for it is built in 042, not here.

## Part B: the script (2026-12-25, tested against a fake Dataverse only)

- Profiles: the existing BFF writers (approval columns, `sprk_loadedby`) and readers (read on all nine); new `Spaarke Import Batch Shared Field Writers` (BFF and migration identity) and `Spaarke Onboarding Migration Field Readers` (migration identity, read only).
- It never changes members. The first `-Apply` creates the two new profiles, prints the members to add and stops; the second secures the columns. So a live step has an operator action in the middle.
- Dataverse refuses a field permission on a column that is not secured, so: check everything, secure one column, grant, read back, revert on failure.
- The ordinary-user check is `RetrievePrincipalAttributePrivileges`, read only, for a named ordinary user.
- To see on DEV: Restrict on the lookup to `systemuser`, the answer shape of that function, updating the number, memo and choice columns by full definition.
- **After the DEV apply, in one change:** the SpaarkeMaster export (secured flags, `sprk_loadedby` with its relationship, both new profiles) and `ScriptSecuredColumnsSourceGuardTests` (approval columns and `sprk_loadedby` in its pairs; a second grant shape for the shared columns; the migration reader profile). Not before: the guard would fail without the export.
- No CI job runs the onboarding Pester suites today.
