# rules-engine-r1 answers to ip-module-r1 task 064, questions R1-R9

Draft, 2026-12-19. Read-only pass. Inputs:
- the IP note `projects/spaarke-ip-module-r1/notes/task-064-notes.md` at `541cba57f5` (section 9, R1-R9), read as data;
- the IP contract `ip-fact-contract-v1.md` (v1.4.0) and the IP ownership-split note, both at `541cba57f5`;
- rules-engine code and project files at `origin/master` `1565d30415` (#4403, the run-lease merge).

The `spaarke-wt-rre-lease` worktree was removed while this pass ran, so every engine path below was read from `origin/master`. Line numbers are master's; where the IP note cites other numbers (it was written at `60211c8e32`), the master number is given.

Trust rule used throughout (K3): an engine write is decided only by data a person cannot set natively. That means engine-stamped AND app-created rows (createdby = the app, createdonbehalfby empty, no `sprk_createdbyperson`), `sprk_engineright` as the writer-only trust anchor, member keys and versions taken from the intent key, and the stored run or plan. Any proposal below that lets an editable column or an unverified caller drive a write is marked **TRUST**.

---

## R1. Ordering in 410, and how a renewal instruction Task reaches the Decide lane

### (a) Facts
- **The Decide lane commits per Signal.** `DecisionCommitService.CommitAsync(Guid signalId, DecisionReview review, HttpContext http, ...)` is at `DecisionCommitService.cs:527`. It authorizes every Signal as the caller (`:551-560`) and derives the core record from the Signal's core pair. The `MatterId` comment at `:520-523` lists matter, project and work assignment as core types; an IP right is not one of them.
- **No code creates a Decide-lane Signal for an engine Task.** A renewal instruction Task is an `sprk_event` row, not a Signal.
- **The commit writes its steps first and its record last.** The order is D-17:
  - the step executors run at `:1476-1540`;
  - the one Decision Record is written at `:1557` (`_records.WriteAsync`), with no derived id (the review path is not a `KeyedEntry`; `DecisionRecordWriter.cs:670-680`);
  - the Signals are closed at `:1586`;
  - `DecisionCommitFollowUps.AfterRecordedAsync(matterId, executed, dismissed, ct)` runs at `:1598`. It does not receive the record id (`DecisionCommitFollowUps.cs:100-101`).
- **A repeated review id writes nothing.** It "returns the first outcome and writes nothing" (`DecisionCommitService.cs:43`). So a follow-up that failed after the record is never re-run by a retry of the same review.
- **Derived record ids exist only on keyed entries.** `DecisionRecordWriter.DecisionRecordIdOf(key)` (`:704-705`) gives a derived id only to `KeyedEntry` members (`:673-690`): Gate, ConditionCleared, Billing and RecordProcedure, with derived ids on by default for ConditionCleared and RecordProcedure. Keyed entries outside the Signal review path already exist:
  - billing: `WriteBillingDecisionAsync`, `:1505`;
  - procedure: `RecordProcedureDecisionKey`, `:292`;
  - IP close, on the IP branch: `BuildIpCloseDecisionAsync` / `CommitIpCloseAsync`.
- **The spec requires the Decide-lane commit service.** Spec line 343 (owner, 2026-12-08): decision closures "commit through the Decide lane's `DecisionCommitService` + `DecisionActionCatalog`". 410's POML repeats this at `:52`.
- **The contract requires the record before W5.** IP contract §3.6: the engine calls W5 "after it has written the Decision Record entry". The 603 POML says the same at `:43`.
- **No released rule has an instruction Task.** `git grep instruction content/docketing/rules` finds nothing. The US maintenance fee due Tasks are `closeMode: "confirm"` (for example `US-PAT-MAINT-FEE-NEXT.json:46`). Their Task types declare Abandoned → `US.PAT.MAINT.FEE.LAPSE_INSTRUCTED` (`catalog/US-PAT-MAINT.json:34,44`).
- **The planner's Abandoned guard never fires for a cycle Task.** The guard is `ctx.Action.Regarding?.Outcome == Abandoned` (`CyclePlanner.cs:223`). Cycle Tasks have no block id, so `CompletionRegarding` gives them no regarding (`CompletionActionEnqueuer.cs`, the remarks of `CompletionRegarding`; 411 notes H-5). So "no next period after an abandon" depends entirely on IP's renewal facts (`lastRecordedPeriod` / `lastPaidPeriod`, `:224`) being terminal before the completion Action is evaluated. This is wave 3b K1, and it is binding, not optional.

### (b) Recommended answer
1. **410 calls W5 only after the Decision Record exists. It never calls W5 as a pre-record step.** A record id that does not exist yet cannot be verified, and W5's record check (IP note §2 check 3) would then accept a promise. **TRUST**: reject any variant that has W5 accept a record id before the record is created.
2. **Derive the record id, for idempotent resume and for binding, not to call W5 earlier.**
   - Add a keyed entry `EngineRenewalDecision` with key `rules-renewal-dr-sprk_iprenewal-{renewalId}-{decision}`, and turn derived ids on for it. The `rules-` prefix keeps it apart from IP's `ip-renewal-dr-...`, so the two can never collide.
   - W5 then recomputes the expected id from its own inputs (renewalId and decision) and requires `decisionRecordId == DecisionRecordIdOf(key)`, created by the app with createdonbehalfby empty.
   - This binds the record to this renewal and this decision through the primary key, which no person can edit. Checking the record's regarding or `sprk_steps` alone is weaker (**TRUST**, see below).
   - A retry of the same decision finds the record (AlreadyRecorded) and resumes at W5.
3. **Do not route the renewal decision through Signals. Recommend option B.**
   - **Option A (comply with spec line 343):** the engine produces a Decide-lane Signal per instruction Task. This needs a new Signal producer, an IP right as a Signal core (not supported today) and a record-id hand-off into `AfterRecordedAsync`, which is a shared ontology file. A W5 failure after the record could not be retried, because a repeated review writes nothing.
   - **Option B (recommended):** an engine decision-closure route (410) uses `DecisionActionCatalog` for the decision definitions and `DecisionRecordWriter` through the new keyed entry, as billing, procedure and IP close already do. It does not use `DecisionCommitService.CommitAsync`. 603 keeps the shared `DecisionWizard` UI.
   - This departs from the owner decision at spec line 343 (U-01 "use the existing seams"), so it goes to the owner as an ADR-style exception. Root CLAUDE.md §6.5 path A: document it in the rules-engine design under ADR tensions.
4. **The 410 commit order, all in the user's request:**
   1. **Route filters, as the caller:** Write on the Task (the 409 pattern), and Write on the renewal row through the caller-probe pattern IP already uses. This is the "USER decision authorized in the request" check. The engine makes it, so W5 stays principal-free.
   2. **App-only checks on the Task:** K3 and `EngineTaskOrigin` on the Task. The member key comes from the intent key, `period:N/instruction`, and the close mode from the release. The right is `sprk_engineright`. The renewalId is IP's deterministic W3 id of (right, design item, N), computed through an IP-exported id function and never read from a person-editable lookup.
   3. **A preflight read of IP facts:** `openPeriodNumber == N`, or refuse `decision_closed` early.
   4. **The keyed Decision Record**, with options, choice, reason and change set (FR-23).
   5. **W5's closure entry** with renewalId, decision, decisionRecordId, reason and occurredAt. It carries no actorId; W5 reads the decider from the record's `sprk_confirmedby`.
      - Written or AlreadyWritten: continue.
      - Unavailable: answer 503 and keep the record. The same decision again resumes here.
      - Refused: answer 409. The record stands as an attempted decision (known limit; the preflight and IP's lease make the window small).
   6. **Close the instruction Task** through `EngineEventWriter.CloseAsync` (Closure route, `ClosedBy` = the person). PAY → Completed; ABANDON → Abandoned; HOLD → the Task stays open. HOLD leaving the Task open is a product point; see (c).
   7. **`CompletionActionEnqueuer.RecordAsync` with Period = N**, so the key is the period key. W5 has committed in step 5, so K1 holds.
5. **The IP raise on the closure path.** Recommend that W5's closure entry (a) and outcome entry (c) do **not** raise `IpRenewalCompletion`. The engine records the completion Action from its own close in step 7. IP raises only when IP, not the engine, made the row terminal: the standing path and IP's own payment route. If IP keeps raising anyway, the period-keyed claim makes it harmless. But then 410 must accept finding its instruction Task already closed by the R4 intake close (same outcome = done).

**TRUST flags on the IP proposal:**
- **Record check.** IP note §2 check 3 ("exists, app-created, regarding is the right, action code in the set") does not bind the period. A Pay record for period 3 would pass for period 4 of the same right. The derived-id recomputation in (b)2 closes this. Failing that, W5 must also require `modifiedby` = the app (never edited), because regarding and `sprk_steps` are not field-secured.
- **Principal tension.** IP U2 says "W5 checks the acting user's Write (taking the caller's token)", while IP condition 1 says "W5 takes no principal". Recommend the engine makes the caller check at its route (step 4.1) and W5 stays principal-free. uac-r2 decides.

### (c) Decision needed
- **Owner:** option B against spec line 343 (an ADR-style exception), and HOLD semantics (does the instruction Task stay open?).
- **uac-r2:** W5 closure-entry pin to the 410 route; the derived-id binding; who makes the user Write check on the renewal (engine route, not W5).

### (d) Task changes
- **410:**
  - Rewrite the prompt (`:20`), step 4 (`:88`) and the acceptance criteria (`:122-123`):
    - PAY is W5 PAY; it does not "raise the renewal through 405" (the planner raises renewals; 410 never calls W3);
    - ABANDON is W5 ABANDON with no stage write (see R8).
  - Add the commit order in (b)4 and the keyed entry.
  - Replace the background text (`:25`) "IP owns the wizard UI": U-18 and the TASK-INDEX 603 row say the engine owns the Decide-lane wizard.
  - Add criteria:
    - a W5 Unavailable leaves the record and a repeat resumes;
    - W5 is called after the record (an order test);
    - the completion Action is period-keyed;
    - Negative: a renewalId not equal to the W3 id of the Task's own right and period is refused.
  - Fix the gate: 064 merges first with empty pins, then 410 adds itself. It is not circular.
- **603 (`:43`):** drop `actorId` from the W5 payload; codes `ip_renewal.*` (IP's convention); add HOLD.
- **405:** none for R1 beyond R3.

---

## R2. W5's due-date outcome entry: a §3.6 MINOR, or a separate W6?

### (a) Facts
- **The close path.** `ClosureService` writes the close and then calls `RecordCompletionAsync` → `CompletionActionEnqueuer.RecordAsync` (`ClosureService.cs:412`, `:427-428`).
  - A repeat close with the same outcome re-runs that step (`:292`, `repeated: true`).
  - A record failure keeps the close and answers 503 `completion_not_enqueued` (`:450-451`).
- **No hook for W5 yet.** The enqueuer remarks say the renewal-state-first ordering is not built (`CompletionActionEnqueuer.cs:744-746`, "record the W5 renewal state for period N BEFORE enqueueing, task 405").
- **The close passes no period.** `ClosureService` passes `RecordedTaskOutcome(rightId, taskId, outcome, date, CompletionCause.Person)` with no Period (`:428`), so the completion key falls back to the Task-derived `action.ActionId`, not `CompletionActionKey.For(right, code, period)` (`CompletionActionEnqueuer.cs:854`). This is a known hand-off: 409 decision 5, 411 notes H-5.
- **Which renewal Tasks a person can close.** `period:N/due` and `period:N/grace` take `closeMode`; `period:N/instruction` takes `instructionCloseMode` (`ClosureModels.cs:297-322`). Decision mode is refused at `ClosureService.cs:220-223, 255-259`.
- **Released content routes Abandon through the due Task.** The US maintenance due Tasks are confirm-mode and record `LAPSE_INSTRUCTED` on Abandoned. Today, closing the due Task Abandoned records the lapse Action with no W5 call, so IP's row would stay open while the engine believes the period lapsed.

### (b) Recommended answer
1. **A §3.6 MINOR (1.5.0), not a W6.**
   - Same writer, same W5-only column guard, so there is still one sanctioned path for decision, outcome and pipeline.
   - A **separate entry method with its own factory and caller pin**, not a `kind` discriminator inside one payload. A discriminator lets a caller pinned for one kind send another.
   - Name: `RecordIpRenewalOutcome` (logical name). Payload: `renewalId`, `outcome = PAID`, `paidOn` (the close's completion date), `taskEventId` (the closed due or grace Task), `occurredAt`.
2. **W5 verifies the Task through an engine seam, not by re-implementing K3.**
   - Precedent: `IEngineRunConfirmation.VerifyAsync` (406 POML `:53`).
   - Add `IEngineRenewalTaskConfirmation.VerifyAsync(taskId, rightId, periodNumber)`. It answers Known only when:
     - the Task is K3 (engine-stamped AND app-created);
     - its `sprk_engineright` is the renewal's right;
     - the member key its intent key binds (`EngineTaskOrigin`) is `period:N/due` or `period:N/grace`, with N = the row's period;
     - it is closed Completed (the status and outcome the closure writes).
   - **TRUST**: without this, the outcome entry is decided only by its caller pin; with it, by trusted engine data.
3. **The order in ClosureService for a renewal period Task:**
   1. the close write;
   2. W5 outcome. Written or AlreadyWritten continues; Unavailable answers 503 with the close kept, and a repeat close re-runs W5;
   3. `RecordAsync` with **Period = N**. N comes from the intent-key-bound member key, never from the `sprk_memberkey` column.

   This both meets K1 and makes the IP raise and the Task close "the same intent" (FR-07 acceptance).
4. **The Abandoned, Waived and NotApplicable outcomes on renewal due or grace Tasks.** The outcome entry covers PAID only. Options:
   - refuse those outcomes in ClosureService for a CycleSchedule renewal Task of an IP right, pointing to the 410 decision flow;
   - or carry ABANDON through W5 with the close's own Decision Record (confirm closes of Mandatory members write one, design §8.7 line 597).

   Recommend the first, with the content change in (d). Until then, released US maintenance content cannot record a lapse in IP.

### (c) Decision needed
- **uac-r2:** the outcome-entry pin, and the confirmation seam.
- **Owner:** which outcomes a renewal due or grace Task may be closed with once IP manages the row, and whether a due Task Completed after a recorded Abandon may override it (IP OQ-O8 says Abandon is final; W5 would answer `decision_closed`, the close stays, and nothing is recorded).

### (d) Task changes
- **405 (or a 409 follow-up, since it edits `ClosureService`):**
  - pass Period;
  - call W5 outcome between the close and the record;
  - add the confirmation seam.
- **New acceptance criteria:**
  - quick close `period:3/due` Completed → W5 outcome then record, in that order;
  - a later IP raise of the same period records nothing new;
  - a W5 Unavailable → 503 with the close kept, and the repeat completes;
  - Negative: a closed Task whose intent-key member is not `period:N/due` or `/grace` is refused by the seam.
- **Content (US-PAT-MAINT and similar):** declare the instruction Task with `instructionCloseMode: decision` (FR-19's R1 pay-or-abandon), so abandon is a decision.

---

## R3. The `IpRenewalCompletion` intake (405)

### (a) Facts
- **The intake does not exist.** There is no `Services/Rules/Execution/Outcomes/Ip/`. `RecordAsync` needs a completed engine Task: it files under the Task's `sprk_sourceaction` and copies its stamps (`CompletionActionEnqueuer.cs:810-854`).
- **The dedupe is ready.** The claim key (right, code, period) and the per-recorder run id `CompletionActionKey.RunIdFor(key, recorder)` exist (`:57-101`). Their remarks say the IP raise is a second recorder.
- **Every handled intent leaves a claim row.** It is filed under the source Action, with the intent id as its key (`PlanExecutor.cs:66-79`). Once 405 registers a RaiseRenewal handler, period N's RaiseRenewal claim row is a K3-trustworthy engine row under the same source Action as period N's Tasks.
- **The engine decides paid-by-another-channel itself.** It is a planner rule (`CyclePlanner.cs:292`); the Tasks are skipped and the row is written recorded (`CycleScheduleEvaluator.cs:112-115`). W3 stores no source Action id (IP note §3).
- **Contract §2.4** lists the service-start rule as a COMPLETED trigger. Its payload `baseDate` is "paid date, or the decision date for a lapse".
- **IP's facts count only trusted rows.** `renewal.lastRecordedPeriod`, `lastPaidPeriod` and `lastPaidOn` count only rows the app wrote at a W3 id (contract §1.12, 1.4.0).

### (b) Recommended answer
1. **Signature.** An engine-owned entry like `IpActionEntry`: concrete, `internal virtual`, caller-pinned by an ArchTest to `RulesEngineIpGateway.RaiseRenewalCompletionAsync` only.

   ```
   internal sealed record IpRenewalCompletion(
       string ContractVersion, Guid RenewalId, Guid RightId, Guid? DesignItemId, int PeriodNumber,
       IpRenewalOutcomeKind OutcomeKind /* Completed | LapseInstructed */, string OutcomeCode,
       LocalDate BaseDate, IpRenewalActorKind ActorKind /* User | StandingInstruction */,
       Guid? DecisionRecordId, Instant OccurredAt);           // key computed: "{RenewalId:D}:{OutcomeKind}"
   internal Task<IpRenewalCompletionResult> RecordAsync(IpRenewalCompletion raise, CancellationToken ct);
   ```

   Results, matching IP's list:
   - **Enqueued** (Action recorded, evaluation enqueued);
   - **AlreadyRecorded** (another recorder holds the period claim);
   - **Refused(code)** (final; covers "records nothing");
   - **Unavailable(code)** (retryable).

   NoEngine stays gateway-side. Codes are `rules.ip_completion.*`, ids only. The recorder id for `RunIdFor` is the raise key, so a re-send resumes its own claim and evaluates once.
2. **Checks: trusted data only, never the payload's word.**
   1. **Recorded.** `IIpFactSource` facts for RightId (app read) show `lastRecordedPeriod ≥ PeriodNumber`. COMPLETED also needs `lastPaidPeriod ≥ PeriodNumber`; LAPSE_INSTRUCTED needs the period recorded and not paid. These facts count only rows IP's own judgement trusts, so an editable row cannot raise. This backs up IP's W5 check 2 from the engine side.
   2. **Binding.** `RenewalId == IP's W3 id (RightId, DesignItemId, PeriodNumber)`, through the same IP-exported id function as R1.
   3. **Filing.** Use period N's RaiseRenewal claim row: K3, `sprk_engineright == RightId`, member key `period:N` bound by its intent key (extend `EngineTaskOrigin` to RaiseRenewal intents). File the Action under that row's source Action and copy that row's stamps. Several trusted claims (re-plans) → take the latest; none, or an ambiguous answer → Refused `rules.ip_completion.no_period_claim`, Warning.
   4. **The Action code.** It comes from the release, never the payload: the claim's stamped rule (key and version) → its cycle's `DueTaskType` → the catalog outcome (Completed or Abandoned) → `completionAction`.
   5. **Unused fields.** `BaseDate` is the Action's base date only. The next period anchors on the asset date (design §8.8), so it never decides a date. `DecisionRecordId` and `ActorKind` are stored as references and logged; they decide nothing.
   6. **Then:** the R4 close of the period's open Tasks, then the enqueue through `CompletionActionEnqueuer`, which stays the one evaluate-job producer (`EvaluateActionProducerGuardTests`).
3. **Paid by another channel: 405 records it itself, and IP does not raise from W3.**
   - The engine decided it (planner rule 14b). The RaiseRenewal handler, after W3 answers Written or AlreadyWritten for an intent with `PaidOtherChannel = true`, records the period's COMPLETED Action under the run's own source Action, with the run's stamps and the period key.
   - Base date = the intent's own `DueDate`, from the stored plan. This answers "is baseDate the due date": yes, the engine's own due date, never IP's `sprk_duedate` column.
   - This removes the no-Task filing problem for that case and IP's W3 raise trigger.
   - Watch: a right with many periods before the service start date now chains one evaluation per period. Check it against FR-17's maximum chain depth and state the bound in 405.
4. **The remaining IP raises** are the standing DO_NOT_RENEW, PAY_AUTO only if the owner picks OQ-O1(b), and IP's payment route (OQ-O3(b)). All have a RaiseRenewal claim, so rule (b)2.3 files them.

### (c) Decision needed
- **uac-r2:** the intake's caller pin, the IP-exported W3 id function used by the engine, and the new evaluate producer path through the enqueuer.
- **Owner:** none beyond OQ-O1. Contract §2.4 needs a row edit: the service-start rule moves from an IP raise to an engine record. IP has to agree to that edit.

### (d) Task changes
- **405:**
  - add `IpRenewalCompletionIntake` with the checks above;
  - RaiseRenewal handler: record the paid-other-channel completion;
  - extend `EngineTaskOrigin` to RaiseRenewal claims;
  - add the ArchTest caller pin;
  - keep the existing criteria ("twice with the same key → one evaluation"; "after a Task close records nothing new"). The second one only holds with R2's Period fix; add it as a dependency.
  - Add criteria:
    - Negative: a raise for a period IP's facts do not show recorded is Refused;
    - Negative: a renewalId that is not the W3 id is Refused;
    - a paid-other-channel W3 Written records the COMPLETED Action with no IP raise.
- **Spec FR-07 acceptance:** "a COMPLETED raise from PAY_AUTO or the service-start rule" becomes "PAY_AUTO (per OQ-O1) or, for the service-start rule, the engine's own record after W3".

---

## R4. Open Tasks after an IP terminal outcome

### (a) Facts
- **The miss sweep sees only Tasks.** It sweeps open engine Tasks past due and emits `SYS.TASK.MISSED` (`TaskMissedAction`, `CompletionActionEnqueuer.cs:589-610`; FR-21). The on-miss remedy is W2 IN_GRACE_PERIOD (contract §3.2, typical use). Nothing in the sweep reads IP's renewal state.
- **No Action can close Tasks yet.** `CloseTaskIntent` has no handler and stays `HeldNoHandler` (owner-questions Q-404-1, line 113; 411 notes K-26).
- **A cause that fits exists.** `CompletionCause.Action` means "an Action closed it ... records nothing more" (`CompletionActions.cs:23-27`).
- **The R5 race.** The plan order is RaiseRenewal, then the instruction Task, then the due and grace Tasks (`CycleScheduleEvaluator.cs:93-126`). A raise triggered inside W3's call can arrive before that run has created the period's Tasks.

### (b) Recommended answer
- **Yes. The engine closes period N's open Tasks when it records a completion from an IP raise.**
  - It does this in the R3 intake, right after the claim.
  - Which rows: open engine rows, K3, with `sprk_engineright == RightId`, whose intent-key-bound member key is `period:N/instruction`, `/due` or `/grace`, under the trusted RaiseRenewal claim's source Action.
  - The write goes through `EngineEventWriter` on a new narrow run kind, like `EngineRunKind.Miss`: a system actor, never a person, its own writer-caller allowance row. Outcome: COMPLETED → Completed and LAPSE_INSTRUCTED → Abandoned, both with cause Action, so nothing more is recorded.
  - A Task closed this way that a person later re-closes with the same outcome goes through `RecordAsync` with the period key → AlreadyRecorded. This depends on R2's Period fix.
- **The R5 race.** Avoid it by having the planner create no Tasks for a period that the standing instruction terminates at write time (R5). Belt and braces: the intake also runs the close in the evaluation job of the recorded Action, which runs after the planning run has finished.
- **Do not suppress misses by reading IP state in the sweep instead.** That leaves open Tasks on the docket, and it would make a sweep decision depend on a cross-module read every 15 minutes.

### (c) Decision needed
uac-r2: a new person-less close path over engine Tasks; PersonLessWriters census reason; the writer-caller allowance. The owner only sees the docket outcome labels (Completed or Abandoned, closed by the system); flag that to the owner for information, no decision needed.

### (d) Task changes
- **405:** the period-Task close in the intake; criteria:
  - an IP COMPLETED raise closes `period:N/due` and `/grace` with cause Action, and the miss sweep emits nothing for them;
  - Negative: a Task of period N+1, of another right, or a non-K3 row is not closed.
- **411:** none. Its turn-on runbook should list 405's close as a precondition for IP-managed renewals.

---

## R5. Do not renew: does the planner still create the due-date Task?

### (a) Facts
- **Yes, today it does.** `StandingDecisions = { PAY_AUTO, DO_NOT_RENEW, PAID_OTHER_CHANNEL }` (`CyclePlanner.cs:134`). A standing code only suppresses the instruction Task: `decidedByStanding` at `:307-308`, `InstructionTask = instruction is not null && !decidedByStanding` at `:320`.
- **Only paid-by-another-channel skips all Tasks** (`CycleScheduleEvaluator.cs:112-115`). The due Task (`:122`) and the grace tier (`:123-126`) are always planned otherwise.

### (b) Recommended answer
- **For DO_NOT_RENEW resolved for the period, the planner writes the row (W3) and no Tasks**, the same as paid by another channel. IP's standing path then records Abandoned and raises LAPSE_INSTRUCTED. A due Task would only go missed, push the right into grace and alert, against the client's standing order.
- **The safety net is the R7 cross-check, not a dangling Task.** If IP's own resolution at W3 time disagrees with the planner's, W3 refuses before writing. So a period is never left with neither a decision nor Tasks.
- **PAY_AUTO keeps its due Task** under OQ-O1(a): completing it is the payment evidence. **ASK and MONITOR_ONLY keep the due Task.**

### (c) Decision needed
Owner: confirm that a do-not-renew period shows no due Task on the docket. The lapse watch that starts from LAPSE_INSTRUCTED is what stays visible. It is product-visible, but it follows the client's instruction.

### (d) Task changes
- A `Spaarke.Rules` change, in 405 (IP integration) or a small 109 follow-up: `CyclePlan` exposes the decided standing code. The evaluator returns after RaiseRenewal for DO_NOT_RENEW, as it does for paid by another channel.
- Golden cases: DO_NOT_RENEW → RaiseRenewal only; PAY_AUTO → RaiseRenewal + due; ASK → all three.

---

## R6. Scope: `renewalScope` in the planner; 405 POML; FR-26 record scope

### (a) Facts
- **The engine has no scope code.** A grep for record scope, renewal scope, monitor only and engine-managed in `Services/Rules` and `Spaarke.Rules` finds nothing.
- **405's POML contradicts itself.**
  - `:54` (contract 1.3.0, OQ-6 settled): "monitor only writes the renewal row and its due-date Task, with no instruction Task; off writes nothing".
  - Against it: `:25` ("Monitor-only rights (OQ-6) get no writes"), `:61` ("They receive no writes") and the criterion at `:135` ("a monitor-only right receives no writes").
  - `ip-contract-alignment.md:94` (Q-5) still lists it as open.
- **FR-26 is broader than renewals.** "Record scope (engine-managed per client, record type, record; e.g. annuity-provider-managed renewals off) ... Engine scope is settable per right". Design §14.1 (`design.md:1057`) separates "`CycleSchedule` off" (provider-managed) from "a record docketed elsewhere is excluded entirely". No task implements the record-scope part: 418 covers rule applicability, gates and profiles.
- **IP's column.** `sprk_renewalscope` is on the right and the family (Engine-managed, Monitor only, Off). It is not field-secured, and any IP user can change it natively (IP OQ-O4, U8).

### (b) Recommended answer
- **The planner reads `asset.renewalScope.code`** (new fact, contract 1.5.0).
  - **OFF:** plan nothing, with a "said, not silent" diagnostic like R4c-7's NotStarted (a new `CyclePlanKind.ScopeOff`, information only).
  - **MONITOR_ONLY:** RaiseRenewal plus the due (and grace) Tasks, no instruction Task, and no standing decision applied. This matches IP OQ-O5: under monitor only the provider decides, so `decidedByStanding` is ignored.
  - **A missing fact:** `CyclePlanKind.Missing`, which plans nothing (fail closed).
- **Settle Q-5 as line 54 says.** Fix `:25`, `:61` and `:135`.
- **How FR-26 relates.**
  - `renewalScope` is the per-right and per-family `CycleSchedule` part of FR-26's record scope.
  - FR-26's per-client and per-record-type levels, and the whole-record "excluded entirely", are engine settings (418 or a later task), not IP columns.
  - Resolution, most specific wins: an explicit right or family value (IP `source` RIGHT or FAMILY) beats the engine's client and record-type settings. IP `source` DEFAULT means "no record-level value", and the engine settings decide.
  - So "one resolved value" (IP condition 7) becomes: W3's backstop enforces the record-level part only, and the engine enforces the full resolution, which includes it.
- **TRUST.** `sprk_renewalscope` is a person's input, a legitimate fact like the instruction, and it only ever reduces engine writes. Reading it is not a K3 violation. But a native flip to Off silently stops renewals on a right. Support IP OQ-O4: field-secure Off changes to an IP-administrator role, and audit them.
- **A gap.** A right switched to Off or Monitor only after a period exists keeps its open Tasks. Recommend a recalculation on a scope change; until then, list it as a known limit.

### (c) Decision needed
- **Owner:** whether FR-26's client and record-type levels and the whole-record exclusion are in R1, or deferred; the field security on scope (with IP).
- **uac-r2:** U8, the scope column being natively writable.

### (d) Task changes
- **405:**
  - add the planner scope read in `Spaarke.Rules`;
  - fix the POML: `:25` and `:61` become "Scope per contract 1.5.0 `renewalScope`: OFF plans nothing; MONITOR_ONLY plans the row and the due Task, no instruction Task, no standing decision";
  - `:135` becomes "Negative: an OFF right gets no W3 call and no Task; a MONITOR_ONLY right gets the W3 row and the due Task and no instruction Task".
- **418:** a record-scope note or deferral. Mark Q-5 answered in `ip-contract-alignment.md:94`.

---

## R7. A standing-decision field on `RaiseRenewalIntent`; the stale comment

### (a) Facts
- **The intent has no standing field.** `RaiseRenewalIntent` (`PlanIntent.cs:261-302`) carries no standing decision; the planner computes one and keeps it (`CyclePlanner.cs:307-308, 320`).
- **The planner and the contract disagree on fromPeriod.** The planner treats `period < fromPeriod` as not decided by the standing instruction (no fallback). Contract §1.12 says "earlier periods resolve from the next level up". So for a right with "Do not renew from period 5" on the right and "Pay automatically" on the family, the planner treats period 3 as Ask (instruction Task), while IP would resolve PAY_AUTO from the family.
- **Comment lines 257-259 are stale.** They name an HTTP route (quoted in the comment-fix section below).

### (b) Recommended answer
- **Yes. Add `StandingDecision`** (code or null: the instruction code the planner applied to this period) to the intent, and `standingDecision` to the W3 payload through `IpRenewalPeriod.FromIntent` (contract MINOR).
- **W3 compares it with its own re-resolution before it commits.** On a mismatch it writes nothing and answers Refused `ip_renewal.standing_mismatch` (final, Warning). The engine records the intent as failed, which is a visible partial state (FR-17), with a run diagnostic.
- **TRUST.** The field is a cross-check only. IP must never take the intent's value as the decision. The decision of record is IP's own re-resolution from the right's data (uac-r2 §2(d)). A stale engine value must not decide.
- **Fix the fromPeriod disagreement at the source, or the cross-check will trip on every split-level instruction.** Either IP exposes the next level's code for periods below `fromPeriod`, or the planner reads a per-period resolution. Recommend IP adds `renewalInstruction.belowFromPeriod { code, source }` to the fact document.
- **A related gap.** Changing an instruction is a fact change but triggers no recalculation, so the open period keeps its plan. Record this as a known limit for 413.

### (c) Decision needed
Neither for the field. The fromPeriod semantics are a contract question between the two sessions; the owner only if IP's reading of §1.12 changes product behaviour.

### (d) Task changes
- **405:** add the field (a `Spaarke.Rules` model change plus `PrintMembers`), the mapping and the mismatch handling.
- **Planner:** fix fromPeriod with the new fact.
- **Comment fix:** below.

---

## R8. 410's POML: abandon "writes the stage"

### (a) Facts
- **410's POML says abandon writes the stage.** Prompt `:20` ("abandon closes the Task and writes the IP stage"), step 4 `:88` and the criterion at `:123`.
- **The contract says it does not.** Contract §3.4 step 7: after an abandon the right stays In force (or In grace period) until the office confirms; Closed + LAPSED goes through W2 on confirmation. IP spec FR-22 says the same.
- **The engine's own spec agrees in effect.** FR-07: Abandoned → `...LAPSE.INSTRUCTED`, which starts a lapse or restoration watch (contract §2.4).
- **Numbering.** "FR-22" in the IP note is IP's FR-22. The engine's own FR-22 is reminders.

### (b) Recommended answer
- **Abandon writes no stage.** 410's ABANDON = the Decision Record + W5 ABANDON + the instruction Task closed Abandoned + the period-keyed LAPSE_INSTRUCTED Action. The right's lifecycle is untouched.
- **The office confirmation is a later W2 (Closed + LAPSED, Confirm-gated)**, driven by a confirming office Action or the lapse watch (R9).
- **IP's R1 proposal is acceptable as the manual path:** a person closes the right with the existing stage route to Closed + LAPSED, with no second record. That is a person's access-checked write, not an engine write, so no trust issue for the engine.
- **Consequences to flag:**
  - once the right is Closed, Q-IP-4043 skips its evaluations, so the engine's lapse watch Task and any other open Tasks on the right stay open and will be marked missed. There needs to be a "right closed → close its open engine Tasks" rule (owner);
  - closing as LAPSED needs no Decision Record and no prior abandon record, so a person can close any right as lapsed with no record. That is a legal-record point for the owner (IP OQ-O6).

### (c) Decision needed
Owner (legal): accept a manual Lapsed close with no record in R1; the closed-right open-Task cleanup.

### (d) Task changes
- **410:**
  - `:20` "abandon closes the Task and writes the IP stage" becomes "abandon records the decision and applies it through W5 ABANDON; the right's stage changes only when the office confirms the lapse (W2, not this task)";
  - `:88` the same;
  - `:123` becomes "Abandon closes the instruction Task with outcome Abandoned, applies W5 ABANDON and records LAPSE_INSTRUCTED; Negative: no stage write";
  - `:37` (dependency 405 "RaiseRenewal and IP stage write handlers") becomes "the intake and W5 pins".

---

## R9. The IP side of W2 has no owner

### (a) Facts
- 405 plans `IpStageWriteHandler` (405 POML goal `:22`, prompt `:20`).
- Contract §3.2 needs W2 for IN_GRACE_PERIOD from TaskMissed and for Closed + LAPSED on office confirmation.
- IP 064 adds no W2 code (IP note §4). IP 065 is "Stub-engine end-to-end tests and schema review" (IP TASK-INDEX), not a seam.
- **Without W2, the miss sweep's on-miss stage outcome has no writer.** It would stay held (no handler), so FR-21's grace remedy never reaches the right.

### (b) Recommended answer
- **A new IP task, not part of 065.** Call it the W2 engine stage-change seam.
  - Shape: in-process, no route, no principal, caller-pinned to 405's `IpStageWriteHandler`.
  - Payload built only from the engine's stage intent and run (the W3 `FromIntent` pattern).
  - It runs through `IpStageChange`'s rules: stage valid for the IP type, closed reason required on close, lifecycle derived.
  - Version-conditional under the right's lease.
  - Confirm-gated.
- **TRUST.** "Confirm-gated" must be proven by trusted data. The confirmation is a 409b or 408 held-item confirmation row, which the seam verifies through an engine confirmation seam (the `IEngineRunConfirmation` pattern), never a flag in the payload.
- **Manual values win.** A stage a person set more recently than the engine's source Action is refused (contract §3.2).
- **A non-routine close** requires the Decision Record id, verified like R1.
- **Sequencing:** before 405's stage handler, and before the miss-sweep turn-on for IP rights.

### (c) Decision needed
uac-r2: the new engine write seam, the caller pin and the confirmation proof. Owner: register the task in IP's plan.

### (d) Task changes
- **405:** the `IpStageWriteHandler` depends on the new IP task. Add a criterion: "a W2 call without a verified confirmation is refused".
- **411:** add "W2 seam merged" to the turn-on preconditions for IP rights.

---

## Owner decisions (2026-12-19, in the rules-engine-r1 session)

These answer the OWNER items above. Where a decision differs from the recommendation in R1-R9, the decision wins. Each item gives the owner's answer and the reading taken here; IP and uac-r2 were told on 2026-12-19.

1. **R1, the 410 route: the engine route (approved).** Renewal decisions are recorded through a rules-engine decision route on a keyed `DecisionRecordWriter` entry, then W5. They are not recorded through `DecisionCommitService.CommitAsync`. The shared Decision wizard UI stays. This is an ADR-style exception to spec line 343; record it under ADR tensions in `design.md` when 410 starts (root CLAUDE.md §6.5 path A).

2. **R5, Do not renew. The owner's words:** "Only show the task that the renewal was set to do not pay; future renewals and their tasks are deleted; this gives a record of the do not pay instruction."
   - **Reading:**
     - The period whose instruction is do not pay gets ONE Task. It is a record that the renewal was set to do not pay, not a due-date Task that would go missed.
     - No later periods are planned.
     - Any later periods, and their Tasks, already planned are removed.
   - **To settle at build time (no further owner question unless one of these differs):**
     - The record Task is created closed (Abandoned, cause Action), so it never reaches the miss sweep.
     - "Deleted" is done as Cancelled engine rows, never hard deletes, so the docket keeps an audit trail. Ask the owner if hard deletion is really wanted.
     - IP removes or terminates the later `sprk_iprenewal` rows on its side.
   - **This replaces the R5 recommendation "the row and no Tasks".**

3. **R8, abandon and lapse. The owner's words:** "After renewal is set to do not pay and abandon the record status should be set to 'Will Lapse' while it waits for the final lapse date to pass; after the renewal pay date passes including the grace period a decision record should be automatically created so instruction documented; not require wizard."
   - **Reading:**
     - On do not pay or abandon, the right's status becomes **Will Lapse**. This is a new stage or status value on IP's side.
     - When the payment due date plus the grace period has passed, the system automatically:
       - creates a Decision Record documenting the do-not-pay or abandon instruction (actor: the system or the standing instruction, no wizard);
       - moves the right to lapsed.
   - **This replaces the R8 recommendation** (a person closes the right as Lapsed through the stage route, with no record). It also changes R9: W2's lapse transition is driven by the end of grace, not by an office confirmation.
   - **Points for IP and uac-r2:**
     - who writes "Will Lapse" and the automatic lapse (W2, engine-driven at the grace end);
     - the trigger, which is the grace-end date of the Do-not-pay or abandon period. Do not reuse the miss sweep's TaskMissed path, because no due Task exists after R5;
     - the automatic record's keyed id;
     - whether an office confirmation is still recorded when it arrives. Contract §3.4 step 7 needs a MINOR.

4. **HOLD: the instruction Task stays open (approved).** HOLD records the decision and leaves the instruction Task open with its due date, so it is still marked missed if no final decision comes in time.

## Agreed with IP after the owner decisions (2026-12-19)

**IP's side of the decisions** (IP note `task-064-notes.md`, "Owner decisions relayed by rules-engine-r1"):
- "Will Lapse" is a seeded IP stage per IP type, with lifecycle In force.
- W5 writes it in the same transaction as ABANDON or DO_NOT_RENEW, and stores on the renewal row the stage it left. A PAY decision before the grace end restores that stage; after the grace end, PAY is refused.
- W3 refuses a period after an ABANDON or DO_NOT_RENEW period (`ip_renewal.after_abandon`, final). A row created in a race is Cancelled through W5 and never deleted.
- The automatic lapse is an IP job, `IpWillLapseSweep` (ADR-036, daily, app-only). For each right it:
  - writes a keyed record `ip-lapse-dr-sprk_iprenewal-{renewalId}` (actor: system; it cites the instruction's record);
  - moves the right to Closed/LAPSED and sets the renewal pipeline to Lapsed;
  - raises IpRenewalCompletion with outcome LAPSED.
- Office confirmation becomes office status only. A disagreement with an automatic lapse gives a coded Warning. W2 is therefore not needed for the lapse.

**Engine answers:**
- (a) The grace end is already on `RaiseRenewalIntent.GraceEnd` (null when there is no grace), so IP maps it through `FromIntent`. Lapse date = GraceEnd ?? DueDate.
- (b) The lapse is raised as LAPSED, an outcome distinct from LAPSE_INSTRUCTED. Task 405 maps it to a period-keyed completion Action that closes the right's remaining open engine Tasks (K3; only that right's period chain) with cause Action.
- (c) The planner plans nothing after a DO_NOT_RENEW or ABANDON period. This changes the planner in 405.
- (d) IP drafts the MINOR to contract §3.4 step 7; the engine reviews it.
- Will Lapse does not apply to MONITOR_ONLY rights.

**uac-r2 (early flags, 2026-12-19):**
- IpWillLapseSweep needs a design note to uac-r2 BEFORE it is built: a leased IScheduledJob, idempotent per (right, period).
- Its facts come only from app-written K3 rows. The instruction comes from a verified Decision Record or from W5's stored outcome, never from the person-writable Will Lapse stage alone.
- The record has a system decider and an origin stamp. The write is version-conditional under the lease.
- It needs a kill switch (off by default), report mode first, coded counts and -Verify. Turn-on is the owner's go. The design must state the reversal path (a payment that arrives after the lapse).
- R1: U2 moves to the engine route. CallerRecordAccessProbe Write on the renewal; confirmed-by equals the caller; the keyed id is recomputed; W5's closure factory is pinned to the engine route. One check, not two.
- R5: what is cancelled must pass K3 and belong to that right's period chain.
- ClosureService.cs:428: fix it in 405, with a test that one period gives one completion Action.

**Base-date correction (IP question, 2026-12-19):**
- IP's typed "set base date" change also updates the creating Action's `sprk_basedate`, as the app, in the same commit. After the commit it raises a separate ids-only gateway method, `BaseDateChanged(rightId, actionEventId)`, not a re-raise: a re-raise is a retry, and a Complete run answers AlreadyEnqueued.
- The engine re-verifies everything: K3, the Action's base date against the right's date and the filing type's code, and the Action's intact run. It then computes an anchor-change recalculation change set for review; apply waits on 413b.
- This is new engine work (it ties to H-3). uac-r2 reviews the entry and its pin.
- Until it exists, a corrected base date leaves the old Tasks in place and the engine refuses the Action (`base_date_mismatch`). IP logs its typed change with a coded Warning, "engine not told".
- **uac-r2's conditions for BaseDateChanged (2026-12-19; agreed as a design):**
  - **The Action's `sprk_basedate`:** the app writes it from the right as stored after the commit, never from the request body, through one pinned writer (IP's typed base-date change). The write is version-conditional and keeps the Action's K3 stamps.
  - **The gateway call:** ids only. The engine re-reads the right and the Action app-only and re-checks K3 before computing. The recalculation is reviewed before it applies (413b).
  - **Pins:** one caller pin entry, with must-fire and must-not-fire controls. Must-not-fire: a generic updater cannot reach the Action's `sprk_basedate`, which joins the Action's writer-only columns.
  - **Failure:** a failed raise is coded and counted, and the re-raise sweep picks it up. A corrected date is never silently left unrecalculated.

## Contradictions found

1. **405 POML: monitor only.** `:54` (row plus due Task) against `:25`, `:61` and `:135` (no writes). `ip-contract-alignment.md:94` still shows it open. (R6)
2. **405 POML: the contract version and the route.**
   - Prompt `:20` says "W3 seam (POST /api/ip/engine/renewals, IP 063) ... contract 1.2.0".
   - The escalation trigger says "If the contract version differs from 1.2.0, STOP and escalate".
   - The contract is v1.4.0 with W3 in process. That trigger now always fires.
   - The same stale route appears in `projects/spaarke-rules-engine-r1/CLAUDE.md:73`, `notes/block-id-and-field-writes.md:122` and `notes/task-briefs.md:1989`.
3. **410 POML.**
   - "pay ... raises the renewal through task 405" (`:20`): pay goes through W5; the planner raises renewals.
   - "abandon ... writes the stage" (`:20`, `:88`, `:123`) against contract §3.4 step 7 and IP FR-22.
   - "IP owns the wizard UI" (`:25`) against U-18 and the TASK-INDEX 603 row (the engine owns the Decide-lane wizard).
4. **603 POML `:43`.** The W5 payload has `actorId` and codes `ip.renewal.*`. IP proposes the actor from the record's `sprk_confirmedby` and `ip_renewal.*` codes.
5. **Spec line 343 (commit through `DecisionCommitService`) against contract §3.6 (W5 after the record).** `DecisionCommitService` runs its steps before its record (`:1476` / `:1557`) and only commits per Signal (`:527`). It cannot meet §3.6 for a Task without a new Signal producer and a record-id hand-off. (R1)
6. **Spec FR-07 acceptance and the 405 criterion "an IpRenewalCompletion raise after a Task close records nothing new" against the code.** `ClosureService.cs:428` passes no Period, so the Task-close key is Task-derived and an IP raise of the same period would record a second completion Action and plan period N+1 twice. This is a real defect on a path 405 will open (hand-off H-5, 409 decision 5). Fix it in 405, per R2.
7. **The completion key has no design item.** `CompletionActionKey.For(rightId, code, period)` (`CompletionActionEnqueuer.cs:68`) has no design item, while W3's identity is (right, design item, period). For a multi-design right, the second design item's completion would find the claim held and never plan its next period. The RaiseRenewal intent id also binds only `period:N` (`CycleScheduleEvaluator.cs:74, 95`). Not live yet, because the evaluator never sets `DesignItem`; must be fixed before per-design renewals.
8. **fromPeriod.** `CyclePlanner.cs:307-308` (below fromPeriod = not standing) against contract §1.12 (below fromPeriod resolves from the next level up). (R7)
9. **IP note: W5 and the principal.** Condition 1 ("W5 takes no principal") against U2 ("W5 checks the acting user's Write, taking the caller's token"). (R1)
10. **FR numbering.** The IP note's "FR-22" is IP's spec. The engine's FR-22 is reminders, and its record scope is FR-26. Contract §3.3's scope row cites "(rules engine §14.1, FR-22)"; it should read FR-26.
11. **Spec FR-07 acceptance** ("a COMPLETED raise from PAY_AUTO ... creates the next period with no Task close") assumes IP OQ-O1(b). IP recommends (a). Whichever the owner picks, align the FR-07 text.
12. **Released content.** No rule declares an instruction Task, and the US maintenance due Tasks record LAPSE_INSTRUCTED on Abandoned (`catalog/US-PAT-MAINT.json:34,44`). Today, abandoning through the due Task would record a lapse with no W5, so IP's row stays open. (R2)
13. **`PlanIntent.cs:270`.** "W3 has no field for it yet (task 109 owner question Q-109-4)" against contract 1.4.0 §3.3, where W3 carries `throughPeriodNumber`, stored as `sprk_periodscovered`.

## The `PlanIntent.cs:257` stale comment

The file is `src/server/shared/Spaarke.Rules/Plans/PlanIntent.cs`.

**Current text, lines 256-260:**
```
/// <summary>
/// Raises the next renewal period for the IP module (W3, <c>POST /api/ip/engine/renewals</c>; IP fact contract 1.2.0). The engine-only
/// fields of <c>WriteIpRenewalPeriod</c>: the period, its basis date, its due date, its grace end, its instruction deadline and the
/// next renewal date. Task 109 fills it; task 405 maps it onto the gateway.
/// </summary>
```

**Proposed:**
```
/// <summary>
/// Raises the next renewal period for the IP module: W3 <c>WriteIpRenewalPeriod</c>, the in-process seam
/// <c>IpRenewalPeriodWriter.WriteAsync</c> (no HTTP route; IP fact contract 1.4.0 section 3.3). Carries the period row's engine-only fields:
/// the period, the periods covered, the basis date and kind, the due date, the grace end, the instruction deadline and the right's next
/// renewal date. Task 109 fills it; task 405 maps it onto W3 through <c>IpRenewalPeriod.FromIntent</c>. The period's Tasks are this plan's
/// own CreateTask intents (W1), never part of W3.
/// </summary>
```

**Also line 270.** Current: `/// parameter 11); absent for one term. W3 has no field for it yet (task 109 owner question Q-109-4).`
Proposed: `/// parameter 11); absent for one term. W3 carries it as throughPeriodNumber, stored as sprk_periodscovered (contract 1.4.0 answers Q-109-4).`
`notes/task-109-cycle-schedule.md:59` still lists Q-109-4 as open; mark it answered by contract 1.4.0 in the same change.

## Summary

| R# | Answer | Needs |
|---|---|---|
| R1 | W5 is called after the record, never before. A server-derived keyed record id (`rules-renewal-dr-...`) gives resume, and lets W5 bind the record by recomputing the id. The engine makes the caller's Write check. Use an engine decision route on the keyed `DecisionRecordWriter` entry, not the Signal-based `CommitAsync`. | owner (departs from spec line 343) + uac-r2 |
| R2 | A §3.6 MINOR: a separate pinned W5 outcome entry, not a W6. The order is close → W5 outcome → `RecordAsync` with Period. W5 verifies the closed Task through an engine confirmation seam. | uac-r2 (+ owner: allowed outcomes on renewal Tasks) |
| R3 | An `IpActionEntry`-style intake returning Enqueued, AlreadyRecorded, Refused or Unavailable. It checks recorded state through IP's trusted facts and the renewalId against the W3 id, and files the Action under period N's RaiseRenewal claim. 405 records paid-by-another-channel itself, with base date = its own due date, so IP does not raise from W3. | uac-r2 |
| R4 | Yes. The intake closes period N's open K3 Tasks with cause Action, on a person-less run kind. | uac-r2 |
| R5 | Not today: the due Task is created (`CycleScheduleEvaluator.cs:122`). Recommend no Tasks for DO_NOT_RENEW, with the R7 cross-check as the safety net. | owner (confirm) |
| R6 | The planner reads `renewalScope`: OFF plans nothing (said); MONITOR_ONLY plans row + due Task, no instruction Task, no standing decision. Fix 405 `:25`, `:61`, `:135`. renewalScope is FR-26's right/family `CycleSchedule` level; the client and record-type levels are engine settings. | owner (FR-26 R1 extent) + uac-r2 (U8) |
| R7 | Yes, add `StandingDecision` as a W3 cross-check; a mismatch refuses before commit; it never decides. Fix fromPeriod; fix comments 257 and 270. | neither |
| R8 | Abandon writes no stage. Fix 410 `:20`, `:88`, `:123`. A manual Lapsed close is acceptable for R1, but flag "no record" and the open Tasks on closed rights. | owner (legal) |
| R9 | A new IP task for the W2 seam, Confirm proven by a verified confirmation row; needed for the grace remedy too. | uac-r2 |
