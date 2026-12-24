# Spaarke Durable Workflow Host R1 (`spaarke-durable-workflow-host-r1`)

> **Portfolio**: [Project #2 · Issue #4582](https://github.com/spaarke-dev/spaarke/issues/4582) under [Epic #421](https://github.com/spaarke-dev/spaarke/issues/421) `[Epic]: SPAARKE AI AND AUTOMATION` · [Board #2](https://github.com/users/spaarke-dev/projects/2)
> **Status**: Planned. Design and dev trial plan written; nothing is approved to build. **Start**: 2026-12-23
> **Worktree**: none of its own yet. Files live on `work/spaarke-ai-platform-consolidation-r1` until the trial is approved.

A host outside the BFF for AI workflows that run many steps at once and then join them, built on Azure Durable Task. The first workflow is bulk document review (owner, 2026-12-23). Steps still run in the BFF; the host only keeps the order, the parallel branches and the timers.

| Document | What it is |
|---|---|
| [design.md](design.md) | Why, scope, shape, phases, coordination |
| [notes/spike-plan.md](notes/spike-plan.md) | The dev trial: what it tests, what it costs, what needs approval |

**Not in scope**: a second workflow contract or run record; moving intake or any sequential workflow; rules engine builds and previews.
