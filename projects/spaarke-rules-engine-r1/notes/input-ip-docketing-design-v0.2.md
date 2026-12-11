# IP Country Laws & Docketing — Rules Engine and Intake Design

> **Status**: Draft v0.2 — for Claude Code handoff
> **Date**: 2026-11-27
> **Scope**: Patent and Trademark modules — country laws, rule engine, outcomes, docketing, intake (email + data feed), reminders, rule versioning/testing, official and organization rules
> **Evidence tags**: `[Cited]` / `[Judgment]` / `[Open]` / `[VALIDATION NEEDED]`. Unverified components are marked `[PROPOSED: name]`.
> **Basis**: Project docs (EMAIL-TO-DOCUMENT-ARCHITECTURE, Front Door overview, ADR set, doctrine) plus a market scan of IP/court docketing systems and large rule-set systems (Appendix A). **No source inspection yet — Phase 0 inventory is mandatory before any implementation.**

**Change log**
- v0.1 (2026-11-18): initial design — event model, rule families, intake pipeline, configuration, reminders, engine.
- v0.2 (2026-11-27): (1) rule outcomes generalized beyond tasks (§6); (2) rule versioning with version stamped on every outcome (§5); (3) pre-publish testing and impact preview (§8); (4) required reference source per rule (§7); (5) official vs. organization rules, with alternative and additional modes (§4); (6) market-scan changes: bitemporal history, publish-time static analysis, shared/inherited rules with exceptions, rule-change impact in Phase 1, FTO check (§5, §8, §14, App. A).

---

## 1. Purpose and design stance

Traditional docketing = rules + a way to enter/trigger them + an engine that creates tasks. Spaarke's variant: **triggering is driven by data intake (email, data feed, manual)**, rule outcomes are **many kinds of effects, not only tasks**, and AI is used where it is legitimate — interpretation at the edges and rule drafting — never in the deadline arithmetic.

**Governing principles (existing doctrine, applied):**

- **D-F0**: the fact layer (date computation, rule evaluation, status) is deterministic. AI classifies, extracts, prioritizes, and drafts rules for human verification. AI never computes or writes a deadline. `[Cited: architecture-doctrine]`
- **Deterministic-first ladder**: ID/thread/participant correlation before any LLM call. `[Cited]`
- **Read/write safety asymmetry**: every outcome that writes (creates, updates, sends) passes a deterministic gate appropriate to its risk. `[Cited]`
- **Green/yellow/red policy envelope** (Front Door) governs auto-resolve vs. one-click confirm vs. manual. `[Cited]`
- **Template-matching over open synthesis**: most custom rules collapse into parameterized templates; authoring is template match plus variable elicitation, not open workflow composition. `[Cited]`
- **Seam-first**: attach to verified seams (email pipeline, job contract, Dataverse), no parallel infrastructure. `[Cited]`
- **No Power Automate (ADR-001); minimal plugins (ADR-002); Service Bus job contract (ADR-004); Redis-first caching (ADR-009).** `[Cited]`

**Recommendation in one line:** one deterministic rules engine that is a *pure function producing an outcome plan*; a separate executor that applies the plan through gates; AI-assisted intake in front and AI-assisted rule authoring behind; every outcome traceable to a rule version and an authority.

---

## 2. Core data model

### 2.1 `sprk_event` — one table, two classes

| Class | Meaning | Date semantics |
|---|---|---|
| **Action** | A triggering event (office action mailed, filing, grant, registration, notice of loss of rights, opposition window opens) | Has a `base date`; **no due date** |
| **Task** | A deadline-bearing obligation derived from an Action (or from another Task's outcome) | Has a `due date` |

`[PROPOSED]` fields on `sprk_event` (in addition to whatever exists — **verify in Phase 0**, D-DK-06):

- `eventclass` (Action | Task), `eventtype` (lookup to event type catalog), `asset` (lookup to patent/trademark record)
- `basedate` (Action), `duedate` (Task), `status`, `outcome` (see 2.3)
- **Provenance stamp** (see §5.4): `rulekey`, `ruleversion`, `packrelease`, `engineversion`, `evaluatedat`, `effectivedateused`, `sourceevent`, `familyinstance`, `sequence`, `outcomeexecution` (lookup to ledger)
- **Intake provenance** (Actions): `source` (feed | email | manual | system), `sourcedocument`, `confirmationstate`, `extractionconfidence`

**Rule: intake only ever creates Actions.** Tasks and all other outcomes are derived by rules (or added manually with a reason).

### 2.2 Rule and supporting tables `[PROPOSED]`

| Table | Purpose |
|---|---|
| `sprk_ruleset` | A pack: owner (Official \| Organization), tenant (null for Official), jurisdiction, IP type, release label |
| `sprk_rulegroup` | **Deadline Family** — related member rules fired together |
| `sprk_rule` | A rule **version** (stable `rulekey` + `version` number; see §5) |
| `sprk_ruleoutcome` | Child of a rule version: one typed outcome (see §6) |
| `sprk_rulesource` | Child of a rule version: authority reference(s) (see §7) |
| `sprk_ruletestcase` | Child of a rule version: golden test case (see §8) |
| `sprk_rulesimulation` / `sprk_rulesimulationresult` | Impact-preview runs and their per-record diff lines (see §8) |
| `sprk_remindertemplate` / `sprk_eventreminder` | Reminder templates and materialized reminders (see §10) |
| `sprk_orgrulesetting` | Enable/disable and profile settings (see §9) |
| `sprk_outcomeexecution` | **Outcome ledger** — one row per executed (or planned/rejected) outcome (see §6.3) |

`sprk_rule` carries: trigger (Action `eventtype`), conditions (predicate over asset attributes: entity size, filing route, language, etc.), activation and anchor (§3.2), classification (Mandatory | Recommended | Optional), terminal flag, calendar policy, `rulekind` (see §4), `overrides` (rulekey + optional pinned version), lifecycle status, effective range, publish timestamp.

### 2.3 Task outcomes (completion states)

Done/not-done is insufficient. Outcome values on a Task: **Completed, Extended, Waived/N-A, Abandoned, Missed**. These drive family chains (§3.3). (Not to be confused with *rule outcomes* in §6.)

---

## 3. Rule families

### 3.1 Two relationship types — model both explicitly

1. **Tiers** — all dates computable on day one from the same Action base date. Example: US non-final rejection with 3/4/5/6-month dates, where later months are extension windows and the 6-month date is a hard bar. `[VALIDATION NEEDED: fee/extension mechanics]`
2. **Remedies** — exist only because a member failed or was resolved a certain way. Example: EP 2-month deadline missed, then extension/further-processing request. The remedy's anchor may be the missed due date **or a new Action** (e.g., a loss-of-rights notice arriving through intake). `[VALIDATION NEEDED per jurisdiction]`

### 3.2 Activation and anchor (explicit fields on every rule)

| Field | Values |
|---|---|
| **Activation** | on Action · on Missed(member X) · on Outcome(member X, value) |
| **Anchor** | Action base date · prior member's due date · prior member's completion date · a new Action's base date · **an official rule's computed output** (used by org rules, §4) |

### 3.3 Family-instance behavior

- When an Action fires a family, the engine creates a **family instance**; members carry `familyinstance`, `sequence`, and status **Active | Dormant | Superseded**.
- **Create everything computable up front, including the hard bar.** Only genuinely contingent remedies are created on miss/outcome.
- **Completing a member supersedes dormant siblings.** Outcome Extended activates the next tier.
- **UI**: one docket row per family, expandable to tiers.
- Chains must be acyclic; validated at publish time (§8.4).

### 3.4 Miss detection

- A deterministic scheduled sweep (BackgroundService, ADR-004) evaluates open Tasks past due, **in the jurisdiction's local time**, and emits a **system Action** (`TaskMissed`).
- On-miss rules fire from that Action. Resulting outcomes are flagged **red** and routed to the supervising attorney. A miss is never a silent state change.

### 3.5 Shared rules and exceptions (market-scan addition)

- Treaty-level and common rules (e.g., priority periods, PCT-based national phase entry with national variants `[VALIDATION NEEDED]`) are **shared rule objects referenced by national rules**, not copied. A national rule can **inherit and declare an exception** (general rule + exception structure, as in Rules-as-Code practice). This prevents 200 jurisdictions diverging into 200 copies and makes a treaty-level change a single edit with a computed blast radius (§8).
- Reference-not-copy also applies to common outcome templates (e.g., a standard reminder set).

---

## 4. Official rules and organization rules

### 4.1 Two rule sources

| | **Official rules** | **Organization rules** |
|---|---|---|
| Basis | Jurisdiction IP authority law and practice | The organization's own policy, client instructions, or preferences |
| Owner | Spaarke-maintained (or licensed content, D-DK-01) | The tenant |
| Verification | Counsel-verified before publish | Verified by the tenant's own designated approver (D-DK-09); labeled "Organization rule — not verified by Spaarke" |
| Editable by tenant | No (read-only; configurable via settings, §9) | Yes — create, test, publish, retire |
| Reference source | Required (§7) | Required — may be internal policy or client instruction |

### 4.2 Two organization-rule modes

1. **Alternative (override)** — replaces an official rule for a defined scope. The rule declares `overrides: <official rulekey>` (and optionally pins a version).
2. **Additional** — fires alongside official rules. Many "custom" needs are additional rules anchored on an official rule's output, e.g., "internal deadline N days before official X," "notify client on grant," "update field Y when Z is filed."

Both use the same schema, lifecycle, outcomes, sources, and tests as official rules.

### 4.3 Resolution and precedence

For a given Action and asset, the engine resolves in this order:

1. **Matter override** (attorney adjustment, reason required)
2. **Organization alternative rule** (most specific scope wins: matter type → client → jurisdiction → org)
3. **Official rule**
4. **Organization additional rules** run in addition to whichever of 2/3 applies

Rules:

- **Compute always.** The engine still computes the official outcome when it is overridden. The UI shows "shadowed by Org rule X," and divergence is detectable and reportable.
- **Mandatory official rules cannot be removed.** An org alternative to a Mandatory rule may replace the *task* only if its resulting date is **not later** than the official statutory bar; the official bar remains on the docket as a date regardless. If the org rule would produce a later date, publish is blocked (or requires explicit high-risk acknowledgement — D-DK-10).
- **Base-changed flag.** When an official rule that an org rule overrides (or anchors on) gets a new version, the org rule is flagged **"base changed — review"** and the impact preview (§8) includes it. If the org rule pinned a version, the pin is surfaced as a drift warning, not silently honored forever.
- **Conflict detection** at publish time: two org rules matching the same scope with overlapping outputs are rejected or ranked via explicit priority (§8.4).

### 4.4 Authoring organization rules

- **Template-first authoring.** Provide parameterized templates ("N days before/after [official output]," "when [event] occurs, update [field]," "when [event] occurs, notify [role]") with variable elicitation. A conversational builder (Action Engine surface) can drive the same templates. AI may draft a rule from a plain-language request; it is never published without the approver's test and sign-off (§8).
- Org rules appear in the same docket and carry the same version/source stamps as official ones.

---

## 5. Rule versioning

### 5.1 Version model

- Every rule has a stable **`rulekey`** and an integer **`version`** (v1, v2, …). Official packs additionally carry a **release label** (e.g., `2026.Q4`; cadence TBD — incumbents publish quarterly law updates `[Cited: App. A]`).
- **Published versions are immutable.** A change creates a new draft version; a hotfix is a new version, never an edit.
- Each version has: `effective_from`, `effective_to`, `published_at`, `supersedes` (previous version), `publishedby`, lifecycle status (§8.1).
- **Bitemporal handling** (market-scan addition): two time axes — *effective time* (when the rule applies to event dates) and *record time* (when Spaarke knew/published it). The system must be able to answer **"what would the system have said on date X, and what does it say now?"** This matters for retroactive law changes and for reproducing what a client was told.
- **Engine and date-library version** are also versioned and stamped, because a defect in date arithmetic is as consequential as a defect in a rule.

### 5.2 Which version applies

- A new Action is evaluated against the version **effective on the Action's governing date** (default: base date; confirm per rule type, `[VALIDATION NEEDED]`). Existing outcomes are **not** mutated when a new version publishes — they are re-evaluated only through an approved recalculation (§8.5), which produces a diff and a new stamped outcome set; history is retained.

### 5.3 Rule changes at boundaries

- Publishing supports a **scheduled effective date**; changes should normally take effect for new Actions only unless the approver selects recalculation of open items.

### 5.4 Outcome stamping — every outcome shows its creator

Every outcome of any type (task, field update, created record, email, notification) carries and **displays**:

`rulekey · version · pack release · engine version · evaluated-at · effective date used · source Action`

- UI examples: "Created by US-OA-NonFinal-Response **v7** (pack 2026.Q4, eff. 2026-07-01)"; field history lines for rule-written fields show the same stamp; emails show it in headers/metadata.
- Records created or updated by a rule hold a lookup to the `sprk_outcomeexecution` ledger row, which is the single place with the complete stamp, inputs, and before/after values.

---

## 6. Rule outcomes (beyond tasks)

### 6.1 Principle: the engine plans, the executor acts

- The rules engine is a **pure function** `(Action, asset attributes, effective rule versions, org settings) → outcome plan` — a list of typed outcome *intents* with resolved parameters, each stamped (§5.4). It has no side effects.
- A separate **outcome executor** applies a plan through typed ADR-004 jobs, enforcing gates, idempotency, and ledger writes.
- This split is what makes **dry-run impact preview (§8)**, gating, approval, and rollback possible: preview = plan without execute.

### 6.2 Outcome catalog `[PROPOSED]` (closed set; extensible by Spaarke, not by tenants)

| Outcome type | Effect | Default gate | Reversible |
|---|---|---|---|
| **CreateEvent (Task)** | Create deadline task / family member | Auto | Yes (cancel/supersede) |
| **CreateEvent (system Action)** | Internal chaining (e.g., miss, status change) | Auto | Yes |
| **UpdateField** | Write one or more **allowlisted** fields on a record (e.g., asset status, next-action date) | Auto for internal/system fields; **Confirm** for legal-status fields | Yes (before-values stored) |
| **CreateRecord** | Create a related record (e.g., child asset, document placeholder, matter sub-record) | Confirm (initially) | Yes (void) |
| **UpdateRecordFamily** | Update a *set* of related records (e.g., all members of a patent family) | **Confirm with count + record list preview** | Yes |
| **Notify** | In-app, Teams, push, Daily Briefing digest `[VALIDATION NEEDED: push channel]` | Auto | n/a |
| **Email** | Template-based; internal recipients may auto-send; **external recipients default to draft → human release** | Draft/Confirm | No → hence the default |
| **CalendarEntry** | Outlook calendar item | Auto | Yes |
| **OutboundIntegration** (webhook/connector) | Call customer-extensibility endpoint | Confirm (deferred, §13) | Depends |

Notes:
- **Gate classes** are `Auto`, `Confirm` (one-click by a role), `Draft` (artifact created, human releases), `Manual`. The tenant may *tighten* gate defaults (e.g., require confirm on all field updates) but may *loosen* only within limits set by Spaarke (D-DK-08).
- Email bodies are **deterministic templates with merge fields**. Any AI-assisted drafting yields a draft for human release, never an auto-send.
- Outcomes within a rule have an **execution order** and may depend on one another; a failed/rejected outcome does not silently skip the rest — the plan records partial state.

### 6.3 Outcome ledger and safety

`sprk_outcomeexecution` (one row per outcome) stores: plan ID, outcome type, target record(s), resolved parameters, **before/after values**, stamp (§5.4), gate class, gate decision (who/when), status (Planned | Awaiting | Executed | Rejected | Failed | Reversed), idempotency key `(source Action, rulekey, version, outcome id)`, and error context.

- **Field write allowlist**: only fields flagged `rule-writable` in a field registry `[PROPOSED]` can be targeted. Feed-owned or user-owned fields declare precedence; rule-vs-feed-vs-human write conflicts are logged and resolved by declared trust order (D-DK-12). Manual user edits are never silently overwritten by a rule.
- **Bulk safety**: UpdateRecordFamily requires a count and per-record preview; thresholds above N escalate to a higher role.
- **Loop control**: an outcome that creates an Action (or changes a field that triggers a rule) carries lineage; the executor enforces a **max chain depth** and the publish-time analysis (§8.4) rejects statically detectable cycles.
- **Reversal**: reversible outcomes are compensated from ledger before-values; irreversible ones (sent email) are why external email defaults to draft.

---

## 7. Reference sources (authority) for every rule

Every rule version has **at least one** `sprk_rulesource` — required to publish (official and organization rules alike).

`[PROPOSED]` fields:

- `authoritytype` (statute | regulation | treaty/convention | office practice manual or guideline | official notice/gazette | official fee schedule | **internal policy** | **client instruction**)
- `jurisdiction` / issuing authority; `citation` (section/paragraph); `url` or document reference (SPE copy of the source where licensing allows)
- `authorityversion` or effective date of the authority text; `retrievedat`
- `excerpt` (short stored text, so the basis survives link rot)
- `verifiedby` / `verifiedat`
- `supports` (which part of the rule: trigger, offset, extension, exception)

Behavior:

- Every derived outcome's detail view shows the rule's source(s) with a link — "Show me where this came from" is a first-class element, consistent with the UX doctrine. `[Cited: spaarke-ux-strategy-overview]`
- Sources are **versioned with the rule version** (a source can change between versions).
- **Source watching**: when a watched source document or notice changes, dependent rules are flagged for review (feeds law-change monitoring, §11).
- Org rules may cite internal policy or client instructions; the UI labels the authority type so users can tell a statute from a preference.
- AI-drafted rules must carry passage-level citations to the proposed source (§11).

---

## 8. Testing and impact preview before publish

### 8.1 Lifecycle

`Draft → Test → (Verified) → Scheduled/Published → Retired`

- Official rules: Verified by counsel. Org rules: Verified by the tenant approver (D-DK-09).
- **Publish is blocked** until: sources present (§7), static analysis passes (§8.4), required test cases pass (§8.2), and an impact preview has been generated and acknowledged (§8.3).

### 8.2 Test cases (per rule version)

`sprk_ruletestcase`: Action + asset attributes → expected outcome plan (dates, outcome types, field changes, reminders). Official packs carry the jurisdiction **golden set** (CI-gated quality ratchet; every production correction adds a case). Org rules require at least one authored test (template authoring auto-suggests cases).

### 8.3 Impact preview (dry-run against the tenant's real data)

Because the engine is pure (§6.1), the system can run the **proposed version over the tenant's existing Actions, tasks, records, and families without side effects** and produce a diff, scoped to the tenant (tenant isolation applies).

The preview reports:

- **Counts and lists** by matter/asset: outcomes that would be **created, changed (old → new date/field value), superseded/cancelled, unchanged**
- **Per-type detail**: tasks (date moves), **field updates (record, field, old → new)**, records that would be created, **emails/notifications that would fire (and to whom)**
- **Cases that cannot be evaluated** (missing attribute needed by a condition) listed as errors, not guesses
- **Dependent rules affected** (org rules overriding or anchored on the changed official rule — §4.3)
- Per-line **explanation** ("rule R v8, anchored on Action A, offset …")

Use cases:

- **Tenant authors an org rule** → preview before publish.
- **Spaarke publishes a new official version** → each tenant receives a **tailored impact report** ("this update affects 37 open tasks across 12 matters") *before* it applies; apply is scheduled or approved per policy.
- **Hypothetical sandbox**: run a single asset/Action through a draft rule ("what-if") with outcomes marked non-executable.
- **Shadow mode** (optional, later — D-DK-11): run the new version in parallel for a period, comparing shadow vs. live outcomes before cutover.

### 8.4 Publish-time static analysis

Applied to every rule pack and rule version:

- **Overlap/gap analysis** with explicit hit-policy semantics (unique | priority | first | any) in the style of decision tables — for a given trigger + attribute space, exactly one winning rule per output slot, or a declared priority
- **Cycle detection** across families and outcome-triggered Actions
- **Anchor validity** (anchors resolve; no dangling references to retired versions)
- **Mandatory-bar guard** for org overrides (§4.3)
- **Field-write conflict check** (two rules writing the same field under overlapping conditions)

### 8.5 Apply and rollback

- On publish the approver chooses: **new Actions only** (default), or **recalculate selected open items** (diff shown, approved, executed as a **change set**).
- A change set is one ledger group: it can be **rolled back** by compensating reversible outcomes; irreversible items (sent emails) are listed explicitly in the preview so rollback limits are known up front.
- Recalculation never deletes history; it creates new stamped outcomes and supersedes old ones.

---

## 9. Rule configuration (complexity control)

**Principle: the engine always computes the full family and the full plan; settings control only what is materialized.**

- **Classification per rule**: **Mandatory** (statutory bar — cannot be disabled; may be suppressed to a bare docket date with explicit acknowledgement), **Recommended**, **Optional**. Customers toggle Recommended/Optional only. Org rules are always tenant-toggleable (they are theirs), subject to the guards in §4.3.
- **Complexity profiles** — Essential / Standard / Comprehensive presets over classifications, with per-rule exceptions on top.
- **Layering** (replaces the v0.1 three-layer model with the official/org split):
  1. **Official rules** — read-only to tenants
  2. **Organization rules** — alternative or additional (§4)
  3. **Settings** — toggles and profile
  4. **Matter override** — attorney adjustment, reason required, audited
- Toggles are **effective-dated and audited**, apply to new Actions only by default; existing outcomes are not deleted. Offer a recalculation with a diff.
- **Impact preview before saving a toggle** (reuses §8.3): "Disabling this deactivates N dependent rules and affects M open items."
- The Mandatory/Recommended/Optional classification is part of the counsel-verified official pack, never tenant-editable (D-DK-05).

---

## 10. Reminders

- **Template** (on the rule, as part of CreateEvent outcomes): offset duration, unit (calendar | business days), delivery type, recipient role. Resolution: rule default → org overlay → task override.
- **Materialization**: when a Task is created the engine plans `sprk_eventreminder` child records — visible, auditable, deliverable, and **stamped with the creating rule version** (§5.4).
- **Lifecycle**: due date change → reschedule; completion/supersession → cancel.
- **Delivery types**: Outlook calendar, Teams notification, email, in-app via Daily Briefing digest. Delivered as ADR-004 jobs on a BackgroundService scheduler with Redis idempotency keys. No Power Automate.
- **Escalation** is a reminder type (e.g., unassigned/unacknowledged at T-14 → supervising attorney).
- **Floors**: Mandatory rules carry a minimum reminder set that can be added to but not removed.
- **Fatigue control**: route low-urgency reminders to the digest.
- Actions have no due date → no reminders; they get an "action required" triage notification.
- Business-day offsets use the same jurisdiction calendar library as the date engine.

---

## 11. Intake pipeline

```
Channels → Asset match → Event classification → Field extraction → Confirmation gate
        → Action (sprk_event) → Rules engine (outcome plan) → Executor (gated) → Ledger/Docket/Outlook/Teams
```

1. **Channels** — each produces a raw item with provenance:
   - **Structured feeds** (patent/trademark office data and notice feeds): high trust, deterministic mapping. `[VALIDATION NEEDED: per-office access, terms, rate limits — D-DK-03]`
   - **Email** (office notices, foreign associate reports, client instructions): rides the existing email-to-document pipeline and the Email Triage classification ladder — one shared engine, two entry contexts. Dependency: Email Triage Phases A–C. `[Cited: overview]`
   - **Manual**: same Action form a clerk uses today; the system never blocks on AI.
2. **Asset match** — normalized application/registration/publication number → thread continuity → participant correlation → LLM last, suggestion only. Weak match → red queue.
3. **Event classification** — closed per-jurisdiction event taxonomy; rules/regex on official notice codes and titles first; LLM classifies the residue, suggestion only.
4. **Field extraction** — mailing/base date, stated response period, application number, affected claims/classes; every field carries a source citation and confidence.
5. **Confirmation gate (envelope)**: **Green** (structured official feed + exact ID match → Action auto-created, logged); **Yellow** (email-extracted → source + extracted fields + one-click confirm); **Red** (weak match, conflicting dates, unknown event type → manual queue).
6. **Closed dispositions**: every ingested item ends in File / File+Act / Route / Hold / Dismiss. Nothing is silently dropped. `[Cited]`
7. **Reconciliation sweep** (analogous to `EmailPollingBackupService`): periodically compare against official status feeds to catch Events that never arrived.
8. **Dual-path verification**: notice-stated response period vs. engine-computed tier; mismatch → red flag.

*Positioning note (market scan):* AI document intake into docketing is now offered by incumbents; intake alone is not a differentiator. Differentiation lies in dual-path verification, outcome/version/source provenance, impact preview, AI-assisted rule authoring, and the two-sided organization overlay. `[Judgment]`

---

## 12. Rules engine specification

- **Signature**: `(Action, asset attributes, effective rule versions [official + org], org settings) → outcome plan | diff`. Pure, deterministic, side-effect free; persistence and side effects belong to the executor (§6).
- **Runs** as a BFF worker via ADR-004; also exposed as a deterministic tool to Playbooks/Action Engine (deterministic and probabilistic tools as first-class peers). `[Cited: overview]`
- **Rule lookup is indexed** by (jurisdiction, IP type, event type, effective date) — a bounded problem. A general production-system engine (Rete-style) is **not** warranted. `[Judgment]`
- **Date library**: single tested implementation; per-jurisdiction holiday/closure calendars; explicit roll-forward rules; month-end handling documented and tested; versioned (§5.1).
- **Recalculation** (base date corrected, new rule version, settings change) produces a **diff**, never a silent overwrite (§8.5). Rule-change impact and tenant-tailored diff are **Phase 1**, not later.
- **Explainability**: every outcome can render its derivation — rule/version, anchor, offset, calendar adjustment, authority.

---

## 13. Where AI is used (and not)

| Use | Status |
|---|---|
| Event classification residue, field extraction, multilingual email understanding | Suggestion + confirmation gate |
| **Rule authoring assistant**: ingest statutes/rules/gazette notices → draft rules in the schema with passage-level source citations, for **official** (counsel verifies) and **organization** (approver verifies) rules | Draft only; test + impact preview + verification before publish |
| **Law-change monitoring + impact analysis**: watch sources (§7); identify rules and open items affected; propose recalcs | Proposal behind gate |
| Email/notification wording | Template-driven; AI drafts only as human-released drafts |
| Date computation, rule evaluation, outcome planning, miss detection | **Never AI** |

---

## 14. Quality and safety

- **Golden test set** per jurisdiction *before go-live*; CI-gated quality ratchet; every production correction adds a case. `[Cited: eval-harness doctrine]`
- Immutable audit log: intake, confirmations, rule versions applied, outcome ledger, toggles, overrides, recalcs, change sets.
- Idempotency on Action creation (feed record ID / email message ID) and on outcome execution (§6.3), using the existing Redis pattern.
- Telemetry (OpenTelemetry) in the style of the email pipeline: intake by channel/disposition, gate outcomes, dual-path mismatches, misses, outcome executions/failures/reversals, simulation runs, publish blocks.
- **Content operations** are a permanent cost, not a one-time build: every incumbent staffs a law/rules team and publishes periodic updates. Plan staffing and cadence explicitly (D-DK-01, D-DK-02). `[Cited: App. A]`
- **IP/FTO**: patents exist in docketing (rule-update and change-notification methods, customizable client rules with delivery types, ML anomaly detection). Check status and run a freedom-to-operate review before building these features. `[VALIDATION NEEDED]` (not legal advice)

---

## 15. Phasing

**Phase 0 — Inventory (mandatory)**: see §16.

**Phase 1 — Official-rule spine** (sellable with no AI)
Data model; rule schema with **versioning, effective dating, and required sources**; static analysis; engine producing outcome plans; executor with ledger and gates; outcome catalog v1 (CreateEvent, UpdateField, Notify, CalendarEntry, CreateRecord, Email-as-draft); date library; miss sweep; reminders; configuration profiles; **impact preview (dry-run) and tenant-tailored official-update reports**; manual + structured-feed intake; golden set. Scope: US, EP, PCT/WIPO and ~5–8 further jurisdictions by client volume (D-DK-07).
*Gate*: golden set passing; counsel verification of shipped packs; impact preview accurate against a seeded dataset; reconciliation sweep running.

**Phase 2 — Organization rules**
Org **additional** rules first, then **alternative/override** with the §4.3 guards; template-based authoring; tenant approver workflow; base-changed flags; UpdateRecordFamily and external-email release flows.
*Gate*: org-rule publish blocked without test/preview/source; override guard verified against Mandatory rules.

**Phase 3 — Email intake**
Email Triage ladder integration, extraction, confirmation gate, dual-path verification, associate-report handling.
*Gate*: Email Triage Phases A–C; extraction accuracy on a labeled corpus.

**Phase 4 — Authoring and monitoring**
AI rule-authoring assistant (official and org), source watching and law-change impact analysis, shadow mode (D-DK-11), gradual jurisdiction expansion.

**Long tail**: lower-assurance tier — reminders only, foreign associate responsible, labeled explicitly in the UI.

---

## 16. Phase 0 inventory checklist

- [ ] Existing `sprk_event` schema: Action/Task discriminator? Relationship to existing activities/tasks (D-DK-06)
- [ ] Existing IP asset records (patent/trademark) and attributes available to rule conditions
- [ ] Field inventory for the **rule-writable allowlist** and source-of-truth ownership (user vs. feed vs. rule) (D-DK-12)
- [ ] `EmailFilterService`, `EmailToDocumentJobHandler`, Email Triage ladder — reusable seams for Action intake
- [ ] Job contract and `ServiceBusJobProcessor` handler registration pattern for new job types (planner/executor/simulation jobs)
- [ ] Notification/calendar delivery seams (Outlook, Teams, **push**) and Daily Briefing digest hook
- [ ] Email send capability and draft/release pattern (Outlook drafts) for outcome emails
- [ ] Existing audit/ledger patterns (Email Triage immutable audit log) to reuse for the outcome ledger
- [ ] Any existing holiday/calendar utilities
- [ ] Playbook/Action Engine tool registration; Conversational Builder hooks for org-rule authoring
- [ ] Tenant isolation mechanics for simulation runs over tenant data
- [ ] Naming/prefix conventions for new tables

---

## 17. Open decisions

| ID | Decision | Notes |
|---|---|---|
| **D-DK-01** | Build vs. license country-law rule content | Incumbents all staff a rules team; plan cost and cadence. Lean: author core jurisdictions with AI assistance + counsel verification; license the long tail. `[Judgment]` |
| **D-DK-02** | Liability/assurance model for rule accuracy | Who warrants official packs; terms; UI assurance labeling; org-rule disclaimer. `[Open]` |
| **D-DK-03** | Official feed access per office | Terms, rate limits, auth differ. `[VALIDATION NEEDED]` |
| **D-DK-04** | Boundary with Email Triage / Front Door engine | Resolve with Front Door D-02. |
| **D-DK-05** | Owner of Mandatory/Recommended/Optional classification | Proposed: counsel-verified pack only. |
| **D-DK-06** | `sprk_event` discriminator and relation to existing records | Resolve in Phase 0. |
| **D-DK-07** | Initial jurisdiction set | By client filing volume. |
| **D-DK-08** | Outcome risk classes and default gates | Especially: may a tenant enable auto-send of external email? Which field updates are "legal-status" (Confirm)? |
| **D-DK-09** | Who may author, approve, and publish org rules | Roles; separation of author/approver; audit. |
| **D-DK-10** | Org override of a Mandatory official rule | Proposed: earlier-or-equal only; later = blocked or explicit high-risk acknowledgement. |
| **D-DK-11** | Shadow mode in Phase 1 or later | Proposed: Phase 4. |
| **D-DK-12** | Field-write source-of-truth precedence (rule vs. feed vs. human) | Needs Phase 0 field inventory. |
| **D-DK-13** | Release cadence and label scheme for official packs | e.g., quarterly + hotfix; tenant apply policy (auto vs. approve). |

---

## 18. Deferrals (explicitly out of scope for now)

- Fee calculation and payment tracking (annuity/renewal fee engines)
- Outbound instruction letters to foreign associates (workflow, not engine)
- Court/litigation docketing
- Auto-filing with offices
- Tenant authoring of *official* rules
- OutboundIntegration (webhook/connector) outcomes beyond the catalog placeholder
- General-purpose production-rule (Rete-style) engine

---

## 19. Validation items carried forward

- US OA tier/extension mechanics (3/4/5/6-month example) — `[VALIDATION NEEDED]`
- EP missed-deadline remedy anchors (missed due date vs. loss-of-rights notice) — `[VALIDATION NEEDED]`
- Which date governs rule-version selection (Action base date vs. event date vs. filing date) per rule type — `[VALIDATION NEEDED]`
- PCT/national-phase shared-rule structure and national variants — `[VALIDATION NEEDED]`
- Push-notification delivery channel — `[VALIDATION NEEDED]`
- Every jurisdiction's legal content is validated by counsel before pack publish; examples here are structural illustrations, not legal authority.

---

## Appendix A — Market scan (2026-11-26): findings and what they changed

*Basis: vendor pages, patents, academic papers. Proprietary rule schemas are not public; treat as architecture signals. Source quality varies.*

### A.1 IP and legal docketing systems

| Finding | Implication |
|---|---|
| CompuLaw: rule database with date formulas in a date-calculation scripting language; trigger date → dependent dates; **notifies users when a rule change affects already-calculated dates**; in-house attorneys research rule sets | Trigger→dependents is the standard model; recalculation + notification is core (→ §8.3, §12); content team is a permanent cost (→ §14) |
| LawToolBox: moving a trigger date recalculates and overwrites dependents; custom rule sets built per firm | Silent overwrite is a risk we avoid with diffs (§8.5) |
| Anaqua AQX law engine: calculates dates, **creates and closes tasks, updates field values**; quarterly law-file updates by a dedicated law team; Azure AI Document Intelligence for correspondence | Outcomes beyond tasks (§6); update cadence/release labels (§5.1) |
| Clarivate Docket: extracts tasks/actions/deadlines from office and email documents, matches to cases, goes to a review step | Same pattern as our yellow gate (§11) |
| Questel Orbit: enable/disable individual auto-docketed tasks; refresh batch does not delete tasks | Confirms toggle + non-destructive recalculation (§9) |
| NetDocuments USPTO deadlines app: stores statutory basis and source excerpts with each deadline; QC review before finalizing | Confirms required sources and excerpts (§7) |
| Mitratech: reconciles amended court orders and updates dependent tasks | Confirms Action-correction recalculation |
| Patents: customizable client rules subset with action prompts and delivery types; rule-update/change-notification; ML docketing anomalies | FTO review needed (§14) |

### A.2 Large rule-set systems

| Finding | Implication |
|---|---|
| Tax engines (Vertex, Avalara): centrally maintained content by large expert teams; engine separate from source systems; **simulation against real transactions before publishing custom rules**; line-level explanations and audit trails | Impact preview (§8.3); explainability (§12); content staffing (§14) |
| DMN decision tables: formal hit policies (unique, any, priority, first); overlap/completeness analyzable | Publish-time static analysis (§8.4) |
| Commercial rule platforms (e.g., IBM ODM): versioning, approvals, audit trails | Lifecycle and governance (§8.1) |
| Catala / Rules-as-Code: general rules plus explicit exceptions; found a bug in an official implementation; LLM→code generation reaches high syntactic validity but needs verification | Exception structure (§3.5); AI drafts, humans verify (§13) |
| Bitemporal history and effective-dated snapshots (Workday, Fowler); retro runs use the rule in effect for the period; schedule changes at boundaries | Bitemporal versioning (§5.1); scheduled effective dates (§5.3) |
| Insurance claims engines: shared rule objects referenced not copied; dependency maps; rule versions distinct from effective timelines | Shared/inherited rules (§3.5); dependency awareness in impact preview |
| Rete-style production systems suit very large interacting rule sets | Not warranted for our bounded, indexed lookup (§12) |

### A.3 Coverage gaps

No public detail found on Foundation IP, Dennemeyer, or Patrix internals, nor on how any incumbent models chained remedies (the EP extension case). The family/tier design (§3) is validated by logic and by the CompuLaw/Anaqua patterns above, not by a direct competitor comparison.

### A.4 Sources

- CompuLaw rule-update patent: https://patents.justia.com/patent/7580937 · patents list: https://patents.justia.com/assignee/compulaw-llc · Deadlines.com: https://deadlines.com/faqs/how-are-deadlines-calculated/
- LawToolBox FAQ: https://support.practicepanther.com/articles/1188276-court-rules-lawtoolbox-faq
- AQX Law Firm (Anaqua): https://www.legaltechnologyhub.com/vendors/aqx-law-firm-by-anaqua/ · Anaqua law specialist role: https://startup.jobs/ip-law-specialist-anaqua-8801077 · Anaqua on AI docketing: https://aijourn.com/ai-is-transforming-ip-docketing/
- Clarivate Docket: https://clarivate.com/intellectual-property/ip-management-software/docket/
- Questel auto-docketing: https://asset.help.questel.com/en/support/solutions/articles/77000482696-auto-docketing-rules-management
- NetDocuments USPTO deadlines app: https://studio.netdocuments.com/product/uspto-patent-prosecution-deadlines-application
- Mitratech: https://mitratech.com/?p=102551
- US 6859806: https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/6859806
- Vertex: https://www.vertexinc.com/sites/default/files/2025-07/202507-ebook-bridging-the-gaps-v2.pdf · Avalara: https://www.avalara.com/us/en/products/calculations.html
- DMN semantics: https://arxiv.org/pdf/1603.07466 · https://arxiv.org/pdf/1807.11615
- Catala: https://arxiv.org/pdf/2103.03198
- Bitemporal history (Fowler): https://www.martinfowler.com/articles/bitemporal-history.html · Workday effective dating: https://doc.workday.com/admin-guide/en-us/human-capital-management/time-tracking/time-calculations/time-tracking-calculation-concepts/concept--effective-dating-in-time-tracking.html
- Insurance claim rule containers: https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/8706532
