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
