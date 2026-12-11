---
name: rules-engine-ai-ipdata-research-2026-12-07
description: 2026-12-07 research for spaarke-rules-engine-r1 (deterministic legal rules engine, IP docketing first) - AI+rules evidence, rule representation recommendation, date-computation rules, IP office APIs/MCP state, design rights, 2026 market. Full note in projects/spaarke-rules-engine-r1/notes.
metadata:
  type: project
---

# Rules engine + AI + IP data research (2026-12-07)

**Question**: State of the art for AI around a deterministic legal rules engine; rule representation for .NET 10; date-computation correctness; IP data APIs/MCP; design rights; 2026 docketing market.

**Full findings**: `projects/spaarke-rules-engine-r1/notes/research-rules-ai-ipdata-2026-12.md` (check it exists before citing). Owner's draft design lives outside the repo (`Downloads/IP-DOCKETING-RULES-ENGINE-DESIGN.md` v0.2).

**Findings**
- Evidence for extract-then-compute: arXiv 2608.15270 (pipeline 90.2% vs direct LLM 61.2% on jointly answered cases; errors are trigger-event extraction, not arithmetic; abstains ~1/3). arXiv 2607.23386: exception-chain collapse + same-alias model drift. No IP-office deadline benchmark exists; "DeadlineBench" repo 404 (unverified).
- Recommended representation: closed typed JSON schema = DMN-style unary tests + hit policy + FLAT date-formula step list (fits strict structured outputs, see [[configurable-action-catalogs-ai-config-authoring-2026-10-22]]). Not DMN XML/FEEL, CEL (.NET ports immature), JSONLogic, microsoft/RulesEngine, NRules. Power Fx (`Engine.Check`) only as a later escape hatch.
- Dates: periods always from the anchor, never chained (MPEP 710.02(e): Nov 30 -> Feb 28 -> Mar 30). EPO R.134(1) = any filing office closed extends; EPO 2027 closures in OJ 2026/06 A30. USPTO ad hoc closures 24+26 Dec 2025 arrive late -> calendars are bitemporal. Nager.Date needs paid licence key and does not model office closures. No NodaTime/holiday code in `src/` (grep 2026-12-07).
- IP data: no official office MCP servers; community ones (riemannzeta, parkerhancock/patent-client-agents, Patent Connector) not docketing-grade. USPTO ODP needs USPTO.gov account since 2026-06-18; PEDS/PatentsView/legacy Assignment APIs retired; TSDR separate key 60/min. EPO MyEPO API (Mailbox) is the authenticated firm feed. UKIPO has no public API; CNIPA closed to foreigners. Vendor MCPs: Clarivate IPOne (2026-05-29), PatSnap, Minesoft. Only standalone country-law rules licence found: Helios DocketEngine (now Anaqua) - availability unverified.
- Designs: EU reform Phase I 2025-05-01 / Phase II 2026-07-01 (renewal period ends on expiry date; surrender needed to stop deferred publication); US 15 yrs from grant, no fees, no Hague deferment; JP 25 yrs from filing. Needs asset-date anchors, silent-close watch periods, design-level children.

**Sources**: see section 8 of the notes file (arXiv ids above; epo.org OJ 2026/06 A30; EUIPO EX-25-1 Annex I and DLR summary PDFs; uspto.gov ODP registration notice; github.com/parkerhancock/patent-client-agents `research/BACKLOG.md`).

**Open questions**: ODP and EUIPO numeric rate limits; private USPTO correspondence API; EPO MyEPO multi-tenant credentials; Helios/CPI/Clarivate rule-content OEM terms; EUIPO deemed-notification rule; CN/KR design terms unconfirmed.

Related: [[rules-engine-ms-platform-ignite-2026-12-07]] (same-day Microsoft platform scan; consistent: build the evaluator, reject microsoft/RulesEngine), [[mcp-server-dotnet-bff-copilot-widget-2026-11-05]], [[content-understanding-vs-docintel-invoices-2026-10-14]]

**How to apply**: tooling notes for next time - Read tool cannot render PDFs here (no pdftoppm); `pdftotext -layout` in Git Bash works, including on PDFs that WebFetch saves as binary. Never `grep -r` over `src/` from Bash (ran 38+ min); use the Grep tool.
