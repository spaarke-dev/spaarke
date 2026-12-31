# Search, Tasks, Briefings and Email in Microsoft 365 Copilot: User Guide

> **Last Updated**: 2026-12-30
> **Purpose**: What you can ask Spaarke for in Copilot Chat and Cowork, and what to do when Copilot looks somewhere else.
> **Audience**: Spaarke users with a Microsoft 365 Copilot licence.

---

## Before you start

- Connect Spaarke once: Copilot › Settings › Sources › Spaarke MCP › Connect.
- **Say "in Spaarke" or "from Spaarke"** in your request. Without it, Copilot often uses Outlook, SharePoint, OneDrive or Planner instead.
- Copilot shows you only what you may see in Spaarke.
- When Copilot asks you to allow a Spaarke action, nothing is saved or started until you allow it.

## What you can ask

| You want to | Say, for example | What you get |
|---|---|---|
| Find a matter, project or invoice | "Find the Brightwater matter in Spaarke" | A card with the results |
| Search documents | "Search Spaarke for documents about indemnification" | A card with the results. Follow the links to open a document |
| See a matter's documents | "List the documents on this matter in Spaarke" | A list |
| Get your briefing | "Give me my Spaarke daily briefing" | A card with your tasks, documents and matters. It can take up to half a minute |
| Get a matter's summary | "Summarise matter MAT-1042 in Spaarke" | The matter's AI summary. If there is none yet, Spaarke starts one; ask again in a minute or two |
| See a matter's finances | "What is the budget position of this matter in Spaarke?" | Spend, budget and alerts |
| See your portfolio | "Give me my matter portfolio in Spaarke" | Totals, matters at risk and overdue tasks |
| Work with tasks | "What is overdue in my Spaarke tasks?" or "Create a Spaarke task to file the reply by Friday" | A list, or a new task. You can also complete one |
| Run a playbook | "Run the Summarize Document playbook on this document in Spaarke" | A card that shows the progress and then the results |
| Start an analysis | "Start a Spaarke analysis of this document" | A link. Open it to run the analysis |
| Email about a matter | "Draft an email about this matter in Spaarke to the client" | A card with the draft |

## Playbooks

- **Name the playbook.** If you don't, Copilot lists the playbooks and asks which one to run.
- **The results are in the card**, not in Copilot's own reply. Copilot may add that it did not receive the output. That is expected: Spaarke does not send the results to Copilot itself.
- A run can take up to 50 minutes. You can have three runs going at once.

## Email

- Copilot only drafts. **You** press Send in the card.
- In Copilot Chat you may have to type the recipient's address.
- The email is sent from the shared mailbox and saved under the matter with its attachments.
- **"Its copy or its attachments were not fully saved"**: the email was sent. Do not send it again. If something you need is missing from the matter, ask your administrator.
- **"Email may have been sent"**: check Sent Items or the matter before you try again.

## If Copilot does not use Spaarke

1. Add "in Spaarke" to your request.
2. In Chat, check that Spaarke MCP is selected as a source.
3. Name the matter by its number.

## Related

- [Matters and projects in Copilot](SPAARKE-COPILOT-RECORDS-USER-GUIDE.md): view, create and change them.
- [Connector runbook](SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md) (administrators).
- [MCP server architecture](../architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md) (developers).
