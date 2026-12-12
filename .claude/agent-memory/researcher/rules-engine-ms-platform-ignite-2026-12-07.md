---
name: rules-engine-ms-platform-ignite-2026-12-07
description: Dec 2026 MS platform scan for the deterministic rules/docketing engine — Ignite 2026 (17-20 Nov) relevant items, Durable Task Scheduler limits/versioning/autopurge, Agent Framework durable extension GA, Logic Apps Rules Engine + Decision actions, Content Understanding email input, APIM MCP gateway limits, Service Bus scheduled-message caveats
metadata:
  type: reference
---

## 2026-12-07: MS platform for the rules engine (Ignite 2026 delta)
**Question**: Which Microsoft services fit a deterministic legal rules engine (pure evaluator, executor, long timers, approvals, impact preview, AI intake, MCP in/out), and what did Ignite 2026 change?

**Findings**
- **Ignite 2026 (17-20 Nov)**: the Book of News has nothing on Durable/Functions/APIM/Dataverse/Service Bus; those are in product blogs. Relevant: Durable Extension for Agent Framework GA 11-17 (.NET + Python); Durable Task Scheduler CMK GA (Dedicated only), private endpoints GA, DR + task queues preview; Azure AI Gateway standalone GA; `Microsoft-Decision-1.1` GA in Foundry (classification/routing model); Logic Apps "Decision actions" preview (model-based, Logic Apps Automation only); Business Apps in Work IQ GA 11-18 (business skills, Dataverse Ask API). No rules-engine or Dataverse rules/process announcement.
- **Durable Task Scheduler**: Consumption = per action, 500 actions/s, no HA, 10 schedulers/region/sub, 5 task hubs; Dedicated = per CU, 2,000 actions/s + 50 GB per CU, max 3 CUs, 25 task hubs. Autopurge (30 d default, 90 max) touches only terminal instances, so sleeping orchestrations persist. .NET timers arbitrarily long. Orchestration versioning in .NET SDK since AzureManaged 1.9.0 (CurrentOrOlder default); old code paths must stay until no instance uses them. Prices not obtained (pricing page masks figures).
- **Recommendation given**: reminders/deadlines = Dataverse rows + `IScheduledJob` sweep + Service Bus job, not an orchestration per deadline and not far-future scheduled messages; Durable Task only for bounded work (impact preview fan-out) in its own host. Build the evaluator; Logic Apps Rules Engine (BizTalk BRE, XML rulesets, desktop Rules Composer, Logic Apps Standard only) and `microsoft/RulesEngine` (MIT, expression strings) are not fits.
- **Content Understanding**: GA `2025-11-01`; `.eml`/`.msg` accepted; confidence + grounding for all field methods; embedded files (attachments) get no field extraction; agentic mode preview only. Dec 2026: DI and CU share one Studio; West US 2 + North Europe added.
- **MCP**: APIM governs existing MCP servers on all tiers except Consumption; tools only; policies apply per server not per tool; not in workspaces. Functions SDK-based MCP hosting still preview (Flex, stateless). MCP spec 2026-07-28 still latest (secondary source, 11-26).
- **Service Bus scheduled messages**: cancel needs the stored sequence number; activate/cancel race documented; no recurrence; max horizon not documented.

**Sources**: news.microsoft.com/events/ignite/2026/book-of-news; github.com/matthansen0/matts-ignite-2026-list (index of product blogs); techcommunity appsonazureblog 4573933 + 4573351; integrationsonazureblog 4574191, 4573643, 4574194; devblogs.microsoft.com/foundry/whats-new-in-foundry-agent-service-at-ignite-2026; Learn durable-task/{scheduler/durable-task-scheduler, scheduler/durable-task-scheduler-billing, scheduler/durable-task-scheduler-auto-purge, common/durable-task-timers, common/durable-orchestration-versioning, common/choose-orchestration-framework}; Learn agent-framework/hosting/durable-extension; Learn logic-apps/rules-engine/*; Learn content-understanding/{whats-new, service-limits, document/analyzer-improvement}; Learn api-management/mcp-server-overview; Learn service-bus-messaging/message-sequencing. Full write-up: `projects/spaarke-rules-engine-r1/notes/research-microsoft-platform-2026-12.md`.

**Open questions**: DTS prices; billing of split long timers; Agent Framework 1.0 GA date; Functions MCP extension GA status; AI Gateway vs APIM MCP features; CU grounding shape for email; Service Bus max schedule horizon.

Related: [[background-work-hosting-best-practice-2026-09-12]], [[content-understanding-vs-docintel-invoices-2026-10-14]], [[mcp-ecosystem-publishing-2026-09-01]], [[foundry-work-iq-delta-2026-10-29]], [[dataverse-plugins-state-alternatives-2026-09-25]]
