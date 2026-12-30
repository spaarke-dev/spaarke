# Dataverse access paths: developer tool, Spaarke MCP, BFF, direct Web API

> Written 2026-11-30 for the owner ("we need to be clear the distinction between the Dataverse MCP we use for development … versus a Spaarke MCP … and when we would use a Dataverse API versus our BFF API").
> Status: **explanation + proposed rule, awaiting owner decision.** Facts were checked against master and the mcp-r1/r2 branches on 2026-11-30.

## 1. Five things that get called "Dataverse" or "MCP"

| # | What it is | Who uses it, as whom | Goes through the BFF? | Where it is used |
|---|---|---|---|---|
| A | **Microsoft's Dataverse MCP server**, run locally (`.mcp.json`: `npx @microsoft/dataverse mcp https://spaarkedev1.crm.dynamics.com`) | Claude Code sessions, **as the developer's own login**, against DEV | No: straight to Dataverse | Development only: schema look-ups, debugging, checking data. Set up by `projects/mcp-dataverse-implementation` (done 2026-04-06); guide `docs/guides/DATAVERSE-MCP-INTEGRATION-GUIDE.md`, skill `dataverse-mcp-usage` |
| B | **Microsoft's Dataverse MCP / Dataverse in Copilot**: Copilot Studio's Dataverse MCP connection, and "Business Apps in Work IQ" (on by default for new production environments created after 2026-09-30) | Microsoft 365 Copilot or a Copilot Studio agent, as the signed-in user | No: straight to Dataverse tables, as that user's security roles allow | Microsoft's feature. In our dev tenant, D5 "Spaarke Dataverse MCP" is one of these, built by hand in Copilot Studio |
| C | **The Spaarke MCP server**: our BFF route `/mcp/legal-operations` | Microsoft 365 Copilot, Cowork and our agents, through the "Spaarke MCP" connector, **as the user** (on-behalf-of; never app-only) | Yes: it is part of the BFF | The product's door from Copilot. Tools are business actions (`spaarke_show_decisions`, and on mcp-r2 documents, tasks, playbooks, search …), not tables. Writes keep the BFF's rules: the write path, idempotency, and no model-callable write tools |
| D | **The BFF's in-app AI tools named `dataverse.*`** (`dataverse.read_query`, `dataverse.create_record`, …) | The Spaarke Console's own chat, as the user (`IDataverseUserClient`, on-behalf-of) | Yes: implemented inside the BFF | Spaarke's own AI. They borrow Microsoft's Dataverse MCP **tool names** so prompts carry over, but they do **not** call Microsoft's server: the BFF runs them, with its side-effect gates |
| E | **Direct Dataverse Web API from client code** (`Xrm.WebApi` in a form script, PCF or code page) | Our own UI, as the user | No | Simple, single-record reads and writes inside Power Apps, per `docs/standards/DATA-ACCESS-DECISION-CRITERIA.md` |

The confusing part is that A, B and D all say "Dataverse MCP". Only A and B are Microsoft's server. D is ours, with borrowed names.

## 2. When to use the Dataverse API and when to use the BFF

The existing standard (`docs/standards/DATA-ACCESS-DECISION-CRITERIA.md`) already decides this for our own UI:
- **BFF:** any write to a table with a write-path rule (ADR-002: no plugins, one server-side owner per rule), anything with AI or playbooks, anything that spans systems (SharePoint Embedded, Graph, Service Bus), on-behalf-of calls, bulk writes over 50 records, audit, and streaming.
- **Direct `Xrm.WebApi`:** only single-record reads or writes with no rule attached, inside the Power Apps host, and simple lookups.
- Server-side .NET never uses `Xrm.WebApi`.

What the standard does **not** say yet is anything about Copilot or MCP. It has no row for them. That gap is the confusion.

## 3. Proposed rule (for the owner)

1. **Copilot reaches Spaarke only through the Spaarke MCP server (C).** Anything Spaarke ships into Microsoft 365 Copilot (connector, plugin, skill, agent) calls the BFF's `/mcp/{area}`, never Dataverse directly. Reason: C is the only path that keeps the BFF's rules. Those are the ADR-002 write path, the Decision Record, idempotency (R8), refusal of model-callable writes, and the A10 token checks. A and B write straight to tables and skip all of them.
2. **Microsoft's Dataverse MCP server (A) is a developer tool.** It runs as a developer, against DEV, from Claude Code. It is never part of a product feature, a customer deployment or a shipped agent. (Microsoft also bills it per Copilot credit outside Copilot Studio.)
3. **Spaarke does not build agents on Microsoft's Dataverse connection (B).** If a capability needs Dataverse data in Copilot, it becomes a Spaarke MCP tool. In a customer tenant, Microsoft's own Dataverse-in-Copilot is the customer's choice; Dataverse security roles govern what it shows. We document that and don't depend on it.
4. **In-app AI tools (D) stay inside the BFF.** Their `dataverse.*` names are a naming convention, not a call to Microsoft's server.
5. **Our UI follows the existing standard (E).** No change.

If you agree, the follow-up is a short section in `docs/standards/DATA-ACCESS-DECISION-CRITERIA.md`, "Copilot and MCP surfaces", carrying rules 1–4, plus one line in `.claude/constraints/copilot-tenant.md`.

## 4. What this means for D5 "Spaarke Dataverse MCP"

D5 is a type-B agent: Copilot Studio, Microsoft's Dataverse connection, built by hand in May 2026, with no source in the repo. Under rule 3 it is not a Spaarke product path. The accelerator's `notes/component-protocol.md` §7 still says a future connector should "extend" D5 and "Spaarke AI". That line predates the Spaarke MCP connector, and "Spaarke AI" is now deleted. Under rule 1 the thing to extend is C, not D5, and the line needs updating if you agree. Recommendation: delete it, like the Power Apps drafts, unless you use it yourself for ad-hoc questions. In that case keep it as your personal tool, record it as such, and keep it out of any package.
