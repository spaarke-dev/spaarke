# Task 064c-1: one resolver and `renewalInstruction.belowFromPeriod` (fact contract 1.6.0)

Branch `ip-r1/task-064c`, from the shape commit 0407001393. Built from `task-064c-shape.md` section 4 and its section 9 row, with the uac-r2 and rules-engine rulings of 2026-12-22 that bear on this slice (OQ-9 version 1.6.0; OQ-10 nested, at most 3 deep, a null from-period applies to every period; E-2 / 405f reads it).

## What changed

| File | Change |
|---|---|
| `Services/Ip/IpFactReadModel.cs` | `IpFactCodes.InstructionFor(levels, period)` and `IpFactCodes.InstructionChain(levels)`: THE resolver. New records `IpInstructionLevel`, `IpInstructionAt`, `IpInstructionChain`; `MaxInstructionDepth = 3`. The fact document's private `RenewalInstruction(right, parent, family)` now builds from `InstructionChain` and adds `belowFromPeriod`. `ContractVersion` is `1.6.0` |
| `Services/Ip/Renewals/IpRenewalDecisionRules.cs` | `IpRenewalStandingFacts.InstructionLevels` (the three levels in order). `StandingDecisionOf` calls `InstructionFor`: its private right/parent/family selection is gone |
| `notes/ip-fact-contract-v1.md` | 1.6.0: title, status, version constants, section 1.12 (member, the one reading rule), the example, the 1.6.0 change-log row |
| tests | `tests/unit/domain/Ip/IpInstructionResolverTests.cs` (new), `IpFactReadModelTests.cs`, `tests/integration/contract/Api/Ip/IpFactEndpointsContractTests.cs` (version) |

The two private copies the shape names were the only ones: `IpFactReadModel.RenewalInstruction` and `IpRenewalDecisionRules.StandingDecisionOf`. Grep over `src/` for the level names, `RenewalInstruction` and `FromPeriod` finds no other resolution. The engine's `CyclePlanner` reads the document (`asset.renewalInstruction.*`) and is rules-engine's (405f). The remaining 064c users of the resolver (governed set, W3 cross-check, job) do not exist yet and will call it.

### The rule (one place)

For period N: the first level in the order RIGHT, PARENT, FAMILY that holds an instruction (any non-null option value, including an unknown one, which reads as `ASK`) and whose from-period is null or at most N. A level that holds an instruction but starts after N passes the period to the next level up. No level qualifies: `ASK`, source `DEFAULT`. At most `MaxInstructionDepth` (3) levels holding an instruction are read; a longer list is cut at the third, the same way in `InstructionFor` and `InstructionChain`.

### Two design points the shape left open (both stated in contract section 1.12)

1. **Where the chain ends.** The shape says `belowFromPeriod` is null when the from-period is null or 1, "otherwise the resolution for periods below fromPeriod, built by the same rule from the remaining levels". It does not say what the node is when the level starts late and no level above holds an instruction (for example the family alone, from period 6). Adding a `DEFAULT` node would make three late levels four nodes deep and break "at most 3". Chosen: the chain ends (null) and the contract states that the periods before the last level's from-period then resolve `ASK (DEFAULT)`; the default is not a level. A reader that walks the chain and finds nothing covering N answers `ASK`. This is the only reading that keeps the depth at 3 for right + parent + family. If rules-engine wants an explicit terminal node, the cap becomes 4 (a one-line change in `MaxInstructionDepth` plus the chain's tail) and the contract text changes with it.
2. **Resolver input.** The shape names `InstructionFor(IpRenewalStandingFacts, period)`. The core takes an ordered list of levels (`IpInstructionLevel`), so the depth cap is a property of the resolver (and testable) and the fact document, which holds `IpFactRight` / `IpFactFamily` and no `IpRenewalStandingFacts`, uses the same code. `IpRenewalStandingFacts.InstructionLevels` is the adapter W5 uses. The service start per level is on `IpRenewalStandingFacts` since review pass 1 (below). Set-on per level is not: nothing in 064c-1 reads it; it belongs to 064c-2 (set-on, citation) and is listed there.

## Before and after (behaviour)

W5's derivation was proven unchanged on every input except the one the shape changes. Method: before the switch (commit d7c15a6420) a characterization test copied the 1.5.0 derivation as an oracle and compared it with `StandingDecisionOf` over the whole input space: the right, parent and family each take 6 instruction values (none, PAY_AUTO, ASK, DO_NOT_RENEW, PAID_OTHER_CHANNEL, an unknown value) x 4 from-periods (none, 1, 3, 5), periods 1 to 6: 24 x 24 x 24 x 6 = 82,944 inputs. It passed on the old code. After the switch the same test still passes on every input where the 1.5.0 answer is kept, and a second test pins the new answer for all 82,944 against an independently written statement of the rule.

| Input | 1.5.0 | 1.6.0 |
|---|---|---|
| The first level holding an instruction covers the period (no from-period, or period at or past it) | its decision | unchanged |
| Only one level holds an instruction; the period is before its from-period | nothing decided (`no_standing_decision`) | unchanged (ASK by default) |
| A level holds an instruction, the period is before its from-period, a LOWER level also holds one | nothing decided | **the lower level's instruction applies**: PAY_AUTO / DO_NOT_RENEW decides, with that level as `instructionSource`; ASK or PAID_OTHER_CHANNEL decides nothing |
| Fact document: `code`, `source`, `fromPeriod`, `serviceStartDate` | the supplying level's | unchanged (pinned over 4^3 x 2^3 = 512 documents) |
| Fact document: `belowFromPeriod` | absent | `{ code, source, fromPeriod, serviceStartDate, belowFromPeriod }` or null |
| `contractVersion` | 1.5.0 | 1.6.0 |

The changed row is a W5 behaviour change by design (shape section 4: "a W5 behaviour change"). It affects only a standing decision for a period before a level's from-period when a lower level holds an instruction. Nothing runs live.

## What 405f reads (exact JSON)

`renewalInstruction` in the fact document, contract 1.6.0. Members are always present; a null is a JSON `null`. After `IpFactDocument.Read` the nested levels flatten to `asset.renewalInstruction.belowFromPeriod.code`, `...belowFromPeriod.source`, `...belowFromPeriod.fromPeriod`, `...belowFromPeriod.belowFromPeriod.code` and so on (a null node is a held null fact); a test pins this.

Three levels (right PAY_AUTO from 7, procedural parent DO_NOT_RENEW from 4, family PAY_AUTO from 2; periods: 1 ASK, 2-3 PAY_AUTO (family), 4-6 DO_NOT_RENEW (parent), 7+ PAY_AUTO (right)):

```json
"renewalInstruction": {
  "code": "PAY_AUTO", "source": "RIGHT", "fromPeriod": 7, "serviceStartDate": "2027-01-01",
  "belowFromPeriod": {
    "code": "DO_NOT_RENEW", "source": "PARENT", "fromPeriod": 4, "serviceStartDate": null,
    "belowFromPeriod": {
      "code": "PAY_AUTO", "source": "FAMILY", "fromPeriod": 2, "serviceStartDate": "2024-01-01",
      "belowFromPeriod": null
    }
  }
}
```

Single level, applies to every period (no from-period, or from-period 1), and the default:

```json
"renewalInstruction": { "code": "PAY_AUTO", "source": "RIGHT", "fromPeriod": null, "serviceStartDate": null, "belowFromPeriod": null }
"renewalInstruction": { "code": "ASK", "source": "DEFAULT", "fromPeriod": null, "serviceStartDate": null, "belowFromPeriod": null }
```

A single late level (family DO_NOT_RENEW from 3, nothing above): `belowFromPeriod` is null and periods 1-2 are `ASK (DEFAULT)`.

How to read it for the planner's first term N: take the top; if its `fromPeriod` is null or N >= `fromPeriod`, the answer is `code` / `source`; else descend into `belowFromPeriod` and repeat; run out of nodes: `ASK`. This is exactly `IpFactCodes.InstructionFor`. `serviceStartDate` is on every node and is that node's own: use the one on the node the walk stopped at. The depth is at most 3 nodes (top + 2 nested). A new-intent `StandingDecision` (405f/064c-4) is the planner's mapping of that reading: PAY_AUTO, DO_NOT_RENEW, PAID_OTHER_CHANNEL as the code, `NONE` for ASK / DEFAULT / MONITOR_ONLY.

## Mutants

Each mutant applied to production code on top of commit a40aca299c, then the four affected test classes run (`IpInstructionResolverTests`, `IpFactReadModelTests`, `IpRenewalStandingRulesTests`, `IpFactEndpointsContractTests`: 181 tests, all pass unmutated); the file restored with `git checkout --` after each.

| Mutant | Tests that fail |
|---|---|
| The resolver skips the next level up (skips the level after a non-covering one) | 10 |
| Below the from-period undecided in the resolver (reads the first holding level only; the 1.5.0 behaviour) | 12 |
| From-period compared off by one: `period > from` | 14 |
| From-period compared off by one: `period >= from - 1` | 13 |
| Depth not capped (no `Take(3)`) | 1 |
| The fact document resolves family before right (order reversed) | 8 |
| M10, fact document: `belowFromPeriod` always null (undecided below) | 6 |
| M10, W5: first holding level only (undecided below) | 8 |
| M10 side: W5 levels in the wrong order (family first) | 19 |
| The nested level drops its own `belowFromPeriod` (three levels collapse to two) | 4 |
| The chain gives a from-period-1 level a level below it | 2 |
| `ContractVersion` left at 1.5.0 | 10 |

The shape lists one mutant for 064c-1: M10 ("below-from-period still undecided in one of the four users of the resolver"). Two of the four users exist in this slice (the fact document and W5) and both are killed above; the governed set, W3's cross-check and the job do not exist yet and their tests come with their slices. The depth-cap mutant is killed by one test (`TheDepth_IsCappedAtThree_ForTheChain_AndForTheResolution`), which asserts both the chain depth and the resolution on a five-level list; production only ever passes three levels, so no other test can see a cap.

## Counts and runs

Head a40aca299c, 2026-12-22, `-p:NuGetAudit=false`, build 0 errors.

| Run | Result |
|---|---|
| `Sprk.Bff.Api.Tests`, full | 70,448 passed, 51 failed, 47 skipped |
| The failed classes, rerun | 661 passed, 0 failed |
| `Spaarke.ArchTests`, full | 3,915 passed, 0 failed |

The full run shared the machine with other sessions' suites (CPU at 100%). 49 of the 51 failures were a cancelled host start (`TaskCanceledException`), one was a timeout, and one was the Compose fidelity gate (`ComposeFidelityGateHarnessTests`). None is an IP or renewal test, and all passed on the rerun. There is no single full run with 0 failures at this head.

## Left for later slices (noticed, not done)

- Set-on per level on `IpRenewalStandingFacts` (064c-2/064c-3: a new column read by `StandingFactsAsync`).
- `IpRenewalDecisionWriter` class doc and the contract's section 3.6 still describe W5's standing derivation without "next level up" wording beyond the contract change log; the 064c-3 notes should restate W5's derivation when W5 changes next.
- The unmutated build needed `-p:NuGetAudit=false`: `Sprk.Bff.Api.Tests` restore fails with NU1903 (YamlDotNet 8.1.0, high severity, transitive through `Sprk.Provisioning.ControlPlane.Core`) because warnings are errors. It is on the branch before this work; not touched here.

## Review pass 1, uac-r2, 2026-12-22

### Findings and fix

| Finding | Required | Fix |
|---|---|---|
| F1 | The renewal service start date belongs to the level that covers the period, in the document and in W5 | `IpInstructionLevel`, `IpInstructionAt` and `IpInstructionChain` carry the level's own date, so the one resolver (`IpFactCodes.InstructionFor` / `InstructionChain`) gives both readers the level AND its date. The document has `serviceStartDate` on every level. `IpFactCodes.IsBeforeServiceStart(at, dueDate)`, beside the resolver, is the one date rule. The resolver's codes, sources and from-periods are unchanged (the 82,944-input tests still pass) |
| F3 | One test through both real read paths | `IpRenewalInstructionLevelsReadersTests` stores a case's rows once and reads them through `IpFactSource.ReadAsync` and W5's `StandingFactsAsync`; instruction, level and date must agree for periods 1 to 12 and equal the case. The in-memory Dataverse returns only the columns a query names |
| Minor | The "Reading `renewalInstruction`" paragraph follows the fact table | Moved below the `parent.lastPaidPeriod` row in contract section 1.12 |

Contract 1.6.0 has not been released, so it was updated in place (sections 1.12, 1.13, 3.6 and the change log).

### W5's service start rule

After the scope check, for the instruction `InstructionFor` gives the period:

| Covering instruction | Covering level's service start | Due date of the trusted row | Result |
|---|---|---|---|
| `PAY_AUTO` | none | any | as before |
| `PAY_AUTO` | set | on or after it | `PAY_AUTO`, as before |
| `PAY_AUTO` | set | before it | `NotDecided`, `ip_renewal.no_standing_decision`; no record, no write |
| `PAY_AUTO` | set | none | the same |
| anything else | any | any | as before |

`StandingFactsAsync` reads the date in its three existing queries (right, parent, family): added columns, no added query.

**A re-send when the row already holds a standing pay and the period is now before the service start.** W5 derives nothing, so it answers `NotDecided` / `ip_renewal.no_standing_decision` before it judges the row (without the change of date it answers `AlreadyWritten`). No record, no transaction, and the row keeps its pay and its "Instructed to pay" pipeline. Nothing wrong is newly written, and nothing is undone: re-judging a stored standing decision is 064c-3's. Pinned by `AReSend_WhenTheRowHoldsAStandingPay_AndTheServiceNowStartsLater_WritesNothing_AndLeavesTheRowAsItIs`.

### Shared cases

`tests/fixtures/ip-renewal-instruction-levels/cases.json` (56 cases, 148 periods) and its README are the one table for this project and the rules engine (405f). IP's tests drive both the reader test and W5's full standing write (`TheStandingPath_WritesTheCasesDecision_OrNothingWhenItIsUndecided`) from it. An empty table, a case with no periods, a duplicate id, or a `reason` that the case's own data does not give fails the test. The optional `planner` member is ignored. Beyond the four agreed reasons the resolver has two real undecided causes, so the README lists them too: `PAID_OTHER_CHANNEL` and `UNKNOWN_CODE`.

### Requirements that follow

- **064c-1 goes live only behind the renewal switch, and together with engine 405f.**
- **The document a person is shown can differ from the instruction applied.** Someone without access to the parent right may be shown a different instruction from the one W5 applies (contract 1.14a, hidden looks like absent). The screen (064c-5) must say that a higher level may not be visible, without naming the parent.
- **ASK, or an unknown value, on the right from period N applies only from N.** Earlier periods are the next level's, so they are no longer held back; and a period that is open and undecided can be decided when the engine sends it again. Both follow from the agreed rule.

### Before and after

The tests were written first and run on the code with only the new record members added (compiled, no behaviour): 72 of 494 failed, all of them this change's: the reader test for 43 of 56 cases, the W5 write for 25 of 148 periods, the re-send test, and 3 pinned-shape tests in `IpFactReadModelTests`. After the fix: 494 passed, 0 failed.

### Mutants

Each run alone against commit 56332bc51b: the six affected classes, 494 tests, all passing unmutated. They were compiled into one build behind an environment switch and turned on one at a time; (a) to (d) were first run as separate builds and failed the same number of tests. The sources were then restored from the commit. All 19 are killed.

| Mutant | Tests that fail |
|---|---|
| (a) document: the family's from-period dropped | 9 (5 reader, 0 W5 write, 4 other) |
| (b) document: the right's from-period dropped | 36 (30 reader, 0 W5 write, 6 other) |
| (c) document: the parent's from-period dropped | 16 (11 reader, 0 W5 write, 5 other) |
| (d) W5: the parent's from-period dropped | 31 (11 reader, 20 W5 write, 0 other) |
| (e) W5: the family's from-period dropped | 9 (5 reader, 4 W5 write, 0 other) |
| (f) `serviceStartDate` empty when the parent or family supplies the top | 6 (6 reader, 0 W5 write, 0 other) |
| (g) nested `serviceStartDate` member removed | 33 (30 reader, 0 W5 write, 3 other) |
| (g) nested `serviceStartDate` always null | 15 (15 reader, 0 W5 write, 0 other) |
| (h) W5's date check removed | 50 (24 reader, 26 W5 write, 0 other) |
| (i) `<` to `<=` in the date check | 12 (6 reader, 6 W5 write, 0 other) |
| (j) no due date treated as allowed | 4 (2 reader, 2 W5 write, 0 other) |
| (k) W5 uses the top's date for a nested period | 30 (14 reader, 16 W5 write, 0 other) |
| also: the date check applied to every instruction, not only pay | 5 (2 reader, 3 W5 write, 0 other) |
| also: W5 drops the right's date | 17 (10 reader, 7 W5 write, 0 other) |
| also: W5 drops the parent's date | 16 (8 reader, 8 W5 write, 0 other) |
| also: W5 drops the family's date | 25 (14 reader, 11 W5 write, 0 other) |
| also: W5 drops the right's from-period | 84 (29 reader, 55 W5 write, 0 other) |
| also: W5 does not name the date column in the parent query | 8 (8 reader, 0 W5 write, 0 other) |
| also: W5 does not name the date column in the family query | 14 (14 reader, 0 W5 write, 0 other) |

### Runs

At commit 56332bc51b, `-p:NuGetAudit=false`, build 0 warnings, 0 errors. One suite at a time.

| Run | Result |
|---|---|
| `Sprk.Bff.Api.Tests`, every IP, fact, planner and rules-reader namespace | 5,868 passed, 0 failed |
| `Spaarke.Rules.Tests`, full | 2,662 passed, 0 failed |
| `Spaarke.ArchTests`, full | 3,915 passed, 0 failed |

The full unit suite was not run (the review brief excludes it), and the publish size was not measured (no package, registration or new production file).

### Noticed, not changed

- The date compared is the row's stored due date, which the engine rolls to a working day (`CycleScheduleEvaluator`: `DueDate = due.Rolled`); the planner's own service start test (`CyclePlanner`, `PaidOtherChannel`) uses the unrolled date. When a service start date falls between the two, the engine says "paid by another channel" and W5 records a pay. For the rules engine to settle in 405f; the shared cases use one date for both.
