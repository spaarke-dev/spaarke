# Task 023 criterion 4: uac-r2 review findings (open)

Range reviewed: `4daeab5de8..70e7f32cea` on `ip-r1/task-023b` (slices A and B). Two independent Opus passes. Fix after slice C is committed, in one fix round, then send the fix range to uac-r2 (re-check of the fix diff only). Don't merge 023b until both passes are answered.

## Pass 2 (slice A, grant, call-site guard), received 2026-12-10: no live defect

### Fix now
1. **F4: one Decision Record create site no longer enforced.** `DecisionRecordContextImmutabilityTests.cs:79` allows `ExecuteTransactionAsync`, but `OneCreateSiteReachedByEveryEntryPoint` counts only `_writerClient.CreateAsync`. So `new CreateRequest { Target = record.Create }` at `DecisionRecordWriter.cs:2453` is an unguarded second create site.
   - `IpCloseDecisionRecord` (:383) can be built by anyone, and `CommitIpCloseAsync` never checks the table or id of `record.Create`.
   - Fix: give `IpCloseDecisionRecord` an internal or private constructor so only Build makes one.
   - In Commit, assert the table is `sprk_decisionrecord` and the id equals the deterministic id.
   - Extend the create-site guard to require exactly one `new CreateRequest` for that table, inside `CommitIpCloseAsync`.
2. **F3: `IpCloseWriterCallSiteGuardTests` (:156-190) can be bypassed.**
   - It matches only the literal `ExecuteTransactionAsync(`, so a method group or a space before `(` passes.
   - Its method finder needs an access modifier, so an unmodified private method after `CommitIpCloseAsync` is attributed to it.
   - A second `CommitIpCloseAsync` overload passes.
   - Fix: replace it with an IL scan (Mono.Cecil; copy `BillingRuleDefinitionCallerGuardTests`). Pin every call AND delegate reference to `ExecuteTransactionAsync` and `CommitIpCloseAsync` to the exact caller, with exactly one declaration of each. Keep the must-fire controls.

### Also fix (cheap)
3. **K1: Commit checks only the table and version of the right's update** (`CommitIpCloseAsync` :2443). With the Global grant, the writer could set `sprk_familyid` and move a right across a family or secure boundary; only `BuildCloseUpdate` (:471-484) stops it.
   - Fix: Commit refuses any attribute outside `NonRoutineCloseColumns`, with a must-fire test.
4. **K2: the grant script has no rollback.** Add `-Rollback` to `scripts/Set-OntologyWriterIpCloseGrant.ps1`: remove exactly the six privileges, with the same checks and a read-back.

### Record (no fix)
- **K3:** `IpCloseWriterRoleGuardTests` is exact only for `sprk_ip*` tables. Nothing pins the writer role's full set. A follow-up to pin it is welcome; it doesn't block.
- **K4:** Read on `sprk_ipright` should not be needed. The proof is one real non-routine close on DEV after the grant (applied 2026-12-10, VERIFY PASS). This needs the 023b code deployed to DEV (`/bff-deploy` through the uac-r2 gate), so it happens at deploy time. Report the result to uac-r2.

### Clean
- All seven pins assert the new rule.
- The family stamp is server-only.
- Only the writer creates Decision Records.
- The readers run as the caller or never see IP records, and the external plane can't reach them. The slice C readers audit is still owed.

## Pass 1 (close path, conditions 1-7): pending
