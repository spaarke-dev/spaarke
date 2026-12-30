# Rule schema v1 — rationale, decisions and open gaps

> Task 001, 2026-12-08. Status: **draft**. Schemas: `content/docketing/schema/*.schema.json` (JSON Schema draft 2020-12, `$id` base `https://schemas.spaarke.com/docketing/1.0/`). Examples: `content/docketing/schema/examples/` with `manifest.json`. Task 005 records the decision on each open gap (§8) in this file.
>
> Conventions: `[Counsel]` marks legal content this note treats as data and does not assert to be correct. `[to verify]` marks something not checked here. Every example is "draft — not counsel-verified"; values derived from the legacy or Helios data stay draft until verified.

## 1. What v1 covers

| File | Validates | Key parts |
|---|---|---|
| `rule.schema.json` | one rule (`rules/{JUR}/{AREA}/*.json`, `drafts/**`) | header, match, hit policy, slot, the five rule types, members, closure groups, Watch, CycleSchedule, outcomes, sources; **also holds every shared `$defs`** |
| `catalog.schema.json` | Action and Task type catalogs | Action kinds (incl. milestone with `recordsFact`), declared facts, Task completion outcomes and completion Actions (FR-07), IP reference codes |
| `signal-map.schema.json` | signal → Action type maps | precedence tier, match mode (exact / prefix / phrase; no regex), base-date rule, facts to extract, max trust, fixtures |
| `calendar.schema.json` | office calendars | IANA time zone, coverage, weekend days, bitemporal closed days, union calendars, notification fictions |
| `parameters.schema.json` | dated per-office parameters and reminder sets | typed values per office with effective windows; reminder templates |

The other four schemas `$ref` into `rule.schema.json#/$defs/...`. A loader must register all five by `$id` before validating any of them.

## 2. Design decisions

1. **Closed everywhere.** Every object schema has `additionalProperties: false` (checked mechanically, §6). There is no expression language: no string is ever evaluated. Tests are unary (`in`, `notIn`, `bool`, `range`, `isNull`) over a declared fact path.
2. **Discriminated unions.** Formula steps use `op`, tests use `test`, outcomes use `type`, date references use `kind`. Each discriminator value has its own `required` and an allow-list of property names (`propertyNames: {enum}`), so a step cannot carry a field from another operator. This shape maps directly onto System.Text.Json polymorphism (`[JsonPolymorphic]` with a type discriminator) for task 101.
3. **Flat steps, depth ≤ 5.** Every step is a flat object of scalars. Counting the root object as level 1 and every object or array as a level, no valid rule instance nests deeper than 5 (`rule` → `members` → member → `formula` → step). The checker measures this on the schema and on every example. Reason: design §6.1, Azure OpenAI strict structured output (see SV-13 for the caveat).
4. **One canonical spelling.** For stable content hashes (task 101, JCS-style canonicalisation):
   - no `default` anywhere: an absent field never means a value;
   - optional booleans that switch something on are `const: true` flags (`terminal`, `inferred`, `reviewed`, `provisional`, `inheritPaidTermsFromParent`, …), so `false` has exactly one spelling (absent);
   - periods are unsigned and match `^P(?:[1-9][0-9]{0,2}Y(?:(?:[1-9]|1[01])M)?|(?:[1-9]|1[01])M|[1-9][0-9]{0,3}D)$`: years with an optional 1–11 months, or 1–11 months, or days. No weeks, no zero, no mixing months with days, and 12 months is `P1Y`. A month-based period is applied as one addition of 12·Y + M months (so `P1Y6M` = 18 months, one end-of-month clamp);
   - direction is the operator (`plus` / `minus`, `sign` on bounded operators), never a negative period.
5. **Dates as patterns, not `format`.** In draft 2020-12 `format` is an annotation by default; dates (`yyyy-mm-dd`) and instants (UTC, `Z`, second precision) are patterns so every validator enforces them.
6. **Identity is by code.** Action type, Task type, parameter, fiction, slot, rule key, closure group and member key are codes with patterns that exclude spaces. Labels exist only in catalogs and as display text. A test value is a `codeValue` (no spaces) or an integer, so a label cannot be written where a code is expected (see `rule.invalid.label-in-test-value.json`).
7. **Assurance.** `assurance` is required on every content file: `migrated-draft` requires `migratedFrom` (legacy rule ids), `helios-draft` requires `heliosFrom` (`table:key`), `authored-draft` requires at least one source. `verified` is absent from the enum (owner directive; adding it later is a schema change gated on the counsel workflow). `authored-draft` is new (SV-10).
7a. **Stage (task 606b).** `stage` is an optional closed set (`FILING`, `PROSECUTION`, `GRANT`, `MAINTENANCE`, `APPEALS`, `FORMALITIES`, the legacy classification) on the rule document, for browsing and grouping only (owner decision 2026-12-15). Absent means not declared (shown as "unset"); there is no default and no other value. Evaluation and planning never read it (ArchTest `RuleStageNotReadGuardTests`); automation keys on triggers and on asset facts (`asset.status.stageCode`). It is content (it changes the rule hash), so it reaches a release only at the next cut.
8. **Members create their Tasks implicitly.** A `DeadlineFamily` member is a Task: type, class, close mode, activation, gate, formula. Other intents go in `outcomes`, partitioned by rule type:

   | Rule type | Requires | Forbids | Outcome types allowed |
   |---|---|---|---|
   | `DeadlineFamily` | `members`, `closureGroups` | `watch`, `cycle` | `CreateEvent`, `CloseEvent`, `SupersedeEvent`, `CreateRecord`, `CreateFamilyMembers` |
   | `Watch` | `watch` | `members`, `closureGroups`, `blockClosingActions`, `cycle` | `CreateEvent`, `CloseEvent` |
   | `CycleSchedule` | `cycle` | `members`, `closureGroups`, `blockClosingActions`, `watch`, `outcomes` | — |
   | `FieldDerivation` | `outcomes` | `members`, `closureGroups`, `blockClosingActions`, `watch`, `cycle` | `UpdateField` |
   | `Notice` | `outcomes` | same as FieldDerivation | `Notify`, `Email` |

   Reserved outcome types `UpdateRecordFamily`, `CalendarEntry`, `CreateTodo` are rejected by a `not` guard so the names cannot be reused.
9. **Gates.** `Auto | Confirm | Draft | Manual` on every member, Watch, cycle and outcome. The schema forces: `CreateRecord` and `CreateFamilyMembers` → `Confirm`; external `Email` → `Draft` (R1 sends no external mail without a human).
10. **Closure groups.** Each member names exactly one group (`closureGroup`), so "one group per member" holds by construction. Policies `firstCompletes`, `each`, `closedByAction`; `closedByAction` requires `closingActions`; any policy may also list closing Actions. A closing Action declares its close outcome (`Completed`, `NotApplicable` or `Extended`, legacy R4) and its target (`allOpen` or `earliestOpen`; `Extended` needs `earliestOpen`). `inferred: true` without `reviewed: true` forces `closeGate: "Confirm"`; `reviewed` requires `inferred`. Block-closing Actions (`blockClosingActions`, e.g. abandonment) close every open member with an outcome.
11. **Governing date** is declared per rule (legacy R11): `actionBaseDate`, an `assetDate` fact, or `cycleDate` (CycleSchedule only).
12. **Hit policy** `Unique | Priority | Collect` per slot; `priority` is required with `Priority` and forbidden otherwise.
13. **Reserved names.** Operators `plusBusinessDays`, `nextFixedDate`, `statedPeriod` and anchor kind `actionFactDate` are rejected by explicit `not` guards (legacy R6 c–f), on top of the closed `op` / `kind` enums. A later minor version can add them without a breaking change.

## 3. Operator set (`$defs/step`)

| `op` | Fields | Limits in one formula | Notes |
|---|---|---|---|
| `anchor` | `kind` + per-kind reference fields | exactly one, first | kinds: `actionBaseDate`, `assetDate` (`fact`), `firstNonEmpty` (`fact`, `orElse`), `memberDate` (`member`, `date` due/completion, `basis` computed/rolled for due), `linkDate` (`linkTypeCode`, `select` earliest/latest), `ruleOutput` (`ruleKey`, `member`, `basis`) |
| `plus`, `minus` | `period` xor `param` | at most one of either | always from the anchor (design §6.1); `param` is a period parameter (parameters schema) |
| `shiftDays` | `days` (−31..31, ≠ 0) | at most one | legacy G2 "day before" |
| `endOfMonth` | — | at most one | |
| `anniversary` | `of`, `strict`, `leapDay` (feb28/mar1) | — | `[Counsel]` per office for Feb 29 (SV-09) |
| `earliestOf`, `latestOf`, `cap` | date reference (`kind` …), `whenNull` (ignore/cannotEvaluate), optional `sign` + `period`/`param` | — | the bound may be an asset date not known yet (`whenNull`) |
| `window` | `edge: "open"`, `sign`, `period`/`param`, `from` (anchor/value) | at most one | the close edge is the formula's result (SV-02) |
| `graceAfter` | `period` xor `param` | at most one | |
| `notificationFiction` | `fiction`, `calendar` | at most one | fiction defined in a calendar file |
| `roll` | `mode` forward/none/backward, `calendar` (absent iff `none`) | **exactly one** | explicit on every formula (legacy R16) |

Order inside a formula is not a schema rule beyond "anchor first" (SV-04).

## 4. CycleSchedule: the 14 Helios parameters (Helios review §5.4)

| # | Helios parameter | Schema field(s) |
|---|---|---|
| 1 | base date, first-non-empty, minus one day, fixed month/day | `cycle.base` {`kind` actionBaseDate/assetDate/firstNonEmpty, `fact`, `orElse`, `shiftDays`}; fixed month/day not yet (SV-07) |
| 2 | first instance offset | `firstPeriod` |
| 3 | number of the first term | `firstTermNumber` |
| 4 | recurrence | `period`, or `instalments[{term, offset}]` for irregular series (legacy G10) |
| 5 | stop | `until` {`kind: count`, `count`} or {`kind: assetDate`, `fact`, optional `period`: the end is that long after the date, a patent P20Y after the filing date} — required (legacy G6). The date is a recorded one, never one a field derivation writes, such as `asset.dates.expiry` (RV081; task 405al) |
| 6 | grace length, grace as second tier | `grace` {`period`, `asTier`} |
| 7 | window-open offset | `windowOpenBefore` |
| 8 | end-of-month | `endOfMonth` (required boolean) |
| 9 | roll; keep unrolled; next from unrolled | `roll` (`rollSpec`); unrolled-date semantics stated in the field description (FR-04) |
| 10 | start condition by stage | `startStageCodes` |
| 11 | accumulated at grant | `accumulatedAtGrant` {`mode` toGrantDate/grantDateOnly/byTerms/yearBeforeGrant, `dueOffset`, `termCount` iff byTerms; with toGrantDate only, RV083 (task 405am): optional `through` grant (the meaning when absent: terms due on or before the grant) / dueDay (terms whose anniversary is on or before grant + `dueOffset`, before any month-end move), and optional `endOfMonth` true (the payment's due day moves to its month end, the grace end does not)} `[Counsel]` |
| 12 | blocks | `termsPerBlock` |
| 13 | fee depends on | `feeDependsOn` (label only; fees out of scope) |
| 14 | parent inheritance; paid by another channel before service start | `inheritPaidTermsFromParent`, `paidOtherChannelBeforeServiceStart` |

Also: `firstTermOnOrAfter` (task 405al: an asset date fact; the series starts with the first term whose anniversary, before the month-end move and any roll, is on or after it, never below `firstTermNumber`; never beside `inheritPaidTermsFromParent` or `accumulatedAtGrant`, RV080), `appliesWhenCycleDate` (legacy G8), `periodKind` and `granularity` (IP contract W3), `dueTaskType`, the optional instruction Task (`instructionTaskType` + `instructionLead` + `instructionCloseMode`, all three together), `decisionFlow` (required iff a close mode is `decision`, e.g. `RENEWAL_PAY_OR_ABANDON`, U-18), class, gate, close mode, reminders. `rule.valid.cycle-schedule-helios.json` sets every parameter; `rule.valid.cycle-schedule.json` is the US maintenance-fee series (3.5 / 7.5 / 11.5 years) using 2, 4 and 5 only `[Counsel]`.

## 5. Examples (`content/docketing/schema/examples/`)

AC-5 coverage: DeadlineFamily, Watch, CycleSchedule, FieldDerivation, Notice; Unique, Priority, Collect; firstCompletes, each, closedByAction — each in at least one valid example.

| File | Expect | Failing keyword @ path | Shows |
|---|---|---|---|
| `rule.valid.deadline-family.json` | valid | — | US non-final OA block (legacy 88, 67, 68, 69, 544, 633), Unique, firstCompletes inferred → Confirm, each, block-closing Action |
| `rule.valid.deadline-family-closed-by-action.json` | valid | — | allowance / issue fee, Priority, closedByAction, Missed remedy, `cap` with `whenNull: ignore`, decision close |
| `rule.valid.watch.json` | valid | — | Hague refusal window, `plus` a parameter |
| `rule.valid.cycle-schedule.json` | valid | — | US maintenance fees |
| `rule.valid.cycle-schedule-helios.json` | valid | — | all 14 Helios parameters (helios-draft) |
| `rule.valid.field-derivation.json` | valid | — | Collect; stage code and expiry date formula (G9) |
| `rule.valid.notice.json` | valid | — | Collect; Notify + external Email as Draft |
| `rule.valid.synthetic-operator-coverage.json` | valid | — | SYNTHETIC: all 13 operators, all six anchor kinds, all four activations, all three roll modes |
| `rule.invalid.reserved-plus-business-days.json` | invalid | `not` @ `/members/0/formula/1` | AC-3 |
| `rule.invalid.unknown-property.json` | invalid | `additionalProperties` @ `` | AC-4 |
| `rule.invalid.inferred-group-auto-close.json` | invalid | `const` @ `/closureGroups/0/closeGate` | inferred group must be Confirm |
| `rule.invalid.two-offsets.json` | invalid | `contains` (maxContains) @ `/members/0/formula` | one offset |
| `rule.invalid.label-in-test-value.json` | invalid | `pattern` @ `/match/tests/0/values/0` | code, not label |
| `rule.invalid.verified-assurance.json` | invalid | `enum` @ `/assurance` | no `verified` |
| `rule.invalid.reserved-action-fact-date.json` | invalid | `not` @ `/members/0/formula/0` | reserved anchor kind |
| `rule.invalid.external-email-auto.json` | invalid | `const` @ `/outcomes/1/gate` | external Email is Draft |
| `rule.invalid.non-canonical-period.json` | invalid | `pattern` @ `/members/0/formula/1/period` | `P12M` → `P1Y` |
| `rule.invalid.missing-roll.json` | invalid | `contains` (minContains) @ `/members/0/formula` | exactly one roll |
| `rule.invalid.cycle-without-until.json` | invalid | `required` @ `/cycle` | bounded series |
| `rule.invalid.priority-without-priority.json` | invalid | `required` @ `` | Priority needs `priority` |
| `rule.invalid.field-derivation-wrong-outcome.json` | invalid | `const` @ `/outcomes/2/type` | outcome partition |
| `catalog.valid.us-pat.json` | valid | — | all Action kinds incl. milestone; completion Actions |
| `catalog.invalid.not-applicable-with-action.json` | invalid | `not` @ `/taskTypes/0/completionOutcomes/3` | FR-07 |
| `catalog.invalid.maintenance-without-completion-action.json` | invalid | `contains` @ `/taskTypes/1/completionOutcomes` | FR-07 |
| `catalog.invalid.milestone-without-fact.json` | invalid | `required` @ `/actionTypes/3` | FR-04 |
| `catalog.valid.us-pat-not-payable.json` | valid | — | a `notPayableAction` on a maintenance Task type (task 405ad) |
| `catalog.invalid.not-payable-on-a-response.json` | invalid | `not` @ `/taskTypes/0` | `notPayableAction` on renewal, annuity and maintenance only |
| `signal-map.valid.us-pat.json` | valid | — | CTNF, CTFR, NOA, a title phrase `[to verify]` against the USPTO code list |
| `signal-map.invalid.unknown-precedence.json` | invalid | `enum` @ `/entries/0/precedence` | closed precedence |
| `signal-map.invalid.title-phrase-green.json` | invalid | `enum` @ `/entries/3/maxTrust` | title phrase ≤ yellow |
| `calendar.valid.uspto-2027.json` | valid | — | provisional 2027 federal holidays (12 days incl. 2027-12-31 for 1 Jan 2028) |
| `calendar.valid.epo-union.json` | valid | — | union + R.126 fictions (10-day rule to 2023-10-31; 7-day excess extension from 2023-11-01) `[Counsel]` |
| `calendar.invalid.missing-time-zone.json` | invalid | `required` @ `` | NFR-05 |
| `calendar.invalid.bad-date.json` | invalid | `pattern` @ `/closedDays/0/date` | ISO dates |
| `calendar.invalid.union-with-closed-days.json` | invalid | `propertyNames` @ `` | union has no own closed days |
| `parameters.valid.treaty-periods.json` | valid | — | Hague 6 / US 12 months; PCT 30 / EP 31 months; two reminder sets `[Counsel]` |
| `parameters.invalid.label-period.json` | invalid | `pattern` @ `/parameters/0/values/0/value` | canonical period |
| `parameters.invalid.missing-sources.json` | invalid | `required` @ `` | sources required |

Invalid examples are single mutations of a valid one, so each fails for one intended reason (Ajv also reports the enclosing `if`/`oneOf` wrapper errors).

## 6. How the schemas were checked (reproducible)

Ajv 8.17.1 (`Ajv2020`) and ajv-cli 5.0.0. The task-run check script lived in the session scratchpad (not committed: task 001 may only write the schema folder, the README and this note); task 200's CLI is the permanent gate. Its checks, which any re-implementation should keep:

1. each schema validates against the draft 2020-12 meta-schema and compiles in Ajv strict mode (`strict: true`, with `strictRequired: false`, `strictTypes: "log"`, `strictTuples: "log"` — refinement branches such as `if/then` legitimately constrain properties defined in the parent, and the formula is an intentionally open tuple after the anchor);
2. closure: every subschema with `type: "object"` has `additionalProperties: false`;
3. rule schema: no recursive `$ref`; maximum instance depth 5;
4. every example in `manifest.json` is valid, or fails with the listed keyword at the listed instance path; every example file is listed.

Result on 2026-12-08: 5/5 schemas valid and compiling; closure check clean; depth 5; **13 valid examples pass, 23 invalid examples fail as expected, 0 failures**. 104 Ajv strict-mode lint warnings remain, all "missing type" on refinement subschemas (harmless; adding `type` to them would conflict with the closure check).

Quick re-check with ajv-cli:

```
cd content/docketing/schema
npx ajv-cli@5 validate --spec=draft2020 --strict=false -s rule.schema.json -r catalog.schema.json -d "examples/rule.valid.*.json"
npx ajv-cli@5 validate --spec=draft2020 --strict=false -s calendar.schema.json -r rule.schema.json -d "examples/calendar.valid.*.json"
```

## 7. Deviations from design text

- **Formula shape.** The design §6.1 example shows `{"plus": "P3M"}`, a rule-level anchor and `"activation": "onOutcome:ssp:Extended"`. The design labels these illustrative; v1 uses `{"op": "plus", "period": "P3M"}`, an `anchor` as each formula's first step and a structured `activation` object. No string is parsed. (SV-02)
- **`roll: backward`.** Design §6.1 item 3: "`roll(forward|none, calendarId)`"; spec FR-02: "explicit `roll` (`forward` / `none`) per rule". But spec FR-01: "`roll` (`forward` / `none` / `backward`)", design §12.1 (legacy findings) adds "`roll: backward`", and the task POML lists it. Treated as settled by the later text; not escalated. (SV-01)

## 8. Open gaps (for task 005)

Cross-references: G1–G13 and R1–R21 are in `notes/review-legacy-rules-2026-12.md`; Helios numbers in `notes/review-helios-docketing-2026-12.md` §5.4.

| Id | Gap | Current v1 behaviour | Options / owner | Refs |
|---|---|---|---|---|
| SV-01 | Design §6.1 and FR-02 still say `roll` forward/none; FR-01 and §12.1 add backward | `backward` allowed | Doc fix: align design §6.1 and FR-02 | G1, R6(a) |
| SV-02 | Design §6.1 example shape (rule-level anchor, `{"plus": …}`, string activation, `window(open, close)`) differs from v1 | v1 shape (§7); `window` expresses only the open edge, the close is the formula result | Doc fix to the design §6.1 example; confirm a separate close edge is never needed | — |
| SV-03 | One `trigger` per rule. Legacy rules test several Action names (prefix "Contains" patterns) | signal map maps many signals → one Action type; a rule triggered by two Action types must be two rules | Add `triggers[]` in a minor version if assembly (004) finds real cases | G13, R2, R12 |
| SV-04 | Step order beyond "anchor first" is unchecked (e.g. `shiftDays` after `roll`, `endOfMonth` after `plus`) | counts only (one roll, ≤1 offset, …) | Validator task 105 defines and enforces the order | G2, R18 |
| SV-05 | A rule that only creates records (`CreateRecord`, `CreateFamilyMembers`) needs a DeadlineFamily with ≥ 1 member and a closure group | not expressible alone | Allow `members` to be empty, or a `RecordCreation` rule type | R20 |
| SV-06 | `cycle` values are literals; per-office cycle values (period, grace) need one rule per office | one rule per office | Allow `param` in cycle period fields (additive) | R14 |
| SV-07 | Cycle base "fixed month/day" (Helios #1) | not expressible | Waits for reserved `nextFixedDate` | G4, Helios #1 |
| SV-08 | `firstNonEmpty` takes exactly two facts | `fact`, `orElse` | Check in 004 whether any legacy/Helios base uses ≥ 3 fields; else close | design §12.1 |
| SV-09 | Feb 29 and "day before" are per office; "next cycle from previous **unrolled** date" can drift on month-end bases | `anniversary.leapDay`, `shiftDays`, `endOfMonth` exist; semantics in FR-04 | `[Counsel]` per office; golden cases in 002 | G2, Helios #9 |
| SV-10 | `authored-draft` assurance is new (POML names migrated-draft and helios-draft only) | allowed; requires ≥ 1 source | **Owner**: confirm the value for newly written content | spec A1 |
| SV-11 | `ruleOutput` anchor kind (org rules anchoring on official outputs) has no R1 evaluator | in schema | Static analysis rejects it in R1 packs, or the evaluator returns "cannot evaluate" | R2 roadmap |
| SV-12 | List-valued facts (trademark classes, designated states) cannot be tested; `in` over a list fact has no any/all semantics | scalar facts only | Define list semantics or derived scalar facts (IP contract) | Helios #13, G13 |
| SV-13 | Azure OpenAI strict structured outputs accept only a JSON Schema subset `[to verify, researcher]`: as known, no `if/then/else`, `not`, `propertyNames`, `dependentRequired`, `contains`; every property required | the v1 schema is the validation schema, not a decoding schema | AI drafting tasks derive a decoding schema (per-`op` `anyOf` variants, nullable optionals) and validate the result against v1. Re-check the nesting limit (5 assumed) | design §6.1 |
| SV-14 | Signal-interpreter thresholds are not part of the signal map | — | Settings file (`content/docketing/settings/interpreter-thresholds.json`) | design §9.0a |
| SV-15 | Application / registration number formats are not in the signal map (no regex by design) | — | IP module number matcher (U-18 split) | U-18 |
| SV-16 | "At least one fixture per signal entry" (FR-29) | `fixtures` optional | CI check in task 200/202, not schema | FR-29 |
| SV-17 | Closure group `closeGate` vs design §8.1 `CloseEvent` "confirm when Mandatory" | both exist | Engine applies the stricter of the two; confirm | design §8.1 |
| SV-18 | Helios values are known to contain errors (2022 `hip_country`); provenance is rule-level only (`heliosFrom`) | rule-level `helios-draft` | Field-level `[Counsel]` review before any Helios value leaves draft | Helios review |
| SV-19 | Partial closures (one filing office of a union, half days, e-filing outages) | whole-day closures; EPO via union members | Model outage extensions later (`[Counsel]`) | FR-02 |
| SV-20 | `maxTrust: green` can be authored, but R1 runtime never produces green except manual entry | allowed in content | Runtime clamps (FR-28); no schema change | FR-28 |
| SV-21 | Chained member anchors (`memberDate` on a member that is itself `memberDate`-anchored), missing member/group references, duplicate keys | not schema-checkable | Static analysis task 110 / loader 102 | R18 |
| SV-22 | Task 002's fixture calendars (`golden/date-edge-cases/calendars/FIX-*.json`) use another shape: `weeklyClosedDays`, `completeFor[]` ranges, `entries[]` with `closed` true/false, `office: "USPTO"` (not ST.3), no `schemaVersion`/`kind`/`calendarVersion` | they fail `calendar.schema.json` | **Decide**: align the fixtures to v1, or extend v1 (multi-range coverage, re-opened days); one calendar loader (100/103) should read both | 002, 100, 103 |
| SV-23 | `statedPeriod` (8 rules + 39 Action names with a period in the name) and `actionFactDate` (hearing dates) are reserved | rejected | Migration flags them; add in a minor version | G7, R6(e,f) |
| SV-24 | Cross-file integrity: codes exist in a catalog, `sourceRef`s resolve, parameter windows do not overlap, each Task outcome appears once, catalog codes unique across files, signal facts declared by the target Action type | loader checks | Task 102 (loader) / 105 (validator) | — |
| SV-25 | A C# validator must support draft 2020-12 incl. `dependentRequired`, `prefixItems`, `minContains`/`maxContains`, cross-file `$ref` by `$id` | Ajv only so far | Task 101/102 picks the .NET validator and re-runs the manifest | — |

Closed by v1 (no gap): G1 (`minus`, `roll: backward`), G2 (`shiftDays`), G5 (system Action kind in the catalog), G6 (`until`), G8 (`appliesWhenCycleDate`, governing date), G9 (`UpdateField` date formula), G10 (`firstPeriod`, `instalments`), G11 (`notIn` + `matchesNull`, `isNull`), G12 (rewrite as `latestOf`, no schema change), R4 (closing-Action close outcome), R5 (milestone Actions with `recordsFact`), R7, R8, R10, R11. G3 and G4 stay reserved (`plusBusinessDays`, `nextFixedDate`). For G1, G2, G9, G10, G11, R4 and R5 the decisions are in §9 (proposed).

## 9. Gap decisions G1, G2, G9, G10, G11, R4, R5 (task 005, migration spike step 8)

> **Status of every entry below: `proposed`.** The owner accepts or amends each one; this is the schema v1 gate (design §15). None is `accepted` until the owner says yes in chat, and the yes is recorded here with its date.
>
> Related and already decided: the owner accepted the task 004 drafting decisions MS-01..MS-24 (`notes/migration-spike.md` §11) as proposed on 2026-12-08 (relayed by the coordinator). MS-12 (rules 3921/3922) stays undrafted until counsel answers. Those are drafting decisions about rule content. The seven entries below are schema decisions and are not covered by that acceptance.

All seven recommendations keep schema v1 as it is. **No schema file is changed by task 005.** Each entry gives the legacy evidence (counts from `notes/review-legacy-rules-2026-12.md` §Q1.3, §Q3.1 and §5, and the measured US reason buckets in `content/docketing/migration/reports/coverage.json`), the options, the recommendation, and the evidence that v1 carries it: schema examples, spike drafts, golden cases and the engine. Where review step 8 asks for "one golden case each" and none exists yet, the entry names the task that adds it.

### G1 — offset before the anchor — `proposed`

- **Legacy.** 24 rules (review §Q1.3). Examples: 3984 (day before grant), 3919–3922 (1–2 months before oral proceedings), 1908–1915 (36–60 months before an Action, a look-back).
- **Options.**
  - **A. Keep v1:** a `minus` step (same `period` shape as `plus`, one offset per formula), plus `roll: backward` for dates that must not move past the anchor.
  - B. A signed period on `plus` (`"-P2M"`). Rejected: it gives two spellings of one formula and breaks the canonical-period check.
  - C. A `before: true` flag on `plus`. Rejected for the same reason, and the trace text reads worse.
- **Recommendation: A.** No schema change.
- **Evidence.** Golden case-039 (`minus`) and case-040 (roll backward). The spike drafts `EP-PAT-ORAL-PROC-F2008` and `-F2310` use `minus` with roll `backward` and validate. `DateChain` and `DateOperators` implement both.
- **Open.** The look-back rules (1908–1915) test whether something happened inside a past window; they are a condition, not a due date. Task 203 classifies them when it migrates their pack. No schema change is expected; a `range` test over a derived fact is the likely shape.
- **Hand-off from task 004.** Task 004 filed transformation 10.1 (T-MISS tiers created with the block) and MS-01/MS-03/MS-04 under "G1/R4". They concern closure, so they are decided under R4 below.

### G2 — day-before adjustment after a whole period — `proposed`

- **Legacy.** 33 rules ("Ren Due Date is -1 day" in comments: 935, 937, 954, …; 6 encode it as a −1 day offset).
- **Options.**
  - **A. Keep v1:** one `shiftDays` step (−31..31, not 0) after the period step.
  - B. Two offset steps (`plus P10Y`, `plus P-1D`). Rejected: "every offset is from the anchor" and "at most one offset" stop being true, and the trace cannot say which step is the legal period.
  - C. A `dayBefore` flag on `anniversary` only. Rejected: the 6 offset-encoded rules are not anniversaries.
- **Recommendation: A.** No schema change.
- **Evidence.** Golden case-041. `DateOperators` implements `shiftDays`; the validator (task 105) checks the step counts.
- **Open.** SV-04 (step order such as `shiftDays` after `roll`) belongs to the validator. SV-09 (whether "day before" applies before or after the leap-day rule, per office) is `[Counsel]`. No spike draft needed it: no renewal-with-day-before rule is in the spike plan.

### G9 — computed date written to the record — `proposed`

- **Legacy.** 94 rules (review §Q1.3); 9 among the US candidates (`us.effort.reason.computedDateToRight`, review 9, measured 9). Examples: 2635–2643 (Standard Expiration = filing + 180 months), 3224 (Maximum Term), 3324/3331/3388 ("Set Allowance Date …").
- **Options.**
  - **A. Keep v1:** a `FieldDerivation` rule whose `UpdateField` outcome carries a date formula (same formula grammar as a deadline), gated `Confirm` while the content is a draft.
  - B. No rule: the IP module (BFF) computes expiry dates itself. Rejected: the formula then lives in code, outside the versioned rule pack and its explanation.
  - C. Model every written date as a milestone Action (R5). Rejected for computed dates: an expiry date is derived, nobody "records" it.
- **Recommendation: A, with one split.** Rules that write a computed date (expiry, maximum term) stay `UpdateField` (A). Rules that write a date the office states ("Set Allowance Date", "Publication Date Update") become milestone Actions under R5, because rules anchor on those dates. No schema change.
- **Evidence.** Schema example `rule.valid.field-derivation.json` (stage code plus an expiry date formula); `rule.invalid.field-derivation-wrong-outcome.json` is its must-fire control. No spike draft: no US G9 rule was in the plan.
- **Golden case: none yet.** Task 108 (`FieldDerivation` evaluator) adds one (filing + 20 years expiry, and a re-derivation when the filing date is corrected).

### G10 — first period differs from later periods; numbered instalments — `proposed`

- **Legacy.** 24 of 102 recurring pairs have a different first period; 182 one-shot rules (5th/10th/15th-year payments: 2058, 2059, 2173–2177). 7 US candidates need cycle pairing (`us.effort.reason.cyclePairing`, review 7, measured 7).
- **Options.**
  - **A. Keep v1:** `CycleSchedule` holds `firstPeriod` and either `period` or an explicit `instalments[{term, offset}]` table.
  - B. `firstPeriod` only; irregular series stay as one-shot rules. Rejected: 182 one-shot rules would each need their own closure and "next" logic, and the series could not be explained as one schedule.
  - C. A general recurrence expression (RRULE-like). Rejected: it is more than the legacy data needs and harder to review.
- **Recommendation: A.** No schema change.
- **Evidence.** Spike drafts `US-TM-RENEWAL-S8-S9` (`firstPeriod` P10Y) and `US-TM-MADRID-S71` (`firstPeriod` P9Y) validate; schema examples `rule.valid.cycle-schedule.json` (`firstPeriod` P3Y6M) and `rule.valid.cycle-schedule-helios.json`. Accepted drafting decisions MS-09 (`until: count 100` for perpetual series) and MS-10 (S71 drafted faithfully; the 10-year re-model is `[Counsel]`).
- **Gap in evidence.** No example, draft or golden case uses `instalments` yet. Task 109 (`CycleSchedule` evaluator) adds a schema example and a golden case for an instalment table (a 3.5/7.5/11.5-year style series) before this decision can be relied on.

### G11 — "not equal" over a nullable fact — `proposed`

- **Legacy.** 1,441 NotEqualTo conditions: 1,089 become `isNull: false` (the value tested is Null); 352 need a null-tolerant `notIn` (review §Q3.1). 212 rules (review §Q1.3); 6 among the US candidates (`us.effort.reason.nullTolerantTest`, review 6, measured 6). Example: 1071 (`Relationship to Parent != 'International Design'` must fire when there is no parent).
- **Options.**
  - **A. Keep v1:** `notIn` must declare `matchesNull` (no default); `isNull` tests null itself; `in`, `bool` and `range` never match null. A missing attribute is still "cannot evaluate" (FR-03).
  - B. `notIn` defaults `matchesNull: true` (the legacy behaviour). Rejected: the default would hide the choice in 352 places a reviewer should see.
  - C. Three-valued conditions (true / false / unknown) everywhere. Rejected: FR-03 already gives "cannot evaluate" for unknown; null must mean "not applicable", not "unknown".
- **Recommendation: A.** No schema change. The migration writes `matchesNull: true` where legacy fired on an empty value (faithful) and lists every such test in the draft's `gaps` for review.
- **Follow-up (contract, not schema).** The fact contract must say, for each parent fact, whether empty means "has no parent" (null, not applicable) or "not yet known" (missing, cannot evaluate). Task 203 raises it with the IP contract owner.
- **Evidence.** Schema example `rule.valid.deadline-family.json` (`notIn` with `matchesNull: true`) and `rule.valid.synthetic-operator-coverage.json` (`isNull`); `RuleMatcher` implements both; golden case-037 covers "missing means cannot evaluate". No spike draft has a `notIn` test.
- **Golden case: none yet** for `notIn` over null. Task 111 (or 113's metamorphic suite) adds the pair: null with `matchesNull` true matches, false does not.

### R4 — the close outcome of a closing Action — `proposed`

- **Legacy.** 54 US CLOSE rules (`us.kind.CLOSE`, review 54, measured 54); 55 US rules need closure groups (`us.effort.reason.closureGroups`).
- **Options.**
  - **A. Keep v1:** each closing Action declares `closeOutcome` (`Completed` with completion date = the Action's base date, `NotApplicable`, or `Extended`) and `target` (`allOpen`, or `earliestOpen`, which `Extended` requires). Block-closing Actions close every open member with an outcome.
  - B. The outcome follows the group policy (`firstCompletes` ⇒ Completed). Rejected: allowance and abandonment close the same group with different meanings.
  - C. A single "Closed by block" outcome. Rejected by the review: a response filed must read as done, not as closed by the system.
- **Recommendation: A**, and confirm task 004 transformation 10.1: **all response tiers (former T-MISS rules) are created with the block** (activation `trigger`); `firstCompletes` closes the rest. No schema change.
- **Evidence.** Spike drafts: 7 closing rules became closing Actions, `Completed`, `allOpen` (`US-PAT-OA-FINAL`, `-NONFINAL`, `-MISSING-PARTS`, `-ISSUE-FEE`, `-371-FORMALITIES`); schema examples `rule.valid.deadline-family.json` (Completed, Extended `earliestOpen`, NotApplicable block close) and `rule.valid.deadline-family-closed-by-action.json`. Accepted drafting decisions MS-01 (no completion date on a miss), MS-03 (group closing Actions close every open member), MS-04 (allowance/abandonment kept `Completed`; the counsel question stays open as content, not schema).
- **Golden case: none yet** for close outcomes. Task 108 (completion Actions) adds one: a response filed completes all open tiers with the document date; an extension filed extends the earliest open tier only.
- **Doc follow-up.** The review asks FR-05's acceptance to say "a response filed Action from the signal map completes all open response tiers with the document date". Spec edits are outside task 005; listed for the owner.

### R5 — milestone Actions for asset dates — `proposed`

- **Legacy.** 684 rules anchor on asset dates edited on the record (review §5 Risks); 26 US candidates need a milestone trigger (`us.effort.reason.milestoneTrigger`, review 26, measured 26).
- **Options.**
  - **A. Keep v1:** catalog Action types of kind `milestone` with `recordsFact` (published, allowed, granted / registered, national phase entered, …); the asset date is written only by recording the Action, and a change to that date re-evaluates the rules anchored on it as a recalculation.
  - B. A field-change trigger (rules fire when an asset date field changes). Rejected: edits made outside Spaarke would fire rules with no Action to explain them, and the trace loses its source.
  - C. Both A and B. Rejected for R1: two ways to start the same rule.
- **Recommendation: A.** No schema change.
- **Evidence.** Golden case-045 (anchor date corrected: recalculation) and case-046 (milestone Action anchor, EP opposition). Catalog example `catalog.valid.us-pat.json` (`recordsFact: asset.dates.grant`) and its must-fire control `catalog.invalid.milestone-without-fact.json`. Accepted drafting decision MS-07: `US-PAT-ISSUE-FEE` triggers on `US.PAT.NOA.MAILED`; `US-TM-RENEWAL-S8-S9` on `US.TM.REGISTERED` with base `asset.dates.registration`.
- **Open (owner).** Who records a milestone Action when the date arrives by data entry or an import: the BFF write path (one owner per invariant, ADR-002) or a `FieldDerivation` rule? Recommendation: the BFF write path records it; the engine never writes milestone dates. Task 108 implements milestones; a static check that every asset-date anchor has a milestone Action type belongs with task 111.
