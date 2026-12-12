# Review — Helios (HIPC) docketing logic, against the rules-engine-r1 design

> **Date**: 2026-12-07
> **Scope**: docketing *logic* of the earlier IP platform at `C:\code_files\helios ip platform\` (rule evaluation, dates, chaining, renewals, intake, volume, versioning). Record tables are covered by a separate review.
> **Compared with**: `design.md` v0.5.2 and `spec.md` of `spaarke-rules-engine-r1`.
> **Conventions**: statements without a marker are facts with evidence (file:line, attribute, count). `[Judgment]` marks an assessment. `[Counsel]` marks legal content (periods, grace terms, office practice): all of it is unverified and must not ship without counsel review.
> **Paths**: relative to `C:\code_files\helios ip platform\` unless absolute. "Rule data" means the decoded legacy rule tables (`tblRuleDefination`, `tblConditions`, `tblOutcomes`, `tblFieldMapping`; 3,415 rules, 3,355 active), the same tables the Helios in-house engine reads. Counts from rule data come from one script run over those tables on 2026-12-07.
> **Not read**: publish settings, `.pfx`, connection strings and `*.local.json`. Hard-coded credentials exist in source at the locations listed in §5.6; they were not copied.

---

## 1. Summary

1. **Helios contains a working in-house rule evaluator**, `HIPC.Platform\Services\Hipc.DocketEngine\`. `notes\legacy-ip-rules-inventory.md` says Helios "calls an external docket engine"; that is only the older half. The in-house engine reads the legacy rule tables directly and is the best available executable description of how the legacy rules were meant to run. It is also a catalogue of defects to avoid (§2.5).
2. **`hip_holiday` is not a calendar.** 452 rows with a name and one flag (`hip_advanceduedates`), no date, year or country column; all created on one day (2020-11-07); only 2 rows are flagged ("New Years Day", "Christmas Day"). Dates came from the Nager.Date library at run time, which design §6.4 rejects. Design §12 and FR-12 cannot use it as "a starting point for office calendars".
3. **Helios docket deadlines had no weekend or holiday roll, no time zone and no end-of-month rule.** The engine's only date arithmetic is `AddDays` / `AddMonths` (`Extensions\OutcomeExtensions.cs:53-60`). Roll existed only in the annuity payment schedule. Every legacy docket date is therefore an unrolled date, and the old-docket reconciliation diff (§8.4) will show a systematic "date differs" class.
4. **The legacy rules do chain, in three specific ways.** 284 active rules are triggered by a task; 255 task definitions take their dates from another task's Base Date (124), Due Date (120) or Completion Date (11). Due and final due always share one base (2,074 of 2,074), which supports the design's "every tier from the same anchor". The three chained shapes are recurring renewals, a follow-on after a missed date, and a follow-on dated from completion.
5. **There are zero "Close Task" outcomes.** Design §6.2 says the legacy set expresses closure as "Close Task" outcomes. In active rule data the count is 0, and the in-house engine throws on that type (`Engine\RuleEvaluator.cs:49-56`). Closure is an "Update Task" that sets Status or Completion Date on a task found by label text: 186 rules do this, 94 of them do nothing else.
6. **Misses are rules, and nothing ran them daily.** 107 rules test "Due Date < Today" and 105 outcomes set Status "Missed"; 109 rules carry the criterion "Execute Daily". The only nightly sweep (`NightlyDocketTaskSync\Program.cs`) is commented out and headed "DEPRECATED". A missed date was recorded only when something else touched the matter. `[Judgment]` FR-21 is necessary and has no Helios implementation to copy.
7. **Tasks never recorded which rule made them.** `Crm\ActivityCreator.cs:81-85` writes `hip_rulenumber = "0"`, and the "rules version" is the request date (`Engine\Version.cs:14-19`). No screen showed why a task existed. FR-14 and FR-27 have no legacy precedent and no legacy data to migrate.
8. **Task identity was text.** A task is "`yyyyMMdd` + label", found with `key.EndsWith(label)`. Changing an action date makes a new task instead of moving the old one. Seven one-off repair scripts for duplicates and broken keys exist in `PluginsUnitTests\Scripts\`. 131 (jurisdiction, type, label) combinations are created by more than one rule.
9. **Annuities were a separate calculator, not rules**, driven by `hip_country` columns. The export holds 269 jurisdictions (design says 295), 75 with a complete patent rule, last modified 2022. It holds no trademark, design, utility-model or override columns. The whole schedule was created up front; paying a term never created the next one.
10. **`CycleSchedule` as designed is too thin** for what the annuity columns carry: 14 parameter groups (§5.4), including accumulated-at-grant fees, blocks, window-open offset, end-of-month and "base date minus one day".
11. **Document code to Action is rule data, and it is large**: 749 active document-triggered rules, 788 distinct document code values, 618 outcomes that set an Action Date from a Document Date. This is a ready draft seed for the signal map (§9.0), all `[Counsel]`.
12. **Human review of machine results has a working precedent**: `hip_accepted` (No / Yes / Ignore), per-account auto-accept per IP type, and `hip_fieldreconciliation` (a held change with old value, new value and source). `[Judgment]` This is the most reusable idea in Helios for FR-17 and FR-24.
13. **Volume multipliers from fixtures**: one patent yields 21 actions and 49 tasks, and one embedded response holds more than 100 tasks. Writes were one Create per row in parallel. Evaluations were serialized per matter by Service Bus session.
14. **Comparison operators in the in-house engine are wrong** in at least five places (`Engine\Models\Operators.cs:36, 75, 90-91, 158, 166`). `[Judgment]` Its output cannot be used as an oracle for conversion tests without correcting these first.
15. **Reuse the data and the review pattern; do not reuse the mechanism.** Whole-matter fixpoint evaluation, text identity, status-driven triggers, inline HTTP in plugins, browser-driven scraping with one-time codes and swallowed errors are all recorded failure sources.

---

## 2. Architecture (question 1)

### 2.1 Three generations

| Generation | Evaluator | Called from | Evidence |
|---|---|---|---|
| 1 (2019) | External service "IDE" at a third-party host, client certificate | Classic workflows and custom workflow activities; a "Docket Event" record per change | `Documentation\HIPC Platform.docx`: Docket Action/Task created or updated → Docket Event → workflow "Update Docket from IDE" → activities `ActionUpdatedCreated` / `TaskUpdatedCreated` → IDE API Message → `UpdateCreateActionsTasks` |
| 2 | Same service, renamed "DARTS" (comment "20250407 LJM") | Create/update plugins calling HTTP inline | `HIPC.Platform\Core\Utilities\DARTSHelper.cs`; `TaskSpecialUpdatedCreatedRunner.cs` |
| 3 (2025) | In-house `Hipc.DocketEngine` reading the same rule tables through EF | Service Bus job per matter | `Services\EnterpriseAPI\Controllers\QueueController.cs`; `Enterprise.Jobs\DocketEngineJobHandler.cs` |

Generations 2 and 3 coexist in the code: task completion has two live paths (§4.2).

### 2.2 What "IDE" is

An external rules service that owned the rule database. Helios mirrored three things from it: dropdown reference data (`IdeVersionUpdater`), field mappings (`hip_crmidefieldmapping`, files in `HIPC.Platform\Entities\IDE Field Mappings\`), and "labels" (lists of application numbers the service watched, mirrored as `hip_idedataset`). The rules themselves were authored in a separate application against tables whose field names are Salesforce names (`tblFieldMapping.PlatformName = "sfdc"`, `FieldValue = "IPfolio__Action_Code__c"`).

### 2.3 Flow (generation 3)

```
 Matter / action / task saved in Dataverse
        │  plugin: DARTSHelper.SyncMatterWithDARTS
        │  (fires when any mapped field whose name contains "date" is present; no pre-image compare)
        ▼
 hip_integrationstatus = in progress ──► POST {api}/queue/job
        ▼
 Service Bus queue {type}-{env}-sbq   SessionId = matter id (one evaluation per matter at a time)
        ▼
 DocketEngineJobHandler
   1 load IDE field mappings (every run; cache commented out)
   2 read all accepted actions + tasks for the matter
   3 StateBuilder: matter fields + actions + tasks → one JSON "state"; the change → "events"
   4 POST DocketEngine  op=update, today=UtcNow, createHistorical flag
        ▼
 Hipc.DocketEngine
   a select active rules by jurisdiction + matter type + subtype (in-memory cache)
   b apply per-account rule toggles
   c sort rules (Action-triggered first)
   d loop: evaluate every rule against the state; apply outcomes to the state;
           repeat while the state hash changes, at most 10 passes
   e drop tasks due before today unless createHistorical
   f return the whole new state
        ▼
 ResponseParser → DocketActivityProcessor (skip rows whose MD5 is unchanged)
   ├─ new action/task  → ActivityCreator  (hip_accepted = No, or Yes if account auto-accept)
   ├─ changed field    → Reconciler       (hip_fieldreconciliation; applied at once if there was no old value)
   ├─ CustomRules.Trigger (per-customer rules in a SQL database; reminders as task rows)
   └─ request + response logged to hip_ideapimessage
        ▼
 hip_integrationstatus reset; push notification; retry while DeliveryCount < 5
```

Evidence: `Engine\RuleEngine.cs:30-58` (loop `while (returnStateHasChanges && numPasses < 10)`), `:49-52` (per-rule exception caught and logged only), `:87-123` (historical filter); `Data\Handlers\ProcessUpdateRequestHandler.cs`; `Enterprise.Jobs\DocketEngineJobHandler.cs:22` (sessions), `:286` (retry); `Enterprise.Jobs\Crm\ActivityCreator.cs`, `Reconciler.cs`; `Enterprise.Jobs\DocketEngine\StateBuilder.cs`, `ResponseParser.cs`.

### 2.4 Where rules came from, and their shape

Rule data, active rows only:

| Measure | Count |
|---|---|
| Rules | 3,355 active of 3,415 |
| Rule type | 2,372 "Task", 983 "Action" |
| Triggered by | Action 1,132; IPRight 1,123; Document 749; Task 228; IPRight+Action 64; IPRight+Task 56; other 3 |
| Trigger criterion | "Execute every time record is created or updated" 3,243; "Execute Daily" 109; "Execute once when all conditions match" 3 |
| Conditions per rule | 1 condition: 2,040; 2: 756; 3: 311; 4: 180; 5 or more: 66 (one rule has 22) |
| Condition format | 349 rules use OR; 215 use parentheses |
| Outcomes | 9,315: Update Task 6,024; New Task 2,264; New Action 928; Update IPRight 99; **Close Task 0** |
| New tasks per rule | exactly one: 2,262 rules; none: 1,093 rules |
| Jurisdiction scope | 625 distinct jurisdiction strings; a rule's scope is a comma list of country ids (one list of 119 countries is used by 46 rules); US alone has 703 rules |
| Matter type | Patent 1,339; Trademark 779; Patent+Design 476; Design 388; Utility model 227; Domain names 59 |

A rule is therefore "one trigger, a few conditions, at most one new task, plus field settings on that task or on other tasks". `[Judgment]` This is close to one `DeadlineFamily` tier set per rule, which is good news for conversion; the hard part is the 186 rules that reach into other tasks (§4).

### 2.5 The in-house engine: how it decides, and where it is wrong

- Conditions are evaluated against the matter, and against each action or task in turn (`Engine\RuleEvaluator.cs:21-39`).
- The condition-format parser is hand written, has no operator precedence and reads condition indices of one or two digits. The rule with 22 conditions fits; the 215 rules with parentheses depend on a parser with no precedence. A debug branch for one rule id is left in (`RuleEvaluator.cs:443`).
- A missing field is treated as null, not as an error.
- `Engine\Models\Operators.cs`: `GreaterThan` uses `<` for string and exact-date values (`:75`, `:90-91`); `LessThanOrEqualTo` uses `<` (`:158`, `:166`); `EqualTo "Historical"` also matches "Missed" (`:36`); `Between` and `NotBetween` are commented out (`:241-242`). Active rule data uses `LessThan` 163 times, `GreaterThanOrEqualTo` 73, `LessThanOrEqualTo` 14, `GreaterThan` 13.
- `IsRecurring` is inferred from the shape of the rule: two or more conditions on Status, or two or more on Procedure (`Engine\Models\Models.cs:17`). 139 active rules match (99 by Status).
- All active rules are loaded regardless of their Start and Stop dates (`Data\Handlers\LoadDataIntoMemoryRequestHandler.cs`). Rule 7 ("Application Filed - US") is active with Stop 2020-02-17.
- A matter with Filing Type "EP Validation" skips all rules (`Models.cs:276-286`). Kosovo is remapped XK → KS in code (`ProcessUpdateRequestHandler.cs:47-50`). Non-trademarks get "Relationship to Parent" = "Null" forced in, because "some DE rules require this property to exist" (`StateBuilder.cs:91-104`).
- The controller has no `[Authorize]` attribute (`Services\EnterpriseAPI\Controllers\DocketEngine.cs`); the queue controller has one.

`[Judgment]` Three properties of this architecture are the direct opposite of the design and explain most of the recorded failures: (a) the engine receives and returns the whole matter state, so every evaluation can alter any task; (b) it runs to a fixpoint, so order and the 10-pass cap affect the result; (c) errors in one rule are logged and skipped, so a partial result is stored as if complete.

### 2.6 Versioning and `IdeVersionUpdater`

`HIPC.Platform\IdeVersionUpdater\Program.cs` runs nightly. It reads the service version, creates a `hip_ideversion` record if that version is new, links previous and next, then upserts dropdown reference data: matter types, subtypes, relationship-to-parent, procedures and jurisdictions (`hip_country` by code). It deletes reference rows not modified in two days unless `hip_manualoverride` is set. It never reads or changes existing tasks. Its one unit test is empty. Detail in §8.

### 2.7 Triggers

| Trigger | Mechanism | Note |
|---|---|---|
| Matter created or updated | plugin → queue | "Changed" means a mapped date field is present and non-null in the merged target (`DARTSHelper.cs:1237-1292`); nearly any update qualifies |
| Action created or updated | plugin → queue | Identity check throws "Unable to modify Docket Action Subject or Date." (`DARTSHelper.cs:1577-1616`) |
| Task completed | two paths, see §4.2 | One path looks up triggers by task Subject text over HTTP |
| Official-office data changed | nightly label check (05:00) and scraper timer (23:00) | §6 |
| Document validated in Docket AI | plugin | §6 |
| Daily rules ("Execute Daily", 109 rules) | none running | nightly sweep deprecated |

---

## 3. Date and calendar logic (question 2)

### 3.1 What Helios did

| Topic | Docket rules (engine) | Annuity schedule | Evidence |
|---|---|---|---|
| Offsets | Days or months, forward or back, from one base field per outcome | Days, months, years; weeks declared but unhandled | `Extensions\OutcomeExtensions.cs:53-60`; `Core\Utilities\PaymentScheduleCalculator.cs:675-709` |
| Units in data | 7,707 forward outcomes (5,947 months, 1,760 days); 51 backward (28 months, 23 days); no years, no weeks | per-country unit columns | rule data |
| End of month | `DateTime.AddMonths` default (31 Jan + 1 month = 28/29 Feb); no rule-level control | optional flag: move to last day of the month (`DateTime.DaysInMonth`); set for 24 jurisdictions | same; `hip_country` export |
| Weekend / holiday roll | **none** | every due, final-due and first-payable date passes through `EnsureNonHolidayWeekday` (10 call sites, all in the calculator) | `Core\Utilities\Dates.cs:14-55` |
| Holiday source | n/a | Nager.Date public holidays, filtered to names flagged in `hip_holiday` | `Dates.cs`; `PluginsUnitTests\Scripts\Holidays.cs` |
| Original date kept | n/a | yes: `hip_originalduedate`, and a flag `AdvancedWeekendHoliday` | `Core\Models\PaymentRecord.cs:23-31` |
| Next cycle base | n/a | the unrolled original due date, so a roll does not drift into later cycles | `PaymentScheduleCalculator.cs` |
| Extensions | `Extendable` flag on the task (573 outcomes); extension is a status ("Extension Filed", 49 conditions) that triggers a follow-on rule | grace period column | rule data; `Core\Models\Constants.cs:888-895` |
| Final dates | Final Due Date is a second outcome on the same task from the same base (2,074 of 2,074 pairs); 2,081 final dates for 2,157 due dates | due + grace | rule data |
| Conditional base | Field "Priority Else Filing Date" (474 outcomes): use priority date if present, else filing date | base-date field per country with variants | `Models.cs` `Field.IsConditional` |
| Time zone | none: `DateTime.UtcNow.Date` for "today" in the engine, `DateTime.Now` in the calculator | none | `RuleEngine.cs:87-123`; calculator |
| Business days | none | none | — |
| Date parsing | `yyyyMMdd` and US `M/d/yyyy` only | — | `Parsing\DateParser.cs` |

Two defects in the roll that the design must not inherit: the holiday-name list is computed once for the original date and reused while stepping forward day by day (`Dates.cs:14-55`), so a second closure on a later day is tested against the wrong names; and only two holiday names are flagged at all, so in practice the roll skipped weekends, 1 January and 25 December and nothing else.

Rule text mentions the topics the engine could not compute: "grace" in 295 rules, "extension" in 192, "end of the month" in 7, "working day" in 6, "last day of" in 3. These lived in comments for the docketer to read.

### 3.2 Comparison with design §6.1 and §6.4

| Design element | Helios | Assessment |
|---|---|---|
| `roll(forward \| none, calendarId)` | No roll on docket dates | `[Judgment]` Design is strictly more capable. There is no legacy behaviour to match and no legacy calendar to seed. |
| Calendars as cited, bitemporal first-party data | Library call plus a name list | `[Judgment]` Confirms the §6.4 rejection of Nager.Date. `hip_holiday` gives at most a list of 452 holiday names. |
| NodaTime `LocalDate` at the office zone | UTC date and server local date mixed | `[Judgment]` NFR-05 has no precedent; a task due "today" in Tokyo was judged against UTC. |
| Every tier from the same anchor | True for due and final due in all 2,074 pairs | Supports the design. |
| 38 edge cases | No date tests exist for the calculator or `Dates.cs` | No golden cases to import. |

### 3.3 What Helios handled that the design should state explicitly

1. **Backward offsets** (51 outcomes; annuity window-open offsets of −3, −6 and −12 months). The edge-case set should include month arithmetic backwards across month end.
2. **"Else" base dates**: priority date, else filing date (474 outcomes). The design needs a declared way to say "first non-empty of these fields", or a `FieldDerivation` that produces the value. Silence here would turn 474 legacy outcomes into hand work.
3. **Base date minus one day** and **fixed-month base** (annuity base-date variants "Filing Date (-1 Day)", "Publication Date (-1 Day)", "Filing Date (March)"; `Core\Utilities\Helpers.cs:6943-6987`). `[Counsel]`
4. **End-of-month as a per-rule choice**, separate from the default clamp. 24 jurisdictions use it for annuities. `[Counsel]`
5. **Keeping both dates**: the computed date and the rolled date, with the reason for the difference. Helios kept this for annuities only.
6. **A "today" comparison inside rule conditions** (119 conditions; 107 on Due Date, 11 on term or expiry). In the design this belongs to the miss sweep and to `Watch`, not to rule conditions; the conversion must route them there.
7. **Extension as a state** that changes what comes next (49 conditions on "Extension Filed"). §4.4.

---

## 4. Chaining and closure (question 3)

### 4.1 What the rule data does

Chaining, by date base of the 2,264 new-task definitions:

| A task's dates come from | Count | Shape |
|---|---|---|
| An action date | 783 | plain: Action → task |
| A matter date (filing 509, issue 190, priority-else-filing 157, allowance 137, local filing 56, publication 48) | ~1,100 | plain: matter field → task |
| A document date | 111 | plain: document → task |
| **Another task's Base Date** | 124 | recurring: next cycle from the previous cycle |
| **Another task's Due Date** | 120 | follow-on after a missed or passed date |
| **Another task's Completion Date** | 11 | follow-on dated from the day the work was done |

Task-triggered rules: 284 (228 task only, 56 task or IPRight). All 284 have a condition on task Subject text; 276 have a condition on Status; 109 have a condition on Completion Date.

Status conditions on those 276 rules: `= Completed` 119; `≠ Closed - No Action Required` 107; `= Historical` 99; `= Extension Filed` 49.

Closure and other cross-task effects:

| Measure | Count |
|---|---|
| Rules that update a task they did not create | 186 (111 task-triggered, 56 document or matter-triggered, 19 action-triggered) |
| …that do nothing else | 94 |
| Other tasks touched per rule | one: 164; two: 5; four to six: 17 |
| What they set | Completion Date = base date: 140; Status "Missed": 105; Status "Completed": 122 (33 with a trailing space); Status "Closed - No Action Required": 23; Completion Date = today: 13 |
| Completion Date taken from a Document Date | 206 outcomes |

So in the legacy model: a later document or action completes earlier tasks by label, and stamps their completion date with the document date; a daily "today" rule marks a task missed and may open a follow-on; a completed, historical or extended task opens the next one.

### 4.2 What the Helios code does

- No Helios code closes sibling tasks. All closure arrives in the engine's returned state (`CloseOrOpenAssociatedRecordsFromFamily.cs` docket methods are empty stubs; matter-concluded cleanup does not touch docket tasks).
- Target tasks are found by `key.EndsWith(outcome.Label)` and, where several match, the one with the latest Base Date (`Engine\RuleEvaluator.cs:197-200, 298-302`). Five task labels are a suffix of another label.
- Task completion has two live paths. `TaskSpecialUpdatedCreatedRunner.cs` calls the engine inline from the plugin and decides whether to call it by matching the task's Subject text against a trigger table fetched over HTTP (`DARTSHelper.cs:1335, 1440-1473`). `TaskUpdatedCreatedRunner.cs` queues a job and contains a block marked "OLD UNREACHABLE CODE" (`:231`).
- **Completion Date and Status do not reach the engine on the job path**: the field mapping marks both `Ide2Crm` (`HIPC.Platform\Entities\IDE Field Mappings\hip_dockettask.txt`). The inline path sends the Status label but never the Completion Date (`DARTSHelper.cs:216-231`). The 109 rules conditioned on Completion Date and the 11 tasks dated from it therefore cannot have worked on the job path as shipped in source. (The deployed mapping table was not checked; treat as "in source".)
- No reopen or undo exists anywhere.
- Status values: Open, Completed, Missed, Historical, Closed – No Action Required, Extension Filed (`Core\Models\Constants.cs:888-895`; the constant for Historical is misnamed `CompletedNoActionRequired`).

### 4.3 Mapping onto the design

| Legacy behaviour | Count | Design construct | Fit |
|---|---|---|---|
| Later Action completes earlier tasks | 122 + 140 outcomes | Completion Action on the task block (FR-07), closure group `closedByAction` | Good. The completion date should default to the Action date, as the legacy data does (206 outcomes). |
| Task closed as not needed | 23 outcomes | Closure group `firstCompletes`, or a completion Action with a "no action required" result | Good. |
| One event closes four to six tasks | 17 rules | One Action completing several task blocks | Good, if a completion Action may name several blocks. State this. |
| Next renewal from previous cycle | 124 tasks, 139 recurring rules | `CycleSchedule` | Good, with the parameters in §5.4. |
| Follow-on after a miss | 120 tasks, 107 rules | Additional tier from the same anchor (the grace tier exists from the start), plus the miss sweep | Good and simpler: the design does not need the miss to *create* the grace task. `[Counsel]` on each grace period. |
| Follow-on dated from completion | 11 tasks | Completion Action whose date is the anchor of the next block (§8.8 on-Action) | Works only if the completing step is itself an Action with a date. A quick-close with no Action cannot anchor a new block. |
| Extension changes the path | 49 conditions | Not explicit in the design | **Gap**, see §4.4. |
| Task waits on a status that is not "closed" | 107 conditions (`≠ Closed - No Action Required`) | Miss sweep ignores closed tasks | Good. |

### 4.4 Behaviours the design cannot reproduce as written

1. **Extension as a first-class step.** Legacy: a status "Extension Filed" plus a rule that opens the extended task. The design has tiers and closure modes but no stated effect for "extension filed": does the current tier close, does the next tier become the working date, is a fee task raised. `[Judgment]` Model it as an Action ("Extension filed") that completes the current tier and promotes the next tier, and say so in §6.2 and FR-05.
2. **Completion that carries a date other than today.** Legacy stamps completion with the document date. FR-07 should state that an Action's own date becomes the completion date of what it closes.
3. **"Historical".** Legacy distinguishes "past at creation, never worked" from "missed". 99 rules treat Historical like Completed for the purpose of continuing a cycle. The design's "past due at cutover — verify" list (§8.4) is the right home, but `CycleSchedule` must continue past historical cycles without a human closing each one.
4. **Rules that reach across label text** where no shared anchor exists (56 document- or matter-triggered rules that complete tasks created by a different rule). Conversion has to infer the closure group from label pairs. This is inference, not translation, and every inferred group needs review. `[Counsel]`

`[Judgment]` None of these needs chaining in the engine. Each needs one sentence in the design so the conversion has a defined target.

### 4.5 How a docketer saw "why this task exists"

They did not. Evidence: `hip_rulenumber` is written as the literal `"0"` on the job path (`Enterprise.Jobs\Crm\ActivityCreator.cs:81-85`), as the rule-set number (for example "13.0") on the oldest path, and not at all on the inline path. A `hip_triggerrule` constant exists (`Enterprise.Jobs\Constants\DocketTask.cs:129`) and nothing sets it. The engine returns `Trigger_Rule` and `Completion_Rule` arrays (fixture in `PluginsUnitTests\Runners\CreateActionsTasksRunnerTests.cs:38`), but the task field mapping has seven fields and none is the trigger rule. The only related control is a trigger-name picker (`Custom Controls\HIPC Trigger Autocomplete\Autocomplete\index.ts:304-437`). The legal basis lived in the authoring database (`Notes`, `Reference`, `ReferenceLink` per rule) and never reached the docket.

---

## 5. Annuities and renewals (question 4)

### 5.1 Two unrelated mechanisms

| | Payment schedule calculator | Docket rules |
|---|---|---|
| Source | `hip_country` columns, read by `Core\Models\PaymentScheduleRule.cs:65-530` | 512 active rules whose name mentions renewal, annuity or maintenance fee (352 trademark, 98 design, 49 domain name, 10 patent) across 246 jurisdiction scopes |
| Output | annuity / renewal payment records | ordinary docket tasks ("Pay Renewal Fee") |
| Used when | account has the renewals service module | account does not; next renewal date = earliest accepted open task with subject like "%Pay Renewal Fee%" (`Enterprise.Jobs\Crm\ActivityCreator.cs:712-749`) |
| Recurrence | whole schedule up front | 120 of the 512 are recurring-shaped: completion or "Historical" opens the next |

`[Judgment]` Patent annuities lived in the calculator and trademark renewals lived in the docket rules. The design's single `CycleSchedule` type has to cover both shapes.

### 5.2 `hip_country` export, as found

`Solutions\Tables\Jurisdiction (hip_country).xlsx`: 59 columns; 269 rows with a country code (design §12 says 295); modified between 2022-07-18 and 2022-10-17.

- 75 rows hold a complete patent annuity rule; 79 say annuities are "not currently required"; 49 have a description and no rule.
- No trademark (`tmrnwl`), design (`dsgnrnwl`), utility-model, plant-variety or `_overrides` columns are in the export, although the code reads them.
- Base field: filing date 109, issue date 7, other 3. Pay stage: filed 104, granted 81, published 2.
- Recurrence: 12 months 69; 48 months 2; 60 and 120 months 1 each. Grace: 6 months 67; 12 months 3; 3 months 2; and two negative values.
- Window-open offset: −3 months 34; −6 months 23; −12 months 10.
- End-of-month: 24 (AD, AL, AN, AT, BE, BG, BY, CH, CO, DE, DK, EE, EP, ES, FI, FR, GR, IE, IS, IT, MX, NL, NO, SE). Accumulated at grant: 12 (AR, CN, CZ, ES, GB, ID, IL, IN, MX, PL, SG, VE). Blocks: 1 (MX, 5 years).
- Data defects: FR window-open = +12; RU grace = −6 with open = +6; VE grace = −3 with open = +3; junk text in `hip_renewalpaymenturlformat`.

All of this is `[Counsel]`. It is four years old and has visible errors.

### 5.3 Algorithm

`Core\Utilities\PaymentScheduleCalculator.cs`:

1. Base date from the matter (`hip_annuitybasedate`, `hip_designrenewalbasedate`, `hip_renewalbasedate`), chosen by the country's base-date field.
2. First instance = base + first offset; then repeat by the recurrence until the maximum term or a fixed count. **The whole schedule is created at once.**
3. Each cycle: due date; final due date = due + grace; first payable date = due + window-open offset; optional move to end of month; then weekend/holiday roll on all three.
4. The next cycle is computed from the unrolled due date.
5. Trademarks: all past terms before now, plus one future term (`:142-200`).
6. Accumulated fees: four modes (to issue date, issue date only, by terms, year before issue) with an offset and a term count; status "Pay with Issue".
7. Service start date: earlier terms become "Payment by another channel".
8. EP parent paid terms are carried to child matters; a WO parent's rule is used for Madrid- or Hague-style children (`UpsertPaymentScheduleRunner.cs:1157-1331`).
9. Maximum term (`Core\Utilities\Helpers.cs:5702-5953`): default filing + 20 years; WO filing + 3 years 6 months; US provisional + 1 year; continuation / CIP / divisional from priority + 20 years; adjustments for PTA, PTE and terminal disclaimer.

Upsert behaviour: matches existing rows by pay term; skips inactive terms; deletes later terms after a "Do Not Pay" instruction (`UpsertAnnuityScheduleRunner.cs:668-740`); deletes future rows when the matter is concluded (`MatterConludedCleanup.cs:49-76`). Recalculation is triggered by workflows on a list of matter fields. **Paying a term does not create the next one.** An older design that did ("Patent Updated – Create Annuity Record on Next Annuity Pay Date") is active in the 1936/1943 solutions, marked deprecated from 2113 and absent in 2244.

Defects: the responsibility check is inverted between the two runners (`UpsertAnnuityScheduleRunner.cs:83` against `UpsertPaymentScheduleRunner.cs:131`); two unbounded `while` loops (`PaymentScheduleCalculator.cs:108, :147`) never end with a weeks unit or a zero recurrence; server-local `DateTime.Now`; no tests for the calculator. The Anaqua sync job has a hard-coded skip of terms due on or after 2026-02-01 (`PatentAnnuitiesSync.cs:282-295`).

### 5.4 Can `CycleSchedule` plus completion Actions reproduce it?

`[Judgment]` Yes for the dates; not as currently specified, and the design should change one decision.

**Projection.** The design says "materialized one cycle ahead", advanced by a completion Action. Helios moved *away* from next-on-payment to whole-schedule-up-front. The reasons visible in the code: clients need the full fee forecast; the service start date and "Do Not Pay" act on future terms; EP child matters inherit paid terms. A one-cycle-ahead docket is fine for *tasks*, but the *schedule* must be computable in full, on demand, without storing rows. Design §8.8 already has "projected"; say plainly that `CycleSchedule` exposes the full projected series (read-only, computed) and materializes only the next cycle as a task.

**Parameters `CycleSchedule` must carry** (each observed in `PaymentScheduleRule.cs` or the export):

| # | Parameter | Helios evidence |
|---|---|---|
| 1 | Base-date field, with "first non-empty of" and "minus one day" and "fixed month/day" variants | base-date labels, `Helpers.cs:6943-6987` |
| 2 | First instance offset and unit | first instance + unit columns |
| 3 | Number of the first term (cycle numbering does not always start at 1) | first pay term |
| 4 | Recurrence interval and unit | 12, 48, 60, 120 months |
| 5 | Stop: fixed count, or maximum-term date field | recurrences count; `hip_maximumterm` |
| 6 | Grace length, and whether grace is a second tier | grace columns |
| 7 | Window-open offset (earliest payable date) | first pay date columns |
| 8 | End-of-month flag | 24 jurisdictions |
| 9 | Roll calendar; keep unrolled date; next cycle from the unrolled date | `hip_originalduedate` |
| 10 | Start condition by stage (filed / published / granted / registered) | pay stage |
| 11 | Accumulated-at-grant: mode (four), due offset, term count | 12 jurisdictions |
| 12 | Blocks (several terms payable together) | MX |
| 13 | Dependence of the fee, not the date, on claims / designated states / classes | dependency flags (fee amount is out of scope; record the flag so the task can say so) |
| 14 | Inheritance from a parent office (EP, WO) and "paid by another channel" before a service start date | `UpsertPaymentScheduleRunner.cs:1157-1331` |

Irregular series must also be possible: US maintenance fees are three fixed instances (42 months, then 48-month steps, count 3) and can be expressed with items 2, 4 and 5. `[Counsel]`

**Edge cases Helios handled**: roll does not drift; end-of-month; accumulated back fees at grant; terms before service start; "Do Not Pay" removes later terms; concluded matter removes future terms; maximum-term changes (PTA, PTE, terminal disclaimer) recompute the tail. **Not handled**: time zone; weeks; any test.

---

## 6. Intake (question 5)

### 6.1 Sources

| Source | Mechanism | Evidence | Reuse |
|---|---|---|---|
| External service labels | Matter create subscribes its application number (`labels_add`); nightly job (05:00) calls `labels_check` per label and runs a workflow per changed number | `Core\Utilities\Helpers.cs:3834-4040`; `LabelBatchJob.cs`; `CrmService.cs:362-379` | Concept only: "watch list per office" |
| USPTO Open Data Portal API | Application data and document list; nightly timer (23:00) compares `applicationStatusDate` | `HIPC.Platform\Data\Scrapers\USPTO\` | **Yes**: the mapping of each `documentBag` item to an event {document code, official date, description} (`UsptoWebApp\Helpers\IdeResponseHelper.cs`); allowance date from event code `T1GR` (`:91`) `[Counsel]` |
| USPTO Patent Center | Browser automation with an emailed one-time code | `DataScrapingFunction.cs:33, 100-590` | **No** |
| TSDR, EPO OPS, WIPO PatentScope / BrandDB / Hague, TMview, DesignView, Google Patents | API or browser automation | same folder | List of sources only |
| Docket AI | External app in an iframe; a human validates extraction; plugin acts only on validated records; reads a document date and up to five **form numbers**; creates accepted actions flagged `hip_docketaicreated` | `Web\js\hip_docketai.js:15`; `DocketAiDocumentCreatedUpdatedDeleted.cs` | Pattern: form number → Action, human-validated |
| Email | none | — | — |

### 6.2 Document codes: the seed is in the rule data

The mapping from document code to Action is not in Helios code. It is the document-triggered rules: 749 active rules with a Document Code condition, 788 distinct code values, 843 conditions in total; 618 outcomes set a new Action's date from the Document Date; 206 outcomes set a task's Completion Date from the Document Date; 60 conditions also test the document Description. Sample codes: `NOA`, `ABN`, `RCEX`, `ACPA`, `N/AP`, `TRACK1.GRANT`, `1506A`, and free-text values such as "Filing Receipt Trademark Application". `RulesEngineService.GetActionByDocumentCodeAsync` (`Core\Services\RulesEngineService.cs:26-53`) is the only lookup, used by Docket AI. The `hip_documentcode` reference upserts are commented out.

`[Judgment]` For design §9.0 this gives a draft signal map of roughly 750 rows (code, optional description match, jurisdiction scope, resulting Action type, and which tasks it completes) without any new legal research. All rows are `[Counsel]`. Free-text "codes" show that the code field was also used for document titles; the signal map needs a normalized code and a separate title match.

### 6.3 Lessons for the AI signal interpreter (§9.0a)

1. Helios used no confidence value. The gate was a human status ("validated") before anything was written (`DocketAiDocumentCreatedUpdatedDeleted.cs`, status 591930004). The design's review step has a working precedent.
2. The interpreter's output was a **form number and a date**, not a deadline. The rules did the rest. This matches §9.0a: the model identifies the signal; the deterministic engine computes.
3. An unmatched code was logged and skipped (`:181`). The design's unmapped list is the correction; make "no silent skip" an acceptance criterion.
4. Only the last of several extracted items triggered the engine (`:168-173`). Several signals in one document must each produce an Action.
5. The date format was fixed (`dd.MM.yyyy`). Date parsing of extracted text needs an explicit locale, and a failed parse must stop, not default.

### 6.4 Identity and review at intake

- Actions and tasks are identified by "date + subject". A corrected action date creates a new record; the old one stays.
- Machine-created rows arrive with `hip_accepted` = No unless the account setting `{matter type}docketautoaccept` is on; Ignore is a third value.
- Field changes on existing rows become `hip_fieldreconciliation` records; the value is applied at once only if there was no previous value. Status changes are accepted automatically (`FieldReconciliationUpdatedCreatedRunner.cs:292-320`). The "skip" test in `Reconciler.cs:65-66` is always true, and the create is fire-and-forget (`:124`).

### 6.5 Failure modes on record

Five retries with no delay and then a null dereference (`Helios.D365\Services\Services\IdeService.cs:129-158, 312-326`); exceptions swallowed in the nightly label job (`Core.Nightly\Utilities\IdeService.cs:132, 172`); a 12-hour time format in a timestamp (`LabelBatchJob.cs:170-179`); "Don't rethrow - we don't want to break DARTS processing" (`DARTSHelper.cs:1207-1211`); warnings written from the wrong list (`DARTSHelper.cs:297-322`); TLS validation disabled (`IdeLabelsProcess\Program.cs`); scraper retry only on HTTP 429, three times, two seconds apart.

### 6.6 Credentials in source (locations only, not read into this report)

`Helios.D365\Services\Services\IdeService.cs:86-94`; `LabelService.cs:84-92`; `Functions.cs:1161`; `PctLabelRepair\Program.cs:38-39`; `Webjobs\AqsAnnuityRenewalSync\Program.cs:27-40`; `Services\Hipc.DocketEngine\Biblio\Uspto\UsptoClient.cs:27`. `[Judgment]` Treat these as exposed; nothing from these files should be copied.

---

## 7. Volume and performance (question 6)

| Fact | Evidence | Implication for §15.1 and §8.4 |
|---|---|---|
| One patent: 21 actions and 49 tasks expected; an embedded response has more than 100 tasks | `PluginsUnitTests\Runners\UpdateCreateActionsTasksRunnerTests.cs:21-22` | The reference firm (138,000 assets, about 220,000 tasks) assumes about 1.6 tasks per asset. Helios kept completed and historical tasks: 49 per patent is a lifetime count. State which the 220,000 is (open tasks), and size history separately: 138,000 × 20 to 50 = 2.8 to 6.9 million rows if history is migrated. `[Judgment]` |
| A US matter evaluates up to 703 rules per pass, up to 10 passes | rule data; `RuleEngine.cs:30-58` | The design's single-pass evaluation by anchor removes this multiplier; no Helios timing exists to compare. |
| Rules loaded into memory at start, with a stopwatch log; manual refresh endpoint | `LoadDataIntoMemoryRequestHandler.cs` | Supports an in-memory compiled rule set per release; the refresh must be tied to the release, not manual. |
| Writes: one Create per row, in parallel at the recommended degree, plugins bypassed; the oldest path used `CreateMultipleRequest` | `Enterprise.Jobs\Extensions\CrmServiceExtensions.cs:37-130`; `UpdateCreateActionsTasksRunner.cs:399-406` | M3 should measure both single-create-parallel and CreateMultiple; Helios gives no numbers. |
| One evaluation per matter at a time (Service Bus session = matter id) | `DocketEngineJobHandler.cs:22`; `QueueController.cs` | Keep per-asset serialization in the design; the volume test should include a burst of events on one asset. |
| Duplicate suppression window: message id seeded per 10 seconds; queue duplicate detection 20 seconds | `QueueController.cs` | A burst of saves on one matter produced repeated evaluations; the design needs idempotent task identity instead of time windows. |
| Every evaluation re-reads all actions and tasks of the matter and the field mappings | `DocketEngineJobHandler.cs`; `FieldMappings.cs` | Read cost grew with matter age; the design's per-Action evaluation avoids it. |
| A commented-out wait loop (50 × 200 ms) for "committed" records | `DocketEngineJobHandler.cs:301-381` | Read-after-write timing was a problem; the volume test should check for it. |
| Migration script slept 30 seconds per patent (commented) | `PluginsUnitTests\Scripts\MigrateAutoDocketingMatters.cs` | Bulk docket build was never solved in Helios. 138,000 assets at 30 s is 48 days. The §8.4 build needs its own bulk path. |
| No concurrency settings in `host.json` | `Enterprise.Jobs\host.json` | Throughput was whatever the host defaulted to; no tuned baseline exists. |
| Request and response stored for every evaluation in `hip_ideapimessage` | `ApiMessageLog` | Useful audit; at 100+ tasks per response this is a large table. Store a hash and the inputs, not the full state. `[Judgment]` |

For the docket build (§8.4), Helios had four controls worth keeping: a per-account cut-off date; a `createHistorical` flag; status "Historical" for tasks already past at creation (`Extensions\DictionaryExtensions.cs:139-173`, `Crm\ActivityCreator.cs:127-260`); and per-account auto-accept. The engine also dropped past-due tasks entirely when `createHistorical` was false, which hides exactly the items the design wants on the "verify" list.

---

## 8. Versioning, audit, recalculation (question 7)

| Topic | Helios | Evidence |
|---|---|---|
| Rule versions in the authoring database | Per rule: `releaseVersion` (values 9.0 to 25; 512 active rules have none), `versionNumber`, `versionNotes`, `releaseNote`, `ModifiedOn`, `ModifiedBy`; dated table copies exist (2019-11 to 2022-04) | rule data |
| Effective dates | `Start` and `Stop` per rule, ignored by the in-house engine | `LoadDataIntoMemoryRequestHandler.cs` |
| Version on the task | `hip_rulesversion`, `hip_engineversion`, `hip_rulesupdate`, `hip_engineupdate` written from the response; in-house values are engine "20241121", API "0.1", rules = today's date | `Crm\ActivityCreator.cs:81-85`; `Engine\Version.cs:14-19` |
| Rule id on the task | `"0"` | same |
| Version record | `hip_ideversion`, one per service version, linked previous/next | `IdeVersionUpdater\Program.cs` |
| Effect of a new version | Dropdown reference data refreshed; reference rows unseen for two days deleted; no task touched; notification email commented out | same |
| Recalculation | None as such. A changed rule takes effect the next time a matter is evaluated for any reason; differences then arrive as field-reconciliation records | `Reconciler.cs` |
| Impact preview | None | — |
| Audit of an evaluation | Full request and response in `hip_ideapimessage` | `ApiMessageLog` |
| Per-customer switches | Rule toggles: most specific wins (jurisdiction + type + subtype → jurisdiction + type → jurisdiction → rule), plus environment, account, jurisdiction and rule kill switches | `Data\Handlers\RuleToggleEvaluator.cs`; migration `20250408103926_RuleToggles.cs`; tests `RuleToggleEvaluatorTests.cs` |
| Static validation of rules | Condition count matches the format; Action rules need an Action Type condition; Task rules need a Subject condition; trailing-space and unicode warnings; export to a spreadsheet | `Data\Handlers\RuleValidator.cs` |
| Per-customer rules | A separate SQL database, matched on matter type, jurisdiction and **subject text**; reminders are ordinary task rows | `Reminders\CustomRules.cs` |

`[Judgment]` FR-14, FR-24 and FR-27 are entirely new capability. Two consequences: (a) migrated legacy tasks cannot be stamped with a rule; they need an explicit "origin: legacy, rule unknown" stamp; (b) a firm arriving from Helios has never seen a recalculation, so the first rule release after cutover is the first time their dates move under them. The held-change pattern (field reconciliation) is the gentlest way to deliver that.

Rule data quality that the validator did not catch: "Completed " with a trailing space in 33 outcomes; "True" and "TRUE"; 512 rules with no release version.

---

## 9. Reuse and avoid (question 8)

### 9.1 Reuse as draft seed (everything `[Counsel]` until reviewed)

| Item | Evidence | Use |
|---|---|---|
| Document-triggered rules as signal-map rows | 749 rules, 788 codes | §9.0 seed |
| USPTO ODP document list → event mapping; `T1GR` | `IdeResponseHelper.cs` | §9.0 adapter draft |
| `hip_country` patent annuity rows | 75 complete rules | `CycleSchedule` drafts for patents, after fixing FR, RU, VE |
| Legacy renewal rules | 512 rules, 352 trademark | `CycleSchedule` drafts for trademarks and designs (the export has none) |
| Annuity parameter list | `PaymentScheduleRule.cs:65-530` | `CycleSchedule` schema (§5.4) |
| Field-reconciliation pattern | `Reconciler.cs`; `hip_fieldreconciliation` | FR-17, FR-24 held changes |
| Accept / ignore and auto-accept per account per IP type | `ActivityCreator.cs` | review of machine-created tasks |
| Cut-off date, create-historical, status Historical | `ActivityCreator.cs:127-260` | §8.4 docket build |
| Toggle hierarchy and its seven-row test table | `RuleToggleEvaluator.cs`; tests `:165-171` | FR-26 |
| Validator checks | `RuleValidator.cs` | FR-08 static checks |
| Postman collection (15 requests) and embedded responses | `DocketEngineTests.postman_collection.json`; `PctLabelRepair\PluginTestHelper.cs:100-660` | conversion fixtures: inputs and expected task names, not expected dates |
| WO 24/30/31/34-month fields | `FilingDeadlines.cs:55-110` | `FieldDerivation` examples |
| Maximum-term logic | `Helpers.cs:5702-5953` | `FieldDerivation` / `Watch` draft |
| "Priority Else Filing Date" | 474 outcomes | anchor selection |

### 9.2 Avoid

| Item | Evidence | Why |
|---|---|---|
| Whole-state fixpoint evaluation | `RuleEngine.cs:30-58` | order-dependent, capped, any rule can change any task |
| Text identity of tasks | `EndsWith(label)`; seven repair scripts; 131 shared labels | duplicates and lost updates |
| Triggers on subject text and status | 284 rules; `DARTSHelper.cs:1440-1473` | renaming a task breaks the chain |
| Errors logged and skipped | `RuleEngine.cs:49-52`; §6.5 | partial dockets stored as complete |
| Missing field treated as null | `RuleEvaluator.cs` | a missing date silently fails a condition |
| Inline HTTP from plugins | `TaskSpecialUpdatedCreatedRunner.cs` | also against ADR-002 |
| Holiday library | `Dates.cs` | uncited; §6.4 |
| Version stamps that are not versions | `Version.cs:14-19` | no audit value |
| Rules in two places (rule tables and a per-customer SQL database) | `CustomRules.cs` | no single owner |
| Reminders as task rows | `CustomRules.cs` | confirms FR-22 |
| Browser automation with one-time codes | `DataScrapingFunction.cs` | fragile; terms-of-use exposure |
| Tests against a live environment | `PluginsUnitTests\Runners\*` connect to a DEV organisation; only `RuleToggleEvaluatorTests.cs` is pure | no regression safety |
| Hard-coded special cases (EP Validation skip, XK → KS, rule 4159, forced "Null") | §2.5 | each is an undocumented rule; convert them to explicit rules or drop them |
| Engine output as an oracle | `Operators.cs` defects | wrong comparisons |

---

## 10. Recommended changes to design.md and spec.md

Section and FR numbers follow design v0.5.2 and the current spec. Each change is `[Judgment]`.

| # | Where | Change |
|---|---|---|
| R1 | design §12, item on `hip_holiday`; spec FR-12 | Replace "`hip_holiday` (451 rows) is a starting point for office calendars" with: "`hip_holiday` holds 452 holiday names and one flag; it has no dates and is not a calendar seed. Office calendars are built from office publications only." |
| R2 | design §12, item on `hip_country` | Replace "295 rows" with "269 jurisdictions, 75 with a complete patent annuity rule, last modified 2022; no trademark, design or utility-model renewal columns in the export". Add: "Trademark and design renewal drafts come from the legacy renewal rules (512), not from `hip_country`." |
| R3 | design §6.2 | Delete the sentence that the legacy set expresses closure as "Close Task" outcomes. Replace with: "The legacy set has no Close Task outcomes. Closure is an Update Task that sets Status or Completion Date on a task found by label (186 rules). Conversion infers closure groups from these; every inferred group is reviewed." |
| R4 | design §6.2; spec FR-05, FR-07 | Add: "An Action that completes a block sets the completion date to the Action's date, not the entry date." Add: "One Action may complete several blocks." Add an explicit extension step: "An 'extension filed' Action completes the current tier and makes the next tier the working date." |
| R5 | design §6.1; spec FR-02 | Add anchor selection "first non-empty of an ordered field list" (legacy "Priority Else Filing Date", 474 outcomes). Add backward offsets and "anchor minus one day" to the edge-case set. State that the result carries both the computed date and the rolled date with the reason. |
| R6 | design §6.5 (`CycleSchedule`); spec FR-04 | Add the 14 parameters of §5.4. Add: "`CycleSchedule` exposes the full projected series as a computed, read-only list; only the next cycle is materialized as a task. Each cycle is computed from the unrolled date of the previous cycle." Add: "A cycle that is historical at build time does not block the next cycle." |
| R7 | design §8.3; spec FR-21 | Add: "Legacy 'today' conditions (119) and 'Execute Daily' rules (109) convert to the miss sweep or to `Watch`, never to rule conditions." Add a note that Helios had no running sweep, so migrated dockets contain open tasks that are past due and unmarked. |
| R8 | design §8.4; spec FR-25 | Add a per-firm cut-off date and auto-accept setting per IP type. Add diff classes: "no roll in legacy" (expected, bulk-acknowledgeable), "duplicate legacy task", "legacy task unaccepted", "legacy status Historical". Add: "Past-due items are listed, never dropped." Add a bulk build path with a stated throughput target. |
| R9 | design §7.3; spec FR-14, FR-27 | Add: "Migrated tasks carry origin = legacy and no rule stamp; they are never shown as rule-derived." Add an acceptance test: a task created by the engine without a rule key, rule version, release and content hash fails the write. |
| R10 | design §8.2; spec FR-17, FR-24 | Adopt held changes: when recalculation would alter a task a person has edited or accepted, write a pending change (old value, new value, source release) for acceptance instead of overwriting. Changes to untouched tasks apply directly. |
| R11 | design §9.0; spec FR-29 | Name the seed: "legacy document-triggered rules (749; 788 codes)". Require a normalized code plus a separate title match. Exclude browser automation and one-time-code sign-in as intake methods. |
| R12 | design §9.0a; spec FR-33 | Add acceptance criteria: several signals in one document each yield an Action; an unmatched signal goes to the unmapped list and is counted; a date that fails to parse stops the item; the interpreter outputs signal and date only. |
| R13 | spec FR-08 | Add static checks: no condition on task subject or status text; no trigger on a task label; every tier has an anchor; literal values are trimmed and case-normalized; effective dates are enforced. |
| R14 | spec FR-26 | Adopt the toggle precedence order (most specific wins) and its test table as the starting acceptance test. |
| R15 | design §15.1 | State that 220,000 is open tasks. Add a history scenario at 20 to 50 tasks per asset. Add M-cases: burst of events on one asset; read-after-write; CreateMultiple against parallel single creates. |
| R16 | spec NFR-05 | Add: "Legacy dates were judged against UTC or server time; the reconciliation diff may show one-day differences near midnight for non-UTC offices." |
| R17 | `notes\legacy-ip-rules-inventory.md` | Correct "Helios holds no evaluator" to: "Helios holds an in-house evaluator (`Hipc.DocketEngine`) over the same rule tables." |
| R18 | design §12 | Add a line: "Helios's engine output is not an oracle; its comparison operators are known to be wrong." |

---

## 11. Phase 0 spikes: informed, sharpened, unnecessary

| Spike / test | Effect | Why |
|---|---|---|
| Volume test (§15.1 M1–M9) | **Sharpened** | Real multipliers (49 tasks and 21 actions per patent; 100+ in one response), write pattern, per-asset serialization, burst case (R15). |
| Calendar seed assessment | **Unnecessary for Helios data** | `hip_holiday` has no dates (R1). Effort moves to sourcing office publications. |
| Date edge-case set (38 cases) | **Sharpened** | Add backward offsets, anchor minus one day, first-non-empty anchor, per-rule end-of-month, next cycle from unrolled date (R5, R6). No legacy golden cases exist. |
| Legacy rule conversion spike | **Informed and narrowed** | 2,262 rules create exactly one task with due and final due from one base: mechanical. The work concentrates in 186 cross-task rules, 284 task-triggered rules and 119 "today" conditions (about 10 to 15 percent of rules). Size the spike on those. |
| Closure-group inference | **New, needed** | No Close Task rows; groups must be inferred from label pairs (R3). Try it on the 17 rules that touch four to six tasks first. |
| `CycleSchedule` schema spike | **Sharpened** | 14 parameters; test with US (irregular), EP (end of month, parent inheritance), CN/GB (accumulated), MX (blocks). `[Counsel]` |
| Signal-map seed | **Informed** | 749 draft rows available; spike becomes a normalization and review exercise, not a research exercise (R11). |
| AI signal interpreter | **Informed** | Precedent for human-validated form-number extraction; five concrete failure cases to test (R12). |
| Docket build / reconciliation | **Sharpened** | Expect a systematic no-roll diff class, duplicates, unaccepted rows, Historical status, and no rule stamps (R8, R9). |
| "Can we replay Helios outputs as expected results?" | **Unnecessary / do not do** | Operator defects and swallowed errors (R18). Use fixture inputs and task names only. |

---

## 12. Risks

1. **Legal content age and quality.** Annuity data is from 2022 with visible errors; rule data has dated copies to 2022-04 and 512 rules with no release version. Everything is `[Counsel]`. Risk: draft seeds are mistaken for reviewed rules. Mitigation: a "draft, unreviewed" state that cannot be released (FR-08 gate).
2. **Inference in conversion.** Closure groups, extension paths and "today" rules are inferred, not translated. Risk: a closure that silently never fires, leaving tasks open, or one that fires wrongly and closes a live deadline. The second is the dangerous one; inferred closures should default to "confirm" mode until reviewed.
3. **Systematic date differences at cutover.** No roll, UTC "today" and month-end defaults mean thousands of small differences. Risk: reviewers stop reading the diff. Mitigation: classify and bulk-acknowledge expected classes (R8).
4. **Legacy dockets are dirtier than the design assumes.** Duplicates, unaccepted rows, unmarked misses and text keys are evidenced by seven repair scripts. Risk: the build treats legacy rows as truth.
5. **Completion data may be missing in legacy records.** Completion Date did not flow to the engine on the job path; chained follow-ons may never have been created. Risk: a migrated docket lacks follow-on tasks that the new rules would create, producing a large "new task" class at build.
6. **`CycleSchedule` scope growth.** Fourteen parameters, parent inheritance and accumulated fees are a small product in themselves. Risk: underestimating Phase 1. Mitigation: ship dates first; treat fee dependence (item 13) as a label only.
7. **Rule scoping.** Legacy rules are scoped by lists of up to 119 countries and by treaty groups. Risk: the new rule key design assumes one jurisdiction per rule and multiplies 3,355 rules many times over.
8. **Document "codes" are not clean codes.** Free-text titles appear among 788 values. Risk: a signal map keyed on dirty strings.
9. **Exposed credentials in the Helios tree** (§6.6). Risk: copying a file wholesale into the new repository. Nothing from those files should be imported.
10. **Unverified in this review**: the deployed IDE field-mapping table (direction of Completion Date and Status in data, as opposed to source); the content of the external service's own evaluator (not in the tree); plugin step registrations (not in the repository); and whether `Start`/`Stop` were enforced by the external service. Findings that depend on these are marked "in source".
