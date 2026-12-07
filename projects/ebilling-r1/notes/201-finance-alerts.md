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
