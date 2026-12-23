# Spaarke Rules Engine R1 — Design (v0.5.2, owner decisions folded in)

> **Status**: Design complete, 2026-12-07. The owner has decided every before-spec item in §17 (D-DK-24 to D-DK-30 accepted as written, 2026-12-07). Kept aligned with [`spaarke-ip-module-r1`](../spaarke-ip-module-r1/design.md) (branch `work/spaarke-ip-module-r1`). Next: `/design-to-spec`.
> **Created**: 2026-11-18 (skeleton) · **This version**: 2026-12-07
> **Change log**: v0.3 (2026-12-07) initial draft · v0.3.1 (2026-12-07, owner review): official rule library stored as signed release bundles, organization rules in the policy store (§5.1, D-DK-14), because a comprehensive set is 4,000+ rules and 10,000s of outcomes; new **docket build** mode for onboarding imports of 10,000s of records (§8.4); Phase 0 **volume sizing method** (§15.1); D-DK-19 widened, D-DK-21/22 added. · v0.3.2 (2026-12-07, owner review): **interactive path** so tasks appear in the same interaction (§8.5); **family creation** with field copying through the Field Mapping Framework (§8.6, D-DK-23); volume model split by lifecycle state (active / in force / closed) for customers with tens of thousands of matters (§15.1). · v0.4 (2026-12-07, owner decisions): §17 before-spec items decided. Rights to the legacy rule set confirmed, but it is 12–18 months stale, so a catch-up review is added (§12). Jurisdictions: **US first**, then the top 10 filing jurisdictions including DE and FR (D-DK-07). **Record import and source-to-schema transformation move to a separate cross-domain onboarding project**; the docket build starts when an import batch is loaded (§8.4, D-DK-26). **Task blocks** with closure groups, e.g. the US non-final rejection response block (§6.2). **Two ways to close tasks**: quick close (bulk, date only) or a guided Decision for complex steps such as PCT national phase (§8.7, D-DK-24). **Administrator control and record integrity** (§14, D-DK-25). IP record model in the separate `spaarke-ip-module-r1` project (§5.3, D-DK-16). · v0.4.1 (2026-12-07): aligned with IP module v0.3. Rules match on the **filing-type code**, or on the route, kind and subtype codes on its row (§5.3). `CreateFamilyMembers` sets each new right's filing type (§8.6). Static analysis checks that the reference codes a rule names exist (§13.3). Migration maps legacy subtypes and treaty groups onto filing types and office treaty flags (§12). · v0.5 (2026-12-07, owner): **identity by code, never by label** (§6.7, D-DK-28): rules, triggers and relationships use Action / Task type codes, rule keys and member keys, so labels can be renamed freely. **When Tasks are created** (§8.8, D-DK-27): create the computable Tasks on the current path now, show everything else as a projected timeline computed on read, create branch Tasks only when an Action records the branch, and never trigger on Task completion. · v0.5.1 (2026-12-07, owner): **auto docketing** made explicit (§9.0, D-DK-29). One versioned **signal map** connects office codes to Action type codes: USPTO file-wrapper document and transaction codes, EPO and PCT form numbers, Madrid and Hague notification types, status codes, and standard titles or wording. Every channel uses it, with a trust tier per entry and an unmapped-signal ratchet. Rules name only Action type codes. · v0.5.2 (2026-12-07, owner): **completions can start the next rule** (§8.8, D-DK-27 revised): e.g. a completed trademark renewal starts the next renewal. Each Task type declares, per completion outcome, the **completion Action** it records (§6.7), so triggers stay Action type codes, a Task closed by its closure group or as not applicable starts nothing, quick close supports it, and undo retracts. **AI signal interpreter** (§9.0a, D-DK-30): a first-class component that maps items without a known code to an Action type code with facts and quoted evidence, using calibrated per-type thresholds and human confirmation; the engine, not the AI, picks the rules.
> **Input**: the owner's *IP Country Laws & Docketing — Rules Engine and Intake Design* v0.2 (2026-11-27), copied to [`notes/input-ip-docketing-design-v0.2.md`](notes/input-ip-docketing-design-v0.2.md). v0.2's model (Actions vs Tasks, families, official vs organization rules, outcome plans, versioning, sources, impact preview) is kept. This document changes **where it lives** (the existing policy store), **how rules are written** (a closed schema), and **what runs it** (Microsoft service choices), based on the evidence below.
> **Evidence** (same folder, all 2026-12-07):
> - [`notes/codebase-seams-inventory.md`](notes/codebase-seams-inventory.md): what exists on master
> - [`notes/legacy-ip-rules-inventory.md`](notes/legacy-ip-rules-inventory.md): the existing global IP rule set
> - [`notes/research-microsoft-platform-2026-12.md`](notes/research-microsoft-platform-2026-12.md): Microsoft services, including Ignite 2026
> - [`notes/research-rules-ai-ipdata-2026-12.md`](notes/research-rules-ai-ipdata-2026-12.md): AI + rules practice, rule representation, date law, IP data sources, design rights, market
>
> **Tags**: `[Code]` verified in the repo · `[Research]` from the research notes (their own source marks apply) · `[Judgment]` my recommendation · `[Open]` owner decision · `[Counsel]` legal content to be validated by counsel. Legal examples here are structural illustrations, not legal authority.

---

## 1. Problem

Legal work runs on deadlines and obligations that follow from rules: a patent office action starts a response period, a trademark registration starts a renewal cycle, a design deferment forces a publish-or-surrender decision. Today Spaarke has no way to turn an event into the tasks, dates, record updates and notices that the law (or the organization's own policy) requires.

- **No engine.** Nothing in `src/` computes legal deadlines. There is no holiday, office-closure or business-day code, and no jurisdiction rule data `[Code]`.
- **Hard-coded rules.** The nearest thing, `TodoGenerationService`, has five hard-coded rules, and two of them were silently producing nothing (`projects/smart-todo-r5/notes/INBOUND-event-sourced-todo-generation-broken.md`) `[Code]`.
- **Intake stops at filing.** Email intake (the Communication engine) and request intake (`spaarke-intake-pipeline-r1`, merged) can file and route content. Neither can turn an office notice into a docketed deadline.
- **Rule content exists but is stranded.** The owner holds a global IP rule set: 3,415 rules, 327 jurisdictions, patents, trademarks, designs, utility models. It sits in a legacy authoring app whose evaluators (a Salesforce app, and Helios's in-house engine with known operator defects) are not usable, unusable effective dates and three offset syntaxes (§12) `[Code]`. Spaarke has the rights to ship it to customers (owner, 2026-12-07), but it was last edited on 2025-07-31.

The product need is a **general legal rules engine**: deterministic, versioned, explainable, with authority cited. It is applied first to **patent, trademark and design** docketing, and triggered mainly from **email intake, request intake and third-party IP data services** (REST and MCP).

## 2. Goals and non-goals

**Goals**
1. **G1.** A general engine: one rule governance model and one evaluation contract, usable by more than one legal domain. Docketing is the first domain (§4.2).
2. **G2.** The engine is a pure, deterministic function. AI never computes a date and never decides an outcome (§10).
3. **G3.** IP docketing for **patents, trademarks and designs** across official jurisdictions, with design-rights specifics (§6.6).
4. **G4.** **Auto docketing**, triggered from **email intake, request intake, structured office feeds, third-party data (API and MCP) and manual entry**, all through one Action contract, one **signal map** of office codes, form numbers and standard titles, and one confirmation gate (§9, §9.0).
5. **G5.** Every outcome shows the rule key, version, pack release, engine version, authority citation and derivation that produced it (§7).
6. **G6.** No rule reaches production without sources, passing tests, static analysis and an impact preview on the tenant's own data (§8).
7. **G7.** Organization rules (alternative and additional) on top of official rules, with guards that protect statutory bars (§5.4).
8. **G8.** AI is used where it earns its place: intake extraction, classification residue, rule drafting for human verification, law-change monitoring, explanation (§10).
9. **G9.** Seed official content from the existing global IP rule set, re-expressed, tested and counsel-verified (§12).

**Non-goals (R1)**
- Court and litigation docketing. The engine is general enough to host it later, but there are no court packs in R1.
- Annuity and renewal **fee** calculation and payment. Deadlines yes, amounts no.
- Auto-filing with offices, and outbound instruction letters to foreign associates.
- Tenant authoring of *official* rules.
- A general production-rule (Rete) engine or a general expression language in rule data (§6.1).
- Replacing the Signals evaluator. It stays; it is the other evaluation strategy on the same store (§4.2).
- **The IP record model** (families, applications, registrations, annuities, disclosures). It is designed in `spaarke-ip-module-r1`; this project consumes it through a fact contract (§5.3).
- **Importing customer records**: extracting from the source system, transforming to Spaarke's schema and loading into Dataverse. That is a separate cross-domain onboarding project, because every customer, not only IP customers, has import needs. The docket build that follows an import is this project's (§8.4, D-DK-26).

## 3. Design stance in one paragraph

One deterministic engine that is a **pure function producing an outcome plan**. A separate **executor** applies the plan through gates. **AI-assisted intake** sits in front and **AI-assisted rule authoring** behind. Docketing is the third domain of the **existing ontology policy store** (**Docketing**, reserved for this purpose by D-26), split by who owns the content. The **official rule library** (4,000+ rules, 10,000s of outcomes) is **rules-as-code**: canonical JSON in a content repository, CI-tested, counsel-reviewed, and shipped to each customer environment as a **signed, immutable release bundle** with one manifest row, not as thousands of rows. **Organization rules** are policy-store rows. Both compile into one in-memory index at run time. Onboarding imports run through a separate **docket build** mode, never through the live trigger path. Long timers are **data, not orchestrations**: deadlines and reminders are Dataverse rows, driven by a leased sweep. Microsoft services are used at the edges where they are strongest: Content Understanding for extraction, Azure OpenAI through JPS for classification and drafting, API Management / AI Gateway for third-party MCP, and Durable Task only if impact preview outgrows the BFF.

---

## 4. Architecture

### 4.1 Planes and flow

```
 INTAKE PLANE                                  EVALUATION PLANE                     EXECUTION PLANE
 ────────────                                  ────────────────                     ───────────────
 Email (Communication engine) ─┐
 Request intake (harness)     ─┤   Asset match ──► Action    ┌──────────────────┐   Outcome plan ──► Executor (gated)
 Office feeds (REST)          ─┼─► Classify   ──► candidate ─►│ Rules engine     │──►  (typed intents,     │  · create/close sprk_event tasks
 Third-party data (API/MCP)   ─┤   Extract        (Action)    │ pure function    │     stamped)          │  · update allow-listed fields
 Manual entry                 ─┘   Confirm gate               │ (facts, rules,   │                       │  · notify (outbox) / email draft
                                   green·yellow·red           │  calendars)      │   Dry-run = preview   │  · reminders, calendar
                                                              └──────────────────┘   (no execute)        ▼
                                                                     ▲                       Decision Record + run record + stamps
 AUTHORING PLANE                                                     │
 ───────────────                                                     │
 Official packs: content repo (JSON) ─ CI tests + static analysis ─ counsel review ─ signed release ─► import (read-only)
 Org rules: Dataverse authoring (templates) ─ tests ─ impact preview ─ tenant approver ─ publish
 AI: draft rules from sources (passage-cited) · law-change watch → review tasks          MONITORING: miss sweep · reconciliation sweep · source watch
```

### 4.2 "General engine" — what is shared and what is per domain

The ontology component model already defines Policy as the **match** stage of the platform pipeline (`ontology-component-model.md` §2.1, §4.8). It defines one policy store with immutable versions, effective dates and a closed vocabulary. eBilling then made it "**one rules system, two strategies**" (D-23, D-30): Ontology Signals and Billing share `sprk_policy` / `sprk_policyversion` / `sprk_ruleset` / `sprk_procedure`. `sprk_policydomain` already holds **`Docketing = 100000002`, "Reserved (D-26), unused in R1"** `[Code]`.

This design takes that reservation. The general engine is the **shared governance and evaluation contract**; a domain is a **pack of vocabulary and evaluators**.

| Shared (general engine) | Per domain (docketing is the first) |
|---|---|
| Rule identity and immutable versions (`sprk_policy` / `sprk_policyversion`), rule sets, procedures as authority documents | Fact schema: typed attributes the rules may test, and named derived-attribute functions in code |
| Effective dating, bitemporal resolution, publish lifecycle, release labels | Trigger taxonomy (event types) |
| Closed rule-body schema family, validator, static analysis, golden tests, impact preview | Rule types within the domain (e.g. `DeadlineFamily`, `Watch`, `FieldDerivation`) |
| Outcome-plan contract, executor, gates, Decision Record, stamps | Anchor kinds, calendar sets, outcome subset |
| MCP read-only tools, explanation rendering | Domain intake adapters (email detectors, feed connectors) |

**One store, one evaluation strategy per workload.** eBilling's first-principles note (`projects/ebilling-r1/notes/research/rule-engine-first-principles.md`, 2026-10-14) already settled the pattern: share the rule representation, authoring and validation seam, store, versioning, citation and outputs; keep fact assembly and the evaluation loop workload-specific. Docketing adds the third strategy:
- **Set-based detection** (Ontology): the Signals evaluator. "Which records are now in state X?" Compiled to FetchXML, re-evaluated nightly and on trigger, writes `sprk_signal`.
- **Transactional validation** (Billing): an in-memory fact set for one invoice and its lines, evaluated inside the submission budget.
- **Event-temporal** (Docketing, new): "Given this event and these facts, what must happen and by when?" A pure function returns an outcome plan with dates computed against jurisdiction calendars.

**Later domains on the event-temporal evaluator** `[Judgment]`:
- the `TodoGenerationService` rules (needs only the match part plus `CreateTodo`);
- contract obligations from executed agreements (notice periods, renewals, which links to the Legal AI Accelerator);
- entity and regulatory compliance calendars;
- court rules.

Research open question 15 warns that the date-formula language is docketing-shaped. The Phase 0 fit check (§15) tests it against the Todo rules before the schema is frozen.

### 4.3 Components

| Component | What it is | Where `[Judgment]` |
|---|---|---|
| **Rules core** (`Spaarke.Rules`) | Pure library: rule-body model + canonical JSON, validator, static analyzer, evaluator, date library + calendars, plan model, explanation renderer. No Dataverse, no HTTP, no clock (time is an input) | `src/server/shared/Spaarke.Rules/` (new server shared project; justification in §16.4) |
| **Rule store adapter** | Loads the applied official **release bundle** (verifies signature and hash) plus the tenant's published organization rule versions, and compiles one **in-memory index** keyed by (domain, jurisdiction, IP type, trigger, effective date). One compiled index per (tenant, release, org-rules version), held in process and rebuilt on change. Never queries Dataverse per evaluation | BFF `Services/Rules/` |
| **Docket build** | Bulk, resumable, as-of-cutover evaluation of an imported portfolio with outbound effects suppressed and a reconciliation diff before apply (§8.4) | Container Apps Job, outside the BFF (D-DK-19, owner 2026-12-23) |
| **Evaluation job** | `IJobHandler` (ADR-004): Action confirmed → load facts → evaluate → persist plan on a run record → hand to executor | BFF |
| **Executor** | Applies a plan intent by intent through gates, idempotently, writing stamps and the Decision Record | BFF (reuses `IEventsCapability`, `IActionSeam`, `OutboxService`, `CommunicationService`, `DecisionRecordWriter`) |
| **Sweeps** | Miss detection (office-local time), reminder dispatch, reconciliation against office feeds, calendar-change recalculation | BFF `IScheduledJob` under the distributed lease (ADR-036 A1) |
| **Impact preview** | Dry-run of a candidate rule set or calendar change over the tenant's open items; diff report | Container Apps Job, outside the BFF (D-DK-19, owner 2026-12-23) |
| **Docketing intake adapters** | Office-notice detector + extraction in the Communication engine; a docketing harness in request intake; feed connectors | BFF + connector host (§9) |
| **Authoring** | Official: content repo + CI. Org: Dataverse forms and template builder, the same validator, preview and publish routes | Content repo; BFF admin endpoints + model-driven app |
| **MCP tools** | Read-only `compute`, `explain`, `simulate` | BFF `Api/Mcp/LegalOperations/Rules/` |

---

## 5. Data model

### 5.1 Storage: official library as release bundles, organization rules in the policy store (D-DK-14)

**Scale drives the split.** A comprehensive IP docketing set is **4,000+ rules** across patents, trademarks and designs in 150+ jurisdictions, with **10,000s of outcomes**:
- the legacy set has 3,415 rules and 9,485 outcome rows;
- Helios DocketEngine cites 4,000+ rules and 80,000+ outcomes, the higher count mostly from per-jurisdiction fan-out.

What that means for storage:
- **Outcomes are not rows.** A rule's tiers, outcomes, reminders and sources live **inside its rule document**, and shared treaty rules with national exceptions avoid per-jurisdiction copies. The library is therefore ~4,000–6,000 rule documents, roughly 10–20 MB of canonical JSON.
- **Dataverse could hold that** (~10,000–20,000 rows per environment with versions and authority documents; `sprk_rulebody` takes 100,000 characters). The Signals and billing readers filter by domain inside the Dataverse query (Signals and Ontology readers with `RuleDomains.AddOntologyPolicyAllowlist`, billing readers with `RuleDomains.AddBillingFilter`) and re-check each row, so docketing rows would never be loaded by them `[Code]` (proved by task 302's isolation tests).
- **But storing the official library as rows in every customer environment is the wrong shape:**
  1. **Two sources of truth.** The library is authored and tested in the content repository; a row copy in every environment, refreshed every release, can drift, and the import must be exact for every customer.
  2. **Ill-fitting required columns.** `sprk_policy.sprk_lane`, `sprk_policy.sprk_subjecttype` and `sprk_policyversion.sprk_proposedaction` are required ontology columns `[Code]`; thousands of docketing rows would carry filler values.
  3. **Little benefit.** Tenants cannot edit official rules, and a model-driven list of 4,000 rules is not a usable browser. A faceted rules browser (jurisdiction, IP type, stage, family) is needed either way.
  4. **Run time cannot query rules per evaluation anyway.** Onboarding and impact preview evaluate whole portfolios (§8.4), so the engine needs a compiled in-memory index.

**Decision proposed:**

| | Official library | Organization rules |
|---|---|---|
| Volume | 4,000+ rules, 10,000s of outcomes, calendars, parameters, sources | Tens to hundreds per tenant |
| Source of truth | Content repository (canonical JSON, CI, counsel review) | The tenant's Dataverse |
| Stored in the environment as | One **signed, immutable release bundle** per release (`sprk_storedfile` / blob), plus **one manifest row** in `sprk_ruleset` (`sprk_domain = Docketing`, a new scope **Official**, release label, content hash, signature, effective date, **applied-at**) | `sprk_policy` (stable rule key) + `sprk_policyversion` (immutable version, `sprk_rulebody`, effective window, publish state), `sprk_domain = Docketing` |
| Authority (sources) | Inside the bundle: authority documents, issues, passage quotes | `sprk_procedure` / `sprk_procedureversion` (internal policy, client instruction) + passage quotes in the body |
| Lineage on outcomes | Stamp strings: rule key, version, release, content hash; "show me the rule" renders from the bundle | Lookup to the policy version + the same stamp strings |
| Browsing | Rules browser code page reading the bundle | Model-driven views + the same browser |

- **Bitemporal for free.** Bundles are immutable and kept forever. Record time is the manifest's applied-at; "what would we have said on date X" means loading the release applied on X plus the org versions published by X.
- **Org rules reference official rules by rule key** (override, anchor on output). Publish validates the references against the applied release; a new release flags dependents "base changed — review".
- **What is given up:** FetchXML and Dataverse reporting over the official rules themselves. Reporting by rule key still works through the stamp columns on created records.
- **Required ontology columns on org-rule rows** (lane, subject type, proposed action) are made domain-conditional by the BFF write path, agreed with the ontology owner, rather than filled with filler values.

**Other tables, against v0.2's proposals:**

| v0.2 proposed | Use instead | Fit |
|---|---|---|
| `sprk_ruleset` (pack) | `sprk_ruleset`: the release manifest (Official) and the tenant's org rule sets | Exists; needs scope **Official** and release columns |
| `sprk_rule` (version, stable `rulekey`) | Official: inside the bundle. Org: `sprk_policy` + `sprk_policyversion` | Exists for org rules; new `sprk_ruletype` options for docketing |
| `sprk_rulesource` (authority) | Official: inside the bundle. Org: `sprk_procedure` / `sprk_procedureversion`, new procedure kinds (internal policy, client instruction) | Exists |
| `sprk_rulegroup` (family) | A `DeadlineFamily` rule document holds its members; shared members referenced by rule key | No table |
| `sprk_outcomeexecution` (ledger) | Run record (`sprk_processingjob`, job type `rules-evaluation` / `docket-build`) holding the plan and per-intent state; stamp columns on created records; `sprk_decisionrecord` for every gate decision | Reuse; a dedicated table only if Phase 0 finds a query the run record can't serve (D-DK-15) |
| `sprk_ruletestcase` | Official: tests in the content repo. Org: **new** `sprk_policytestcase` (child of policy version) | New (org only) |
| `sprk_rulesimulation` + result rows | **New** `sprk_rulesimulation` (summary counts, status); the per-line diff is a stored JSON file, not rows | New (one table) |
| `sprk_remindertemplate` / `sprk_eventreminder` | Templates in the rule document. Reminders are **not materialized per task by default** (§8.3); a reminder row exists only when overridden or snoozed | Avoids the largest row multiplier |
| `sprk_orgrulesetting` | `sprk_procedureassignment`-style overrides (pin, exclude rule) + one docketing settings row (profile, toggles) | Mostly reuse |
| — | Office calendars: inside the release bundle (official); a tenant-local `sprk_officecalendarday` only for firm-specific closures, if needed | Mostly no new table |

### 5.2 Events: Actions and Tasks on `sprk_event`

- `sprk_event` already has `sprk_basedate`, `sprk_duedate`, `sprk_finalduedate` and the `sprk_eventtype_ref` catalog (with a Task row). The **Action / Task** distinction of v0.2 maps onto event type rows, not a new discriminator column `[Code]`.
- **Intake only ever creates Actions.** Tasks and all other outcomes are derived by rules, or added manually with a reason.
- New stamp columns on `sprk_event`:
  - provenance: rule policy-version lookup, rule key, pack release, engine version, family instance, sequence, family status (Active / Dormant / Superseded), source Action, run;
  - intake: source, source document, confirmation state, extraction confidence.
  - The Task completion outcome is **Completed / Extended / Waived / Abandoned / Missed** (v0.2 §2.3).
- **Tension:** `sprk_finalduedate` is "never written by the BFF" on the user due-date route (D-27/D-63, ontology) `[Code]`. The engine needs a place for the **statutory bar / final date**. Proposed: the engine may write it on rule-created Tasks, and the due-assignee route keeps refusing it. Agree with the ontology owner (§16).

### 5.3 IP rights records (dependency, D-DK-16)

No patent, trademark or design entity exists on master. Jurisdiction exists only as `sprk_countryregion_ref` (name only) and the matter's multi-select; `sprk_jurisdiction_ref` appears in a guide but not in the solution XML `[Code]`.

**Decided (D-DK-16, 2026-12-07):** the IP records are designed in the separate project **`spaarke-ip-module-r1`** (branch `work/spaarke-ip-module-r1`), whose §11 and §11.1 are the alignment between the two designs. Its v0.3 (all its decisions taken by the owner, 2026-12-07) gives this engine:

- **One filing type says what a right is.** The user picks IP type, office and one **filing type** (`sprk_ipfilingtype_ref`, e.g. `US-PAT-CON`, `XX-TM-MD`). Route, filing kind and subtype are **hidden codes on the filing-type row**, not fields on the right. So:
  - rules match on the **filing-type code**, or, for broad rules ("any PCT national phase", "any continuation"), on the route, kind or subtype code read from the filing-type row;
  - the fact resolver reads the right's filing type and joins its row;
  - filing types are versioned, Spaarke-maintained reference data, and publish-time static analysis checks that every filing-type code a rule names exists in the filing-type release it is tested against (§13.3);
  - the legacy rule set's 32 subtypes and 13 treaty groups map onto filing-type codes and office treaty flags during migration (§12).
- **Status is lifecycle + stage + closed reason.** `FieldDerivation` outcomes write **stage** (Confirm-gated by default, §14.1), and lifecycle follows from it. "In grace period" is the stage a missed renewal sets.
- **Mark form, kind of mark, entity size and filing basis are ordinary facts**; filing basis sits on the trademark class row, per class.
- **Subsequent Madrid designations** are Madrid designations with a later **designation date**, which refusal-period and renewal rules anchor on.
- **Parties:** applicant and owner facts come from the current ownership rows. The **annuity provider** is an organisation lookup on the right, and administrator record scope (§14.1) uses it for provider-managed renewals.
- **The family is the access anchor.** Tasks and renewals the engine creates regard the right, and the BFF stamps the family. This needs no engine change beyond writing through the BFF.
- **Renewal schedules come only from this engine** (IP module v0.4 §9.1). The IP module holds no annuity or renewal rule columns or tables and no process of its own that creates renewals. `CycleSchedule` writes the `sprk_iprenewal` rows, their tasks and the right's next renewal date; the Helios `hip_annuityrule_*` columns are draft seed for `CycleSchedule` rules (§12). The pay / abandon decision is a `decision` close on the renewal's instruction task (§8.7), and its completion Action starts the next period (§8.8).
- **Single-class offices** (IP module v0.4 §5.5.6). Where an office allows one class per application, a multi-class instruction creates one right per class: the `CreateFamilyMembers` member key is **office + class** (§8.6), which becomes the right's identity discriminator (`C09`) once numbered, each member gets one class row, and members of one filing are joined by the **filed together** link type, whose flags affect no deadline.

Also from v0.1–v0.2, unchanged in v0.3:
- a family for every right, of every type;
- one right per office in **one `sprk_ipright` table with a type** for patents, trademarks, designs and utility models (its D-IP-01, decided by the owner 2026-12-07), so this engine's fact resolver reads one table;
- one procedural parent per right, plus a typed link table for priority claims and other relationships, whose **link-type flags** (affects term, affects filing deadline, inherits dates, renewal at parent) this engine reads;
- trademark class and design item child rows;
- an `sprk_iprenewal` record that `CycleSchedule` creates for the next period, with its dates also written as tasks; the period after it stays projected until this one's renewal is recorded (§8.8);
- office + normalised application number + type as the identity intake matches on.

Ownership: the IP module owns record shape, relationships and their integrity; this engine owns dates and the decision to create records.

The engine needs **asset facts**:
- IP type and sub-type, route (national / EP / PCT / Madrid / Hague);
- filing, priority, publication, grant and registration dates;
- entity size, language, classes and claims counts;
- the designations in an international filing;
- **design-level children** (one Hague or EU filing holds up to 50 designs; renewal, deferment and surrender apply per design and per designation) `[Research §5.4]`.

**Recommended:** the engine defines a **fact contract** (typed attributes per domain) and a resolver interface. The contract's IP attributes are listed in `spaarke-ip-module-r1` §11. Prior art:
- the Helios D365 IP platform's records;
- the legacy rule set's 32 sub-types and 13 treaty groups.

The `sprk_externalidentifier` table (application, registration and publication numbers) is the asset-match key for intake. Until the IP rights tables exist, Phase 1 golden tests run on fact fixtures.

### 5.4 Official and organization rules

Kept from v0.2 §4 with one change: **where each kind is authored.**

| | Official rules | Organization rules |
|---|---|---|
| Authored in | Content repository (canonical JSON), by Spaarke content staff with AI drafting (§10.3) | Tenant's Dataverse, through template-first forms and the same validator |
| Verified by | Counsel review in the pull request; CI gates | Tenant approver (D-DK-09), separate from the author |
| Reaches customers | Signed, content-hashed **release bundle** (e.g. `2027.Q1`, hotfix `2027.Q1.1`), stored as one file plus one manifest row (§5.1). Applied per tenant policy after its impact report; never edited in the environment | Published in place |
| Modes | — | **Additional** (fires alongside official) and **Alternative** (overrides a rulekey for a scope) |

**Precedence:**
1. matter override (reason required);
2. organization alternative rule (most specific scope wins);
3. official rule;
4. organization additional rules, which run in addition to whichever of 2 or 3 applies.

**Guards:**
- The engine always computes the official outcome, so shadowing is visible.
- An alternative to a Mandatory rule may not produce a later date than the official bar. Publish is blocked, or needs an explicit high-risk acknowledgement (D-DK-10).
- A new official version flags dependent org rules **"base changed — review"**, and the impact preview lists them.

---

## 6. Rule model

### 6.1 Representation: a closed, typed JSON schema (no expression language)

Recommended by the research after comparing the options `[Research §2]`:

| Option | Reason |
|---|---|
| DMN XML / FEEL | **Rejected.** XML, free-text FEEL, no vendor-grade .NET engine. **Adopt DMN's hit-policy semantics** |
| CEL | **Rejected.** Immature .NET ports |
| JSONLogic | **Rejected.** Untyped, no date algebra |
| `microsoft/RulesEngine` | **Rejected.** Dynamic LINQ strings are unverifiable and unsafe to AI-draft |
| NRules / Logic Apps Rules Engine | **Rejected.** Rete inference is the wrong model for date arithmetic |
| Power Fx | **Allowed later only** as a restricted escape hatch for org rules, typed with `Engine.Check`, no `Now`/`Today`, excluded from overlap analysis with a visible warning |

One rule version is one canonical JSON document (sorted keys, normalized periods, a content hash stamped on outcomes) with four parts:

1. **Match.** The trigger event type, plus a conjunction of **unary tests over declared, typed attributes**: in-set, boolean, range, is-null.
2. **Hit policy**, declared per output slot: `Unique` | `Priority` | `Collect`. This makes overlap and gap analysis decidable: each rule is a box in a finite attribute space.
3. **Date formula**, a **flat ordered step list** over a closed operator set:
   - `anchor(ref)`, `plus(period)` (always from the anchor), `endOfMonth`, `anniversary`;
   - `earliestOf` / `latestOf`, `window(open, close)`, `cap(max)`;
   - `roll(forward|none|backward, calendarId)` (backward per §12.1 R6), `notificationFiction(kind)`, `graceAfter`.

   Flat lists keep the schema within Azure OpenAI strict structured-output limits (5 nesting levels), so AI can draft it under constrained decoding.
4. **Outcomes**: typed intents from the closed catalog (§8.1), each with its gate class.

**Schema-level rules**
- **No chaining.** Every tier is computed from the same anchor. Under MPEP 710.02(e), Nov 30 + 3 months is Feb 28, and the one-month extension is **Mar 30, not Mar 28**. Chaining is not expressible, by design `[Research §3]` `[Counsel]`.
- **No loops, no recursion, no free text** in executable fields. Derived attributes (e.g. "is PCT national phase", "small entity") are **named, unit-tested functions in code**, referenced by name.
- **Parameters are separate dated data** (OpenFisca style): periods per Contracting Party (Hague refusal 6/12 months, deferment limits), closure days and fee-period lengths. They change without a rule-text edit.
- **General rule plus explicit exception** with priority (Catala style). Treaty-level rules (PCT, Madrid, Hague, Paris priority) are **shared rules referenced by national rules**, never copied.

**Illustrative body** (structure only, `[Counsel]` for content):

```json
{
  "schemaVersion": "1.0",
  "domain": "Docketing",
  "ruleType": "DeadlineFamily",
  "ruleKey": "US-PAT-OA-NONFINAL",
  "match": { "trigger": "US.PAT.NonFinalRejectionMailed",
             "tests": [ { "attr": "asset.ipType", "in": ["Patent"] } ] },
  "hitPolicy": "Unique",
  "anchor": { "kind": "actionBaseDate" },
  "members": [
    { "key": "ssp",  "class": "Mandatory",   "formula": [ {"plus": "P3M"}, {"roll": "forward", "calendar": "USPTO"} ] },
    { "key": "ext1", "class": "Recommended", "formula": [ {"plus": "P4M"}, {"roll": "forward", "calendar": "USPTO"} ], "activation": "onOutcome:ssp:Extended" },
    { "key": "bar",  "class": "Mandatory",   "formula": [ {"plus": "P6M"}, {"roll": "forward", "calendar": "USPTO"} ], "terminal": true }
  ],
  "outcomes": [ { "type": "CreateEvent", "member": "*", "gate": "Auto", "reminders": "STD-PATENT-RESPONSE" } ],
  "sources": [ { "procedureVersion": "35USC133@2026", "supports": "bar", "locator": "35 U.S.C. 133",
                 "quote": "…verbatim passage…" } ]
}
```

### 6.2 Families: tiers and remedies (kept from v0.2 §3)

- **Tiers** are computable on day one from one anchor. Create everything computable up front, including the hard bar.
- **Remedies** exist only on miss or outcome. Their anchor may be the missed date **or a new Action** (e.g. an EP loss-of-rights communication arriving through intake).
- Every rule declares its **activation** (on Action · on Missed(member) · on Outcome(member, value)) and its **anchor** (Action base date · member due or completion date · new Action · **asset date** · **a related asset's date** · an official rule's computed output).
  - Asset-date and related-asset anchors are new versus v0.2. Design rights need them: the 6-month priority clock from first filing, and Japanese related designs anchored on the principal design `[Research §5.4]`.
- **Family instances**: completing a member supersedes dormant siblings, Extended activates the next tier, and chains are acyclic (static analysis).

**Task blocks: related tasks created and closed as a unit** (owner, 2026-12-07)

Docketers think in **blocks**. One Action creates a set of related tasks together, and closing one can close others. Example: a US non-final rejection creates:
- the response deadlines: 3 months (shortened statutory period), then 4, 5 and 6 months with extension fees, the 6-month date being the statutory bar;
- related work, such as "report the rejection to the client" and "consider an IDS".

Filing the response closes **all** the open response deadlines, but it does not close "report to client". So the block is the family instance, and its members carry a **closure group**:

| Closure policy | Behaviour | Example |
|---|---|---|
| `firstCompletes` | Completing any member closes the rest of its group as **Closed by block** (not Missed, not Waived) | The 3/4/5/6-month response deadlines |
| `each` | Each member closes on its own; the block stays open until all are closed | Report to client; docketing checklist items |
| `closedByAction` | A later Action closes the group or the whole block, and declares the **close outcome** it records: Completed (completion date = the Action's base date) or Not applicable (legacy review R4) | An office "response filed" signal completes the open response tiers as done, with the document date; a notice of allowance closes them as not applicable; an abandonment closes the block |

Rules for blocks:
- **One row per member, one block id.** Every member is its own `sprk_event` (own due date, reminders, assignee), stamped with the block id, closure group and the rule that created it. Lists and the docket report can show the block as one expandable row.
- **Closing records why.** A member closed by its block keeps a link to the member or Action that closed it, so the docket shows "closed because the response was filed on 2027-02-20".
- **Undo reopens.** If the completing member is reopened (marked complete by mistake), the members its completion closed reopen too, unless their date has already passed; those go on a verify list instead of becoming silent misses.
- **Static checks** at publish: every member belongs to exactly one closure group; a `firstCompletes` group has one terminal (bar) member; a block cannot close its own creating Action.
- **Legacy source (corrected by the legacy review, 2026-12).** The legacy "Close Task" outcome type has **no rows**. Closing is an **Update Task on another task found by its label**: 186 rules do this (94 do nothing else; Helios review), and 78 of them set that task's status, 49 fired by a document (legacy review). Migration **infers** closure groups from these label pairs, starting with the 17 rules that touch four to six tasks; every inferred group is reviewed, and inferred closures run in `confirm` mode until reviewed, because a wrong closure that silently closes a live deadline is the dangerous failure. `firstCompletes` has no legacy source: it is authored new.
- **Completion by Action** (Helios review R4). An Action that completes a block sets each member's completion date to the **Action's date**, not the entry date. One Action may complete several blocks. An "extension filed" Action completes the current tier and makes the next tier the working date.

### 6.3 Watch outcomes (new)

Some periods close **silently**, with no office event when nothing is wrong. Examples: the Hague refusal window, and opposition periods where the client is the owner.

A `Watch` rule type creates an "expected by / lapses on" item. It auto-closes on a confirming Action (e.g. a statement of grant), or when the window lapses, and records which happened.

### 6.4 Calendars and the date library

- **NodaTime** `LocalDate` + office time zone. A deadline is a **local date at the office**. Miss detection runs in the office's zone.
  - The NodaTime version and .NET 10 support are checked in Phase 0, against BCL `DateOnly` as the fallback.
- **Calendars are first-party, cited, bitemporal data**, versioned and stamped like rules, and shipped inside the release bundle. A late closure notice ships as a hotfix release.
  - EPO R.134(1): a closure at **any** filing office extends the period, so the effective EPO calendar is the union of all three offices.
  - USPTO ad hoc closures arrive late: 24 and 26 Dec 2025 were announced after deadlines were computed. A late calendar entry produces the standard recalculation diff.
  - Public-holiday libraries are not a source of truth. Nager.Date needs a paid key and does not model office closures `[Research §3.2]`.
- Explicit per-rule `roll` (`forward` | `none` | `backward`; backward per §12.1 R6) and documented month-end handling (EPC R.131(4), PCT R.80.2).
- Notification fictions: EPO since 1 Nov 2023, the document date with a 7-day excess extension, and the 10-day rule for older documents.
- The engine version, date-library version and calendar release are all stamped on outcomes. A date-arithmetic defect is as consequential as a rule defect.

### 6.5 Rule types for the docketing domain (closed set, R1)

| Type | Purpose |
|---|---|
| `DeadlineFamily` | Tiers and remedies from an Action or asset anchor (most rules) |
| `Watch` | Silent-close window (§6.3) |
| `CycleSchedule` | Recurring obligations from an asset date: renewals, annuities, maintenance windows (US 3.5 / 7.5 / 11.5 years, EU design 5-year blocks, JP/CN/KR annual), materialized one cycle ahead |
| `FieldDerivation` | Allow-listed field updates on Actions (e.g. status → "Under examination") |
| `Notice` | Notify, or draft an email, on an Action (e.g. tell the client on grant) |

### 6.6 Design rights: what is structurally different

| Difference | Mechanism here |
|---|---|
| 6-month priority clock | `DeadlineFamily` on an asset-date anchor |
| Deferment: hard publish-or-surrender decision, per design, not available when the US is designated | Family with a decision member |
| Hague refusal window: 6 or 12 months per designation, closes silently | `Watch`, with the period as a per-Contracting-Party parameter |
| Renewal shape varies: 5-year blocks (EU, UK, Hague), annual (JP, CN, KR), none (US) | `CycleSchedule` per jurisdiction |
| EU reform Phase II (from 1 Jul 2026): renewal period ends on the expiry **date**; restitutio runs after grace | Rule versions with an effective date of 1 Jul 2026 |
| Per-design granularity | `UpdateRecordFamily` early; design-level children (§5.3) |

Source: research §5 `[Research]` `[Counsel]`.

### 6.7 Identity by code, never by label (owner, 2026-12-07)

**The legacy problem.** The legacy set identified rules by their `Activity` name. Its triggers and conditions related rules through Action types and document codes (792 distinct values tested; the 22 master "labels" are unused; legacy review 2026-12) `[Code]`, and in practice the subject text of an Action or Task was what linked a rule to its trigger and to its follow-on rules (owner). That made rule relationships hard to manage: renaming "Response to Office Action" broke whatever matched on it. It also left 17 duplicate name combinations and 95 names with stray line breaks `[Code]`.

**The rule here: every relationship is a code; labels are display only.**

| Thing | Identified by | Label |
|---|---|---|
| A rule | `ruleKey` (e.g. `US-PAT-OA-NONFINAL`), stable across versions | Rule title, free to edit |
| An Action type (the trigger) | **Action type code** (e.g. `US.PAT.OA.NONFINAL.MAILED`) in a versioned catalog | Plain-language name, firm-renamable and translatable |
| A Task type | **Task type code** (e.g. `PAT.RESP.OA`) in the same catalog | Same |
| A member of a block | `ruleKey` + **member key** (`ssp`, `ext1`, `bar`) | The Task's subject, rendered from the Task type label + context ("Response due — 3-month period") |
| A closure group | Code within the rule (§6.2) | None |
| An IP right's kind | Filing-type code (`spaarke-ip-module-r1` §5.5) | Filing-type name |
| An office, a calendar, a link type | Code (ST.3, calendar id, link-type code) | Name |
| An incoming office signal (document code, form number, status code, standard title) | A **signal-map entry** that maps it to an Action type code (§9.0) | The office's own wording |

Consequences:
- **Rules never read subject text.** Match tests, anchors, activations, closure groups, `CloseEvent` targets and reminders all name codes. A label can change without any rule changing or any re-test. The static analysis in §13.3 rejects a rule that refers to a label, and also one that names a code missing from the catalog release it is tested against.
- **Every Task carries its codes**: Task type code, rule key, member key, block id and closure group, beside the stamps of §7.3. That is how "close the other response deadlines", "which tasks did rule X v6 create" and reporting work, whatever the subject says. `sprk_event` already has `sprk_eventtypecode`, and `sprk_EventType_Ref` already has `sprk_EventTypeCode` `[Code]`. The design adds Task-type granularity under the existing Action/Task event types and the stamp columns of §5.2. **Phase 0 checks** whether the existing `sprk_EventSet` table (name + parameters) suits the block id, or whether a block id column is simpler.
- **The catalog is content.** Action and Task type codes ship in the official release bundle, with their default labels. Firms rename or translate labels and add their own **org Task types** under their own code prefix. They never reuse or change a Spaarke code.
- **Task types declare their completion outcomes** (§8.8). A Task type lists the outcomes it can be closed with (Completed, Waived, Abandoned, …) and, for each one that matters for what comes next, the **completion Action** that outcome records: e.g. `TM.RENEWAL` completed → `TM.RENEWAL.FILED`; abandoned → `TM.RENEWAL.LAPSE.INSTRUCTED`. This is how a completion can start the next rule while every trigger stays an Action type code.
- **Users see words, not codes.** Pickers show labels. Codes appear only in rule authoring, administration, import mapping and the "show me where this came from" view.
- **Migration** maps every legacy `Activity` name, label and document code to a catalog code once, with a review list for names that collide or don't map (§12). Measured vocabulary (legacy review R13): **769 Action names, 932 task labels** (52 differ only by whitespace or case), 5 status values, 16 + 15 picklist labels. Status mapping: Extension Filed → Extended; Closed - No Action Required → Not applicable; Historical → Completed (imported). Legacy Task types are generic ("Pay Renewal Fee" is created by 277 rules), so the specifics belong on member keys and parameters, not on new Task types.

---

## 7. Versioning, provenance and explanation

### 7.1 Versions

- A stable rulekey (`sprk_policy`) with an integer version (`sprk_policyversion`). **Published versions are immutable**; a hotfix is a new version.
- **Bitemporal**: effective time (the version applies to Actions whose governing date falls in its window) and record time (published-at / retracted-at). Answers both "what would we have said on date X" and "what do we say now" `[Research]`.
- **Which version applies:** the one effective on the Action's governing date. The default is the base date; the governing-date kind is declared per rule type `[Counsel]` (v0.2 §19).
- **Existing outcomes are never mutated** by a publish. They change only through an approved recalculation, which produces a diff and a change set, keeps history, and supersedes rather than deletes.
- Official releases carry a label (cadence D-DK-13). **Engine, schema, date-library and calendar versions** are versioned too.

### 7.2 Sources (authority) for every rule

- Each rule version cites at least one **authority document issue**: inside the release bundle for official rules, a `sprk_procedureversion` for org rules. Each rule part (`trigger`, `offset`, `extension`, `exception`) carries a **passage locator and a verbatim quote** in the body.
- A deterministic check confirms that every quote occurs literally in the stored source text; a miss blocks publish `[Research §1.2]`.
- Org rules may cite internal policy or client instructions. The UI labels the authority type, so a statute is never confused with a preference.
- **Source watching** flags dependent rules when a watched source changes (§10.4).

### 7.3 Stamps and "show me where this came from"

Every outcome of any type carries and displays:

`rule key · version · pack release · content hash · engine/calendar version · evaluated-at · effective date used · source Action · run`

For example: "Created by **US-PAT-OA-NONFINAL v7** (pack 2027.Q1, eff. 2026-07-01)".

The detail view renders the **derivation trace** produced by the core, one line per formula step:
- anchor 2026-11-30;
- +3 months = 2027-02-28;
- roll: Sunday → 2027-03-01 (USPTO calendar 2027.1);
- authority: 35 U.S.C. 133, with the quote.

Controlled-English rendering of a rule is produced **by code from the rule body**, never by an LLM, so reviewers read exactly what executes `[Research §1.2]`.

---

## 8. Outcomes, execution and safety

### 8.1 Outcome catalog (closed; extensible by Spaarke, not tenants)

| Outcome | Effect | Default gate | Reuses |
|---|---|---|---|
| `CreateEvent` (Task) | Deadline task / family member with reminders | Auto | `IEventsCapability` |
| `CreateEvent` (system Action) | Internal chaining (miss, status change) | Auto | same |
| `CloseEvent` / `SupersedeEvent` | Close or supersede tasks (legacy: status writes on another task, 78 rules; the "Close Task" type has no rows) | Auto; Confirm when closing a Mandatory task | same |
| `UpdateField` | **Allow-listed** fields only | Auto for internal; **Confirm** for legal-status fields | `IActionSeam.UpdateRecordAsync` + write path |
| `CreateRecord` | Related record (child asset, placeholder) | Confirm | write path |
| `CreateFamilyMembers` | N related records (national entries, designations, divisionals, designs), fields copied by a purpose-keyed field-mapping profile, then each member's own rules (§8.6) | Confirm with preview (records × fields × tasks) | `RecordCreationService` + `CreateTimeFieldMapping` |
| `UpdateRecordFamily` | Propagate a change across a family (applicant, assignment, priority), respecting inherited vs local field ownership (§8.6) | Confirm with count + record list | Field Mapping Framework update-time push |
| `Notify` | In-app, Daily Briefing digest | Auto | `OutboxService` (ADR-047), `appnotification` |
| `Email` | Template + merge fields. Internal recipients may auto-send; **external recipients default to draft → human release** | Draft / Confirm | `CommunicationService` |
| `CreateTodo` | Personal to-do (for the Todo-rules domain) | Auto | `sprk_todo` path |
| `CalendarEntry` | Outlook calendar item | Auto | **Net new.** No Graph calendar-write exists `[Code]`. Phase 2+ |

- Gate classes: `Auto`, `Confirm`, `Draft`, `Manual`. A tenant may tighten them, and may loosen them only within Spaarke-set limits (D-DK-08).
- **Decision Record entries are for consequential decisions**, not every click (owner, 2026-12-07). An entry is written for:
  - a guided decision (§8.7);
  - a Confirm or Draft gate on a legal-status field, a family creation or a family update;
  - an abandon, a waive or a lapse of a Mandatory member;
  - an override of an official date;
  - applying a docket build or a recalculation.

  Auto-gated outcomes and **quick closes** (§8.7) are covered by the run record, the stamps and Dataverse audit. "No gate, no entry" (ontology §4.13) still holds.

### 8.2 Executor rules

- **Idempotency key per intent**: `(source Action, rulekey, version, intent id)`. Use an atomic claim, not the check-then-set `IIdempotencyService` (intake gotcha) `[Code]`.
- Outcomes run **in declared order**. A rejected or failed intent never silently skips the rest; the plan records partial state.
- **Field-write allowlist and trust order** (rule vs feed vs human). A manual edit is never silently overwritten (D-DK-12).
- **Loop control**: outcomes that create Actions carry lineage, the executor enforces a max chain depth, and publish-time analysis rejects detectable cycles.
- **Reversal**: reversible intents are compensated from stored before-values. Irreversible ones (a sent email) are why external email defaults to draft, and they are listed in previews.

### 8.3 Miss detection and reminders

- **Miss sweep**: an `IScheduledJob` under the distributed lease finds open Tasks past due in the **office's local date** and emits a system `TaskMissed` Action. On-miss rules fire. Results are **red** and routed to the supervising attorney. A miss is never a silent state change.
- **Reminders**:
  - Templates live on the rule: offset, unit, delivery and recipient role. They resolve rule default → org overlay → task override.
  - They are **not materialized as rows by default**. At 100,000+ open tasks with 3–5 reminders each, reminder rows would be the largest table and would need rewriting whenever a due date moves.
  - A **reminder dispatch sweep** reads open tasks whose due date falls in the reminder horizon (an indexed due-date and status query) and computes each reminder from the task's due date and template. It delivers them as ADR-004 jobs, keyed by (task, reminder offset, due date) so a moved date naturally gets fresh reminders.
  - A row exists only for an override or a snooze. Whether the delivery log belongs in an elastic table (bulk throughput, time-to-live deletion) is measured in Phase 0.
  - Mandatory rules carry a minimum reminder set; low-urgency reminders go to the digest.
- **Why rows plus a sweep, not timers**: see §11.2. Timers are re-derivable from the system of record at any moment.

### 8.4 Docket build: onboarding and bulk imports

A new customer arrives with **10,000s of IP records** and their history: filings, office actions, grants, renewals, and their old system's docket.

**Import and docket build are separate steps, owned by separate projects** (owner, 2026-12-07, D-DK-26):
- **Record import** extracts from the source system, transforms to Spaarke's schema and loads into Dataverse. Every customer has import needs, not only IP customers, so it is a **cross-domain onboarding project**, including the research into current best practice for loading Dataverse at volume. It writes migrated records with `source = migration` and an import batch id, and signals when a batch is loaded and validated.
- **Docket build** (this project) starts from a loaded batch and creates what is open on the cutover date. It never reads the source system.
- The contract between them: batch id, cutover date, the record set, and the fact contract fields (§5.3) populated, with a validation report the build checks before it starts.

If every imported record fired through the live trigger path, the engine would rebuild years of history as live work: hundreds of thousands of tasks, reminder emails and notifications, and a storm of "missed" alerts for every period that ended before the switch. So bulk loads never use the live path.

**The docket build mode**

Preconditions (IP review R-25): the build selects rights by onboarding batch id, and refuses a right whose filing type, stage, parent or links are not final (it goes to the build report as "not classified"). A right that already has an **imported open renewal period** is skipped for renewals: the imported period stays the open one, and the engine creates the next period only from its completion Action.

1. **Import doesn't trigger.** Migrated records are written with `source = migration` and an import batch id. Per-record triggers are suppressed for that batch: the Communication engine, evaluation jobs and Signals all ignore it.
2. **Evaluate as of the cutover date, per asset.** For each asset the engine works out what is **open on the cutover date**:
   - current deadline families from the latest Actions;
   - the next cycle of renewals, annuities and maintenance windows;
   - open watch periods.

   Tiers already resolved in the old system are not recreated as live tasks.
3. **Outbound effects are suppressed.** No email, no notifications, no calendar entries. Reminders start from cutover forward.
4. **Past-due items at cutover** (due before cutover, with no completion evidence) go on a **"past due at cutover — verify"** list for the customer's team. Never a `TaskMissed` Action, never a red alert storm.
5. **Reconciliation against the old docket before go-live.** The customer's existing deadlines are **loaded by `spaarke-data-onboarding-r1`** (owner decision 2026-12-07) as migrated `sprk_event` rows (`sprk_source = Migration`, legacy label kept in `sprk_legacytypelabel`), with a customer-signed **legacy docket crosswalk** from legacy code + label + context to an event type (later a Task type code, rule key and member key), Custom, or History only. The build only reads them and produces a diff (Custom and History-only rows count as old-system-only):
   - **match**;
   - **engine-only** (the old system missed it, or the engine is wrong);
   - **old-system-only** (a custom or manual deadline, or a missing rule);
   - **date differs** (with both derivations).

   This is dual-path verification at portfolio scale, and it is how the customer learns to trust the engine in week one. It also feeds the rule pack: every confirmed engine error becomes a golden case.
6. **Apply as one change set.** After review and approval, the build is applied as a **change set** that can be rolled back, with one Decision Record entry for the approval and per-item stamps (`source = docket-build`, run, release).
7. **Resumable and idempotent per asset.** The idempotency key is (asset, release, cutover date). A failed or throttled run resumes where it stopped, and a re-run after a rule fix replaces the previous unapplied build.

**The same mode serves** a portfolio transfer or acquisition, a customer adding a jurisdiction pack, and a large recalculation after a release applies to old Actions.

**Throughput constraints** `[Research, Microsoft Learn verified 2026-12-07]`:
- The work is dominated by **Dataverse reads and writes, not engine time**. The engine evaluates in memory; reading facts for every asset and writing tens to hundreds of thousands of rows is the cost.
- Dataverse **service protection limits** apply per user per web server: 6,000 requests, 20 minutes of combined execution time and 52 concurrent requests in a five-minute window. Exceeding them returns 429 with Retry-After. Throughput comes from **bulk messages** (`CreateMultiple` / `UpsertMultiple`, supported on all custom tables, 100–1,000 records per request as a starting point) sent **in parallel**, guided by the server's recommended degree of parallelism.
- On standard tables **one bad row rolls back the whole bulk request**, so rows are validated before sending, with a fallback to `ExecuteMultiple` / `$batch` for a failed chunk.
- These limits are per user. The build runs as one application user, so it must throttle itself and must not starve the BFF's interactive traffic on the same identity. This is one reason the build runs outside the BFF (D-DK-19); whether it also gets its own identity is D-DK-22.
- **Write path.** Bulk writes must still respect the invariants the BFF write path owns (ADR-002). The bulk route is a write-path entry point in `Spaarke.Dataverse` (validate, then bulk-write) rather than a bypass. Agree this with the write-path owners (§16.4).

### 8.5 Interactive path: tasks appear while the user waits

Users expect high responsiveness when they generate tasks. A user who records an Action (an office action received, a filing made) should see the resulting tasks **in the same interaction**, not after a queue delay.

**Two paths, one engine:**

| | Interactive path | Background path |
|---|---|---|
| Used for | A user records or confirms an Action in the Console, the model-driven form or a confirmation card; a user creates a family (§8.6) | Email and feed intake, sweeps, docket build, recalculation |
| Runs | **Inside the BFF request** (ADR-052 B4: tied to a live request) | ADR-004 jobs |
| Steps | (1) The **preview is computed as the user types or opens the card**: pure evaluation against the in-memory index, no Dataverse writes. (2) On confirm, the plan is written in **one batched write** and the response returns the created tasks | Same engine and executor, queued |
| Fallback | If the plan exceeds an interactive budget (e.g. a large family), the confirmed part commits and the rest continues as a job, shown as progress on the record | — |

**Why this is fast enough:**
- Evaluation is in-memory: microseconds to milliseconds per Action.
- A typical Action produces about 3–10 rows. One `$batch` or `CreateMultiple` call writes them, with no plugins or flows on the tables to slow it.
- Spaarke's past Dataverse throttling came from plugins and flows. Spaarke uses neither (ADR-002, ADR-001), so the main remaining limit is the per-user service protection budget.

**Budget and contention**
- Throttling budgets are per user. If interactive writes run as the calling user, they are separate from the background application user's budget. If they run as the BFF's application user, bulk work shares that budget. Phase 0 confirms which identity the events write path uses (§15.1 M5) `[Open]`.
- Either way, bulk work (docket build, recalculation) self-throttles and yields to interactive work.
- Targets are set in D-DK-21: proposed ≤ 1 s from confirm to visible tasks for a single Action, and ≤ 5 s for a family of up to ~30 members.

### 8.6 Families: creating related records, copying fields, and their tasks

Many triggers create **records, not only tasks**, and the engine must create them together with their tasks:
- **PCT national or regional phase entry**: one child application per chosen jurisdiction or office.
- **Paris Convention filings** claiming priority from a first filing.
- **EP validations** and unitary effect.
- **Divisionals and continuations.**
- **Madrid designations** (one per Contracting Party).
- **Hague designations**, and multi-design filings (up to 50 designs).
- Trademark filings in several classes or countries from one instruction.

**Mechanism: a `CreateFamilyMembers` outcome.** One rule outcome creates N related records, copies fields onto them, and then evaluates each new record's own rules.

1. **Who and where.** The rule declares the member template: record type, **the new rights' filing type per office** (e.g. `XX-PAT-NP`, or `US-PAT-NS` for the US; IP module §5.5), relationship to the parent (family, priority, parent application) and the member key (jurisdiction or office, designation, design number, or **office + class** at single-class offices, §5.3). The member key is the IP module's wizard-run key (fact contract v1.1.0): run id + parent + purpose + office (+ class or design) (+ ordinal). Open-right uniqueness applies only to one-per-office purposes, matching the IP duplicate check: it refuses a duplicate PCT national or regional phase, validation or unitary filing, and warns on any other duplicate (IP review R-24). The BFF rejects a member whose filing type is not valid at its office, and the preview shows it as "cannot create". The **set of members comes from the Action's facts**: the attorney's chosen countries, the designations in the filing, or the designs listed. The rule never guesses it.
2. **What is copied.** Field copying uses the **existing Field Mapping Framework**, not a second mapping engine:
   - The canonical server engine `CreateTimeFieldMapping` runs inside `RecordCreationService` on every BFF create. It supports Copy / Default / Concat / Template rules, a protected-column guard and an execution order `[Code]`.
   - It copies title, applicant and owner, inventors or designers, priority claims, classes and international filing data onto each child.
   - **Gap:** a mapping profile is keyed by (source table, target table). A national entry, a divisional and a Madrid designation are the same table pair with different copy rules, so the profile needs a **purpose key** (`pct-national-entry`, `divisional`, …), selected by the rule (D-DK-23).
3. **Then each child's own rules.** Each new member gets its creating Action (e.g. "National phase entered" with its base date) **when it is confirmed (filed), not when it is created as Planned** (IP review R-24; rules attach to the confirmed code, OQ-4). Planned members carry the IP module's approval facts (approver, approval date, batch, target date) and may close with the not-filed outcome, which starts nothing. so the engine evaluates that jurisdiction's rules and creates its tasks. A national entry into 20 countries therefore creates 20 applications and each one's deadlines.
4. **Preview, then one change set.**
   - Before commit the user sees: N records × copied fields × tasks per record, including "cannot evaluate" members (e.g. a missing attribute for one office).
   - The commit is one change set whose idempotency key is the **wizard run** (or engine run) plus the member key, so a retry never creates a duplicate country, while a legitimate second divisional or continuation from the same parent is still allowed. A separate **duplicate check** against existing rights (IP module identity key with its discriminator) warns before commit. (IP module R-01 and R-02, adopted by the owner 2026-12-07; the earlier key of parent, purpose and member key refused a second divisional.)
   - Standard-table bulk writes roll back the whole request on any error, so records are validated before writing, then written in batches.
5. **Across members, after creation.** A change on the parent or on one member must sometimes reach the others: an applicant name change, a recorded assignment, a new priority claim.
   - **`UpdateRecordFamily`** propagates these, using the framework's **update-time push path**, which is a manual ribbon action today.
   - Each copied field declares its ownership: **inherited** (follows the parent unless locally overridden) or **local** (never overwritten).
   - A local edit to an inherited field marks it overridden. The engine never silently overwrites it (D-DK-12 trust order).
   - The family update previews a count and a record list and is gated **Confirm** (§8.1).
6. **Recursion boundary.** The framework copies "exactly once per create, a single hop" `[Code]`. Family creation keeps that: a child created by a family outcome does not itself fire `CreateFamilyMembers` in the same plan. The executor's chain-depth limit and publish-time cycle check enforce it.

**Depends on** the IP record model in `spaarke-ip-module-r1` (D-DK-16): family, member and design-level child records, and the relationship types (priority, parent application, designation). Which records a family creation makes, and how they relate, is that project's design. This engine supplies the trigger, the member set from the Action's facts, the field-mapping purpose and the tasks. Coordinate with the owners of the Field Mapping Framework (`field-mapping-server-write-path-r1` lineage, `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`).

### 8.7 Closing tasks: quick close or guided decision

Most docket work is routine. A docketer may go through a long list of tasks and mark each one completed with a date, and nothing more. Some steps are real decisions with several parts, such as **PCT national phase entry**: choose the countries, confirm each one's facts, appoint the local agents, then create the national records and their tasks. The ontology's multi-step **Decision** process fits the second kind and would be a burden on the first (owner, 2026-12-07).

So each rule member declares how it is closed:

| Closure mode | User experience | What is recorded | Typical members |
|---|---|---|---|
| `quick` (default) | Mark completed with a completion date, optionally a note. **Bulk**: select many tasks in a list and complete them in one action | Completion outcome, date, user, time; block siblings close (§6.2); the outcome's **completion Action** if the Task type declares one (§8.8), recorded automatically with the completion date; run record and audit. **No Decision Record entry** | Formalities, reporting, most response and filing tasks |
| `confirm` | One dialog with the facts the next rules need: e.g. the filing date and application number when "file application" completes | Same, plus the captured facts become a **new Action**, which triggers the next rules | Filing, response filed, fee paid |
| `decision` | A **guided, multi-step wizard** on the ontology Decision pattern (Decide lane / Decision wizard): options, consequences, preview of the records and tasks that will be created, then commit | A **Decision Record entry** with the options shown, the choice, the reason and the resulting change set | PCT national phase, EP validation and unitary effect, Madrid/Hague designations, divisional or continuation filing, annuity or renewal pay/abandon, deferment publish-or-surrender |

Rules for closing:
- **The rule sets the minimum, the user can step up.** A `quick` task can always be opened in the full Decision flow, but a `decision` task cannot be quick-closed. Completing a `decision` member in bulk is refused with the reason.
- **Bulk quick close is one change set.** It validates every selected task (open, the user may close it, not a `decision` member), writes the completions in one batch, then runs the engine on the resulting completions through the background path, so the docketer is not kept waiting on hundreds of follow-on evaluations.
- **Completion dates are real dates.** They can be backdated (the work happened last week) but not future-dated. A completion after the final due date is accepted but flagged for review, never silently treated as on time.
- **Waive, abandon and lapse are not quick.** Closing a Mandatory member any way other than Completed needs `confirm` at least, and writes a Decision Record entry (§8.1).
- Tenants may tighten a member's mode (quick → confirm) but not loosen a `decision` member (D-DK-24).

### 8.8 When tasks are created: now, projected, or on an Action (D-DK-27)

**The two approaches the owner has seen** (2026-12-07):
- **Chained triggers** (the legacy approach): completing or closing one Task fires the next rule, which can fire more rules. Few rows are stored, but users cannot see what is coming or why a Task appeared. A forgotten completion silently stops the chain, and the chains are hard to test and manage.
- **Everything at case setup**: create the full set of main Tasks when the case is set up. Users get the visibility they asked for, but it stores many Tasks that are never used.

**Why "everything at case setup" fails on its own.** Much of an IP right's future is **not computable at setup**, and much of it is **conditional**:
- *Unknown dates.* Responses depend on office actions that haven't happened. Grant fees, validations and use declarations depend on a grant or registration date that doesn't exist yet. Storing such a Task means inventing a placeholder date, which then drives reminders and reports.
- *Branches not taken.* A non-final rejection may lead to a response, a final rejection, an RCE, an appeal or abandonment. Creating Tasks for every branch creates Tasks that must later be closed as "not applicable", which is the noise users complained about.
- *Long horizons.* 20 years of annuities, or 10-year trademark renewals, would be created and then rewritten whenever a fact changes (a term adjustment, a lapse, a transfer).
- *Volume.* Rough estimate for the reference firm (§15.1) `[Judgment]`: at ~30 lifecycle Tasks per active right and ~8 remaining cycle Tasks per in-force right, setup would store ≈ 22,500 × 30 + 72,500 × 8 ≈ **1.25 million Tasks**. The approach below stores about **220,000**, most of which are actually worked. Every extra row also costs onboarding time, sweep time and recalculation work.

**Recommended `[Judgment]`: create what is real, show everything, and trigger on recorded facts. Completing a Task is one of those facts when its outcome declares it.**

| Category | Example | Treatment |
|---|---|---|
| **1. Computable now, on the current path** | All tiers of a response block (3/4/5/6 months, §6.2); the PCT 30/31-month national phase date once the PCT is filed; publication-check and examination-request deadlines from the filing date; the next renewal | **Create as Tasks now**, with real dates. The legal deadlines on the current path are all created up front, including the far ones |
| **2. Predictable, but further ahead or anchored on a future milestone** | Renewal cycles beyond the next one or two; the grant-fee and validation steps that will follow a grant; use declarations | **Projected, not stored.** The engine computes a **projected timeline** for the right on read (it is a pure function, §3): expected milestones with estimated dates and the rule that will create each one, marked "projected". It becomes real Tasks when its anchor occurs or when it enters the materialization horizon |
| **3. Depends on what happens** | Final rejection, appeal, opposition, refusal of a designation | **Not created and not projected as dates.** The timeline lists them as "possible next steps" with what would trigger them. They are created when an Action records that branch |

**Triggers: completions can start the next rule, through a declared completion Action (revised v0.5.2, owner).**

Some chains genuinely start from finishing a Task. When a trademark renewal is completed, the next renewal must follow; when an annuity is paid, the next annuity follows; when a response is filed, the response-filed rules run. An absolute "never on completion" would be wrong. What caused the legacy confusion was **how** completions triggered rules: any status change could fire anything, matched on subject text, with no way to tell *done* from *not needed*, and the chain could not be seen in advance. So:
- **A rule always fires on an Action type code.** Some Actions come from outside (an office letter, a feed event, a grant). Others are **completion Actions**: the Task type declares, per completion outcome, which Action that outcome records (§6.7). Completing `TM.RENEWAL` as *Completed* records `TM.RENEWAL.FILED`, and the next-renewal rule is activated by that code.
- **The outcome matters, not the status change.** *Completed* and *Abandoned* record different Actions (renewal filed vs lapse instructed) and lead to different rules. A Task closed **by its closure group** (a sibling completed, §6.2), cancelled by a recalculation, or closed as *not applicable* records no completion Action and starts nothing. That removes the legacy case where closing a Task as irrelevant still set off its chain.
- **Every close mode supports it.** A `quick` close records the outcome's completion Action automatically, with the completion date, so bulk-closing renewals in a list still creates the next cycles (through the background path, §8.7). A `confirm` close is used when the next rule needs facts the date alone does not give (filing date and application number, the new registration term). A `decision` close records the chosen option's Action.
- **The anchor is declared, and usually is not the completion date.** The next US trademark renewal window is computed from the registration's anniversary, whether the renewal was filed on day one of the window or late in the grace period. So `TM.RENEWAL.FILED` advances the right's current-term expiry date (a `FieldDerivation`, §14.1) and the next-renewal rule anchors on that **asset date**. Rules that do run from the completion date (e.g. "report to client within 5 days of filing") say so explicitly. Values `[Counsel]`.
- **The chain is visible before it runs.** Because the completion Action is declared data, the projected timeline (category 2) already shows "next renewal window opens 2036-05-14, created when this renewal is recorded", and the Task shows what completing it will start. The docket shows "created because *Renewal filed* was recorded on 2026-05-20 (completion of Task …)".
- **A forgotten completion does not silently stop the chain.** The open renewal Task goes overdue and the miss becomes a system `TaskMissed` Action (§8.3), which starts the grace-period remedy and alerts. Auto docketing (§9.0) also records the office's own renewal-accepted signal, de-duplicated with the completion Action, and the reconciliation sweep (§9.3) flags a register that shows the renewal while the docket does not.
- **Undo reverses.** Reopening a completed Task retracts its completion Action, and the Tasks that Action created are cancelled through the normal recalculation path (§8.2), with a verify list for anything already worked.
- **Closure groups** (§6.2) close siblings and create nothing. **Inside a block**, "Extended activates the next tier" changes the state of members that already exist and creates nothing. A **miss** is a system `TaskMissed` Action (§8.3), so on-miss remedies also fire on an Action. The `onOutcome` activation in §6.1's example therefore applies only to members of the same block.
- Each rule's activation is declared data (§6.2), so the rule explanation view can draw the right's whole possible path from Actions and completion Actions to Tasks. Static analysis rejects cycles, and rejects a rule that reads a Task's **status** rather than an Action type code.

**What users see at case setup** (meeting the feedback):
- The Tasks of category 1, with real dates;
- the **projected timeline** for categories 2 and 3: the whole expected life of the right, with estimated dates where they can be computed, and "possible next steps" where they depend on events;
- the same view on every right and family, refreshed whenever facts change, with no recalculation of stored rows needed.

**Settings** (§14):
- **Materialization horizon** per profile: how far ahead category-2 milestones become real Tasks, e.g. the first renewal or annuity 6 months before the instruction deadline (Essential) or 12 months (Comprehensive). A cycle that depends on the previous one being renewed or paid is created by that cycle's completion Action, never earlier, because a lapse would make it wrong.
- A firm that wants more Tasks up front can raise the horizon. It never makes the engine create category-3 Tasks or Tasks with invented dates.

**Data model consequence:** the projected timeline needs **no table**. It is computed from the right's facts, the compiled rules and the calendars, in the interactive path (§8.5). It can be cached per right if Phase 0 measurement (M9) shows that is needed. Docket reports can include projected items by evaluating on read for the rights in the report, within the M7 / M9 budgets.

---

## 9. Intake integration

Every channel produces a **candidate Action** through one contract and passes one **confirmation gate**:
- **Green**: auto-create, logged. A structured official feed with an exact identifier match.
- **Yellow**: one-click confirm showing the source, the extracted fields with grounding, and the dates the engine *would* create. This is the market's "three-part review card" `[Research §0]`.
- **Red**: manual queue. Weak match, conflicting dates, or an unknown event type.

Every ingested item ends in a closed disposition: File / File+Act / Route / Hold / Dismiss. The gate reuses ADR-041's confirmation policy and the existing proposal/apply seams; it is not a new gate engine `[Judgment]`.

### 9.0 Auto docketing: one signal map for every channel (D-DK-29)

**Auto docketing** is an integral part of the docketing function (owner, 2026-12-07). Office or third-party data arrives through an API feed, an email or a document. The system recognises what happened, extracts the facts and records the Action without anyone typing it, and the engine creates the Tasks.

Most of that recognition does not need AI. Office data is full of **codes**:
- USPTO file-wrapper (IFW) document codes and transaction-history codes;
- EPO form numbers and EP Register procedural steps;
- PCT form numbers;
- Madrid and Hague notification types;
- trademark status codes;
- INPADOC / ST.27 legal-event codes.

Where there is no code, offices use **standard titles and wording** ("Notice of Allowance and Fee(s) Due"). The engine has to be wired to these signals **by data, not by code or labels**.

**The signal map.** One catalog, shipped with the Action and Task type catalog in the official release bundle (§6.7), versioned and counsel-reviewed. Each entry maps one source signal to one **Action type code**:

| Column | Meaning | Examples (structure; values `[Counsel]`) |
|---|---|---|
| Source | Which office or data source | USPTO patents, USPTO trademarks, EPO, WIPO PCT, WIPO Madrid, WIPO Hague, EUIPO, INPADOC |
| Signal kind | What kind of code or text it is | IFW document code · transaction / event code · form number · notification type · status code · legal-event code · **standard title phrase** · **letter-template fingerprint** |
| Value or pattern | The code, or the exact or normalised phrase | `CTNF` (non-final rejection), `CTFR` (final rejection), `NOA` (notice of allowance), `ABN` (abandonment) · the EPO form of a Rule 71(3) communication · `PCT/ISA/210` (search report), `PCT/ISA/237` (written opinion) · Madrid "provisional refusal", "statement of grant of protection" |
| Scope | Office, IP type, filing types (IP module §5.5) | US patents only; any Madrid designation |
| Effective dates | Offices change their codes and forms | A retired code stays mapped for history but is not used for new items |
| **Action type code** produced | What happened, in the engine's terms (§6.7) | `US.PAT.OA.NONFINAL.MAILED`, `EP.PAT.R71_3.ISSUED` |
| **Base date** rule | Which date anchors the deadlines | Mail date, notification date, document date, or the EPO notification fiction (§6.4) |
| Facts to extract | Which fields the Action needs, and where they come from in this source | Stated response period, affected claims or classes, refused designations |
| **Trust tier** | The highest gate colour this signal can earn (§9) | Exact code from an authenticated feed: **green**. Code or form number read from an email or PDF: **yellow**. Title phrase: **yellow**. No signal (AI signal interpreter only, §9.0a): **yellow** at best, red when unsure |

**How it works on every channel**
1. **Recognition precedence**:
   1. a structured code from a feed;
   2. a form number or document code found in the document;
   3. a standard title phrase or template fingerprint;
   4. only then the **AI signal interpreter** (§9.0a), for the residue.
   
   The AI **never maps a new code**. It may suggest which Action type an unmapped item is, as a yellow or red candidate.
2. **Rules never name source codes.** They trigger on Action type codes. When the USPTO adds or renames a document code, or the EPO revises a form, only the signal map changes, not the rules. This is the same decoupling as §6.7: codes in, labels and source formats at the edge.
3. **Unmapped signals are captured, not lost.** An item with a code the map does not know goes to the red queue **and** to an "unmapped signals" list for the content team. Each confirmed mapping becomes a new signal-map entry in the next release (hotfix if urgent), with a test case: the same ratchet as golden tests.
4. **One event from two channels is one Action.** The MyEPO feed and the email copy of the same communication de-duplicate on (right, Action type code, base date). When their dates disagree, the authenticated feed wins, and the mismatch is shown, never silently resolved (dual-path verification, §9.1).
5. **Coverage is measured.** For each office and channel: the share of items auto-docketed green, yellow and red; the unmapped signals; and the time from receipt to Tasks. This is the auto-docketing KPI for customers and for the content team.

**Seed content and where it comes from**
- The legacy rule set already keys rules on `USPTOCode` / `ActivityCode` and its conditions test Action Type 1,296 times and Document Code 854 times `[Code]` (§12). Migration turns these into signal-map entries. **Measured seed (legacy review R12):** 792 distinct document-code and title values (US 436, EPO 208, WIPO 110, EUIPO 35) plus 50 title phrases, not 16 codes. Several signals may map to one Action type; 58 `Contains` conditions are prefix patterns; PCT forms need both USPTO-alias and office spellings; US trademark entries are TSDR **titles**, so they earn yellow at most until the Phase 0 extraction probe finds TSDR status or prosecution codes; Madrid and Hague have no seed; the base-date rule has no legacy source and is authored per entry.
- The Helios platform's USPTO scrapers and the "IDE" field mappings show which facts it extracted per document type (`spaarke-ip-module-r1/notes/helios-ip-record-structure-inventory.md`).
- Office documentation of code lists (USPTO IFW document codes, EPO form catalogue, PCT forms, Madrid / Hague notification types) is the authority each entry cites, like any rule source (§7.2).

**Testing.** Every signal-map entry has at least one fixture: a synthetic or redacted notice, feed record or email, its expected Action type, base date and facts. Feeds get contract tests per office (§9.3). The labelled corpus for extraction (D-DK-17) is built from the same fixtures.

### 9.0a AI signal interpreter: when no code decides (D-DK-30)

Many items carry no code the map knows: a foreign associate's letter, a scanned office notice, an office that writes free text, a forwarded email with the notice pasted into the body. The system has to **interpret** these and still produce the right docket. So the docketing system includes an **AI signal interpreter**, a first-class component with its own thresholds, review and measurement, not a fallback hidden inside a classifier (owner, 2026-12-07).

**What it maps to: an Action, not a rule.** The interpreter answers *"what happened, to which right, on what date, with which facts"*: an **Action type code**, the right, the base date and the extracted facts. It does not pick rules. Which rules fire depends on the right's office, filing type, dates and the rule versions in force, and that is the deterministic engine's job (§3), so every deadline stays explainable and reproducible. The user still sees the rule level: the review card runs the engine as a dry run and shows "this records *Non-final rejection mailed 2027-01-10* and will apply rule `US-PAT-OA-NONFINAL` v6, creating the response block with these 4 dates" (§8.5).

**Where it sits**
1. The deterministic path runs first: signal map (§9.0), then asset match (§9.1 step 2). The interpreter runs only on what is left, and it always runs **after** the right is known, because the right's context is its strongest input.
2. **Closed candidate set.** It may only choose Action type codes that the signal map's scope allows for that right's office and filing type (IP module §5.5), or "none of these" (abstain). It cannot invent a code.
3. **The engine supplies the prior.** The right's open blocks and its "possible next steps" from the projected timeline (§8.8) tell the interpreter what is expected: a US application awaiting examination makes a first office action likely; a registered trademark in its renewal window makes a renewal certificate likely. A candidate that is **not** an expected next step can still be chosen, but the item is forced to red with "unexpected for this right's stage".
4. **Facts and evidence.** It extracts the base date and the facts the Action type declares (§9.0 "facts to extract"), through the extraction engine chosen in D-DK-17. Every classification and every fact carries a **quoted span** from the document, and a deterministic check confirms each quote exists in the source. A fact without a verified quote is treated as missing.
5. **Deterministic checks after the AI**, any of which makes the item red: the Action type is valid for the right's stage; the base date is not after receipt and is plausible; the stated response period matches the engine-computed one (dual-path, §9.1 step 5); the numbers in the document match the right; the same Action is not already recorded from a feed (dedupe, §9.0).

**Thresholds and human review** `[Judgment]`

| Interpreter result | Gate | What the user does |
|---|---|---|
| Confidence ≥ the Action type's **high threshold**, and every check passes | **Yellow**, with the candidate pre-selected | One click to confirm on the review card (source, quoted evidence, facts, the Tasks it will create), or correct |
| Confidence between the low and high thresholds | **Red**, with the top 3 candidates and their evidence | Choose one, or classify manually |
| Below the low threshold, or abstained | **Red**, manual classification | Classify manually; the item is never dismissed silently |

- **Confidence is calibrated, not taken at face value.** Thresholds are set **per Action type** from measured precision on the labelled corpus and on confirmed production items, starting conservative (e.g. the high threshold is the score at which measured precision is ≥ 99%). A model or prompt change re-runs the calibration before release (§10.2).
- **R1: an AI-only result is never green.** Every AI interpretation is confirmed by a person. A later option (D-DK-30) lets an administrator enable auto-accept for a **specific Action type** only when its measured precision is at or above a high bar over a minimum sample (e.g. ≥ 99.5% over ≥ 500 confirmed items), an independent deterministic source agrees (a feed or register record), and the Action type cannot close, abandon or waive anything. Until then the interpreter saves typing and reading, not review.
- **Misses matter more than noise.** A wrong Action creates wrong dates, which the review card shows before anything is written; a missed notice loses a deadline. So an item the interpreter cannot place is never dropped: it stays in the red queue with an owner, and the reconciliation sweep (§9.3) checks the register for events the docket does not have.

**Learning loop, with people in charge**
- Every confirmation and correction is stored as a labelled example (Action type, facts, evidence, confirmer), and feeds the calibration and the corpus. Like the email engine's affinity learning (`AffinityConfirmationRecorder`), it **learns from human confirmations only**, never from its own accepted results, so it cannot reinforce its own mistakes `[Code]`.
- When a corrected item contains a code, form number or standard title the map lacks, the interpreter proposes a **new signal-map entry** for the content team. It is never added automatically (§9.0 step 3). Over time the deterministic share grows and the AI residue shrinks; that trend is part of the coverage KPI.

**Measured per office, channel and Action type:** precision at the high threshold, share of items proposed yellow, abstention rate, confirmed-without-change rate, corrections by kind, and time from receipt to confirmed Tasks. A drop in confirmed-without-change rate is an alert (model drift, a new letter format).

**Provenance on every Action it proposes:** channel, "AI interpreter" with the Action and model versions, the confidence, the candidates shown, the quoted evidence, and who confirmed or corrected it. The same shape as a signal-map recognition, so reporting treats both alike.

**Build on what exists, not a new AI stack** `[Code]`:
- A catalog JPS Action (e.g. `DOCKET-INTERPRET`) run through a PublicContracts facade, the same way `ICommunicationTriageAi` runs `TRIAGE-EMAIL` through the Linear AI Consumer primitives and consumer routing, with the prompt, schema and model tier in Action / Binding rows (ADR-013, ADR-039 / ADR-043).
- Per-type confidence thresholds follow the precedent of `IntakePipelineOptions.TriageConfidenceThreshold` (intake classification: below the configured, bounded threshold a request goes to manual triage; `AttachmentClassificationJobHandler`, the earlier precedent, was deleted by consolidation-r1 task 032), but are held per Action type in the signal-map release rather than in app settings.
- In the email path it runs after the association ladder's asset match. It reuses the extraction and the rung-5 classification signal (`AiClassificationRung`) where they exist, so no second full LLM pass is made on the same message. The same facade serves uploaded documents, attachments and associate reports (§9.2).

### 9.1 Email (Communication engine) — the main channel

The existing inbound path is a Graph subscription plus `InboundPollingBackupService` → `IncomingCommunicationJobHandler` → association ladder (13 rungs) `[Code]`. Docketing adds the following, deterministic rungs first:

1. **Office-notice detector.** A deterministic detector in `Engine/Detectors/` that reads the **signal map** (§9.0), keyed on:
   - known office sender domains and e-Office Action formats;
   - document codes and form numbers (e.g. USPTO CTNF, EPO and PCT form numbers);
   - standard title phrases and letter-template fingerprints;
   - application, registration and publication number patterns.
2. **Asset match.** Normalized office number → `IdentifierReverseLookupRung` against `sprk_externalidentifier` → thread continuity → participant correlation → AI last, as a suggestion only.
3. **Classification** into Action type codes through the signal map's precedence (§9.0). Deterministic codes and titles come first; the AI signal interpreter (§9.0a) handles only the residue. Microsoft-Decision-1.1 is benchmarked against the current JPS classifier for that residue `[Research MS Q1]`.
4. **Field extraction** with **Azure Content Understanding** custom analyzers (GA API `2025-11-01`): base/mailing date, stated response period, numbers, affected claims or classes, each with confidence and source grounding.
   - Content Understanding accepts `.eml`/`.msg` but **does not field-extract embedded attachments**, so attachments are split and analysed one by one.
   - The grounding shape for email (spans vs polygons) is verified in Phase 0.
   - Alternative: JPS Actions with strict structured outputs. Phase 0 compares the two on a labeled corpus (D-DK-17).
5. **Dual-path verification.** The response period stated in the notice is compared with the engine-computed period, and the extracted base date with the feed or register date where available. A mismatch makes the item red.
6. **Foreign-associate reports and client instructions** arrive as email but are instructions, not office events. They are routed to request intake (§9.2).

### 9.2 Request intake (`spaarke-intake-pipeline-r1`, merged)

A **docketing harness** (`requestType`: `ip-instruction`, `ip-report`) on the existing harness registry. The pipeline already provides:
- doors: Front Door, Console, intake mailboxes, Copilot MCP;
- a run record per pass, attorney approval through one endpoint, and a Decision Record entry for each approval decision.

The harness turns a client instruction ("abandon in Brazil", "file a continuation") or an associate report ("response filed 2026-12-01") into **candidate Actions or task outcomes** (Completed / Abandoned) for the attorney to approve. After approval the engine evaluates.

Coordinate with intake and with `spaarke-ai-platform-consolidation-r1`, which is extracting the run core as a shared "durable run mode for coded workflows". The rules evaluation run should use that mode rather than a third run implementation (§16).

### 9.3 Structured office feeds and third-party data (REST)

| Source | Use | Trust |
|---|---|---|
| **Authenticated, firm-specific feeds**: EPO **MyEPO API** (Mailbox), USPTO e-Office Action / Patent Center XML, IP Australia B2B | Triggers: the firm's own correspondence, including unpublished cases | Green candidates |
| Public APIs: USPTO Open Data Portal (account required since 18 Jun 2026), TSDR, EPO OPS (INPADOC legal events, EP Register), EUIPO API, JPO, KIPRIS | Reconciliation and status. Published cases only | Reconciliation; yellow at most as a trigger |
| Bulk: UKIPO, CIPO, WIPO collections | Periodic status | Reconciliation |

Source: research §4 `[Research]`.

- **Connectors** implement the `Sprk.Connect` connector contract (`IExternalSystemConnector` + manifest + mapping), so they converge with the Connection Engine. **Connect is design-only today** `[Code]` (D-DK-18).
  - Feed pollers fit ADR-052's Function signals F1 (intake independent of BFF availability) and F3 (one dispatch per schedule).
  - The host decision goes in the Placement Justification once the volume is known. The default is BFF `IScheduledJob` pollers (fewer moving parts) until a feed needs isolation.
- **Credentials**: several sources require bring-your-own-key per tenant (KIPRIS, DPMA, MyEPO, EUIPO "non-transferable"). Keys go in the stamp's Key Vault (ADR-028).
- **API churn is a standing risk.** The USPTO retired PEDS, PatentsView and legacy Assignment in 2025–2026. There is one connector per office, behind an interface, with contract tests.
- **Reconciliation sweep**: compares open items with office status, catches events that never arrived, and raises "may have been missed" items.

### 9.4 Third-party data via MCP

- **No IP office publishes an official MCP server.** Community servers wrap the same public APIs and break when offices retire endpoints. Vendor MCPs (Clarivate IPOne, PatSnap, Minesoft) are research and legal-status enrichment, not docketing triggers `[Research §4.2]`.
- **Rule:** MCP-sourced data never produces a green Action. It may enrich facts or support reconciliation (yellow at most), and every value keeps its source stamp.
- **How we consume them:**
  - through **Azure API Management or Azure AI Gateway** (GA 2026-11-17) in "govern an existing MCP server" mode: tool allow-list, Entra or JWT inbound, outbound credentials held in the gateway, rate limits;
  - or through Foundry's MCP tool with `allowed_tools` and `require_approval` when an agent uses them.
  - Policies apply per server, not per tool, so allow-listing is done by exposing only the approved tools `[Research MS Q6]`.

### 9.5 Manual

The same Action form a clerk uses today. The system never blocks on AI.

---

## 10. AI integration — current best practice applied

**Principle:** the LLM does **perception**, the engine does **judgment** (ontology §4.12). AI produces fact-shaped, confidence-scored, quote-grounded **Observations**; the engine computes. The 2026 evidence:
- Extract-then-compute beat direct LLM answers on legal deadline reasoning, 90.2% vs 61.2% on cases both answered.
- The residual errors were in **choosing the triggering event**, not arithmetic.
- Frontier models fail on nested exceptions, and drift under an unchanged model alias.

Sources: arXiv 2608.15270 and 2607.23386 `[Research §1.1]`.

### 10.1 Where AI is used

| Use | Pattern | Guardrails |
|---|---|---|
| Intake classification residue: the **AI signal interpreter** (§9.0a) | Closed set of Action type codes for the right's scope; deterministic rungs first; the engine's expected next steps as prior | Per-Action-type calibrated thresholds; yellow at best in R1, every result human-confirmed; quoted evidence; abstention is a valid answer |
| Field extraction | Content Understanding with grounding | Every field carries a source span and confidence; low confidence or ungrounded → yellow or red |
| Rule drafting (official and org) | Constrained draft into the closed schema (§10.3) | Draft only; tests + static analysis + preview + human publish |
| Law-change monitoring | Diff of watched sources, LLM classifies the change | Output is a review task, never a rule edit (§10.4) |
| Explanation and Q&A (Copilot, Console) | Agent calls engine tools (§10.5) | Date echo check; read-only tools |
| Email and notice wording | Deterministic templates; AI only drafts for human release | Never auto-send AI text |
| **Date computation, rule evaluation, outcome planning, miss detection** | **Never AI** | — |

### 10.2 Intake AI practices

- **Spend verification where errors happen.** Trigger-event selection and base date are guarded by deterministic rungs, dual-path verification and the yellow gate.
- **Pin model versions** for extraction and classification. Re-run the labeled-corpus eval on every model or analyzer change; drift with an unchanged alias is documented.
- **Abstain, don't guess.** A missing attribute gives "cannot evaluate", never a default.
- **Labeled corpus** of office notices per jurisdiction (synthetic or consented). CI-gated extraction accuracy with a ratchet.

### 10.3 AI rule authoring ("LLM proposes, engine disposes")

Applies to official packs (content staff and counsel) and to org rules (tenant author and approver):

1. **Constrained draft** via strict structured outputs over the closed schema. Every reference (event types, attributes, calendars, anchors) is enum-constrained from the live allow-list.
2. **Passage-level citation with a deterministic quote check** (§7.2).
3. **Independent redundancy**: two drafts from different models or prompts are normalized and structurally diffed. Disagreement goes to the human with both versions.
4. **Tests from the source, not from the draft**: worked examples from the authority text (MPEP, EPO Guidelines, PCT Applicant's Guide) become golden cases that a human confirms.
5. **Static analysis** plus property, metamorphic and mutation tests (§13).
6. **Deterministic back-translation** to controlled English for review.
7. **Impact preview, then human publish.** AI never publishes, and never verifies its own draft.
8. **Abstention**: "cannot formalise: needs attribute X / ambiguous passage Y" is a valid output.

The rule-drafting Action follows the eBilling precedent: `billing-rule-draft` writes Proposed policy versions with an accept/reject review. That review route is reused, not rebuilt `[Code]`.

### 10.4 Law-change monitoring

- A hash-and-diff watch list of official sources:
  - EPO Official Journal;
  - USPTO Federal Register and Official Gazette notices;
  - WIPO PCT Newsletter and Madrid/Hague notices;
  - EUIPO Executive Director decisions;
  - annual closure notices.
- The LLM classifies each diff: calendar / fee / time limit / procedure / none.
- The procedure → policy-version links give the **deterministic** list of dependent rules.
- The output is a **review task with a proposed draft**. Closure calendars are the first target: high frequency, low ambiguity.

### 10.5 The engine as an agent tool

- **Read-only MCP tools** on the existing `/mcp/legal-operations` server (`[McpArea]` classes, found by reflection) `[Code]`:
  - `spaarke_compute_deadlines` (what-if dry run);
  - `spaarke_explain_deadline` (derivation and authority);
  - `spaarke_list_applicable_rules`;
  - `spaarke_simulate_rule_change` (admins).
- **Date echo check**: every date in an agent's answer must appear in a tool result of the same turn. A deterministic post-check rejects any other date. This is the guard against "the verdict contradicts its own working" `[Research §1.4]`.
- **Writes never go through MCP tools.** They go through intake and the executor's gates. The existing `spaarke_create_task` is not a docketing path.

---

## 11. Microsoft platform choices

### 11.1 Service map

| Need | Use | Not | Why |
|---|---|---|---|
| Rule evaluation | **Own pure .NET library** (`Spaarke.Rules`) | Logic Apps Rules Engine; Logic Apps Decision actions; Dataverse business rules; Power Fx functions or low-code plug-ins; Power Automate / Copilot Studio flows | Nothing at Ignite 2026 offers a deterministic, versioned, testable rules or deadline engine. The Rules Engine is BizTalk Rete with XML rulesets and a desktop authoring tool, and runs only in Logic Apps Standard. Decision actions and `Microsoft-Decision-1.1` are model judgements. Plug-ins are ruled out by ADR-002, Power Automate by ADR-001 `[Research MS Q1, Q4]` |
| Deadlines, reminders, miss detection | **Dataverse rows + `IScheduledJob` sweeps + ADR-004 jobs** | One Durable orchestration per family; far-future Service Bus scheduled messages | §11.2 |
| Evaluation and execution | BFF `IJobHandler` | Functions | ADR-052 B2: needs the write path, events capability, Decision Record and ownership; B3: low volume |
| Impact preview and **docket build** (bulk, bounded, resumable) | **Container Apps Job**, outside the BFF (owner, 2026-12-23, D-DK-19). Bursty and heavy, and it would compete with interactive BFF traffic (ADR-052 F2, F4) | — | Not Durable Task: a run is one checkpointed job, as in the onboarding import job. A Durable Task Scheduler resource would still need owner approval |
| Email/document extraction | **Azure Content Understanding** custom analyzers (GA `2025-11-01`; GPT-5.6/6/6.1 analyzer models added at Ignite) | Document Intelligence prebuilt models | High-variation correspondence from ~200 offices; confidence + grounding on all field methods `[Research MS Q5]` |
| Classification, drafting, explanation | **Azure OpenAI through JPS** (existing); benchmark `Microsoft-Decision-1.1` for routing | A second orchestration model | Reuse the playbook system and the `PublicContracts` facade |
| Agent workflows | **Not in R1** | Agent Framework workflows (Durable Extension GA 2026-11-17); Foundry workflows (preview) | The intake pipeline is linear with one human gate; it would be a second orchestration model beside JPS and needs its own host. Revisit for multi-day conversational clarification |
| Third-party MCP | **API Management or Azure AI Gateway** governing approved MCP servers; Foundry MCP tool with `allowed_tools` | Community MCP servers in the deadline path | §9.4 |
| Exposing the engine | **Tools on the existing BFF MCP server** | Functions MCP hosting; APIM REST-to-MCP | One server, existing auth and idempotency |
| Feed connectors | Connect contract; BFF `IScheduledJob` pollers first; Functions (Flex) when an F1/F3 signal is material | WebJobs (ADR-052) | Fewer moving parts first |

### 11.2 Why deadlines are data, not Durable timers (written reason for ADR-052)

ADR-052 permits Durable Task for long-running orchestration and asks for a written reason when a hand-rolled Service Bus + state machine is chosen instead. The reason `[Research MS Q2, Q7]`:

| Concern | Orchestration per deadline family | Rows + sweep |
|---|---|---|
| System of record | Two copies (Dataverse + orchestration state) that can drift | One copy |
| Date moved, rule changed, calendar entry added late | Raise an event to every affected instance | Update rows; the sweep reads current state |
| Code versioning | Annuity and renewal families live for **years**. Orchestration versioning requires old code paths to stay until no instance of that version runs, so they can never be removed | Not applicable |
| Impact preview | Must not touch live instances, so it needs a separate path anyway | Re-run the pure function |
| Audit | Instance history is purged 30–90 days after completion; sleeping instances persist | Rows persist |
| Cost per stamp | A scheduler and task hub per customer stamp (ADR-052) | Existing BFF, Service Bus, Dataverse |

Far-future Service Bus scheduled messages are also rejected. Cancelling one needs its stored sequence number, and Microsoft documents an activate/cancel race.

The **timers are data, re-derivable from the system of record at any moment**, so the sweep design is simpler and safer. Durable Task stays the right tool for **bounded** fan-out: impact preview and docket build at portfolio scale (§8.4), if the volume test says the BFF can't carry them.

### 11.3 Ignite 2026 notes that matter

- **Durable Task Scheduler**: customer-managed keys (Dedicated only) and private endpoints GA; disaster recovery and task queues in preview. Prices not obtained (the pricing page masked figures).
- **Azure AI Gateway** is a standalone GA service.
- **`Microsoft-Decision-1.1`** is GA in Foundry and positioned for routing and classification.
- **Business Applications in Work IQ** is GA: business skills, Dataverse Ask API, Work IQ MCP. Worth tracking for exposing docket state to Copilot, but not a rules capability.
- **Not mentioned at Ignite**: no Dataverse rules or process features; no Rules Engine updates.

---

## 12. Seed content: the existing global IP rule set

From `notes/legacy-ip-rules-inventory.md` `[Code]`:

| Item | Finding |
|---|---|
| Volume | 3,415 rules (998 Action, 2,417 Task), 5,699 conditions, 9,485 outcomes |
| Coverage | 327 jurisdictions, 13 treaty groups. US 794 rules, EPO 419, WIPO 374 |
| IP types | Patent 1,923, Design 900, Trademark 811, Utility Model 282 |
| Shape | Trigger conditions with boolean `ConditionFormat`; base / due / final-due offsets; Extendable flag; 5 outcome types defined (New Action, New Task, Update Task, Close Task, Update IPRight), of which **Close Task has no rows**; 6 stages |
| Not usable as-is | No usable evaluator (a Salesforce app evaluated it; Helios's in-house `Hipc.DocketEngine` has wrong comparison operators, §12.2); offsets held completely in `tblOutcomes` (2,200 dated-task rules), with `CalcCode` a hand-typed mirror the legacy app never parsed (caret order `days^months^years`; conflicts on 40 numbers and 9 units; empty on 1,058 rules that need no offset or have it in the outcome rows); months and days only; `Start`/`Stop` not a usable effective range (equal on 3,071 rules); comma-list IDs without foreign keys; 1,008 free-text outcome values; 17 duplicate combinations |
| Authority | Free-text `Reference` on 2,710 rules (link on 233); 445 rules have neither reference nor notes |
| Recency | 790 rules edited in 2025, 416 in 2024; last edit 2025-07-31 |
| Testing | `LastDataTested` set on 21 rules; "Released" on 18 |

**Plan** `[Judgment]`:

1. **Migration tool** (Phase 0 spike, then Phase 1). Build offsets, base fields and units from `tblOutcomes`, the only complete source, and parse `CalcCode` **only as a cross-check**, reporting every disagreement (legacy review R1). Then **assemble** (R2): group tier, extension, miss and closing rules into one family by the subject chain (111 US tier rules fold into 32 families; ambiguous and dangling references go to a review list), pair first-cycle and recurrence rules, and emit **three kinds of artifact**: signal-map entries (602 legacy rules), Action / Task type catalog entries (323), and rules. Translate into the new schema, and map the taxonomy: IP types; the 32 sub-types onto IP module **filing-type codes** (Helios's 23 subtypes were synced nightly from this same rule set, so both lists are one vocabulary at different dates and go through the one IP derivation table, IP review R-26); the 13 treaty groups onto **office treaty flags**; stages; countries. Output: draft rule JSON files in the content repo, each flagged with its migration confidence and every gap ("no offset", "free-text outcome", "no source").
2. **Treat migrated rules as drafts, never as verified.**
   - Each still needs a structured source citation with a quote (§7.2), golden tests, and counsel verification.
   - The 267 rules listed for ≥ 100 jurisdictions are **generic defaults, not treaty rules** (123 catalog entries, 108 stated-period response deadlines). They become office-independent catalog entries and parameterised rules. Treaty periods come from paired country-list rules (PCT 30 / 31, Madrid 12 / 18, Hague 6 / 12) and become **per-office parameters**; the 733 `tblTreatyGroup` links seed office treaty flags (legacy review R14).
3. **Order** (D-DK-07, decided 2026-12-07):
   - **First: the United States** (patents, trademarks, designs), with the treaty routes US filings depend on (Paris priority, PCT national stage into the US, Madrid and Hague designations of the US).
   - **Then the top 10 filing jurisdictions**, including DE and FR. Working list, to be confirmed against WIPO filing statistics and the design partners' portfolios: EP (EPO, including Unitary Patent), CN, JP, KR, DE, FR, GB, IN, CA, AU, with the treaty layers EUIPO, PCT/WIPO, Madrid and Hague.
   - **Long tail**: AI-assisted drafting from the migrated rules plus sources, at a lower-assurance tier labelled in the UI.
4. **Snapshots are not an oracle** (legacy review R15). The snapshot tables hold rule **definitions** only, and only 2020-10-02 is complete. They serve as change history (280 rules changed offsets since then; these seed the version-boundary tests) and as a migration regression test. A differential oracle needs **historical dockets**, which the owner or a design partner must supply (spec U-13); until then the acceptance bar rests on official worked examples.
5. **Rights: confirmed** (D-DK-01, owner 2026-12-07). Spaarke has the rights to a rule set made of a **SQL database and an Excel report** that hold the Actions and Tasks, and may ship it in the product to customers.
   - The 3,415 count above comes from the SQL database: the `IPRulesEngine-2026-1-1-15-49.bacpac` export, table `tblRuleDefination`, decoded in Phase 0 inventory work.
   - The Excel report has not been located yet. The owner supplies it; the migration compares its rows with the database (counts per jurisdiction and IP type) so the two sources agree before migration starts.
   - OEM licensing from Anaqua, CPI or Clarivate is now only an option for the long tail, not a dependency.
   - **The owner also holds the rights to the earlier Helios/HIPC platform files** (`C:\code_files\helios ip platform`, confirmed 2026-12-07). Three of its data sets feed this engine, each treated like the migrated rules: a draft, verified before it is shipped (inventory: `spaarke-ip-module-r1/notes/helios-ip-record-structure-inventory.md`):
     - **`hip_country`** holds annuity rules as columns for **269 jurisdictions, 75 with a complete patent annuity rule, last modified 2022**: first annuity date, first pay date, recurrence, grace, accumulated annuities, end-of-month handling and base-date field. It has **no trademark, design or utility-model renewal columns**. It is the seed and cross-check for patent annuity `CycleSchedule` rules; trademark and design renewal drafts come from the **512 legacy renewal rules** instead (Helios review R2).
     - **`hip_holiday` is not a calendar seed** (Helios review R1): it holds 452 holiday names and one flag, with no date, year or country; Helios took dates from Nager.Date at run time. Office calendars are built from office publications only (§6.4).
     - **IDE field mappings** (`hip_crmidefieldmapping`) record the facts the old docket engine received per IP type: 33 for patents, 33 for designs, 20 for trademarks. They are a completeness check for the fact contract (§5.3).
6. **Catch-up review for staleness.** The content was last edited on 2025-07-31, so it is 12–18 months behind the law. Before a jurisdiction is marked verified, its rules get a **law-change catch-up** for the period since the last edit, using the same process as law-change monitoring (§10.4): official gazettes, rule and fee notices, and practice changes. Known examples in the period include the EU design reform's second phase (1 Jul 2026, §6.6) and USPTO fee and practice changes `[Counsel]`. Each change found becomes a new rule version with its source and a golden case.

### 12.1 Legacy rule-set review (Fable, 2026-12)

Full report: `notes/review-legacy-rules-2026-12.md` (all 3,415 rules classified, 178 sampled, about 75 read by hand; percentages are ± a few points). It corrects §12 above and adds these changes; the R-numbers are the report's:

- **US pack size (R16).** About 771 legacy US rules become roughly 175–190 rules plus about 400 signal entries: 59% convert automatically, 39% need a reviewed transformation, 1% need a schema change; 342 have no reference text. **Not in the legacy set at all, so authored new:** US patent maintenance fees, trademark window opening dates, entity-size tiers, block-related tasks, and every `roll` and base-date rule. No roll, calendar or notification logic exists anywhere in the data.
- **27% are not rules (R2).** 925 rules are signal-map entries (602) or Action-type catalog entries (323).
- **Milestone Actions (R5, §5.3, §8.8).** 684 rules anchor on asset dates that arrive after creation (issue, allowance, publication, local filing). A catalog of milestone Action types (published, allowed, granted / registered, national phase entered, regulatory approval) records them; milestone date fields are written only by recording those Actions; a change to an anchor date re-evaluates the rules anchored on it as a recalculation. Static check: every asset-date anchor has a milestone Action. Asked of the IP module: who raises them (BFF on record change, or engine `FieldDerivation`).
- **Schema v1 operators (R6, §6.1).** 194 rules (5.7%) cannot be expressed today. Add, or reserve in schema v1 so they do not force a major version: a signed `plus` (or `minus`) and `roll: backward`; `shiftDays(n)` (day before); an anchor that takes the **first non-empty of an ordered field list** (474 legacy outcomes, e.g. priority else filing; this generalises `priorityElseFiling`, Helios review R5); `plusBusinessDays(n, calendarId)`; `nextFixedDate(month, day)`; a typed Action fact `statedPeriod` for `plus`; anchor kind `actionFactDate(name)`. The first, second and fifth are decided in Phase 0; the rest may ship later.
- **`CycleSchedule` (R7, §6.5; merged with the Helios review's 14 parameters, §12.2).** Add `firstPeriod` distinct from `period`, an optional instalment table, `until` (asset date or cycle count), a per-period `appliesWhenCycleDate` range, and the rule that the **current period is computable from the asset anchor as of a date**, with no completion history, so the docket build and mid-life imports get the right next period.
- **`FieldDerivation` (R8).** A derivation may set a date formula (expiry = filing + N), not only a code. Proposed answer to the fact contract's OQ-3: the engine writes `dates.expiry` and a new maximum-term date through the BFF.
- **`RightDateReached(fact)` (R9, §8.3).** A system Action from the same sweep as `TaskMissed`, for a closed list of asset dates (expiry → stage, redemption and restoration periods).
- **Nulls (R10).** Tests declare null handling (`isNull`; `notIn … matchesNull`), and the fact contract distinguishes "does not apply" from "unknown"; "cannot evaluate" fires only for unknown. 212 legacy "not equal" tests must fire on empty facts.
- **Governing date per rule (R11, §7.1).** The Action date for prosecution rules; an asset date (filing or registration) for the 137 regime rules; the cycle date for 20 recurrence rules.
- **Static checks from legacy defects (R18, §13.3).** Final due before due; outcome rows that name a task label the rule does not create; a condition format that omits a condition; tiers computed from a sibling's due date; two active rules with the same trigger, label and overlapping scope.
- **No legacy seed (R19, R20).** `Watch` (candidates: tasks named "End of …" and "Look for …"), `Notice`, `CreateFamilyMembers`, `UpdateRecordFamily`, `CreateRecord`, `Notify`, `Email`. PCT national phase exists only as deadline tasks.
- **Fact contract asks (R17, to `spaarke-ip-module-r1`, sent 2026-12-07).** National-phase entry (local filing) date; allowance date or anchoring on the Action; maximum-term date; SPC / PTE eligibility and regulatory approval date; applicant residency (code); a named derived function `priorityElseFiling`. Scope decisions for contentious proceedings (55 rules) and domain names (59 rules) go to the owner (spec U-14).
- **Phase 0 migration spike** follows the report's 12-step plan (§4 there): freeze the input, normalise from `tblOutcomes`, classify, extract vocabulary, assemble five US blocks and one cycle, the US signal map, an EP / PCT slice, the gap decisions, the coverage report, the 2020-10-02 regression, and the Excel reconciliation when supplied.

### 12.2 Helios docketing review (Fable, 2026-12)

Full report: `notes/review-helios-docketing-2026-12.md`. Findings that change this design (the R-numbers are the report's; where it overlaps the legacy review, the two agree and §12.1 holds the merged change):

- **Helios had its own evaluator** (`Hipc.DocketEngine`) over the same rule tables, but its comparison operators are wrong in at least five places and it swallowed errors. **Its output is not an oracle** and is never replayed as expected results (R18). Use its fixtures for inputs and task names only.
- **No roll, no time zone, no month-end rule** in Helios deadlines (only `AddDays` / `AddMonths`); roll existed only in the annuity schedule, and "today" was UTC or server time. The cutover diff will therefore show a systematic "date differs" class, plus one-day differences near midnight for non-UTC offices (R16).
- **Tasks never recorded their rule** (`hip_rulenumber` written as "0"; version = request date). Migrated Tasks carry **origin = legacy and no rule stamp**, and are never shown as rule-derived (R9).
- **Misses were rules** (107 "Due Date < Today", 109 "Execute Daily"), and the nightly sweep was commented out. Legacy "today" conditions (119) and daily rules convert to the miss sweep or to `Watch`, never to rule conditions; migrated dockets contain past-due, unmarked open tasks (R7).
- **Chaining is real**: 284 task-triggered rules; 255 task definitions dated from another task's base (124), due (120) or completion date (11). Due and final due share one base in all 2,074 pairs, which supports "every tier from the same anchor". About 10–15% of rules (186 cross-task, 284 task-triggered, 119 "today") carry the conversion work; 2,262 rules are mechanical.
- **Annuities: the whole schedule, computed on read** (R6). Helios moved from next-on-payment to whole-schedule-up-front because clients forecast fees and future terms carry instructions ("Do Not Pay", service start, inheritance from EP or WO). Here `CycleSchedule` exposes the **full projected series** as a computed, read-only list and materializes only the next cycle as a Task; each cycle is computed from the **unrolled** date of the previous one; a cycle that is historical at build time does not block the next. Its parameters (report §5.4): base-date field (first non-empty, minus one day, fixed month / day variants), first instance offset, first term number, recurrence, stop (count or maximum-term date), grace (and whether grace is a second tier), window-open offset, end-of-month flag, roll calendar keeping the unrolled date, start condition by stage, accumulated-at-grant mode, blocks of terms, fee-dependence flags (label only; fees out of scope), and inheritance from a parent office with "paid by another channel" before a service start date. US maintenance fees (42 months, then 48-month steps, count 3) fit these.
  - **Renewal instructions (IP module R-07, adopted 2026-12-08; fact contract 1.2.0 §1.12, §2.4).** A standing instruction (Pay automatically / Ask each time / Do not renew / Paid by another channel, with an optional "from period N" and service start date) on the family, overridable per right, resolved right → procedural parent → family → Ask each time. The engine reads it per projected period. Facts read: `renewalInstruction.code` (PAY_AUTO / ASK / DO_NOT_RENEW / PAID_OTHER_CHANNEL), `.source` (RIGHT / PARENT / FAMILY / DEFAULT), `.fromPeriod`, `.serviceStartDate`, `parent.lastPaidPeriod`, `parent.lastPaidOn`. The IP module raises `IpRenewalCompletion` (§2.4): Paid or paid by another channel (by user, instruction or service-start rule) → COMPLETED, and the engine records that period's completion Action, because only that Action creates the next period; Abandoned or a resolved DO_NOT_RENEW → LAPSE_INSTRUCTED, and the engine records the lapse-instructed Action; Not payable, cancelled and on hold raise nothing. Idempotency `{renewalId}:{outcomeKind}`. A completion Action already recorded from the Task close for the same period is the **same intent**: the completion-Action claim is keyed (right, completion Action type code, period), so a raise after a quick close records nothing new. A period "due with the grant fee" is anchored on the grant-fee Action, not a date. Inherited paid terms use the parent's renewal history from the fact read.
- **Held changes** (R10, §8.2). When recalculation would alter a Task a person has edited or accepted, it writes a **pending change** (old value, new value, source release) for acceptance instead of overwriting; untouched Tasks change directly. This generalises "manual values win".
- **Docket build** (R8, §8.4): a per-firm cut-off date and an auto-accept setting per IP type; diff classes "no roll in legacy" (expected, bulk-acknowledgeable), "duplicate legacy task", "legacy task unaccepted", "legacy status Historical"; past-due items are listed, never dropped; a bulk build path with a stated throughput. Legacy completion dates may be missing (they did not reach the engine on the job path), so expect a large "engine-only" class of follow-ons.
- **Volume** (R15, §15.1): Helios fixtures show 49 tasks and 21 actions for one patent and 100+ tasks from one response; evaluations were serialized per matter. The ≈ 220,000 figure is **open** Tasks; Phase 0 adds a history scenario at 20–50 tasks per asset and M-cases for an event burst on one asset, read-after-write, and `CreateMultiple` against parallel single creates.
- **Rule scoping** (risk 7): legacy rules are scoped by lists of up to 119 countries and treaty groups. A rule's scope is a list of offices (or a treaty flag), never one rule per jurisdiction, so 3,355 rules do not multiply.
- **Intake** (R11, R12): the signal-map seed is the 749 document-triggered rules (788 values), normalised to a code plus a separate title match; free-text titles are among the values. Browser automation and one-time-code sign-in are not intake methods.
- **Hard-coded credentials** exist at six locations in the Helios tree (the report lists locations only). Nothing is copied wholesale from those files.

---

## 13. Testing, static analysis and impact preview

### 13.1 Lifecycle

`Draft → Test → Verified → Scheduled/Published → Retired`.

**Publish is blocked** until all of the following hold:
- sources are present and their quote checks pass;
- static analysis passes;
- the required tests pass;
- an impact preview has been generated and acknowledged.

Official rules are verified by counsel; org rules by the tenant approver (D-DK-09).

### 13.2 Tests

- **Golden set per jurisdiction, before go-live.** The acceptance bar is **100%** on the firm's historical test set (Vision Brief) `[Research §0]`. It is built from:
  - official worked examples, with citations;
  - the **38 edge cases** in research §3.3: month-end, leap years, anchor vs chaining, EPO any-office closures, USPTO late closures, notification fictions, caps that land on closed days, DST and office-local midnight, version boundaries, missing attributes;
  - replayed historical dockets.
- **CI-gated quality ratchet.** Every production correction adds a case.
- **Property and metamorphic tests on every rule** (FsCheck or CsCheck), checking that:
  - output is deterministic and byte-identical;
  - a later base date never gives an earlier due date;
  - roll is idempotent;
  - caps hold;
  - tier N computed directly equals tier N computed with tiers 1..N-1 present;
  - adding a closure changes only dates that land on it;
  - an override never comes later than the official bar;
  - a publish never mutates existing outcomes.
- **Mutation testing of rules.** Shift an offset by one unit; at least one golden case must fail, or coverage is inadequate.
- **Differential testing** against replayed historical dockets (when supplied, spec U-13) and office calculators where they exist. The legacy snapshots hold definitions, not outcomes, so they serve as a migration regression test and a version-boundary seed, not as an oracle (§12 item 4).

### 13.3 Static analysis (publish time)

- **Overlap and gap** under the declared hit policy: rules as boxes in the attribute space.
- **Cycles** across families and outcome-created Actions.
- **Anchor validity**: no dangling references to retired versions.
- **Mandatory-bar guard** for org overrides.
- **Field-write conflicts**: two rules writing the same field under overlapping conditions.
- **Reader isolation**: Docketing policies are never loaded by Signals readers.
- **Codes, not labels; Actions, not statuses**: a rule that refers to a label or subject text, or that reads a Task's status instead of an Action type code, is rejected. A completion Action that a Task type declares must exist in the catalog, and every Task type whose completion is expected to continue a chain (renewals, annuities, maintenance) must declare one (§6.7, §8.8).
- **Reference codes exist**: every filing-type, route, kind, subtype and link-type code a rule names exists in the IP reference-data release the rule is tested against (`spaarke-ip-module-r1` §5.5).

### 13.4 Impact preview (dry-run on the tenant's data)

- **Runs on** a proposed rule version, an official release, a calendar change or a settings toggle. It re-evaluates the tenant's open Actions and families without side effects.
- **Reports:**
  - created / changed (old → new) / superseded / unchanged, by matter and asset;
  - per-type detail, including emails that would fire and to whom;
  - "cannot evaluate" errors;
  - dependent org rules flagged "base changed";
  - a per-line explanation.
- **Official releases** reach each tenant as a **tailored impact report** before they apply. Apply is scheduled or approved per tenant policy (D-DK-13).
- **Apply options**: new Actions only (default), or recalculate selected open items as a **change set**. A change set can be rolled back by compensation; irreversible items are listed up front.
- **Phase 4: shadow mode** (D-DK-11).

---

## 14. Configuration and administrator control

**Principle:** the engine always computes the full family and plan; settings control only what is materialized.

### 14.1 Record integrity: what administrators control (D-DK-25)

Docket data is legal record data, so administrators must control **which rules apply** and **which records the engine may change**, and every change must be traceable to the rule version that made it (owner, 2026-12-07).

| Control | What the administrator sets | Default |
|---|---|---|
| **Release apply** | Whether a new official release applies automatically or waits for approval, always after its tenant impact report (§13.4, D-DK-13) | Approve |
| **Rule applicability** | Enable or disable rules and packs by jurisdiction, IP type, rule type and practice group; exclude individual rule keys; pin a release for a period | Profile defaults (below) |
| **Record scope** | Which records are **engine-managed**: per client, per record type or per record. Examples: a client whose renewals an annuity provider handles has `CycleSchedule` off; a record docketed elsewhere is excluded entirely. Closed records are never evaluated | All active and in-force records of enabled types |
| **Field write control** | For each field the engine can write: Auto, Confirm or Never. Legal-status fields default to Confirm; a field set to Never is only ever suggested | Allow-list per rule type (§8.2) |
| **Manual values win** | A value a person entered is never overwritten by a rule, a feed or a family update without a Confirm showing old and new values (trust order, D-DK-12) | On, cannot be turned off |
| **Recalculation** | Who may approve a recalculation of open items after a rule, calendar or settings change; it always runs as a previewed change set that can be rolled back | Docketing administrator role |

What makes it traceable:
- **Every created or updated record carries its stamps** (§7.3): rule key, rule version, release, content hash, engine and calendar version, run and source Action. A task can always answer "which rule, which version, which release, and why".
- **Settings are versioned too.** Each change to these controls is effective-dated and audited, and the impact preview runs before it is saved: "disabling this rule affects N open tasks on M records".
- **Run records are kept** for every evaluation that wrote anything, so an administrator can list everything one rule version, one release or one recalculation created or changed, and roll back a change set.
- **Reporting by version.** "Show every open task created by `US-PAT-OA-NONFINAL` v6" is a filter on stamp columns, which is how an administrator finds what a corrected rule must recalculate.

### 14.2 Classification, profiles and toggles

**Classification**
- Mandatory (cannot be disabled; may be reduced to a bare docket date with acknowledgement), Recommended, Optional.
- The classification is part of the counsel-verified official pack, never tenant-editable (D-DK-05).

**Profiles**
- Essential / Standard / Comprehensive presets, with per-rule exceptions.

**Scope per right** (IP review R-27)
- Engine scope is settable per right, not only per tenant or profile: e.g. docket US only, EP only, or SPC only for a right whose other offices another firm handles (Helios: Yes-US Only, Yes-EP Only, Yes-SPC Only). Out-of-scope offices produce no Tasks, and the projected timeline shows them as "not docketed here".

**Toggles**
- Effective-dated, audited, apply to new Actions by default.
- Preview before saving: "disabling this deactivates N dependent rules and affects M open items".

---

## 15. Phasing

| Phase | Scope | Gate |
|---|---|---|
| **0 — Inventory and spikes** | (a) Policy-store fit with the ontology owner: rule-type options, scope "Official", record-time columns, reader isolation test. (b) Rule schema v1 + date library + calendars for USPTO/EPO/WIPO; the 38 edge cases as tests. (c) Legacy migration spike on US, EP, PCT: parse coverage and gap report. (d) Fit check of the schema against the 5 `TodoGenerationService` rules. (e) Fact contract agreed with `spaarke-ip-module-r1` (D-DK-16). (f) Content Understanding vs JPS extraction probe on synthetic office notices; grounding shape for `.eml`. (g) Excel report vs database reconciliation, and the US catch-up review plan (D-DK-01, §12). (h) **Volume sizing** by the method in §15.1: decides the docket build and impact preview host (D-DK-19) | Schema accepted by owner + ontology; 38 edge cases green; migration coverage known; volume note with D-DK-19 answered |
| **1 — Official-rule spine** (sellable with no AI) | `Spaarke.Rules` core; Docketing domain on the policy store; content repo + CI + signed releases; executor (CreateEvent, Close/Supersede, UpdateField, Notify, Email-as-draft); Decision Record; stamps and explanation; miss sweep; reminders; configuration profiles; static analysis; **impact preview and tenant-tailored release reports**; manual intake + **auto docketing from the USPTO authenticated feed through the signal map** (§9.0) + reconciliation; **docket build** for onboarding with the old-docket reconciliation diff (§8.4); read-only MCP tools with the date echo check; task blocks with closure groups (§6.2); quick close, bulk close and confirm closes (§8.7); administrator controls (§14.1). **Jurisdictions: the United States**, then the top 10 filing jurisdictions as a Phase 1b (§12, D-DK-07). Guided decisions (§8.7) for PCT national phase and pay/abandon arrive with `CreateFamilyMembers` once the IP module's family records exist | Golden set 100%; counsel-verified US pack with its catch-up review done (§12); preview accurate on a seeded dataset; reconciliation running |
| **2 — Email and request intake** | Auto docketing from email and documents: office-notice detector on the signal map (form numbers, document codes, standard titles) + asset match rungs; signal-map coverage per office for the top-10 jurisdictions; Content Understanding extraction; confirmation queue (three-part review card); dual-path verification; docketing harness in request intake (client instructions, associate reports) | Email Triage gate decisions logged; extraction accuracy on labeled corpus ≥ threshold; no green Action without an exact identifier match |
| **3 — Organization rules** | Additional rules, then alternatives with guards; template authoring; tenant approver separation; base-changed flags; `UpdateRecordFamily`; external email release | Org publish blocked without test, preview and source; override guard verified on Mandatory rules |
| **4 — Authoring, monitoring, expansion** | AI rule-authoring assistant (official and org); law-change monitoring; shadow mode; long-tail jurisdictions from migrated content; third-party MCP enrichment via gateway; second domain (Todo rules or contract obligations); `CalendarEntry` | Per-feature gates |

### 15.1 How Phase 0 sizes volume

Volume decides one thing: **where docket build and impact preview run** (D-DK-19): inside the BFF, in a Durable Task worker, or in a Container Apps Job. It also sets the reminder and staging table design. Phase 0 settles it with a measured test against targets agreed in advance, not with an estimate. **Outcome (2026-12-23): a Container Apps Job, for both** (`notes/volume-sizing.md` §3).

**Step 1 — Fix the targets first (owner, D-DK-21).** The test only decides something if pass and fail are written down before measuring. Proposed starting values, for the owner to correct:

| Target | Proposed |
|---|---|
| Reference customer profiles | Law firms and large corporates hold **many tens of thousands of matters**. Small ~15,000 assets · **Mid ~140,000 (real firm data below)** · Large 300,000+ (to be confirmed), **each split by lifecycle state** |
| Interactive responsiveness (§8.5) | Single Action: confirm → visible tasks ≤ 1 s (preview ≤ 300 ms). Family of up to ~30 members: ≤ 5 s, larger families continue in the background with progress |
| Onboarding: docket build including the reconciliation diff | Mid overnight (≤ 8 h); Large over a weekend (≤ 48 h) |
| Impact preview of a release on a tenant | Mid ≤ 15 min; Large ≤ 1 h |
| Steady state | Miss and reminder sweeps ≤ 5 min per run; an inbound Action becomes tasks in ≤ 1 min |
| Interference guard while a build runs | BFF interactive p95 latency rises ≤ 10%; no 429s on user-facing calls |

**Step 2 — Build the workload model from real shapes.** Volume is profile size × lifecycle mix × multipliers, so measure the multipliers.

Most matters are not generating events. The model splits every profile by lifecycle state, because each state loads the engine very differently:

| State | Typical share `[Open]` | Engine load |
|---|---|---|
| **Active prosecution** (pending applications, oppositions) | Minority | Office actions and responses: most interactive Actions and most email/feed intake |
| **In force** (granted or registered) | Majority | Only `CycleSchedule` renewals, annuities and maintenance windows, plus occasional watch periods. Few events, but they are **all present at onboarding** |
| **Closed** (abandoned, lapsed, expired, transferred out) | Large share for long-standing customers | Nothing after onboarding. Imported for history, never evaluated as live |

This matters most for docket build: closed matters are skipped, and in-force matters need only their next cycle.

**Reference profile: a real mid-sized law firm** (owner data, 2026-12-07):

| | Total | Active | In force | Closed |
|---|---|---|---|---|
| Trademarks | 90,000 | 10,000 (11%) | 50,000 (56%) | 30,000 (33%) |
| Patents | 40,000 | 10,000 (25%) | 20,000 (50%) | 10,000 (25%) |
| Designs | 8,000 | 2,500 (31%) | 2,500 (31%) | 3,000 (38%) |
| **All** | **138,000** | **22,500 (16%)** | **72,500 (53%)** | **43,000 (31%)** |

Consequences:
- **Rescale the profiles.** A mid-sized firm is ~140,000 assets, not 20,000. The proposed profiles become Small ~15,000 · **Mid ~140,000 (this firm)** · Large 300,000+ (to be confirmed).
- **Docket build evaluates ~95,000 assets, not 138,000.** The 43,000 closed matters are imported for history only.
- **Rough build output (multipliers to be measured):**
  - active: 22,500 × ~5 open family items ≈ 110,000 tasks;
  - in force: 72,500 × ~1.5 next-cycle items ≈ 110,000;
  - total **≈ 220,000 tasks**.
- **The history import is the bigger load, and it belongs to the onboarding import project (D-DK-26), not the engine.** All 138,000 assets × ~10 historical Actions ≈ 1.4 million rows, plus the old docket. That project researches and measures Dataverse bulk loading; this project reuses its findings and its bulk write path for the docket build (D-DK-22) and measures only the build.
- **Steady state is modest:**
  - prosecution: 22,500 pending × ~1–2 office events a year ≈ 25,000–45,000 Actions a year;
  - cycles: ~20,000 patent annuities + ~5,000 trademark renewals + ~500 design renewals ≈ 25,000 a year;
  - together roughly **200–300 Actions per working day**, well within the interactive and job paths;
  - sweeps run over **~220,000+ open tasks**.
- **Write-rate sensitivity** (the rate is what M3 measures; these are not measured numbers):

  | Sustained rows/s | 220,000-task build | 1.4M-row history import |
  |---|---|---|
  | 20 | ~3 h | ~19 h |
  | 100 | ~37 min | ~4 h |
  | 300 | ~12 min | ~1.3 h |

  Even at the low rate the build fits overnight; the history import is what needs a weekend at that rate. So the docket build host decision may well land on BFF jobs, and onboarding planning should focus on the import.

Then measure the multipliers:
- **From the legacy rule set (available now):**
  - how many outcomes one trigger creates, per jurisdiction and IP type;
  - how many recurring cycles each asset type carries.
  - This gives the **tasks per Action** and **open items per asset** multipliers.
- **From portfolio shapes:**
  - assets by IP type and jurisdiction;
  - designations per international filing and designs per filing;
  - historical Actions per asset;
  - old-docket rows per asset.

  Sources, in order of preference:
  1. **Counts only** (no content) from design partners or prior Helios/HIPC customers. The owner supplies these.
  2. Public portfolios of real applicants from USPTO ODP and EPO OPS, as a proxy for jurisdiction mix and history depth.
  3. The legacy 2019–2022 snapshot tables.
- **Output:** a small parameterized model giving, per profile, the rows written at build, the rows read, the steady-state Actions per day and the open tasks. The first pass is the reference-firm estimate above (≈ 220,000 tasks for the Mid profile); measurement replaces the multipliers.

**Step 3 — Generate synthetic portfolios from the model.**
- Extend the existing data generator (`C:\code_files\SPAARKE-DATA-CLI`, scenario-based) to emit portfolios per profile with realistic histories.
- Include an **"old docket" with planted discrepancies**: known misses, wrong dates, custom deadlines. The reconciliation diff (§8.4) then has a known answer, which tests its correctness as well as its speed.
- Synthetic data only. No customer data in dev or CI.

**Step 4 — Measure on a dedicated performance environment.** A dev Dataverse environment sized like a customer's, as the BFF's application user; owner approval and capacity needed. Microsoft's limits apply **per user per web server** and environments differ in web-server count, so results are treated as a floor and checked once on a customer-shaped environment.

| # | Measure | How |
|---|---|---|
| M1 | Engine compute: evaluations/s; memory of the compiled index for ~5,000 rules | BenchmarkDotNet on the pure core with the migrated legacy rules |
| M2 | Fact reads: assets + Actions/s | Paged FetchXML / Web API at parallelism 1–16 |
| M3 | Write throughput: rows/min into `sprk_event` | (a) the current single-create path, (b) `ExecuteMultiple` / `$batch`, (c) `CreateMultiple` / `UpsertMultiple`; batch sizes 100–1,000; parallelism 1–32; counting 429s and Retry-After |
| M4 | End-to-end docket build: Small and Mid, Large once or extrapolated from Mid | Including a forced kill and resume mid-run |
| M5 | Interference | Run M4 inside a BFF test instance while a load test drives interactive endpoints on the same application user; measure p95 change and 429s |
| M6 | Sweep queries | Due-date and status queries over 100,000–500,000 events |
| M7 | Impact preview | A release change touching all US patent rules, over the Mid profile |
| M8 | Table type | Elastic vs standard for the reminder delivery log and the import staging table |
| M9 | Interactive latency | Single Action preview and commit, and a 30-member PCT national-entry family (records + field copy + tasks), measured p50/p95 while M4 runs in the background. Also confirms which identity the events write path uses (§8.5) |

**Step 5 — Decide by the thresholds.**

| Result | Decision |
|---|---|
| Build and preview meet their targets **inside the BFF** and interference stays within the guard | BFF chunked jobs on the consolidated run mode: fewest moving parts |
| Targets met only outside the BFF, or interference breaks the guard | A separate host. Use a **Durable Task worker** if the work needs fan-out/fan-in, progress, per-chunk retry and a wait for approval. Use a **Container Apps Job** if one checkpointed batch is enough. Owner approval (ADR-052) |
| Write throughput can't meet the target even with bulk messages and parallelism | Options, in order: phase the build (by jurisdiction or matter group, live as each completes); stage into an elastic table and promote; relax the target. A **second application user for bulk work** would multiply the per-user limits, but it is an identity change and needs security sign-off (ADR-028) |

The deliverable is `notes/volume-sizing.md` with the model, the measurements and the D-DK-19 decision. It goes into the spec's NFRs as tested numbers.

---

## 16. Constraints, placement and coordination

### 16.1 Component justification (root CLAUDE.md §11), first pass

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `Spaarke.Rules` shared library | Signals evaluator (set-based, FetchXML); eBilling's in-memory evaluator (one invoice) | Neither does deadline arithmetic, calendars or outcome plans; per the eBilling first-principles note, the evaluation loop is workload-specific while store, validation seam and outputs are shared. Shared because the content-repo CI and the BFF both run it (§16.4) | No deterministic deadline computation exists anywhere |
| Docketing rule types and domain-conditional required columns (org rules); scope "Official" + release columns on `sprk_ruleset` (manifest) | `sprk_policy` / `sprk_policyversion` / `sprk_ruleset` / `sprk_procedure` | **Extending them**, not adding a store | Org rules have nowhere to live; releases have no applied-at record for bitemporal answers |
| Official release bundle (one file per release) | `sprk_storedfile` | Reuses stored files; the bundle format and signature are new | Thousands of rule rows copied into every environment each quarter (§5.1) |
| Docket build (bulk mode, reconciliation diff, bulk write-path entry) | Intake run record; consolidated run mode; `Spaarke.Dataverse` write path | Extends the run mode with a bulk job type; a validate-then-bulk-write entry point instead of a bypass | Onboarding either floods users with historical tasks and alerts, or the docket is entered by hand |
| Stamp and intake columns on `sprk_event` | `sprk_event` deadline columns + event types | Extending | Outcomes can't show their creator; preview can't find a rule's open items |
| Office calendars (in the release bundle; a tenant table only for firm closures, if needed) | None (no holiday or calendar code) | — | Deadlines roll wrongly on office closures |
| `sprk_policytestcase` (org rules), `sprk_rulesimulation` | eBilling rule review; `sprk_storedfile` for the diff | New tables; the diff reuses stored files | Org rules can't be tested or previewed before publish |
| Evaluation `IJobHandler`, executor | Intake run core (being extracted by consolidation) | Use the consolidated run mode | Actions never become tasks |
| Sweeps (miss, reminder, reconciliation) | `IScheduledJob` host | New jobs on the existing host | Misses are silent; reminders never fire |
| Office-notice detector, asset-match use of external identifiers | Communication engine rungs, `IdentifierReverseLookupRung` | Extending the ladder | Office emails are filed but not docketed |
| Docketing harness | Intake harness registry | New harness on the registry | Instructions and associate reports stay manual |
| Office connectors | Connect design (unbuilt) | Implement the Connect contract | No green trigger source; no reconciliation |
| MCP tools | `/mcp/legal-operations` | New `[McpArea]` tools | Copilot can't explain or compute deadlines |

### 16.2 Hot-path declaration

```xml
<hot-path-declaration>
  <bff-api>YES — Services/Rules (new), evaluation/executor jobs, sweeps, Communication engine detector + rungs, intake docketing harness, Api/Mcp/LegalOperations/Rules, admin endpoints; Spaarke.Dataverse additions; policy-store columns (Services/Signals reader isolation, with ontology-platform-r1)</bff-api>
  <spaarke-ai>YES (Phase 2+) — docket review queue / three-part review card in the Console; rule-explanation panel</spaarke-ai>
  <ci-workflows>YES — rules-core golden/property/mutation test gate; content-repo release pipeline (signed bundles)</ci-workflows>
  <skill-directives>NO</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

### 16.3 Placement Justification (first pass)

- **Interactive evaluation and commit (§8.5): in the BFF request** (B4: tied to a live request; preview ≤ 300 ms target). Family creation over the interactive budget continues as an ADR-004 job.
- **Evaluation, executor, sweeps and MCP tools: in the BFF.**
  - B2: every step uses BFF domain code (write path, events capability, Decision Record, ownership, notifications, communication).
  - B3: low volume.
  - Sweeps are `IScheduledJob` under the distributed lease (one dispatch per schedule).
  - The hand-rolled deadline state has its written reason in §11.2.
- **Rules core: a shared library**, so it runs in the BFF and in content-repo CI without referencing `Sprk.Bff.Api`. Publish-size delta: NodaTime is small. Measure per task (≤ 60 MB ceiling).
- **Docket build and impact preview:** a Container Apps Job outside the BFF, approved by the owner on 2026-12-23 (ADR-052, D-DK-19). The BFF only starts a run and serves its results. It is the rules engine's own job, not an extension of the onboarding import job (owner, 2026-12-23; plan: `notes/rules-job-replan.md`). The job runs the pure `Spaarke.Rules` core and writes only through the bulk write-path entry in `Spaarke.Dataverse`; it never references `Sprk.Bff.Api`.
- **Feed connectors:** BFF pollers first. Functions (Flex, per stamp) when F1/F3 is material, decided with the Connect project (D-DK-18).
- **Content Understanding:** a new Azure resource per stamp (provisioning), owner approval.

### 16.4 ADR tensions (to resolve before the spec)

| ADR / rule | Tension | Proposed path |
|---|---|---|
| ADR-052 | Deadlines and reminders are a hand-rolled state machine, not Durable Task | **C (comply)**, with the written reason in §11.2 |
| Root CLAUDE.md §11 / ADR-052 ("shared logic in `src/server/shared/*`") | A new `src/server/shared/Spaarke.Rules` project. ADR-012 covers frontend packages only, but the reuse-governance review warned against over-promotion of shared packages in general | **C**: justify by the second consumer (content-repo CI, and any later Function host, which may not reference `Sprk.Bff.Api`); otherwise keep it inside the BFF and run content CI against a test host |
| D-27 / D-63 (ontology) | `sprk_finalduedate` is never written by the BFF due-date route; the engine needs the statutory bar | **A**: the rule-created Task path may write it; the user route stays refusing. Ontology owner agrees |
| Policy-store ownership | Tables and `Services/Signals/**` are owned by `spaarke-ontology-platform-r1` | Additive columns and options under their review; a reader-isolation test |
| ADR-002 | Rule invariants (one published version per window, override guard) | **C**: BFF write path owns them; no plugins |
| ADR-002 / write-path architecture (one server-side owner per invariant) | Docket build writes 100,000s of rows with bulk messages, possibly from a host outside the BFF | **A or B**: a validate-then-bulk-write entry point in `Spaarke.Dataverse` that runs the same invariant checks, never a bypass; agree with the write-path owners (D-DK-22) |
| ADR-015 | Unpublished applications (export control, confidentiality) in AI calls and messages | **C**: ids-only messages; no document content in queues; tenant model deployments; no provider retention |
| ADR-001 | Power Platform USPTO connector exists (preview) | **C**: not used |

### 16.5 Dependencies and coordination

| Project | What we need / they need |
|---|---|
| `spaarke-ontology-platform-r1` | Owner of the policy store, Signals readers and terminology (component model §3). Agree on: the Docketing domain, rule types, the "Official" scope, record-time columns, D-27/D-63, new terms ("outcome plan", "deadline family", "watch") |
| `spaarke-intake-pipeline-r1` | Docketing harness on the registry. No change to `Services/Intake/**` before their Phase 1 closes |
| `spaarke-ai-platform-consolidation-r1` | The shared durable run mode for coded workflows (evaluation and preview runs use it) |
| `spaarke-connect-integration-module-r1` | Connector contract for office feeds; host decision |
| Email workspace / communication projects | Detector + rung additions to the Communication engine |
| `spaarkeai-mcp-bff-api-r1/r2` | MCP tool pattern; follow it, don't change the host |
| `customer-provisioning-orchestration-r1` | Per-stamp resources: Content Understanding, Key Vault entries for feed credentials, release bundle delivery |
| New: **customer data onboarding / import project** (cross-domain, D-DK-26) | Extract, transform to Spaarke's schema and bulk-load customer records, with research on loading Dataverse at volume. Hands this project a loaded, validated batch (§8.4); shares the bulk write path in `Spaarke.Dataverse` (D-DK-22) |
| Field Mapping Framework owners (`field-mapping-server-write-path-r1` lineage) | Purpose key on mapping profiles; `CreateFamilyMembers` through `RecordCreationService`; rule-driven use of the update-time push with field ownership (D-DK-23) |
| `SPAARKE-DATA-CLI` | Synthetic portfolio generator for the Phase 0 volume test, with planted old-docket discrepancies (§15.1) |
| `ebilling-r1` | Precedent and shared code for rule drafting and review (`billing-rule-draft`) |
| `smart-todo-r5` | `TodoGenerationService` as the candidate second domain (Phase 4) |
| New: **`spaarke-ip-module-r1`** (branch `work/spaarke-ip-module-r1`) | The IP record model: families, applications and registrations per country, design-level children, annuities and renewals, disclosures and registration requests, relationship types. Supplies the fact contract (§5.3) and the records `CreateFamilyMembers` creates (§8.6). The two designs are kept aligned (D-DK-16) |

---

## 17. Decisions for the owner

Numbering continues v0.2's `D-DK-*`. **Decided** rows record the owner's answer of 2026-12-07. **Bold** open rows are needed before `/design-to-spec`.

| ID | Decision | Answer or recommendation |
|---|---|---|
| D-DK-14 | Rules store | **Decided:** split by content owner (§5.1). The official library ships as signed release bundles with one manifest row per release; organization rules are policy-store rows in the Docketing domain. Rules are versioned, and every event or task created is stamped with its source version |
| D-DK-21 | Volume and responsiveness targets | **Decided:** the proposed sizes and targets are reasonable (Mid ~140k assets with lifecycle mix; onboarding Mid ≤ 8 h, Large ≤ 48 h; single Action ≤ 1 s, family ≤ 5 s). They apply to the **docket build**; record import is measured by the onboarding project (D-DK-26) |
| D-DK-23 | Family creation and field copying | **Decided:** `CreateFamilyMembers` on the Field Mapping Framework with a purpose key; inherited vs local field ownership (§8.6). Agree with the framework's owners |
| D-DK-16 | IP records | **Decided:** separate project **`spaarke-ip-module-r1`**, designed alongside this one and kept aligned (§5.3) |
| D-DK-20 | Official-pack authoring home | **Decided:** content repository (rules-as-code), CI, counsel review, signed releases imported read-only. Org rules in Dataverse |
| D-DK-01 | Rule content source | **Decided:** Spaarke has the rights to ship the existing set (SQL database + Excel report). It is 12–18 months stale, so each jurisdiction gets a catch-up review before verification (§12). Owner supplies the Excel report. The owner also holds the rights to the Helios/HIPC files (annuity rules, holidays, field mappings), which are used as draft seed data (§12) |
| D-DK-07 | Initial jurisdiction set | **Decided:** the **United States** first, then the top 10 filing jurisdictions including DE and FR (working list in §12, to be confirmed) |
| D-DK-24 | Closure modes (§8.7) | **Decided (2026-12-07):** `quick` by default; `confirm` where the completion carries facts the next rules need; `decision` (guided wizard + Decision Record) for PCT national phase, validations, designations, divisionals and continuations, pay/abandon and deferment. Tenants may tighten, never loosen a `decision` member |
| D-DK-27 | When Tasks are created (§8.8) | **Decided (2026-12-07):** Create the computable Tasks on the current path now; show the rest as a projected timeline computed on read (no rows); create branch Tasks only when an Action records the branch. Rules trigger on Action type codes. A completion can start the next rule (e.g. renewal completed → next renewal) through the **completion Action** its Task type declares per outcome; closing by closure group or as not applicable starts nothing; undo retracts. Materialization horizon per profile |
| D-DK-29 | Auto docketing (§9.0) | **Decided (2026-12-07):** One versioned **signal map** from office codes, form numbers, status codes and standard titles to Action type codes, used by every channel; recognition precedence code → form number → title phrase → AI residue; trust tier per entry; unmapped signals feed the content team; rules name only Action type codes |
| D-DK-30 | AI signal interpreter (§9.0a) | **Decided (2026-12-07):** A first-class component for items with no mapped code: maps to an **Action type code** + right + base date + facts (never to a rule; the engine picks rules and the review card shows them); closed candidate set; engine's expected next steps as prior; per-type calibrated thresholds; **R1 never green, always human-confirmed**; later per-Action-type auto-accept only at measured ≥ 99.5% precision with deterministic corroboration and never for close/abandon/waive; learns from human confirmations only; built as a JPS Action behind a PublicContracts facade |
| D-DK-28 | Identity by code (§6.7) | **Decided (2026-12-07):** Rules, triggers, blocks, closure groups and reporting use Action / Task type codes, rule keys and member keys; labels are display-only and firm-renamable; static analysis rejects label references |
| D-DK-25 | Administrator controls (§14.1) | **Decided (2026-12-07):** Release apply, rule applicability, record scope (engine-managed per client / record type / record), per-field Auto / Confirm / Never, manual values win, recalculation approval role |
| D-DK-26 | Customer data import | **Decided (2026-12-07):** A **separate cross-domain onboarding project** owns extract, transform, load and its Dataverse bulk-load research; this project's docket build starts from a loaded, validated batch (§8.4). Created 2026-12-07 as **`spaarke-data-onboarding-r1`** (branch `work/spaarke-data-onboarding-r1`, design v0.1). Its batch contract and shared bulk write path match §8.4 and D-DK-22 |
| D-DK-15 | Outcome ledger | Run record + stamps + Decision Record; a dedicated table only if Phase 0 finds an unmet query |
| D-DK-17 | Extraction engine | **Decided 2026-12-08 (owner): JPS strict structured outputs over Azure OpenAI**, extracting the Action type's own fact list (one call when the signal map decided the type, classify-then-extract otherwise). No Content Understanding in R1. Calibration gate (U-11): confidence = token probability of the chosen code; R1 gate 299 notices at or above 0.999 with zero errors, at least 30 per type, no non-notice above; auto-accept later needs 598 per type with zero errors (`notes/extraction-probe.md`) |
| D-DK-18 | Feed connector host and the Connect dependency | Implement the Connect contract; BFF pollers first |
| D-DK-19 | Host for docket build and impact preview | **Decided (owner, 2026-12-23):** both run in a separate **Container Apps Job**, outside the BFF, so that they cannot slow daily use. The BFF starts runs and shows results. It is the rules engine's **own job**, not an extension of the onboarding import job (owner, 2026-12-23). The sizing figures are provisional and are re-measured on a customer-sized environment before go-live. Reasons, conditions and open items: `notes/volume-sizing.md` §3. Plan, in review: `notes/rules-job-replan.md` |
| D-DK-22 | Bulk write path for docket build | A validate-then-bulk-write entry point in `Spaarke.Dataverse` (same invariants, bulk messages), **built once and shared with the onboarding import project** (D-DK-26); a second application user for bulk work only with security sign-off |
| D-DK-02 | Liability and assurance model | Assurance tiers labelled in the UI (counsel-verified / migrated-draft / org rule) |
| D-DK-08 | Gate defaults | External email: draft only, no tenant auto-send in R1. Legal-status fields: Confirm |
| D-DK-09 | Org-rule roles | Separate author and approver |
| D-DK-10 | Org override of a Mandatory rule | Earlier-or-equal only; later is blocked |
| D-DK-11 | Shadow mode | Phase 4 |
| D-DK-12 | Field-write trust order | After the Phase 0 field inventory |
| D-DK-13 | Release cadence and tenant apply policy | Quarterly + hotfix; tenant chooses auto-apply or approve, always with an impact report |
| D-DK-03 | Feed access per office | MyEPO multi-tenant terms; EUIPO "non-transferable" licence; USPTO ODP account model; per-tenant keys where required |

## 18. Risks

| Risk | Mitigation |
|---|---|
| Content operations are a permanent cost (every incumbent staffs a law team) | Plan staffing and cadence (D-DK-01/13); AI drafting and law-change monitoring reduce, not remove, it |
| Legacy content quality (no usable dates, free-text outcomes, missing sources) | Migrated rules stay drafts until tested and verified; assurance tier shown in the UI |
| Office API churn and access terms | One connector per office, contract tests, reconciliation; BYO credentials |
| Trigger-event misclassification (where AI errors concentrate) | Deterministic rungs first, dual-path verification, yellow gate, labeled-corpus ratchet, pinned models |
| Onboarding storm: imported history fires as live tasks, emails and miss alerts | Docket build mode (§8.4): triggers suppressed for the import batch, as-of-cutover evaluation, outbound effects off, past-due list instead of misses, reconciliation diff before apply |
| Dataverse throttling makes onboarding slow or starves interactive use | Bulk messages in parallel with self-throttling; host chosen by measurement against targets (§15.1) |
| Policy-store coupling with Signals and Billing | Reader isolation test; domain-scoped loaders; ontology owner review |
| Liability | Audit trail, four-eyes options, reconciliation and a visible "may have been missed" view are what an excusable-neglect argument needs `[Research §6]` |
| FTO: patents exist on rule-update notification and customisable client rules (v0.2 §14) | FTO review before building those features (not legal advice) |

## 19. Answers to the skeleton's open questions (2026-11-18)

- **OQ-1** (what is a "task"): an `sprk_event` with the Task event type, created by a rule from an Action. `sprk_todo` is a separate outcome (`CreateTodo`) for the Todo domain.
- **OQ-2** (rules as data or code): data. A closed typed JSON schema; rule *types* and derived attributes are code.
- **OQ-3** (trigger model): both. Event-triggered (a confirmed Action) and scheduled (miss, reminder and reconciliation sweeps, cycle materialization).
- **OQ-4** (date calculation from jurisdiction rules): yes, for IP offices in R1. Court rules later, on the same engine.

## Appendix A — Prior art in the codebase (from the skeleton, updated)

| Existing | Where | Relevance |
|---|---|---|
| Ontology policy store + Signals evaluator | `Services/Signals/`, `docs/data-model/sprk_ruleset.md`, `sprk_procedure.md` | The store this design extends; the state-predicate strategy |
| `TodoGenerationService` (5 hard-coded rules, `IScheduledJob`) | `Services/Workspace/TodoGenerationService.cs` | Candidate second domain; fit check in Phase 0 |
| Event-sourced Todo defect | `projects/smart-todo-r5/notes/INBOUND-event-sourced-todo-generation-broken.md` | Behind `EnableEventSourcedGeneration=false`; resolve before moving those rules |
| Deferred "full rule engine" | `projects/x-events-and-workflow-automation-r1/design.md` §7 | Earlier intent; §8 already said AI must not compute compliance-critical dates |
| Intake pipeline (merged) | `Services/Intake/` | Harness registry, run record, approval |
| Communication engine | `Services/Communication/Engine/` | Detectors and rungs for office-notice intake |
| Decision Record | `Services/Signals/DecisionRecordWriter.cs` | Gate-decision record |
| Notification spine | `Services/Notifications/OutboxService.cs` (ADR-047) | `Notify` outcome |
| MCP server | `Api/Mcp/` | Read-only engine tools |
| Legacy global IP rule set; Helios D365 platform | `C:\code_files\spaarke legal rules\`, `IPRulesEngine-*.bacpac`, `helios ip platform\` | Seed content and taxonomy (§12) |
