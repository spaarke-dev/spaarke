---
source: https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/
fetched: 2026-12-11
note: As of 2026-12-11 the concept page lives at `/concepts/workflows/` (the `/workflows/` page is now a capabilities index).
---

# Workflow concepts | Microsoft Learn

Agent Framework workflows define explicit, inspectable execution paths for coordinating code, agents, state, events, and human input. The framework provides functional and graph-based APIs over the same workflow run model.

## Workflow APIs

All SDKs support graph-based workflows. Python additionally provides an experimental functional workflow API.

The .NET SDK uses the graph-based `WorkflowBuilder` API. It connects typed executors through edges and conditions, supports fan-out and fan-in execution, emits workflow and executor events, and checkpoints progress at superstep boundaries. Compatible workflows can be exposed through the standard agent interface with `AsAIAgent()`.

- [Workflow Builder and execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution) explains how to build and run .NET workflow graphs.
- [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors), [edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges), [events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events), and [state management](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state) describe the graph runtime primitives.

- [Functional Workflow API](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/functional) uses Python functions and native control flow.
- [Workflow Builder and execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution) constructs and runs type-validated workflow graphs.

Both APIs produce the same observable workflow results. Choose the API that matches the execution model you want to express:

|  | Functional (`@workflow`) | Graph (`WorkflowBuilder`) |
| --- | --- | --- |
| **Control flow** | Native Python (`if`, loops, `asyncio.gather`) | Edges and conditions |
| **Best for** | Sequential pipelines, custom loops, and ad-hoc parallelism | Fixed graphs, fan-out/fan-in, and type-validated message routing |
| **Parallelism** | `asyncio.gather` | Parallel edge groups and superstep execution |
| **Observability** | Per-step events with `@step` | Per-executor events |
| **Human-in-the-loop** | `ctx.request_info()` | `RequestInfoExecutor` |
| **Checkpointing** | Per-`@step` result caching | Superstep-boundary checkpoints |
| **Agent wrapping** | `.as_agent()` on `FunctionalWorkflow` | `.as_agent()` on `Workflow` |

The Go SDK uses the graph-based `workflow.NewBuilder` API. It connects bound executors through edges, conditions, and fan-out or fan-in groups, then runs the graph through an execution environment such as `inproc.Default`. Expose a compatible workflow through the standard agent interface with `agentworkflow.NewAgent(...)`. Use `agentworkflow.New(...)` to host an agent as an executor inside a workflow.

- [Workflow Builder and execution](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution) explains how to build and run Go workflow graphs.
- [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors), [edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges), [events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events), and [state management](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state) describe the graph runtime primitives.

## Graph and runtime model

- [Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/executors) receive inputs, perform work, and emit outputs.
- [Edges](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/edges) route values between executors.
- [Events](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/events) expose workflow lifecycle and execution activity.
- [State management](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/state) controls durable and run-scoped workflow state.

## Advanced execution

- [Agent Executor](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/agent-executor) integrates agents into workflow graphs.
- [Workflow Execution Modes](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/execution-modes) explains streaming and non-streaming execution.
- [Resettable Executors](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/resettable-executors) describes executors that reset between runs.
- [Sub-Workflows](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/advanced/sub-workflows) composes workflows as executors in larger graphs.

For feature-oriented guidance such as checkpoints, human-in-the-loop, visualization, and orchestrations, see [Workflow Capabilities](https://learn.microsoft.com/en-us/agent-framework/workflows/).

## Next steps

[Build and run a workflow](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

[Choose a workflow API](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/functional)

[Build and run a workflow](https://learn.microsoft.com/en-us/agent-framework/concepts/workflows/builder-and-execution)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-10-28
