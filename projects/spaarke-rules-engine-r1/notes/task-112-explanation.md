# Task 112 - explanation renderer

Status: implemented in `src/server/shared/Spaarke.Rules/Explanation/`, tests and snapshots in `tests/unit/Spaarke.Rules.Tests/Explanation/`. Not committed (coordinator commits).

## What was built

| File | Holds |
|---|---|
| `Explanation/RuleExplainer.cs` | The public facade: `ExplainRule`, `ExplainTrace`, `ExplainIntent`, `ExplainPlan`, plus the per-template entry points `ExplainStep`, `ExplainTest`, `ExplainOutcome`, `ExplainTraceStep` |
| `Explanation/AssuranceText.cs` | `AssuranceText.NotVerified` (`"draft - not counsel-verified"`) and `AssuranceText.For(tier)` |
| `Explanation/ExplanationException.cs` | Thrown for a missing or undefined assurance tier, or a model type with no template |
| `Explanation/StepText.cs` | One template per rule-formula operator (13 operators, 3 reserved) and per anchor kind (6, plus the reserved `actionFactDate`) |
| `Explanation/MatchText.cs` | The trigger and the five unary tests (`in`, `notIn`, `bool`, `range`, `isNull`) |
| `Explanation/OutcomeText.cs` | One template per outcome type (8, plus 3 reserved) |
| `Explanation/CycleText.cs` | The CycleSchedule parameters (Helios 1 to 14) as sentences |
| `Explanation/RuleText.cs` | The whole rule: stamp, tier, sources, scope, match, hit policy, then the block, watch, cycle or outcomes by rule type |
| `Explanation/TraceText.cs` | One sentence per trace operator, and the derivation block (rule stamp, tier, steps, facts, authorities) |
| `Explanation/IntentText.cs` | One template per intent kind (9), the data-driven roll sentence, the plan header and diagnostics |
| `Explanation/ExplanationFormat.cs`, `ExplanationLines.cs` | The one date format, the period words, invariant numbers, `\n` line joins |

`Explanation/Namespace.cs` (the placeholder) was deleted, as the README asks.

## Output shape

- Plain text. Lines end in `\n` (never the platform newline), indentation is spaces, no trailing space, no trailing line break.
- Dates are `12 Mar 2027`, and `Monday 15 Mar 2027` where a weekday matters (a due date, a roll). Built from fixed English month and day tables: no `CultureInfo.CurrentCulture`, no NodaTime `ToString()`. Numbers go through `CultureInfo.InvariantCulture`. The project `.editorconfig` (CA1304/1305/1309/1310 as errors) is satisfied.
- Every rendering names, in this order: rule key, version, release, assurance tier, sources. `Release: none (not from a release bundle)` and `Sources: none cited (this draft cites no authority)` are said, never left out.
- A rule, trace, intent or plan whose assurance tier is missing or not one of the three draft tiers is **refused** with `ExplanationException`. Nothing is rendered as verified. The three tiers all render `draft - not counsel-verified`, followed by where the draft came from.
- The renderer computes no date. A date in an explanation of a plan is one the plan carries (`TraceStep.Value`, `CreateTaskIntent.ComputedDate`/`DueDate`).

## Decisions and deviations (read these)

1. **The tier text is ASCII: `draft - not counsel-verified`.** This task's acceptance criterion and the content constraints (tasks 001 to 006, 203 to 209) use the ASCII hyphen. The brief for 419 (and `spec.md` FR-12, `notes/task-briefs.md`) use an em dash: 419's POML criterion asserts `draft - not counsel-verified` with an em dash. One of the two has to follow. I chose ASCII (plain-ASCII output is encoding-proof, and it is the repo majority). **Hand-off to 419 and 601**: assert against `AssuranceText.NotVerified`, not a typed literal, or change the one constant. OPEN OWNER QUESTION 1.
2. **The assurance tier is an argument, not a field of the trace.** `DerivationTrace` and `OutcomePlan` carry no assurance (task 106 did not put one there). `RuleDocument.Assurance` is the only place the tier lives. So `ExplainTrace` and `ExplainIntent` take a `ContentAssurance?`, and `ExplainPlan` takes a `Func<PlanRuleReference, ContentAssurance?>` (the caller resolves the rule version, as 419 must anyway). A null or undefined tier throws. If a later task wants the tier in the plan (so a plan explains itself), `PlanRuleReference` is the place; that would change `OutcomePlan`'s canonical JSON, which is 106's contract, so I did not.
3. **The release is an argument too.** `RuleDocument` has no release (a rule version is in a bundle; the bundle is not in the rule). `OutcomePlan.Release` is the plan-level one and is used for every intent in `ExplainPlan`.
4. **Codes, never labels.** The pure core has no catalog, so an Action type code appears as the code (`the Action US.PAT.OA.NONFINAL.MAILED is recorded`), not "the non-final rejection". The POML example sentence ("Due 3 months from the mailing date of the non-final rejection") needs the catalog label; a caller that shows labels looks them up beside the explanation. Design 6.7 allows codes in "the show me where this came from view".
5. **The rule's free-text `description` is not rendered** (display only; a legacy-assembled description can say anything, including "verified"). The `title` is rendered.
6. **Roll sentence is data-driven (hand-off to 104 and 107).** `IntentText.DueLine` writes: `Due Monday 1 Mar 2027. Computed 28 Feb 2027, rolled to Monday 1 Mar 2027 because <RollReason>.` from `ComputedDate`, `DueDate` and `RollReason`; equal dates read `not rolled`; no reason reads `(no roll reason recorded)`; no computed date drops the clause. The `roll` trace step reads its `Argument` as `<mode> <calendar text>` (the form `PlanSamples` uses, `forward USPTO 2027.1`); any other argument is shown as written (`Roll (by hand)`). **104 and 107 only fill fields**: write `RollReason` as the full "why" clause (for example `27-28 Feb are a weekend at the USPTO`, the text after "because") and the roll step's `Argument` as `forward|backward|none` then the calendar name and version. No template changes. A change to either format changes snapshots `intent.CreateTask`, `trace.full`, `plan.full`, `trace-step.roll.*`.
7. **`anniversary` echoes, it does not interpret.** The schema's `anniversary` takes `of`, `strict`, `leapDay`. Task 103's note says what `strict` means is not defined anywhere. The sentence repeats the fields: `Take the anniversary of the asset date X (strict: true; a 29 February falls on 28 Feb)`. No meaning is invented. OPEN OWNER QUESTION 2 (and 103's): define `strict`, then reword.
8. **Reserved operators and outcomes** (`plusBusinessDays`, `nextFixedDate`, `statedPeriod`, anchor `actionFactDate`, `UpdateRecordFamily`, `CalendarEntry`, `CreateTodo`) render `reserved in this version: it is not evaluated, and a rule that uses it cannot be applied`. They have a clear English form (they are not evaluated), so the escalation trigger "no clear English form" did not fire.
9. **An unknown trace operator** (one the date library may add later) falls back to `TraceStep.Render()` (the date library's own line), so a new operator is never dropped, only shown less nicely until a template is added. A snapshot pins this (`trace-step.unknown-operator`). In the rule model, an unknown type throws `ExplanationException` instead (the model sets are closed and a test fails when one is added without a case).
10. **No text search, no AI, no external call.** Everything is string concatenation over typed model fields.

## Tests

`tests/unit/Spaarke.Rules.Tests/Explanation/`:

| File | Holds |
|---|---|
| `OperatorSnapshotTests` | One snapshot per operator/anchor variant, per match test, per outcome type, per trace operator |
| `RuleSnapshotTests` | One snapshot per valid rule example (every rule type: DeadlineFamily x2, Watch, CycleSchedule x2, FieldDerivation, Notice, and the synthetic every-operator rule) and one with no release, no sources and a hash |
| `IntentSnapshotTests` | One snapshot per intent kind, the trace, the plan, the diagnostics-only plan, and three intent variants |
| `ExplanationContractTests` | Tier text for each tier, key/version/release/sources/tier in every rendering, never "verified" outside the draft label, refusal of a missing or undefined tier (rule, trace, intent, plan), byte-identical across runs and under six cultures, ASCII and `\n` only, the roll sentence from data |
| `ExplanationCoverageTests` | Reflection: every concrete operator, test, outcome and intent type, every anchor kind and every rule type has a case; no orphan snapshot file |
| `Snapshot` + `Snapshots/*.txt` | The comparison helper and the files. A change fails the test; bless it with `SPAARKE_RULES_UPDATE_SNAPSHOTS=1` and review the diff |

## Hand-offs

| To task | What |
|---|---|
| 104 | Fill `RollReason` (the clause after "because"), the roll step `Argument` (`mode calendar-name version`), and `ComputedDate` vs `DueDate`. See decision 6. |
| 107 | Same, plus: put the roll step in `DerivationTrace.Steps` as `Operator = "roll"`; give `TraceFact.Value` ISO dates as text (they are shown as written). Choose `TraceAuthority.Quote` from the rule's `RuleSourceCitation.Quote`. |
| 205 to 209 | "Every rule shows draft - not counsel-verified in the explanation snapshot": call `RuleExplainer.ExplainRule(rule, release)` and assert `Contains(AssuranceText.NotVerified)`. A rule with an unknown tier throws. |
| 419 | `ExplainIntent(intent, tier, release)` or `ExplainPlan`. Resolve the tier from the stored rule version (`RuleDocument.Assurance`). Assert on `AssuranceText.NotVerified` (decision 1). A manual Task has no explanation: do not call. |
| 601 | The provenance panel can show `ExplainIntent` text as preformatted text (it is plain text with `\n`). |
| 500-series (MCP tools) | `ExplainRule` is the "explain this rule" read tool body. |
| 104 / 107 (gap) | Task 104 adds a structured `RollReason` (mode, calendar id and version, office, skipped closed days with their closures, outside-coverage date, moved) and `DateTraceStep.Roll` / `.Fiction`. Its comments say 112 turns these into text. **That helper is not built.** The plan-level `TraceStep` (106) drops the structured fields, `CreateTaskIntent.RollReason` is a string, and `RollReason` has an internal constructor, so a test in this assembly cannot construct one while 104's types were still moving. Until then the renderer prints the string 104/107 stores (decision 6). To close the gap: a helper of about 40 lines that turns a `RollReason` into the clause after "because" (for example `27-28 Feb 2027 are a weekend at the USPTO`), plus snapshots, in 107 (which writes the plan string) or as a follow-up of 112 once 104's roll API is stable. No template in 112 changes. |

## Verification state at close

- `Spaarke.Rules` builds with 0 warnings. Explanation tests 149/149 pass. `RulesPurityTests` 13/13 pass.
- Full `Spaarke.Rules.Tests` at the time of the last run: 1314 pass, 6 fail. The 6 failures are task 104's calendar tests (in-progress files owned by 104), not Explanation tests. Task 112 touches none of the files they exercise.
- Mutation checks (red before green): M1 14 tests failed, M2 11, M3 1, M4 8; all restored, 149 pass.

## Open owner questions

1. ASCII hyphen or em dash in the tier label (decision 1)?
2. What does `anniversary.strict` mean (decision 7, also task 103's open item)? The sentence changes when it is defined.
3. Should the tier travel in the plan (`PlanRuleReference.Assurance`), so a plan can explain itself without a lookup (decision 2)? It touches 106's canonical JSON and the intent id inputs would stay the same.
