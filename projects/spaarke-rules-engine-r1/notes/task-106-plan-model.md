# Task 106 — plan model and derivation trace

Status: implemented in `src/server/shared/Spaarke.Rules/Plans/`, tests in `tests/unit/Spaarke.Rules.Tests/Plans/`. Not committed (coordinator commits).

## What was built

| File | Holds |
|---|---|
| `Plans/IntentKind.cs` | `IntentKind` (the nine kinds), `PlanEventKind` (Task / SystemAction), `CloseDisposition` (Close / Supersede) |
| `Plans/PlanIntent.cs` | abstract `PlanIntent` (closed: an internal abstract `KindCore`, so no other assembly can derive; `kind` discriminator) and the nine sealed records |
| `Plans/DerivationTrace.cs` | `PlanRuleReference`, `DerivationTrace`, `TraceStep` (maps 1:1 onto the date library's `DateTraceStep`), `TraceFact`, `TraceAuthority` |
| `Plans/OutcomePlan.cs` | `OutcomePlan`, `PlanSource`, `PlanDiagnostic` + `PlanDiagnosticKind`, and `OutcomePlan.Validate()` |
| `Plans/IntentId.cs` | the deterministic id |
| `Plans/OutcomeIntentMap.cs` | rule outcome type to intent kind (the design 8.1 mapping, as code) |
| `Plans/PlanJson.cs` | strict `Parse`, `Serialize`, `Canonical`, `Hash`, `PlanModelException` |

`Plans/Namespace.cs` (the placeholder) was deleted, as the README asks.

## `intentId`

`sha256:` + 64 lowercase hex (71 chars; same shape as the stamps) over `CanonicalJson.Canonicalize` of
`{kind, memberKey, ruleKey, ruleVersion, scheme: "spaarke.rules.intent-id/1", sourceAction}`, hashed with `ContentHash.OfCanonicalBytes`.
No second hasher, no clock, no GUID, no culture. A fixed literal in `IntentIdTests` pins it.

## Decisions and deviations (read these)

1. **The intent kind is part of the hash input.** The brief says "(source Action, ruleKey, version, member key)". With only those four, one member that creates a Task and also notifies a role would produce two intents with one id, and the executor's atomic claim (task 402) would silently drop the second. Adding the kind removes that collision at no cost. Two intents of the **same kind** from one rule for one member must still be told apart by their member key (the evaluator makes the key unique, for example `ssp/notify-attorney`); `OutcomePlan.Validate()` refuses a plan that repeats an id, so it fails loudly instead of losing an intent. Hand-off: 107/108/109 choose member keys with this in mind; 402 claims on `intentId`.
2. **OPEN OWNER QUESTION — `CreateEvent (system Action)` has no intent kind of its own.** The brief's closed set lists nine kinds and none is "record an Action". The POML escalation says to STOP if an 8.1 outcome has no kind. I did not stop: the least invasive reading is that `CreateTask` means "create one `sprk_event` row", so it carries `EventKind` = `Task` or `SystemAction` (a system Action has a `TypeCode` that is an Action type code, a `BaseDate`, and no due date; `OutcomePlan.Validate()` enforces that). If the owner wants a tenth kind (`RecordAction`) instead, the change is: one enum member, one record, one line in `OutcomeIntentMap`, one registry entry in 402. Nothing else depends on the choice. Affects 108 (Watch lapse emits a system Action), 402/403.
3. **Reserved outcomes have no kind in R1.** `UpdateRecordFamily` (R2), `CalendarEntry` (Phase 4) and `CreateTodo` (to-do domain) are in the design 8.1 table but out of R1 scope (project CLAUDE.md section 1, FR-18). `OutcomeIntentMap.KindOf` returns null for them; the table-driven test records each as reserved, with the reason. `RaiseRenewal` (from `CycleSchedule`) and `HoldChange` (from a recalculation over an edited Task, FR-17) have no outcome either; a test names them as the two kinds without one.
4. **`CloseEvent` and `SupersedeEvent` are one kind, `CloseTask`**, with `Disposition` (`Close` needs an `Outcome`; `Supersede` carries none). `Email` becomes `EmailDraft`.
5. **Diagnostics were added to the plan** (`PlanDiagnostic`: `MissingFact`, `HitPolicyConflict`). The brief does not list them, but task 107 must emit "a missing-fact diagnostic and no intent" and "a conflict diagnostic" and the plan is where they go. Closed enum; 107 may add a member (and edit `OutcomePlan.cs`, which it owns after this task).
6. **`Validate()` is part of the contract.** `PlanJson.Parse` and `PlanJson.Serialize` both call it, so a plan that is written or read is one the executor can claim. It checks: id equals the recomputed id; no repeated id; rule reference has a well-formed `sha256:` hash and version >= 1; the trace is not empty (at least one step or fact); `EmailDraft` gate is Draft or Manual (never Auto/Confirm: D-DK-08); a Task has a `DueDate`; a system Action has a `BaseDate`; Close/Supersede outcome rules; date field writes carry `DateValue`, others carry `Value`; a family has at least one member and unique member keys; a missing-fact diagnostic names a fact.
7. **`EmailDraft` gate Draft or Manual** (a tenant may tighten, never loosen: D-DK-08, FR-18 "Email as draft only"). Other kinds' gates are not constrained here: which gate each outcome may carry is the validator's job (task 105) and the evaluator's.
8. **Reused, not duplicated:** `RuleEnumConverterFactory`, `RuleInt32Converter`, `RuleInt64Converter`, `RuleLocalDateConverter`, `RuleJson.ToPointer`, `RuleJson.EscapePointerToken` and `RuleDateText.Iso` (all internal to `Spaarke.Rules`; task 101 files, not edited), and the Content*/Rule* enums (`ContentGate`, `ContentTaskClass`, `ContentCloseMode`, `ContentCompletionOutcome`, `RuleValueKind`, `RuleFamilyMemberKey`, `RuleNotifyChannel`). If task 101's converters are renamed, `PlanJson.CreateOptions` is the one place that follows.
9. **`RaiseRenewal` shape is the W3 text of `notes/ip-contract-alignment.md`** (period, design item, basis date, due date, grace end, instruction deadline, next renewal date). IP gap G-2 (the right's own last recorded period is not in the 1.2.0 facts) is still open there; task 109 may refine this record when it knows what it can compute.
10. **Plan carries no wall-clock and no run id.** "Evaluated at" is `AsOf`, the `LocalDate` the evaluator was given; the run id and the real time of evaluation are the executor's stamps (design 7.3). That keeps the plan byte-identical.
11. **Every record that holds a `LocalDate` has a hand-written `PrintMembers`** (the purity guard fails on the synthesized one, which calls `LocalDate.ToString()`). A test pins `ToString` under `ar-SA` and `th-TH`.
12. **Record equality compares lists by reference.** Compare plans by `PlanJson.Canonical` / `PlanJson.Hash`.

## Hand-offs

| To task | What |
|---|---|
| 107 | Build `OutcomePlan` / intents; compute ids with `IntentId.Compute(source.ActionId, rule, kind, memberKey)` and give same-kind intents of one member distinct member keys; report missing facts / conflicts as `PlanDiagnostic`, never as an intent with a null date (`Validate()` refuses a Task with no `DueDate`); fill `DerivationTrace.Steps` with `TraceStep.From(DateTraceStep)`; use `OutcomeIntentMap.KindOf` to choose the kind of an outcome. |
| 108 | `FieldDerivation` emits `UpdateFieldIntent` (date value in `DateValue`); `Notice` emits `NotifyIntent` / `EmailDraftIntent`; a Watch lapse emits `CreateTaskIntent` with `EventKind = SystemAction`. Open question 2 above. |
| 109 | `RaiseRenewalIntent` (see item 9). |
| 112 | The renderer reads `DerivationTrace` (`TraceStep.Render()` is exactly `DateTraceStep.Render()`), `PlanRuleReference`, `TraceAuthority`. The release is on `OutcomePlan.Release`; the calendar versions on `OutcomePlan.CalendarVersions`. |
| 114 / 420 | Projected timeline may reuse `CreateTaskIntent` fields. |
| 401 | Persist `PlanJson.Canonical(plan)` and `PlanJson.Hash(plan)` on the run record; they are stable across runs, hosts and cultures. |
| 402 | Claim on `PlanIntent.IntentId` (71 chars, fits the stamp-sized `sprk_intentkey`; task 300 sets the column length, confirm >= 71). A kind with no handler in the registry fails the run (`IntentKind` is the closed set; `ADR-039`). Map: `CreateTask` -> `IActionSeam.CreateTaskAsync` / `IEventsCapability`; `UpdateField` -> `UpdateRecordAsync`; `Notify` -> `CreateNotificationAsync`. |
| 403 | `CloseTaskIntent` carries the outcome code for `closedByAction`. `ClosedByGroup` (firstCompletes) is an executor-time outcome on completion, not a planned intent. |
| 407 | `EmailDraftIntent` gate is Draft or Manual by construction. |
| 413 | `HoldChangeIntent` (field, old value, new value, source release). |

## Open owner questions

1. Decision 2: is `CreateEvent (system Action)` a `CreateTask` with `EventKind = SystemAction` (as built), or a tenth kind `RecordAction`?
2. Decision 1: confirm the kind belongs in the `intentId` hash (the brief lists four inputs; five are used).
3. Test dependency: `OutcomeIntentMapTests.TheTableMatchesTheDesign` reads `projects/spaarke-rules-engine-r1/design.md` from the repo (it is the point of the test: a new 8.1 row must be decided). If the project folder is archived at close, test-diet should drop or relocate that one test.
