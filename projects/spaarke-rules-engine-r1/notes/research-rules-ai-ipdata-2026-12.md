# Research: AI + deterministic rules engine, rule representation, date correctness, IP data sources, design rights, 2026 market

> **Date**: 2026-12-07 · **Author**: researcher subagent · **For**: `spaarke-rules-engine-r1` design (general deterministic legal rules engine; first use = patent, trademark and design docketing)
> **Read with**: `IP-DOCKETING-RULES-ENGINE-DESIGN.md` v0.2 (owner's Downloads; Appendix A is not repeated here), the owner's two PDFs (summarised in §0).
> **Companion notes (same folder)**: `research-microsoft-platform-2026-12.md` (Microsoft hosting, Durable Task, Content Understanding, APIM MCP — not repeated here), `codebase-seams-inventory.md`.
> **Evidence tags**: `[V]` verified this session against a primary or official page · `[S]` secondary source or search-result summary only · `[K]` researcher background knowledge, not re-verified this session · `[U]` unverified / not found. Legal content below is structural input for rule design, not legal authority; counsel validates every pack.

## Executive summary (12 lines)

1. Keep the engine a pure function and put AI only before it (extraction) and behind it (rule drafting). 2026 evidence supports this: extract-then-compute beat direct LLM answering 90.2% vs 61.2% on cases both answered, and the residual errors were in choosing the trigger event, not arithmetic.
2. Represent rules as a **closed, typed JSON schema**: DMN-style decision rows (unary tests + explicit hit policy) plus a **flat date-formula step list** over a closed operator set. Adopt DMN semantics, not DMN XML/FEEL.
3. No general expression language in rule data in R1. If an escape hatch becomes unavoidable, prefer Power Fx (Microsoft-maintained, typed `Check`) over CEL (.NET ports immature) or JSONLogic (untyped); never dynamic C#/LINQ strings (microsoft/RulesEngine) and no Rete (NRules).
4. Keep the schema shallow (max 5 nesting levels, no numeric/pattern constraints relied on) so it fits Azure OpenAI strict structured outputs; enforce semantics in a deterministic validator, not in the schema.
5. Always compute periods **from the anchor date, never by chaining** (US: Nov 30 + 3 mo = Feb 28, one-month extension = Mar 30, not Mar 28). Make this a schema-level rule, not a convention.
6. Office closure calendars are first-party, versioned, cited data (EPO OJ notice, USPTO notices, EUIPO decisions). Public-holiday libraries are not sufficient; Nager.Date now needs a paid licence key and does not model office closures. Use NodaTime `LocalDate` + office time zone.
7. Calendars are bitemporal like rules: ad hoc closures (USPTO 24 and 26 Dec 2025) arrive late and must produce a recalculation diff.
8. Highest-value "green" feeds are the **authenticated, firm-specific** ones: EPO MyEPO API (Mailbox), USPTO e-Office Action/Patent Center, IP Australia B2B. Public APIs (USPTO ODP, TSDR, EPO OPS) are for reconciliation and status, and cover published cases only.
9. No patent office publishes an official MCP server. Community MCP servers exist and are active but are not docketing-grade. Build our own connectors on official REST APIs; expose **our engine** as an MCP tool; treat vendor MCPs (Clarivate IPOne, PatSnap, Minesoft) as research enrichment only.
10. Licensing rule content: the only publicly documented standalone country-law licence found is Helios IP DocketEngine (now inside Anaqua via RightHub); current availability is unverified. Plan to author core jurisdictions; ask Anaqua/Helios, CPI and Clarivate directly about the long tail.
11. Design rights need three things patents and trademarks do not: a 6-month priority clock, a deferment "publish-or-surrender" family, and silent-close watch periods (Hague refusal window); plus design-level child records for partial renewal.
12. Market: incumbents now ship "agentic harness" intake (Anaqua, Questel, Clarivate IPOne); none publishes a rules engine with version/source provenance and impact preview. No public malpractice judgment tied to AI docketing was found; tribunals keep responsibility on the firm, which makes audit trail, four-eyes policy and reconciliation hard requirements.

---

## 0. What the owner's earlier research already establishes

**AI-Centric IPMS — Vision Brief (17 Nov 2026)** — relevant commitments:
- "AI drafts; rules decide deadlines": deadline math deterministic and versioned; AI may only propose docket entries for confirmation.
- Non-negotiable: **deadline calculations 100% accurate on the firm's historical test set** (this is the golden-set acceptance bar; see §3.4).
- "Show your work": every data point has a source; "Exceptions, not queues"; "Open by design: MCP and documented APIs, switchable model providers".
- Collect → Process → Decide flow; feeds named: USPTO, EPO, WIPO notices, foreign-associate letters, client instructions, portfolio transfers.
- Other absolutes that constrain intake design: no provider retention/training, ethical walls in AI context, export control for unpublished applications, full data export.

**Automated AI Docketing — Market Survey (6 Nov 2026)** — relevant findings:
- Six-stage pipeline (intake → AI/rules review → needs-a-task decision → matter matching → task creation → verification/audit) is common to all vendors.
- Recurring UI: one queue with Matched/Unmatched; three-part review card (what arrived / what was extracted / what will be created or closed); deadlines shown with trigger date, period, rule citation and arithmetic; configurable oversight (straight-through, one-step, two-step four-eyes).
- Anaqua reports accuracy rising 79% → 96% once deterministic checks wrapped the agents (vendor claim).
- Questel Equinox is the clearest deterministic pattern: PTO document code → pre-set task group, previewed with offsets before commit; Corporate+ re-evaluates tasks when base dates change and prompts before auto-closing tasks.
- OttoFlow: rule tiers for system / firm / client and provenance to document, rule, formula and verifier — the closest public analogue to the design's official/org split and stamping.
- Salesforce-based IPMS (IPfolio, Corporate+, Symphony) are the closest analogue to a Dataverse module.
- Gap confirmed by the survey: no vendor publicly shows rule versioning, impact preview, or publish-time static analysis.

**Codebase check (Phase 0 input, limited)**: no `NodaTime`, `Nager.Date`, `JsonLogic`, `Microsoft.PowerFx`, `RulesEngine` or `NRules` package reference in any `src/**/*.csproj`, and no `*Holiday*` / `*BusinessDay*` / `*BusinessCalendar*` class in `src/**/*.cs` (grep, 2026-12-07). The date library and calendars are net-new.

---

## 1. Integrating AI with a deterministic rules engine (2025–2026)

### 1.1 Evidence that the split is right

| Source | Finding | Design consequence |
|---|---|---|
| Zhyrko, Verberne, Han, *Time as Structure* (arXiv 2608.15270, v3 10 Nov 2026, AACL-IJCNLP 2026 SRW) `[V]` | LLM extracts a temporal dependency graph; a calendar-correct engine computes. On 427 generated cases the pipeline was right 90.2% vs 61.2% for direct answering on cases both answered. Pipeline abstains on about one third; counting abstentions as errors it is 60.4% vs 64.6%. On UK EAT judgments, GPT models' stated verdict contradicted their own working in 6 of 21 responses. Errors come "almost entirely from extraction (choosing the triggering event)". | Engine never guesses; abstention is a first-class result. Spend verification effort on **trigger-event selection** (intake classification + base date), which is where the design's dual-path check and yellow gate sit. |
| Simpson, Kozak, Doake, *Confidently Wrong: Exception Chain Collapse* (arXiv 2607.23386, 25 Jul 2026) `[V]` | Frontier LLMs fail on nested exceptions (exception to an exception). Same model alias drifted 96.6% → 100% between Mar and Apr 2026 with no version change. LLM-authored rules executed by an SMT layer beat three frontier models on 949 LegalBench cases (up to +41 points). | General-rule-plus-exception structures (design §3.5) must be evaluated by the engine. **Pin model versions** for extraction and re-run the extraction eval on every model change. |
| *L4M / Towards Trustworthy Legal AI* (arXiv 2511.21033, rev. Mar 2026) `[S]` | LLM agents formalise statutes into a typed schema compiled to Z3; solver checks consistency and conflicts. | Typed schema + solver-side conflict check is the mainstream pattern. |
| *Neuro-Symbolic Compliance* (arXiv 2601.06181, Jan 2026) `[S]` | LLM generates SMT constraints; solver computes minimal change to restore legality. | Counterfactual "what would have to change" is feasible for override guards. |
| *Know Your Limits* (arXiv 2606.16118, Jun 2026) `[S]` | Better accuracy does not imply faithful formalisation; LLMs misread formal representations. | Never use an LLM to verify its own rule draft. Verification = tests, static analysis, human. |
| Heydari, Leowald, *Closing the Loop* (arXiv 2606.23913, 22 Jun 2026) `[V]` | "LLM proposes, verifier disposes" on a Catala-extending calculus; demo includes German procedural deadlines. No accuracy numbers. | Names the pattern; no evidence yet that autoformalisation is reliable unattended. |
| Catala tax-law benchmark (NLLP 2025, aclanthology 2025.nllp-1.4) `[S]` | Few-shot GPT-4.1 produced syntactically valid Catala 88.8% of the time (as reported by a later paper). | Syntactic validity is not correctness; ~1 in 9 drafts fail even to parse in a rich language — an argument for a small closed schema with constrained decoding. |
| Beeck Center / Digital Benefits Network experiments (SNAP, Medicaid) `[S]` | LLM policy-to-code translation is "still early"; expert mapping remains the bottleneck. | Template-first authoring (design §4.4) is the right default. |
| LexKairos (arXiv 2608.09106), LexTime (arXiv 2506.04041) `[S]` | Benchmarks for legal temporal reasoning (Chinese law; event ordering). | Not deadline arithmetic; no IP docketing benchmark exists. |
| "DeadlineBench" (github.com/eigenweltlabs/deadlinebench) `[U]` | Surfaced once in search (DE/UK/US deadline tasks); the repository returned 404 by web and GitHub API on 2026-12-07. | Do not cite. Re-check before relying on it. |

No public benchmark of LLM accuracy on **IP office** deadline computation was found. The firm's historical test set (Vision Brief) plus official worked examples is the benchmark we have to build.

### 1.2 Rule authoring with verification ("LLM proposes, engine disposes")

Recommended pipeline for the Phase 4 authoring assistant, in order:

1. **Constrained draft**. LLM emits a rule in the JSON schema via strict structured outputs. Enum-constrain every reference (event types, attribute names, calendar ids, anchors) from the live allow-list. Shape is guaranteed, semantics are not (prior memo: `configurable-action-catalogs-ai-config-authoring-2026-10-22`).
2. **Passage-level citation with a deterministic quote check**. Each rule part (`trigger`, `offset`, `extension`, `exception` — the `supports` field of `sprk_rulesource`) carries a quoted excerpt and source locator. A non-LLM check confirms the quote is literally present in the stored source text; a miss rejects the draft.
3. **Independent redundancy**. Draft twice (different model or prompt), normalise, structurally diff. Disagreement routes to the human with both versions. (Redundant-formalisation equivalence checking is reported at 99% soundness outside law, arXiv 2511.09008 `[S]`, second-hand.)
4. **Tests generated from the source, not from the draft**. The LLM proposes golden cases from worked examples in the authority text (MPEP, EPO Guidelines, PCT Applicant's Guide); a human confirms expected dates. Tests derived from the drafted rule only confirm the draft against itself.
5. **Static analysis** (design §8.4) plus property and metamorphic tests (§2.5 below).
6. **Deterministic back-translation**. Render the rule to controlled English from the AST with code, not with an LLM, so counsel reviews exactly what will execute.
7. **Impact preview, then human publish** (design §8.3). AI never publishes.
8. **Abstention**. The assistant must be able to return "cannot formalise: needs attribute X / ambiguous passage Y" instead of a rule.

Related: P2T, *Executable Governance for AI* (arXiv 2512.04408, AAAI-26 workshop) `[V]` uses a compact DSL encoding scope, conditions, exceptions and required evidence — the same "small DSL + pipeline" shape. Padhye, *Software Engineering Methods for AI-Driven Deductive Legal Reasoning* (arXiv 2404.09868, Onward! 2024) `[V]` proposes mutation-guided example generation and metamorphic property-based testing for legal rules. CUTECat (concolic testing for Catala) `[S]` notes that computational law is deterministic and loop-free, which makes symbolic test generation tractable — a reason to keep the rule language free of loops and recursion.

### 1.3 Law-change monitoring

- Incumbent practice is staffed teams on a cadence: Anaqua quarterly law files, FoundationIP three times a year (design App. A; survey). No IP vendor publicly documents LLM-based law monitoring `[U]`.
- Transferable practice from regulatory-change tooling `[S]`: the LLM ingests old and new text, summarises the change and tags affected obligations; lawyers check all outputs (Simmons & Simmons case study). ICIS 2026 *From Detection to Decision* describes a human-centred change-review artifact.
- Concrete mechanism for us: hash-and-diff a watch list of official sources (EPO Official Journal, USPTO Federal Register and OG notices, WIPO PCT Newsletter and Madrid/Hague information notices, EUIPO Executive Director decisions, annual closure notices). The LLM classifies each diff (calendar / fee / time limit / procedure / none), and the `sprk_rulesource` table gives the deterministic list of dependent rules. Output is a review task, never a rule edit.
- Closure-calendar notices are the highest-frequency, lowest-ambiguity change class and a good first target.

### 1.4 Agent calls the engine as a tool (MCP)

- Expose read-only tools: `compute_deadlines` (dry run), `explain_outcome`, `list_applicable_rules`, `simulate_rule_change`. All return structured results with the derivation trace (rule key, version, anchor, period, roll, calendar entry, authority).
- **Date echo check**: every date in the agent's answer must appear in a tool result of the same turn; a deterministic post-check rejects any other date. This is the guard against the "verdict contradicts its own working" failure in 1.1.
- Writes do not go through MCP tools; they go through the executor and its gates (design §6). MCP tool annotations are untrusted hints; the server validates inputs and authorisation itself.
- The MCP specification had a major revision on 2026-07-28 (stateless architecture, governance, security hardening) `[S]`. Internet-facing MCP servers were assessed as widely exposed (arXiv 2608.00150) `[S]`.
- Existing Spaarke surface to reuse: `/mcp/legal-operations` and the `spaarke_*` tools (CLAUDE.md §1.1); see prior memo `mcp-server-dotnet-bff-copilot-widget-2026-11-05`.

---

## 2. Rule representation

### 2.1 Options assessed

| Option | Data-authored | Diffable | Static analysis | AI-draftable via JSON schema | .NET 10 fit | Verdict |
|---|---|---|---|---|---|---|
| DMN 1.5 XML + FEEL | Yes (XML) | Poor | Good in theory (hit policies, unary tests) | Poor (XML; FEEL is free text) | No vendor-grade .NET FEEL engine found `[U]` | Adopt the **semantics**, not the format |
| CEL (Google) | Expression strings | Fair | Typed, non-Turing-complete | Strings inside JSON | Only community ports: Cel.NET (last update Nov 2022), Cel.Core 1.0.3 (.NET 10), Cel.Compiled 0.0.10, Celly 1.2.0 `[S]` | Not for R1 |
| JSONLogic | Yes | Good | Weak (untyped) | Good | Community library | No (untyped, no date algebra) |
| Power Fx | Expression strings | Fair | Typed; `Engine.Check` parses and binds without running `[V]` | Strings inside JSON | Microsoft OSS; `Microsoft.PowerFx.Core` / `.Interpreter` v1.3.1 on Learn `[V]` | Preferred **escape hatch only** |
| microsoft/RulesEngine | JSON + C# lambda strings | Fair | None | Unsafe (arbitrary dynamic LINQ) | NuGet 6.0.1 listed Jul 2026; a fork says upstream is not actively maintained (issue #604) `[S]` | No |
| NRules | Rules in C# | Code | Rete | No | 1.0.4, Feb 2026 `[S]` | No (design already rejects Rete) |
| **Closed typed JSON schema (own)** | Yes | Yes (canonical JSON) | Yes, by construction | Yes | Plain `System.Text.Json` + NodaTime | **Recommended** |

DMN status: 1.5 is the formal version (published Aug 2024); 1.6 and 1.7 appear on OMG pages with inconsistent status `[S]`. FEEL remains the DMN expression language.

### 2.2 Recommendation

One rule version = one canonical JSON document with four parts:

1. **Match** — trigger event type plus a conjunction of unary tests over **declared, typed attributes**: enum-in-set, boolean, numeric or date range, is-null. No free-form expressions.
2. **Hit policy** — declared per rule group and output slot: `Unique`, `Priority`, `Collect` (DMN semantics). This is what makes overlap and gap analysis decidable: each rule is a box in a finite attribute space; overlap is box intersection; a gap is uncovered space.
3. **Date formula** — an **ordered, flat list of steps** over a closed operator set, for example: `anchor(ref)` → `plus(period)` → `cap(maxFromAnchor)` → `roll(policy, calendarId)`. Operators needed from §3: `plus` (years/months/weeks/days, always from the anchor), `endOfMonth`, `anniversary`, `earliestOf` / `latestOf`, `window(open, close)`, `cap`, `roll(forward|none)`, `notificationFiction(kind)`, `graceAfter(expiry)`.
4. **Outcomes** — the closed catalog (design §6.2).

Rationale against the stated requirements:
- **Authored as data, diffable**: canonical serialisation (sorted keys, normalised periods) gives a stable content hash to stamp on outcomes, and a semantic diff per field.
- **Statically analysable**: overlap, gap, cycle, anchor validity and the mandatory-bar guard are all computable without executing rules because there are no opaque expressions. Z3 (`Microsoft.Z3`) is optional, for cross-attribute constraints only.
- **AI-draftable**: a flat step list keeps nesting within the strict structured-output limit (5 levels, 100 properties; no `minimum` / `pattern` / `minItems` support — prior memo). A nested expression tree would not fit.
- **Deterministic and explainable**: each step yields one line of the derivation trace ("anchor 2026-11-30; +3 months = 2027-02-28; roll: Sunday → 2027-03-01").
- **Chaining is impossible to express**: an extension tier is `plus(4 months)` from the same anchor, never `plus(1 month)` from the prior tier (see §3.2, US and EPO both require this).

Derived attributes (for example "entity size", "is PCT national phase") are named, unit-tested functions in code, referenced by name from rule data. If tenants later need computed conditions, add Power Fx behind `Engine.Check` with a restricted function set (no `Now`, `Today`, `Rand`), and exclude such rules from overlap analysis with a visible warning.

### 2.3 Storage and versioning notes

- Store the canonical JSON and its hash on the `sprk_rule` version row; project trigger, jurisdiction, IP type and effective range into columns for the indexed lookup (design §12).
- The published JSON Schema is itself versioned (`schemaVersion` in each document); engine version, schema version and calendar version are all stamped (design §5.1).

### 2.4 What to borrow from Catala / OpenFisca / L4 / Blawx

- Catala: general rule plus explicit exceptions with priorities (already in design §3.5); one source paragraph ↔ one rule block (drives the `supports` citation granularity).
- OpenFisca: parameters separated from formulas and dated (periods, fee amounts and closure days are parameters with effective ranges, not rule text).
- L4 / Blawx / Logical English: no 2026 production evidence found `[U]`; nothing to adopt beyond controlled-English rendering.

### 2.5 Testing a rule pack beyond golden cases

Property and metamorphic relations the engine must satisfy for every rule (FsCheck or CsCheck in .NET):
- Determinism: same inputs give a byte-identical plan.
- Monotonicity: a later base date never yields an earlier due date.
- Roll idempotence: `roll(roll(d)) == roll(d)`; a rolled date is never a closed day.
- Cap: no tier exceeds the statutory maximum; the cap is itself rolled where the law says so.
- Anchor independence: tier N computed directly equals tier N computed after tiers 1..N-1 exist.
- Calendar locality: adding a closure day changes only dates that land on it.
- Override guard: an org alternative never yields a date later than the official bar (design §4.3).
- Version isolation: publishing version N+1 leaves existing outcomes unchanged unless a recalculation is approved.

Plus: **mutation testing of rules** (change an offset by one unit; at least one golden case must fail, otherwise coverage is inadequate) and **differential testing** against an independent oracle (a second implementation, an office's own calculator, or historical dockets).

---

## 3. Date computation correctness

### 3.1 Governing provisions

| Regime | Month / year rule | Closed-day rule | Deemed notification | Notes |
|---|---|---|---|---|
| EPC | R.131(2)–(5): period starts the day after the event; months end on the same-numbered day, else the last day of the month `[K]` | R.134(1): if **any** EPO filing office is closed, the period extends to the first day **all** are open and mail is delivered `[V]` | R.126(2) / R.127(2) since 1 Nov 2023: deemed delivered on the date the document bears; if received more than 7 days later, the period extends by the days beyond 7. Documents dated before 1 Nov 2023 keep the 10-day rule `[S]` | Extensions are computed from the start of the original period `[K]`. Renewal fees fall due on the last day of the anniversary month; 6-month surcharge period runs month-end to month-end `[K]` |
| PCT | R.80.1–80.3: same-number day, else last day of month `[S]` | R.80.5: non-working day or official holiday at the Office → next working day; unplanned closures count `[S]` | R.80.6: if a document is received more than 7 days after its date, the period extends accordingly `[K]` | R.82quater excuses delay (force majeure, e-outage) but **not** the priority period or national-phase entry `[S]` |
| US (patents) | MPEP 710.01(a): months by calendar date `[S]` | 35 U.S.C. 21(b), 37 CFR 1.7: Saturday, Sunday or federal holiday within DC → next business day `[S]` | Period runs from the mail / notification date on the action `[S]` | MPEP 710.02(e): the extended due date "is computed from the date stamped or printed on the action, as opposed to the original due date"; example Nov 30 → Feb 28 (29) → **Mar 30, not Mar 28**; never beyond the 6-month statutory maximum `[V via MPEP copy on bitlaw.com]` |
| EUIPO | EUTMDR / EUDR time-limit articles `[K]` | Annual Executive Director decision on closure days; outage extensions only for disruptions of 6+ consecutive hours in a working day; ad hoc regional extensions (EX-26-17, Poland, 7–9 Nov 2026) `[S]` | A User Area alert is not the notification and its failure does not change the time limit (EX-23-13, marked superseded) `[S]`; "deemed on 5th calendar day" rule `[U]` — confirm in the current decision | Designs: renewal basic period now the 6 months ending on the **expiry date**, not month-end `[V]` |
| WIPO Madrid / Hague | Regulations Rule 4 in each system `[K]` | Expiry on a day the IB or Office is closed → next open day `[K]` | — | Per-designation periods differ by Contracting Party declaration |

### 3.2 Calendars and libraries

- **EPO 2027 closure days** (OJ EPO 2026/06 A30, notice of 27 May 2026) `[V]`: all offices — 1 Jan, 26 Mar, 29 Mar, 6 May, 17 May, 24 Dec, 27–31 Dec, every Saturday and Sunday. Office-specific — 6 Jan, 27 May, 1 Nov; 8 Mar; 27 Apr, 5 May (office assignment inferred as Munich; Berlin; The Hague — confirm from the table). Because of R.134(1) the union of all three offices' closures is the effective calendar.
- **USPTO ad hoc closures** `[S]`: 24 and 26 Dec 2025 were closed by executive order; the USPTO treats them as federal holidays and deemed anything due 24–26 Dec timely on Mon 29 Dec 2025 (OG notice dated 29 Dec 2025). The same happened on 24 Dec 2024. A calendar entry can therefore be created **after** deadlines were computed.
- **Nager.Date** `[S]`: 2.19.1 (Jun 2026); commercial use requires a licence key via sponsorship, valid one year. It models public holidays, not office closures, bridging days, or office-specific holidays. Not suitable as the source of truth.
- **NodaTime** `[K]`: `LocalDate.PlusMonths` clamps to month end, matching R.131(4) / PCT 80.2. Month addition is not associative ((Jan 31 + 1 mo) + 1 mo = Mar 28 or 29; Jan 31 + 2 mo = Mar 31), which is why the formula language forbids chaining. Latest NodaTime version and .NET 10 support not checked this session `[U]`.
- **Calendar data model**: `(calendarId, date, closed, scope/office, sourceCitation, sourceUrl, publishedAt, recordedAt)`; versioned and stamped like rules; a late-arriving entry triggers the standard recalculation diff (design §8.5).
- **Time zones**: a deadline is a local date at the office (USPTO Eastern incl. DST; EPO Munich; WIPO Geneva; JPO Tokyo; IP Australia Canberra). Miss detection runs in the office's zone (design §3.4). An internal "file by" date for a firm west of the office is the same calendar day but an earlier instant; for an office east of the firm it can be the previous local day.

### 3.3 Golden-set edge cases (minimum list)

Month and year arithmetic
1. Event on the 31st, period ends in a 30-day month.
2. Event on 29, 30 or 31 Jan (or 30 Nov) with a period ending in February, leap and non-leap year.
3. Event on 28 Feb (non-leap) + N months → the 28th, not month end; event on 29 Feb + 12 months.
4. Tiers from one anchor vs chaining: US 3-month SSP from Nov 30 = Feb 28 (29); 4-month tier = Mar 30; 6-month statutory = May 30.
5. EPO extension computed from the start of the original period (4 months + 2 months = 6 months from the anchor).
6. Year periods across a leap day (12-month priority from 29 Feb).
7. Week and day periods crossing a DST change (date arithmetic must be unaffected).
8. Composite periods: 31 months from priority then 6 months from a later communication (EP entry + R.161/162); two anchors, each rolled once.

Closed days
9. Due date on Saturday; on Sunday; on a public holiday; on a holiday adjacent to a weekend (multi-day roll).
10. EPO: closure in one filing office only (Munich-only holiday) still extends the period.
11. EPO year-end bridging days (27–31 Dec 2027) and a period ending 24 Dec.
12. USPTO: federal holiday on a Saturday observed on Friday; on a Sunday observed on Monday.
13. USPTO ad hoc closure announced late (24 and 26 Dec 2025 → 29 Dec 2025): recalculation produces a diff, history retained.
14. The statutory maximum itself lands on a closed day (US 6-month date on a Sunday).
15. Deadlines that do **not** roll (define per rule; e.g. term expiry vs fee payment), tested explicitly as `roll: none`.
16. Different calendars for the same matter: PCT priority period measured at the receiving Office vs national-phase deadline measured at the designated Office.
17. EUIPO outage shorter than 6 hours (no extension) vs 6+ hours (extension).
18. Regional ad hoc extension that applies only to parties in one country (EUIPO EX-26-17): attribute-conditioned calendar.

Notification and start-date fictions
19. EPO communication dated before 1 Nov 2023 (10-day rule) vs on or after (date of document).
20. EPO or PCT document received 8+ days after its date: extension by the excess days; exactly 7 days: none.
21. US action with mail date vs electronic notification date differing; period runs from the date on the action.
22. Base date corrected after tasks exist (re-mailed action; corrected filing date): recalculation diff.
23. Event date vs the day after as the first day of the period (EPC R.131(2)).

Extensions, grace and remedies
24. US extension months 1–5 capped at the 6-month statutory period; SSP of 2 months vs 3 months.
25. EPO further processing: 2 months from the loss-of-rights communication (new Action anchor, not the missed date).
26. Re-establishment: 2 months from removal of cause, capped at 1 year from the missed limit (two caps, earliest wins).
27. EP renewal fee: due last day of the anniversary month; surcharge period ends on the last day of the sixth month (Aug 31 → last day of Feb).
28. US maintenance fee: window opens at 3 / 7 / 11 years, due 3.5 / 7.5 / 11.5, grace to 4 / 8 / 12, with roll on the last day.
29. Trademark renewal with 6-month grace; US §8 window between the 5th and 6th year plus grace; 10-year cycles from registration.
30. EU design renewal: basic period ends on the expiry **date**; grace starts the next day and ends 6 months later; restitutio one-year period starts after the grace period (differs from EUTM).
31. Hague: refusal window 6 vs 12 months by designated party, counted from publication; silent close when the window lapses.
32. Deferment: 30 months from the earlier of filing or priority; shortened by a designated party's declaration; not available when the US is designated.

Time and system
33. Filing after midnight office time but before midnight firm time (late), and the reverse.
34. Office-local "today" at the miss sweep on the day of a DST change.
35. Rule version boundary: Action base date the day before and the day of a new version's `effective_from`.
36. Rule changed retroactively: bitemporal query "what did we say on date X" vs "what do we say now".
37. Missing attribute needed by a condition: engine returns "cannot evaluate", never a default.
38. Two org rules matching the same scope: rejected at publish, not resolved at run time.

### 3.4 Acceptance bar

Vision Brief: 100% on the firm's historical test set. Structure the set as (a) official worked examples per jurisdiction with citation, (b) the edge cases above, (c) historical docket entries replayed, with every production correction added (design §14).

---

## 4. Third-party IP data: APIs, terms, MCP

### 4.1 Source table

| Source | Access | Events / status exposed | Terms and limits | MCP available? |
|---|---|---|---|---|
| **USPTO Open Data Portal** (`api.uspto.gov`) | REST/JSON + bulk; API key; **USPTO.gov account required since 18 Jun 2026** `[V]` | Patent File Wrapper: application data, continuity, transaction history, documents, PTA, attorney; PTAB v3; petition decisions; office-action search/rejections `[S]` | Public (published) cases only. Numeric rate limits not found `[U]`; clients must handle HTTP 429. Keys can be deactivated if the profile is incomplete `[S]` | Community only: `riemannzeta/patent_mcp_server` (MIT, v1.8.4, 42 active tools), `parkerhancock/patent-client-agents` (Apache-2.0), `cmanohar/mcp-uspto`, blen-labs |
| USPTO retired APIs | — | PEDS retired 14 Mar 2025 `[V]`; PatentsView API shut Mar 2026; developer.uspto.gov Office Action and Enriched Citation APIs decommissioned early 2026; legacy Assignment API decommissioned 5 Jun 2026 → Assignment Center `[S]` | API churn is a standing risk; isolate behind a connector interface | — |
| **USPTO TSDR API** | REST; **separate** API key | Trademark status, prosecution history, documents | 60 requests/min per key; 4/min for PDF, ZIP and multi-case downloads `[S]` (community README adds peak/off-peak tiers) | Community only |
| USPTO Patent Center / e-Office Action | Authenticated UI; XML download from the workbench; e-Office Action emails. No documented system-to-system correspondence API found `[U]` | The firm's own correspondence, incl. unpublished cases | Identity verification required for all users since 11 Sep 2025 `[S]` | No |
| **EPO OPS v3.2** | REST; registration | Bibliographic, family, INPADOC legal events, EP Register procedural steps, full text, images | Free up to 4 GB per calendar week; above that EUR 2,800 per year; about 10 searches/min per IP tolerated; fair-use charter; data may be included in own products `[S]` | Community only: Patent Connector (Funktionslust GmbH, v1.16.1, hosted or self-hosted), patent-client-agents |
| **EPO MyEPO API** (Mailbox, application info) + Online Filing 2.0 API | Authenticated B2B: client ID/secret from EPO support, Okta token, company admin assigns Mailbox rights; sandbox with dummy data `[V/S]` | The firm's own EPO communications (documents + metadata) and application information; OLF 2.0: EP forms and status | Cost not stated. Legacy eOLF decommissioned 1 Jan 2026 `[S]` | No |
| European Publication Server | Web service | Publications | 5 GB per sliding 7 days per IP `[S]` | No |
| **WIPO PATENTSCOPE** | Paid SOAP web service and bulk (CHF figures on the data page, not confirmed for 2026) `[S]` | PCT publications and bibliographic data | Subscription | No |
| WIPO Global Brand DB / Global Design DB (incl. Hague collection), Madrid Monitor | UI; API restricted to collaborating offices; automation forbidden by ToS; Madrid bulk is paid `[S, community research]` | Status in UI | Do not automate | No |
| WIPO ePCT / eMadrid / eHague | Authenticated applicant portals; notifications by email | The holder's own notifications | Applicant-side API not confirmed `[U]` | No |
| WIPO API Catalog (`apicatalog.wipo.int`) | Index of IP-office APIs with subscription type `[S]` | — | Use to track new office APIs | — |
| **EUIPO API Portal** (`dev.euipo.europa.eu`, sandbox) | REST, OAuth 2.0; subscription with proof of identity; Open Data daily XML | Trademark Search, Design Search (status, register data); filing APIs | Conditions of Use (Annex I to Decision EX-25-1, dated 29 Jan 2026) `[V]`: revocable, non-exclusive, non-transferable, royalty-free licence; rate limits at the Office's discretion, changed by notice; no circumvention via multiple accounts; the Office may review the API client. Numeric limits not public `[U]`. TMview / DesignView have no documented API `[S]` | Community (credentialed) only |
| **UKIPO** | One IPO Patents service live 31 Mar 2026; no public search API, timeline "to be confirmed"; TM Journal weekly XML `[S]` | — | Directions for One IPO digital services in force 1 Apr 2026 refer to API submissions `[S]` | No |
| **JPO** Patent Information Retrieval APIs | REST; trial since Jan 2022; registration by email with stated purpose `[S]` | Patents, designs, trademarks progress information; One Portal Dossier | Daily access limits per API (Handbook v2.0); terms of use | Community wrapper |
| **KIPO** KIPRIS Plus | REST/XML; service key | Korean patents, designs, trademarks | ToS forbids sharing keys → bring-your-own-key per tenant; foreign-developer path is manual `[S]` | Community (KIPRIS MCP) |
| **CNIPA** | No usable public API for foreign entities; registration needs a mainland mobile number `[S]` | — | Route via EPO OPS INPADOC or a commercial provider | No |
| **IP Australia** | REST, OAuth 2.0, OpenAPI; search APIs + IPRight Management B2B API (incl. correspondence management); IP RAPID weekly bulk `[S]` | Patents, trademarks, designs status; B2B transactions | Bulk is CC-BY; per-product subscription. Rated the easiest connector | Community |
| **CIPO** | No REST search APIs; IP Horizons weekly bulk, free `[S]` | Bulk status | — | No |
| DPMA (DE), INPI (FR) | DPMAconnectPlus REST (one-time EUR 200 contract, fixed IP, no rebroadcast); INPI gateway 10 req/min, 10K/day `[S]` | National register data | Bring-your-own-key | Community (beta) |
| **Clarivate** | Commercial APIs (Derwent, CompuMark, Darts-ip); **IPOne announced 29 May 2026 with MCPs** for enterprise AI tools `[S]` | Research, clearance, monitoring data; not docketing triggers | Subscription; IPOne availability and pricing unconfirmed | Vendor MCP announced |
| **PatSnap** Open Platform | REST APIs, MCP servers (one labelled Beta), agent skills; API key `[S]` | Patent / literature analytics | Free starter credits, then usage-based | Vendor MCP |
| **Minesoft** | Commercial MCP ("Minesoft Connect – MCP") + API `[S]` | Harmonised legal status across 110+ authorities, families, citations | Enterprise licence | Vendor MCP |
| Cypris | Commercial MCP `[S]` | R&D / patent + paper search | Enterprise | Vendor MCP |
| Questel, LexisNexis IP, Dennemeyer, Alt Legal, Anaqua, Unified Patents | Commercial products and APIs | See §6 | No MCP announcement found for any of these `[U]` | Not found |
| Microsoft "US Patent & Trademark Office (Independent Publisher)" connector | Power Platform connector, preview `[S]` | USPTO data | Not usable under ADR-001 (no Power Automate); noted for completeness | — |

### 4.2 MCP maturity assessment

- **No official office MCP server exists** (USPTO, EPO, WIPO, EUIPO) as of this search `[S]`.
- Community servers are real and maintained through late 2026, but they wrap the same public APIs, break when offices retire endpoints (25 of 52 tools were dead in one server mid-2026), mark several connectors beta or mock-tested, and their hosted demos are explicitly not for confidential material `[S]`.
- Conclusion: do not put a community MCP server in the deadline path. Write connectors directly on official APIs, behind one interface per office, with bring-your-own-credentials where terms require it (KIPRIS, DPMA, EPO MyEPO, EUIPO).
- `parkerhancock/patent-client-agents` (`research/BACKLOG.md`) is a useful, current per-office feasibility survey; treat as a lead list, not authority.

### 4.3 Licensing rule content (D-DK-01)

| Vendor | What is known | Standalone licence? |
|---|---|---|
| Helios IP **DocketEngine** (a RightHub company; RightHub acquired by Anaqua in 2025) | "Global Country Laws and Procedures"; 2023 release cited 4,000+ procedure rules, 80,000+ outcomes, 245 jurisdictions; review sites cite 3,500 rules / 75,000 outcomes / 250+ jurisdictions `[S]` | The 2023 release said it is "available both as a subscription license and as part of the RightHub suite" `[S]`. The original URL now redirects to anaqua.com; **current availability unverified** |
| Clarivate (FoundationIP, IPfolio; includes former CPA Global) | Country-law engine, 300+ jurisdictions, updates three times a year `[S]` | None found `[U]` |
| Anaqua AQX | Law engine with quarterly law files (design App. A) | None found `[U]` |
| CPI | "Strong US and foreign country law", API support `[S, vendor-adjacent]` | None found `[U]` |
| Dennemeyer, Questel, MaxVal, Black Hills | Rules inside their products | None found `[U]` |
| CalendarRules, CompuLaw (Aderant), LawToolBox | Court rules (not IP) licensed to other products via API (CalendarRules → Clio, CourtDrive) `[S]` | Yes, but court rules only — a precedent for the model |

Action: direct inquiry to Anaqua (Helios DocketEngine), CPI and Clarivate on OEM licensing. Until answered, assume core jurisdictions are authored in-house.

---

## 5. Design rights

### 5.1 Hague System (WIPO)

- **Publication**: standard publication 12 months after the international registration date (applications filed on or after 1 Jan 2022); immediate publication on request `[V, USPTO Hague page]`. Deferment up to 30 months from filing or priority (1999 Act), 12 months (1960 Act), limited by each designated party's declaration (some allow 6 or 12 months, some none) `[S]`. **Deferment is not permitted when the US is designated** `[V]`.
- **Refusal**: 6 months from publication; 12 months for offices that made the declaration (examining offices) `[S]`. After a refusal, response deadlines are set by the designated office under national law; replies to a USPTO refusal go to the USPTO, replies to IB invitations go to the IB `[V]`.
- **Term and renewal**: 5 years from international registration, renewable in 5-year periods up to each party's maximum `[S]`; 6-month grace period with surcharge `[S, UKIPO guidance]`. Renewal can be per designation.
- Treat declarations (deferment length, refusal period, maximum term, individual fees) as **parameters per Contracting Party** sourced from WIPO's declarations table, not as rule text.

### 5.2 EU design reform

- Regulation (EU) 2024/2822: **Phase I applies from 1 May 2025, Phase II from 1 July 2026** (with new secondary legislation); the Directive must be transposed within 36 months (9 Dec 2027) `[V, EUIPO summary]`.
- Changes that affect deadlines `[V, EUIPO summary]`:
  - Renewal: basic period = the 6 months ending on the **date of expiry** (no longer the last day of the month); grace period starts the day after expiry and ends 6 months later, with a 25% surcharge. Renewal fees per design: EUR 150 / 250 / 400 / 700 (1st–4th).
  - Deferment: no separate publication fee; the holder must **explicitly surrender** to prevent publication (non-payment no longer does it); in a multiple application, indicate per design: publish early, surrender, or continue deferment.
  - Priority: subsequent claims up to 2 months after filing (was 1); documents within 3 months of the declaration.
  - Multiple applications: up to 50 designs, no unity-of-class requirement.
  - Continuation of proceedings introduced (Art. 96 EUDR, EUR 400), with excluded time limits.
  - Restitutio in integrum: the one-year period starts after the grace period ends — **different from EU trade marks**.
- DLA Piper (30 Apr 2026) notes two renewal fee schedules, for renewals falling before and from 1 Jul 2026, and deferment of up to 30 months from filing or priority `[S]`. Confirm the fee transition against Annex I before encoding.
- Terminology: "registered EU design", EUDR / EUDIR.

### 5.3 National terms

| Jurisdiction | Term | Renewal / maintenance | Notes |
|---|---|---|---|
| US | 15 years from grant for applications filed on or after 13 May 2015 `[V]` (14 years before `[K]`) | **None**; renewal of the international registration is not required to keep a US design patent in force `[V]` | 6-month priority `[K]`; IDS within 3 months of IR publication is considered without fee `[V]` |
| Japan | 25 years from filing for applications filed on or after 1 Apr 2020 (previously 20 years from registration) `[S]` | Annual registration fees `[K]` | Related designs can be filed within 10 years of the principal design's filing date and expire with it `[S]` |
| China | 15 years from filing `[S, WIPO table]`; change effective 1 Jun 2021 and Hague in force 5 May 2022 `[K]` | Annual fees `[K]` | Confirm with CNIPA / WIPO |
| Korea | 20 years `[S]` (from filing `[K]`) | Annual fees `[K]` | — |
| UK | Up to 25 years `[S]` | 5-year renewals; 6-month late-renewal grace `[S]` | — |
| EU | Up to 25 years from filing, 5-year periods `[S]` | See 5.2 | Unregistered EU design: 3 years from first disclosure `[K]` |

### 5.4 What differs structurally from patents and trademarks

1. **Priority clock is 6 months**, not 12; it is an asset-fact anchor (first filing date), not an office Action.
2. **Deferment family**: a hard decision point (publish, or surrender) before the deferment period ends; per design inside a multiple application; unavailable for some designations.
3. **Watch periods that close silently**: the Hague refusal window has no office action if nothing is wrong. The engine needs an "expected by / lapses on" outcome that auto-closes on a statement of grant or on expiry of the window.
4. **Granularity**: one filing can hold many designs (50 at EUIPO); renewal, surrender and deferment can apply per design and per designation. The asset model needs design-level children, and `UpdateRecordFamily` (design §6.2) will be used earlier than for patents.
5. **Renewal shape varies by office**: 5-year blocks (EU, UK, Hague), annual fees (JP, CN, KR), none (US). One renewal rule template cannot cover designs.
6. **Term anchors differ**: from grant (US) vs from filing (most others); for Japanese related designs, from the principal design's filing date (anchor on another asset).
7. **Novelty grace periods** anchored on first disclosure (a client fact) create pre-filing deadlines.
8. **Fewer examination families** in non-examining offices, more in JP / KR / US.
9. **Unregistered rights** have an expiry date with no office event at all.

Implication for the engine: nothing here needs a new mechanism beyond the design's activation/anchor model, **provided** anchors may be asset dates and dates on related assets, and an outcome type exists for silent-close watch periods.

---

## 6. 2026 market

| Vendor | 2026 moves and claims | Source quality |
|---|---|---|
| **Anaqua** | AI Docketing presented at AEC 2026 as its "first agentic AI harness": multiple models + tools + deterministic workflows; one inbox for USPTO, EPO, EUIPO; three autonomy tiers (autonomous / human review / hard gate); dashboards of what arrived, was docketed, may have been missed; 5–8 minutes → under 1 minute. Acquired RightHub (2025), Patrix (28 Apr 2026) and Unified Patents (date not found). Earlier claim: 79% → 96% accuracy with deterministic checks | Vendor blog `[V]`; accuracy is a vendor claim |
| **Clarivate** | **IPOne** announced 29 May 2026: AI agents over Derwent, Darts-ip, CompuMark data, with MCPs for enterprise AI tools; standalone or embedded. No docketing or country-law scope stated. Docket product and docketing services continue | Press release via search summary `[S]` |
| **Questel** | Equinox AI Docketing Agent reads and classifies emails and PTO documents; "suggest next actions / which pre-set to trigger" still listed as coming soon (Jul 2026) | Vendor article `[S]` |
| **Black Hills AI** | OttoFlow: verification that the correct docketing action was selected before commit; claims "an error rate better than six sigma on fatal docketing errors" with no method given | Vendor blog (22 Dec 2025) `[V]`; claim unsupported |
| Dennemeyer (DIAMS Infinity), CPI (AI Automatic Docketing), Alt Legal, MaxVal | No new 2026 detail found beyond the owner's survey | `[U]` |
| Patent-AI startups (Patlytics, DeepIP, Solve Intelligence) | Large 2025–2026 rounds, focused on drafting and prosecution; Patlytics is publishing on docketing workflows. No docketing rules engine found | Aggregators `[S]` |

**Failures and what they require**
- No public malpractice judgment or disciplinary decision tied specifically to **AI** docketing automation was found `[U]`.
- Responsibility stays with the firm: a calendaring-software error was not excusable neglect (*Symbionics v. Ortlieb*, 4th Cir. 2011) `[S]`; the USPTO has said a docketing-system error is not excusable by itself and looks for an established business routine, while accepting a calendaring error in a 2025 decision (*Askeladden v. Intercurrency*, 19 Sep 2025) `[S]`; a docketing contractor was held not liable for a clerical mistake that missed a patent deadline (Law360 headline only; details not read) `[S]`.
- Statistics are secondary and inconsistent: roughly 20–27% of malpractice claims attributed to administrative or time-management errors; one study says at least 1% of docketed cases carry a critical error `[S]`.
- Standing professional advice: "use redundant systems and verification of data entry" (Hricik, Patently-O, 2017) `[V]`.

Requirements these set (all already in or compatible with design v0.2): configurable four-eyes per document type and confidence; an immutable ledger showing who verified what and which rule version produced each date; reconciliation against office data to detect items that never arrived; dual-path check of stated vs computed periods; a visible "may have been missed" view; evidence of a documented routine (the audit trail is what an excusable-neglect argument needs).

**Positioning**: intake automation is now table stakes. Nobody publishes rule versions with authority citations, tenant-specific impact preview before a law update applies, or publish-time static analysis. Those remain the differentiators named in design §11.

---

## 7. Open questions

1. USPTO ODP numeric rate limits and document-download caps (official figures not retrieved; `data.uspto.gov/apis/getting-started` returned no content).
2. Is there any supported system-to-system route to a firm's **private** USPTO correspondence other than e-Office Action email and Patent Center XML download?
3. EPO MyEPO API: exact data fields (due dates, fees), cost, per-firm onboarding lead time, and whether a multi-tenant SaaS can hold credentials for many firms.
4. EUIPO: numeric rate limits; whether the API licence ("non-transferable") permits a SaaS provider to call on behalf of tenants, or each tenant must subscribe.
5. Helios DocketEngine: still licensable standalone after the Anaqua acquisition? Price, update cadence, format, redistribution terms. Same question to CPI and Clarivate.
6. Clarivate IPOne MCP: general availability, scope, and whether any docketing or country-law data is exposed.
7. EUIPO current rule on deemed date of electronic notification, and the 2027 closure-day decision.
8. EPO 2027 office-specific closure assignments (confirm from the OJ table); WIPO IB, JPO, UKIPO, EUIPO 2027 closure lists not collected.
9. EU design renewal fee transition around 1 Jul 2026 (two schedules) — confirm against Annex I.
10. China and Korea design term start dates and Hague declarations — confirm from CNIPA / KIPO / WIPO declarations table.
11. NodaTime current version and .NET 10 support; whether to depend on it or on BCL `DateOnly` (both clamp month ends).
12. Power Fx as an escape hatch: package size impact on the BFF publish size (CLAUDE.md §10) if ever adopted.
13. FTO review on rule-update notification and customisable client-rule patents (design §14) — not researched here.
14. "DeadlineBench" existence and content.
15. Whether the general engine's first non-IP consumer (`TodoGenerationService` rules, per the project `design.md` §4) fits the same schema — the date-formula step list is docketing-shaped; threshold rules ("budget > 85%") need only the match part.

---

## 8. Sources

Papers
- Time as Structure — https://arxiv.org/abs/2608.15270 (v3 10 Nov 2026)
- Confidently Wrong — https://arxiv.org/abs/2607.23386 (25 Jul 2026)
- Closing the Loop — https://arxiv.org/abs/2606.23913 (22 Jun 2026)
- L4M — https://arxiv.org/abs/2511.21033 · Neuro-Symbolic Compliance — https://arxiv.org/abs/2601.06181 · Know Your Limits — https://arxiv.org/abs/2606.16118 · Korean criminal law (SOLAR) — https://arxiv.org/abs/2607.19740
- Catala tax-law benchmark — https://aclanthology.org/2025.nllp-1.4/ · Catala — https://arxiv.org/abs/2103.03198
- Padhye, SE methods for legal reasoning — https://arxiv.org/abs/2404.09868 · P2T — https://arxiv.org/abs/2512.04408
- LexKairos — https://arxiv.org/abs/2608.09106 · LexTime — https://arxiv.org/abs/2506.04041 · MCP exposure study — https://arxiv.org/abs/2608.00150
- Beeck Center experiments — https://beeckcenter.georgetown.edu/the-digital-benefits-network-and-massive-data-institute-experiment-with-ai-to-translate-public-benefits-policies-into-software-code/
- Simmons & Simmons hybrid regulatory analysis — https://www.simmons-simmons.com/en/publications/cmpfm506100biut6kwnu801wd/case-study-hybrid-ai-regulatory-analysis · ICIS 2026 — https://aisel.aisnet.org/icis2026/computational/computational/18/

Rule representation
- DMN — https://www.omg.org/spec/DMN · Power Fx — https://learn.microsoft.com/power-platform/power-fx/overview · `Engine.Check` — https://learn.microsoft.com/dotnet/api/microsoft.powerfx.engine.check
- CEL ports — https://www.nuget.org/packages/cel.core · https://www.nuget.org/packages/Cel.NET · RulesEngine — https://www.nuget.org/packages/RulesEngine/ · NRules — https://www.nuget.org/packages/NRules.Runtime
- Nager.Date — https://www.nuget.org/packages/Nager.Date · https://github.com/sponsors/nager
- Prior memo — `.claude/agent-memory/researcher/configurable-action-catalogs-ai-config-authoring-2026-10-22.md`

Dates
- EPO closure days 2027 — https://www.epo.org/en/legal/official-journal/2026/06/a30 · R.126(2) change — https://www.epo.org/en/legal/official-journal/2023/03/a29
- PCT Rule 80 — https://www.wipo.int/pct/en/texts/rules/r80.html
- MPEP 710.02(e) (copy) — https://www.bitlaw.com/source/mpep/710-02-e.html
- USPTO closure 24 and 26 Dec 2025 — https://content.govdelivery.com/accounts/USPTO/bulletins/401462b · https://www.uspto.gov/learning-and-resources/operating-status

IP data
- USPTO ODP registration — https://www.uspto.gov/subscription-center/2026/uspto-open-data-portal-require-registration-access-beginning-june-18-2026 · PEDS retirement — https://www.uspto.gov/system-status/20250212-patent-examination-data-system-peds-retirement · TSDR key guide — https://developer.uspto.gov/files/tsdr-api-key-manager-user-guide
- EPO OPS — https://epo.org/en/searching-for-patents/data/web-services/ops · fair use — https://epo.org/en/service-support/ordering/fair-use · MyEPO APIs — https://www.epo.org/en/applying/myepo-services/understand/api · https://epo.org/en/news-events/news/connecting-myepo-services-users-ip-management-systems
- WIPO API Catalog — https://apicatalog.wipo.int · PATENTSCOPE data — https://www.wipo.int/en/web/patentscope/data
- EUIPO API conditions (EX-25-1 Annex I, 29 Jan 2026) — https://euipo.europa.eu/tunnel-web/secure/webdav/guest/document_library/contentPdfs/law_and_practice/decisions_president/EX-25-1_annex-1_v2_en.pdf
- UKIPO One IPO directions — https://www.gov.uk/government/publications/directions-for-the-use-of-the-one-ipo-digital-services/directions-for-the-use-of-the-one-ipo-digital-services
- JPO APIs — https://www.jpo.go.jp/e/system/laws/koho/internet/api-patent_info.html · IP Australia — https://www.ipaustralia.gov.au/api-transaction-channel
- Community MCP / connectors — https://github.com/riemannzeta/patent_mcp_server · https://github.com/parkerhancock/patent-client-agents (see `research/BACKLOG.md`) · https://patent.dev/
- Vendor MCP — https://minesoft.com/best-patent-mcp-servers-in-2026-a-guide-for-ip-and-rd-teams/ (30 Jul 2026) · https://cypris.ai/insights/mcp-servers-for-patents-and-papers-in-2026 (9 Jun 2026) · https://www.patsnap.com/open · Clarivate IPOne — https://www.nasdaq.com/press-release/clarivate-introduces-ipone-2026-05-29
- Helios DocketEngine — https://righthub.com/company/insights/all/pr-docketengine19 (now redirects to anaqua.com)

Designs
- EUIPO design reform summary (Phases I and II) — https://euipo.europa.eu/tunnel-web/secure/webdav/guest/document_library/contentPdfs/law_and_practice/EUDR-legislative-changes/DLR-Summary-narrative-phases-I-and-II_en.pdf · DLA Piper (30 Apr 2026) — https://www.dlapiper.com/en-gb/insights/publications/2026/04/eu-design-reform
- USPTO Hague page — https://www.uspto.gov/patents/initiatives/hague-agreement-concerning-international-registration-industrial-designs · WIPO Hague declarations — https://www.wipo.int/hague/en/declarations/ · UKIPO Hague guidance — https://www.gov.uk/guidance/designs-examination-practice/part-e-hague-agreement-for-the-international-registration-of-industrial-designs
- JPO Design Act revision — https://www.jpo.go.jp/resources/report/sonota-info/document/panhu/isho_kaisei_en.pdf

Market
- Anaqua AEC 2026 — https://www.anaqua.com/resources/blog/what-we-heard-at-aec-2026-practical-ai-human-expertise-and-the-power-of-community
- Questel Equinox — https://www.questel.com/equinox-is-industrys-first-ai-powered-ipms
- Black Hills AI — https://blackhills.ai/blog/what-are-the-best-ip-docketing-solutions-for-law-firms-corporations-in-2026/
- Askeladden v. Intercurrency (USPTO, 19 Sep 2025) — https://foiadocuments.uspto.gov/pateot/Askeladden-v-Intercurrency-Decision-on-Time-Ext-Req--GRANTED-excusable-neglect-20250919.pdf · Hricik on docketing software — https://patentlyo.com/hricik/2017/02/ethics-docketing-software.html · Law360 (contractor, missed IP deadline) — https://law360.com/pulse/articles/1823162
