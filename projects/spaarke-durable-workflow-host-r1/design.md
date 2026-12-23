# Spaarke Durable Workflow Host R1 — Design (draft for the owner)

> **Status:** v0.2, 2026-12-23. Draft. The owner decided that the host is its own project, this one. Nothing is approved to build, and the project is not registered on the board yet.
> **Written by:** `spaarke-ai-platform-consolidation-r1`, at the owner's request ("let's get this project defined and ensure coordinated with the rules-engine-r1 project").
> **Governing rules:** ADR-052 (two durable hosts, one contract), [`SPAARKE-AI-PLATFORM-MODEL.md`](../../docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md) §0.2.

## 1. Why this project exists

Some Spaarke AI work needs many steps at once, then one combined answer: review 300 data-room documents, compare one term across 80 contracts, analyse 60 prior-art references. The BFF durable runner cannot do this. By design it runs steps one after another, with no parallel branches and no timers.

ADR-052 already names the place for this work: **Durable Task, in its own host**. On 2026-12-06 that host was assigned to the rules engine project. It has no builder today:
- the rules engine's design made Durable Task conditional on a volume test;
- on 2026-12-23 the owner decided that its docket build and impact preview run in a separate **Container Apps Job**, and that Durable Task is not needed for them (`projects/spaarke-rules-engine-r1/notes/volume-sizing.md` §3).

The owner made the host its own project on 2026-12-23. Its first user is AI work, not rules work.

## 2. What exists

| Piece | State |
|---|---|
| Host-neutral workflow contract (steps, arguments, waits, cancel, results) | On master: `Services/Ai/PublicContracts/DurableWorkflowContract.cs` |
| Each workflow declares its host and shape; the build checks it | On master |
| One run record for both hosts | `sprk_playbookrun`, through `PlaybookRunRecordStore` |
| BFF durable runner | Live for intake; made general by consolidation-r1 task 063 |
| Durable Task code, packages, Azure resources | **None** |

## 3. Which host for which work

| Work | Host |
|---|---|
| Steps in order, waits of any length | BFF durable runner |
| Parallel AI steps then a join; durable timers; volume above the runner's cap | **This host** |
| One heavy checkpointed batch, or a custom runtime | Container Apps Job |

Rules engine builds and previews stay in their own job. **The rules engine is not a first user, and its volumes must not be used to justify this host** (rules-engine-r1, 2026-12-23).

## 4. Goal and non-goals

**Goal:** a workflow written against the existing contract can declare the Durable Task host and run there. Callers see the same start, status, cancel and result as today.

**Non-goals:** a second contract, run record or status API; moving intake or any sequential workflow; moving AI, Dataverse or document access out of the BFF; a workflow designer; agents that choose their own next step.

## 5. Proposed shape

1. **Durable orchestrates, the BFF executes** (ADR-052). The host holds the order, the parallel branches, the timers and the waits. Each AI or data step is a Service Bus job to a BFF handler, and its result returns as an event.
2. **References only.** No document text or prompt enters orchestration state (ADR-004, ADR-015).
3. **Own deployable,** which must not reference `Sprk.Bff.Api`. One task hub per customer environment.
4. **Limits on parallel work.** Each run and each customer has a cap on parallel AI steps, so a large run cannot use up the Azure OpenAI allowance that interactive users need.
5. **Identity:** app-only, reusing the environment's managed identity. No user token leaves the BFF. Acting for a user follows ADR-028 and needs security sign-off.
6. **Off by default,** behind a kill switch, until a customer needs it.

**To settle in the spike:** Durable Functions or the Durable Task SDK in a container. A container may suit us better, because Container Apps is already in use for the document engines.

## 6. When to build

**Recommendation: approve this definition and run the spike when the first workflow is chosen. Do not deploy a host before then.** It adds one more service to deploy, monitor and pay for in every customer environment.

Build starts when one of these is true:
- the owner approves a workflow that needs parallel AI steps;
- consolidation-r1 task 067 measures that real volume exceeds the runner's cap;
- a workflow needs a durable timer.

| Candidate first user | Fit | Note |
|---|---|---|
| Data-room or bulk document review | Strong | The clearest case; no project owns it yet |
| Key-term compare across many agreements (contracts-r2 task 022) | Medium | Planned on the BFF runner. Moves only if large sets are too slow there |
| Prior-art analysis (patents project) | Medium | First version runs in order, over a short list of references |
| Rules engine docket build and impact preview | None | Decided: Container Apps Job |

## 7. Phases

| Phase | Work | Gate |
|---|---|---|
| 0. Spike | One NDA-shaped and one parallel workflow on dev; measure time per step, throughput at about 1,000 runs, Dataverse writes, cost per environment, recovery after a crash | Owner approves the Durable Task Scheduler resource (ADR-052) |
| 1. Host | Deployable, infrastructure, identity, monitoring, provisioning step, step dispatch and return, parallel limits | Owner decision on spike results; ADR-028 sign-off |
| 2. First workflow | The chosen workflow, with a parity test against the contract | Its own acceptance tests |

## 8. Coordination

| Project | Agreement needed |
|---|---|
| rules-engine-r1 | **Answered 2026-12-23:** no objection to the host moving out; no planned need for it; will review this design. The owner moved it here the same day. A multi-step approval with escalation timers would change its need; none is planned in its R1 |
| consolidation-r1 | Owns the contract; finishes 063 first, so both hosts are tested against the same contract |
| mcp-r2 / r3 | No tool change: start, status and results stay as they are |
| uac-r2 | Reviews identity and "on behalf of" for steps that return to the BFF |
| provisioning-r1 | Adds the resource to customer environments when Phase 1 is approved |

### 8.1 What the rules engine would need, if it ever moved here

From its reply of 2026-12-23. Not a commitment, and the figures are provisional.
- **Volume:** up to about 95,000 rights per preview (target 15 minutes) and 221,250 to 442,500 Tasks per docket build (target 8 hours).
- **Identity:** its own per customer environment, read-only on named tables and columns; the BFF writes the Tasks.
- **Data:** ids and codes only in history, queues, logs and dead letters; results in a private container, kept 30 days (previews) or 90 days (builds).
- **Progress:** steps only. Counts or timings per part could reveal restricted records.
- **Control:** started only through an administrator-checked BFF route; stops between chunks; resumes without duplicates; limits its write rate and pauses when throttled.
- **Approval waits:** days, as stored state.

The data and progress rules are good defaults for every workflow on this host.

## 9. Reuse check (CLAUDE.md §11)

- **Existing:** the BFF durable runner and Container Apps Jobs.
- **Extension:** the runner's features are frozen at the contract (ADR-052), and a single batch job has no parallel AI steps with waits and a join.
- **Cost of doing nothing:** none today. Once a parallel workflow is approved, it would run one document at a time or add an ad-hoc runner, which the build guard refuses. This is why §6 waits for a first user.

## 10. Questions for the owner

1. **Answered 2026-12-23:** the host is its own project, taken over from the rules engine ("Its own project").
2. Which workflow is the first user? Recommendation: bulk document review.
