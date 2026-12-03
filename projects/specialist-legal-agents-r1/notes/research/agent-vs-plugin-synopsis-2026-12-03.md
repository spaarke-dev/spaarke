# Agent vs plugin, and where an engine and the Agents SDK fit (synopsis, 2026-12-03)

Purpose: answer the owner's question "why an agent and not a plugin?" for the specialist legal agents, using Microsoft's current documentation (Learn, fetched 2026-12-03) and what this project has observed in the tenant. It builds on `copilot-surfaces-post-ignite-2026-11-23.md` and `../../phase0/g9/research.md` and does not repeat them.

Tags: **C** = Microsoft documentation (source list at the end). **O** = observed in our tenant. **I** = our inference.

## 1. The short answer

"Agent or plugin" is not a real choice. They sit at different layers:

- A **plugin** is the box: the installable package that people find, install and admins govern. "A plugin is an installable package … It brings together the skills, tools, and optional agents needed for a job in one unit" (C, plugins overview).
- An **agent** is one thing that can go in the box: "Agents … today, these are declarative agents" (C). Learn also says an existing custom engine agent "can be packaged in a plugin" (C, builder guide).
- **Who orchestrates** is the real question. Either Copilot's orchestrator decides what to call (declarative agents, skills, plain Copilot plus a connector), or our own **engine** does (a custom engine agent).
- The **Microsoft 365 Agents SDK** is not an engine. It is the plumbing that connects our engine to Copilot Chat and Teams through Azure Bot Service (activities, SSO, streaming) (C).

So every Spaarke option ships as a plugin. The decision is what goes inside it and whose orchestrator runs each job.

## 2. The four layers

| Layer | What it is | Microsoft's piece | Spaarke's piece |
|---|---|---|---|
| Delivery | The package people install and admins govern | Plugin (M365 app package), Tools Registry, Agent Registry, catalog (C) | Our plugin zip(s), R4 rows, owner-scoped install |
| Conversation | Who reads the user's message and decides what to do | Copilot orchestrator: declarative agent, skill, plain Copilot (C) | **Or** our engine, via a custom engine agent |
| Connection | How a message reaches our code | MCP or API action (Copilot calls a tool) **or** Agents SDK plus Azure Bot Service (every message comes to us) (C) | `/mcp/legal-operations` today; no `/api/messages` endpoint yet (G9, verified 2026-11-23) |
| Execution | Where the review, the profile and the record live | none | The BFF: playbook runtime, profile, gates, Decision Record |

The execution layer is always ours and always deterministic once it is called. The only part Copilot can skip is the conversation layer's decision to call it.

## 3. The options, side by side

| | A. Plugin: skill + connector (no agent) | B. Plugin: declarative agent + action (what G1 tests in Chat) | C. Custom engine agent (Agents SDK + our engine), packaged in a plugin | D. No chat: server entry points |
|---|---|---|---|---|
| Who decides to call our tool | Copilot's orchestrator | Copilot's orchestrator, guided by our instructions | **Our code, every turn** | Our code (pipeline, Console) |
| Guaranteed call? | No | No: "Evaluate representative tasks instead of treating instructions as a deterministic workflow engine" (C) | Yes: every message reaches our handler | Yes |
| Copilot Chat | Yes: skills GA in Chat (C); connector works via Dev Portal registration (O) | Yes, GA (C, O) | Yes, GA (C) | n/a |
| Cowork | Yes: Cowork's documented extension model is skills + connectors (C, O) | Frontier private preview only (C) | Not documented (C absent) | n/a |
| Word | Our skills listed but never run (O) | Yes: whole open document as plain text, tables dropped (C) | **Not supported** per known issues (C); the agents-overview page says Word is a channel (C): the docs disagree | n/a |
| Teams / Outlook | Cowork runs in Teams and Outlook (C) | Teams yes; classic Outlook (C) | Teams yes; Outlook web new 2026-11-17 (C); Outlook known-issues row says no (C, conflict) | Email intake (#3128) |
| Uploaded .docx / .pdf | Cowork skills read an uploaded document (C, Cowork plugin example); whether the file itself, not its text, reaches our tool is untested in Cowork and Chat | Copilot reads the attachment and retypes text into the tool (O: `documentChars` drift, B4) | **No file attachments in Copilot Chat** (C known issues); Teams file handling untested (I) | Yes: the pipeline takes the file |
| Sees the earlier Copilot conversation | Yes | Yes | No: "can't access Copilot conversation history" before the @mention (C) | n/a |
| Microsoft's legal skills alongside | Yes, same Cowork task (C) | No reuse across agents (C) | No documented path (C) | No |
| Who pays | Licence (Chat), credits (Cowork) (C) | Licence (C) | We host; no Copilot licence needed to use it in Chat (C) | We host |
| Auth | Connector OAuth (A1), works (O) | Same (O) | Bot OAuth connection; secret-free only single-tenant (FIC) (C), so Model 1 needs an ADR-028 A4 exception (G9) | BFF auth as today |
| Build state | Built (accelerator, mcp-r1) | Built (G1 packages) | Not built: `SpaarkeAgentHandler` unregistered, SDK pinned 1.0.1 (G9) | Partly built (#3128) |

## 4. Mapping to the specialist requirements

| Requirement | What it needs | Which option meets it |
|---|---|---|
| The review always runs, with the attorney's own profile, server-side | Our code runs the review whenever it is asked for | All options **once called** (execution layer). Only C and D guarantee the call |
| The Decision Record is written by Spaarke only | Records written by the runtime, never from model text | All: write only inside the tool or engine; a skipped call writes nothing (I) |
| Attorneys work in Copilot (Chat, Cowork) | A presence in both | A in both, B in Chat (Cowork preview only), C in Chat only |
| Upload a .docx or .pdf, never paste | The file, or a reference to it, reaches our code intact | A and B: Copilot reads the upload, but our tool gets retyped text (B, O) or untested (A). C has no Chat attachments (C). **Any option** works if the user points at a document Spaarke can already read (SPE, OneDrive) and we fetch it by reference (I) |
| Microsoft's legal skills as a baseline where available | Run beside them | A only (same Cowork task) |
| Specialists define their own capability | Our prompts, our playbooks, our model choice | Execution layer in every option (our JPS runtime). C adds our own conversation logic too |
| Multi-tenant, no secrets (ADR-028 A4) | Federated credentials across tenants | A, B, D today. C blocked for Model 1 until Microsoft ships multitenant FIC |

## 5. What this means (I)

1. **The plugin is the delivery unit in every case.** We were never choosing between "agent" and "plugin". G1's Chat packages are plugins that contain a declarative agent; the Cowork packages are plugins that contain a skill.
2. **The guarantee comes from where the work runs, not from the package type.** Put the specialist review, the profile and the record in the engine (BFF) behind one tool that takes a document reference. Then Copilot's only decision is whether to route the request there. Copilot's own docs give this shape: "A service can own the business process while the agent gathers inputs, invokes a supported action, and presents the result" (C).
3. **Copilot's routing decision cannot be made deterministic inside Copilot.** We can push it up (explicit `/skill` in Cowork, @agent in Chat, a tool whose output Copilot shows unchanged, measured in G1) and make a skip visible (no Spaarke review id means no Spaarke review), but not to 100%.
4. **A custom engine agent is the only way to own every turn in a Copilot chat window**, and today it buys that only in Chat and Teams, without file attachments in Chat, without the earlier conversation, without Microsoft's legal skills, and with a single-tenant auth limit. It is a real option for a dedicated "Spaarke specialist" chat, not a replacement for the Cowork and Word presence.
5. **Engine and SDK placement:** our engine already exists (the playbook runtime in the BFF). The Agents SDK would add a front door to it (`/api/messages`, Bot OAuth, streaming), as G9 listed. Build it only if G1 shows the routing skip rate is unacceptable for the specialist workflow in Chat.

Proposed direction for the G1 decision record (D-A1/D-A7, owner to decide): ship plugins (skill + connector for Cowork; declarative agent for Chat) that route to one server-side specialist tool per job, with documents by reference and records written only by the engine. Measure the routing skip rate in G1 (variants c and c2). Keep the custom engine agent as a G9 spike, triggered by that measurement.

## 6. Open checks (tenant)

1. Chat: does an attached .docx/.pdf reach a plugin tool as a file, or only as retyped text?
2. Cowork: the same question for an uploaded .docx and .pdf.
3. Custom engine agent: does it appear in Cowork or Word in our tenant (the docs disagree on Word and Outlook)?
4. Teams: can a custom engine agent receive an uploaded file in a personal chat?
5. Document by reference: can a Cowork or Chat turn hand our tool a OneDrive or SPE file id without the user pasting text?

## Sources (C, Microsoft Learn, fetched 2026-12-03)

- What is a Microsoft 365 Copilot plugin?: https://learn.microsoft.com/en-us/plugins/overview
- Build solutions for Microsoft 365 Copilot (builder guide): https://learn.microsoft.com/en-us/plugins/builder-guide
- Declarative agent architecture: https://learn.microsoft.com/en-us/plugins/declarative-agent-architecture
- Compare declarative and custom engine agents: https://learn.microsoft.com/en-us/plugins/agents-overview
- Custom engine agents overview: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/overview-custom-engine-agent
- Bring your agents into Microsoft 365 Copilot (Agents SDK): https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/bring-agents-to-copilot
- Known issues (custom engine agents): https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/known-issues
- Extensibility FAQ: https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/faq
- Build plugins for Copilot Cowork: https://learn.microsoft.com/en-us/copilot/cowork/cowork-plugin-development

Secondary (not relied on for facts): https://blog.lukesteward.co.uk/m365-copilot-agent-types-compared ; https://spknowledge.com/2026/09/16/declarative-agents-vs-custom-engine-agents-copilot-license/
