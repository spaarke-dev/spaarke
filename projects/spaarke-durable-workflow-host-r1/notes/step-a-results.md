# Trial Step A: results (2026-12-23)

> **Verdict: go for Step B, when its conditions hold (§6).** Every Step A check passed on Microsoft's scheduler emulator.
> **Not shown by Step A:** speed on Azure, real AI steps, Service Bus, and the effect on interactive users. Those are Step B's job.
> **Approved by the owner 2026-12-23:** Step A only. No Azure resource was created, no AI call made, nothing deployed or merged.

Code: branch `trial/durable-host-step-a`, commit `b86778d3a5`, folder `projects/spaarke-durable-workflow-host-r1/spike/` (about 1,260 lines with tests; not for merge). Evidence: [GitHub run 51511823470](https://github.com/spaarke-dev/spaarke/actions/runs/51511823470), 18 of 18 emulator tests. The same 16 scenarios, without the two process-kill cases, also pass on a PC with no Docker.

## 1. The checks

| Check (plan §4) | Result |
|---|---|
| 300 documents, then one join | Passed. One join, after all 300 |
| Parallel cap | Passed. The most open at once was exactly 1, 5 and 20. See the limit in §4 |
| Host killed mid-run | Passed. Three kills in one run, and one kill with the host down for three times the step time-out: nothing lost or counted twice |
| Answer twice, late, or never | Passed. A repeat is ignored; a missing or late one is listed as not reviewed, or asked for again if the run allows it |
| Some documents fail | Passed. The run completes and names each with a code |
| Cancel mid-run | Passed. At most the steps already on their way were sent; late answers dropped; the finished ones are counted |
| Privacy | Passed. Every stored value in a run's history was checked to be an id, code, time or count; messages and the host's log were searched for planted text |
| NDA-shaped workflow, in order | Passed with the real step list, external jobs, a wait for a person, a decline, and a hold with re-drive |
| Actions used | **912 for 300 documents** (estimate 900), about **$2.74** at the $0.003 list price. The NDA shape uses 57 |

The action count comes from the run's history, using Microsoft's published definition. The real meter is checked in Step B. A long run, time-outs and retries add a few.

## 2. What it taught us

An independent review of the first version found faults that its passing tests had missed. The faults in the host were fixed. Seven fixes were then undone one at a time, and each time a test failed. One has no test: the end-of-run notice is now retried for about a day instead of nine minutes. The production host must keep these rules:

1. **A late timer is not a time-out.** After downtime the timer fires before the queued answers are read. Without a rule for this, the test run wrote off 20 finished documents.
2. **A queue outage must delay the run, not fail its documents.** Sends are retried with growing gaps for about an hour, and the document keeps its place.
3. **A cancel can overtake its start,** and the scheduler drops events for a run that does not exist. The cancel must be delivered again until the run exists.
4. **An old attempt's failure must not end the new attempt.** Its success may.
5. **Two waits can share an id** (a decision's id may be the run's id), so a wait is matched by step as well.
6. **Exception text is stored in history** unless the host replaces it with a code.
7. **A file name must not pass as an id.** Branches are record ids only.

## 3. Contract change needed

For consolidation-r1, after the 063c move, in `DurableWorkflowContract.cs`. Nothing here applies to workflows on the BFF runner.

| Gap | Change |
|---|---|
| Nothing says which step a branch runs or when the join runs | `DurableStepDefinition` gets `PerBranch` (default false). The step after a fan-out must be `PerBranch`; the next step is the join and runs once, after all branches have ended. The definition refuses any other order |
| A step is not told its branch | `DurableStepContext` gets `Branch` |
| The join is not told what is missing | `DurableStepContext` gets `NotCompletedBranches` (branch and code) |
| A held branch: does it hold the run? | No. It is listed as not completed. Only a step outside a fan-out holds the run |
| Branch names are free strings | Record ids only, no repeats, at most 1,000 |
| How a wait ends is not in the contract, including "declined" | A wait end carries step, branch, attempt, external id, and an outcome: completed, declined or held. Declined ends the run as cancelled, as intake does today |
| After `WaitUntil`, is the step finished or called again? | Called again, with the next attempt number |

The shared library holds **four** message types, not the two first assumed: start, step, signal (answer, wait end, cancel, re-drive) and run notice. Step results stay in the BFF; the host only learns the outcome.

## 4. A limit the host cannot enforce

When a step times out, the host frees its place while the BFF may still be working on it. The host's cap is therefore a target. **The hard limit on AI use must be the BFF queue's own setting for how many messages it handles at once.** The step time-out must also cover the time a message waits in that queue.

## 5. Not tested

- Two or more runs at once, and a cap per customer across runs.
- More than one host instance; replacing the host version while runs are open.
- A person's decision inside a branch. Propose not allowing it.
- The host-side duplicate check of a real Service Bus queue: no repeated send occurred in the kill tests.
- A run lasting many minutes, or its history at that length. Emulator runs lasted seconds.

**Tooling:** the preview in-process test engine (0.2.3) works with .NET 10 and scheduler packages 1.28.0, but returns no history and is slow on small machines. Use it for quick local runs; the emulator in GitHub Actions is the check that counts.

## 6. Before Step B

1. 063c and the contract change (§3) are on master. 063c waits for intake's "Phase 1 closed".
2. intake-r1 agrees to share its dev container environment.
3. uac-r2 reviews the host's identity.
4. The owner approves the Azure list in plan §5, with its $150 limit.

Step B adds to the plan's list: the cap per customer with two runs at once, two host instances, and replacing the host mid-run.

**Trial branch:** keep it until Step B starts from it, then delete it.
