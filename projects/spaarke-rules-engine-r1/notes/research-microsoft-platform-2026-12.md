# Microsoft platform research for the rules engine — December 2026

> Researched 2026-12-07 by the `researcher` subagent. Input to the rules-engine design decision.
> Builds on `.claude/agent-memory/researcher/background-work-hosting-best-practice-2026-09-12.md` and ADR-052.

## How to read the marks

| Mark | Meaning |
|---|---|
| **[V-Learn]** | Read on Microsoft Learn today (2026-12-07). Page date given where the page exposed it. |
| **[V-MS]** | Read today on a Microsoft first-party blog or the Book of News. These pages were fetched through a summarising tool, so wording is a paraphrase unless quoted. |
| **[S]** | Secondary: a roundup list or search snippet. The primary page was not opened. |
| **[Prior]** | From an earlier researcher note. Not re-verified today. |
| **[U]** | Unverified or not found. |
| **[Inference]** | My reasoning, not a Microsoft statement. |

## (a) Executive answer

1. **Rule evaluation: build it** as a pure .NET library. No Microsoft rules product is a credible engine for versioned, testable jurisdiction rule packs (Q4).
2. **Reminders, far-future deadlines, missed-deadline sweeps: state in Dataverse + `IScheduledJob` sweep + Service Bus `IJobHandler`.** Not one Durable orchestration per deadline family, and not far-future Service Bus scheduled messages (Q2, Q7).
3. **Durable Task (Durable Task Scheduler Consumption SKU, own worker host): the one credible use is impact preview** (fan-out/fan-in over thousands of records). Optional, and it needs owner approval under ADR-052.
4. **Human approval: Dataverse state** (an approval record the user acts on). Durable external events only if a multi-step approval with escalation timers appears.
5. **Intake extraction: Azure Content Understanding custom analyzers on the GA API `2025-11-01`** (accepts `.eml`/`.msg`, returns confidence and grounding). Split email attachments ourselves (Q5).
6. **Intake classification and rule drafting: Azure OpenAI through the existing JPS playbooks.** `Microsoft-Decision-1.1` (GA in Foundry at Ignite) is worth a benchmark for classification only.
7. **Agent Framework workflows: not for R1.** The durable extension went GA on 2026-11-17, but the intake pipeline is linear with one human gate, and it would add a second orchestration model beside JPS (Q3).
8. **Third-party IP data: prefer REST through `Sprk.Connect`.** Where a vendor offers only MCP, put it behind a gateway (API Management, or Azure AI Gateway, GA 2026-11-17) with a tool allow-list (Q6).
9. **Expose the engine as tools on the existing BFF MCP server.** Not Functions MCP hosting, not API Management REST-to-MCP.
10. **Do not use:** Logic Apps Rules Engine, Logic Apps "Decision actions", Foundry workflows (preview), Dataverse business rules, Power Fx functions, Power Automate or Copilot Studio flows, as the engine.

## (b) Findings per question

### Q1. Microsoft Ignite, 17–20 November 2026

Sources: Book of News <https://news.microsoft.com/events/ignite/2026/book-of-news/> (no page date shown; the page states its instant summaries are AI-generated); community index <https://github.com/matthansen0/matts-ignite-2026-list>.

**The Book of News does not mention** Durable Task, Azure Functions, API Management, Dataverse, Power Automate, Content Understanding, Container Apps, App Service or Service Bus. [V-MS] Those came from product blogs.

| Area | Announcement | Status | Mark |
|---|---|---|---|
| Durable Task | Durable Extension for Microsoft Agent Framework (.NET, Python) | GA 2026-11-17 | [V-MS] |
| Durable Task Scheduler | Customer-managed keys (Dedicated SKU only) | GA | [V-MS] |
| Durable Task Scheduler | Private endpoints (Consumption and Dedicated) | GA | [V-MS] |
| Durable Task Scheduler | Native disaster recovery (Dedicated only, two schedulers billed) | Public preview | [V-MS] [V-Learn] |
| Durable Task Scheduler | Task queues (cap dispatch rate per named queue) | Public preview | [V-MS] |
| Durable Task | LangGraph on Durable Task; Go SDK | Public preview | [V-MS] |
| Azure Functions | Managed Connectors + Azure Connector Namespace | GA | [V-MS] |
| Azure Functions | .NET 11 isolated on all active plans; Go on Flex Consumption | GA | [V-MS] |
| Azure Functions | Custom containers on Flex Consumption; hosted skill and agent bindings (Python) | Public preview | [V-MS] |
| Logic Apps | "Logic Apps Automation" (new designer, managed AI models) | Preview | [V-MS] |
| Logic Apps | Decision actions (Yes/No, Choice, Score) on `Microsoft-Decision-1` | Public preview, Logic Apps Automation only | [V-MS] |
| Logic Apps | Rules Engine | **No announcement** | [V-MS] |
| API Management | Azure AI Gateway as a standalone service (10,000 free gateway requests per subscription per month) | GA | [V-MS] |
| API Management | Agent 365 integration with API Management and AI Gateway; Unified Model API (v2 tiers) | GA | [V-MS] |
| Foundry Agent Service | A2A tool, voice agents, computer use, hosted-agent egress controls and long-running resiliency | GA | [V-MS] |
| Foundry Agent Service | Microsoft Copilot harness, toolbox tool policies, Work IQ / Fabric IQ integrations | Preview | [V-MS] |
| Foundry | `Microsoft-Decision-1.1` — "purpose-built for structured decisions such as routing, classification, prioritization, verification and workflow control" | GA | [V-MS] |
| Foundry IQ | Knowledge graphs, Microsoft-Retriever-1 | Preview | [V-MS] |
| Foundry IQ | SharePoint indexed knowledge source | GA | [V-MS] |
| Microsoft IQ / Work IQ | Microsoft IQ; context via MCP to any agent harness | GA | [V-MS] |
| Work IQ | "Listen" (agents react to events without a person starting them); expanded approval controls | Preview | [V-MS] |
| Dataverse | Business Applications in Work IQ: business skills, generated semantic model, Work IQ MCP server, CLI, Dataverse Ask API | GA 2026-11-18 | [V-MS] |
| Dataverse | Rules, process or business-logic features | **None found** | [U] |
| Copilot Studio | Classify node uses a decision-scoring model; memory and signal-based triggers | Status not stated | [V-MS] |
| Copilot Studio | CLI and Copilot Studio MCP; agent accounts (December) | Public preview | [V-MS] |
| Copilot | Copilot Managed Runtime | GA | [V-MS] |
| Entra / Agent 365 | Agent ID for local agents; MCP server and tool governance through AI Gateway | Preview | [V-MS] |
| Content Understanding | Adds GPT-5.6, GPT-6, GPT-6.1 models | Announced | [S] |
| Container Apps / App Service | Sandboxes and Express; App Service geo-redundancy and Builder (preview) | Mixed | [S] |
| Service Bus | Nothing found | — | [U] |

Product blogs read:
- <https://techcommunity.microsoft.com/blog/appsonazureblog/whats-new-in-azure-functions-and-durable-task-scheduler-at-microsoft-ignite-2026/4573933> (2026-11-17)
- <https://techcommunity.microsoft.com/blog/appsonazureblog/whats-new-in-azure-functions-durable-task-scheduler-durable-agents-disaster-reco/4573351> (2026-11-17)
- <https://techcommunity.microsoft.com/blog/IntegrationsonAzureBlog/whats-new-in-azure-logic-apps-at-microsoft-ignite-2026/4574191> (2026-11-17)
- <https://techcommunity.microsoft.com/blog/integrationsonazureblog/announcing-decision-apis-as-actions-in-azure-logic-apps/4573643> (2026-11-17)
- <https://techcommunity.microsoft.com/blog/integrationsonazureblog/whats-new-in-azure-api-management-at-microsoft-ignite-2026/4574194> (2026-11-17)
- <https://devblogs.microsoft.com/foundry/whats-new-in-foundry-agent-service-at-ignite-2026/> (2026-11-18)
- <https://www.microsoft.com/en-us/power-platform/blog/2026/11/18/turn-ai-ambition-into-real-business-value-with-power-platform/> (2026-11-18)
- <https://www.microsoft.com/en-us/copilot/blog/copilot-studio/build-and-manage-business-processes-with-microsoft-copilot-studio/> (2026-11-18)
- <https://www.microsoft.com/en-us/dynamics-365/blog/it-professional/2026/11/18/business-applications-work-iq-generally-available/> (2026-11-18)

**What bears on the design:** nothing at Ignite offers a deterministic rules or deadline engine. The new "decision" items (Decision actions, `Microsoft-Decision-1.1`, the Copilot Studio classify node) are model judgements with a constrained answer type. They suit intake triage, not rule evaluation. [Inference]

### Q2. Durable Task Scheduler + Durable Task SDK vs Durable Functions

**Status and model**

| Fact | Mark | Source |
|---|---|---|
| Durable Task Scheduler is the recommended backend for both Durable Functions and the Durable Task SDKs. The SDKs use only the scheduler. | [V-Learn] | <https://learn.microsoft.com/azure/durable-task/scheduler/durable-task-scheduler> |
| Dedicated SKU GA November 2025. Consumption SKU GA 2026-03-31. | [Prior] [V-MS] | <https://techcommunity.microsoft.com/t5/apps-on-azure-blog/the-durable-task-scheduler-consumption-sku-is-now-generally/ba-p/4506682> |
| The Durable Functions billing page still labels Consumption "(preview)". Documentation drift. | [V-Learn] | <https://learn.microsoft.com/azure/durable-task/durable-functions/durable-functions-billing> |
| The standalone SDKs run on App Service, Container Apps, AKS, VMs. You own scaling, HTTP management endpoints and monitoring. Durable Functions gives those built in. | [V-Learn] | <https://learn.microsoft.com/azure/durable-task/common/choose-orchestration-framework> (ms.date 2026-05-04 [Prior]) |
| Both models have the scheduler dashboard. | [V-Learn] | same |
| Managed identity with data roles: Durable Task Data Contributor, Durable Task Worker, Durable Task Data Reader. | [V-Learn] | <https://learn.microsoft.com/azure/durable-task/scheduler/disaster-recovery> |

**SKUs, limits, retention** — [V-Learn], <https://learn.microsoft.com/azure/durable-task/scheduler/durable-task-scheduler-billing> and the scheduler overview:

| | Dedicated | Consumption |
|---|---|---|
| Billing | Fixed monthly price per capacity unit (CU) | Per action dispatched; no base fee |
| Throughput | 2,000 actions/s per CU, up to 3 CUs | 500 actions/s |
| Storage | 50 GB per CU | Not stated |
| High availability | Needs 3 CUs | Not available |
| Schedulers | No limit | 10 per region per subscription |
| Task hubs per scheduler | 25 | 5 |
| Disaster recovery (preview) | Yes, second scheduler billed | No |
| Customer-managed keys | Yes | No |

- Payload limit 1 MB each for orchestrator and activity input/output, external event data, custom status and entity state. Work-item completion at most 3.9 MB. Instance ID at most 100 characters. [V-Learn]
- **Prices: not obtained.** The pricing page rendered every figure as "$-". [U] <https://azure.microsoft.com/pricing/details/functions/>
- Regions: "most Azure regions"; list with `az provider show --namespace Microsoft.DurableTask`. [V-Learn]

**Retention applies to finished instances only.** Autopurge default 30 days, maximum 90, eligible statuses Completed, Failed, Canceled, Terminated. "Autopurge ignores orchestration data associated with non-terminal statuses" including instances waiting on timers or external events. [V-Learn] <https://learn.microsoft.com/azure/durable-task/scheduler/durable-task-scheduler-auto-purge> (ms.date 2026-05-01)

**Timers.** .NET supports arbitrarily long timers. A long delay "might result in the creation of multiple, internally managed durable timers". [V-Learn] <https://learn.microsoft.com/azure/durable-task/common/durable-task-timers> (ms.date 2026-10-12)

**Cost of a months-long timer.**
- An action is "a message dispatched by the Durable Task Scheduler to your application"; actions include "completing timers". [V-Learn]
- The Consumption GA post says "no minimum commitments or idle costs". [V-MS]
- So a sleeping orchestration should cost nothing until the timer fires. [Inference]
- Whether each internal hop of a split long timer is a billed action is not documented. [U]
- On Dedicated, the cost is the fixed CU price, and sleeping instances count against 50 GB per CU. [Inference]

**Other capabilities**
- Entities: supported (entity state appears in the scheduler limits). [V-Learn]
- Eternal orchestrations: `ContinueAsNew` resets history and keeps the instance ID. [V-Learn] <https://learn.microsoft.com/azure/durable-task/common/durable-task-eternal-orchestrations>
- External events for human approval: `WaitForExternalEvent`, raised through `DurableTaskClient`. [V-Learn]
- Determinism: orchestrator code must replay identically. Use `context.CurrentUtcDateTime`, not system time; await only durable tasks. [V-Learn] <https://learn.microsoft.com/azure/durable-task/common/durable-task-code-constraints>
- Orchestration versioning: in the .NET SDK since `Microsoft.DurableTask.*.AzureManaged` 1.9.0. Match strategies None, Strict, CurrentOrOlder (default). Mismatch strategies Reject (default), Fail. The version is fixed at instance creation; code branches on `context.Version`. [V-Learn] <https://learn.microsoft.com/azure/durable-task/common/durable-orchestration-versioning>
- "Keep old version code paths unchanged after deployment." Legacy paths can be removed only when no instance of that version is running. [V-Learn]

**Which fits: (a) orchestration per deadline family, or (b) Dataverse state + sweep?**

Microsoft guidance:
- Durable Task docs: use deterministic workflows when "the sequence of steps is known ahead of time" and auditability needs "reviewable control flow". [V-Learn] <https://learn.microsoft.com/azure/durable-task/sdks/durable-agents-patterns>
- Service Bus docs describe option (b) as a normal pattern: workflows with "multi-day, week, or month long time components" are "kicked off by the processing of some message, which then stores some state, and then schedules a message to continue the process at a later time". [V-Learn] <https://learn.microsoft.com/azure/service-bus-messaging/message-sequencing#scheduled-messages>
- No Microsoft page compares the two for long-lived reminders. [U]

Recommendation: **(b)**. Reasons, all [Inference] from the facts above:

| Concern | (a) Orchestration per deadline family | (b) Dataverse state + sweep |
|---|---|---|
| System of record | Two copies: Dataverse rows and orchestration state. They can drift. | One copy. |
| Date moves or rule changes | Raise an event to every affected instance. | Update rows. |
| Code versioning | Instances live for years (annuities, renewals), so old code paths can never be removed. | Not applicable. |
| Impact preview | Must not touch live instances; needs a separate path anyway. | Re-run the pure function. |
| Per-stamp cost | A scheduler per customer stamp (ADR-052). | Existing BFF, Service Bus, Dataverse. |
| Audit | History purged 30–90 days after completion. | Dataverse rows stay. |

ADR-052 asks for a written reason when choosing a hand-rolled Service Bus + state machine over Durable Task. The reason is in the table: the timers are data, re-derivable at any moment from the system of record.

**Where Durable Task does fit:** bounded processes that end in days or weeks. Impact preview is the best candidate (fan-out, aggregate, report progress, survive restarts). Use the Consumption SKU and a separate worker host; ADR-052 forbids Durable packages inside `Sprk.Bff.Api`.

### Q3. Microsoft Agent Framework (.NET) workflows and Durable Task

| Fact | Mark | Source |
|---|---|---|
| Latest .NET release 1.28.0 (2026-11-06); Python 1.26.0 (2026-11-13). Near-weekly releases, each with breaking changes. | [V-MS] | <https://github.com/microsoft/agent-framework/releases> |
| The date Agent Framework 1.0 itself went GA | [U] | not captured |
| Workflows: graph model (`WorkflowBuilder`), executors, typed edges, fan-out/fan-in, conditional routing, sub-workflows, declarative workflows. | [V-Learn] | <https://learn.microsoft.com/agent-framework/workflows/> |
| A workflow step can be deterministic code, an agent, or a human gate. | [V-Learn] | <https://learn.microsoft.com/agent-framework/journey/workflows> |
| Human-in-the-loop: `RequestPort` nodes in .NET. Checkpoints save and resume a run. | [V-Learn] | same |
| Durable Extension: GA 2026-11-17 for .NET and Python. Runs workflows on Durable Task; `ConfigureDurableWorkflows`; works self-hosted or on Functions. | [V-MS] [V-Learn] | <https://learn.microsoft.com/agent-framework/hosting/durable-extension> |
| Standard checkpoints and the Durable Extension are different mechanisms. | [V-Learn] | same |
| "Durable checkpointing doesn't make tools or external writes transactional or exactly-once." Side effects must be idempotent. | [V-Learn] | same |
| Foundry Agent Service workflows (the portal/YAML designer) | Preview [V-Learn] | <https://learn.microsoft.com/azure/foundry/agents/concepts/workflow> |

**Suited to intake → extract → confirm → evaluate?** Technically yes. For this project, no for R1. [Inference]
- The pipeline is linear with one human gate. A Dataverse status on the intake item covers it.
- The BFF already has JPS playbooks and the ADR-013 tool framework. Agent Framework would be a second orchestration model.
- The Durable Extension needs its own host (ADR-052).
- The release cadence means pinning and regular upgrade work.

Revisit if intake needs multi-agent routing or multi-day conversational clarification.

### Q4. Microsoft rules and decision offerings

| Offering | What it is | Fit as the engine |
|---|---|---|
| **Azure Logic Apps Rules Engine** | BizTalk-derived Rete inference engine. GA May 2025 (Azure update AZ491820, 2026-05-22 [S]). Rulesets are XML, authored in the Microsoft Rules Composer desktop tool. Facts are XML or .NET objects. Runs inside a Logic Apps Standard project: .NET facts through a custom-code function, XML facts through the "Execute Rules Engine" action, which is still preview. [V-Learn] <https://learn.microsoft.com/azure/logic-apps/rules-engine/rules-engine-overview>, <https://learn.microsoft.com/azure/logic-apps/rules-engine/create-rules-engine-project> | **No.** Tied to Logic Apps Standard hosting (a new plan per stamp). Versioning is a ruleset version number, not effective-dated or bitemporal. Authoring is a Windows desktop tool, not an API an AI draft-and-verify flow can target. Forward-chaining inference is the wrong model for date arithmetic. [Inference] No Ignite 2026 update. |
| **Logic Apps Decision actions** | Yes/No, Choice, Score actions on the `Microsoft-Decision-1` model. Public preview, Logic Apps Automation only, $0.042 per million input tokens. [V-MS] | **No.** A model judgement, not deterministic. |
| **Dataverse business rules** | Field-level logic on forms and, at entity scope, on save. | **No.** Not versioned by effective date, not testable as packs. Not re-verified today. [Prior knowledge] |
| **Power Fx functions / low-code plug-ins** | Functions are preview; instant low-code plug-ins deprioritised; automated low-code plug-ins preview. [Prior 2026-09-25] | **No.** Preview, and plug-in-backed, which ADR-002 rules out. |
| **Power Automate / Copilot Studio flows** | Workflow automation; the Copilot Studio classify node uses a decision-scoring model. [V-MS] | **No.** Orchestration, not a rules engine. No decision-table capability announced. |
| **`microsoft/RulesEngine`** | OSS .NET library, MIT, 4.4k stars, 45 open issues, not archived. Targets .NET 6/8/9/10. Rules are JSON with lambda-expression strings. Maintained by two named maintainers. [V-MS] <https://github.com/microsoft/RulesEngine> Latest release and last commit date not captured. [U] | **Not as the core.** It evaluates boolean expressions. It has no effective-dating, no calendar arithmetic, no outcome plan. Expression strings are harder to verify than a typed rule model. [Inference] |

Conclusion: build the evaluator. The hard parts (bitemporal versions, jurisdiction calendars, deterministic plans, dry-run) are not provided by any of these.

### Q5. Document and email intake AI

Azure Content Understanding — [V-Learn] unless marked:
- GA on API `2025-11-01`. `2026-06-01-preview` is public preview. <https://learn.microsoft.com/azure/ai-services/content-understanding/whats-new>
- Custom analyzers with `extract`, `classify`, `generate` field methods. Up to 1,000 fields per analyzer. Classification up to 200 types.
- Confidence and source grounding for all three field methods, in both API versions. Opt in with `estimateFieldSourceAndConfidence`. <https://learn.microsoft.com/azure/ai-services/content-understanding/document/analyzer-improvement>
- Microsoft's stated use: "route low-confidence or insufficiently grounded extractions for human review".
- **Email is a supported input**: `.eml`, `.msg` (async up to 200 MB, 10 million characters). <https://learn.microsoft.com/azure/ai-services/content-understanding/service-limits>
- **Attachments are not field-extracted**: "For digital embedded files, only the top level document will support field extraction." We must split attachments and analyse each.
- Digital formats (including MSG, EML) bill on the lowest "minimal" content-extraction meter. <https://learn.microsoft.com/azure/ai-services/content-understanding/pricing-explainer>
- Agentic mode (preview only, `2026-06-01-preview`, one input file per request): multistep reasoning and validation over a document. <https://learn.microsoft.com/azure/ai-services/content-understanding/document/overview>
- Labeled-sample training is for document analyzers and does not support `generate` fields.
- December 2026: Document Intelligence and Content Understanding now share one Studio and Foundry experience; new regions West US 2 and North Europe.
- Ignite: adds GPT-5.6, GPT-6, GPT-6.1 as analyzer models. [S] <https://devblogs.microsoft.com/foundry/content-understanding-adds-gpt-5-6-gpt-6-and-gpt-6-1-choose-the-right-model-for-your-workload/>
- No new "agentic document processing" product was announced at Ignite 2026. [V-MS for the Book of News; other blogs U]

Versus Document Intelligence: Microsoft routes high-variation documents to a Content Understanding custom analyzer. [Prior 2026-10-14] Patent-office correspondence from ~200 offices is high-variation.

Foundry / Azure OpenAI structured outputs: not re-verified today. [Prior knowledge] `Microsoft-Decision-1.1` is GA in Foundry and positioned for classification and routing. [V-MS]

What is not known: the shape of grounding for `.eml`/`.msg` (character spans versus page polygons). [U]

### Q6. MCP

**API Management as MCP gateway** — [V-Learn] <https://learn.microsoft.com/azure/api-management/mcp-server-overview>
- Two modes: expose a managed REST API as an MCP server, or "expose and govern an existing MCP server" hosted elsewhere.
- Tiers: Developer, Basic, Standard, Premium, and the v2 tiers. Not Consumption. Also the self-hosted gateway.
- Limits: tools only (no MCP resources or prompts); not supported in workspaces.
- "Currently, policies apply to all API operations exposed as tools in the MCP server." No per-tool policy.
- Policies: rate limit and quota, JWT validation (Entra or other), IP filter, caching. Do not read `context.Response.Body` in MCP policies.
- Inbound and outbound auth are configured separately; outbound credentials (OAuth client credentials or keys) stay in the gateway. <https://learn.microsoft.com/azure/api-management/secure-mcp-servers>
- MCP servers can be packaged into products (subscription, approval, quota). API Center acts as a private MCP registry.
- Azure AI Gateway became a standalone GA service on 2026-11-17. [V-MS] Its MCP feature set versus API Management was not compared. [U]

**Foundry Agent Service MCP tool** — [V-Learn] <https://learn.microsoft.com/azure/foundry/agents/how-to/tools/model-context-protocol>, <https://learn.microsoft.com/azure/foundry/agents/how-to/mcp-authentication>
- Auth: key-based, Microsoft Entra (agent identity or project managed identity), Entra client user delegation, OAuth identity passthrough.
- `allowed_tools` restricts tools. `require_approval` defaults to `always`.
- Toolboxes are the recommended way to attach MCP servers. One Learn link still titles the page "(preview)"; the .NET SDK is preview.

**Azure Functions MCP** — [V-Learn] <https://learn.microsoft.com/azure/azure-functions/functions-mcp-tutorial>, <https://learn.microsoft.com/azure/azure-functions/self-hosted-mcp-servers>
- Two options: the Functions MCP extension, or hosting a server built with the official MCP SDK.
- SDK-based ("self-hosted") hosting is public preview: stateless streamable-HTTP only, Flex Consumption only.
- App Service built-in auth implements the MCP authorization requirements (401 challenge, protected resource metadata); that feature is labelled preview.
- GA status of the MCP extension itself: not confirmed today. [U]

**MCP specification**
- Latest stable revision 2026-07-28; no newer revision or release candidate as of 2026-11-26. [S] <https://microsoft.github.io/mcp-azure-security-guide/whats-new/>
- Dynamic Client Registration is deprecated in favour of Client ID Metadata Documents. [S]
- Enterprise-managed authorization extension (ID-JAG), 2026-07-28 revision, published 2026-10-23. [S]
- Entra supports neither Dynamic Client Registration nor Client ID Metadata Documents. [Prior 2026-09-01]

**Consuming third-party IP-data MCP servers safely** — [Inference]
- Prefer the vendor's REST API through a typed `Sprk.Connect` client. It is easier to test and pin.
- If MCP is the only option: allow-list tools, keep vendor credentials server-side, rate-limit, log every call.
- Treat tool results as untrusted data. They become asset facts only after validation, and never as instructions to a model.
- A gateway earns its cost once there are several MCP vendors; for one vendor, the MCP C# SDK client in the connector is enough.

**Exposing the engine:** add tools to the existing BFF MCP server (`/mcp/legal-operations`). Evaluate and preview are read-only tools; applying a plan stays behind the executor gates. [Inference]

### Q7. Scheduling far-future deadlines

**Service Bus scheduled messages** — [V-Learn] <https://learn.microsoft.com/azure/service-bus-messaging/message-sequencing#scheduled-messages>
- Schedule with `ScheduledEnqueueTimeUtc` or the schedule API; the API returns a `SequenceNumber` needed to cancel.
- That sequence number is valid only while the message is scheduled.
- "Service Bus doesn't support recurring schedules for messages."
- Activation and cancellation are not mutually locked: a message being activated while cancelled is still delivered. Microsoft recommends avoiding the two "in close succession".
- Enqueue time is not delivery time; delivery depends on queue load.
- Maximum schedule horizon: not documented on the pages read. [U]
- Whether scheduled messages count against entity size: not confirmed today. [U]
- Duplicate detection window is at most 7 days, so it cannot deduplicate far-future messages. [Prior 2026-09-12]

**Durable timers:** arbitrarily long in .NET; see Q2.

**Functions timer on Flex Consumption** — [Prior 2026-09-12]: single dispatch through a blob lease, UTC only, no retry on failure, `IsPastDue` for missed runs.

**Best practice for "T-30, T-14, T-7" over thousands of deadlines with recalculation** — [Inference], consistent with the Service Bus workflow pattern quoted in Q2:

1. Each reminder is a row in Dataverse: deadline, kind, due instant, plan version, status.
2. An `IScheduledJob` sweep under the ADR-036 distributed lease runs every few minutes. It selects rows with `due <= now` and status pending. Selecting "due or overdue" makes outages self-healing.
3. The sweep enqueues one Service Bus job per row. The `IJobHandler` claims the row atomically and is idempotent on (deadline, kind, plan version).
4. Recalculation rewrites the rows. Nothing has to be cancelled.
5. Missed-deadline detection is the same sweep with a different predicate.
6. Do not hold far-future state in Service Bus: every date move would need a stored sequence number and a cancel, with the race above.

Host: the BFF (ADR-052 signals B2, B3). Move the sweep to a Functions timer only if volume makes F2 material.

## (c) Verification summary

| Topic | Status |
|---|---|
| Ignite Book of News content | Verified through a summarising fetch; page has no date |
| Durable Task Scheduler SKUs, limits, autopurge, timers, versioning | Verified on Learn |
| Durable Task Scheduler prices | **Unverified** (page masked figures) |
| Billing of split long timers | **Unverified** |
| Durable Extension for Agent Framework GA | Verified (two Microsoft blogs + Learn) |
| Agent Framework 1.0 GA date | **Unverified** |
| Logic Apps Rules Engine GA date | Secondary only |
| Logic Apps Rules Engine runtime (.NET version, Linux) | **Unverified** |
| `microsoft/RulesEngine` latest release date | **Unverified** |
| Content Understanding GA, email input, confidence/grounding | Verified on Learn |
| Content Understanding grounding shape for email | **Unverified** |
| API Management MCP capabilities and limits | Verified on Learn |
| Azure AI Gateway vs API Management for MCP | **Unverified** |
| Functions MCP extension GA status | **Unverified** |
| MCP spec status | Secondary only |
| Service Bus scheduled message maximum horizon and quota impact | **Unverified** |
| Dataverse BYO-MCP certification GA (target December 2026) | Prior note, not re-checked |

## (d) Open questions

1. What are the Durable Task Scheduler Consumption price per action and Dedicated price per CU in our stamp regions? Check the pricing calculator in a browser.
2. Volumes: how many live deadlines and reminders per customer, and how many records does a typical rule change touch? This decides whether impact preview needs Durable Task or Service Bus batches are enough.
3. Does ADR-052's task-hub-per-stamp rule hold for Model 1 customers on the Consumption SKU (5 task hubs per scheduler, 10 schedulers per region per subscription)?
4. Does Content Understanding return usable source spans for `.eml`/`.msg`, and how accurate is it on patent-office correspondence from non-English offices? Needs a live probe with real samples.
5. Is `Microsoft-Decision-1.1` better or cheaper than the current Azure OpenAI model for intake classification? Benchmark on labelled intake samples.
6. Which IP-data vendors offer REST, which only MCP, and what auth does each MCP server use (static key, OAuth, Entra)?
7. Can a Dataverse query serve the sweep predicate (`due <= now and pending`) at the expected row counts within API limits, or does the due-list need an index elsewhere (for example Redis)?
8. Does Service Bus document a maximum schedule horizon? Only matters if short-horizon scheduled messages are added later.
9. Re-check in January 2027: Foundry workflows GA, Dataverse BYO-MCP certification, Durable Task Scheduler disaster recovery GA.
