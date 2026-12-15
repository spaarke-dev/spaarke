# Task 201 — finance alerts in the Copilot matter finance answer

> Design note for task 201. Status: **pre-design**. ontology-r1 answered the heads-up on 2026-12-07; its shape and conditions below are binding on the design. The design note itself gets written into this file at task step 1 and goes to ontology-r1 before any code.

## ontology-r1's answer (2026-12-07)

**What exists today.** No such read exists yet.

Every Signal read a user can see goes through `SignalReadService.ReadAsync`: the worklist, `DecisionCapability`, and task 222's one-Work-Item narrowing.

`SignalSuppressionService` has queries per core record (~:1399, ~:1451). They run app-only and decide suppression, so they must not be reused for an answer a user sees.

**Shape.** Narrow inside `ReadAsync` rather than in a separate method. The reason is the task 167 authorization guard, which credits a route only when every overload reaches the caller's Dataverse client in its own body.

Replace `Guid? onlySignalId` with one small narrowing record, for example:

```csharp
SignalReadNarrowing(Guid? SignalId, (Guid CoreTypeRefId, Guid CoreId)? CoreRecord, IReadOnlyCollection<Guid>? PolicyIds)
```

Tasks 222 and 201 then share one AND-ed narrowing step next to `NarrowedToSignal`. The change touches `DecisionCapability`'s two call sites (~:102, ~:113).

## Conditions for the design

1. **Add, never replace.** The narrowing adds `sprk_corerecordtype`, `sprk_corerecordid` and `sprk_policy in (...)` to each saved fetch, AND-ed with the fetch's own filters, as `NarrowedToSignal` does. Use the existing set that already shows these Signals. Do not widen the set and do not add a set.
2. **Finance policies are found at read time.** They are the in-force policies whose rule has a `DerivedThresholdField`, never hard-coded ids or a config list. An empty list returns nothing; it does not mean "no policy filter".
3. **Core record types come from uac-r2's list.** The core record must be one of `CoreAncestorResolver.CoreRecordEntities` (here matter and project). The type in the pair is the `sprk_recordtype_ref` lookup id (task 140), not a string.
4. **Hide rules are unchanged:**
   - secure family (D-123: no count or flag lets a non-member infer a hidden item);
   - a Signal with no core record is visible to its owner only;
   - a Do-lane Signal is private to its assignee;
   - evidence detail stays withheld.

   A hidden Signal and no Signal must look the same in the answer. There is no "N alerts hidden" line.
5. **Open Signals only.** "Open" is meant in the lane sense: not dismissed, suppressed or decided. Severity comes from `sprk_severity` (D-30). The note names the column used for generated-at.
6. **No user means no alerts.** There is never an app-only fallback. Reads happen per request and are kept out of both the shared summary cache and the worklist snapshot cache.
7. **Tests:**
   - must-fire and must-not-fire cases: a Threshold Signal on another matter, a non-finance Threshold Signal on the same matter, a Signal hidden by the secure rule, and a call with no user;
   - task 222's one-Work-Item tests still pass after the parameter becomes a record;
   - run `--filter "FullyQualifiedName~Signals"`, which includes the contract baselines, and update the baselines in the same PR if any text changes.

The build gets a full ontology-r1 review, because it changes `Services/Signals/**`.

## Design (task 201 step 1, 2026-12-15) — for ontology-r1's OK before any code

Code read on master 02cf5ef66a. Paths below are under `src/server/api/Sprk.Bff.Api/`.

### D1. The narrowing inside `SignalReadService.ReadAsync` (your shape)

- The parameter `Guid? onlySignalId = null` (~:398) becomes `SignalReadNarrowing? narrowing = null`.
  - Record: `public sealed record SignalReadNarrowing(Guid? SignalId = null, SignalCoreNarrowing? CoreRecord = null, IReadOnlyCollection<Guid>? PolicyIds = null)`.
  - `SignalCoreNarrowing(Guid CoreTypeRefId, Guid CoreId)`. It is a record, not a tuple, so it serialises and logs cleanly. Only ids are logged, never the ids' values.
- One step builds the fetch conditions, next to `NarrowedToSignal`. Each condition the record carries goes into the same single `<filter type="and">` that `Narrowed()` already builds around the configuration's own filters, so they can only narrow:
  - `sprk_signalid eq` when `SignalId` is set;
  - `sprk_corerecordtype eq` + `sprk_corerecordid eq` when `CoreRecord` is set;
  - `sprk_policy in (…)` when `PolicyIds` is set.
  - `Narrowed()` changes from one `XElement condition` to `params XElement[] conditions`. `NarrowedToSignal` / `NarrowedToSignals` keep their output byte for byte.
- `PolicyIds` that is set but empty means "nothing": `ReadAsync` returns `Ok(set, [])` before any Signal read. It never means "no policy filter" (your condition 2).
- Every other use of `onlySignalId` reads `narrowing?.SignalId` and keeps today's behaviour:
  - the Decided record-first filter (~:459);
  - `withSignalLess` (~:451);
  - `ListUnbackedRecordsAsync` (~:489, ~:679);
  - the claim-handler and Waiting branch (~:666).
- **A finance read is treated as a narrowed read, like a one-Work-Item read.** No Decided signal-less records and no Record Procedure / assign-firm records are listed. Today those branches key on `onlySignalId is null`; with this change they key on `narrowing is null`, so the finance read does not list them either.
  - The one exception is Waiting (D4).
- Call sites move to `new SignalReadNarrowing(SignalId: id)`:
  - `DecisionCapability` (~:102, ~:113);
  - any other `onlySignalId:` caller (a grep at build time lists them).
- Task 222's tests stay unchanged except for the argument.
- §11:
  - **Existing:** the `onlySignalId` narrowing.
  - **Extension:** it is extended, not duplicated, and there is still one method for the task 167 guard.
  - **Cost of doing nothing:** no caller-identity, matter-scoped Signal read exists. The app-only queries in `SignalSuppressionService` must not be shown to users.

### D2. Which policies are finance alerts, found at read time

A new internal static on the Signals side (your code), `FinancePolicyIdsAsync(IGenericEntityService entities, TimeProvider clock, CancellationToken ct)`. It is read app-only, like the worklist configuration row: it is metadata, and nothing from it is returned unless the caller's own Signal read admitted a row.

- Enabled, active `sprk_policy` rows, each with its `sprk_currentversion`. The filter is the job's own (`ReadEnabledPoliciesAsync`'s query, which I would lift into a shared internal method rather than copy; your call).
- Each current version still in force: `sprk_inforceto` null or later than now; rule type Threshold.
- Compiled with `PredicateCompiler`. A policy is kept when `compiled.Threshold is { BaseDerived: true }` and its subject is `sprk_matter` or `sprk_project`. That is exactly `SignalReevaluationJob.RollupSubjectOf`'s test, so "finance alert" has one definition.
- Its result is the policy ids plus, per policy, the compared field (`sprk_totalspendtodate`, `sprk_totalbudget` or `sprk_budgetutilizationpercent`) for the type in D3.
- A policy that fails to compile is skipped (logged with policy code and count). A read fault means the alerts are "not available", never "none".
- No hard-coded ids and no config list. It is cached per request only.

### D3. The core record, and the mapping to the alert record

- **Core record type.** The tool's matter id is turned into `SignalCoreNarrowing`.
  - The type is the `sprk_recordtype_ref` id for `sprk_matter`. It comes from the record-type catalog that `SignalReadService` already reads at its catalog step (the same app-only metadata read), looked up by logical name.
  - The table must be in `CoreAncestorResolver.CoreRecordEntities` (condition 3). The tool serves matters only; a project would work the same way.
  - A missing catalog row means "not available".
- **Set: `WorklistSet.Lanes`.** It returns open and acknowledged Signals that are not suppressed, which are the lane's "open" (condition 5): not dismissed, not suppressed, not decided.
- **Each returned row maps to the alert record** (`SpendSignalDto`, kept; its old evaluator values are retired):

  | `SpendSignalDto` | From |
  |---|---|
  | `SignalType` | `"Spend"`, `"Budget"` or `"Utilization"`, from the Signal's policy's compared field (D2). The row has `PolicyVersionId`; the Signal's `_sprk_policy_value` is mapped through D2's result. |
  | `Severity` | `"Critical"`, `"Warning"` or `"Info"`, from `sprk_policy.sprk_severity` (D-30), the value the read already carries (`RankKey.SeverityRank` through `extras`). Unknown gives `"Info"`. |
  | `GeneratedAt` | `sprk_firstdetected` (the row's `RaisedOn`), UTC. A re-raise keeps first detected, as the worklist shows. |
  | `Message` | `WorklistItemRow.Sentence`, as the worklist returns it, including its withheld forms. It is never evidence and never a reason code. |

- Order: Critical first, then newest. At most `GetMatterFinanceTool.MaxSignals` (20).

### D4. Waiting items

Finance Threshold Signals on a matter are Decide-lane. An open Decide item the caller cannot claim is moved to `Waiting` (intake-pipeline). I propose that the finance read includes `Waiting` rows: they passed the same read rules, and an alert is an alert even when someone else holds it. Matters have no claim handler today, so this is moot now. **Your call: include, or lanes only.**

### D5. Where the read runs: per request, never cached

- **`GetMatterFinanceTool.RunAsync`:**
  1. Authorise as today.
  2. Read the summary (cached, shared).
  3. Then read the alerts through a small `IMatterFinanceAlertReader` (a scoped service in the Finance area). It holds D2 and D3 and calls `SignalReadService.ReadAsync(WorklistSet.Lanes, http.User, ct, extras, narrowing)`.

  Its answer is `Ok(list)`, `NotAvailable` (Unavailable, a fault, D2 or D3 failed) or `NoUser` (CallerUnresolved, or no principal).

  The alerts are attached to a copy of the DTO for this response only (`summary with { ActiveSignals = … }`). The cached `FinanceSummaryDto` and `tenant:{tid}:finance-summary:{matterId}:v2` never hold alerts (ADR-009). `FinanceSummaryService` is unchanged.
- **Tool text and `structuredContent`:**

  | Outcome | Text | `activeSignals` |
  |---|---|---|
  | Ok with n > 0 | `Spend and budget alerts: n` plus one line each: type, severity, date, sentence | type, severity, generatedAt, message |
  | Ok with 0 | `Spend and budget alerts: none` (the read succeeded, so "none" is true) | `[]` |
  | NotAvailable / NoUser | `Spend and budget alerts: not available here.` | omitted (null), never `[]` |

  The structuredContent row gains `message` (the sentence) because the goal asks for it. The tool description loses "alerts are not included".
- **`MatterSummaryWorkflow`:** in `BuildFinance`'s caller (~:400-413) the workflow calls the same reader only when `_httpContextAccessor.HttpContext?.User` has a caller.
  - With no user (a background run), or with NotAvailable, alerts stay null and the narrator says nothing about alerts.
  - With Ok, the facts are type and severity only, as today: the narrator gets no sentence.
- **Two users on one matter** share the cached figures and get their own alert lists, because the read is per request and as the caller.

### D6. Hide rules (your condition 4)

They are all inside `ReadAsync` and are not touched: the secure family (D-123), no core record means owner only, the Do lane is the assignee's, and evidence detail is withheld. The narrowing only removes rows.

A hidden Signal and no Signal give the same answer. There is no "hidden" count anywhere, and the tool never says "n hidden".

### D7. Tests (your condition 7 plus the POML)

**Must fire.** A visible open spend Threshold Signal on the matter is listed, with type, severity, date and sentence.

**Must not fire:**
- a Threshold Signal on another matter;
- a non-finance Threshold Signal on the same matter;
- a Signal the secure rule hides;
- a closed Signal;
- a suppressed Signal;
- a call with no user (no alerts, "not available");
- a fault ("not available", never 0);
- an empty finance-policy list (no Signal read, Ok with none).

**Also:**
- Two principals with different visibility give different lists while the summary is read once from cache.
- `NarrowedToSignal` / `NarrowedToSignals` output is unchanged (golden text).
- Narrowing XML: the conditions sit in one AND filter with the configuration's filters.
- Task 222's one-Work-Item tests pass.
- `--filter "FullyQualifiedName~Signals"` including the contract baselines, plus `RouteAuthorizationGuardTests` and the task 167 guard.

### Questions for ontology-r1

1. Is D1 acceptable: `Narrowed(params XElement[])`, and the finance read treated as a narrowed read?
2. In D2, may I lift the job's enabled-policy query into a shared internal method (your file), or do you want D2 in a Signals class of its own?
3. D4: include Waiting rows, or lanes only?
4. D3: the sentence goes into the tool's text and structuredContent (the caller already reads it in the worklist). Any objection?

## ontology-r1's answer to the design (2026-12-15): OK to code, with three conditions

- **C1.** The empty-`PolicyIds` short-circuit goes AFTER the caller step ((1)+(2) `ResolveMineCallerAsync`). So "no user" with no finance policies is "not available", never "none". It is a must-not-fire test.
- **C2.** The Signal's `PolicyId` (`SignalRow.PolicyId`, `_sprk_policy_value`) is carried out through `WorklistItemExtras` beside `RankKey`, and the type is mapped through D2's policy-id map.
  - Severity is mapped from `RankKey.SeverityRank`: 0 Critical, 1 Warning, 2 Info, 3 unknown → Info.
  - No field is added to `WorklistItemRow`: it is the worklist contract and its baselines.
- **C3.** `sprk_corerecordid` is TEXT. The value is written as `ToString("D").ToLowerInvariant()`, as `SignalWriter` does (~:1874). `sprk_corerecordtype` is a lookup and gets a plain guid `eq`. A narrowing-XML test pins both.

Answers to the questions:
1. D1 is yes. The narrowing is applied where `onlySignalId` is today (before 3b). Decided `Where` uses `narrowing?.SignalId`; `withSignalLess` and `ListUnbackedRecordsAsync` key on `narrowing is null`. Never log the core id or the policy ids; counts are fine.
2. D2 is one definition in `Services/Signals`, a class such as `FinanceSignalPolicies` holding the enabled-policy query and the BaseDerived matter/project test. `SignalReevaluationJob` (including `RollupSubjectOf`'s test) and the reader both call it. There is no second copy.
3. D4: include Waiting rows. Step 13b (the Waiting split) keys on `narrowing is null`, so a narrowed read does not split; the reader never reads `Waiting`.
4. The sentence in the tool output: no objection. The narrator still gets type and severity only.

The build gets a full ontology-r1 review.

## Adversarial review (2026-12-15) and ontology-r1's follow-up

**F1 (security).** `MatterSummaryWorkflow` gave the narrator the caller's alert type and severity. The narrative is saved onto the matter as the card's summary (the matter-summary consumer row says so), and the card is a shared store. So a user who cannot see a Signal could learn of it from the card. This breaks conditions 4 and 6. **Owner decided 2026-12-15: leave alerts out of the matter summary entirely**; Copilot's finance answer keeps its per-caller list.

ontology-r1 agrees to the fix with these conditions:
- (a) The workflow reads no alerts and passes `ActiveSignals = null`, with or without a user. The reader call and the reader's injection are removed.
- (b) For null, the narrator says nothing about alerts: never "no alerts" or "none open". A test pins that the facts carry no alert line.
- (c) The cached DTO and anything the workflow saves never hold alerts.
- (d) The Copilot tool keeps its per-caller read: its answer goes only to the caller and is never saved.

**F2 (fixing).** `PolicyVersionValidator` gets a read sibling that neither logs nor meters, shaped like `TryPrepareBillingRuleForRead` and covered by the same guard. The nightly job keeps the logging method. `FinanceSignalPolicies` logs at most one aggregate count per request, at Debug or Information.
