# Task 111 — Static analysis II (deep checks, SA2xx)

Status: implemented, not committed (the coordinator commits). Date: 2026-12-08.

## What landed

Pure core, `src/server/shared/Spaarke.Rules/Analysis/`:

| File | Content |
|---|---|
| `DeepChecks.cs` | The SA2xx registry (`DeepChecks.Info`), its constants, `DeepChecks.Run(input, settings)` and its run context |
| `ConditionNormalForm.cs` | `RuleCondition` (a rule as a trigger plus one conjunction of unary tests per fact), `ConditionSpace` (the finite value classes of each fact), `Bits` |
| `OverlapChecks.cs` | SA201–SA205 |
| `GapsChecks.cs` | SA211, SA212, SA219 |
| `CyclesChecks.cs` | SA221–SA223 |
| `FieldWriteConflictsChecks.cs` | SA231 |
| `UnclosableGroupsChecks.cs` | SA241 |
| `AnalysisChecks.cs` | `All` is now `StructuralChecks.Info ∪ DeepChecks.Info`, in id order |

Tests are in `tests/unit/Spaarke.Rules.Tests/Analysis/Deep/` (`DeepCases.cs`, `DeepChecksTests.cs`, `SpikeDraftsDeepAnalysisTests.cs`). The two Structural registry tests now scope to `StructuralChecks.Info`, and the three spike-draft helpers in `SpikeDraftsAnalysisTests` are `internal static`, so the deep spike test reuses them.

| Id | Name | Default | Fires when |
|---|---|---|---|
| SA201 | UniqueOverlap | Error | Two rule keys of one Unique slot can both match one Action |
| SA202 | PriorityTie | Error | Two rule keys of one Priority slot at the same priority can both match |
| SA203 | SlotPolicyMismatch | Error | The rules of one slot use different hit policies |
| SA204 | VersionWindowsOverlap | Error | Two versions of one rule key are in force on the same day |
| SA205 | VersionGoverningDateMismatch | Error | A version's governing date differs from the first version's |
| SA211 | CoverageGap | Warning | Some combination of values that the rules of a Unique or Priority slot handle is matched by none |
| SA212 | VersionWindowGap | Warning | A day between a key's first version start and its last version end is covered by no version |
| SA219 | GapAnalysisIncomplete | Warning | The gap analysis of a slot passed 4096 uncovered boxes and stopped |
| SA221 | WatchLapseIsTrigger | Error | A watch's lapseAction is its own trigger |
| SA222 | AutomaticActionCycle | Error | CreateEvent or watch-lapse edges close a cycle of Actions |
| SA223 | CompletionActionCycle | Error | A created Task's completion Action leads back to the same rule's trigger |
| SA231 | FieldWriteConflict | Error | Two rules that both apply (different slots, or both Collect) write different values to one field on overlapping conditions |
| SA241 | UnclosableClosureGroup | Error | A closedByAction group has no closing or block-closing Action that applies at some office/IP-type point of the rule's scope |

## Decisions and deviations

1. **Overlap is exact, with no sampling.** Each fact gets one representative per equivalence class of its tests:
   - null;
   - each named code, plus one "another code";
   - for integers and dates, p-1, p and p+1 around each constant;
   - false and true.

   Each representative is judged with the evaluator's own `RuleMatcher.Evaluate`, used read-only. Two rules overlap when every fact has a representative both accept. Facts are scalar (SV-12), so the conjunction factors per fact, and the decision is linear in the number of tests. The POML escalation ("if exact overlap is intractable, stop") was not needed.
2. **What the condition contains.** It folds in:
   - the trigger, as `action.typeCode in [trigger]`;
   - the office scope (`asset.office.st3Code in offices`, unless the scope is ANY);
   - the IP types;
   - the effective window, as an inclusive range on the governing fact. That is `action.baseDate` or the assetDate fact. For a cycleDate governing date it is a separate pseudo-fact, `~cycleDate`, because task 109 owns what that date is.

   A rule whose governingDate is assetDate with no fact never applies. No deep check depends on which asset dates exist when a Task is created. Overlap, gaps and cycles read the governing fact only as a dimension of the condition. Whether a date is available at creation stays with task 110's check, which reads `AnalysisSettings.CreationTimeDateFacts`. A future deep check that needs it must read the same setting (`context.Settings`), not a list of its own.
3. **Gaps are judged inside the hull, not against the whole fact domain.** A value that no rule of the slot handles is not a gap. Otherwise every slot without a catch-all rule would warn, and the analysis cannot know the real domain of a code fact. For integer and date facts, the hull fills the interval between the least and the greatest accepted value, so a hole between two ranges is a gap. The subtraction of boxes is exact; SA219 is the bounded fallback when it passes 4096 boxes. The box count can never exceed the number of hull cells.
4. **A rule that matches nothing on its trigger does not widen the hull.** This is the case where its box is empty on some fact. Found during testing: a rival rule with `action.typeCode in [another code]` produced a spurious SA211. Fixed in `GapsChecks.CheckSlotGap`.
5. **Only Unique and Priority slots are judged for gaps.** A Collect slot does not partition anything. A slot with mixed policies is SA203 and is skipped.
6. **Versions of one key never compete.** Overlap and field-write pairs skip them; SA204, SA205 and SA212 cover versions. When SA205 fires for a key, its window checks are skipped.
7. **Cycles use a graph of Action codes.**
   - Automatic edges are CreateEvent outcomes and watch lapses.
   - Completion edges come from the `completionOutcomes` of the Task types a rule creates: members, watch Task type, and cycle due/instruction Task types.
   - Components are found with iterative Kosaraju over ordinally sorted nodes.
   - SA221 (lapse equals own trigger) is reported once and adds no edge, so it is not repeated as SA222.
   - An edge already in an automatic cycle is not repeated as SA223.
8. **CycleSchedule rules are exempt from SA223.** A renewal chain, where a paid renewal re-triggers the cycle, is meant to repeat. **Owner question OQ-111-1.**
9. **SA241 extends SA128 with catalog Action scope.**
   - When every closing and block-closing Action is never recorded (that is, SA128 fires), SA241 stays quiet.
   - An Action code the catalog does not define counts as able to happen, because that is SA111's finding.
   - An ANY-office scope is one point that only an ANY-office Action covers.
   - I dropped a planned criterion, "no rule creates the Task type", because migration creates Task types outside rules, which makes it unsound.
10. **SA231 reports only where both rules apply.** That means different slots, or both rules Collect, and the values differ. Formulas are compared by their canonical JSON. In one Unique or Priority slot the hit policy picks one writer, so SA201 or SA202 reports the overlap instead.
11. **No combined runner.** `DeepChecks.Run` is a second entry point beside `StructuralChecks.Run`, in the same style. A caller that wants both runs both. See the hand-off to task 200.
12. **Purity.** C# iterators (`yield return`) compile to code that reads `Environment.CurrentManagedThreadId`, which the RulesPurity guard (NFR-01) rejects. `Pairs` and `ScopePoints` therefore return lists. Any future iterator in Spaarke.Rules will trip the same guard.

## Spike drafts (content/docketing/drafts/spike)

`SpikeDraftsDeepAnalysisTests` runs the deep checks over the 10 draft rules twice: alone, and with the draft US signal map and the catalog derived from them.

- **Result: 0 findings in both runs.**
- The drafts have 10 rules in 10 slots, and no slot is shared by two rule keys, so the overlap and gap checks have nothing to compare yet.
- The derived catalog records no completion Action, so SA223 cannot fire through it.
- The test prints the findings and the slot-sharing summary.
- **No ratchet pin.** Task 005 is regenerating the drafts, so the test asserts only:
  - the run completes;
  - every finding is SA2xx;
  - SA219 does not fire;
  - with the derived catalog, SA223 does not fire.

## Red → green

- With `DeepChecks.Run` stubbed to return an empty report: **48 of 93** deep tests fail. These are every must-fire case and every positive assertion; the must-not-fire cases pass, as expected. After restoring: 93/93.
- Hull fix (decision 4): before it, "SA201 quiet: a test on the Action type code that names another code" failed with a spurious SA211. After it, the case passes.
- Purity fix (decision 12): before it, RulesPurity failed 1/13 (`DeepChecks::Pairs` and `DeepChecks::ScopePoints` read the thread id). After it: 13/13.

## Verify (2026-12-08)

- `dotnet build src/server/shared/Spaarke.Rules`: 0 warnings, 0 errors.
- `dotnet test tests/unit/Spaarke.Rules.Tests`: 1929 passed, 2 failed out of 1931. Both failures are outside Analysis and belong to in-flight task 109:
  - `Evaluation/EvaluatorContractTests` AC-7, the CycleSchedule stub;
  - `Evaluation/Cycles/CycleScheduleTests` AC-2.

  The Analysis filter passes 253/253; Deep passes 93/93.
- `dotnet test tests/Spaarke.ArchTests --filter RulesPurity`: 13/13.

## Hand-offs

- **108:** the completion-Action loop fixture here (`DeepCases.AddCompletionLoop`) follows 108's brief. When 108 lands its own loop fixture, add it as a SA223 must-fire case (`DeepChecksTests.CompletionActionLoopIsReportedAsACycle`).
- **109:** the cycleDate governing date is modelled as its own dimension (`~cycleDate`). If 109 defines it as an existing fact, map it in `RuleCondition.GoverningFact`.
- **200 (CLI / CI analyze gate):** run both `StructuralChecks.Run` and `DeepChecks.Run` and merge the findings. `AnalysisChecks.All` already lists both families for settings files.
- **203 (real catalog):** re-run `SpikeDraftsDeepAnalysisTests` against the real catalog. SA223 and SA241 only become meaningful with real `completionOutcomes` and Action scopes.

## Owner questions

- **OQ-111-1:** Is it right to exempt completion cycles through a CycleSchedule rule from SA223, as renewal chains?
- **OQ-111-2:** Gap severity is Warning (SA211, SA212 and SA219). Should a gap inside a Unique slot block publish (Error)?
- **OQ-111-3:** Should the gap check also report the null and "another code" classes when every rule of a slot tests a fact with `in`? It does not today: a value no rule handles is not a gap.
