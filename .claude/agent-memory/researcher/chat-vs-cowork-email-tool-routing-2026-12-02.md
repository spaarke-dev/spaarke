---
name: chat-vs-cowork-email-tool-routing-2026-12-02
description: Why Copilot Chat used built-in Outlook draft but Cowork called spaarke_compose_email; documented routing levers (skills, descriptions, DA, admin, Home convergence) as of 2026-12-02
metadata:
  type: reference
---

## 2026-12-02: Chat vs Cowork routing of spaarke_compose_email vs built-in Outlook draft
**Question**: How do Chat and Cowork choose between built-in Outlook email and a connector MCP tool; what forces the connector in Chat; do DAs help; is Home unifying routing?
**Findings**:
- NO documented precedence between built-in capabilities and connector tools in either surface. Learn orchestrator page (plugins/orchestrator) covers DAs only: descriptions "influence selection, don't guarantee". Federated-connector overview: "Copilot selects relevant connector tools at runtime".
- Chat skills GA (Learn build-copilot-chat-skills; extensibility what's-new Nov 2026): plugin-distributed SKILL.md load in Chat; user picks explicitly or auto-invocation, user-controlled PER SKILL; Chat skills only for "Microsoft Copilot (Premium)", not Basic. Doc says test that "the intended connector or MCP tool is actually invoked" and tells skill authors to explain when/why to use the connector. Our package has ONLY `spaarke-decisions` (no email skill) -> nothing steers email in Chat.
- @ = agents only (design-guidelines agent-entry-points); connector @ mention undocumented. No admin control found to disable built-in Outlook draft/send in Chat; admins can only block plugin/MCP server/whole package (no per-skill block). DA `EmailActions` capability (schema 1.8+) = supervised send, opt-in; `Email` = read-only search.
- DAs do not run in Cowork GA (repo doc; no Learn page found saying otherwise). Cowork has its own built-in Email skill yet called Spaarke tool (observed) -> difference is empirical, not documented.
- Home Chat/Cowork toggle = Frontier since Oct 2026 (MC1479277, pub 2026-09-25, rev 2026-11-09; "Agents & Plugins replace Agents entry"). Auto-routing "mode selection will go away" appears only in press/summary, labelled future; MC page itself doesn't describe routing.
**Sources**: learn plugins/orchestrator, plugins/overview-plugins, plugins/build-copilot-chat-skills, plugins/administrator-guide, plugins/manage, copilot/cowork/{whats-new,cowork-faq,cowork-manage-plugins}, microsoft-365/copilot/extensibility/declarative-agent-manifest-1.9, microsoft-365/copilot/connectors/federated-connectors-overview, mc.merill.net MC1479277.
**Open questions**: does a Chat email-specific plugin skill actually win vs built-in Outlook (live test; side panel shows skills used); DA without EmailActions truly excludes built-in Outlook draft (inferred only); DA in Cowork Frontier status unverified.

Related: [[copilot-entry-points-mention-slash-prompts-2026-11-05]], [[federated-connector-widgets-writes-2026-11-05]], [[word-legal-review-skill-ms-alignment-2026-11-30]]
