# Task 405af: the source id of an Action that records that a Task's date has passed

`CompletionActionEnqueuer.RecordMissAsync` records one Action per Task and due date ("Task date passed"), filed under the Task's source Action. Since this task its one create also keeps the id of that source Action, as a completion Action's create does since 405h slice 4.

## Before

- The create had the source Action in its link and in its seal, and no id in its provenance.
- The right check of a close or confirm (`ClosureRight`) answered `source_action_unproven` for a Task that such an Action raised, once the Action's own source Action was deleted.

## What changed

- `RecordMissAsync` sets `EngineEventCreate.KeepsSourceActionId` in its create, under its own key and beside a held one. The creator writes the id from the value that goes into the link and the seal, on the `sprk_sourceaction` entry of `sprk_fieldprovenance`.
- `SourceDeletedAction.AskToCompareRightsAsync`, which the right check of a close or confirm alone asks, accepts such an Action by the same proof. No code of the proof changed: the Action has a right, a key, a type and a base date, no member and no block, and its seal must be the seal of its values with that id. The answer is used to compare the right and for nothing else.
- A different id answers `rules.closure.right_link_mismatch`; a missing one `rules.closure.source_action_unproven`. Both codes existed.
- Rows without the id stay as they are. Nothing adds it later: a re-run resumes the Action and does not write it.
- `EngineRowSealGuardTests`: the list of who may ask a create to keep the id has a second entry, `RecordMissAsync`. No other list changed. The path of a Task whose date passed still never leads to the question itself (`NoOtherPath_LeadsToTheQuestion`).

## Decisions

- The evaluation of such an Action is not extended. It asks the period's question, which answers `source_link_empty` before anything is read. What differs: with the id, the refused evaluation now leaves the one review item that a completion Action of no renewal period leaves, because `SourceDeletedAction.IsAbout` looks for the entry. Without the id it is refused as before, with no run row. The words of that item are true for it: nothing was planned from this Action, so check the matter or right and create the Tasks that are still needed by hand. The log words of that refusal and the description of the item's kind name both kinds of Action; the stored kind keeps its name (`CompletionActionUnproven`).
- The id is a candidate only. It is in no log, answer or code.

## Tests

- `TaskMissedTests`: `APassedDeadline_RecordsItsTaskMissedAction_AndEnqueuesItsEvaluation` (the id in the create), `ItsDeletedSource_IsRecognisedThroughTheIdOfTheCreate` (the row the real create body gives, both keys; a different and a missing id), `AnActionWithoutTheId_IsNeverGivenOne`.
- `ClosureSourceDeletedTests`: a close and a confirmation for the Action of a passed date: accepted, another request right, another right of the Action, each refused form, a source that exists, one that cannot be read.
- `EvaluateActionJobHandlerSourceDeletedTests.AnActionOfAPassedDate_PlansNothing_AndHasThatItem`.
- The test store of the miss sweep (`MissWorld`) now keeps the provenance of the create's body.

## Seeds

One production change at a time in a scratch copy, restored byte for byte. Filter: `TaskMissedTests`, `ClosureSourceDeletedTests`, `EvaluateActionJobHandlerSourceDeletedTests`, `CompletionActionEnqueuerTests` (258 tests, all pass without a seed).

| Seed | Fail | Caught by |
|---|---|---|
| The create does not keep the id | 3 | `APassedDeadline_...`, `ItsDeletedSource_IsRecognisedThroughTheIdOfTheCreate` |
| The creator writes another value than the link's | 6 | the same, and the completion Action's tests |
| The wider question takes a renewal period's completion Action only | 30 | `ItsDeletedSource_...`, the close and confirmation for both other kinds of Action |
| The id is not held against the seal | 22 | `ItsDeletedSource_...`, `ARefusedActionOfAPassedDate_ClosesNothing`, and the same for a completion Action |
| A missing id has the reason of a different one | 29 | the same |
| Whether the source Action exists is not asked | 47 | `AnEmptyLink_WhileTheSourceExists_IsRefused_OnEachRequest`, the unreadable sources |
| The period's question takes such an Action too | 6 | `ItsDeletedSource_...`, `AnActionOfAPassedDate_PlansNothing_AndHasThatItem`, and the tests of an ordinary completion Action |
| A re-run writes the id on an Action that has none | 1 | `AnActionWithoutTheId_IsNeverGivenOne` |
