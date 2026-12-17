---
source: https://learn.microsoft.com/en-us/azure/foundry/agents/overview
canonical: https://learn.microsoft.com/en-us/azure/foundry/agents/overview
fetched: 2026-12-11
note: Original URL (`ai-foundry/agents/overview`) redirects to canonical (`foundry/agents/overview`). Page rebranded from "Azure AI Foundry Agent Service" to "Microsoft Foundry Agent Service".
---

# What is Microsoft Foundry Agent Service? - Microsoft Foundry | Microsoft Learn

Foundry Agent Service is a managed platform for building, deploying, and scaling AI agents. Build with any framework, any [supported model](https://ai.azure.com/catalog/models?capabilities=agentsv2&cid=learnDocs) from the Foundry model catalog, and a single entry point for model inference and tools.

Foundry meets you anywhere on the spectrum from declarative to full code: define a **prompt agent** or a **voice-based prompt agent** and let Foundry run it, package your own code as a **hosted agent**, or call the **Responses API** from an agent you already run elsewhere. [Choose how to build](https://learn.microsoft.com/en-us/azure/foundry/agents/overview#choose-how-to-build) covers each path.

## Agent Service at a glance

| Component | What it does |
| --- | --- |
| **[Agent Runtime](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/runtime-components)** | Hosts and scales prompt agents and Hosted agents. Manages conversations, tool calls, and agent lifecycle. |
| **[Toolboxes](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/toolbox-overview)** | Curate a set of tools once, such as: web search, file search, code interpreter, MCP servers, and custom functions. Then share them across agents through a single managed MCP endpoint with centralized authentication, governance, and versioning. |
| **[Models](https://ai.azure.com/catalog/models?capabilities=agentsv2&cid=learnDocs)** | Works with many models from the Foundry model catalog, such as GPT-4o, Llama, and DeepSeek. Swap models without changing your agent code. |
| **[Observability](https://learn.microsoft.com/en-us/azure/foundry/observability/concepts/trace-agent-concept)** | End-to-end tracing, metrics, evaluations, and Application Insights integration. See every decision your agent makes and measure its quality. |
| **[Optimization](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-optimizer-overview)** | Agent optimizer (preview) evaluates agent behavior and automatically generates better instructions, skills, tool descriptions, and model selections for prompt agents and Hosted agents. |
| **[Identity & Security](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-identity)** | Microsoft Entra identity, RBAC, content filters, and virtual network isolation. Enterprise-grade trust built in. |
| **[Publishing](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/publish-copilot)** | Version agents, create stable endpoints, and share through Microsoft Teams, Microsoft Copilot, and the Entra Agent Registry. |

## Choose how to build

> **Tip**
Building your first agent? Start with a prompt agent using either the [Foundry portal](https://ai.azure.com/?cid=learnDocs), or the quickstart for [creating a prompt agent with code](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-agent).

Foundry gives you several ways to build, from a single model call to a fully containerized agent. Choose your path based on what you're trying to do:

- **Want the least to manage for text?** [Start with a prompt agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-agent). Configure instructions, a model, and tools; Foundry runs it with no code or infrastructure.
- **Want a real-time voice experience without hosting its orchestration?** [Create a voice-based prompt agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-voice-agent). Configure the voice experience and connect it through Voice Live.
- **Want full control in Foundry?** [Deploy a hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/quickstart-hosted-agent). Bring your own code and framework as a container; Foundry runs it with a managed endpoint, scaling, and identity.
- **Already run agent code elsewhere?** [Call the Responses API](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/responses-api) directly to use Foundry models and tools, with no agent resource to manage.

Prompt agents, voice-based prompt agents, and hosted agents are the agent types covered in this overview. The next section breaks down the value of each so you can choose with confidence.

## Agent types

Agent Service offers three agent types. Your choice sets how much you build versus how much Foundry manages:

- **[Prompt agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/prompt-agents)**: the fastest path. Define instructions, a model, and tools, and Foundry runs the agent for you with no code or infrastructure to manage.
- **[Voice-based prompt agents](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-voice-agent)**: real-time voice agents whose orchestration Foundry manages. Configure the model, instructions, audio, and tools, then connect to the agent through Voice Live.
- **[Hosted agents](https://learn.microsoft.com/en-us/azure/foundry/agents/overview#hosted-agents)**: the most control. Bring your own code and framework, and Foundry runs it as a container with a managed endpoint, scaling, and identity.

### Prompt agents

You define [prompt agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/prompt-agents) entirely through configuration, including instructions, model selection, and tools. Author them in the Foundry portal for a quick start, or define them programmatically with the SDKs or REST API to integrate with your CI/CD workflows. Either way, Foundry runs the agent for you. There's no application code to maintain, and no containers or packages to optimize, scale, or monitor for security.

Keep the default prompt-agent behavior for the simplest runtime configuration. When your agent needs supported multi-step tool, skill, file, or command workflows, you can instead select the [Microsoft Copilot harness](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/use-tools-skills-copilot-harness) (preview) when you create the agent. The resource remains a prompt agent, and you continue to interact with it through the Responses API. Foundry operates the harness, so you don't deploy or maintain harness code.

Three paths to get started:

- **Portal-first**: create an agent interactively in the Foundry portal, test it in the playground, then call it from your application code.
- **Code-first**: define the agent using the SDK or REST API in your deployment pipeline, enabling version control, code review, and automated rollout.
- **Azure Developer CLI**: keep the prompt agent definition in source control, then deploy and invoke it with `azd`. See [Quickstart: Create a web research agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/create-web-research-agent?pivots=azd).

**Best for**: Getting started fast, internal tools, production agents that don't need custom orchestration logic, and teams that want a managed runtime without infrastructure overhead.

### Voice-based prompt agents

Voice-based prompt agents support real-time, spoken conversations without requiring you to host voice orchestration. Configure a model, instructions, audio settings, optional greeting, and tools in the agent definition. Foundry Agent Service manages the agent lifecycle and uses Voice Live for speech recognition, turn taking, model interaction, and speech synthesis.

Voice-based prompt agents support managed models and, where supported, your own model deployment. You connect to the agent over a real-time WebSocket instead of sending individual text requests. For the setup and supported client languages, see [Quickstart: Create a voice-based prompt agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-voice-agent). For the voice architectures, resources, and support boundaries, see [How voice-based agents work](https://learn.microsoft.com/en-us/azure/foundry/agents/overview#how-voice-based-agents-work).

**Best for**: Customer-facing voice experiences, call-center scenarios, and applications that need low-latency audio interaction without implementing the voice orchestration service yourself.

### Hosted agents

[Hosted agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/hosted-agents) are code-based agents you build with [Agent Framework](https://github.com/microsoft/agent-framework), [LangGraph](https://github.com/langchain-ai/langgraph), the [OpenAI Agents SDK](https://github.com/openai/openai-agents-python), the [Claude Agent SDK](https://github.com/anthropics/claude-agent-sdk-python), or your own code. Ship your agent as either a container image or a .zip file of your source code (Foundry builds the image for you when you bring a .zip file), and Foundry runs it with a managed endpoint, automatic scaling, a dedicated Microsoft Entra identity, session-level state persistence, and end-to-end observability.

Under the hood, your agent code calls your Foundry project endpoint for model inference and tool orchestration, which gives you access to Foundry models from the catalog and a unified set of platform tools: standard tools like file search, code interpreter, and web search, plus additional tools like SharePoint, WorkIQ, and Fabric IQ.

**Best for**: Agents that call into your own custom code; secondarily, custom orchestration logic, multi-agent systems, and custom protocols (webhooks, voice, AG-UI) where you want full control over agent logic while letting Foundry handle hosting, scaling, and identity.

The hosting integrations for [Microsoft Agent Framework](https://learn.microsoft.com/en-us/azure/foundry/how-to/develop/framework-hosted-agents) or [LangGraph, LangChain, or Deep Agents](https://learn.microsoft.com/en-us/azure/foundry/how-to/develop/langchain-hosted-agents) (Python) let you expose your own agent as a Foundry hosted agent without implementing the hosting protocol yourself. For other frameworks or custom code, see [Quickstart: Deploy your own code as a hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/quickstart-deploy-own-code) to use the framework-agnostic protocol libraries.

### Compare agent types

|  | Prompt agents | Voice-based prompt agents | Hosted agents |
| --- | --- | --- | --- |
| **Authoring surface** | Portal, Azure Developer CLI, SDK, or REST | Agent definition through the portal, SDK, or REST | Agent Framework, LangGraph, OpenAI Agents SDK, Claude Agent SDK, Copilot SDK, custom code |
| **Foundry models + platform tools** | Yes | Yes, through Voice Live and configured agent tools | Yes (via the Responses API on the Foundry project endpoint) |
| **Skill support** | Yes | Yes | Yes |
| **Runtime code to maintain** | None | None for the managed voice orchestration | Yes, your agent logic |
| **Compute to manage** | None, fully managed | None, fully managed | Container compute, Foundry-managed |
| **Managed endpoint** | Yes | Yes, real-time WebSocket | Yes |
| **Autoscale** | Automatic, Foundry-managed; scales with request volume | Managed by Foundry and Voice Live | Automatic, Foundry-managed; scales container instances per session and request volume |
| **Agent identity (Entra)** | Yes | Yes | Automatic, dedicated per agent |
| **Cost model** | Per-call inference + tool usage | Voice Live and model usage; see service pricing | Per-call inference + tool usage + container compute |
| **Best for** | Fast start, production agents without custom orchestration | Real-time spoken interactions without hosting voice orchestration code | Agents that call into custom code; secondarily, custom orchestration logic |

### Use the Responses API for ephemeral agents

When you call the Responses API directly from your own code, you build an *ephemeral agent*: the agent's definition (instructions, tools, and model) lives in your application code instead of as a persisted resource in Foundry. Each call assembles the agent in your process and runs it against the Responses API, so there's no agent to create, update, or delete in Foundry.

> **Note**
The ephemeral pattern can change its definition on every request. It doesn't support selecting the [Copilot harness](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/use-tools-skills-copilot-harness) or running the prompt-agent optimizer, because both features require a saved prompt agent version.

Use this pattern when you want:

- **Agent logic that ships with your app.** The definition versions alongside the rest of your code through source control and code review, instead of as a separate Foundry resource that someone has to keep in sync with the app.
- **Foundry capabilities without the resource overhead.** You still get catalog models, platform tools, project-scoped data, On-Behalf-Of authentication, and project-level observability and governance. All through your Foundry project endpoint.

See [Quickstart: Use the Responses API](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/responses-api) for information.

## How voice-based agents work

Voice-based prompt agents run real-time, spoken conversations. You configure the agent in the Foundry portal or through the SDK, test it with a microphone, and make it available through a browser experience or a phone-number channel. Foundry manages the agent lifecycle and voice orchestration, so you don't host that infrastructure yourself.

### General availability and preview features

Voice agents are generally available, with some features still in preview.

| Preview feature | Opt-in requirement |
| --- | --- |
| GPT-Live definitions, delegation, sessions, and conversation reads (`sub_protocol: "live"`) | Requires the voice preview opt-in. |
| Inline subagents and Handoff (`subagent_type: "inline"`) | Requires the voice preview opt-in. |
| SIP bindings, addresses, and transfer destinations | SIP binding, transfer, call, and call-job writes require the voice preview opt-in. |
| Telephony campaigns | All campaign operations require the voice preview opt-in. |
| Post-call delivery (`post_call`) | Requires the voice preview opt-in. |

For preview operations, send `Foundry-Features: VoiceAgents=V1Preview`. For a realtime WebSocket connection that needs the opt-in, use either that header or the `foundry_features=VoiceAgents%3DV1Preview` query parameter.

SDK members can retain a `beta` namespace or experimental diagnostics independently of service availability. Some SDK helpers still add the voice preview header automatically.

> **Important**
Preview features are provided without a service-level agreement. Review their support, security, compliance, and availability requirements before use. Voice API general availability doesn't change the status of separately documented preview models, monitoring, or WebRTC capabilities.

Voice-based agents support two model architectures.

### Native speech-to-speech

```
Caller audio
  -> realtime speech model
  -> spoken response

```

This architecture is optimized for natural, low-latency conversation. The realtime model handles spoken input and output directly. Supported settings and voice families depend on the selected model.

### Cascaded text model

```
Caller audio
  -> speech recognition
  -> text model
  -> speech synthesis
  -> spoken response

```

This architecture provides broader text-model and Azure voice choices. It also provides explicit control over transcription, phrase lists, turn detection, and interim responses, but each stage contributes to end-to-end latency.

### Core resources

A typical portal-created voice agent uses:

- A Foundry resource and project.
- A versioned voice-based prompt agent.
- A fully managed Voice Live model, or an eligible customer-deployed model.
- Azure Speech in Foundry Tools capabilities for transcription or synthesis when required by the selected architecture.
- Application Insights for traces, monitoring, and evaluation data.
- Azure Communication Services and Azure Event Grid for Teams Phone extensibility inbound calls, or a Twilio project connection for Twilio phone-number channels.

You don't need to deploy a separate audio model when you use a fully managed Voice Live model. Model availability and behavior are loaded dynamically for your resource and region.

### Support boundaries in the current portal

| Capability | Current voice-based behavior |
| --- | --- |
| Browser testing | Supported from the agent playground. |
| Preview web app | Available when the agent endpoint supports the Responses protocol. |
| Phone numbers | Teams Phone extensibility and Twilio. |
| Direct SIP | Available in preview. See [Connect a voice agent to telephony by using SIP (preview)](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/voice-agent-telephony-channels-sip). |
| Microsoft Teams and Microsoft 365 Copilot app publishing | The standard text-agent card isn't currently shown in the voice-based Channels layout. Don't describe this as the phone integration path. |
| Avatar | Browser visual output over WebRTC; telephone callers receive audio only. |
| Monitoring | Voice-specific summary cards, token breakdowns, and connection-latency charts require Application Insights. |
| Tracing | Voice traces use a single trace-oriented view because voice traces don't have a Responses API `response_id`. |
| Evaluation | Full-conversation evaluation from existing conversations and simulated voice conversations with audio evaluators are supported. Single-turn evaluation isn't currently supported for voice agents. For the simulation workflow, see [Simulate conversations](https://learn.microsoft.com/en-us/azure/foundry/observability/how-to/cloud-evaluation-simulate-conversations). |
| Dataset creation from traces | The trace-page action isn't currently available for voice agents. |

### Availability and pricing

Availability depends on the Foundry resource region, selected model, selected voice, subscription, and any optional preview features. Check the portal before you rely on a specific model.

Potential charges include generative AI model input and output, speech recognition and synthesis, custom voice training and hosting, avatar usage, Application Insights ingestion and retention, Azure Communication Services calling and phone numbers, Microsoft Teams and telephony services, and connected tools and data services. For cost details, see [Pricing for voice-based agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-pricing).

### Voice-based agent documentation

| Article | Use it to |
| --- | --- |
| [Create a voice-based prompt agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-voice-agent) | Create a managed voice agent, connect to a live session, and complete a spoken turn. |
| [Configure a voice agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/configure-voice-agent) | Choose a model and configure transcription, languages, voices, avatars, turn detection, audio enhancement, interim responses, and tools. |
| [Integrate a telephony channel](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/voice-agent-telephony-channels) | Integrate Teams Phone extensibility or Twilio with a voice agent. |
| [Voice agent tracing, monitoring, and evaluation](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-observability) | Trace, monitor, and evaluate voice conversations. |
| [Best practices for voice-based agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-best-practice) | Apply instructions, latency, recognition, safety, privacy, handoff, testing, and release controls. |

## Model support

Agent Service works with many models available in the Foundry model catalog. For the full list, see the [Foundry portal](https://ai.azure.com/catalog/models?capabilities=agentsv2&cid=learnDoc).

## Tools and toolboxes

Agents act on the world through **tools**. Foundry offers built-in tools such as web search, file search, code interpreter, and memory, while also letting you add custom tools through functions, OpenAPI specs, and MCP servers. For the full set, see the [toolbox overview](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/toolbox-overview#supported-tools).

A **toolbox** groups those tools into a single, reusable unit. You curate the tools once, and Foundry exposes them behind one managed MCP-compatible endpoint that any agent or runtime can consume, regardless of framework. Toolboxes centralize authentication, governance, and versioning, so you update tools in one place instead of rewiring every agent. Create a new version, test it, and promote it to default when you're ready. To learn more, see [What is Toolbox in Foundry?](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/toolbox-overview).

### Connect and authenticate to MCP remote servers

Foundry supports remote MCP servers that you can add to your agent, such as the [Azure DevOps MCP Server](https://learn.microsoft.com/en-us/azure/devops/mcp-server/mcp-server-overview). Connect your Azure DevOps organization to enable agent access, and configure a subset of available tools to control which actions agents can perform. You can also connect custom MCP servers hosted on Azure Functions using the Functions MCP webhook endpoint (`/runtime/webhooks/mcp`) to expose custom tools to your agents.

Supported authentication options for MCP servers and other tool connections include:

- Key-based access
- Microsoft Entra (using the agent's managed identity or the project's managed identity)
- OAuth identity passthrough (On-Behalf-Of)
- Unauthenticated access, where appropriate

These authentication options also apply when connecting remote MCP servers, with credentials and scopes managed in the tool configuration.

## Development lifecycle

Agent Service supports the full build-test-deploy-monitor workflow:

1. **Create**: Define a prompt agent in the portal or with the SDK, or write a Hosted agent that calls the Responses API.
2. **Test**: Chat with your agent in the [agents playground](https://learn.microsoft.com/en-us/azure/foundry/concepts/concept-playgrounds) or run locally. MCP server integrations, including custom MCP servers hosted on Azure Functions, can be exercised directly in the playground to validate tool connectivity, permissions, and behavior before publishing.
3. **Trace**: Inspect every model call, tool invocation, and decision with [agent tracing](https://learn.microsoft.com/en-us/azure/foundry/observability/concepts/trace-agent-concept).
4. **Evaluate**: Run evaluations to measure quality and catch regressions.
5. **Optimize**: Automatically improve your hosted agent's instructions using the [agent optimizer](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-optimizer-overview).
6. **Publish**: [Promote your agent](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/agent-applications) to a managed resource with a stable endpoint.
7. **Monitor**: Track performance and reliability with [service metrics](https://learn.microsoft.com/en-us/azure/foundry/observability/how-to/how-to-monitor-agents-dashboard) and dashboards.

For a detailed walkthrough, see [Agent development lifecycle](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/development-lifecycle).

## Enterprise capabilities

Agent Service provides enterprise-grade infrastructure for every agent you deploy:

- **[Agent identity](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-identity)**: Each agent can have a dedicated Microsoft Entra identity, enabling secure, scoped access to resources and APIs without sharing credentials. Agent identities can authenticate to external MCP servers, including those hosted on Azure Functions, and OAuth On-Behalf-Of (OBO) passthrough is supported when configured.
- **[Private networking](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/virtual-networks)**: Run agents within your Azure virtual network for full network isolation and compliance with data residency requirements. Private networking is available for prompt agents. Hosted agents support bring-your-own Azure Virtual Network (BYO VNet), where each session runs in a VM-isolated sandbox connected to your VNet.
- **Role-based access control**: Fine-grained permissions through Microsoft Entra and Azure RBAC. Control who can create, invoke, and manage agents.
- **Content safety**: Integrated content filters help mitigate prompt injection risks (including cross-prompt injection) and prevent unsafe outputs.

For environment setup instructions, see [Set up your environment](https://learn.microsoft.com/en-us/azure/foundry/agents/environment-setup).

## Publishing and sharing

Agent Service provides built-in versioning and publishing so your agents can move from development to production with confidence.

- **Versioning**: As you iterate on your agent, versions are automatically snapshotted. Roll back to any previous version or compare changes between versions.
- **[Publishing](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/agent-applications)**: Promote an agent to a managed resource with a stable endpoint. Published agents inherit the [enterprise identity and access controls](https://learn.microsoft.com/en-us/azure/foundry/agents/overview#enterprise-capabilities) configured for your project and can be invoked programmatically.
- **Distribution**: Share published agents through [Microsoft Copilot and Teams](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/publish-copilot) and the Entra Agent Registry, putting your agents where your users already work. Foundry Agent Service supports the OpenResponses and Activity Protocols for Microsoft 365 publishing, an Invocations protocol for flexible endpoint integration with custom apps and services, and the [A2A protocol](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/enable-agent-to-agent-endpoint) for agent-to-agent communication. A2A v1.0 is generally available, and v0.3 remains in preview.

## Security, privacy, and compliance

Agent Service is designed for enterprise workloads where you need strong controls over identity, networking, data handling, and safety.

- **Safety controls**: Use integrated [guardrails](https://learn.microsoft.com/en-us/azure/foundry/guardrails/guardrails-overview) to help reduce unsafe outputs and mitigate prompt injection risks, including cross-prompt injection attacks (XPIA).
- **Network isolation and data residency controls**: Use [virtual networks](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/virtual-networks) and bring-your-own resources to meet your requirements.
- **Bring your own resources**: Use your own Azure resources (for example, storage, Foundry IQ (Azure AI Search), and Azure Cosmos DB for conversation state) to meet compliance and operational needs. See [Use your own resources](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/use-your-own-resources).
- **Responsible AI guidance**: For a broader set of recommendations and governance resources, see [Responsible AI for Microsoft Foundry](https://learn.microsoft.com/en-us/azure/foundry/responsible-use-of-ai-overview).

## Related content

- [Set up your environment](https://learn.microsoft.com/en-us/azure/foundry/agents/environment-setup)
- [Agent development lifecycle](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/development-lifecycle)
- [Deploy your first Hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/quickstart-hosted-agent)
- [Foundry Toolbox overview](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/toolbox-overview)
- [Deploy your first hosted agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/quickstart-hosted-agent)
- [Create a voice-based prompt agent](https://learn.microsoft.com/en-us/azure/foundry/agents/quickstarts/prompt-voice-agent)
- [Best practices for voice-based agents](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/voice-agent-best-practice)
- [Tool catalog](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/tool-catalog)
- [Quotas, limits, and regional support](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/limits-quotas-regions)
- For help or to connect with the community, join the [Microsoft AI Discord](https://aka.ms/ai-discord).

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-12-08
