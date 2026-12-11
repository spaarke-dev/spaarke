# To-do rules fit check against schema v1

> Task 008 (FR-40), 2026-12-08. Analysis only: no code, schema or content was changed. Inputs: `notes/schema-v1.md`, `content/docketing/schema/rule.schema.json`, design §4.2 and §19, `notes/block-id-and-field-writes.md` (task 010). Every source below was found by Grep in `src/`, not assumed. `[Code]` = read in code today; `[Judgment]` = my reading.
>
> Naming note: spec FR-40 and the project `CLAUDE.md` §7 call this note `notes/schema-fit-todo-rules.md`. The task POML and brief say `notes/todo-rules-fit.md`. This file follows the POML. One of the two references needs a doc fix (see §8).

## 1. Verdict

1. **Schema v1 cannot express any of the existing to-do rules as written, and it is not meant to.** All of them end in "create a `sprk_todo`", and v1 deliberately rejects the `CreateTodo` outcome (reserved, `outcome` `not` guard). None is IP-scoped, and `scope` requires `offices` and `ipTypes`. `domain` is the constant `Docketing`.
2. **Every misfit is fixable by an additive, later change** (a reserved name, a widened enum, a conditional `required`, a new trigger alternative, a new fact namespace). None breaks content written in v1. See §5, TF-1 to TF-9.
3. **R1 should change nothing in schema v1.** The recommendation is "no change", as expected. The rest of §6 explains why, and what would change that answer.
4. **Design §4.2 understates the gap.** It says the to-do rules "need only the match part plus `CreateTodo`". That holds for the match shape, but five of the six sources are *scheduled state scans* (the set-based strategy that the existing Signals evaluator already owns), not event-temporal rules. Only one source (`InquiryReplyTodoCreator`) is event-triggered. See §4.
5. **Escalation trigger (POML).** "If a misfit would need a new rule type in schema v1, stop." Moving the to-do rules onto the engine would need a new outcome (`CreateTodo`, already reserved) and either a new rule type or a widened `Notice`. That is a v1.x or second-domain change, not an R1 change, so I did **not** stop and did not touch the schema. If the owner wants any to-do rule inside R1's v1, that *is* a new rule type, and this needs an owner decision (§7 Q1).

## 2. How the search was done

| Search | Result |
|---|---|
| Grep `Todo` in `Services/Events/` (the POML starting point) | 3 hits, all in `Services/Events/EventsCapability.cs`: the "Assigned To" default for engine-created events (`todo_unassigned`), and a comment citing `TodoRegardingBuilder`. No to-do rule. |
| Grep `TodoGenerationService`, `sprk_todo`, `EntityTodo`, `CreateTodo`, `ITodo` over `src/**/*.cs` (79 files) | The generator lives in `Services/Workspace/`, not `Services/Events/`. Writers and readers listed in §3. |
| Grep `sprk_todo` over json/xml/yml/yaml/ps1/js/md | Ribbon XML, form fixtures, entity schema docs, one seed AI Action. No Power Automate flow, classic workflow, business rule or plugin step source is stored in the repo. |
| `src/dataverse/solutions/SpaarkeMaster` folders | No `Workflows`, `BusinessRules` or `SdkMessageProcessingSteps` folder. |
| Dataverse MCP `read_query` on `workflow` for to-do processes | **Refused: "User is not entitled to perform operation: read_query".** So flows and processes that exist only in a live environment were **not** checked (§7 Q3). |

## 3. Inventory of to-do rule sources

### 3.1 Rule sources (create a `sprk_todo` or a task by a condition)

| # | Source | File | Trigger / shape | Output |
|---|---|---|---|---|
| S1 | `TodoGenerationService` Rule 1 "Overdue events" | `src/server/api/Sprk.Bff.Api/Services/Workspace/TodoGenerationService.cs` (`ProcessOverdueEventsAsync`, :417) | Nightly scan (`IScheduledJob`, cron from `TodoGeneration:StartHourUtc`/`IntervalHours`). `sprk_event` open work (`EventStatusCode.IsOpenWork`, `Spaarke.Dataverse/Models.cs:1546`) whose `sprk_duedate` is before the recipient's today (D-25: assignee zone, else owner zone, else UTC). | To-do "Overdue: {event name}" regarding the event |
| S2 | Rule 2 "Budget over threshold" | same file (`ProcessBudgetAlertsAsync`, :521; `QueryMattersOverBudgetAsync`, :1096) | Nightly scan. `sprk_matter` with `statecode = 0` and `sprk_utilizationpercent > BudgetAlertThresholdPercent` (decimal, default 85). | "Budget Alert: {matter name}" regarding the matter |
| S3 | Rule 3 "Deadline proximity" | same file (`ProcessDeadlineProximityAsync`, :589) | Nightly scan. Open-work `sprk_event` with due date from the recipient's today to today + `DeadlineWindowDays` (default 14). | "Deadline: {name} (due {yyyy-MM-dd})", with `sprk_duedate` set |
| S4 | Rule 4 "Pending invoices" | same file (`ProcessPendingInvoicesAsync`, :787; `QueryPendingInvoicesAsync`, :1135) | Nightly scan. `sprk_invoice` with `statecode = 0` and `statuscode = 1` (Pending). | "Invoice Pending: {invoice name}" regarding the invoice |
| S5 | Rule 5 "Assigned tasks" | same file (`ProcessAssignedTasksAsync`, :853; `QueryAssignedTasksAsync`, :1173) | Nightly scan. Open-work `sprk_event` with `sprk_assignedto` not null. | "Assigned: {event name}", standalone (no regarding) |
| S6 | `InquiryReplyTodoCreator` | `Services/Signals/Actions/InquiryReplyTodoCreator.cs` (`OnReplyArrivedAsync`) | **Event-triggered.** An incoming `sprk_communication` regarding an open outbound service request (no disposition, still active) raises ONE to-do "Record the outcome of the budget inquiry" for the matter's Assigned To Internal contact, due today. Not in design Appendix A or the "5 rules". | To-do regarding the matter, with the Inquiry id in `sprk_notes` |

Shared behaviour of S1 to S5 `[Code]`:
- **Idempotency by title.** `TodoExistsAsync` looks for a `sprk_todo` with the same `sprk_name` in any status (a dismissed to-do is never recreated). S3 puts the due date in the title, so a moved due date makes a second to-do.
- **Dry run.** `TodoGenerationOptions.EnableEventSourcedGeneration` is `false` by default and in `appsettings.template.json`. S1 and S3 create nothing until it is switched on. S2, S4 and S5 create for real.
- **Owner, regarding, assignee** go through existing code, not through the rules: `TodoRegardingBuilder`, `IRecordOwnershipResolver` (team, never app-owned; no parent = no to-do) and `AssignedToDefaults` (triggering person, else responsible contact, else blank + `todo_unassigned`).
- **Paging and failure isolation:** 100 per page, 50 pages per rule, one try/catch per candidate.

S6 is idempotent through a deterministic id derived from the service request (`InquiryDispositionService.TodoIdFor`), so a duplicate create is a duplicate key.

### 3.2 Reviewed and **not** rule sources

| Source | File | Why not a rule source |
|---|---|---|
| `scripts/Check-SprkEventTodoFieldDeps.ps1` (reference file) | repo `scripts/` | A one-off Dataverse dependency check (`RetrieveDependenciesForDelete`) for the four removed `sprk_event` columns `sprk_todoflag`, `sprk_todostatus`, `sprk_todocolumn`, `sprk_todopinned` (smart-todo-decoupling-r3 task 004). It contains no rule logic. It points at the *legacy* model (to-dos as flagged events). |
| `docs/data-model/sprk_event-related-tables.md` (reference file) | repo `docs/data-model/` | Schema of record. Confirms the removed columns are gone (line 1) and that `sprk_event` still carries `sprk_todoassigned`, `sprk_tododuedate`, `sprk_todographtaskid`, `sprk_todosource` (System / User / AI) and `sprk_todoscore` (lines 117-123, 163). No rules. These look like leftovers of the legacy model (§7 Q4). |
| `TaskActionCore` (AI CreateTask node) | `Services/Ai/Nodes/ActionCore/TaskActionCore.cs` | Creates a Task (`sprk_event`, type Task) from a playbook node. This is the engine's `CreateEvent` family, not a to-do rule, and it is playbook-authored. |
| `AddTodoExecutor` and the to-do close/dismiss executors | `Services/Signals/Actions/DecisionActionExecutors.cs` (:972-1097, :1555) | User-confirmed Decision wizard steps. Not condition-driven. |
| `OfficeService.CreateTodoAsync`, `OfficeEndpoints` `/todo`, `ExternalProjectDataEndpoints` `CreateTodo`, `CreateTodoWizard`, `createtodo-button.xml` ribbons | `Services/Office/`, `Api/Office/`, `Api/ExternalAccess/`, `infrastructure/dataverse/ribbon/*` | User-initiated creates. |
| `create-todo` JPS Action | `scripts/seed-data/ai-content/sprk_analysisaction.json` (:4264-4275) | AI drafts a proposal and the user saves it from the pre-seeded native form. |
| `TodoAssigneeOwnerReconciliationJob` | `Services/Signals/TodoAssigneeOwnerReconciliationJob.cs` | Re-owns Signals and Decision Records. Writes no to-do. |
| `todoScoring.ts`, `todoScoreMappings.ts` | `src/client/shared/Spaarke.SmartTodo.Components/src/utils/`, `Spaarke.UI.Components/src/utils/` | Client-side composite score (priority 0.50, inverted effort 0.20, urgency 0.30; urgency tiers 3/7/10 days) and choice-to-score tables. Display derivations, not generation. If ever moved server-side they are `FieldDerivation`-shaped. Not R1. |
| `DailyBriefingCollector`, `PredicateCompiler`, `SignalEvaluator` | `Services/Ai/Narrators/`, `Services/Signals/` | Readers and the set-based evaluator. They *read* `sprk_todo` / `sprk_event`. They are the strategy S2, S4 and S5 resemble (§4). |

## 4. The structural point: strategy, not just vocabulary

Design §4.2 names three evaluation strategies on one store `[Code, design]`:
- **Set-based detection** (Signals): "which records are now in state X?", re-evaluated nightly.
- **Transactional validation** (Billing).
- **Event-temporal** (Docketing, new): "given this event and these facts, what must happen and by when?"

Mapping the sources `[Judgment]`:

| Source | Strategy it actually is |
|---|---|
| S2 budget, S4 invoice, S5 assigned | Set-based detection (state predicate over a table, nightly). Already the Signals evaluator's shape (`SignalEvaluator`, `PredicateCompiler` read `sprk_event` and `sprk_todo`). It writes `sprk_signal`, not a to-do. |
| S1 overdue, S3 deadline window | Set-based plus "today" in each recipient's time zone. In the engine these two ideas have native homes, but only for engine-created Tasks: S1 is the miss sweep (`Missed(member)`), S3 is a reminder offset. The generator applies them to *every* open `sprk_event`. |
| S6 inquiry reply | Event-temporal: an inbound event creates one outcome, keyed once. The closest match to the engine's executor intent with an atomic claim. |

So the design's "match part plus `CreateTodo`" is right for S6 only. For S2/S4/S5 the match part fits, but the trigger kind (a schedule) does not exist in v1 (TF-3).

## 5. Mapping each source onto schema v1, and the misfits

Legend: **fit** = expressible in v1 today; **fit-after-add** = expressible after the named additive change; **misfit** = needs more than an additive vocabulary change or conflicts with a binding rule.

### 5.1 Per-source result

| Source | Match part | Trigger | Scope | Facts | Outcome | Overall |
|---|---|---|---|---|---|---|
| S1 overdue | misfit: "due before the recipient's today" is not a v1 test (`range` takes a date literal or integer, never "now") | no Action; schedule | no offices / IP types | `sprk_event` status and due date (no `task.*` or `event.*` namespace) | `CreateTodo` rejected | **misfit** (TF-3, 4, 5, 6, 7) |
| S2 budget | `range` min 85, `minInclusive: false` expresses "> 85"; fit-after-add for a decimal threshold (TF-8) | schedule | none | `matter.utilizationPercent` (no namespace) | `CreateTodo` rejected | **fit-after-add** (TF-1, 2, 3, 4, 7, 8) |
| S3 deadline | misfit: relative window around the recipient's today | schedule | none | as S1 | rejected | **misfit** (as S1) |
| S4 invoice | `in` on `statecode` 0 and `statuscode` 1 (integers allowed in `values`) | schedule | none | `invoice.statecode`, `invoice.statuscode` | rejected | **fit-after-add** (TF-1, 2, 3, 4, 7) |
| S5 assigned | needs "open work" (a **Task status** test) and "assignee not null" | schedule | none | Task status | rejected | **misfit**: FR-06/FR-08 and the project rule "rules never read a Task's status" (TF-5) |
| S6 inquiry | `in` / `isNull` over communication and service-request facts | an inbound communication, not an IP Action type code | none | `communication.direction`, `request.direction`, `request.disposition`, request state | rejected | **fit-after-add** (TF-1, 2, 3, 4, 7, 9) |

### 5.2 Misfits and proposed handling

| Id | Misfit | Where in v1 | Proposed handling | Additive? |
|---|---|---|---|---|
| TF-1 | `domain` is `const: "Docketing"`; schema `$id` base and content folder are `docketing/` | `rule.schema.json` `properties.domain` | A later domain gets its own pack (vocabulary, scope, facts) that `$ref`s the shared `$defs` (design §4.2 "a domain is a pack"). Widen `domain` to an enum, or give each domain its own top-level schema. | Yes |
| TF-2 | `scope` requires `offices` and `ipTypes` | `$defs/scope` (required) | Make both conditional on `domain = Docketing`; other domains declare their own scope keys. | Yes |
| TF-3 | `match.trigger` is a required Action type code. Scans have no Action, and S6's trigger is a communication | `$defs/match` | Allow `trigger` to be one of: Action type code (today), `schedule` (sweep with a cadence), `recordEvent` (a named platform event). Matches the spec's own OQ-3 ("both: event-triggered and scheduled"). | Yes (`oneOf`) |
| TF-4 | No fact namespace for non-asset records: `factPath` is `^(asset\|action\|derived)…` | `$defs/factPath` | New namespaces per domain (`matter.*`, `invoice.*`, `event.*`, `communication.*`), each declared by a catalog like Action-type facts. Until then `derived.*` (named, unit-tested functions in code) can carry any of them, but then the logic is in code and the rule is a shell. | Yes |
| TF-5 | S1, S3, S5 read a Task's status ("open work") and S5 is *only* that. The project rule is "rules never read labels or subject text, and never a Task's status" (FR-06, FR-08; `factPath` has no `task.*`) | `$defs/factPath` description | The rule exists to keep docketing from being status-driven (a Helios failure). For the to-do domain, "open work" is a *different* thing: the Task is the subject, not an input. Handle as a domain-scoped fact (`event.isOpenWork`, wrapping `EventStatusCode.IsOpenWork`), or keep these three as Signals-style detection. **Needs an owner decision** (Q2). | Needs a decision |
| TF-6 | "Today" and the recipient's time zone (D-25) cannot appear in a test. `range.min/max` is a date literal or an integer | `$defs/test` | Time is an engine *input* (NFR-01); add a relative test (`range` with `relativeTo: today`, `offsetDays`) or a `derived.*` boolean. D-25's per-recipient "today" is a fact-assembly concern, not a rule one: the engine would be given each subject's zone-local date as an input. | Yes (new test alternative) |
| TF-7 | `CreateTodo` is a **reserved** outcome rejected by a `not` guard, and no rule type allows it | `$defs/outcome` | Un-reserve in a minor version. Put it in a new rule type (`TodoRule`) or add it to `Notice`'s allowed list. Fields it needs: `name` template, `regarding` (existing `TodoRegardingBuilder`), `assignee` spec (existing `AssignedToDefaults`), `dueDate` (formula or none), gate. **Owner and ownership stay executor-side** (`IRecordOwnershipResolver`), never in the rule. **This is the "new rule type" fork** (§1 item 5, Q1). | Yes, but see Q1 |
| TF-8 | The budget threshold is decimal config (`BudgetAlertThresholdPercent`, `decimal`); `range` takes integers or dates | `$defs/test` `min`/`max` | Allow `number` with a stated scale in the to-do pack. 85 itself works today. | Yes |
| TF-9 | Idempotency key. The generator dedupes by **title** (any status; S3's title includes the due date); the engine claims by (source Action, rule key, version, intent id) (FR-17) | design §8.1, spec FR-17 | Moving a rule means a one-time bridge: seed claims from existing to-dos, or accept one duplicate wave. A dismissed to-do must stay dismissed (the generator's rule, task 097). The engine's held-change rule for person-edited rows is the safer default for to-dos too. | n/a (migration, not schema) |

Not misfits `[Code]`, so nobody re-checks them: the gate (`Auto` is in the closed gate set; all six create without confirmation today), the regarding, owner and assignee building (reused executor code), the 100/50 paging bounds (executor concern) and the per-candidate failure isolation (executor concern, already in the engine's design).

## 6. Recommendation

**R1 changes nothing in schema v1, in the catalog or in the executor.** Reasons:
1. The to-do rules are not R1 scope (Phases 0-2). The design lists them as a Phase 4 "second domain" candidate (§15, Appendix A).
2. Every misfit (TF-1 to TF-8) is an additive change to a name that v1 either reserves (`CreateTodo`) or defines as an open vocabulary, or a widened enum or pattern. None changes how an existing docketing rule validates, hashes or evaluates, so doing them later cannot break R1 content.
3. The thing v1 *must not* do is the opposite: add generic to-do hooks now. That would put unused fields in every rule's canonical form and in the strict-output decoding schema (SV-13).

What I do suggest R1 *records*, at no code cost:
- add TF-1 to TF-9 to the SV list (§8), so task 005 and the loader (102) keep the extension points open: schema-version negotiation for a second domain, an unknown-`domain` error that names the domain, and `trigger` handled as a union in the C# model (task 101), even if only one alternative is valid in v1;
- correct design §4.2 (the to-do rules are mostly the set-based strategy, §4 above) and Appendix A (S6 is a sixth source);
- do **not** move S1 to S5 onto the engine before the existing generator defects are settled: S1 and S3 are in dry-run (`EnableEventSourcedGeneration=false`) and produce no to-dos today (`projects/smart-todo-r5/notes/INBOUND-event-sourced-todo-generation-broken.md`, still unresolved: Option A "gated" shipped, the owner has not chosen A or B).

What would change this answer: if the owner wants the to-do rules or S6 on the engine **inside R1**, then TF-3 and TF-7 are v1 changes and a new rule type or widened `Notice` is needed. That is the escalation case (Q1).

## 7. Open questions for the owner

| Q | Question | Recommendation |
|---|---|---|
| Q1 | The POML says stop and escalate if a misfit needs a new rule type in v1. Moving any to-do rule onto the engine does (or widens `Notice`). Confirm: **to-do rules stay out of R1**, and TF-7 waits for the second-domain project. | Confirm; no v1 change. |
| Q2 | TF-5: when the to-do domain arrives, may its rules read the subject's status (`event.isOpenWork`), given FR-06/FR-08 forbid it for docketing? Or do S1/S3/S5 stay as Signals-style detection that feeds to-dos? | Domain-scoped fact; keep the docketing ban unchanged. |
| Q3 | Live-environment processes (Power Automate flows, classic workflows, business rules, plugin steps) on `sprk_todo` or the `sprk_todo*` event columns were **not** checked: the Dataverse MCP refused `read_query`. | Run `RetrieveDependenciesForDelete` or list `workflow` rows for `sprk_todo` once, with an entitled account, before any to-do domain design. The repo holds none. |
| Q4 | `sprk_event` still has `sprk_todoassigned`, `sprk_tododuedate`, `sprk_todographtaskid`, `sprk_todosource`, `sprk_todoscore` after the r3 decoupling removed the flag columns. Are they dead? | Out of this task's scope. Raised for smart-todo-r5. |

## 8. What later tasks must know

- **Task 005 (SV decisions):** add TF-1 to TF-9 as SV-26 to SV-34 (my numbering is provisional; renumber if another task has already taken SV-26). Cross-link TF-3 with SV-03 (`triggers[]`): both widen `match.trigger`, so decide them together. TF-4 relates to SV-12 (list facts) and SV-24 (catalog integrity). TF-6 relates to SV-09 (leap day, unrolled dates): all are "time as input".
- **Task 101 (model) and 102 (loader):** model `domain` and `match.trigger` as open unions (unknown value = a specific validation error, never a crash). No other change.
- **Task 105 (validator):** the "rules never read a Task's status" check (FR-08) is docketing-scoped; do not hard-code it for every domain.
- **Task 416 / the executor:** `CreateTodo`, if it ever lands, must reuse `TodoRegardingBuilder`, `AssignedToDefaults` and `IRecordOwnershipResolver` (U-01: reuse existing seams, no new commit service). `sprk_source` Engine = 5 is for events; a to-do written by the engine would need its own source marker: `src/solutions/SpaarkeCore/entities/sprk_todo/entity-schema.md` lists no source column (the `sprk_todosource` System/User/AI choice is on `sprk_event`). `[to verify]` against live metadata.
- **Docs:** spec FR-40 and project `CLAUDE.md` §7 name `notes/schema-fit-todo-rules.md`; this note is `notes/todo-rules-fit.md`. Pick one and fix the other. Design §4.2 / Appendix A need the corrections in §6. The POML's Grep hint (`Services/Events/`) points at the wrong folder: the generator is in `Services/Workspace/`.
- **Task 010's note** (`block-id-and-field-writes.md:75`) already records that `TodoGenerationService` reads events only and that `DecisionActionExecutors` writes `sprk_todo`, not events. Both agree with this note.
