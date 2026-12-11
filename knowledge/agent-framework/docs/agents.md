---
source: https://learn.microsoft.com/en-us/agent-framework/concepts/agents/
fetched: 2026-12-11
note: As of 2026-12-11 the concept page lives at `/concepts/agents/` (the `/agents/` page is now a capabilities index).
---

# Agent concepts | Microsoft Learn

An Agent Framework agent combines an agent abstraction, a model or remote-agent connection, instructions, tools, middleware, context providers, and session state behind a consistent run interface.

## Runtime and execution

- [Running agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents) explains regular and streaming runs, run options, responses, messages, and content.
- [Agent pipeline](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/agent-pipeline) explains how middleware, context providers, model invocation, and tools participate in a run.
- [Runtime model routing](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/runtime-model-routing) explains when a conversation can switch models or inference providers without losing context.

## Agent types

- [Custom agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/custom-agents) explains the common agent interface and when to implement an agent directly.
- [Model providers](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/) connect application-owned agents to inference services.
- [Agent services](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/agent-services/) connect to managed or protocol-backed remote agents.

## Chat-client agents

Chat-client agents are application-owned agents backed by a model inference client. They support function tools, multi-turn conversations, provider-hosted tools where available, structured outputs, streaming, middleware, and local or service-managed conversation history.

Any inference client that implements [`Microsoft.Extensions.AI.IChatClient`](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai#the-ichatclient-interface) can back a `ChatClientAgent`:

```
using Microsoft.Agents.AI;

AIAgent agent = new ChatClientAgent(
    chatClient,
    instructions: "You are a helpful assistant.");

```

All agent implementations share the `AIAgent` abstraction, so application code and orchestrations can work with chat-client agents, custom agents, and remote-agent proxies through one interface.

For provider capabilities, conversation-history support, and SDK endpoint selection, see [Model providers](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/).

Create a standard `Agent` from any client that implements `SupportsChatGetResponse`:

```
from agent_framework import Agent

agent = Agent(
    client=client,
    instructions="You are a helpful assistant.",
)

```

The same `Agent` interface works across supported model providers. Direct agent types such as `FoundryAgent`, `A2AAgent`, `GitHubCopilotAgent`, and `ClaudeAgent` connect to managed or remote agent runtimes instead.

Use `async with agent` when the client or MCP tools manage async resources. The context manager opens and closes them automatically. For explicit application lifecycle control, call `open()` once and close the agent in a `finally` block:

```
await agent.open()
try:
    response = await agent.run("Hello")
finally:
    await agent.close()

```

`close()` also releases MCP tools that connect lazily during a run. If `open()` fails partway through startup, the agent closes resources that were already opened.

Python chat clients also support `async with client` and `await client.close()`. A client closes resources that it created and leaves caller-supplied clients or credentials open.

For available inference clients, see [Model providers](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/).

Go model-provider packages construct the standard `*agent.Agent` type through provider-specific constructors. This gives application code a consistent run, session, tool, middleware, and streaming interface while each provider owns client initialization.

For constructors and import paths, see [Model providers](https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/model-providers/).

## Conversations and memory

[Conversation concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/conversations/) cover sessions, context providers, storage, compaction, and the built-in chat-history memory provider.

## Middleware

[Middleware concepts](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/middleware/) cover definition, scope, ordering, shared state, run-time context, termination, errors, and result overrides.

## Safety

[Agent safety](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/safety) describes design patterns for constraining agent behavior and reducing operational risk. Security enforcement with FIDES remains an [Agent Capability](https://learn.microsoft.com/en-us/agent-framework/agents/security).

## Next steps

[Learn how to run agents](https://learn.microsoft.com/en-us/agent-framework/concepts/agents/running-agents)

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-11-01
