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
