# Task 064: W5, the completion raise, provider scope and the invoice link

This is the agreed-shape proposal for 064, written before any code, in the same format as 063's notes. It was drafted 2026-12-18 by a read-only Opus pass over the IP module branch at 60211c8e32. Paths are relative to the repo root.

## Shape (proposed 2026-12-18, before code)

The POML was written before task 063 and before the owner decisions of 2026-12-16/17. Five of those decisions change it:
- the renewal Tasks belong to the engine;
- engine writes go through in-process seams with empty caller pins;
- users may edit only the payer, money, agent confirmation and basis-fact columns;
- the creating Action is raised through the gateway in the request (shape B);
- 063 handed several items on to 064.

So 064 does not add a "decision route" in `IpEndpoints`, and does not touch an `IpRenewalWriter.cs`. That file does not exist: the writer is `Services/Ip/Renewals/IpRenewalPeriodWriter.cs`.

**The engine side 064 depends on is not built yet.** Each gap is named in the section where it matters. In short:
- **Nothing calls W5 yet.** `ClosureService` refuses every decision-mode Task ("open it in the decision flow", `Services/Rules/Closures/ClosureService.cs:220-223, 255-259`). That decision flow is rules task 410, which is itself blocked on IP 064.
- **Nothing receives the completion raise.** `Services/Rules/Execution/Outcomes/Ip/` does not exist, so 405's `IpRenewalCompletionIntake` is missing. `CompletionActionEnqueuer.cs:527-529` says outright that the IP raise path is not in it.
- **The engine has no scope handling.** `Spaarke.Rules` and `Services/Rules` contain no renewal-scope or record-scope code, and the fact document does not carry the scope.
- **Nothing tells IP that a standing instruction decided a period.** `RaiseRenewalIntent` has no field for it (`Spaarke.Rules/Plans/PlanIntent.cs:261-302`). The planner works it out but keeps it to itself (`CyclePlanner.cs:307-308, 320`).

As in 063, 064 builds IP's side behind seams with empty caller pins and tests it with the stub engine. The engine-backed pieces land with rules 405/410.

### What 064 builds

1. **W5 `RecordIpRenewalDecision` (contract §3.6).** A new concrete, sealed, scoped writer `Services/Ip/Renewals/IpRenewalDecisionWriter`. It implements no interface and takes no principal.
   - **Three pinned entry points:**
     - **(a) Engine decision closure** (USER). The caller pin is empty until rules 410 adds itself.
     - **(b) Standing instruction** (STANDING_INSTRUCTION). Its only caller is W3, after W3's own commit.
     - **(c) Outcome from the due-date Task** (Paid; contract §2.4 last row). The caller pin is empty until the engine's closure path (409/405) adds itself. This needs a MINOR contract change (OQ-R2).
   - **Name clash.** `IpRenewalDecision` is already W3's decide result (`IpRenewalPeriodRules.cs:52`), so the payload is named `IpRenewalDecisionInput`.
2. **The completion raise `IpRenewalCompletion` (§2.4).**
   - A second method on `IIpRulesEngineGateway`: `NoEngineGateway` answers NoEngine, and `RulesEngineIpGateway` calls the engine's intake once 405 provides it.
   - It is raised after W5 commits and after W3 commits a paid-by-another-channel row.
3. **Provider scope.**
   - The fact document exposes the resolved `renewalScope`.
   - W3 refuses a right whose scope is Off.
   - Monitor only stays the engine's to apply, because the Tasks are the engine's.
4. **The invoice link (063 deferral).** One typed, caller-checked user route.
5. **The fixes and guards 063 deferred:**
   - W3's update becomes `IfRowVersionMatches`;
   - a guard on the W5-only columns;
   - the census reason text.
6. **Docs:** contract §2.4, §3.3 and §3.6 (MINOR 1.5.0), design §9.3/§9.4, `docs/data-model/sprk_iprenewal.md`, and the POML acceptance criteria rewritten (item 8).

## 1. Who calls W5, and who writes the Decision Record entry

| Path | Caller | Decision Record entry written by | Actor | Person recorded |
|---|---|---|---|---|
| A user's pay, abandon or hold on the instruction Task | Engine decision closure, rules 410 (in-process, in the user's request) | **Engine**: Decide lane, `DecisionCommitService` → `DecisionRecordWriter.WriteAsync` | USER | The deciding user. W5 reads it from the record's `sprk_confirmedby` (OQ-U2), never from a payload `actorId` |
| Pay automatically / Do not renew (no instruction Task) | **IP**: W3, after its commit, for the period it just wrote | **IP**: new `DecisionRecordWriter.BuildIpRenewalDecisionAsync` / `CommitIpRenewalDecisionAsync`, in one transaction with the row update (modelled on `BuildIpCloseDecisionAsync` / `CommitIpCloseAsync`, `DecisionRecordWriter.cs:2492-2529, 2541-2612`) | STANDING_INSTRUCTION | Nobody |
| Due-date Task completed with outcome Completed | Engine closure path (409/405) | None (a routine close; rules FR-23: a quick close writes no entry) | USER | The closer, from the engine's close |
| Paid by another channel before the service start date | Nobody: W3 writes the outcome at create (`IpRenewalPeriodWriter.cs:261-263`) | None (a rule, not a decision) | STANDING_INSTRUCTION in the raise | Nobody |

**Why the standing-instruction path is IP's, and is called from W3:**
- The ownership split gives standing-instruction resolution to IP (`notes/ownership-split-rules-engine-2026-12.md` §2).
- The decision must come from the data (uac-r2 §2(d)). IP already resolves the instruction: right, then procedural parent, then family, then Ask (`IpFactReadModel.cs:371-387`, codes `:720-725`).
- The standing path takes only a renewal id. It reloads the right, re-resolves the instruction, applies `fromPeriod` (period ≥ fromPeriod), and refuses when the data does not decide the period.
- A crash between W3's commit and the standing write leaves an open, undecided row with no instruction Task. The next W3 re-send (AlreadyWritten or Updated) runs the standing check again, and the record's derived id makes the second attempt harmless.

**No IP user route for decisions (recommended, OQ-O3).** The split gives the decision closure to the engine. An IP route would be a second decision path, producing Decision Records in a different shape.

**DecisionCommitService ordering (OQ-R1).** `DecisionCommitService` runs its writes first (`:1469`) and writes the record afterwards (`:1541`), with a random id for review entries. Only keyed entries derive their id (`DecisionRecordWriter.cs:865-870`). If 410 calls W5 as one of those writes, the record id does not exist yet. Contract §3.6 says the engine calls W5 "after it has written the Decision Record entry".

## 2. The W5 payload, results, key, row version and columns

**Payload `IpRenewalDecisionInput`.** It has a private constructor and one factory per entry point. The ArchTest pins the factories' callers, as `IpRenewalPeriodWriterCallerGuardTests` does.

| Field | Engine closure | Standing instruction | Due-date outcome |
|---|---|---|---|
| `renewalId` | ✓ | ✓ | ✓ |
| `decision` | PAY · ABANDON · HOLD | derived by IP | — |
| `decisionRecordId` | ✓ (verified, see below) | — (IP derives it) | — |
| `reason` | required for ABANDON | — | — |
| `occurredAt` | ✓ | IP clock | ✓ |
| `outcome` / `completionDate` | — | — | PAID + date |

**What W5 checks, in order (pure rules in a new `IpRenewalDecisionRules`, I/O in the writer):**
1. **Lease.** W5 takes the same per-right lease as W3 (`IpRenewalPeriodWriter.LeaseIdOf`, `:127`). A held lease is Unavailable `ip_renewal.busy`.
2. **Trusted row.** It reloads the row app-only. The row must have been written by the application at a W3 id: `IpRenewalHistory.CreatedByApplication` (`:50`) and the id among `IpRenewalPeriodRules.PeriodsById` (`:174`). The right must be active. Otherwise it answers Refused `ip_renewal.not_found` (one generic code), so a person-created row can never raise a completion.
3. **Decision Record (closure only).** It reads the record app-only and checks:
   - it exists and was created by the application;
   - its regarding right is the renewal's right;
   - its action code is one of the engine's renewal decision codes.

   Otherwise Refused `ip_renewal.decision_record_invalid` (new).
4. **Reason.** ABANDON without a reason is Refused `ip_renewal.reason_required`.
5. **AlreadyWritten** when the stored decision, actor, decided-by and decided-on equal the input (or, for the outcome path, outcome and paid-on). The key `{renewalId}:{decision}:{decisionRecordId}` is honoured this way; the row has no record-id column (OQ-O7).
6. **Closed row.** A row whose outcome is not open (`IpFactCodes.IsOpenOutcome`, `IpFactReadModel.cs:742`) is Refused `ip_renewal.decision_closed`. That covers a terminal outcome, Not payable and Cancelled.
7. **Write.** One `ExecuteTransaction`:
   - the row update with `ConcurrencyBehavior = IfRowVersionMatches`, using the version read in step 2;
   - for the standing path, the IP Decision Record create.

   A version mismatch is Unavailable `ip_renewal.changed` (new; retryable). A taken record id is AlreadyWritten.

**Results** follow W3's set: Written, AlreadyWritten, Refused(code) (final; logged at Warning), Unavailable(code) (retryable; logged at Warning). Logs carry ids and codes only.

**Codes.** They follow the repo's `ip_renewal.*` convention (`IpRenewalPeriodRules.cs:79-118`), not the contract's proposed `ip.renewal.*`:

| Contract name | Proposed code |
|---|---|
| `ip.renewal.notFound` | `ip_renewal.not_found` |
| `ip.renewal.reasonRequired` | `ip_renewal.reason_required` |
| `ip.renewal.decisionClosed` | `ip_renewal.decision_closed` |
| (new) | `ip_renewal.decision_record_invalid`, `ip_renewal.changed` |
| (reused) | `ip_renewal.busy`, `ip_renewal.unavailable` |

This is a PATCH-level rename under contract §3.5. They are in-process codes, so they stay in the rules class, and `IpErrorCodes.cs` is not touched.

**Columns written** (option values by label order in `scripts/Set-IpRenewalSchema.ps1:128-133`):

| Kind | decision | actor | decidedbyid | decidedon | reason | outcome | pipeline | paidon |
|---|---|---|---|---|---|---|---|---|
| PAY (user) | Pay | User | from the Decision Record | occurredAt | optional | On hold → cleared, else untouched | Instructed to pay | — |
| ABANDON (user) | Abandon | User | from the Decision Record | ✓ | required | Abandoned | Abandoned | — |
| HOLD (user) | Hold | User | from the Decision Record | ✓ | optional | On hold | — | — |
| PAY_AUTO | Pay | Standing instruction | null | now | — | per OQ-O1 | Instructed to pay | — |
| DO_NOT_RENEW | Abandon | Standing instruction | null | now | — | Abandoned | Abandoned | — |
| Due-date outcome | — | — | — | — | — | Paid | Paid, awaiting receipt | completion date |

W5 never writes engine dates, money, payer, basis facts or the invoice.

**W3 change (063 deferral).**
- `RowColumns` / `RowAtAsync` also select `versionnumber` (`IpRenewalPeriodWriter.cs:105-110, 330-336`).
- `UpdateTarget` carries the row version, and the Update case (`:214-216`) is sent with `IfRowVersionMatches`.
- A mismatch is Unavailable `ip_renewal.changed`. The retry re-reads and judges again, so a row W5 has just recorded becomes AlreadyWritten or `period_recorded`, never a rewrite of history.
- The ConcurrencyVersionMismatch detection exists only as a private helper (`DecisionRecordWriter.cs:2657-2670`). Move it to a shared internal helper rather than copy it.

## 3. The completion raise

**Seam.** `IIpRulesEngineGateway.RaiseRenewalCompletionAsync(IpRenewalCompletion, ct)` returns Enqueued, AlreadyRecorded, Refused, Unavailable or NoEngine.
- It is called in the request (062 shape B), after the commit. A failure never changes the write's result; it is logged with ids and a code.
- The gateway's caller pin names the IP raiser only (the 062 pattern).

**Triggers (IP side):**

| Write | outcomeKind | baseDate | actorKind | decisionRecordId |
|---|---|---|---|---|
| W5 makes the outcome Paid (due-date path, or the payment route if OQ-O3(b)) | COMPLETED | paid on | USER | null |
| W5 ABANDON (user) | LAPSE_INSTRUCTED | decided on | USER | the engine's record |
| W5 DO_NOT_RENEW (standing) | LAPSE_INSTRUCTED | decided on | STANDING_INSTRUCTION | IP's record |
| W5 PAY_AUTO (only if OQ-O1(b)) | COMPLETED | due date | STANDING_INSTRUCTION | IP's record |
| W3 Written with paidOtherChannel (063 deferral) | COMPLETED | **the period's due date** (no paid date exists; OQ-R3) | STANDING_INSTRUCTION | null |
| PAY, HOLD; Not payable, Cancelled, On hold | none | | | |

**Once only.**
- IP keeps no "raised" column. Every re-send that meets an already-terminal row raises again: W5 AlreadyWritten, and W3 AlreadyWritten of a recorded paid-by-another-channel row.
- The engine de-duplicates on `{renewalId}:{outcomeKind}` and on the completion claim (right, Action type code, period) (`CompletionActionEnqueuer.cs:57-61, 516-520`). This is the same at-least-once shape as 062's AlreadyRaised.
- A raise lost to a crash after the commit waits for a re-send, or for a re-raise sweep. Widen DEF-37 (#4390) to cover renewal completions.

**Ordering (wave 3b K1).** IP raises only after W5 commits, so on the IP path the renewal state is recorded before the evaluation. On the Task-close path, the engine must call W5's outcome entry **before** `CompletionActionEnqueuer.RecordAsync` (OQ-R2).

**Missing on the engine side.** The intake does not exist. `RecordAsync` needs a completed Task: it files the Action under that Task's source Action and copies its stamps (`CompletionActionEnqueuer.cs:485-486, 579-608`). A paid-by-another-channel period has **no Task** (`CycleScheduleEvaluator.cs:112-115`), and W3 stores no source Action id. So 405 must say where an intake-recorded Action is filed (OQ-R3).

## 4. Abandon, then lapse

**The renewal side** is W5 ABANDON (or DO_NOT_RENEW): outcome Abandoned, pipeline Abandoned, raise LAPSE_INSTRUCTED. The engine then plans no further period (`CyclePlanner.cs:222-227`). The right stays In force or In grace period (contract §3.4 step 7).

**Office confirmation (R1, OQ-O6).** A person moves the right with the existing `PATCH /api/ip/rights/{id}/stage` to a Closed stage with closed reason LAPSED (`Api/Ip/IpEndpoints.cs:84-103`, `IpStageChange.ApplyAsync` `:158`).
- LAPSED is routine (`scripts/seed-data/reference/sprk_ipclosedreason_ref.json`: `sprk_nonroutine` false), so the move writes no second Decision Record; the renewal's abandon entry is the decision of record (FR-14).
- The lifecycle is derived by `IpStatusRules`, never written.
- 064 adds no code for this, only a test: abandon, then the stage move to Closed + LAPSED answers 204 with no Decision Record.
- Closing with reason ABANDONED instead is a non-routine close (`DecisionActionCatalog.cs:796-805`) and writes a second entry.

**The engine's path is W2** (contract §3.2: a confirmed office lapse becomes Closed + LAPSED). **No IP task builds W2's IP side.** Rules 405 plans an `IpStageWriteHandler`; IP would need a W2 seam that is Confirm-gated, version-conditional and runs through `IpStageChange`'s rules (OQ-R9).

**Pipeline "Lapsed"** (`Set-IpRenewalSchema.ps1:133`) is not set by 064 (OQ-O6). Rules 410's POML says abandon "closes the Task and writes the stage", which contradicts FR-22's "once the office confirms" (OQ-R8).

## 5. Provider scope: Off and Monitor only

**The column.** `sprk_renewalscope` is on `sprk_ipright` (`Entity.xml:3268-3298`) and `sprk_ipfamily` (`Entity.xml:1174-1204`). It uses the global option set `sprk_iprenewalscope`: Engine-managed 659490000, Monitor only 659490001, Off 659490002. It is not field-secured and is disabled on the forms. `sprk_annuityproviderid` (`sprk_ipright/Entity.xml:648`) is a separate lookup.

**Not read anywhere today:** `IpFactSource` reads the instruction columns but not the scope (`IpFactSource.cs:75, 351-355`). The engine has no scope handling.

**Where it is enforced (recommended):**
- **Fact document (IP, 064c):** `renewalScope { code: ENGINE_MANAGED | MONITOR_ONLY | OFF, source: RIGHT | FAMILY | DEFAULT }`. The right's value wins, then the family's, then Engine-managed. Contract MINOR.
- **Engine (rules 405/109):**
  - OFF: the planner plans nothing.
  - MONITOR_ONLY: `InstructionTask = false` (`CyclePlanner.cs:320`). The row and the due-date Task are still planned.

  The engine writes the Tasks (owner 2026-12-17), so "monitor only: no instruction-deadline Task" is engine-side.
- **W3 (IP, backstop):** W3 already reloads the right (`IpRenewalPeriodWriter.cs:316-328`); the two scope columns are added to that read.
  - OFF is Refused `ip_renewal.scope_off` (final, Warning, no row).
  - This protects only the row. Engine-side enforcement is the real control, and both must read the same resolved value.
  - MONITOR_ONLY: W3 writes the row normally.
- **W5 under MONITOR_ONLY:** user decisions are not expected (no instruction Task). The standing path does not run, because the provider decides. The due-date outcome path works (OQ-O5).

**Conflict.** Rules 405's POML says both "monitor only writes the renewal row and its due-date Task" (`projects/spaarke-rules-engine-r1/tasks/405-ip-integration-gateway.poml:54`) and "a monitor-only right receives no writes" (`:61`, `:135`). `ip-contract-alignment.md:94` (Q-5) still lists it as open (OQ-R6).

## 6. The invoice link

It does not fit W5: the invoice is a Money-group citation, not a decision. Proposal: a typed user route `PATCH /api/ip/renewals/{id}/invoice` with body `{ "sprk_invoiceid": "<guid>" | null }`, in its own endpoint file.

- **Check as the caller** (`CallerRecordAccessProbe.GetCallerRightsForRecordsOrUnknownAsync`, the pattern `IpStageChange` uses for the non-routine close):
  - **Set:** probe Read, Write and Append on the renewal, and Read and AppendTo on the invoice. This is a superset of the 063 deferral's "Read + AppendTo on both" and of Dataverse's own Append/AppendTo rule (OQ-U4).
  - **Refuse generically** a secure, Restricted or walled invoice. Unknown and denied give the same answer (404).
  - **Clear:** needs only Write on the renewal.
- **Write as the app,** one column only.
- `IpRenewalRules` keeps refusing `sprk_invoiceid` on every generic path (`IpRenewalRules.cs:102`).
- `InvoiceLookupCoverageGuardTests` moves the column from "excluded" to covered by this route, and the route goes into the route-authorization ledger.
- If OQ-O3(b) is chosen, the same file also takes "record payment" (outcome Paid, paid on, the receipt steps), through W5's outcome entry, raising COMPLETED.

## 7. Census, caller pins, the W5-only guard and the Decision Record's subject

**Census.**
- W5 creates no row (it updates the renewal), so it needs no Routed entry and no person-less entry.
- The standing-path Decision Record is created by `DecisionRecordWriter`, already Routed (`RecordOwnerAssignmentCensusTests.cs:399`) and person-bearing through `OwnershipContextOf` (`:4536`). Its reason text gains "none for a standing-instruction renewal decision (IP task 064: nobody asked)".
- On the closure path, the person is recorded by the engine's record and by W5's `sprk_decidedbyid`, which is writer-only and mapping-protected.

**Caller pins** (new `IpRenewalDecisionWriterCallerGuardTests`, IL scan, the 063 F3 shape):

| Entry point | Allowed callers |
|---|---|
| Closure entry and its factory | empty (rules 410 adds itself under uac-r2 review) |
| Standing entry | `IpRenewalPeriodWriter`'s post-commit member only |
| Outcome entry | empty (the engine's closure path adds itself) |

Plus: the internal path is pinned; the payload's constructor is built only inside its factories; must-fire and must-not-fire controls; `InteractiveRulesService.CommitAsync` is never listed.

**W5-only column guard** (063 condition (d)). A source-literal ArchTest over `sprk_decision`, `sprk_decisionactor`, `sprk_decidedbyid`, `sprk_decidedon`, `sprk_decisionreason`, `sprk_outcome`, `sprk_pipeline` and `sprk_paidon`.

| Who may name these columns | How |
|---|---|
| The W5 writer and its rules | write |
| `IpRenewalPeriodWriter` | `sprk_outcome` only, at create |
| `IpRenewalRules` | classification |
| `IpFactSource` / `IpFactReadModel` | reads |
| `RecordTableRules.Ip.cs` | the writer-only and mapping-protected sets |

Must fire: a new file naming one of the columns; W3 naming a second W5 column. Must not fire: the real tree.

**The Decision Record's subject is the right.** It is secure-if-any through `RecordFamilyEdges.cs:410` and owned through `FiledAndOwnedAsync`, as the IP close record is (`DecisionRecordWriter.cs:2501-2514`).
- The renewal id and the period go in the record's content. No schema change; the alternative is a renewal lookup (OQ-U7).
- New key `IpRenewalDecisionKey` = `ip-renewal-dr-sprk_iprenewal-{renewalId}-{decision}`.
- New IP catalog definitions `ip-renewal-pay` and `ip-renewal-abandon` form a closed set kept apart from `All`, like `IpCloseDefinitions` (`DecisionActionCatalog.cs:824, 852`).

## 8. Out-of-date parts of the POML

| POML text | Problem | Rewrite |
|---|---|---|
| Files: `Services/Ip/IpRenewalDecisionService.cs`, `IpRenewalWriter.cs (scope check)`, `IpEndpoints.cs (decision route)`, `IpRenewalEngineEndpointTests.cs` | No endpoint for engine writes; W3 is `Renewals/IpRenewalPeriodWriter.cs`; no decision route | `Services/Ip/Renewals/IpRenewalDecisionWriter.cs` (+ Rules, Input), `IpRenewalPeriodWriter.cs` (row version, scope Off, standing hand-off), the gateway (+ both implementations), an invoice-route file, `DecisionRecordWriter.cs` / `DecisionActionCatalog.cs` (IP entries only), with tests under domain, data-mutation, auth and ArchTests |
| AC1: actor "standing instruction **or user**" on the IP path | No IP user decision path | W5 from the engine closure (stub caller in tests) with PAY: decision Pay, actor User, pipeline Instructed to pay, no Decision Record. A standing PAY_AUTO / DO_NOT_RENEW is decided by IP with its own record (actor Standing instruction, no person), in one transaction |
| AC2: office confirmation moves the right to Closed (lapsed) | 064 does not move the right; W2 is not built | ABANDON sets outcome and pipeline Abandoned and raises LAPSE_INSTRUCTED; the lifecycle is unchanged. A later routine stage move to Closed + LAPSED writes no second record (test) |
| AC3: monitor only without the instruction-deadline task | The Tasks are the engine's | Off: W3 refuses `ip_renewal.scope_off`, no row. Monitor only: W3 writes the row. The fact document carries `renewalScope`; the missing instruction Task is asserted engine-side (405) |
| AC4: a user without family access gets 403 | No IP decision route | A USER decision is refused, with the same answer as an unknown renewal, when the acting user cannot write the renewal (OQ-U2). The invoice route answers 404 for an unreadable renewal or invoice, and refuses a secure, Restricted or walled invoice generically |
| AC6: completing the due-date task sets Paid; auto-paid series reaches period 3 with no user action | The Task close is the engine's; auto-pay timing is undecided | W5's outcome entry sets Paid and paid-on and raises COMPLETED once; a re-send raises again and the engine records nothing new. The period-3 test follows OQ-O1 |
| AC7: a W3 payload carrying them is refused with `ip.renewal.fieldNotEngineWritable` | W3 cannot carry them | The W5-only column guard lists `IpRenewalPeriodWriter` (outcome at create) as the only other writer. W5 on a closed row: `ip_renewal.decision_closed`; a repeat is AlreadyWritten |
| AC8: W5 from a closure is a PersonBearingWriters entry | W5 creates nothing | The census reason text for `DecisionRecordWriter` names the standing case (no person); W5 writes `sprk_decidedbyid` from the record's confirmed-by |
| ADR-002: the record and the renewal change commit together | True only for IP's own record | Atomic for the standing path. On the closure path, the engine's record and W5 are two writes in a stated order (OQ-R1); a failed W5 is retried, and AlreadyWritten makes the retry safe |
| ADR-019: do not edit IpErrorCodes.cs | 062 forwarded route codes through it | In-process codes live in the rules class; a new route code goes into `IpRefusalCodes` and is forwarded by `IpErrorCodes` |
| ADR-008: "the decision route" | No decision route | Applies to the invoice route (and the payment route, if chosen) |
| Metadata: sonnet; 3-4 hours | Security-bearing, three seams | opus / high; sliced (item 10) |

## 9. Open questions

### For the owner
- **OQ-O1. When does "Pay automatically" count as paid?**
  - If the period counts as paid the moment it is written, the engine plans the next period, which is paid at once, and so on: every remaining year would be created in one go.
  - Options:
    - (a) record the pay decision at once, and count the period as paid only when its due-date task is completed or a payment is recorded;
    - (b) a scheduled job marks it paid on the due date, without evidence.
  - **Recommendation: (a).** A docket that says "paid" when nobody has confirmed payment is a real risk.
- **OQ-O2. What does a standing "Paid by another channel" instruction do?** It runs the same chain. **Recommendation:** no decision at write time; the period counts as paid by another channel when its due-date task is completed.
- **OQ-O3. How does a person record a payment (and the receipt steps), and link the invoice?**
  - (a) only by completing the due-date task (needs the engine's close path);
  - (b) a small IP route that records the payment and the invoice through W5's core, checked as the user.

  **Recommendation: (b).** Either way, there is no IP route for pay or abandon decisions.
- **OQ-O4. What sets the renewal scope?**
  - **Recommendation:** the explicit choice decides (right over family, default Engine-managed); the provider lookup only records who pays.
  - Should switching scope to Off need the IP Administrator role? Today any IP user can change it natively (not field-secured). Recommend field security, with uac-r2.
- **OQ-O5. Under "monitor only", should the standing instruction still decide periods?** **Recommendation: no.**
- **OQ-O6. How is the office's lapse confirmation captured in R1?** **Recommendation:** a person closes the right as Lapsed with the existing stage change (no second decision entry); the engine's automatic path (W2) comes later; the renewal's pipeline "Lapsed" is left unset.
- **OQ-O7. Should a renewal point to its Decision Record (a new lookup)?** **Recommendation: no** for R1.
- **OQ-O8. May an open period's Pay decision later become Abandon?** **Recommendation: yes,** as a new decision with its own record; Abandon is final.

### For the rules engine (spaarke-rules-engine-r1)
- **R1. Ordering in 410.**
  - The Decide lane writes its record after its steps, with a random id; W5 verifies the record. Either 410 calls W5 after the record (and retries it), or it derives the record id before the steps.
  - How does a renewal instruction Task reach the Signals-based Decide lane?
- **R2. W5's due-date outcome entry.** The engine's close path calls it **before** `CompletionActionEnqueuer.RecordAsync`. Agree the shape: a MINOR to §3.6 (`kind: OUTCOME`), or a separate W6.
- **R3. The `IpRenewalCompletion` intake (405).**
  - Agree its signature and results.
  - Where is an Action filed when the period has no Task (paid by another channel)?
  - Is baseDate the due date for that period?
  - Alternatively, should 405 record that period's completion itself, so IP does not raise from W3?
- **R4. Open Tasks after an IP terminal outcome.** When IP records a terminal outcome without the due-date Task being closed, does the engine close that period's Tasks? Otherwise the miss sweep moves the right to In grace period.
- **R5. Do not renew.** Does the planner still create the due-date Task?
- **R6. Scope.** The planner reads `renewalScope`. Fix 405's POML (`:61`, `:135` against `:54`). How does FR-26's record scope relate to IP's columns?
- **R7. A standing decision field on `RaiseRenewalIntent`,** for W3's cross-check. Also fix the stale doc comment at `PlanIntent.cs:257`.
- **R8. 410's POML** says abandon "writes the stage", which contradicts FR-22.
- **R9. W2's IP-side seam has no owner.** Is it a new IP task, or part of 065?

### For uac-r2
- **U1.** The three W5 entry points, their caller pins, and how the payload is constructed.
- **U2. USER decisions.**
  - Should W5 check the acting user's Write on the renewal itself (taking the caller's token for the probe)? **Recommendation: yes.**
  - Should the decider be read from the Decision Record rather than the payload? **Recommendation: yes.**
- **U3.** The census text for an IP-written standing-instruction record with no person.
- **U4.** The invoice route's access pairing.
- **U5.** The W5-only column guard's shape.
- **U6.** The lease plus `IfRowVersionMatches` for W3 and W5; a version mismatch is Unavailable.
- **U7.** The right as the Decision Record's subject, with no renewal lookup.
- **U8.** `sprk_renewalscope` is natively writable by IP users (OQ-O4).

## 10. Proposed slices

| Slice | Content | Rough size |
|---|---|---|
| **064a: W5 core** | Payload and factories; `IpRenewalDecisionRules`; `IpRenewalDecisionWriter` (lease, trusted-row check, record verification, version-conditional update); the standing path (`BuildIpRenewalDecisionAsync` / `CommitIpRenewalDecisionAsync`, `IpRenewalDecisionKey`, the IP catalog set); W3's post-commit standing hand-off and its `IfRowVersionMatches` fix; caller pins; the W5-only column guard; the census text; the lapse test | L |
| **064b: completion raise** | Gateway method, `NoEngineGateway`, stub; raiser triggers; the gateway's caller pin. The engine-backed call waits on 405's intake | M |
| **064c: scope** | `renewalScope` in the fact source and read model; W3 refuses Off; W5 under Monitor only; contract 1.5.0 text | S–M |
| **064d: user route(s)** | The invoice route (and the payment route if OQ-O3(b)); caller probes; route ledger; `InvoiceLookupCoverageGuardTests` | M |
| **064e: docs** | Contract §2.4, §3.3, §3.6 (1.5.0); design §9.3/§9.4; data model; POML acceptance criteria rewritten | S |

Answers needed before code:
- OQ-O1 and OQ-O2 before the standing path in 064a;
- OQ-R1 and OQ-R2 before the closure and outcome entries are frozen;
- OQ-O3 before 064d;
- uac-r2 U1–U2 before 064a's PR.

## Conditions to satisfy (proposed, for uac-r2 to confirm)

1. W5 takes no principal and writes app-only. A USER decision is authorized in the request (U2), and the actor is derived from the Decision Record.
2. Only rows the application wrote at a W3 id can be decided or raise a completion.
3. The standing path derives its decision from the right's data only. Its caller names a renewal id and nothing else.
4. Every W5 and W3 update of a renewal is version-conditional under the per-right lease. A mismatch is retryable and never overwrites.
5. The completion raise happens after the commit, at least once, keyed `{renewalId}:{outcomeKind}`. A raise fault never changes the write's result, and its codes stay in server logs.
6. Logs carry ids and codes only. A reason text is stored, never logged.
7. Off is enforced by the engine before planning and backstopped by W3, with both reading one resolved value.

## uac-r2 rulings on the shape (2026-12-19): AGREE

Conditions 1-7 are confirmed, with condition 1 refined by U2.

- **U1:** the three entry points, each with a private payload constructor built only in its factory (IL newobj scan), with pinned callers:
  - closure: empty until 410 joins under uac-r2 review;
  - standing: only IpRenewalPeriodWriter's post-commit member;
  - outcome: empty until the engine's close path joins under uac-r2 review.

  The internal write path is pinned; CommitAsync is never listed; must-fire and must-not-fire controls.
- **U2:** the W5 core takes no principal and writes as the app (G5). The closure entry's FACTORY runs in the user's request and checks the caller's Write on the renewal as the user (CallerRecordAccessProbe, impersonated); unknown and denied get the same answer. The core:
  - takes sprk_decidedbyid from the Decision Record's confirmed-by;
  - refuses ip_renewal.decision_record_invalid when that is not the checked caller's systemuser;
  - also checks the record is app-created, regards the renewal's right, and carries a renewal decision code.
- **U3:** census reason text for the standing case (no person), agreed.
- **U4:** the invoice route:
  - Set: Read, Write and Append on the renewal plus Read and AppendTo on the invoice, as the caller.
  - Secure, Restricted or walled invoices are refused generically; unknown or denied returns 404 on either record; clear needs Write only.
  - It writes as the app, one column. It goes into the authorization ledger, and the coverage guard covers the column.
  - **The invoice must relate to the right:** refuse an invoice whose core record (matter, project or work assignment) is not related to the renewal's right or family, with the same generic answer. If no relation exists in the data model, report it for a ruling; do not allow it silently.
  - A payment route (if OQ-O3(b)) has the same G5 shape: the caller's Write on the renewal, W5's outcome entry with its factory pinned to that route, COMPLETED raised after the commit.
- **U5:** the W5-only column guard as tabled, also covering the lookup forms (`@odata.bind`, `_x_value`). All eight columns stay in WriterOnlyColumns and MappingProtectedColumns for sprk_iprenewal, with a test.
- **U6:** every W3 and W5 update is IfRowVersionMatches under the per-right lease. A mismatch is Unavailable ip_renewal.changed, re-read and judged again. There is one shared detector helper, which DecisionRecordWriter uses too. Tests race W3 and W5 on one row.
- **U7:** the right is the Decision Record's subject (secure-if-any, FiledAndOwnedAsync); the renewal id and period go in the content; the reason is stored, never logged.
- **U8:** field security on sprk_renewalscope is supported; the owner decides on the IP Administrator. Known limit until then: any IP user can natively switch scope to Off. Conditions now:
  - (a) the fact source reads scope app-only;
  - (b) W3's Off refusal and the engine planner read one resolved value from one helper.
- **Conditions 2, 3 and 5:** agreed. The standing path decides only from the right's stored data, read app-only; its caller passes only a renewal id.
- **OQ-O1:** uac-r2 prefers (a), paid only on evidence.
- **Review plan:** 064a gets two Opus passes (decision authority, auth); 064b, c and e one pass each; 064d, the user route, two passes.

## Rules-engine answers R1-R9 (2026-12-19)

Full text with file:line facts: C:\tmp\rules-engine\ip064-answers.md (another session's notes, read against master 1565d30415). Each item is marked SETTLED, OWNER (waits on their owner) or UAC.

How the answers change IP's plan:
- **R1 (OWNER + UAC).** 410 calls W5 only after the Decision Record exists. The record id is keyed: `rules-renewal-dr-sprk_iprenewal-{renewalId}-{decision}`. **W5 binds the record by recomputing that id** from its own renewalId and decision, which also binds the period (a period-3 Pay record cannot pass for period 4).
  - Instruction Tasks do not go through the Signal Decide lane: the engine adds its own keyed decision route, and its owner must agree. The engine route checks the caller's Write on the Task and the renewal.
  - IP must EXPORT the W3 id function of (right, design item, period), so the engine never looks the id up.
  - 410 order: caller checks → app-only Task checks → preflight openPeriodNumber == N → keyed record → W5 closure entry → close the instruction Task → RecordAsync(Period=N).
  - W5 Unavailable → 503 with the record kept; Refused → 409.
- **Completion raise narrowed.** W5's (a) closure and (c) outcome entries do NOT raise IpRenewalCompletion; the engine records the completion from its own close. IP raises only when IP itself made the row terminal: the standing path and the payment route. W3 does NOT raise for paid-by-another-channel; 405 records that itself, with base date = its due date.
- **R2 (UAC).** A §3.6 MINOR: a separate pinned W5 outcome entry. Order: close the Task → W5 outcome → RecordAsync(Period=N). **W5 verifies the closed Task through an engine confirmation seam** (406's IEngineRunConfirmation pattern), never trusting the call.
- **R3.** The intake is IpActionEntry-shaped. It checks the recorded state through IP's trusted facts, and the renewalId against IP's W3 id.
- **R4.** The intake closes period N's open trusted Tasks (cause Action, person-less run kind). The miss sweep never reads IP state.
- **R5 (OWNER confirm).** DO_NOT_RENEW → the W3 row and NO Tasks. PAY_AUTO, ASK and MONITOR_ONLY keep the due Task; completing it is the evidence (OQ-O1(a)).
- **R6 (OWNER + UAC).** The planner reads asset.renewalScope.code:
  - OFF → plans nothing;
  - MONITOR_ONLY → row and due/grace Tasks, no instruction Task, standing decision ignored;
  - a missing fact → plans nothing.

  An explicit RIGHT/FAMILY value beats the engine's settings, and DEFAULT defers to them (FR-26). W3 backstops only the record level. Contract §3.3's scope row should cite FR-26. Known limit: a scope change leaves existing open Tasks until a recalculation.
- **R7 (SETTLED).** StandingDecision is added to RaiseRenewalIntent as a cross-check only. W3 refuses before commit on a mismatch with `ip_renewal.standing_mismatch` (final). **First fix:** CyclePlanner treats periods below fromPeriod as undecided, while contract §1.12 resolves them from the next level up. IP adds `renewalInstruction.belowFromPeriod {code, source}` to the fact document (1.5.0).
- **R8 (OWNER, legal).** Abandon writes no stage. ABANDON = the record + W5 ABANDON + the instruction Task closed Abandoned + a period-keyed LAPSE_INSTRUCTED. Closed + LAPSED follows the office confirmation (W2). A manual Lapsed close through the stage route is fine. The engine needs a "right closed → close its engine Tasks" rule (their owner).
- **R9 (UAC).** A NEW IP task for W2's IP seam: caller-pinned to 405's IpStageWriteHandler, payload built FromIntent, under IpStageChange's rules and the right's lease, Confirm-gated through an engine confirmation seam (never a payload flag); a manual stage newer than the source Action wins. It is a precondition for the miss sweep's grace remedy on IP rights.
- **Engine-side defects they fix:** ClosureService.cs:428 passes no Period (two completion Actions); CompletionActionKey and the RaiseRenewal intent id omit the design item; no released rule declares an instruction Task; US maintenance due Tasks record LAPSE_INSTRUCTED without W5.

**Effect on IP slices:**
- **064a:** W5 record binding by the recomputed id; the exported W3 id function; the closure entry's caller check stays in the factory (uac-r2 U2) and is also made on the engine route.
- **064b:** raises only from the standing path and the payment route.
- **064a/064c:** the outcome entry waits on the engine confirmation seam; until then its pin stays empty, and it is tested with a stub confirmation.
- **064c:** adds belowFromPeriod and the standing cross-check.
- **New IP task (W2 seam):** to add to TASK-INDEX after owner agreement.

## Owner decisions relayed by rules-engine-r1 (2026-12-19)

Source: work/spaarke-rules-engine-r1-ip064 at c5f20d559b, projects/spaarke-rules-engine-r1/notes/ip-064-answers.md, "Owner decisions (2026-12-19)". The owner is the same person for both projects.

- **R1, approved.** Renewal decisions use the engine's keyed decision route → W5, not DecisionCommitService.
- **R5, changed (owner's words):** "Only show the task that the renewal was set to do not pay; future renewals and their tasks are deleted; this gives a record of the do not pay instruction."
  - The engine creates ONE Task for the do-not-pay period, already closed, and plans no later periods.
  - Later engine rows are cancelled, not hard-deleted.
- **R8/R9, changed (owner's words):** "After renewal is set to do not pay and abandon the record status should be set to 'Will Lapse' while it waits for the final lapse date to pass; after the renewal pay date passes including the grace period a decision record should be automatically created so instruction documented; not require wizard."
  - **This SUPERSEDES my OQ-O6 recommendation** (a manual Lapsed close).
- **HOLD, approved:** HOLD records the decision and leaves the instruction Task open with its due date.

### IP-side proposal (sent to rules-engine-r1; uac-r2 reviews the trust parts)

1. **Will Lapse is a STAGE, not a lifecycle.**
   - One seeded stage per IP type: "Will lapse", lifecycle In force (the right is still in force until the grace end), ST.27 state as for In force. Seeded by task 017's mechanism.
   - Active-stage rules are unchanged: it's active, so the base date is still required.
2. **Who writes it: W5,** in the same transaction as ABANDON or DO_NOT_RENEW (user decision, standing instruction or the due-date outcome).
   - It moves the right's stage to Will lapse, as the app, under IpStageChange's rules. It records the stage it left (sprk_iprenewal.sprk_stagebeforelapse, a new column) so a reversal can restore it.
   - **Reversal:** a later PAY decision before the grace end goes through W5 and the engine route, needs a Decision Record, and moves the right back to the recorded stage. After the grace end it's refused.
3. **Later periods.** IP holds only the next period (060: next period only), so normally no later sprk_iprenewal row exists.
   - W3 refuses to create a period after an ABANDON or DO_NOT_RENEW period: ip_renewal.after_abandon, final.
   - Any later row that does exist (a race) gets outcome Cancelled through W5, never deleted (users hold no Delete). This needs a "Cancelled" outcome value if the 6 labels lack one.
4. **Automatic lapse at the grace end: an IP job.** An ADR-036 IScheduledJob, IpWillLapseSweep, daily, app-only, with no principal.
   - **It selects** rights in stage Will lapse whose abandoned period's grace end (W3's stored due date plus the engine's grace end; IP stores the grace end on the row from RaiseRenewalIntent, fact contract MINOR) has passed.
   - **For each:**
     - a keyed Decision Record `ip-lapse-dr-sprk_iprenewal-{renewalId}`: actor system, citing the original instruction's record id, subject the right;
     - the right moves to Closed with closed reason LAPSED, as the app under IpStageChange's rules, conditional on the row version;
     - the renewal's pipeline is set to Lapsed;
     - IpRenewalCompletion is raised with outcome LAPSED.
   - It's idempotent by the keyed id, contained per right (one failure doesn't stop the run), and logs codes only.
   - **Why IP:** IP owns the stage, the Decision Record subject and the row; the engine has no due Task after R5.
5. **Office confirmation when it arrives:** recorded as office status only (sprk_officestatus*); it never moves the stage. If the office says the right is still in force after the automatic lapse, a coded Warning flags it for review (ip_lapse.office_disagrees). R9's W2 seam is no longer needed for the lapse; it stays for other engine stage moves, if any.
6. **Contract:** §3.4 step 7 MINOR (the lapse is driven by the grace end, not an office confirmation). Facts add the grace end and the Will-lapse stage.

**Open:**
- whether the engine supplies the grace end per period, or IP derives it from a rule fact (prefer the engine);
- whether "Will lapse" also applies to MONITOR_ONLY rights (proposed: no; no decision is recorded there).

## rules-engine reply on Will Lapse and base date (2026-12-19)
- (a) RaiseRenewalIntent already carries `GraceEnd` (LocalDate?, null = no grace); no MINOR needed. IP maps it through FromIntent onto the row. Null → lapse date = due date.
- (b) The automatic lapse raises LAPSED (distinct from LAPSE_INSTRUCTED). 405 closes the chain's remaining engine Tasks (K3).
- (c) The engine plans nothing after DO_NOT_RENEW or ABANDON (405 changes the planner). W3 `ip_renewal.after_abandon` is the backstop. A race row is Cancelled through W5.
- (d) IP drafts the contract §3.4 step 7 MINOR; office confirmation becomes office status only.
- MONITOR_ONLY: no Will lapse (agreed).
- **R1 / U2:** the caller check moves to the engine route: Write on the renewal as the caller, the record's confirmed-by equal to the checked caller, the id recomputed, and W5's closure factory pinned to their route only. **064a must state that ONE check exists, not two.**
- **Base date:** a separate gateway signal BaseDateChanged(rightId, actionEventId) (a new engine task, tied to H-3). Meanwhile IP updates the creating Action's sprk_basedate in the same commit and logs `ip_base_date.engine_not_told`. Being built on the dateless branch.
- **uac-r2's early flags on IpWillLapseSweep:** answered in `ip-will-lapse-sweep-design.md` (sent to uac-r2 before build). **W5 requirement:** the instruction record's content carries the period's due date and grace end.

## Owner decisions on OQ-O1–O8 (2026-12-20)
Owner: "Yes follow recommendations".
- **O1 (a):** Pay automatically records the decision at once. The period counts as paid only when its due-date Task is completed or a payment is recorded.
- **O2:** a standing "paid by another channel" makes no decision at write time. The period counts when its due-date Task is completed.
- **O3 (b):** a small IP route records the payment and the invoice through W5's core, checked as the user. There is no IP route for pay or abandon decisions.
- **O4:** the explicit choice decides scope (right over family; default Engine-managed). The provider lookup only records who pays. sprk_renewalscope is field-secured: only IP Administrator changes it, with uac-r2 (U8).
- **O5:** under Monitor only, the standing instruction does not decide periods.
- **O6:** superseded by the owner decision of 2026-12-19 (Will lapse, then the automatic lapse at the grace end; 064f).
- **O7:** no renewal → Decision Record lookup in R1.
- **O8:** a Pay decision on an open period may later become Abandon, as a new decision with its own record. Abandon is final, except the reinstatement path in 064f §7.

Slices now:
- **064a:** W5 core, two Opus passes.
- **064b, 064c, 064e:** one pass each.
- **064d:** the payment and invoice route, two passes.
- **064f:** IpWillLapseSweep, two passes.

All the answers listed under "Answers needed before code" are now in: O1–O3, R1–R2 (approved; the confirmation seam stays a stub), and U1–U2 (one check, on the engine route).

## Owner decisions (2026-12-21): changeable decisions, reinstatement
Owner, in their words: "users can switch instructions any time up to confirm paid or when record is lapsed; also relatedly a record that has lapsed can be re-activated because it can be restored or reinstated".

- **D-21a: the decision on a period stays open until it is final.**
  - A user may change a period's decision to Pay, Hold or Abandon in any direction until either:
    - the period is confirmed paid (outcome Paid: its due-date Task is completed or a payment is recorded, O1); or
    - the right has lapsed (the automatic lapse at the grace end, 064f).
  - **Supersedes** O8's "Abandon is final" and 064a's forward-only order rule (none → Hold → Pay → Abandon). Pay → Hold and Abandon → Pay are now allowed.
  - Each change is a new decision with its own Decision Record. The 064a transition key already gives every change a new record, so no record is reused.
  - After Paid or Lapsed, a change is refused (`decision_closed`).
- **D-21b: a lapsed right can be reactivated.** Restoration or reinstatement moves it from Closed/LAPSED back to an active stage. This is the 064f §7 reinstatement path (non-routine, with a Decision Record, checked as the caller, written as the app), now confirmed as a requirement.
- **Consequences to work out before code** (slice 064g, reviewed by uac-r2 and agreed with rules-engine):
  - **Abandon → Pay before the grace end:**
    - The right moves back from Will lapse to the recorded stage before lapse (`sprk_stagebeforelapse`).
    - The engine must plan later periods again. 405 currently plans nothing after ABANDON or DO_NOT_RENEW, and the closed do-not-pay Task (R5) would need reopening or replacing.
    - W3's `ip_renewal.after_abandon` must allow a period once the abandon is reversed.
  - **Pay → Hold or Abandon:** clears "Instructed to pay". The due Task follows the engine's HOLD and ABANDON rules.
  - **Standing instructions:**
    - A user decision still beats a standing one.
    - Whether a standing instruction may re-decide a period a user changed back is open; proposed: no.
  - **064f sweep:** lapses only on the period's current decision (Abandon, paired with its record on equal decided-on). A reversed Abandon has a newer row decision, so it never lapses.
    - **Binding (uac-r2 review 2 of 064g-1, 2026-12-21):** equal decided-on alone is ambiguous (a race-losing engine Abandon record can share it). Match on renewal, decided-on and action code; when several match, take the one whose `priorDecidedOn` fact is latest (unique); and check the record's decider against the row's decided-by. Storing the record id on the row was considered and not chosen: the tie-break needs no new column. Detail: `ip-will-lapse-sweep-design.md`, "Bindings from task 064g-1".
  - **Reinstatement:** the engine plans again after the reinstatement Action. The engine contract point, already open in the sweep design, is now required.

### rules-engine answers on D-21a/b (2026-12-21; proposals for 405/410, design to uac-r2 before build)
- **One model for every decision.** A first decision and a change take the same path: each is its own keyed Action through 410's route, with PRIOR and STAMP in its facts.
  - The engine evaluates the period for the LATEST decision and reconciles that period's engine Tasks:
    - an open Task the new decision no longer wants is cancelled (cause Action; engine-origin, K3-trusted rows only);
    - a Task it wants that is missing is created, with the decision record id in its intent key.
  - A closed Task is never reopened; it stays as history.
- **Abandon → Pay:**
  - The closed do-not-pay Task stays as history. A new pay Task is created.
  - The planner treats the latest decision as governing, so the next period is planned again.
  - **IP:** W3 `after_abandon` must judge the period's CURRENT decision, not any past Abandon. W5 restores the stage from `sprk_stagebeforelapse`.
- **Each change:**

  | Change | Engine Tasks |
  |---|---|
  | Pay → Hold | Cancel the pay Task; create a new open instruction Task |
  | Pay → Abandon | Cancel the pay Task; create the closed do-not-pay Task (W5 sets Will lapse) |
  | Hold → Pay | Close the instruction Task (cause Action); create the pay Task |
  | Same decision again | No-op (AlreadyRecorded) |
- **Reinstatement:**
  - IP raises a creating Action through the 062 raise seam: trigger `ASSET.REINSTATEMENT.RECORDED`, base date = the reinstatement date, key (right, lapse record id).
  - The engine plans again from the period after the lapsed one, plus any jurisdiction rules (content, added later).
  - IP owns the reinstatement write and its access check (sweep §7).
- **410's route:**
  - Final `ip_renewal.decision_closed` once the outcome is Paid or the right is Lapsed.
  - PRIOR and STAMP must equal the row's stored values; otherwise `ip_renewal.decision_stale`, judged again.
  - A same-decision repeat is a no-op. The U2 check and the key are unchanged.
- **Open for the owner:** after a reinstatement, the old lapsed period's decisions stay as history and can't be changed; the reinstatement starts a new plan.

- **Confirmed with rules-engine (design note: PR #4414, renewal-decision-changes-design.md):**
  - On 410's user route, W5's Unavailable `ip_renewal.changed` maps to the final `ip_renewal.decision_stale`. The standing path retries instead.
  - IP's typed reinstatement route is the only allowed raiser of `ASSET.REINSTATEMENT.RECORDED` (IL-pinned). It raises only after the user's Write check on the right and after writing the Decision Record that names the caller.
  - **D5, owner 2026-12-21 ("Yes, history only"):** after a reinstatement, the lapsed period's decisions stay as history and can't be changed. The reinstatement starts a new plan.
  - **Lapsed fee, owner 2026-12-23:** the reinstatement asks whether the lapsed fee is paid; an unpaid one never holds it back and is followed by a new Task. It is not a Task of the lapsed period, so D5 stands.
  - uac-r2 agreed the design note (#4414 at d8eee32061). For 064g:
    - Abandon → Hold restores the stage, like Abandon → Pay (IP confirmed).
    - The engine route checks the caller's Write on the right whenever a decision leaves Abandon.
    - Standing retries are capped.

### uac-r2 ruling on 064g's shape (2026-12-21): AGREE with conditions; two Opus passes
- The owner decision replaces condition 4's order rule. The ban on reusing a record stays, enforced by the key.
- **Strictly increasing stamp.**
  - Each new decided-on must be later than the row's current decided-on: now truncated to the second, or the row's value + 1 s if that is not later. The other allowed answer is Unavailable `ip_renewal.changed`.
  - Must-fire test: Pay → Hold → Pay → Hold within one second gives a distinct record for each change.
- **Kept:**
  - writes are version-conditional, under the per-right lease;
  - Abandon needs a reason;
  - the decider is the checked caller.
- **`decision_closed`:** when the outcome is Paid, when the right is Lapsed, or (for a move away from Abandon) once the grace end has passed. A lapse is undone only by reinstatement.
- **Standing:** a standing instruction never re-decides a period a user has decided, in either direction. Coded skip, counted.
- **Stage restore on Abandon → Pay:**
  - Check CallerRecordAccessProbe Write on the RIGHT, as the user. Unknown or denied gives one coded refusal, and the decision is not applied.
  - Then write as the app, under IpStageChange's rules.
  - Restore only if the right is still in Will lapse because of this period's Abandon. Otherwise answer `ip_renewal.stage_moved` and leave the stage alone.
  - If `sprk_stagebeforelapse` is blank or unreadable, refuse with a code and never guess the stage.
- **`sprk_stagebeforelapse`:** writer-only and mapping-protected, with a pin. Field security goes on 064c's list.
- **A standing Abandon reversed by 064c's re-judging:** the person named is the one in 064c's record, and 064c checks Write on every affected right.
- **Race with 064f:** the sweep and W5's Abandon → Pay take the same per-right lease. The sweep re-reads under the lease and lapses only if the current decision is still Abandon at the paired decided-on, written version-conditional. Test: a reversal between the sweep's read and its write gives `skip.reversed`.
- **Reinstatement:**
  - typed stage route, non-routine;
  - Write on the right checked as the user;
  - a Decision Record naming the checked caller;
  - no change to the secure flag or access;
  - two passes.
- The engine's replan design goes to uac-r2 first.

## uac-r2 reviews of 064a (2026-12-21): binding for later slices
Recorded from the coordinator's relay of uac-r2's two CHANGES reviews of the 064a fix head. These bind the slices named; they are not optional.

**064c (ruling 2b):**
- Field-secure all three instruction columns (`sprk_renewalinstruction`, `sprk_renewalinstructionfromperiod`, `sprk_renewalscope`) on both `sprk_ipfamily` and `sprk_ipright`, as U8 did for scope. Applying that on dev is a live change: it needs the owner's go, in uac-r2's session.
- 064a made the three columns writer-only and mapping-protected in the BFF registry. The native model-driven forms still expose them (family main form `{7aaa0003…}`, right main form `{b1f27f03…}`, placed by `scripts/Deploy-IpMatterManagementUi.ps1`). Only field security closes that path.
- The typed instruction path checks the caller AS THE USER and writes AS THE APP.
- A family-level instruction needs the caller's Write on EVERY right it would decide, Secure rights included. Otherwise the whole change is refused, with one coded answer that names no right (NFR-01).
- The typed path writes its own Decision Record naming the person who set the instruction. The standing record links to, or cites, that record's id.
- The typed path must re-judge the open periods the instruction change affects (review 2).
- All of this lands and passes two uac-r2 reviews BEFORE rules task 405 gives W3 a caller.

**064f:**
- Take the lapse date from engine data; check the record's due date and grace end against it. Never trust either on its own.
- "Payment evidence" means the Paid outcome or a payment, NOT a superseded Pay decision.
- Detect a reversal from the row, not from whether a record exists.
- The record id now names the transition (see `task-064a-notes.md`, "Fix round"), so the sweep recomputes it from the record's stated prior facts (`ip-will-lapse-sweep-design.md` §3, amended).
- Known limit, tracked under #4395 / DEF-40: W5 trusts `sprk_decisionactor` and `sprk_outcome` as stored.

**Rules task 405 (its pin review):**
- Must include a test that the engine re-queues an Unavailable `ip_renewal.standing_pending` from W3.

**Rules task 410 (key change, relay to rules-engine):**
- The engine key is now `rules-renewal-dr-sprk_iprenewal-{renewalId:D}-{PRIOR}-{STAMP}-{PAY|ABANDON|HOLD}`, computed only by `IpRenewalDecisionKey.EngineKeyOf(renewalId, priorDecision, priorDecidedOn, decision)`.
- `{PRIOR}` / `{STAMP}` are the renewal row's `sprk_decision` / `sprk_decidedon` as the engine read it before deciding. The engine must read them, pass them unchanged, and state them in the record's facts.
- **Action codes (catalog entries, agreed 2026-12-21):** the engine's records carry `ip-renewal-pay` (PAY), `ip-renewal-abandon` (ABANDON), `ip-renewal-hold` (HOLD), via `IpRenewalDecisionKey.EngineActionCodeOf`. IP's standing records carry `ip-renewal-pay` (PAY_AUTO) and `ip-renewal-do-not-renew` (DO_NOT_RENEW). W5 refuses a record carrying another kind's code (`ip_renewal.decision_record_invalid`). Only the catalog and the key helper's two mapping methods load these codes (ArchTest `IpRenewalActionCodeGuardTests`).
- **Binding (uac-r2 check of 5785d7d1fd):** the engine record's facts (`sprk_factsnapshot` `facts`) carry `renewalId` (D), `priorDecision` (`IpRenewalDecisionKey.PriorText`) and `priorDecidedOn` (`IpRenewalDecisionKey.PriorDecidedOnFact`: `yyyy-MM-ddTHH:mm:ssZ`, or null). W5 rebuilds the id from them (`EngineRecordIdOfFacts(input.RenewalId, factPrior, factStamp, decision)`) and requires it to equal the payload id, both for a repeat (`IsClosureRepeat`, fixed in IP: another renewal's record no longer answers AlreadyWritten) and for the race answer below. An engine record without these facts is `decision_record_invalid`.
- **Binding:** the engine keeps its record id across retries of the same decision, and never recomputes it after the row has landed (a repeat is recognised from the row plus the payload record).
- **Race:** if the row moved between the engine's read and W5's lease, W5 answers Unavailable `ip_renewal.changed` when the payload record is genuine (facts check passes and its facts rebuild the payload id) but is not at the id W5 recomputes. The engine re-reads the row and re-keys; the first record stays as history (append-only).

## rules-engine 405b / 405c (2026-12-22): what IP must do
Relayed by rules-engine-r1. Both are built from 2b74fa1f7b and edit no IP files, apart from adding the engine caller to IP's ArchTest pins.
- **405b (completion):**
  - ClosureService implements IIpRenewalTaskConfirmation and becomes the only caller of W5's outcome entry, after a renewal due or grace Task is closed Completed.
  - The engine intake for IpRenewalCompletion takes COMPLETED, LAPSE_INSTRUCTED and LAPSED, and is pinned to RulesEngineIpGateway.
  - **IP adds `RaiseRenewalCompletionAsync` on the gateway in 064b/064f, once 405b is on the branch.**
  - The intake checks IP's trusted facts, not the payload. LAPSED requires the right to be Closed, so it is raised after the IP transaction commits.
  - A raise that names a design item is refused for now.
  - IP does NOT raise for periods paid by another channel; the engine records those itself.
- **405c (planner):** reads renewalScope.
  - OFF plans nothing.
  - MONITOR_ONLY gets the row plus the due and grace Tasks, with no instruction Task.
  - Do-not-renew gets the row plus one Task created closed.
  - Must be on the branch before the IP module merges to master.
- **Next from the engine:** 405e (Task reconcile when a decision changes), 405d (reinstatement), 410.
- **Contract edits for IP (064e):** §2.4 adds the LAPSED kind. The service-start rule moves from an IP raise to an engine record.

## Engine renewal switch (2026-12-22; uac-r2 OQ-12 ruling, rules-engine 405b)
- **Setting:** `Rules:IpRenewals:Enabled` (name to be confirmed when 405b lands). OFF when absent or invalid.
- **What OFF covers:** every engine renewal call into IP. There are no W3 or W5 outcome calls, and the completion intake answers Unavailable (retryable) and writes nothing.
- **Turning it on** is a settings change made by uac-r2 on the owner's go. It waits on all of:
  - 064c-1 to 064c-4 having passed their reviews;
  - the field security (064c §6.1 plus the DEF-40 list) applied live;
  - engine 405e, 405f and 405g.
- **Binding for module → master:** the IP branch does not merge to master until 405b's switch commit is on it (405a at 2b74fa1f7b carries a caller with no switch).
- **Binding for 064b/064f (2026-12-22):** the base date comes from the row (fact contract §2.4). The payment route needs a paid date and writes `sprk_paidon` with Paid; the lapse sweep leaves `sprk_outcome` and `sprk_decidedon` as they are. Test both. The re-raise sweep (DEF-37) leaves out imported rows.
- **Binding for 064b/064f:** a completion raise answered Unavailable while the switch is off stays retryable. IP's retry cap must not drop it as final.
- **Known effect:** periods planned while the switch is off never reach sprk_iprenewal on their own. Turn-on needs a re-plan of the affected rights (405g).

## Owner decisions on 064c (2026-12-22)
- **OQ-5:** "follow recommendation". When an instruction no longer decides a period, its standing decision is withdrawn to undecided, through the pinned W5 entry, with a record. Periods a person decided are untouched.
- **OQ-12:** "follow recommendation". The engine's renewal calls stay off on DEV (the `Rules:IpRenewals:Enabled` switch) until 064c-1 to 064c-4 have passed review, the field security is live, and engine 405e, 405f and 405g are in.
- **OQ-3 (the cap):** owner, after asking whether 250 was arbitrary: "yes drop limit". No cap on the governed set: checks run in parallel batches and the duration is logged. The 064c shape is updated at 0407001393.

## uac-r2 on the 064c shape amendments (2026-12-22): must-change closed; no-cap conditions (binding for 064c-2/3)
- The must-change is closed at 7d2471c146:
  - a salted hash in the facts, with the salt only in the app-only payload;
  - the 200 carries no count;
  - Abandon → Pay is bound to the verified set while the record is current;
  - OQ-7 is option (b), with no grant change.
- **No cap (OQ-3), with no access objection.** A too_many_rights code would itself have disclosed the set's size. Conditions:
  1. **Request deadline.** An over-time or throttled check fails with nothing written, and answers exactly as any other check fault (`ip_check_failed`). There is no separate code and never a partial result.
  2. **Job payload size.** Above a safe Service Bus size, keep the set app-only: a writer-only, field-secured blob column on the record, or chunked messages all bound to the same salted hash. The set never reaches the caller's view, and no right is dropped silently. Add a test at the size boundary.
  3. **Bounded load.** The batched parallel checks run under the existing OBO concurrency limit, with a per-caller rate limit.
  4. **K (accepted).** Response time grows with the governed set, hidden rights included. It is a coarse signal of size, limited to the target's own family or children.
- These go into the 064c shape's §2/§3 when 064c-2 starts (the shape file is not edited while 064c-1 is being built in the same worktree).

## PeriodStanding on W3's result (2026-12-22): agreed with rules-engine; NOT built, waits for uac-r2's ruling
IP builds it as its own small commit on ip-r1/task-064c after 064c-1. It lands on the work branch before or together with engine 405c.
- **Field:** `IpRenewalWriteResult.PeriodStanding`, required, no default. W5's standing entry sets it under the right's lease, and W3 passes it through (also on AlreadyWritten). Unavailable stays `ip_renewal.standing_pending`.
- **Settled** (judged first, ahead of scope and instruction): paid, paid by another channel, not payable, cancelled, a person's own Abandon, or a lapse W5 positively read. The engine creates no Tasks.
- **StandingAbandoned:** the derived decision is DO_NOT_RENEW, the row holds it (actor Standing instruction, outcome Abandoned), and W5's own record is intact. The engine creates the closed record.
- **Open:** everything else, including an Abandon with no actor, an unreadable closed reason, Monitor only, an older standing Abandon whose instruction changed, and an untrusted row. When in doubt, Open.
- **Record check on an AlreadyWritten re-send:** one query by renewal, decided-on and action code (the id is keyed on the prior decision, which the row no longer holds). A fault answers `standing_pending`; no intact record answers Open.
- **Settled is not final:** engine 405e recreates the Tasks when a person's Abandon becomes Pay or Hold (405d plans only the periods after a lapsed one: D5). Neither reversal may be reachable on DEV before its task lands.
- **Asked of uac-r2:** (1) are those two tasks a condition for turning the switch on; (2) must sprk_outcome, sprk_decision and sprk_decisionactor on sprk_iprenewal be field-secured first (#4395 / DEF-40)? Send the answer to rules-engine.
- Engine-side write-up: `projects/spaarke-rules-engine-r1/notes/renewal-period-standing.md` on work/spaarke-rules-engine-r1-t405c.

**uac-r2's ruling on PeriodStanding (2026-12-22): build it, own commit; reviewed with 405c's two passes.**
- The rules above are agreed. Additions:
  - Settled must never swallow a standing Abandon: tell them apart by the actor, pinned by a test. A standing Abandon whose instruction changed is Open.
  - The re-send query must find exactly ONE intact record written by the app. None or several: Open. A fault: `standing_pending`.
  - The row must be the engine's own, at its W3 id. An imported or hand-made row is Open.
- **Switch-on condition 1:** 405e recreates the period's open Tasks on a reversal, with a test. (Corrected 2026-12-22, uac-r2: D5 holds, so a reinstatement never recreates the lapsed period's Tasks; 405d plans the period after it onwards, including any already due.)
- **Switch-on condition 2 (field security, extends the DEF-40 list):** sprk_iprenewal outcome, decision and actor, plus every other column the Settled test reads (payment facts included), and the closed reason on sprk_ipright. No extra evidence reads are needed once these are live. A test lists the columns the Settled test reads and fails if one is not in the expected field-security list. The switch-on check runs the field-security script's `-Verify` on the target environment. Applying on DEV needs the owner's go in uac-r2's session.
- Built on ip-r1/period-standing (C:\wt\ipstanding), cut from 064c-1 at a40aca299c, so 064c-1's test runs are not disturbed.
