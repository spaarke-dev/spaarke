# Task 413 — design escalation (2026-12-11)

The 413 executor (opus, FULL) stopped at step 1 with nothing built. The worktree `C:\code_files\spaarke-wt-rre-t413` is still clean at 27a764efd3.

## Decisions needed

| # | Question | Recommendation | Who decides |
|---|---|---|---|
| D1 | How recalculation moves and protects `sprk_duedate`. 404 left it off the allow-list (D-404-10), `EngineEventWriter.Fields()` writes only final due date and base date, and no due-date provenance is recorded at create, so a recalculated due date is today either always held or written unchecked. | (a) Add a `DueDate` member to `EngineEventWriter` (via `EventStateColumns.AddDueDate`). Record its provenance at create and on update. Give it the ladder Human > Engine > Default, which rules cannot name. This edits 305/404 files and adds a site to the #3933 due-date ArchTest baseline. | Main session (project design); the diff goes to uac-r2. |
| D2 | Where change-set items live for secure families. `sprk_rulesimulation` is non-secure and parentless (303), there is no new table, and rollback needs before-values. | (c) First slice: the non-secure partition only. Secure partitions are reported "waiting" and nothing about them is stored. | uac-r2 (asked 2026-12-11; options (a) per-partition row owned by the family's Secure team, (b) child `sprk_event` items under the Task's source Action). |
| D3 | Approval and Decision Record. `DecisionCommitService.CommitAsync` needs a Signal and a catalog entry. 410 (the Decide-lane pattern) is blocked on IP 064, and approver authorization is 418. | 413 builds the services, taking `approvedBy` and a four-eyes check. The approval endpoint and one Decision Record per partition follow in a later task, after 410 and 418. | Main session. |
| D4 | `sprk_rulesimulation` is not registered in `RecordTableRules` (303 handed that to 414, which depends on 413). | 413 registers it (uac-r2 hot path; the diff goes to uac-r2). | Main session. |
| D5 | IP OQ-8 (renewal update-in-place vs supersede, Cancelled state) is open, so rollback for renewal rows is undefined. | 413 covers `sprk_event` Tasks only. Renewal recalculation moves to 405 once OQ-8 is decided. U-15 only changes which milestone Actions trigger. | Main session. |
| K3 key | `hfc:{target}:{column}:{raised-over}:{proposed}` keeps the values in the non-secured `sprk_intentkey`. | Hash the two values in the key for secure or Restricted targets. | uac-r2 (asked 2026-12-11). |

Not blocking:
- The held-change ids already differ when two proposals differ.
- K3 parent rule: file the held change under the target Task's own parent, and refuse a mismatch. Must-fire and must-not-fire tests.
- K4 is met by `AssignedToDefaults`.
- K2: no change.

## Proposed split

- **413a:** change-set model; compute for an anchor change and for a release change; apply; rollback of non-secure `sprk_event` Tasks. Uses D1(a), D2(c) and D4. Adds a `rules.recalculate` `IJobHandler`, and an `IReleaseImportedHandler` that only computes a change set (the default after a release is new Actions only). Includes the K3 and K4 tests.
- **413b:** approval endpoint, one Decision Record per partition, the approver's Write check per right at apply, four-eyes. Needs 410 and 418.
- **413c:** secure partitions, after uac-r2 decides D2.
- **405 (after OQ-8):** renewal-row recalculation and rollback.

## Answers (2026-12-11)

- **uac-r2, D2:** (c) is accepted for the first slice. Secure partitions are reported as "waiting" by COUNT only: no ids, names or values, and nothing stored. Later it is **(b)**, not (a), with these conditions:
  - the item is a child `sprk_event` under the Task's source Action, owned through `RecordOwnershipResolver`;
  - K3 holds (the target is a child of that same Action);
  - the item's value columns are writer-only;
  - the simulation row carries only counts and statuses for secure partitions;
  - rollback reads as the app, but only for a caller authorized on the target, and the K1 rules apply to any rollback endpoint. This is 413c.
- **uac-r2, K3 key:** a breach. A hash is not acceptable either, because low-entropy values can be guessed back from it. For secure or Restricted targets, the key carries a server-generated opaque GUID token per distinct (raised-over, proposed) pair. The mapping lives only in the secure-owned (b) item, and the same proposal reuses its token through an app-side lookup of the open item. The HMAC alternative is rejected, because it needs a Key Vault secret the owner would have to provision.
  - **In 413a:** a held change on a secure or Restricted target is not raised. It is counted as "waiting", nothing is stored, and the token arrives with 413c.
  - **Must-fire test:** for a secure target, neither value appears in the key, the description or any Task column.
- **Main session, D1, D3, D4, D5:** the recommendations are adopted: D1(a), D3 (services now, endpoint in 413b), D4 (413 registers `sprk_rulesimulation`), D5 (`sprk_event` Tasks only; renewal rows go to 405 after OQ-8).
- **413a is startable** with these answers. 413b needs 410 and 418; 413c is the (b) storage plus the tokens.
## 413a second escalation: decisions (main session, 2026-12-11)

The 413a executor stopped with nothing built: the slice was too large and seven points were undecided. All seven are decided here; the executor's recommendations are adopted unless noted.

1. **Matching after a release change.** Match on (`sprk_sourceaction`, `sprk_rulekey`, `sprk_memberkey`). `sprk_intentkey` is never rewritten. **Added:** when recalculation applies to a matched Task, it also writes the executor claim for the NEW-version intent id, pointing at that Task. A later `rules.evaluate` of the same Action then gets AlreadyApplied instead of creating a duplicate (the wave-3a interplay). Must-fire test: recalculate after a version bump, then re-evaluate the Action; nothing new is created.
2. **What 413a applies.** Date changes on matched Tasks only. Created and superseded items are counted and listed, never applied, until the status-field owner exists (Q-404-1/2).
3. **"Changed since".** An expected-current check in `EngineEventWriter`, modelled on `RaisedOver`: apply expects the before-value, rollback expects the after-value. A mismatch is Held, which goes through `WriteFieldAsync` and the existing K3 secure check, not a copy of it.
4. **Storage.** The per-line diff is always the Stored File (`StoredFileService.CreateForAppAsync`, purpose Rules simulation report); the `sprk_rulesimulation` row carries counts only. Size limit: at most 5,000 items per change set; above that it is refused with `rules.recalc.too_large`.
5. **Four-eyes with no requester.** A change set started by a job or the release handler has no requester, so any authorized approver passes. Four-eyes is always on until DK-SETTINGS (418) exists.
6. **Release handler.** Only enqueues `rules.recalculate` (ids only: the rule-set id); the job pages through the affected Actions.
7. **D1(a) details.** The writer translates `AddDueDate`'s Web API shapes into SDK values, and that translation is the #3933 baseline site. A separate engine-only lookup, `FieldAllowList.FindForWrite`, is used by the guard and `WriteFieldAsync`; `Find` is unchanged, so rules still cannot name the due date.

**Split, run in order, one run each.** 413a-1 (D1(a) plus point 3) waits until the K3 fix's second commit is merged, because both edit `UpdateFieldHandler.cs`. Then 413a-2 (D4 registration plus the change-set model and store; diff to uac-r2), 413a-3 (compute, apply, rollback; K3 tests; secure count only), 413a-4 (job, release handler, module, gates).
## D6: owner of a change set (uac-r2 ruling, 2026-12-11)

Every change set (person-started or job/release-started) and its report Stored File is owned by the **customer's restricted-content owner team** (`RestrictedContentOwnerTeam`, owner rounds 131/136: no members, in the customer's top business unit, its role grants Read at Basic only). The BFF is the only reader and filters per reader. Options (a), (b) and (c) were rejected: (b) needs a new team per environment; (c), the root unit, holds product data only.

**Binding conditions** (uac-r2 hot path, two review passes):
1. **A new ownership question.** Add one new question to `RecordOwnershipContext`, modelled on `ForOfficialRulesRelease`.
   - It is a private-init flag with one factory, `ForRulesChangeSet(table)`, allowed only for `sprk_rulesimulation` and `sprk_storedfile`.
   - It names no parent and no caller, and the resolver refuses a question that has gained either.
   - A caller-guard ArchTest pins its callers to `ChangeSetStore`.
2. **Where the business unit comes from.** The BFF application user's own business unit, read server-side, then walked up to the customer's top unit.
   - The resolver fails closed when there is no customer unit, when the walk reaches the Secure Record unit, or when the team is missing, ambiguous or has a member.
   - There is no fallback to a default team, the app user or the requester.
   - The refusal code is `RestrictedContentOwnerTeamUnresolved` or a code of its own.
3. **Roles.** No security role grants a business-unit, Deep or Global Read on `sprk_rulesimulation`. This is added to the role census.
4. **The read route (later).**
   - An admin or docketing policy is required.
   - The report's record ids are trimmed, as the caller, to the rows the caller can read.
   - Everyone else gets counts only, and secure partitions are count-only for everyone.
   - An unknown id and a denied id get the same answer.
5. **Tests.**
   - A must-fire test for each refusal.
   - The owner is never the requester's team.
   - A person-started change set gets the same team.

**Build slot.** This is **413a-2b**, the resolver question plus `ChangeSetStore` using it. It runs at the next free agent slot, before 413a-4. Its resolver diff goes to uac-r2.
## 413a-3 decisions (main session, 2026-12-11)

- **D7: the new-version claim is a claim-only row (option a).** It follows the UpdateField claim rows: a name only, not a Task, unassigned, with no member key, block id or dates. It is filed under the source Action, with `sprk_intentkey` = the new-version intent id.
  - Undo ignores it, the way it ignores UpdateField claim rows, using the same marker.
  - Recalculation matching never counts it, because it has no member key.
  - Rollback keeps it, so a re-evaluate stays AlreadyApplied and creates no duplicate.
  - A new lookup column (b) and executor matching (c) were rejected. This is a new engine row kind, so the diff goes to uac-r2.
- **D8: change sets carry stamps.** The 413a-2 model and report are extended.
  - At set level: the new `ReleaseId`.
  - For each changed item: `NewRuleVersion` and `NewContentHash`, plus the Task's own stamp before the change (rule version, release, content hash, and the engine and calendar versions when set), read at compute.
  - Apply writes the new stamp; rollback writes the earlier stamp back (FR-14).
  - These are ids and hashes only. The report schema version goes to `recalculation-report/2`. The diff goes to uac-r2.
- **Secure partition count.** `UpdateFieldHandler.HeldSecureReasonAsync` becomes `internal` and is reused, not copied.
  - One partition is counted per distinct secure root.
  - A secure target with no root is its own partition, keyed by its source Action.
  - Counts only; nothing is stored.
- **Compute input.** Compute takes already-evaluated input for each Action (action id, `OutcomePlan`, release id). 413a-4's job evaluates; tests supply plans through this seam.
- **uac-r2, 413a-2 (0dda0f0c87): ACCEPTED** (merged into the rules branch). **Condition for master:** today `ChangeSetStore.CreateRowAsync` owns the row through `ForRow(Table, [], callerSystemUserId: requestedBy)`, and the report file goes through `CreateForAppAsync(..., requestedBy)`. Both take the requester's team, which conflicts with D6. 413a-2b replaces both with `ForRulesChangeSet`. No 413a code reaches master until 2b has passed uac-r2's two passes. Test: neither the row nor the file of a person-started change set is ever owned by the requester's team.

## 413a-3 follow-up decisions (main session, 2026-12-11)

- **D9: undo never lists a claim-only row.** `UndoService` (task 403's area; a narrow change) leaves out rows with the claim-only shape: not a Task, no member key, no block id, no dates. If undo released a claim, the next evaluate would create a duplicate.
  - Tests: undo after a recalculation apply neither lists nor cancels the claim row; and the control, undo still lists the Tasks.
- **D10: a version bump that moves no date still claims.** A new change-set item kind, `ClaimOnly`, carries no date change. Apply writes only the D7 claim row for it, and rollback leaves it alone. The report counts these items, and the schema stays `/2`, which has not shipped. Without it, the next evaluate creates a duplicate Task, which is a defect, not a known limit.
  - Test: a version bump with no date change, then evaluate, creates nothing.
- **D11: apply writes the full new stamp.** That is the rule version, content hash and release, plus the engine and calendar versions current at compute, which the item now carries. Rollback still writes back the full earlier stamp. Provenance must name the versions that actually produced the date (FR-14).
- **413a-2b built** (`68762758b9`; with uac-r2 for two passes). **Master precondition added:** `config/restricted-content-owner-role.json` now grants Basic Read on `sprk_rulesimulation`. `Set-CustomerOwnerTeams.ps1` reads each table's privilege from metadata, so it throws in any environment without the table.
  - So `sprk_rulesimulation` must be in SpaarkeMaster and applied on DEV (task 700) BEFORE any 413a code reaches master. Otherwise every provisioning run breaks.
  - provisioning-r1 is told when 413a is near master.
- **D12 (2026-12-11): a version bump claims for closed and Pending Tasks too.**
  - A `ClaimOnly` item is listed for every matched Task whose new-version intent id is not yet held, whatever its state (Open with no date move, Completed, Closed, Pending). Apply writes only the claim. Dates and status are never touched.
  - Why: a rule version change must not bring back an obligation that is already completed, closed or awaiting confirmation. A new version that really adds an obligation has a different member key, so it is a different intent and is still created.
  - A secure Task is counted only. Tests: must-fire for a Completed and a Pending Task (bump, apply, evaluate creates nothing), plus the duplicate control.
## uac-r2 pass 1 on 413a-2b (68762758b9), 2026-12-11: FIX (queued; a fresh worktree from the pushed branch `work/spaarke-rules-engine-r1-t413a2b`)

**F4: the precondition was wrong.** `sprk_rulesimulation` is already in SpaarkeMaster source (61ad6e9751), but the latest RELEASED SpaarkeMaster (1.3.8.0, c5f183c22d) predates it.
- The control plane embeds `config/restricted-content-owner-role.json` (`Sprk.Provisioning.ControlPlane.Core.csproj:350`). `CustomerOwnerTeamsProcedure.ReadDeclaredAsync:1006-1025` throws `PrivilegeNameMismatch` when the table is missing.
- So H7c and H13 would fail on every stamp still on 1.3.8, ACME included.
- **Real precondition:** a SpaarkeMaster release carrying the table is published and imported on every stamp H7c targets BEFORE a control plane with this config deploys.
- On DEV, `Set-CustomerOwnerTeams -Apply` then `-Verify` runs before any BFF with 413a-4's wiring. That is a live change; the owner's go comes in the session that runs it.
- Tell provisioning-r1 and the release owner.
- Fix the text in `docs/data-model/sprk_rulesimulation.md:54,127` and in these notes.
- Add gates: `Sprk.Provisioning.ControlPlane.Tests`, `Set-CustomerOwnerTeams.Tests.ps1`, `Set-ProductConfigurationReadDepth.Tests.ps1`.

**F4: the Docketing administrator role** is Basic (owner question pending) and is shipped in `SpaarkeMaster/Roles`, not created live only.

**F3:**
- The depth guard misses privilege names in string arrays (`RuleSimulationReadDepthGuardTests.cs:154-158`; for example `writerRole { depth, privileges: [...] }`). Fix it, with a must-fire control.
- Add tests for `UnfiledFrom`, `UnsecuringRoot` and `PlannedOwningTeams` (`RulesChangeSetOwnerTests.cs:224-233`), and the remaining 5 of 10 file-side refusals in `StoredFileServiceTests`.
- `ChangeSetStore.cs:77` doc still says `CreateForAppAsync`.

**K1 (build now):** at `RecordOwnershipResolver.cs:6299-6305`, the WhoAmI row must be an application user (`applicationid` set or `accessmode` 4). `ChangeSetStore` gets the singleton resolver when 413a-4 wires it.

**Recorded:**
- **K2:** single customer per app registration.
- **K3:** platform and live-only roles are outside the census. Task 701 adds a live `-Verify` of Read depth.
- **K4:** a member later added to the team inherits Read; H7c and H13 detect it.
- **K5:** before 413a-4 deploys, confirm DEV has no change-set rows or files.
- **K6:** task 414's writers ask `ForRulesChangeSet` (a new allow-list entry, uac-r2 review).
- **K7:** reflection is out of the guard's reach.

**Read-route slice (task 414) must:**
- require SystemAdmin plus the marker, with a probe fault giving 403;
- load app-only through `ChangeSetStore.LoadAsync`, never through the finance file routes;
- trim every record id as the caller, with a timing-equalised probe, dropping the values of trimmed items;
- give counts only for secure partitions;
- answer unknown, denied, NotCompleted and ReportPending with one uniform 404;
- never let `sprk_createdbyperson` alone grant a read;
- audit every read.
- **Facts for the 413a-2b F4 text fix (2026-12-11):**
  - `sprk_rulesimulation` is LIVE on spaarkedev1, and `prvReadsprk_RuleSimulation` matches the config entry exactly (read-only checks by both this session and uac-r2).
  - SpaarkeMaster **1.3.9.0** (base master 1e77eb8a03, containing 61ad6e9751) carries the table; provisioning-r1 is building it.
  - The fix corrects `config/restricted-content-owner-role.json:55` `evidence` and `docs/data-model/sprk_rulesimulation.md:54,127`, and drops `not applied to any environment yet`.
  - **Precondition:** 1.3.9.0 is published AND imported on every H7c stamp before a control plane with this config deploys, with no manifest rollback below it. On DEV, `Set-CustomerOwnerTeams -Apply` then `-Verify` runs before the 413a-4 BFF.

## uac-r2 pass 1 on 413a-3 (75dfab647c), 2026-12-11: FIX (queued; a fresh opus agent in `...-rre-t413a3`)

Sound: row selection, `IsMovable`, the K3 refactor, secure checks at compute, claim-only rows, the guard exemption, undo D9, exact expected values with row-version writes. But apply and rollback trust what compute saw.

- **F1-1: apply and rollback never re-check movability** (`RecalculationService.cs:225`, `RollbackService.cs:63`, writer `EngineEventWriter.cs:483-497`).
  - Fix: add `EngineEventUpdate.RequireOpenWork`. The writer reads statecode, statuscode and `sprk_confirmationstate` in the same row-versioned read, and a Task that isn't open work comes back Held or Refused with a code.
  - Must-fire tests for apply and for rollback.
- **F1-2: a Task that became secure or Restricted after compute gets written.**
  - Fix: before a Task's first write in apply and rollback, call `HeldSecureAsync(taskId)`. A reason marks all of that Task's items `HeldSecureWaiting` and nothing is written.
  - In the same re-read, check that `sprk_sourceaction` and `sprk_memberkey` still match the item's key.
- **F1-3: rollback restamps rows that are no longer this run's.**
  - Fix: rollback expects `sprk_runid == changeSet.RunId` (a writer-side expected run id); otherwise it refuses with `rules.recalc.rollback_superseded`.
- **F1-4: rollback leaves apply's held changes open.**
  - Fix: rollback declines or cancels the open held changes from `changeSet.RunId` and counts them.
- **F4-1: secure Tasks can leak into the stored ErrorCount** (`RecalculationService.cs:350-356`, `:369-372`).
  - Fix: carry the erroring Task ids, K3-check them, and count secure ones only in `SecureWaiting`.
- **F3-1: the test world ignores `query.ColumnSet`** (`RecalculationTestWorld.cs:270`).
  - Fix: make `Copy` honour the column set, and add a seeding run that removes `statuscode`.
- **Known limits for 413a-4 and 413b:**
  - **K1:** apply and rollback take only `ChangeSetStore.LoadAsync` output, never a request body.
  - **K2:** a run state machine (computed → applied → rolled back): a re-apply after rollback, or a rollback of a set that was never applied, is refused.
  - **K3:** a Restricted Task under a secure root is counted under its Action.
  - **K4:** only the job calls Apply and Rollback (ArchTest). Callers need SystemAdmin plus the marker, plus 413b approval and four-eyes review. The server generates the rollback run id. Item outcome lists are never shown. The report read route trims per D6 condition 4.