# Dev trial plan (Phase 0)

> **Status:** 2026-12-23. **Step A approved by the owner and done: every check passed** ([results](step-a-results.md)). Step B is not approved: no Azure resource, no deploy.
> **Decided:** the first workflow is bulk document review (owner, 2026-12-23).
> **Question the trial answers:** can a Durable Task host run a 300-document review reliably, at a cost and speed worth adding a service to every customer environment?

## 1. What the first workflow does

A person picks up to 300 documents in a matter and a set of review questions. The server reviews the documents in parallel, one AI step each, then joins the answers into one table and a summary. A document that fails is listed as "not reviewed"; it never fails the whole run. The full product definition (questions, output, who sees it) is Phase 2's spec, not this trial.

## 2. What the research found

| Finding | Effect on the plan |
|---|---|
| **The AI allowance is the likely limit, not the host.** At an assumed 20,000 tokens per document, 300 documents need about 6 million tokens. The customer template gives gpt-4o 150,000 tokens per minute, so the best case is about 40 minutes with nothing left for interactive users, or 80 minutes at half | Measure real tokens per document early. The parallel cap matters more than host speed |
| **Scheduler price:** $0.003 per action (Consumption) or $0.685 per capacity unit per hour, about $500 a month (Dedicated). US West 2 list prices, Azure Retail Prices API, 2026-12-23; the pricing page confirms "per action" | A 300-document run is about 900 actions by our estimate (3 per document), so about $2.70. Dedicated pays off only above about 180 such runs a month per customer |
| **Consumption has no high availability** and keeps history 30 days at most; Dedicated needs 3 units for it, about $1,500 a month | Dev trial uses Consumption. The production choice is a Phase 1 owner decision |
| **The BFF shared job queue handles 5 messages at a time by default** | A 300-document run on it would hold up other background jobs. This workflow needs its own queue |
| **The contract has gaps for parallel work** (`DurableWorkflowContract.cs`): a step is not told which branch it is running, and nothing says which step a branch runs or when the join runs | Settle in Step A; consolidation-r1 makes the change after the 063 code move, so the two do not collide |
| **The contract types are inside the BFF, which the host must not reference** | The host is a generic runner: it sends "run step X, branch Y" and gets the outcome back. Only those two message types go to a shared library |
| **Azure:** the scheduler is offered in West US 2, where dev runs. The `Microsoft.DurableTask` provider is not registered in the subscription | Registering it is part of the Step B approval |
| **This PC has no Docker**, which Microsoft's scheduler emulator needs. GitHub's Ubuntu runners have it | Step A runs in-process tests here and the emulator in a GitHub Actions job |

## 3. Shape to try

**Durable Task SDK in a small container app**, not Durable Functions. Both use the same scheduler and allow the same workflow code. The container fits because Container Apps already runs intake's document engine on dev, scale-to-zero is supported, and the host needs only a queue as its entry point. The cost is that we set up monitoring and scaling ourselves. Durable Functions stays the fallback if that proves heavy.

1. The BFF checks access, creates the run record, and queues a start message.
2. The host starts the run and sends step messages to a dedicated BFF queue, never more than the cap at once.
3. The BFF runs each step, stores the result, and queues a completion message with ids and an outcome code.
4. The host records each completion, starts the next document, and sends the join step when all have ended.
5. The BFF writes the run record. The host never touches Dataverse, documents or the AI service.

## 4. Step A: no Azure, no AI cost

Host code with a stand-in for the BFF side. Synthetic ids only. The code stays on a trial branch and is not merged.

| Check | Passes when |
|---|---|
| 300 branches, then a join | One join, after all 300 have ended; totals agree |
| Parallel cap | Never more than the cap in flight (tested at 1, 5 and 20) |
| Host killed mid-run | Run resumes; no document is lost or counted twice |
| Completion delivered twice, or never | Second is ignored; a missing one times out and is listed as not reviewed |
| Some documents fail | Run completes and names them |
| Cancel mid-run | No new steps start; results that arrive late are dropped |
| Privacy | A scan of history, messages and logs finds only ids, counts, times and outcome codes |
| Sequential NDA-shaped workflow | Same outcomes as the contract's definition, including a wait for a person |
| Actions used | Measured, against the estimate of 900 |

**Output:** results note, the exact contract change, and a go or no-go for Step B.

## 5. Step B: on dev

Starts only after Step A passes, 063's runner core and the contract change are on master, and the owner approves this list:

| Needs approval | Detail |
|---|---|
| Azure | Register `Microsoft.DurableTask`; one Consumption scheduler with one task hub; one container app (scales to zero); two queues; one managed identity with rights to that task hub and those queues only |
| Shared environment | Reuse intake's `spaarke-intake-cae-dev`, if intake-r1 agrees; otherwise a new one |
| BFF | A step handler, off by default, deployed to dev by the release coordinator |
| Clean-up | Delete the trial's own Azure resources when the owner has the results |

A dedicated identity is proposed because the host needs none of the BFF's access. ADR-052 requires the owner's approval for that and for the scheduler; uac-r2 reviews both.

| Measure | Target |
|---|---|
| Host overhead per step (without AI time) | Under 2 seconds for 95 of 100 steps |
| 1,000 sequential runs with stand-in steps | All end with a defined outcome |
| 300 documents with stand-in steps | Completes; other background jobs keep their normal wait time |
| 50 synthetic documents with real AI steps | Tokens and time per document, for the capacity sum in §2 |
| Interactive AI use during that run | No throttling errors caused by it |
| Host and BFF restarted mid-run | Same results as Step A |
| Dataverse writes per run | Counted; no write per document unless needed |
| Cost | Scheduler charges within 20% of the measured actions times price |

**Spending limit:** stop and ask at $150 in total. The scheduler part should be under $50 (about five 300-document runs and 1,000 small runs).

**Synthetic documents only.** No customer document, and none of the restricted NDA test material.

## 6. Decision after the trial

- **Go to Phase 1** if every Step A check passes and Step B shows no lost work, no harm to interactive use, and a cost per customer the owner accepts.
- **Stop** if work is lost or duplicated, or if the AI allowance makes 300 documents too slow whatever the host does. In that case, more AI capacity is the first thing to buy, and a smaller limit on the BFF runner may be enough.

## 7. Access rules the product must meet (Phase 2, uac-r2 reviews)

- Only documents the person can open are included, checked at the start and again before each document's step.
- The joined answer can reveal what a restricted document says, so it is visible only to people who can open every document in it, unless uac-r2 agrees another rule.
- No user token leaves the BFF. How a step acts for the person who started it follows ADR-028.

## 8. Not checked yet

- Actual AI allowance on dev and in a customer environment; the figure above is the template's.
- Real tokens per document, and the action count: an estimate until measured. The action count is now measured on the emulator: 912 for 300 documents.

**Sources:** Microsoft Learn: Durable Task Scheduler (limits), billing, choosing a hosting model, scaling in Container Apps, developing with the emulator. Azure Retail Prices API. Repository: ADR-052, `DurableWorkflowContract.cs`, `ServiceBusOptions.cs`, `infrastructure/bicep/modules/openai.bicep`.
