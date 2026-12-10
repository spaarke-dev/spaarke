# Task 023: status lifecycle from stage, closed reason, non-routine close as Decision (FR-06, FR-14) — state (2026-12-09)

Rigor FULL. Branch `ip-r1/task-023` (worktree `C:\wt\ip023`), from `work/spaarke-ip-module-r1` at e2dfc55875. BFF code on the branch only. Nothing deployed, no dev Dataverse writes.

**Status: PARTIAL.** Criteria 1-3, 5-11 are built and tested. **Criterion 4 (non-routine close writes one Decision Record entry) is NOT met**: the POML escalation trigger fires (below). The typed stage change refuses a non-routine close fail closed (500 `ip_check_failed`, nothing written) until the owner decides.

## What was built

- **`Services/Ip/IpStatusRules.cs`** (replaced the 021 seam):
  - `Evaluate(Input)`: pure core. From the stage row (code, IP type, lifecycle, ST.27 state and stage) and the closed-reason row it returns the derived lifecycle / ST.27 state / ST.27 stage, or the first refusal. For a Closed right the ST.27 state comes from the closed-reason row and the ST.27 stage from the stage row (data model, not hard-coded codes).
  - `ResolveAsync(row, read, ct)` reads the stage (then, only for a closing stage whose cheap rules pass, the closed reason) through the reader it is given; `CheckAsync` is the create-path rule (`IpRuleRow.Rule`) and returns `PreWriteResult.Add(lifecycle, st27state, st27stage)`.
  - Rules and codes: lifecycle named and different from the stage's, or named with no stage -> `ip_lifecycle_written_directly`; closing stage with no reason -> `ip_close_without_reason`; reason on a stage that does not close -> `ip_closed_reason_without_close` (new); stage of another IP type -> `ip_stage_iptype_mismatch` (new). Fail closed: no reader, an unparseable stage or reason, a stage with no lifecycle, a reason with no ST.27 state is `ip_check_failed` (500, undecided); a missing stage or reason is the uniform 404.
  - `StampApproval(stageCode, given, actingUser, today)`: only `APPROVED_TO_FILE` stamps; a missing approver becomes the acting user (contact cleared), a missing date becomes today; given values are kept.
- **`Services/Ip/IpStageChange.cs`** (new) and route **`PATCH /api/ip/rights/{id:guid}/stage`** (`IpEndpoints.ChangeStageAsync`): the typed stage change. Body: `sprk_stageid` (required), `sprk_closedreasonid`, optional `sprk_approvedbyuserid` / `sprk_approvedbycontactid` / `sprk_approvedtofileon`. Reads the right as the caller, builds it as it will be, runs the classification (a move out of Planned needs its required links and facts) then the status rules, stamps the approval, and writes ONE version-conditional PATCH as the caller (stage, closed reason or null, the three derived columns, approval). 412 -> 409 `ip_change_conflict`.
- **`IpKeyFieldChange`**: the right's key fields now include the parent (`sprk_parentrightid`) and the facts (`sprk_entitysize`, `sprk_markform`, `sprk_kindofmark`, `sprk_register`); a null Choice clears. The stored stage, closed reason and lifecycle are read as context (`RuleContext`, replaces `ClassificationContext`; never written) so the status check sees them (criterion 10); derived status columns are never written by a key change. A change to a right's filing type or office reads the rights that name it as parent (`_sprk_parentrightid_value`, one page) and runs the PARENT rule on each against the parent as it will be (`IpClassificationRules.CheckParentAsync`), refusing with the first child's code (a second page or a failed read is `ip_check_failed`). Reads (`ReadStoredAsync`) and response helpers were made internal and shared with the stage change.
- **`IpClassificationRules`**: `RunAsync(parentOnly)` shared by `CheckAsync` and the new `CheckParentAsync`.
- **`RecordTableRules.Ip.cs`**: the right's `WriterOnlyColumns` add lifecycle / ST.27 state / ST.27 stage; `FixedAfterCreateColumns` add stage, closed reason, parent and the four fact columns (the create takes them; generic updates refuse them); `MappingProtectedColumns` add the derived status columns.
- **`OwnedChildWrite.WithColumnsSet`**: accepts a `long` choice number (the derived status columns).
- **`IpErrorCodes`** (file owned by 021): `ClosedReasonWithoutClose`, `StageIpTypeMismatch` added. **`IpFilingTypeReader`**: `TextOf/NumberOf/FlagOf/LookupOf` made internal.

## Decisions

1. Lifecycle is derived only from the stage row (no hard-coded stage codes except `APPROVED_TO_FILE` for the stamp, which the design names).
2. A create at Approved to file does not stamp (the requirement says "moving"); a right created with no stage derives nothing (forms always send one, task 042). Owner option.
3. The stage change does not run the family or identity checks (a stage change touches neither).
4. A reopened right (a stage that does not close) has its closed reason cleared in the same PATCH.
5. Children are read as the caller; an app-only count (`TopCount = visible + 1`) detects a child the caller cannot see and the change then fails closed (`ip_check_failed`, review finding fixed). More than one page of children fails closed; a parent cycle is blocked by the platform (hierarchical relationship). Links are read as the caller (a link the caller cannot see makes a required link look missing, which refuses: fail closed).
6. A non-routine close is refused on the CREATE path as well (`IpStatusRules.CheckAsync`), not only on the stage route (review finding F1 fixed). A historic import of an abandoned/withdrawn right therefore cannot be created closed until the owner decides the Decision Record path (add to the owner question).
7. A closed-reason row with no `sprk_nonroutine` value is unreadable (fail closed), never routine.
8. Re-sending the stage a right already holds stamps nothing (a retry must not replace the approver).

## ESCALATION (criterion 4): non-routine close as a Decision Record

The POML trigger fires. `DecisionRecordWriter` (`Services/Signals/DecisionRecordWriter.cs`) creates through the `OntologyWriterDataverseClient` identity (not the caller), requires a catalog action code, and supports only the subjects in `SignalAndDecisionRecordRegardingLookupByEntity`, which has no `sprk_ipright`. It therefore cannot share the right's version-conditional caller PATCH, and the stage change cannot write "the right closed" and "the Decision Record entry" atomically. Options for the owner and uac-r2 (decide with DEF-11):
- (a) One `ExecuteTransaction`-style batch (right PATCH + DR create). Needs the caller-authorization pre-check first, since the batch is app-only.
- (b) Create the DR first with a deterministic key, then the PATCH (a failed PATCH leaves an orphan DR to void).
- (c) PATCH, then the DR, with a repair job for the gap (the `RecordProcedureDecisionJob` precedent). The trigger says to escalate rather than do this.
**Decided 2026-12-09: option (a)** (owner), accepted by uac-r2 with binding conditions. Slice A (582c1d6060): the Decision Record side. **Slice B (branch `ip-r1/task-023b`):** the stage route writes a non-routine close as the writer identity in ONE transaction after a caller-as-caller probe (`IpStageChange.CloseNonRoutineAsync`): Write+Append on the right and AppendTo on the stage and closed reason (403 denied; 403 `ip_close_access_unverified` when unknown); approval columns in such a body are refused (400); the update is the fixed `NonRoutineCloseColumns`, built server-side, conditional on the version the server read; a re-send of the close the right already has writes nothing. **Walls (task 031) hook point:** `IpStageChange.NonRoutineCloseWallHook` (empty; walls are not on this branch). **Known limit (as for Unsecure):** the caller's rights are checked before the write and can change in between (one request). Writer role grant: 6 IP privileges at Global (Write, Append, AppendTo on the right; AppendTo on family, stage ref, closed-reason ref), declared in the role XML and `scripts/Set-OntologyWriterIpCloseGrant.ps1` (NOT applied; uac-r2 gate + owner OK). `prvAppendsprk_ipright` is beyond uac-r2's first list: Dataverse needs it to set the right's lookups. Guards: `IpCloseWriterRoleGuardTests`, `IpCloseWriterCallSiteGuardTests`, `IpStageChangeFieldSecurityGuardTests` (pins the 8 columns; the source has no `sprk_ipright` Entity.xml until task 046, ratchet). Slice C: the create path's refusal, readers audit, D-129 decider contact on the IP close record, POML, publish delta.

Original analysis — all need: a subject lookup on `sprk_decisionrecord` for an IP right (or a family-core subject plus the untyped pair), catalog action codes for the four non-routine reasons (Abandoned, Withdrawn, Surrendered, Stop prosecution), and uac-r2 agreement. **Recommendation:** (a), with the right as the subject, decided together with DEF-11. Until then the stage change returns 500 `ip_check_failed` ("Closing for this reason must be recorded as a Decision ... nothing was changed") and writes nothing; routine closes (Expired, Not filed, route-completed reasons) work.

## Tests

- `tests/unit/domain/Ip/IpStatusRulesTests.cs` (new, 29 tests): derivation, closes, ST.27 from the closed-reason row, lifecycle-written-directly, IP type mismatch, fail closed, stamp, registry locks.
- `tests/integration/data-mutation/Ip/IpStageChangeTests.cs` (new, 20): PATCH content, routine closes, non-routine refused, reopen clears reason, stamping, WO-TM-IR-style move out of Planned refused without the link, fail closed, 404, 409.
- `IpKeyFieldChangeTests` (+9): facts as key fields, parent via key-fields, continuation re-parented to a provisional refused, children re-check (refused / allowed / not read when unrelated / one page limit), stored status never written. The 021/022 fixtures gained the stage row's columns and an empty child list.
- Contract tests (+3) and the route-authorization ledger (`HandlerDecision` for the stage route).
- Mutation proof: removing the children check or the non-routine refusal fails 3 of the new tests.

## Review (adversarial-reviewer, once) and triage

Fixed now: create-path non-routine close (F1), hidden children fail-open (F1), re-stamp on re-sent stage (F1), non-routine flag missing treated as routine (K4), 500 added to the route's ProducesProblem, seam test for the derived create columns (F2), POML status set to completed-partial (F4). Known limits kept: approval date is the UTC date (forms should send the local date, the route accepts one; K); a stored lifecycle that disagrees with its stage row (after a reference-content re-release) is refused as `ip_lifecycle_written_directly` on a key change (K1, better as undecided; a follow-up); the approval columns stay writable through generic updates (K3, outside the acceptance criteria); the non-routine refusal is 500 `ip_check_failed` (looks like a check fault; give it its own code with the escalation decision).

## Results

- Unit/seam/data-mutation/contract suites (`Sprk.Bff.Api.Tests`, filter Ip|RecordCreation|RecordTableRules|OwnedChildWrite|ChildRecord|DecisionRecord): 10284 passed, 0 failed, 10 skipped (before the review fixes); re-run after them recorded in the task report.
- `Spaarke.ArchTests`: 3127 of 3134 passed; the 3 known failures remain (ISS-039 seed, Core User linking ratchet, 022b access-permission tables); 4 failures were mine and are fixed (run-as-user PATCH census, HandlerDecision file:line, fixed-after-create update listing, caller-identity write listing).
- Mutation proof: removing the children check or the non-routine refusal fails the new tests.
- Publish-size delta (CLAUDE.md §10): fresh `origin/master` (27936c9f03) Release publish vs this branch, both short-path, 186 files each, `Compress-Archive` zips: 44,280,381 -> 44,350,793 bytes = +70,412 bytes (+0.07 MB, under the 5 MB threshold). No new package, no new DI registration (static classes, ADR-010).

## Deferred / for other sessions

- Criterion 4 (above): owner + uac-r2.
- Design §5.5.5 says Not filed has ST.27 stage Unspecified; the closed-reason table has no stage column, so the stage comes from the Closed stage row (the data model). Owner to confirm or add a column.
- Merge notes: `IpErrorCodes.cs`, `IpKeyFieldChange.cs` (key-field list, `ApplyAsync`), `RouteAuthorizationGuardTests.Ledger.cs`, `IpRightChecks`/`IpWritePathFoundationTests` order list (025 adds `ParentRule`) may conflict with siblings 024/025/032. 025's `CheckParentChange` core can be passed `true` by the key-field parent change when it lands.
- Task 042 forms must send a stage on create (a right with no stage derives no lifecycle) and move stages through the new route.
