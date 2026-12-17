# Task 063: engine-output renewal write (W3): notes

## Shape (proposed 2026-12-17, before code)

The POML predates OQ-2. Owner, 2026-12-08: an in-process seam with **no public endpoint for engine writes**. So 063 does not add `POST /api/ip/engine/renewals`. Its acceptance criteria for 401/403 on a route are replaced by an in-process seam with one pinned caller. This is the same pattern as 062's `IpActionEntry` (rules) and `RulesEngineIpGateway` (IP).

### What 063 builds

1. **`IpRenewalPeriodWriter.WriteAsync(IpRenewalPeriod period, CancellationToken)`** is W3 `WriteIpRenewalPeriod` (contract §3.3). It is concrete and scoped, implements no interface, and nothing derives from it.
   - **Caller.** The engine's task 405 executor for `RaiseRenewalIntent` calls it. The ArchTests caller pin (`IpRenewalPeriodWriterCallerGuardTests.AllowedCallers`) lands empty, and rules task 405 adds its executor under uac-r2 review, mirroring `IpActionEntryCallerGuardTests`.
   - **Payload** (contract §3.3, from `RaiseRenewalIntent`):
     - `rightId`; `designItemId?`; `classIds`;
     - `periodNumber`; `throughPeriodNumber?` (Q-109-4; the engine has it); `periodKind`;
     - `basisDate` + `basisDateKind`; `dueDate`; `graceEndDate?`; `instructionDeadline?`; `rightNextRenewalDate?`;
     - the two task payloads (instruction deadline, due date) as W1 shapes;
     - engine stamps (rule key, release, run id); `idempotencyKey`.
   - **Identity** (uac-r2 OQ-2 conditions §2): background only.
     - It writes app-only as the BFF managed identity.
     - Census: a `PersonLessWriters` entry ("scheduled renewal periods: nobody asked"). RequestedBy and `sprk_createdbyperson` stay null.
     - Owners come from `RecordOwnershipResolver` (Routed): the right's team, or the Secure team when the family is walled. They are resolved at write time and never carried.
     - No new privilege.
   - **No confused deputy.** The writer reloads the right (and the design item) by id. It refuses:
     - a right that does not exist or is not active;
     - a design item not of the same right (`ip.renewal.designItemMismatch`, generic);
     - a payload that names any engine-never field (contract §3.5).
   - **One operation** (ADR-002, contract WP-4). One Dataverse change set writes the `sprk_iprenewal` row, its two `sprk_event` tasks regarding the right (family stamp as in W1) and `sprk_ipright.sprk_nextrenewaldate`. It all commits or none of it does.
   - **Idempotency and the one-open-period invariant** (key: right + design item + period, task 060):
     - The same period with the same key is a no-op, and the result says AlreadyWritten.
     - The same period with changed engine dates updates that open row's engine-only fields and its two tasks (OQ-8: update, not supersede). This is within the same change set.
     - A different period while another is open is refused with `ip_renewal_period_not_open`.
     - A period at or below `lastRecordedPeriod` is refused (no rewriting history).
   - **Results:** Written / Updated / AlreadyWritten / Refused(code). Codes are logged with ids only.
2. **The user update rule for `sprk_iprenewal`** (the RecordTableRules entry plus `IpRenewalRules`). Engine-only columns (What, When, Engine bookkeeping: period, basis date and kind, due date, grace end, instruction deadline, periods covered, original due date, design item, right) are refused with `ip_renewal_column_not_user_editable`. The right is fixed after create. Generic user CREATE of a renewal is refused: rows come only from W3 (and from onboarding's import path, task 070, which has its own writer).
   - The uac-r2 invoice-lookup conditions apply to the update path: Read and AppendTo on the invoice as the caller; secure, Restricted or walled invoices are refused generically; clearing needs only Write.
   - The uac-r2 060 conditions apply: the design item cited must be of the same right; `sprk_decidedbyid` is writer-only; the family stamp and landing columns are server-owned.
3. **What moves to 064** (ownership split 2026-12-08, contract 1.3.0):
   - The completion raise `IpRenewalCompletion` (§2.4). The split assigns it to IP task 064, with W5 `RecordIpRenewalDecision`.
   - The POML's step 4 ("raise the completion Action when recorded") therefore lands in 064, where the terminal outcome is set.

### Questions before code

- **Owner, A: which renewal columns may a user edit directly?** FR-21 says decision, payer, money and pipeline. Contract 1.3.0 §3.5/§3.6 says decision, outcome and pipeline go only through W5, the decision closure on the instruction task (task 064). Proposal: users edit payer, money, agent confirmation and basis facts directly; decision, outcome and pipeline go only through W5. Alternative: users also edit the pipeline steps after a decision (paid → awaiting receipt → receipt received → closed) directly, with decision and outcome through W5.
- **Rules engine:** does 405 call a concrete `IpRenewalPeriodWriter` (pin-listed, like 062)? Does the payload above match `RaiseRenewalIntent`, including `throughPeriodNumber`?
- **uac-r2:** agree the background identity, census and resolver wiring above before code (OQ-2: "the wiring is agreed with unified-access-control-r2 before task 063").

## Rules engine answer (2026-12-17)

- **Seam agreed:** a concrete, scoped writer with no interface, and an empty caller pin; 405's RaiseRenewalHandler adds itself under uac-r2 review.
- **Correction on identity.** The writer is not "background only". The handler runs inside IPlanExecutor, which has two callers: EvaluateActionJobHandler (queue) and InteractiveRulesService.CommitAsync (inside a user request). The second is unreachable today (RightSource unset, 503, pinned by RightSourceWiringGuardTests). The writer therefore takes NO principal and is described as "app-only, no user identity", never "never in a request".
- **Payload changes:**
  - Add `paidOtherChannel` (bool?; contract 1.2.0). When it is set, the engine raises no Tasks.
  - Add `throughPeriodNumber`. The lastRecordedPeriod check then counts through it.
  - `designItemId` is Guid?. Nothing sets it today; the open-period rule is per (right, design item).
  - `classIds` is dropped: IP reads the classes from the right.
  - `rightNextRenewalDate` = DueDate.
  - The idempotency key is the engine IntentId. It is the same for a re-evaluation of the same Action and differs when another Action raises the same period; that second case is the "same open period, new dates → update" path.
- **Tasks: a design conflict.** The engine already writes the renewal's Tasks as its own CreateTask intents (period:N/instruction, period:N/due, and sometimes period:N/grace). Those carry the claim key, the K3 engine-right stamp and the miss sweep. If W3 also wrote them, every period would get duplicate, unstamped Tasks. The rules engine recommends that W3 write the period row and the right's next renewal date only, and optionally take the Task intent ids to link them. That changes design §9.3 ("tasks written by the same BFF operation"), contract §3.3 and the 063 acceptance criterion 1. **Owner decision needed; uac-r2 to agree.**

## uac-r2 agreement with conditions (2026-12-17, on 12bab5e3b5)

Agreed, subject to these conditions, which uac-r2 checks in the PR (two passes):
1. **Caller pin.** It stays empty until rules 405 adds itself, with must-fire and must-not-fire controls. Pin WHO calls the method (the 062 finding 3 shape). The payload type can only be built inside the engine assembly (internal constructor or equivalent). Every payload value comes from the engine run's app-only facts (ruling 2b, checked in 405).
2. **Race.** "At most one open period" holds under concurrent 405 runs. Use either a per-right lease (IScheduledJobLease) or a deterministic row id written with Create (never upsert); on a collision, re-read and judge the row. A row at the id that the writer did not create is never adopted: it is refused with a counted, coded Warning. Confirm that no person role holds native Create on sprk_iprenewal, and report the sprk_event roles.
3. **Updating an open period** changes engine-only fields only. It never touches owner, assignee, status or completion, and never reopens or moves a completed or cancelled task; it refuses with a code or skips with a Warning. Tests cover a reassigned task and a completed task.
4. **Writer-only columns.** sprk_ipright.sprk_nextrenewaldate is refused on the user update. W3 columns go in the #4380 declaration snapshot if they fall under it. "Basis facts" must sit on one side only, settled by owner question A. User-editable columns are inputs to the next engine run, never written back by W3.
5. **Secure over time.** sprk_iprenewal is registered under the right in RecordFamilyEdges as secure-if-any, with the ancestor stamp and sprk_accesspermission. A family walled after the write re-owns the renewal row and its tasks through the reconcile (a must-fire test).
6. **User paths.** Update is check-as-user, write-as-app (G5 Write on the renewal), with the invoice and 060 conditions. A user delete of an engine-written renewal is refused (proposed). Unknown and denied give the same answer.
7. **Results.** Logged with ids only; Refused logs a Warning.

## uac-r2 on the task split (2026-12-17)

uac-r2 agrees: W3 writes only the sprk_iprenewal row and sprk_ipright.sprk_nextrenewaldate, and the renewal Tasks stay the engine's own CreateTask intents (one writer per invariant). Changing design §9.3 is the owner's call. Under the split, these conditions replace conditions 1, 3 and 5 where they concerned Tasks:
- **a.** Kept from condition 1: the empty pin with must-fire and must-not-fire controls, an engine-only payload, and ruling 2b. Conditions 2, 4, 6 and 7 stand. Condition 5 applies to the renewal row (secure-if-any edge, ancestor stamp, accesspermission, a test for walling after the write).
- **b.** Partial states. State the order of the row and Tasks writes. A row with no Tasks is repaired by the engine's miss sweep (re-raise), never left silent. A Task whose row failed is either written idempotently by the next run, or is a counted Warning. Test one of each.
- **c.** If W3 stores Task intent ids on the row, those columns are writer-only: refused on user update, never an access source, and never re-pointable at another right's Tasks.
- **d.** Task updates and ownership are the engine's (checked in rules 405's review, not here).
- **e.** The in-request path (InteractiveRulesService.CommitAsync → IPlanExecutor) is acceptable only while RightSource is unset (RightSourceWiringGuardTests). **If RightSource is ever wired, W3 and 405 go back to uac-r2 first.** An in-request commit must run on the engine's app-only facts (2b), and the user's own check must be added. The W3 caller pin names the 405 executor method only, never CommitAsync.
- **f.** WriteAsync takes no principal. RequestedBy and sprk_createdbyperson stay null (the PersonLessWriters entry).

## Owner decision 2026-12-17: the renewal Tasks are the engine's

Owner: "yes renewals rules should be in the rules engine". The rules engine computes the schedule and writes the renewal's deadline Tasks (its own CreateTask intents). W3 writes only the sprk_iprenewal period row and sprk_ipright.sprk_nextrenewaldate. This replaces design §9.3's "tasks written by the same BFF operation" and contract §3.3's tasks payload. uac-r2 conditions a-f apply. Design and contract text to be updated in this task.

## Owner decision 2026-12-17: user-editable renewal columns (question A)

Owner: "yes payer and money". Users edit the payer, money, agent confirmation and basis-fact groups directly (generic update, check as user, write as app). Decision, outcome and pipeline move only through the renewal's tasks and W5 (task 064); they are refused on the generic update with ip_renewal_column_not_user_editable, as are the engine-only groups. This settles uac-r2 condition 4's "basis facts" inconsistency: basis facts are user-editable, and are inputs to the next engine run that W3 never writes back.

## 063a: the writer (2026-12-17, branch ip-r1/task-063)

Slice 063a builds W3's writer only. Later slices: the user paths (RecordTableRules entry, `IpRenewalRules`, invoice lookup, delete refusal) and the design/contract/data-model docs.

### Design

- **Payload.** `Services/Ip/Renewals/IpRenewalPeriod.cs` is a sealed class (no record copy constructor) with one private constructor and ONE factory, `FromIntent(RaiseRenewalIntent intent, Guid rightId, string releaseId, Guid runId)`. Every value comes from the engine's intent and run (uac-r2 ruling 2b). `PeriodsCovered` = through − period + 1, or 1. `DesignItemId` (Guid?) is kept for later and is always null. The intent's `DesignItem` (string?) is carried as `DesignItemKey`; a non-null key is Refused `ip_renewal.design_item_unsupported` until rules task 405 resolves it to a Guid.
- **Writer.** `IpRenewalPeriodWriter.WriteAsync(IpRenewalPeriod, CancellationToken)`: concrete, scoped (IpModule), sealed, no interface, no principal. App-only: `createdonbehalfby` null, no requester, `sprk_createdbyperson` null.
- **Results.** Written, Updated, AlreadyWritten, Refused(code) (final; Warning) and Unavailable(code) (retryable; Warning: `ip_renewal.busy` for a held lease, `ip_renewal.unavailable` for a lease-store, read or write fault). Logs carry ids and codes only (exception type name, never its message).
- **One transaction.** `IGenericEntityService.ExecuteTransactionAsync` with the row's Create or Update and the `UpdateRequest` of `sprk_ipright.sprk_nextrenewaldate` (skipped when the intent gives no next renewal date). The writer writes no `sprk_event` Tasks: they are the engine's CreateTask intents.
- **Pure rules.** `IpRenewalPeriodRules.Decide` (no I/O) holds the invariant. The writer reloads the right, reads the row at the period's id and the right's rows, and applies the decision.
- **Reload.** The right is reloaded app-only by id (`statecode`, `sprk_familyid`). An unknown, inactive or non-IP right is Refused `ip_renewal.right_unavailable`, one generic code.
- **Owner.** `IRecordOwnershipResolver` over `RecordOwnershipContext.ForChild(row)` (the right and the family stamp, secure-if-any), resolved at write time. Not Owned: Refused `ip_renewal.owner_unresolved`, nothing written. An update never asks for, or writes, an owner.
- **Race.** A per-right lease `ip-renewal-write:{right}` (2 minutes) through `IScheduledJobLease`, the task 143 / `AssignedAccessCreateGrantJobHandler` pattern, without its wait loop: a held lease is Unavailable `ip_renewal.busy` at once and the engine retries. The row id is deterministic (`RowIdOf`: SHA-256 v8 of right, design item, period; the creating-Action writer's derivation) and created with Create, never upserted. A collision fails the whole transaction (the right is untouched); the row at the id is re-read and judged once more. With no row at the id, the fault is Unavailable.

### The invariant (uac-r2 binding additions (a) and (b))

The checks key only on what W3 can verify: the row id and `createdby` = the BFF identity with `createdonbehalfby` empty. They never rely on a stored period number, due date or other engine-only value matching.

- **Row at the period's id, not written by the app** (a person created it, or on someone's behalf): Refused `ip_renewal.id_foreign`, Warning, never adopted or touched.
- **Row at the id, the app's, open** (`IpFactCodes.IsOpenOutcome`): AlreadyWritten when the stored engine values equal the payload; otherwise Updated. The update overwrites `EngineColumns` only, and the right's next renewal date. When someone other than the app modified the row last (`modifiedby` not the app, or `modifiedonbehalfby` set), the update logs Warning `ip_renewal.engine_value_restored` (ids and code). A user-edited engine value is restored; it never refuses the engine's period. A plain engine recalculation (row last modified by the app) logs Information only.
- **Row at the id, the app's, not open** (recorded, not payable, cancelled): AlreadyWritten with the same values (a re-send), otherwise Refused `ip_renewal.period_recorded` (recorded) or `ip_renewal_period_not_open` (not payable, cancelled). History is not rewritten. Here the stored values only choose between two no-write answers.
- **No row at the id.** The right's other rows are scanned. Only rows the app wrote count; rows a person created natively are ignored by the invariant. A W3 row's period is the one its id encodes (the ids of periods 1 to 200 are recomputed), never its stored number. An app row at no W3 id (onboarding's import writer, task 070) counts at its stored period, the only evidence.
  - A period ≤ lastRecordedPeriod is Refused `ip_renewal.period_recorded`. lastRecordedPeriod is the max over recorded rows of period + covered − 1 (`IpFactCodes.LastPeriodCovered`).
  - Any other open period is Refused `ip_renewal_period_not_open` (the existing `IpRefusalCodes.RenewalPeriodNotOpen`).
  - Otherwise the period is Written.
- **Shape.** A period outside 1 to 200, a through period below the period or above 200, or an unknown `basisDateKind` is Refused `ip_renewal.payload_invalid`.

### Columns

- **Engine-only** (`IpRenewalPeriodWriter.EngineColumns`; written on create, overwritten on update): `sprk_rightid`, `sprk_designitemid` (null), `sprk_periodnumber`, `sprk_periodscovered`, `sprk_basisdate`, `sprk_basiskind` (FILING 100000000, GRANT …01, REGISTRATION …02, IR_DATE …03, EXPIRY …04), `sprk_duedate`, `sprk_graceperiodend`, `sprk_instructiondeadline`, `sprk_engineruleref` (rule key), `sprk_engineruleversion` (rule version, invariant text).
- **Create only:** `sprk_name` ("Year 4", "Term 2", "Year 4-6" for a block), `sprk_regardingipfamily` (the right's family), `sprk_originalduedate` (= due date) and the resolver's owner. `sprk_outcome` = Paid by another channel when `paidOtherChannel` is set (contract 1.2.0), so the row is recorded at once.
- **No column, so not stored:** the period kind (used in the name only), the release and the run id (logged), the intent id (the row id is the idempotency key), and the Task intent ids.
- **Never written by W3:** the basis facts (`sprk_entitysizeapplied`, `sprk_claimscount`, `sprk_classordesigncount`), decision, decision actor, decided by and on, reason, payer, paid on, money, amount basis, quote and order links, invoice, pipeline, agent confirmation, classes renewed, manually pinned, due with grant fee, the landing columns and `sprk_createdbyperson`.

### Census, creator column and guards

- The task 038 IP create census (`IpOwnerRuleCensusTests.Census`) lists `IpRenewalPeriodWriter.CreateAsync` (`ForChild(row)`, `if (!owner.IsOwned)`).
- `RecordOwnerAssignmentCensusTests`: a Routed entry (`IpRenewalPeriodWriter.cs`, `sprk_iprenewal`, 1) and a PersonLessWriters entry ("scheduled renewal periods: nobody asked"). The row is built and handed to its `CreateRequest` in one member (`CreateAsync`), because the census does not see a create handed over in another member.
- **Creator column (scope addition, forced by an existing guard).** A Routed child table must carry `sprk_createdbyperson` (`EveryChildTableTheServerCreatesCarriesTheCreatorPersonColumn`, no exemptions). `sprk_iprenewal` had no such column. Following `sprk_ipwizardrun`:
  - `Set-IpRenewalSchema.ps1` creates the column;
  - `Set-ChildRecordCreatorPersonSchema.ps1` lists the table (`$Tables`, `$SolutionHomes` SpaarkeMaster) and secures it;
  - `RecordCreatorPerson.StampedChildTables` lists it;
  - `CreatorPersonColumnSecuredGuardTests.SecuredOnlyByDeployScript` carries it until the task 067 Entity.xml sync;
  - the `ExternalDocumentNarrowingGuardTests` snapshot includes it.

  W3 leaves the column empty. The column is not in `ProvenanceOnlyTables`, the default for children: **uac-r2 to confirm.**
- `IpRenewalPeriodWriterCallerGuardTests` (IL scan, the 062 shape):
  - `WriteAsync` and `FromIntent` each have an EMPTY allow-list;
  - the payload has one private, parameterless constructor and no `<Clone>$`, and `FromIntent` is its only static method returning it;
  - the writer is sealed, has no interfaces and no subclass;
  - must-fire controls: a call, an await, a method group, a lambda, and a factory call plus a factory lambda;
  - must-not-fire controls: an allowed caller, a name only;
  - documented: rules task 405's executor adds itself under uac-r2 review; `InteractiveRulesService.CommitAsync` is never listed.
- `DerivationServerOwnedColumnsSnapshotTests` does not apply: it pins `IRowDerivation` declarations (the bulk path), and W3 is not a derivation.
- **W5-only column guard (uac-r2 addition (d)):** none exists today (grep of tests/Spaarke.ArchTests for `sprk_outcome`, `sprk_decision`, `sprk_pipeline`, W5). **For 064:** the guard 064 adds for who writes the W5-only columns must list `IpRenewalPeriodWriter` (the `sprk_outcome` = Paid by another channel at create) as the only other writer.

### Dependencies and follow-ups

- **064:** the completion raise `IpRenewalCompletion` (§2.4) for a period W3 writes as Paid by another channel (W3 records it; it raises nothing). The W5-only column guard above.
- **405:** resolve the intent's design item key to a `sprk_ipdesignitem` id; add the executor method to both pins under uac-r2 review.
- **Docs slice:** contract §2.4 / 1.3.0 G-2 `lastRecordedPeriod` wording (now counts through periods covered); §3.3 payload (no tasks, `paidOtherChannel`, `throughPeriodNumber`); design §9.3; `docs/data-model/sprk_iprenewal.md` (the creator column; who writes the outcome at create).

### Tests and counts

- New tests: `tests/unit/domain/Ip/IpRenewalPeriodRulesTests.cs` (pure rules) and `tests/integration/data-mutation/Ip/IpRenewalPeriodWriterTests.cs`. The latter is compiled into `tests/unit/Sprk.Bff.Api.Tests` as 062's are, and runs the writer over a scripted application Dataverse whose transaction is all or nothing and refuses a second create of one id. Together they are 37 tests (filter `IpRenewal`), all passing.
  - They cover every invariant branch, the id collision (own row: AlreadyWritten; foreign row: id_foreign), the busy lease (Unavailable `ip_renewal.busy`, nothing read; the writer releases its own lease), basis-fact survival, a user's native edit of the period number and due date (restored, Warning, not refused), paidOtherChannel (recorded, re-send AlreadyWritten, the next period not blocked), and a failed row write (no next-renewal-date change; Unavailable).
- `IpFactReadModelTests.Renewal_LastRecordedPeriod_CountsThroughThePeriodsARecordedBlockCovers`: lastRecordedPeriod counts through the periods covered.
- `tests/Spaarke.ArchTests/IpRenewalPeriodWriterCallerGuardTests.cs`: 10 tests (the pins and their controls).
- **Guards updated:** the census (Routed and PersonLessWriters), the task 038 IP create census (`IpOwnerRuleCensusTests`), `CreatorPersonColumnSecuredGuardTests.SecuredOnlyByDeployScript` and the `ExternalDocumentNarrowingGuardTests` StampedChildTables snapshot.
- **Final counts:**
  - `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
  - `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Ip"`: 10,458 passed, 0 failed, 10 skipped.
  - Full `dotnet test tests/Spaarke.ArchTests`: 3,798 passed, 0 failed (after the task 038 census entry; the run before it had 1 failure, which that entry fixed).

### Mutation evidence

Each mutation was applied alone, the named tests run, and the file restored with git (scratchpad script, not committed). Every mutation fails at least one test:

| # | Mutation | Failing tests |
|---|---|---|
| M1 | The `period <= lastRecorded` refusal removed | Rules `APeriodAtOrBelowTheLastRecorded_IsRefused_CountingThroughThePeriodsCovered`, `AnApplicationRowAtNoW3Id_CountsAtItsStoredPeriod`; writer `APeriodAtOrBelowTheLastRecorded_IsRefused` |
| M2 | The other-open-period refusal disabled | Rules `ADifferentPeriod_WhileOneIsOpen_IsRefused`, `TheOpenPeriodScan_ReadsAW3RowsPeriodFromItsId_NotFromTheStoredNumber`; writer `ADifferentPeriod_WhileOneIsOpen_IsRefused_WithAWarning` |
| M3 | A W3 row's period read from the stored number, not the id | Rules `TheOpenPeriodScan_ReadsAW3RowsPeriodFromItsId_NotFromTheStoredNumber` |
| M4 | Periods covered ignored in W3's lastRecorded | Rules `APeriodAtOrBelowTheLastRecorded_…CountingThroughThePeriodsCovered`; writer `APeriodAtOrBelowTheLastRecorded_IsRefused` |
| M5 | The foreign-id check removed | Rules `ARowAtTheIdTheApplicationDidNotWrite_IsRefusedAsForeign_NeverAdopted`; writer `ARowAtTheIdThatAPersonCreated_IsRefusedAsForeign_AndLeftUntouched`, `ACreateThatMeetsARowAPersonCreated_IsRefusedAsForeign` |
| M6 | The update also clears a basis fact (`sprk_claimscount`) | Writer `AUsersBasisFactAndUserColumns_SurviveARerunWithNewDates_WhileTheEngineColumnsUpdate`, `TheSameOpenPeriod_WithNewDates_UpdatesOnlyTheEngineColumns_AndTheNextRenewalDate` |
| M7 | The restore Warning dropped | Rules `AUserEditedPeriodNumberOrDueDate_IsRestored_AndNeverRefusesTheEnginesPeriod`; writer `AUsersNativeEditOfThePeriodNumberOrDueDate_IsRestored_WithAWarning_AndTheEnginesPeriodIsNotRefused` |
| M8 | A BFF method in the writer calling `FromIntent` and `WriteAsync` | ArchTests "no BFF method calls IpRenewalPeriod.FromIntent outside the (empty) allow-list", "no BFF method calls IpRenewalPeriodWriter.WriteAsync outside the (empty) allow-list" |
| M9 | The read model's lastRecordedPeriod reverted to the period only | `IpFactReadModelTests.Renewal_LastRecordedPeriod_CountsThroughThePeriodsARecordedBlockCovers` |

The first M2 (`if (false)`) did not compile (CS0162 is an error here); it was re-run as `Outcome == -1`.

### Known limits

- **K1. A recorded row's span is its stored `sprk_periodscovered`.** No other evidence of a block payment exists. A native user edit of that column on a recorded row moves lastRecordedPeriod, and can refuse an engine period (`ip_renewal.period_recorded`). The user-path slice refuses the column on the generic update; native Write on the table is uac-r2's exposure.
- **K2. An app row at no W3 id** (an onboarding import) counts at its stored period number.
- **K3. A row whose `sprk_rightid` a person natively re-pointed:**
  - a W3 row moved away from the right drops out of the right's scan, but is still found and restored at its id when its period is re-sent;
  - a W3 row moved in from another right counts at its stored period (it is at no W3 id of this right).
- **K4. The restore Warning keys on `modifiedby`.** A user edit of a user-editable column (a basis fact) followed by an engine recalculation also logs `engine_value_restored`. A false positive in a Warning only; no write differs.
- **K5. The currency is not set.** W3 writes no money column, so it sets no `transactioncurrencyid`; whoever first writes money sets it (the user-path slice).
- **K6. Not read by W3:** `sprk_manuallypinned` and `sprk_duewithgrantfee` (R-07). The engine owns pinning and grant-fee anchoring; W3 overwrites the engine-only dates it is given.
- **K7. A re-send with `paidOtherChannel` for an already open row** updates its engine columns but does not set the outcome (outcome is W5's; W3 sets it at create only).
- **K8. Per-design renewals** are refused until 405 (design item null only). With a non-null design item, the alternate key also applies.
- **K9. BFF hygiene (§10):** the publish-size delta was not measured in this slice. The change is three source files, with no package.

## uac-r2 pass 1 fixes (063a) (2026-12-17)

### Fix-now findings

- **F1. A paid block stopped planning.** `IpFactReadModel.LastPaid` returned a paid block's first term while `lastRecordedPeriod` counted through `sprk_periodscovered`; `CyclePlanner` (`paid < recorded`) read it as an abandon. `LastPaid` (now `IpRenewalHistory.LastPaid`) orders by, and returns, the last period covered, for the right and for `parent.lastPaidPeriod` (parameter 14a). Proven with the real engine (`Evaluator` over the committed release, the read model's own document): after a paid block of fees 1-2, fee 3 is planned, for a utility patent and for a reissue whose parent paid the block.
- **F2. One judgement of renewal history (ruling 2b).** `Services/Ip/Renewals/IpRenewalHistory.cs` is used by W3's `Decide` and by the read model (`renewal.*`, `parent.lastPaidPeriod`):
  - only rows the application created with no on-behalf-of count (`createdby` = the BFF identity, `createdonbehalfby` empty): W3's rows and the import writer's (task 070);
  - a W3 row's period is the one its deterministic id encodes; an application row at no W3 id counts at its stored period and span;
  - a person-created row is ignored entirely; a right whose only rows a person created has `renewal: null`.
  - `IpFactSource` selects `createdby`, `createdonbehalfby` and the row id (`RenewalColumns`) and reads the application identity (`GetCurrentIdentityIdAsync`, the cached WhoAmI W3 uses). An empty identity fails the read rather than trusting nothing silently.
- **F3. The pins cannot be bypassed.** `IpRenewalPeriodWriterCallerGuardTests`:
  - `newobj IpRenewalPeriod::.ctor` only inside `FromIntent` (IL scan);
  - `InternalPath`: only `WriteAsync` reaches `WriteUnderLeaseAsync`; only that reaches `CreateAsync`, `UpdateTarget`; `RightUpdate` from those two; `SetEngineColumns` from `CreateAsync`/`UpdateTarget`; any `IGenericEntityService` write (anything but `RetrieveMultipleAsync`, `GetCurrentIdentityIdAsync`) from `WriteUnderLeaseAsync`/`CreateAsync` only. Targets are pinned by NAME (any overload), callers by full signature, so a new member, private or not, fails.
  - Controls: lookalike types in the test assembly (the real constructor is private): a second construction site and a lambda one (must fire), the factory (must not); a new member, a private member, a lambda and a direct Dataverse write calling the path (must fire, exactly four), the real path's shape (must not); and the real assembly.
- **F3. `sprk_ipright.sprk_nextrenewaldate`** is in the right's `WriterOnlyColumns` and `MappingProtectedColumns` (`RecordTableRules.Ip.cs`; no snapshot lists the right's sets). An AlreadyWritten re-send of the OPEN row re-asserts the right's date when it differs, as one right update (Updated, `engine_value_restored` Warning) (`IpRenewalPeriodRules.RightDateToRestore`). A recorded row's re-send never moves the date back. After an id collision the right is read again with the row it met, so a concurrent W3 delivery's date is not re-asserted.
- **F3 tests U1, U2:** the restore Warning fires when only `modifiedonbehalfby` is set (rules and writer); a `paidOtherChannel` re-send to an open row updates the engine columns only, never the outcome.
- **Ruling 1: `sprk_createdbyperson` on `sprk_iprenewal` is provenance only.** The table is in `RecordCreatorPerson.ProvenanceOnlyTables`, the `ExternalDocumentNarrowingGuardTests` snapshot and `CreatorPersonProvenanceOnlyGuardTests`. `MembershipResolverService` (people-targeting term) and `RecordOwnershipResolver` (F3 secure exit) already ask `IsTrustedForAccess`, so both now refuse it. `RecordOwnershipResolverTests.Reparent_OutOfASecureRoot_OnAnIpRenewal_TheCallerNamedInItsCreatorPerson_IsNotAdmitted`.

### Known limits

- **W5 race (note only).** A W3 update can race W5 (no row version on the update). Task 064 adds `IfRowVersionMatches`, a mismatch answering Unavailable.
- **Lease (note only).** The 2-minute lease is never renewed and is process-local without Redis. The deterministic id still blocks a duplicate of the same period (Create, never upsert).
- **Over-length values (fixed).** `ShapeProblem` refuses (final, `payload_invalid`) a rule key over 100 characters (`sprk_engineruleref`) and a version text over 50 (`sprk_engineruleversion`; an int always fits). **Release: not checked.** The release id has no column on `sprk_iprenewal` (it is logged only), so there is no column maximum to check it against.
- **Not payable or cancelled period at the id (decided: Warning, not recorded).** Contract 1.3.0 §3.4 step 5 defines recorded as a terminal outcome: paid, paid by another channel, abandoned; §2.4 raises nothing for not payable or cancelled; §3.4 step 6 cancels period N+1 on an undo. So such a row is not history, and the helper does not count it. A re-send with the same values is AlreadyWritten with Warning `ip_renewal.closed_period_replanned`, so the engine re-planning a dead period is visible; other values stay Refused `period_not_open`.
- **paidOtherChannel** never writes the right's `sprk_nextrenewaldate` (create, update or re-send): its date is past; 064's completion raise moves the series on.
- **#4395 (accepted K).** A recorded row's span is its stored `sprk_periodscovered`; a user's native edit of it moves `lastRecordedPeriod`/`lastPaidPeriod` (commented at `IpRenewalHistory` and its test).
- **Design items in the read model.** The fact source does not read `sprk_designitemid`; a per-design row (none until 405) is judged at the right's W3 ids, so it counts at its stored period if the application created it.
- **Doc drift (fixed).** `config/secure-record-owner-role.json` (`sprk_iprenewal`): created only by the W3 writer, app-only, never through `RecordCreationService`. `Set-IpRenewalSchema.ps1`: the relationship INFO line names the creator-person lookup.

### Counts

- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors, 0 warnings.
- `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Ip"`: 10,520 passed, 0 failed, 10 skipped (was 10,458).
- Full `dotnet test tests/Spaarke.ArchTests`: 3,804 passed, 0 failed (was 3,798).
- `dotnet format whitespace --folder --include <changed .cs>`: no WHITESPACE findings. ENDOFLINE findings are reported on every file (the working copies are LF, the editorconfig asks CRLF) and were left alone, as in the existing files.

### Mutation evidence (pass 1)

Each mutation applied alone, the named tests run, the file restored (scratchpad script, not committed):

| # | Mutation | Failing tests |
|---|---|---|
| F1 | `IpFactReadModel.LastPaid` back to the block's first term | `Renewal_APaidBlock_IsPaidThroughItsLastPeriod_TheSameCountAsRecorded`, `Planner_AfterAPaidBlock_PlansTheNextPeriod`, `Planner_AfterAPaidBlockAtTheParent_PlansTheNextPeriodOfTheChild` |
| F2a | The helper takes the stored period, not the id's | `History_AUsersNativeEditOfTheOpenW3RowsPeriodNumber_IsNotSeenByTheFacts_AndW3RestoresIt`, `RenewalRows_MapTheirIdCreatorOnBehalfOfAndPeriodsCovered_IntoTheRenewalHistory`, `TheOpenPeriodScan_ReadsAW3RowsPeriodFromItsId_NotFromTheStoredNumber` |
| F2b | The helper ignores the creator | `History_ARowAPersonCreated_IsIgnoredByTheFactsAndByW3`, the mapping test, `RowsAPersonCreated_AreIgnoredByTheInvariant`, `ARowAtTheIdTheApplicationDidNotWrite_IsRefusedAsForeign_NeverAdopted`, writer `ARowAtTheIdThatAPersonCreated_…`, `ACreateThatMeetsARowAPersonCreated_…` |
| F3a | A second construction site (`internal static object Blank() => new IpRenewalPeriod()`) | ArchTests "the payload is constructed only inside FromIntent" |
| F3b | A new writer member calling `WriteUnderLeaseAsync` | ArchTests "only WriteAsync reaches the writer's internal write path" |
| 4a | No re-assert of the right's date (`RightDateToRestore` false) | `TheRightsDate_IsReassertedOnlyForTheOpenRow_…`, writer `AUsersEditOfTheRightsNextRenewalDate_IsRestoredByAReSend_AsOneRightUpdate` |
| 4b | `sprk_nextrenewaldate` out of the right's WriterOnlyColumns | `TheNextRenewalDate_IsTheWritersAlone_RefusedToEveryGenericWrite_AndNeverMapped` |
| 6 | `sprk_iprenewal` out of ProvenanceOnlyTables | `Reparent_OutOfASecureRoot_OnAnIpRenewal_TheCallerNamedInItsCreatorPerson_IsNotAdmitted`; ArchTests "the link's and the renewal's creator person are provenance only", "uac-r2 191b: no type but the lineage registry lists …" (the narrowing snapshot) |
