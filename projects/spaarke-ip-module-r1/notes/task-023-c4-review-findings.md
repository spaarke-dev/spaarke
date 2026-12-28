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

## Pass 1 (slice B close path), received 2026-12-10: conditions 1-6 hold in code

The probe fails closed: null, partial, faulted, unwired and no-token answers are all 403 before any write. Existing checks run first and `RequireAuthorization()` is kept. The body is limited to the allowed set, and reference ids are read as the caller from fixed tables. The update uses the fixed columns and the server-read version, and the transaction runs update then create. Attribution comes from WhoAmI.

### Fix now
5. **F3: the call-site guard has more holes.** `IpCloseWriterCallSiteGuardTests.cs:152` exempts `DecisionRecordWriter.cs` from the IP-table check. So `_writerClient.UpdateIfRowVersionMatchesAsync(IpRightTable, ...)` inside the writer, or a table passed as a variable, opens a second Global-Write path on `sprk_ipright` while the guard stays green. A method group `records.CommitIpCloseAsync` with no parenthesis also slips past.
   - Fix: the IL scan (item 2) must also cover every writer-client `Update*Async` and `AssignAsync` whose table isn't a known non-IP constant, in every holder including `DecisionRecordWriter`, plus delegate references.
6. **F3: a vacuous assertion.** `IpStageChangeNonRoutineCloseTests.cs:190` uses `GetAttributeValue<EntityReference>("sprk_createdbyperson")?.Id.Should()...`, which skips when the column is absent.
   - Fix: assert `NotBeNull()` first, so condition 6's second column is proven.

### Also fix (cheap)
7. **K1: a stray Decision Record at the deterministic id blocks the close.** A record created by an admin gives `IpCloseAlreadyRecorded` and a 409 "reload and try again" forever (`IpStageChange.cs:396`), because the version never moves.
   - Fix: a distinct code, 500, saying an existing record blocks the close.
8. **K3: the walls hook can be left empty.** `NonRoutineCloseWallHook` (:463) is empty until task 031.
   - Fix: add a must-fire placeholder test (for example, one that fails once 031's wall rules exist and the hook is still empty), or file a tracked issue so 031 can't land without filling it. Prefer the test.

### Record (no fix)
- **K2:** a re-sent close returns 204 even when a direct Dataverse close left no Decision Record (:362). This is the general ADR-002 limit.
- **K4:** `IpStageChangeFieldSecurityGuardTests.cs:46` returns early while `Entity.xml` isn't in source. It becomes live with task 046 (#3954). Low risk: a secured column would make the writer's update fail closed.
- **D-129 decider contact:** tracked by slice C.

## Next
After slice C commits: one fix agent covers items 1-8 in `C:\wt\ip023b`, then send the combined fix range to uac-r2 (re-check of the fix diff only), then merge 023b.
