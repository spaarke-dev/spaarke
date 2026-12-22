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
2. **Resolver input.** The shape names `InstructionFor(IpRenewalStandingFacts, period)`. The core takes an ordered list of levels (`IpInstructionLevel`), so the depth cap is a property of the resolver (and testable) and the fact document, which holds `IpFactRight` / `IpFactFamily` and no `IpRenewalStandingFacts`, uses the same code. `IpRenewalStandingFacts.InstructionLevels` is the adapter W5 uses. The shape's other additions to `IpRenewalStandingFacts` (service start and set-on per level) are not made here: nothing in 064c-1 reads them, and adding them means changing which columns `StandingFactsAsync` reads. They belong to 064c-2 (set-on, citation) and are listed there.

## Before and after (behaviour)

W5's derivation was proven unchanged on every input except the one the shape changes. Method: before the switch (commit d7c15a6420) a characterization test copied the 1.5.0 derivation as an oracle and compared it with `StandingDecisionOf` over the whole input space: the right, parent and family each take 6 instruction values (none, PAY_AUTO, ASK, DO_NOT_RENEW, PAID_OTHER_CHANNEL, an unknown value) x 4 from-periods (none, 1, 3, 5), periods 1 to 6: 24 x 24 x 24 x 6 = 82,944 inputs. It passed on the old code. After the switch the same test still passes on every input where the 1.5.0 answer is kept, and a second test pins the new answer for all 82,944 against an independently written statement of the rule.

| Input | 1.5.0 | 1.6.0 |
|---|---|---|
| The first level holding an instruction covers the period (no from-period, or period at or past it) | its decision | unchanged |
| Only one level holds an instruction; the period is before its from-period | nothing decided (`no_standing_decision`) | unchanged (ASK by default) |
| A level holds an instruction, the period is before its from-period, a LOWER level also holds one | nothing decided | **the lower level's instruction applies**: PAY_AUTO / DO_NOT_RENEW decides, with that level as `instructionSource`; ASK or PAID_OTHER_CHANNEL decides nothing |
| Fact document: `code`, `source`, `fromPeriod`, `serviceStartDate` | the supplying level's | unchanged (pinned over 4^3 x 2^3 = 512 documents) |
| Fact document: `belowFromPeriod` | absent | `{ code, source, fromPeriod, belowFromPeriod }` or null |
| `contractVersion` | 1.5.0 | 1.6.0 |

The changed row is a W5 behaviour change by design (shape section 4: "a W5 behaviour change"). It affects only a standing decision for a period before a level's from-period when a lower level holds an instruction. Nothing runs live.

## What 405f reads (exact JSON)

`renewalInstruction` in the fact document, contract 1.6.0. Members are always present; a null is a JSON `null`. After `IpFactDocument.Read` the nested levels flatten to `asset.renewalInstruction.belowFromPeriod.code`, `...belowFromPeriod.source`, `...belowFromPeriod.fromPeriod`, `...belowFromPeriod.belowFromPeriod.code` and so on (a null node is a held null fact); a test pins this.

Three levels (right PAY_AUTO from 7, procedural parent DO_NOT_RENEW from 4, family PAY_AUTO from 2; periods: 1 ASK, 2-3 PAY_AUTO (family), 4-6 DO_NOT_RENEW (parent), 7+ PAY_AUTO (right)):

```json
"renewalInstruction": {
  "code": "PAY_AUTO", "source": "RIGHT", "fromPeriod": 7, "serviceStartDate": "2027-01-01",
  "belowFromPeriod": {
    "code": "DO_NOT_RENEW", "source": "PARENT", "fromPeriod": 4,
    "belowFromPeriod": {
      "code": "PAY_AUTO", "source": "FAMILY", "fromPeriod": 2,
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

How to read it for the planner's first term N: take the top; if its `fromPeriod` is null or N >= `fromPeriod`, the answer is `code` / `source`; else descend into `belowFromPeriod` and repeat; run out of nodes: `ASK`. This is exactly `IpFactCodes.InstructionFor`. `serviceStartDate` is the TOP's only; a nested node has none (the engine's service-start rule stays on the supplying level). The depth is at most 3 nodes (top + 2 nested). A new-intent `StandingDecision` (405f/064c-4) is the planner's mapping of that reading: PAY_AUTO, DO_NOT_RENEW, PAID_OTHER_CHANNEL as the code, `NONE` for ASK / DEFAULT / MONITOR_ONLY.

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

- Service start and set-on per level on `IpRenewalStandingFacts` (064c-2/064c-3: they need new columns read by `StandingFactsAsync`).
- `IpRenewalDecisionWriter` class doc and the contract's section 3.6 still describe W5's standing derivation without "next level up" wording beyond the contract change log; the 064c-3 notes should restate W5's derivation when W5 changes next.
- The unmutated build needed `-p:NuGetAudit=false`: `Sprk.Bff.Api.Tests` restore fails with NU1903 (YamlDotNet 8.1.0, high severity, transitive through `Sprk.Provisioning.ControlPlane.Core`) because warnings are errors. It is on the branch before this work; not touched here.
