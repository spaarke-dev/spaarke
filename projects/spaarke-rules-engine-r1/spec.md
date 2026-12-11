# Spaarke Rules Engine R1 - AI Implementation Specification

> **Status**: Ready for Implementation
> **Created**: 2026-12-07
> **Source**: design.md (v0.5.2, all before-spec decisions D-DK-01..30 taken by the owner on 2026-12-07)

## Executive Summary

R1 delivers a deterministic, versioned, explainable legal rules engine and applies it first to IP docketing for patents, trademarks and designs, starting with the United States. An Action (an office letter, a filing, a grant, a completed renewal) goes through a pure engine that returns an outcome plan (Tasks with computed deadlines, closures, field updates, notices), and a gated executor applies it, stamping every outcome with the rule version that produced it. R1 covers design Phases 0–2: the engine and its US rule content, onboarding docket build, and **auto docketing** from USPTO public data, email and documents through one signal map and an AI signal interpreter whose results a person confirms. The priority is getting the engine running in dev and demo as soon as possible (owner, 2026-12-07); there is no counsel or customer-release gate in R1.

## Scope

### In Scope

**Phase 0 — spikes and sizing (each produces a note in `notes/` and a decision)**
- Policy-store fit with `spaarke-ontology-platform-r1`: Docketing domain, rule types, scope "Official", record-time columns, domain-conditional required columns, reader isolation test.
- Rule schema v1, date library and calendars (USPTO, EPO, WIPO) with the 38 research edge cases as tests.
- Legacy migration spike on US, EP and PCT rules: parse coverage and gap report.
- Fit check of the schema against the 5 `TodoGenerationService` rules (generality test).
- Fact contract agreed with `spaarke-ip-module-r1` (its §11 / §11.1).
- Extraction probe: Azure Content Understanding vs JPS structured outputs on synthetic office notices (D-DK-17).
- Volume sizing (design §15.1, measures M1–M9) deciding the docket build and impact preview host (D-DK-19).
- Event set vs block-id column for task blocks.

**Phase 1 — official-rule spine**
- `Spaarke.Rules` pure core: schema, validator, static analysis, evaluator, date library, calendars, plan model, explanation renderer.
- Action / Task type catalog with codes, completion outcomes and completion Actions; labels display-only.
- Rule types `DeadlineFamily`, `Watch`, `CycleSchedule`, `FieldDerivation`, `Notice`; task blocks with closure groups.
- Rule content in this repository (`content/docketing/`), CI-tested, built into a content-hashed release bundle; release import into an environment and an in-memory compiled index.
- Legacy migration tool; the **US pack** (patents, trademarks, designs, and the Paris / PCT / Madrid / Hague routes into the US) as migrated drafts with golden tests.
- Executor and outcomes `CreateEvent`, `CloseEvent` / `SupersedeEvent`, `UpdateField` (allow-listed), `CreateRecord`, `CreateFamilyMembers`, `Notify`, `Email` (draft only).
- Interactive path, evaluation job, miss sweep, reminder dispatch sweep, recalculation as a change set, impact preview.
- Closure modes: quick, bulk quick, confirm, and the guided decision for PCT national phase entry and renewal / annuity pay-or-abandon.
- When Tasks are created: category 1 Tasks now, projected timeline computed on read, branch Tasks on an Action, renewals one period at a time.
- Docket build for onboarding batches with the old-docket reconciliation diff.
- Administrator controls, profiles, toggles, classification; stamps and "show me where this came from"; reporting by rule version.
- Auto docketing from **USPTO Open Data Portal and TSDR** through the signal map (yellow: one-click confirm), plus the reconciliation sweep.
- Read-only MCP tools with the date echo check.

**Phase 2 — auto docketing from email and documents**
- Office-notice detector on the signal map in the Communication engine, and asset match through external identifiers.
- Field extraction with grounding (engine chosen by the Phase 0 probe).
- AI signal interpreter (design §9.0a, D-DK-30).
- Dual-path verification.
- Confirmation queue with the three-part review card.
- Docketing harness in request intake (client instructions, associate reports).
- Signal-map coverage for the top-10 jurisdictions' office codes and forms, as content.

### Out of Scope
- **Organization rules** (additional / alternative rules, template authoring, approver separation, base-changed flags), `UpdateRecordFamily` and external email release: design Phase 3, R2.
- **Design Phase 4**: AI rule-authoring assistant, law-change monitoring, shadow mode, long-tail jurisdictions, third-party MCP enrichment, a second domain, `CalendarEntry` (Outlook calendar writes).
- **Counsel verification and the catch-up review as gates.** Content ships as migrated drafts labelled as such; verification is a content workstream before any customer release (owner, 2026-12-07).
- **Cryptographic signing of release bundles.** R1 verifies the content hash only; signing lands before the first customer release (Assumption A2).
- **The firm-authenticated USPTO feed** (Patent Center / e-Office Action) and green (no-review) automatic docketing from any feed: R2.
- **Counsel-verified packs for the top-10 jurisdictions** as an R1 acceptance criterion. The engine and calendars support them; their rule content follows as draft content releases.
- Court and litigation docketing; annuity and renewal **fee** calculation and payment; auto-filing with offices; outbound instruction letters to foreign associates.
- Tenant authoring of official rules; a general production-rule (Rete) engine or expression language; replacing the Signals evaluator.
- **The IP record model** (owned by `spaarke-ip-module-r1`) and **customer record import** (owned by `spaarke-data-onboarding-r1`).
- Dataverse plugins of any kind (ADR-002).

### Affected Areas
- `src/server/shared/Spaarke.Rules/` (new) — pure core: schema model, validator, static analyzer, evaluator, date library + calendars, plan model, explanation renderer. No Dataverse, no HTTP, no clock.
- `tests/unit/Spaarke.Rules.Tests/` (new) — golden, property (FsCheck or CsCheck), metamorphic and mutation tests.
- `content/docketing/` (new) — official rule library as canonical JSON: rules, Action / Task type catalog, signal map, calendars, parameters, golden cases; build script for release bundles.
- `src/server/api/Sprk.Bff.Api/Services/Rules/` (new) — rule store adapter (bundle import, compiled index), evaluation job, executor, sweeps, projected timeline, impact preview, docket build, admin settings.
- `src/server/api/Sprk.Bff.Api/Services/Signals/` — `RuleDomain.cs` (`Docketing`), `DecisionRecordWriter.cs` (docketing decision keys), reader isolation; coordinated with `spaarke-ontology-platform-r1`.
- `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs` — `Docketing` in the second domain list.
- `src/server/api/Sprk.Bff.Api/Services/Events/EventsCapability.cs` — completion records the declared completion Action; closure groups.
- `src/server/api/Sprk.Bff.Api/Services/Communication/Engine/Detectors/` — office-notice detector; `Engine/Rungs/` asset match use.
- `src/server/api/Sprk.Bff.Api/Services/Ai/PublicContracts/` — AI signal interpreter facade + Null-Object.
- `src/server/api/Sprk.Bff.Api/Services/Intake/Harnesses/` — docketing harness.
- `src/server/api/Sprk.Bff.Api/Services/Rules/Connectors/` (new) — USPTO ODP and TSDR pollers shaped to the Connect contract.
- `src/server/api/Sprk.Bff.Api/Api/Rules/` (new) — preview, commit, close, timeline, review-queue, admin and docket-build endpoints.
- `src/server/api/Sprk.Bff.Api/Api/Mcp/LegalOperations/Rules/` (new) — read-only MCP tools.
- `src/server/shared/Spaarke.Dataverse/` — validate-then-bulk-write entry (`CreateMultiple` / `UpsertMultiple`), shared with `spaarke-data-onboarding-r1`.
- `src/server/api/Sprk.Bff.Api/Services/RecordCreation/` + `Services/Dataverse/FieldMapping/` — purpose-keyed mapping profiles for `CreateFamilyMembers`.
- Dataverse solution — `sprk_event` stamp, intake and block columns; `sprk_eventtype_ref` codes and completion outcomes; `sprk_ruleset` release-manifest columns and scope Official; `sprk_rulesimulation`; docketing settings rows; JPS Action and Binding rows for the interpreter.
- `src/solutions/SpaarkeAi/` — docket review queue and three-part review card, right / family timeline, closing UI, PCT national phase decision wizard.
- Code pages (`src/solutions/{Page}/`) — rules browser and docketing administration.
- `.github/workflows/` — rules-core test gate and content bundle build.

## Requirements

### Functional Requirements

**A. Rules core (`Spaarke.Rules`)**

1. **FR-01**: Rule schema v1 — one rule version is one canonical JSON document (sorted keys, normalized periods) with match (trigger Action type code + unary tests over declared typed attributes, each declaring its null handling: `isNull`, `notIn … matchesNull`), per-slot hit policy (`Unique` / `Priority` / `Collect`), a flat ordered date step list over the closed operator set (`anchor`, `plus`, `endOfMonth`, `anniversary`, `earliestOf`, `latestOf`, `window`, `cap`, `roll` (`forward` / `none` / `backward`), `notificationFiction`, `graceAfter`, a signed `plus` or `minus`, `shiftDays`; reserved in v1 for later evaluators: `plusBusinessDays`, `nextFixedDate`, a `statedPeriod` Action fact for `plus`, anchor `actionFactDate`), and typed outcomes with gate classes. An anchor may be the first non-empty of an ordered field list (e.g. priority else filing). Derived attributes are named functions in code; parameters are separate dated data. - Acceptance: the validator rejects free text in executable fields, unknown operators or attributes, chained offsets, loops and nesting deeper than 5 levels; the content hash is identical for semantically identical documents; every tier is computed from the anchor (Nov 30 + 3 months = Feb 28, + 4 months = Mar 30, never Mar 28).
2. **FR-02**: Date library and calendars — NodaTime `LocalDate` in the office's time zone; explicit `roll` (`forward` / `none` / `backward`) per rule; documented month-end handling (EPC R.131(4), PCT R.80.2); EPO notification fiction (document date + 7-day excess extension; 10-day rule for older documents); calendars as cited, bitemporal data inside the release bundle, with EPO's effective calendar the union of its filing offices. Every computed date carries both the computed and the rolled date with the roll reason. - Acceptance: the 38 edge cases of research §3.3 pass, extended with backward offsets, anchor minus one day, the first-non-empty anchor, per-rule end-of-month and next cycle from the unrolled date; a late-added closure changes only the dates that land on it; engine, date-library and calendar versions are stamped on outcomes. Phase 0 confirms NodaTime on .NET 10 (fallback BCL `DateOnly`).
3. **FR-03**: Evaluator — a pure function `(Action, asset facts, compiled index, calendars, as-of) → outcome plan` with a derivation trace per date; each rule declares its governing date (Action date, an asset date such as filing or registration, or the cycle date) and the version applied is the one effective on it; a missing attribute yields "cannot evaluate" naming it, never a default, while a fact that does not apply (e.g. no parent) is a value tests can match, not a missing one. - Acceptance: byte-identical output for identical input; property tests: a later base date never gives an earlier due date, roll is idempotent, caps hold, tier N direct equals tier N with tiers 1..N-1 present; mutation of any offset by one unit fails at least one golden case.
4. **FR-04**: Rule types — `DeadlineFamily` (tiers and remedies; activation on Action / Missed(member) / Outcome(member, value); anchors: Action base date, member due or completion date, new Action, asset date, related asset's date, an official rule's output), `Watch` (expected-by / lapses-on, closes on a confirming Action or on lapse, records which), `CycleSchedule` (renewals, annuities, maintenance windows; the full projected series computed read-only on demand and only the next period materialized as a Task, each computed from the previous period's unrolled date; the parameters of design §12.2 including window-open offset, stop by count or maximum-term date, grace as a second tier, start by stage, accumulated-at-grant, blocks of terms and parent-office inheritance; `firstPeriod`, optional instalment table, `until`, per-period `appliesWhenCycleDate`; the current period computable from the asset anchor as of a date with no completion history), `FieldDerivation` (allow-listed field updates, e.g. stage, including date formulas such as expiry = filing + N), `Notice`. Milestone Action types (published, allowed, granted / registered, national phase entered, regulatory approval) record late-arriving asset dates, and a change to an anchor date re-evaluates the rules anchored on it as a recalculation; a `RightDateReached(fact)` system Action comes from the miss sweep for a closed list of asset dates. - Acceptance: each type has golden cases; `Watch` closes silently with the reason recorded; `CycleSchedule` creates only the next period; a right imported mid-life gets the correct next period; golden cases for US maintenance fees (irregular), EP (end of month, parent inheritance), CN or GB (accumulated) and MX (blocks); editing an anchor date recalculates the dependent open Tasks.
5. **FR-05**: Task blocks — one Action creates a block of members, each its own `sprk_event` stamped with block id, member key and closure group; closure policies `firstCompletes` (siblings close as "Closed by block"), `each`, `closedByAction` (declares its close outcome: Completed with the Action's base date, or Not applicable); closing records the member or Action that closed it; reopening the completing member reopens what it closed, except members whose date has passed, which go to a verify list. - Acceptance: the US non-final rejection block (3/4/5/6-month response tiers + "report to client" + "consider IDS") behaves as in design §6.2: filing the response closes all open response tiers but not "report to client"; a "response filed" Action from the signal map completes all open response tiers with the document date; one Action may complete several blocks; an "extension filed" Action completes the current tier and makes the next tier the working date; undo works as stated.
6. **FR-06**: Identity by code — Action type codes, Task type codes, `ruleKey`, member keys and closure-group codes identify everything; labels are display-only, firm-renamable and translatable; every Task carries Task type code, rule key, member key, block id and closure group. The catalog ships in the release bundle; `sprk_eventtype_ref.sprk_eventtypecode` holds the code. Migration vocabulary to map: 769 legacy Action names, 932 task labels, 5 status values (Extension Filed → Extended; Closed - No Action Required → Not applicable; Historical → Completed, imported). - Acceptance: renaming any label changes no rule and no test result; static analysis rejects a rule that refers to a label or subject text, or to a code missing from the catalog release.
7. **FR-07**: Completion Actions — each Task type declares its completion outcomes (Completed, Extended, Waived, Abandoned, Missed, Not applicable) and, per outcome that continues a chain, the completion Action it records (e.g. `TM.RENEWAL` Completed → `TM.RENEWAL.FILED`; Abandoned → `TM.RENEWAL.LAPSE.INSTRUCTED`). A Task closed by its closure group, by recalculation or as not applicable records no completion Action. Reopening a completed Task retracts its completion Action and cancels the Tasks that Action created through recalculation. - Acceptance: completing a US trademark renewal Task (quick close) creates the next renewal window anchored on the right's updated term-expiry date, not the completion date; closing the same Task as not applicable creates nothing; reopening cancels the next renewal Task; static analysis requires a completion Action on every renewal, annuity and maintenance Task type; an `IpRenewalCompletion` raise (IP fact contract 1.2.0 §2.4) for a period whose completion Action was already recorded from the Task close records nothing new (claim keyed on right, completion Action type code and period), and a COMPLETED raise from PAY_AUTO or the service-start rule creates the next period with no Task close.
8. **FR-08**: Static analysis at build and publish — overlap and gap under declared hit policies; cycles across families and outcome-created Actions; anchor validity; mandatory-bar guard; field-write conflicts; codes-not-labels and Actions-not-statuses; reference codes exist (filing-type, route, kind, subtype, link-type codes against the IP reference-data release); block checks (each member in exactly one closure group, one terminal member per `firstCompletes` group, a block cannot close its own creating Action); every asset-date anchor has a milestone Action; checks for legacy defects (final due before due, outcome naming a label the rule does not create, a condition format omitting a condition, tiers computed from a sibling's due date, two active rules with the same trigger, label and overlapping scope). - Acceptance: one must-fire and one must-not-fire fixture per check in CI.
9. **FR-09**: Explanation — controlled-English rendering of a rule produced by code from the body (never an LLM), and a derivation trace per outcome (anchor, each step, roll with calendar version, authority with quote). - Acceptance: rendering is deterministic and covered by snapshot tests; every created Task can show its trace.

**B. Content, migration and release**

10. **FR-10**: Content library in this repository at `content/docketing/` — canonical JSON rules, the Action / Task type catalog, the signal map, calendars and parameters, golden cases; CI runs the validator, static analysis, golden, property and mutation tests against the same `Spaarke.Rules` build; a build step produces a release bundle (one file + manifest with release label, content hash, effective date). - Acceptance: a PR that breaks a golden case or a static check fails CI; two builds of the same commit produce the same content hash.
11. **FR-11**: Legacy migration tool — reads the legacy SQL rule set (`IPRulesEngine-*.bacpac`, `tblRuleDefination` and related tables), builds offsets, base fields and units from `tblOutcomes` (the only complete source) and parses `CalcCode` (caret `days^months^years`, slash, `^99` and `^<date>` suffixes) only as a cross-check that reports every disagreement; assembles tier, extension, miss and closing rules into families by the subject chain and pairs first-cycle with recurrence rules; emits three artifact kinds (signal-map entries, Action / Task type catalog entries, rules); maps IP types, the 32 sub-types to IP module filing-type codes, the 13 treaty groups to office treaty flags, stages, countries, Action names, labels and document codes to catalog codes and signal-map entries, and writes draft rule JSON with a migration-confidence flag and every gap listed. The 267 rules listed for ≥ 100 jurisdictions are generic defaults and become office-independent catalog entries and parameterised rules; treaty periods (PCT 30 / 31, Madrid 12 / 18, Hague 6 / 12) become per-office parameters. - Acceptance: a coverage report for US, EP and PCT (Phase 0) and then all jurisdictions, counting artifacts by kind and the legacy rules consumed per artifact, with ambiguous and dangling subject references listed; a review list of colliding or unmapped names; when the owner supplies the Excel report, counts per jurisdiction and IP type are reconciled against the database.
12. **FR-12**: US pack — patents, trademarks, designs and the Paris / PCT national stage / Madrid / Hague routes into the US, migrated and corrected into the new schema (about 771 legacy rules → about 180 rules + about 400 signal entries) with golden cases from official worked examples and, when supplied (U-13), replayed historical dockets; patent maintenance fees, trademark window opening dates, entity-size tiers, block-related tasks and every `roll` and base-date rule are authored new, because the legacy set has none; Helios `hip_country` patent annuity data (269 jurisdictions, 75 complete, 2022) used as draft seed and cross-check; trademark and design renewal drafts come from the 512 legacy renewal rules; `hip_holiday` has no dates and is not a calendar seed (calendars come from office publications); Helios engine output is never used as expected results. Every rule carries an **assurance tier** (migrated draft / verified), shown wherever its outcomes appear. - Acceptance: 100% of the US golden set passes; migration regression against the 2020-10-02 snapshot explained; differential test against historical dockets with every difference explained, once supplied; the UI shows "draft - not counsel-verified" on outcomes from draft rules.
13. **FR-13**: Release import and compiled index — import stores the bundle in `sprk_storedfile` and one manifest row in `sprk_ruleset` (domain Docketing, scope Official, release label, content hash, effective date, applied-at); the content hash is verified on import and on load; the rule store adapter compiles one in-memory index per (tenant, release, settings version) keyed by (domain, jurisdiction, IP type, trigger, effective date), rebuilt on change, never querying Dataverse per evaluation; "what would we have said on date X" loads the release applied on X. - Acceptance: a tampered bundle (hash mismatch) is refused with a clear error; index build time and memory for ~5,000 rules are measured (M1); Signals and Billing readers never load Docketing rows (reader isolation test).

**C. Data model**

14. **FR-14**: `sprk_event` columns — provenance (rule key, rule version, release, content hash, engine / calendar version, block id, member key, closure group, family status, source Action, run), intake (source, source document, confirmation state, confidence) and completion outcome. An `sprk_intentkey` alternate key holds the executor's atomic claim (source Action, rule key, version, intent id; completion Actions keyed right + completion Action type code + period). Intake candidates and held field changes are `sprk_event` rows of their own catalog types, not new tables. Rule-created Tasks may write `sprk_finalduedate` (statutory bar); the user due-date route keeps refusing it (ADR tension, Path A). Migrated Tasks carry origin = legacy and no rule stamp and are never shown as rule-derived. - Acceptance: every engine-created event carries all stamps, and an engine write without rule key, rule version, release and content hash fails; the user route still rejects a `sprk_finalduedate` write (existing test kept green).
15. **FR-15**: Policy-store and reference extensions — `Docketing` in both `RuleDomains` lists; scope Official and release columns on `sprk_ruleset`; docketing rule-type options; `sprk_rulesimulation` (summary + stored JSON diff); docketing settings rows (profile, toggles, record scope, field write control) on the procedure-assignment pattern; Action / Task type codes and completion outcomes on `sprk_eventtype_ref`. - Acceptance: schema deployed to dev through the solution; ontology owner sign-off recorded; Provisioning seeders include Docketing.

**D. Execution**

16. **FR-16**: Interactive path — when a user records or confirms an Action, or opens a closing or family dialog, the preview is computed in the BFF request from the in-memory index with no writes; on confirm the plan is written in one batched write and the response returns the created Tasks; plans over the interactive budget commit the confirmed part and continue as a job with progress shown. - Acceptance: preview ≤ 300 ms, single Action confirm-to-visible ≤ 1 s, 30-member family ≤ 5 s (p95, measured M9).
17. **FR-17**: Evaluation job and executor — an `IJobHandler` for queued Actions; the executor applies intents in declared order through gates (Auto / Confirm / Draft / Manual), with an **atomic claim** per intent keyed (source Action, rule key, version, intent id), a field-write allow-list and trust order (manual values win), max chain depth, partial-state recording (a failed intent never silently skips the rest) and compensation for reversible intents; when recalculation would alter a Task a person has edited or accepted, it writes a held (pending) change with old value, new value and source release for acceptance instead of overwriting. - Acceptance: a recalculation over an edited Task produces a held change, not an overwrite; re-delivering a job creates no duplicate; a manual value is never overwritten without a Confirm showing old and new; a failed intent leaves a visible partial plan.
18. **FR-18**: Outcomes in R1 — `CreateEvent` (Task and system Action), `CloseEvent` / `SupersedeEvent`, `UpdateField` (allow-listed; legal-status fields Confirm), `CreateRecord`, `CreateFamilyMembers` (N rights with filing type per office, member key including office + class at single-class offices, parent / links, fields copied through `RecordCreationService` + `CreateTimeFieldMapping` with a purpose key, then each member's own rules; preview of records × fields × tasks; one change set keyed on the IP module's wizard-run key (run id + parent + purpose + office (+ class / design) (+ ordinal)), with its duplicate check), Planned members raising their creating Action only on confirm, `Notify` (outbox, ADR-047), `Email` as draft only. - Acceptance: a 20-country PCT national phase entry creates 20 rights and each one's Tasks in one previewed change set; a retry creates no duplicate country; a member whose filing type is invalid at its office shows "cannot create" in the preview.
19. **FR-19**: Closure modes — `quick` (date, optional note; records the completion Action automatically), **bulk quick** (one validated change set, engine follow-ons on the background path), `confirm` (one dialog capturing the facts the next rules need, recorded as an Action), `decision` (guided wizard on the Decide lane with options, consequences, a preview of records and Tasks, then commit and a Decision Record entry). R1 decision flows: PCT national phase entry and renewal / annuity pay-or-abandon. Completion dates may be backdated, never future-dated; late completions are flagged; a `decision` member cannot be quick-closed; waive / abandon / lapse of a Mandatory member needs at least `confirm`. - Acceptance: bulk-closing 200 Tasks returns in ≤ 5 s and their follow-ons appear through the job path; a bulk selection containing a `decision` member is refused with the reason.
20. **FR-20**: When Tasks are created — category 1 (computable now, on the current path, including the statutory bar and long-lead dates such as PCT 30/31 months) as Tasks now; category 2 (predictable but further ahead) as a **projected timeline computed on read** with no rows; category 3 (branches) listed as "possible next steps" and created only when an Action records the branch; a materialization horizon per profile; a cycle that depends on the previous one is created only by that cycle's completion Action. - Acceptance: a new US utility application shows its category 1 Tasks and a projected timeline that refreshes when facts change, with no stored projected rows; the Mid reference profile builds ≈ 220,000 Tasks (order of magnitude), not ≈ 1.25 million.
21. **FR-21**: Miss sweep — an `IScheduledJob` under the distributed lease finds open Tasks past due in the office's local date and emits a system `TaskMissed` Action; on-miss rules fire; misses are red and routed to the supervising attorney. Legacy "today" conditions and "Execute Daily" rules convert to this sweep or to `Watch`, never to rule conditions. - Acceptance: a Task due "today" in Tokyo is missed at Tokyo midnight, not UTC midnight; one dispatch per schedule.
22. **FR-22**: Reminders — templates on the rule (offset, unit, delivery, recipient role) resolved rule → profile → task override; not materialized as rows; a dispatch sweep computes due reminders from open Tasks in the horizon and delivers them as ADR-004 jobs keyed (task, offset, due date); rows only for overrides and snoozes; low-urgency reminders to the Daily Briefing digest. - Acceptance: moving a due date produces fresh reminders with no stale ones sent; Mandatory rules always carry their minimum reminder set.
23. **FR-23**: Decision Record scope — entries for guided decisions; Confirm or Draft gates on legal-status fields, family creation; abandon / waive / lapse of a Mandatory member; override of an official date; applying a docket build or recalculation. Quick closes and Auto outcomes are covered by run record, stamps and Dataverse audit. - Acceptance: a quick close writes no Decision Record entry; a pay-or-abandon decision writes one with options, choice, reason and change set.
24. **FR-24**: Impact preview and recalculation — a dry run over the tenant's open Actions and families for a release apply, calendar change or settings change; reports created / changed (old → new) / superseded / unchanged by matter and asset, emails that would fire, "cannot evaluate" items, with a per-line explanation; apply options: new Actions only (default) or recalculate selected open items as a change set that can be rolled back; existing outcomes are never mutated by a publish. - Acceptance: preview of a release touching all US patent rules over the Mid synthetic profile completes within the D-DK-21 target (Mid ≤ 15 min); rollback restores before-values.
25. **FR-25**: Docket build — starts from a loaded, validated onboarding batch (contract with `spaarke-data-onboarding-r1`: batch id, cutover date, record set, fact-contract fields, validation report); selects rights by batch id and refuses rights whose filing type, stage, parent or links are not final; skips renewals for rights with an imported open renewal period; per-record triggers suppressed for the batch; evaluation as of cutover per asset (current deadline families, next cycle, open watches; closed assets skipped); outbound effects suppressed; past-due items on a "past due at cutover — verify" list (never `TaskMissed`); reconciliation diff against the old docket, which onboarding R1 loads as migrated events with its signed legacy docket crosswalk (match / engine-only / old-system-only / date differs, with both derivations, plus the classes "no roll in legacy" (bulk-acknowledgeable), "duplicate legacy task", "legacy task unaccepted" and "legacy status Historical"); a per-firm cut-off date and auto-accept setting per IP type; past-due items listed, never dropped; apply as one change set with one Decision Record entry; resumable and idempotent per (asset, release, cutover date); writes through the shared validate-then-bulk-write entry. - Acceptance: on the synthetic Mid profile with planted discrepancies the diff finds every planted case; a killed run resumes without duplicates; the build meets the D-DK-21 target (Mid ≤ 8 h).
26. **FR-26**: Administrator controls — release apply (approve by default, always after the tenant impact report), rule applicability (by jurisdiction, IP type, rule type, practice group; exclude rule keys; pin a release), record scope (engine-managed per client, record type, record; e.g. annuity-provider-managed renewals off), field write control (Auto / Confirm / Never), manual values win (cannot be turned off), recalculation approval role; profiles Essential / Standard / Comprehensive; Mandatory / Recommended / Optional classification fixed by the pack; settings effective-dated and audited with a preview before save. Toggle precedence: most specific wins (Helios review §10 R14 test table is the starting acceptance test). Engine scope is settable per right. - Acceptance: disabling a rule shows "affects N open tasks on M records" before saving; the precedence test table passes; a Never field is only ever suggested.
27. **FR-27**: Provenance UI and reporting — every outcome displays rule key · version · release · content hash · engine / calendar version · evaluated-at · effective date · source Action · run, with the derivation trace and authority; filters by rule key and version list every open Task a rule version created. - Acceptance: "show every open task created by `US-PAT-OA-NONFINAL` v6" is a stamp-column filter returning the right set.

**E. Intake and auto docketing**

28. **FR-28**: One Action contract and confirmation gate for every channel — candidate Actions graded **green** (auto-create, logged), **yellow** (one-click confirm on the review card) or **red** (manual queue); every item ends in a closed disposition (File / File+Act / Route / Hold / Dismiss); the gate reuses ADR-041's confirmation policy and the existing proposal / apply seams. In R1 no channel produces green except manual entry by a user. - Acceptance: every intake item has a disposition and an owner; no item can be dropped without a disposition.
29. **FR-29**: Signal map — one versioned catalog in the release bundle mapping each source signal (USPTO IFW document code, transaction code, EPO and PCT form number, Madrid / Hague notification type, status code, ST.27 legal-event code, standard title phrase, letter-template fingerprint) to one Action type code, with scope (office, IP type, filing types), effective dates, base-date rule, facts to extract and highest trust tier; recognition precedence code → form number → title phrase → AI interpreter; rules never name source codes; unknown codes go to red and to an "unmapped signals" list; one event from two channels de-duplicates on (right, Action type code, base date) with feed dates winning and mismatches shown; coverage measured per office and channel. Seed: the about 790 document-code and title values the legacy conditions test (792 by the legacy review: US 436, EPO 208, WIPO 110, EUIPO 35; 788 across 749 document-triggered rules by the Helios review) plus 50 title phrases, normalised to a code plus a separate title match; Helios field mappings, office code lists as cited authority; several signals may map to one Action type; TSDR title entries earn yellow at most; Madrid and Hague entries are authored new. - Acceptance: every signal-map entry has at least one fixture (notice / feed record / email with expected Action type, base date, facts) in CI; the coverage report runs on the dev data.
30. **FR-30**: USPTO public data connectors — pollers for the **USPTO Open Data Portal** (patent file-wrapper documents and transactions) and **TSDR** (trademark status and documents), shaped to the Connect contract, credentials in Key Vault, contract tests per API; their events map through the signal map as **yellow** candidates; a reconciliation sweep compares open items with office status and raises "may have been missed" items. - Acceptance: a new office action on a test US application appears as a yellow candidate with its computed Tasks on the review card; an event present at the office but missing from the docket appears on the reconciliation list; an API change breaks a contract test, not production silently.
31. **FR-31**: Email office-notice detector and asset match — an `IStructuralDetector` reading the signal map (office sender domains, document codes, form numbers, title phrases, template fingerprints, number patterns), then asset match through normalized office number → `IdentifierReverseLookupRung` on `sprk_externalidentifier` → thread continuity → participant correlation, AI last as a suggestion. Foreign-associate reports and client instructions route to the docketing harness (FR-35). - Acceptance: a USPTO non-final rejection email with a CTNF code becomes a yellow candidate matched to its right; an associate's report is routed to intake, not treated as an office event.
32. **FR-32**: Field extraction — base / mailing date, stated response period, numbers, affected claims or classes, refused designations, each with confidence and source grounding, using the engine chosen by the Phase 0 probe (D-DK-17); `.eml` / `.msg` attachments split and analysed one by one. - Acceptance: extraction accuracy on the labelled corpus meets the threshold set in Phase 0 and is CI-gated with a ratchet; models and analyzers pinned.
33. **FR-33**: AI signal interpreter (design §9.0a, D-DK-30) — runs only on items the signal map did not decide, after the right is known; chooses from a closed candidate set (Action type codes the signal map scopes to the right's office and filing type) or abstains; uses the right's open blocks and projected "possible next steps" as prior, forcing red for an unexpected Action type; every classification and fact carries a quoted span verified to exist in the source; deterministic checks after the AI (valid for the right's stage, base date plausible and not after receipt, stated vs computed period, numbers match the right, not already recorded) force red on failure; per-Action-type calibrated thresholds (high → yellow pre-selected; between → red with top 3; below or abstain → red manual); **never green in R1**; the review card shows the rules the engine will apply and the Tasks it will create; confirmations and corrections stored as labelled examples (human confirmations only); corrected items carrying an unmapped code propose a signal-map entry for the content team; provenance on every proposed Action (channel, interpreter Action and model versions, confidence, candidates shown, evidence, confirmer). Built as a catalog JPS Action behind a PublicContracts facade with a Null-Object, reusing the rung-5 classification signal so no second full LLM pass runs on the same message. - Acceptance: on the labelled corpus, precision at the high threshold ≥ 99% per Action type with ≥ the Phase 0 minimum sample; zero AI-only green results; every confirmed result has provenance; a corrupted quote is rejected; several signals in one document each yield an Action; an unmatched signal goes to the unmapped list and is counted; a date that fails to parse stops the item; metrics (precision, share yellow, abstention, confirmed-without-change, corrections, receipt-to-Tasks time) are reported per office, channel and Action type.
34. **FR-34**: Dual-path verification — the response period stated in the notice is compared with the engine's computed period, and the extracted base date with the feed or register date where available; a mismatch makes the item red and shows both. - Acceptance: a fixture with a stated period that differs from the computed one is red with both values shown.
35. **FR-35**: Docketing intake harness — `requestType` `ip-instruction` and `ip-report` on the intake harness registry, turning client instructions ("abandon in Brazil", "file a continuation") and associate reports ("response filed 2026-12-01") into candidate Actions or Task outcomes for attorney approval; after approval the engine evaluates. - Acceptance: an associate's "response filed" report, once approved, closes the response block through the completion path.
36. **FR-36**: Docket review queue — in the Console: the yellow and red queue with the three-part review card (source with evidence highlighted, extracted facts with grounding, the rules and Tasks the engine would create), confirm, correct, reassign and disposition actions; red items have an owner. - Acceptance: a reviewer confirms a yellow item in one click and sees the created Tasks; a correction is stored as a labelled example.

**F. Surfaces**

37. **FR-37**: Timeline on rights and families — current Tasks, the projected timeline (estimated dates, "created when …" for completion-driven items) and possible next steps, refreshed on read whenever facts change; each item links to its provenance. - Acceptance: completing a renewal changes the timeline's next-renewal item from projected to a real Task without a page reload beyond the save.
38. **FR-38**: Read-only MCP tools on `/mcp/legal-operations` — `spaarke_compute_deadlines`, `spaarke_explain_deadline`, `spaarke_list_applicable_rules`, `spaarke_simulate_rule_change` (administrators), with a deterministic date echo check that rejects any date in an answer not present in a tool result of the same turn; no writes through MCP. - Acceptance: tool tests follow the existing MCP test world pattern; the echo check has must-fire and must-not-fire fixtures.
39. **FR-39**: Rules browser and administration — a code page that browses the applied release by jurisdiction, IP type, stage and rule family, renders controlled English and the sources, and shows each rule's assurance tier; an administration code page for the FR-26 controls, release apply with its impact report, and docket build review and apply. - Acceptance: an administrator can find a rule, read its English rendering and sources, and see how many open Tasks each version created.

**G. Phase 0 deliverables**

40. **FR-40**: Phase 0 notes and decisions — `notes/policy-store-fit.md` (with ontology owner sign-off), `notes/todo-rules-fit.md`, `notes/migration-spike.md`, `notes/extraction-probe.md` (D-DK-17), `notes/volume-sizing.md` (model + M1–M9 + D-DK-19 decision), and the block-id decision (`notes/block-id-and-field-writes.md`). - Acceptance: each note states its decision; D-DK-17 and D-DK-19 are recorded in design §17 before dependent Phase 1–2 tasks start.

### Non-Functional Requirements

- **NFR-01 Determinism**: the core is a pure function with time as an input; identical inputs give byte-identical plans; no AI computes a date, evaluates a rule, plans outcomes or detects misses.
- **NFR-02 Interactive latency** (D-DK-21): preview ≤ 300 ms; single Action confirm-to-visible ≤ 1 s; family ≤ 30 members ≤ 5 s (p95, measured while a docket build runs).
- **NFR-03 Volume** (D-DK-21): Mid profile (~140,000 assets with the reference lifecycle mix) docket build including reconciliation ≤ 8 h; Large (300,000+) ≤ 48 h; impact preview Mid ≤ 15 min, Large ≤ 1 h; sweeps ≤ 5 min per run over 220,000+ open Tasks; inbound Action to Tasks ≤ 1 min.
- **NFR-04 Interference guard**: while a docket build or impact preview runs, BFF interactive p95 latency rises ≤ 10% and user-facing calls see no 429s; bulk work self-throttles and yields.
- **NFR-05 Office-local time**: deadlines are local dates at the office; miss detection runs in the office's time zone. Legacy dates were judged against UTC or server time, so the reconciliation diff may show one-day differences near midnight for non-UTC offices.
- **NFR-06 Idempotency**: every job, sweep unit, intent, family member and build asset has a deterministic key and an atomic claim (ADR-004 / ADR-036 A1-3).
- **NFR-07 Traceability**: every created or updated record carries its stamps; run records persist for every evaluation that wrote anything; settings changes are effective-dated and audited.
- **NFR-08 AI governance** (ADR-015): ids-only queue payloads; no document content, extracted text or email bodies in logs; prompts and Actions versioned; models pinned; the labelled-corpus eval re-runs on any model, prompt or analyzer change and gates release.
- **NFR-09 AI kill switch**: the interpreter and extraction run behind ADR-018 flags with ADR-032 Null-Objects; with AI off, items go to the red manual queue and nothing else changes.
- **NFR-10 Test quality**: golden set 100% for the US pack; property, metamorphic and mutation tests on the core; every production correction adds a golden case (ratchet); tests follow ADR-038.
- **NFR-11 Publish size** (ADR-029): BFF publish-size delta measured per BFF-touching task against a fresh master build; NodaTime is the only new runtime package expected; no new HIGH CVE.
- **NFR-12 Security and isolation**: all endpoints authorized with endpoint filters (ADR-008); docketing admin authorization on the policy-store admin marker; tenant-scoped indexes and settings; security invariants fail closed (ADR-002 WP rules).
- **NFR-13 UI**: Fluent UI v9 (ADR-021); modals per the modal decision criteria; the resolution standard 1280×720 floor to 2560×1440.

## Technical Constraints

### Applicable ADRs
- **ADR-001**: Minimal API for BFF endpoints; no Functions or Durable Task packages inside `Sprk.Bff.Api`.
- **ADR-002**: No Dataverse plugins; one server-side owner per invariant; clients preview only; security fails closed.
- **ADR-004**: Job Contract for queued work; `IJobHandler`; atomic receive-side idempotency.
- **ADR-007**: File access through SpeFileStore for any SPE document read by extraction.
- **ADR-008**: Endpoint filters for resource authorization; `.RequireAuthorization()` on groups.
- **ADR-009 / ADR-014**: Redis caching for expensive AI results.
- **ADR-010**: Concrete registrations, feature modules, Options with `ValidateOnStart()`.
- **ADR-013**: AI through BFF PublicContracts facades; rate limits on AI endpoints.
- **ADR-015**: AI data governance (minimum text, ids-only logs, versioned prompts, tenant scope).
- **ADR-016**: AI rate limits.
- **ADR-018 / ADR-032**: Feature flags and Null-Object kill switches for conditional services.
- **ADR-019**: ProblemDetails with stable `errorCode`.
- **ADR-021**: Fluent UI v9 for all UI.
- **ADR-024**: Polymorphic regarding (Tasks regard the right; family stamp via `CoreAncestorResolver`).
- **ADR-028**: Auth architecture; credentials for USPTO APIs in Key Vault.
- **ADR-029**: BFF publish hygiene and size thresholds.
- **ADR-036**: `IScheduledJob` with the A1 rules (lease, slots, claims, retry, heartbeat, registration).
- **ADR-038**: Testing strategy.
- **ADR-039 / ADR-043**: Closed catalogs and the AI capability execution spine (catalog Actions, Bindings, one completion primitive).
- **ADR-041**: Confirmation policy for gated writes (risk from catalog data, deterministic origin, fail-closed).
- **ADR-045**: Communication architecture (normalized envelope; provenance on association decisions; extend the regarding family).
- **ADR-047**: Notification outbox before ping.
- **ADR-050**: Canonical modal shell for dialogs.
- **ADR-052**: Workload placement; host decision recorded with signals.
- **ADR-003**: Authorization seams (review queue, MCP tools, administrator routes). *(added at pipeline discovery, 2026-12-08)*
- **ADR-012**: Shared components (SpaarkeAi UI; the new `Spaarke.Rules` shared project). *(added)*
- **ADR-017**: Job status (evaluation, build and recalculation runs). *(added)*
- **ADR-040**: Append-only session ledger (Decision Record entries). *(added)*
- **ADR-044**: Dataverse GUID canonicalization (ids in claims, stamps and keys). *(added)*
- **ADR-048**: Communication participant index (email asset match). *(added)*

### MUST Rules (from ADRs)
- ✅ MUST keep `Spaarke.Rules` free of Dataverse, HTTP, clock and `Sprk.Bff.Api` references.
- ✅ MUST write every Dataverse change through the BFF write path, including bulk writes (validate-then-bulk-write entry, same invariants).
- ✅ MUST implement queued work as `IJobHandler` with deterministic idempotency keys and atomic claims; emit JobOutcome events; propagate CorrelationId.
- ✅ MUST implement sweeps as `IScheduledJob` registered with `AddScheduledJob<T>`, one dispatch per schedule under the distributed lease, with heartbeats and per-unit claims.
- ✅ MUST route AI through a PublicContracts facade and a catalog JPS Action with its Binding; prompts, schema and model tier live in Action / Binding rows.
- ✅ MUST record confidence and provenance on every AI-assisted classification.
- ✅ MUST return ProblemDetails with a stable `errorCode` for every failure.
- ✅ MUST use endpoint filters for resource authorization on every new endpoint.
- ✅ MUST register a Null-Object for any conditionally registered service consumed by an unconditionally mapped endpoint (ADR-032).
- ✅ MUST write the outbox row before any SignalR ping (ADR-047).
- ✅ MUST record the host decision for docket build and impact preview in the Placement Justification (ADR-052).
- ❌ MUST NOT add plugins, plugin-backed Custom APIs, low-code plugins or Power Automate flows.
- ❌ MUST NOT put document bytes or extracted text in Service Bus payloads, logs or errors.
- ❌ MUST NOT add Azure Functions or Durable Task packages to `Sprk.Bff.Api`; a separate host (if the volume test requires one) needs owner approval.
- ❌ MUST NOT let AI compute dates, choose rules or create a green Action in R1.
- ❌ MUST NOT write through MCP tools.
- ❌ MUST NOT introduce a second regarding mechanism or a second rule store.

### Existing Patterns to Follow
- Policy store, schema validation, scope resolution: `Services/Signals/RuleBodySchemaValidator.cs`, `PolicyVersionValidator.cs`, `PolicyScopeResolver.cs`, `RuleDomain.cs`.
- Decision commit and Decision Record: `Services/Signals/DecisionCommitService.cs`, `Services/Signals/Actions/DecisionActionCatalog.cs`, `Services/Signals/DecisionRecordWriter.cs`.
- Field writes: `Services/Ai/PublicContracts/IActionSeam.cs`; events: `Services/Events/EventsCapability.cs`.
- Detectors: `Services/Communication/Engine/Detectors/CourtEFilingDetector.cs` + `IStructuralDetector.cs`.
- AI facade: `Services/Ai/PublicContracts/ICommunicationTriageAi.cs` (+ Null-Object); per-type threshold: `Configuration/IntakePipelineOptions.cs` (`TriageConfidenceThreshold`; AttachmentClassificationJobHandler deleted by consolidation-r1 task 032); human-only learning: `Services/Communication/Engine/AffinityConfirmationRecorder.cs`.
- Scheduled jobs: `src/server/shared/Spaarke.Scheduling/IScheduledJob.cs`; sweep shape: `Services/Signals/SignalReevaluationJob.cs`.
- Intake harness: `Services/Intake/Harnesses/Nda/NdaIntakeHarness.cs`.
- MCP read-only tool: `Api/Mcp/LegalOperations/Finance/GetMatterFinanceTool.cs`, `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md`.
- Dry-run counting: `Services/Finance/Procedures/AffectedInvoiceCounter.cs`.
- Family creation: `Services/RecordCreation/RecordCreationService.Mapping.cs`, `Services/Dataverse/FieldMapping/CreateTimeFieldMapping.cs`; `docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md`.
- Write path: `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`; AI wiring: `docs/guides/ai-guide-consumer-wiring.md`.
- Full search record: `notes/reuse-scan.md`.

## Placement & New Components (per CLAUDE.md §10 / §11)

### Hot-Path Declaration

Copied from design.md §16.2, normalized to the template's tags (the design uses `bff-api`, `spaarke-ai`, `root-CLAUDE-md`):

```xml
<hot-path-declaration>
  <bff>Y</bff>
  <spaarkeai>Y</spaarkeai>
  <ci-workflows>Y</ci-workflows>
  <skill-directives>N</skill-directives>
  <root-claude-md>N</root-claude-md>
</hot-path-declaration>
```

BFF: `Services/Rules` (new), evaluation and executor jobs, sweeps, Communication engine detector, intake docketing harness, interpreter facade, `Api/Rules`, `Api/Mcp/LegalOperations/Rules`; `Spaarke.Dataverse` bulk entry; policy-store readers (`Services/Signals`, with `spaarke-ontology-platform-r1`). SpaarkeAi: docket review queue, review card, timeline, closing UI, decision wizard. CI: rules-core test gate and content bundle build.

**Placement Justification** (`.claude/constraints/bff-extensions.md`; ≤ 60 MB publish-size ceiling applies per task):
- **Interactive preview and commit**: in the BFF request (ADR-052 B4, tied to a live request).
- **Evaluation job, executor, sweeps, connectors pollers, MCP tools**: in the BFF (B2: they use the write path, events capability, Decision Record, ownership, notifications; B3: low steady-state volume ~200–300 Actions per working day). Sweeps and pollers are `IScheduledJob`s under the lease. The deadline state is rows plus sweeps, not Durable timers (written reason: design §11.2).
- **Rules core**: shared library `src/server/shared/Spaarke.Rules`, because content CI runs it without the BFF and a possible separate build host must not reference `Sprk.Bff.Api`.
- **Docket build and impact preview**: BFF chunked `IJobHandler` fan-out unless the Phase 0 volume test (D-DK-19) shows the targets cannot be met inside the BFF; then a Durable Task worker or Container Apps Job in its own host, with owner approval (🔔 ADR-052).
- **AI interpreter and extraction**: BFF facades over JPS; Content Understanding (if chosen) is a per-stamp Azure resource needing owner approval and provisioning.

### New Components (§11 three-question gate)

| New component | Existing overlap (`notes/reuse-scan.md`) | Can extend instead? | Cost-of-doing-nothing (concrete failure) |
|---|---|---|---|
| `Spaarke.Rules` (core library) | Signals evaluator (`SignalEvaluator.cs:102`, `PredicateCompiler.cs:173`), eBilling evaluator (`InvoiceComplianceEvaluator.cs`); no date / calendar code (cap. 1) | No: neither evaluates date formulas, calendars or outcome plans; the store and validation seam are shared, the event-temporal loop is new (eBilling first-principles note) | No legal deadline can be computed; docketing cannot exist |
| Office calendars (bundle data) | None found (cap. 1) | No | Deadlines roll onto office closures, producing wrong legal dates |
| Release bundle + manifest | `sprk_storedfile` (cap. 3), `sprk_ruleset` | Yes: extends both; only the bundle format and hash check are new | 4,000+ rules copied as rows into every environment each release, drifting from the tested source |
| `content/docketing/` + bundle build CI | None | No | Rules cannot be tested or versioned before reaching an environment |
| Legacy migration tool | None | No | 3,415 owned rules stay unusable; US content would be written from scratch |
| Rule store adapter + compiled index | `PolicyScopeResolver.cs:82`, Signals readers | Partly: reuses scope resolution; the in-memory index is new | Per-evaluation Dataverse queries make onboarding and preview infeasible at 4,000 rules |
| Evaluation `IJobHandler` + executor | `IActionSeam.cs:27`, `DecisionCommitService`, `DecisionActionCatalog`, `DecisionRecordWriter.cs:576` (cap. 6) | Yes: composes these seams (owner decision U-01, 2026-12-08); the plan-intent loop is new | Actions never become Tasks |
| Sweeps (miss, reminder, reconciliation, recalculation) | `IScheduledJob` (cap. 7) | Yes: new jobs on the existing host | Misses are silent and reminders never fire |
| Validate-then-bulk-write entry in `Spaarke.Dataverse` | `ExecuteTransaction` at `DataverseServiceClientImpl.cs:3341` (cap. 8) | Yes: extends `Spaarke.Dataverse`; built once with `spaarke-data-onboarding-r1` | Onboarding builds of 220,000 Tasks exceed the 8 h target through single creates |
| Impact preview + `sprk_rulesimulation` | `AffectedInvoiceCounter.cs:45` (pattern) | Partly: counting pattern reused; diff report is new | Releases and calendar changes alter live deadlines with no preview |
| Docket build | Intake run record, consolidated run mode | Yes: a bulk job type on the run mode | Imported portfolios either flood users with historical tasks and miss alerts or are docketed by hand |
| Projected timeline endpoint | None found (cap. 16) | No | Users see no future obligations without storing ~1M speculative rows |
| `sprk_event` stamp / block / intake columns | `sprk_event`, `sprk_eventtype_ref` (cap. 11; `sprk_eventtypecode` unused today) | Yes: extending | Outcomes cannot show their creator; blocks cannot close together; recalculation cannot find a rule's Tasks |
| Docketing settings rows | Procedure-assignment pattern, `PolicyScopeResolver` (cap. 17) | Yes | Administrators cannot control which rules apply or which records change |
| Signal map (bundle data) + office-notice detector | `IStructuralDetector`, `CourtEFilingDetector.cs:10` (cap. 4) | Yes: a new detector on the existing rung | Coded office notices are filed but never docketed |
| AI signal interpreter facade + JPS Action | `ICommunicationTriageAi`, `AiClassificationRung`, `IntakePipelineOptions.TriageConfidenceThreshold`, `AffinityConfirmationRecorder` (cap. 5) | Partly: follows their patterns and reuses the rung-5 signal; the Action-type mapping with calibrated per-type thresholds is new | Notices with no code (scans, associates, free text) are never auto-docketed |
| USPTO ODP / TSDR pollers | None found (cap. 14) | No (Connect is design-only); shaped to its contract | No feed source and no reconciliation against office status |
| Docketing intake harness | `IntakeHarnessRegistry.cs:30`, `NdaIntakeHarness.cs:81` (cap. 15) | Yes: a new harness on the registry | Client instructions and associate reports stay manual |
| `Api/Rules` endpoints | None | No | No interactive preview, closing, timeline or administration |
| MCP `Rules` area tools | `GetMatterFinanceTool.cs`, MCP helpers (cap. 13) | Yes: new tools in the existing server | Copilot cannot compute or explain deadlines |
| Console review queue, timeline, closing UI, decision wizard | Console sections and the Decide lane wizard | Yes: new sections and wizard steps on existing shells | No surface to confirm auto-docketed items or close Tasks |
| Rules browser + administration code pages | None | No | Administrators cannot find rules, see versions or apply releases |

## ADR Tensions (per CLAUDE.md §6.5)

| ADR | Rule challenged | Conflict | Path | Rationale |
|---|---|---|---|---|
| ADR-052 | "MUST follow ADR-052 §7 for multi-step orchestration (Durable Task in its own host, or a hand-rolled state machine with a written reason)" | Deadlines and reminders are rows plus sweeps, not Durable orchestrations | C | The written reason is design §11.2: one system of record, no multi-year orchestration versioning, re-derivable timers, persistent audit |
| Root CLAUDE.md §11 / reuse governance | New shared project only with a second consumer | New `src/server/shared/Spaarke.Rules` | C | Second consumer is content CI (and any separate build host), which must not reference `Sprk.Bff.Api`; if that does not hold at implementation, keep the core inside the BFF |
| Ontology D-27 / D-63 | `sprk_finalduedate` is never written by the BFF due-date route | The engine must write the statutory bar on rule-created Tasks | A | Only the rule-created Task path may write it; the user route keeps refusing it; ontology owner agreement recorded in `notes/policy-store-fit.md` |
| ADR-002 / write-path architecture | One server-side owner per invariant; no bypass | Docket build writes 100,000s of rows with bulk messages, possibly from a separate host | **B** (decided 2026-12-07 with onboarding) | A validate-then-bulk-write entry in `Spaarke.Dataverse` runs the same invariant checks; it is an entry point, never a bypass (D-DK-22); shared with onboarding. **Amendment:** WP-7 (with WP-1 and WP-3) in `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §7, both ADR-002 files and `technology-checks.md`, drafted by `spaarke-data-onboarding-r1` task 010 (contract `notes/invariant-registry-contract.md` rev. 2: "approved onboarding batch, or approved rules-engine run"; `EngineRun` principal). It must merge **before or with** FR-25's write code; status: rules-engine agreed in principle, awaiting field-mapping-r1 review and owner approval |
| Policy-store ownership (`spaarke-ontology-platform-r1`) | Tables and `Services/Signals/**` owned by the ontology project | Additive columns, options, a new scope and domain-conditional required columns | C | Additive changes under their review, plus a reader-isolation test |
| ADR-015 | AI data governance for confidential content | Unpublished application content in AI calls | C | Ids-only messages, no content in queues or logs, tenant model deployments, no provider retention |
| ADR-001 | No Power Platform flows / connectors in product logic | A Power Platform USPTO connector exists (preview) | C | Not used; BFF pollers instead |

## Success Criteria

1. [ ] The US golden set passes at 100% and the 38 date edge cases pass - Verify by: CI test run on `Spaarke.Rules` and `content/docketing/`.
2. [ ] Property, metamorphic and mutation tests run in CI and every mutation of an offset is caught - Verify by: CI report.
3. [ ] A recorded US non-final rejection produces its block of Tasks, visible in ≤ 1 s, each showing rule key, version, release and derivation - Verify by: M9 measurement and a manual demo in dev.
4. [ ] Completing a trademark renewal creates the next renewal from the new expiry date; closing as not applicable creates nothing; undo cancels it - Verify by: integration test + demo.
5. [ ] A 20-country PCT national phase decision creates 20 rights and their Tasks in one previewed change set, without duplicates on retry - Verify by: integration test + demo.
6. [ ] A USPTO ODP / TSDR event and a USPTO notice email each become a yellow candidate with its computed Tasks on the review card, de-duplicated when both arrive - Verify by: integration tests with recorded fixtures + demo.
7. [ ] The AI signal interpreter meets ≥ 99% precision at its high threshold per Action type on the labelled corpus and never produces a green result - Verify by: CI-gated eval report.
8. [ ] Docket build on the synthetic Mid profile meets ≤ 8 h, finds every planted discrepancy, resumes after a kill, and keeps interactive p95 within +10% - Verify by: `notes/volume-sizing.md` measurements.
9. [ ] Impact preview of a US release over the Mid profile completes ≤ 15 min and its rollback restores before-values - Verify by: measurement + integration test.
10. [ ] Miss detection fires at office-local midnight and reminders follow moved due dates - Verify by: sweep tests with time zones.
11. [ ] Administrators can disable a rule with a preview of affected Tasks, and a manual value is never overwritten silently - Verify by: integration tests + demo.
12. [ ] Reader isolation: Signals and Billing never load Docketing rows - Verify by: test.
13. [ ] Static analysis has must-fire and must-not-fire fixtures for every check - Verify by: CI.
14. [ ] Phase 0 notes exist with D-DK-17 and D-DK-19 decided - Verify by: notes + design §17.
15. [ ] BFF publish-size delta and CVE scan recorded per BFF task within thresholds - Verify by: task notes.

## Dependencies

### Prerequisites
- `spaarke-ip-module-r1` (Issue #3910): `sprk_ipright`, `sprk_ipfamily`, filing types, links, renewals and the fact contract. Until its tables exist, the core and content work run on fact fixtures; integration, family creation and timeline tasks wait for it.
- `spaarke-data-onboarding-r1` (Issue #3911): batch contract and the shared validate-then-bulk-write entry (D-DK-22) for docket build.
- `spaarke-ontology-platform-r1`: agreement on the Docketing domain, rule-type options, scope Official, record-time columns, domain-conditional required columns, D-27 / D-63.
- Field Mapping Framework owners: purpose key on mapping profiles (D-DK-23).
- `spaarke-ai-platform-consolidation-r1`: the shared durable run mode used by evaluation, preview and build runs.
- `spaarke-intake-pipeline-r1`: no changes to `Services/Intake/**` beyond the new harness until its Phase 1 closes.
- A dev Dataverse environment sized for the Phase 0 volume test (owner provides).
- `SPAARKE-DATA-CLI` extended for synthetic portfolios with planted old-docket discrepancies.

### External Dependencies
- USPTO Open Data Portal account (required since 18 Jun 2026) and TSDR API key; terms of use for automated polling.
- Azure Content Understanding resource per stamp if the Phase 0 probe chooses it (owner approval, provisioning via `customer-provisioning-orchestration-r1`).
- Azure OpenAI deployments used through JPS (existing).
- NodaTime package (version checked on .NET 10).
- The legacy rule set (`IPRulesEngine-*.bacpac`) and, when supplied, the Excel report; Helios files `hip_country`, `hip_holiday`, IDE field mappings.
- Office code lists as cited authority: USPTO IFW document codes, EPO form catalogue, PCT forms, Madrid / Hague notification types.

## Owner Clarifications

| Topic | Question | Answer | Impact |
|-------|----------|--------|--------|
| R1 scope | Which design phases does the R1 spec cover? | **Phases 0–2** (2026-12-07) | Auto docketing from USPTO data, email and documents and the AI interpreter are in R1; organization rules and AI authoring are R2 |
| Rule content location | This repo or a separate repo? | **This repo** (`content/docketing/`), after reviewing the trade-offs (2026-12-07) | Schema and rules change in one PR; CI reused; no package feed; can be split out later |
| Counsel gate | Is counsel verification a release gate? | **No.** Not releasing to customers for a while; no counsel gates or hold-backs; choose whatever gets this into dev and demo soonest (2026-12-07) | Content ships as labelled migrated drafts; golden tests still gate the engine; verification becomes a pre-customer content workstream |
| USPTO source | Which USPTO source first? | **Public APIs first** (ODP + TSDR), one-click review; authenticated feed later (2026-12-07) | No green feed in R1; connectors FR-30 |
| Completions as triggers | Can completing a Task trigger the next rule? | Yes, e.g. a completed trademark renewal triggers the next renewal (2026-12-07) | FR-07 completion Actions per Task type outcome (D-DK-27 revised) |
| AI mapping | Should an AI component map emails / documents to rules, probabilistically with human review? | Yes; it maps to Action types and the engine picks rules; very high threshold, human review (2026-12-07) | FR-33 (D-DK-30) |
| Design decisions | D-DK-01, 07, 14, 16, 20, 21, 23, 24–30 | All decided as written in design §17 (2026-12-07) | Carried into the FRs above |
| Reuse: executor seams | Which existing seams should the docketing executor and decision wizard extend? | **Use the existing seams** (owner, 2026-12-08) | `decision` closures and pay-or-abandon / national-phase decisions commit through the Decide lane's `DecisionCommitService` + `DecisionActionCatalog` (Decision Record via `DecisionRecordWriter`); Auto, Confirm and Draft intents of the executor go through `IActionSeam` + `IEventsCapability`. No new commit service; the new code is the plan-intent loop, the atomic claim and the gates (FR-17, FR-19, FR-23). |

## Assumptions

Accepted by the owner on 2026-12-07 ("this repo + assumptions"):
- **A1 No counsel or catch-up gate**: US rules ship as migrated drafts labelled "draft - not counsel-verified"; golden tests still gate the engine - affects FR-12, FR-39.
- **A2 Signing deferred**: R1 verifies the bundle's content hash only; cryptographic signing with a Key Vault key lands before the first customer release - affects FR-13.
- **A3 Top-10 jurisdictions not an R1 criterion**: the engine and calendars support them; their packs and signal-map coverage follow as draft content - affects FR-12, FR-29.
- **A4 USPTO public APIs**: ODP and TSDR in R1 with one-click review; the firm-authenticated feed is R2 - affects FR-30.
- **A5 R1 surfaces**: Console docket review queue with the review card (built in Phase 1, not Phase 2, because USPTO feed candidates need it; tasks 501 and 600), right / family timeline with projected items, quick / bulk / confirm closing, the PCT national phase and pay-or-abandon decision wizards; administrator controls and the rules browser as code pages - affects FR-19, FR-36, FR-37, FR-39.
- **A6 Labelled corpus**: synthetic office notices plus any Helios samples; no customer data in dev or CI - affects FR-32, FR-33.
- **A7 Performance environment**: the owner provides a dev Dataverse environment for the Phase 0 volume test - affects FR-40, NFR-03.
- **A8 IP module sequencing**: core and content run on fact fixtures until the IP module's tables exist; integration tasks depend on its tasks - affects FR-18, FR-20, FR-25, FR-37.

Design defaults carried in (not re-asked):
- **D-DK-02**: assurance tiers labelled in the UI.
- **D-DK-08**: external email draft-only; legal-status fields Confirm.
- **D-DK-13**: release cadence quarterly + hotfix; tenant apply approve-by-default with impact report.
- **D-DK-15**: run record + stamps + Decision Record; a dedicated ledger table only if Phase 0 finds an unmet query.
- **D-DK-18**: Connect contract shape, BFF pollers first.

## Unresolved Questions

- [x] **U-01 Reuse: executor seams** — **Resolved 2026-12-08 (owner): use the existing seams.** `DecisionCommitService` + `DecisionActionCatalog` for `decision` closes; `IActionSeam` + `IEventsCapability` for Auto intents. See Owner Clarifications.
- [x] **U-02 D-DK-17 extraction engine** (decided 2026-12-08: JPS structured outputs; U-11 calibration gate accepted; design §17) — Content Understanding vs JPS structured outputs - Blocks: FR-32 implementation and the Content Understanding resource request (decided by the Phase 0 probe).
- [ ] **U-03 D-DK-19 build host** — BFF chunked jobs vs Durable Task worker vs Container Apps Job - Blocks: FR-24 / FR-25 host (decided by the Phase 0 volume test; a separate host needs owner approval).
- [ ] **U-04 Write identity for interactive writes** (design §8.5, M5/M9) - Blocks: the interference design and throttling budget split.
- [ ] **U-05 D-DK-12 field-write trust order** - Blocks: FR-17 allow-list details (after the Phase 0 field inventory).
- [x] **U-06 Ontology owner agreements** — **APPROVED by the owner 2026-12-09 with the reviewers' conditions as recorded in `notes/policy-store-fit.md` §10.1–§10.3.** (Official scope, record-time columns, domain-conditional required columns, D-27 / D-63) - Blocks: FR-13, FR-14, FR-15 schema tasks. Request: `notes/policy-store-fit.md` §9/§11 (task 009). Technical review by ontology-r1 2026-12-08 (§10.1): agrees on 9 of 11; narrows Q4 to DocketingSettings only in R1; rejects field-securing `sprk_domain` (fail-open on a null read). Still needs the owner decision, plus ebilling-r1 (sprk_ruleset scope/columns, ProcedureResolver L-1, storedfile) and uac-r2 (sprk_rulesimulation I-6) reviews.
- [ ] **U-07 Write-path owners' agreement** on the bulk entry (Path A vs B) and who builds it first (this project or onboarding) - Blocks: FR-25 and the onboarding project's load tasks. **Status 2026-12-07:** onboarding drafted the WP-7 amendment (Path B) and `notes/invariant-registry-contract.md` in its worktree. Rules-engine agreed in principle, on two conditions: (1) the amendment's scope covers approved engine runs (docket build, recalculation, release apply), not only migration batches; (2) the context gains an `EngineRun(identity, runKind, runId, releaseId, contentHash, approver, onboardingBatchId?, cutoverDate?)` principal. Also asked onboarding to confirm: the Repair stand-in and `ProductPrincipalIds` for the engine identity; `MigrationGuard` keyed on principal kind; who owns the `sprk_source` value for engine Tasks; engine-shaped rows in the `sprk_event` parity corpus. Onboarding's contract refuses Tasks under secure matters or assets on the bulk path (row 6 = X), so FR-25 routes those through the single path in a second pass. **Update (onboarding contract rev. 2, verified 2026-12-07):** both conditions applied, in the architecture doc §7, both ADR-002 files, technology-checks.md and contract §2.1; our conditional agreement is recorded in contract §9. Settled with onboarding:
  - Engine runs get the Repair stand-in and the repair exclusion.
  - One `MigrationGuard`, keyed on principal kind plus batch or run id. Lifetimes: DocketBuild suppressed until release; Recalculation and ReleaseApply suppressed per row, with one batched notice per owner.
  - **`sprk_source` Engine = 5 is owned by this project's schema task.** Never reuse 4 (Migration).
  - uac-r2 declined a pure owner core, so **record owners on the bulk path, engine runs included, come from the unchanged BFF resolver through a BFF batch owner route** (contract row 5, class B).
  - Still open: field-mapping-r1's review and the owner's approval of the amendment.
- [ ] **U-08 Field Mapping Framework purpose key** - Blocks: FR-18 `CreateFamilyMembers`.
- [ ] **U-09 Block id**: `sprk_eventset` vs a block-id column - Blocks: FR-05 schema.
- [ ] **U-10 Excel rules report** (owner to supply) - Blocks: the FR-11 reconciliation step only; migration proceeds from the database.
- [ ] **U-11 Interpreter minimum sample and thresholds per Action type** - Blocks: FR-33 acceptance numbers (set in Phase 0 from the corpus size).
- [ ] **U-12 USPTO ODP / TSDR terms for automated polling and rate limits** - Blocks: FR-30 poll schedule.
- [ ] **U-13 Historical dockets for differential testing** — the legacy snapshots hold rule definitions, not outcomes (legacy review R15). Can the owner or a design partner supply historical US dockets? - Blocks: the FR-12 differential test only; until then the bar is official worked examples.
- [ ] **U-15 IP fact contract v1.1 asks** — milestone Action types for late-arriving asset dates, the legacy-review facts (national-phase entry date, allowance date, maximum term, SPC / PTE and regulatory approval, applicant residency, `priorityElseFiling`), and the "does not apply" vs "unknown" null distinction. Sent to `spaarke-ip-module-r1` on 2026-12-07; that session holds them for the owner's later review (it adopted only R-01 to R-04 so far). - Blocks: the FR-04 milestone and anchor-recalculation acceptance and the FR-03 null semantics; until settled, core work runs on fact fixtures (A8).
- [x] **U-16 IP renewal instruction (R-07)** — **Resolved 2026-12-08:** adopted by the IP owner; fact contract 1.2.0 (§1.12 instruction facts, §2.4 `IpRenewalCompletion` raise). Agreed by rules-engine-r1 2026-12-08. See design §12.2 and FR-07.
- [ ] **U-17 Test KEEP paths for `tests/unit/Spaarke.Rules.Tests` and `tests/unit/Spaarke.Rules.Migration.Tests`** — neither is on the ADR-038 KEEP list; a project exception (Path A, precedent `Spaarke.Scheduling.Tests`) is needed for the golden, property and mutation suites and the migration tool's tests (task 003 created the second, 107 tests). Until decided, `/test-diet` must not delete either. - Blocks: task 100's test project placement (raised there).
- [x] **U-18 Ownership split with `spaarke-ip-module-r1`** — **Agreed between the sessions 2026-12-08** (IP note `ip-ownership-split-2026-12-08.md`, IP commit ce82b5c236; the owner may override): (1) **Family members** — IP owns the record preview (036: filing types, parent, links, parties, copied fields, run key, duplicate check, Planned approval), the commit (037: one idempotent change set + its Decision Record entry) and the family wizard code page (043); the engine owns the per-member Tasks preview (a seam 036 calls and displays) and recording / evaluating each creating Action the BFF raises after commit. `CreateFamilyMembers` supplies the member template and run id and commits through IP 037, never `RecordCreationService` directly. The engine's Decide-lane PCT national-phase wizard owns its screen and lane and calls IP 036 / 037. (2) **Pay or abandon** — the engine owns the decision closure on the instruction Task and its Decision Record entry; IP 064 applies it through a new write **W5 `RecordIpRenewalDecision`** (renewalId, decision, decisionRecordId, actor; fact contract 1.3.0), resolves the instruction and provider scope and raises `IpRenewalCompletion`; W3 stays dates-only. Auto-paid and do-not-renew periods have no Task; IP writes their Decision Record entry (actor = standing instruction). (3) **Office-number match** — FR-31 calls IP's `Services/Ip/IpRightNumberMatcher.Match(officeSt3Code?, printedNumber, numberKind?)` → Matched / Ambiguous / None (IP 033, over `IpNumberNormalizer` from IP 020); no second matcher. Tasks 410, 505 and 603 follow this split.
- [ ] **U-19 IP fact-contract open questions OQ-1..OQ-9** (IP `notes/ip-fact-contract-v1.md`) — notably OQ-2, the engine's caller identity for IP writes (security, owner decision), and OQ-9, extending FR-08 static analysis to IP stage and renewal outcome codes. - Blocks: task 405 and the FR-08 reference-code checks for IP codes.
- [ ] **U-21 Assign email for engine-created Tasks** — `AssignTaskNotifier` skips only `sprk_source` Migration (4), so Engine (5) Tasks with an assignee send the assign email; a docket build or recalculation could send thousands. Owner decides: send per Task, digest, or suppress for bulk engine runs (task 305 defaults to suppressing bulk runs until decided). - Blocks: nothing before task 305.
- [ ] **U-20 Content CI as a required check** — ships advisory under the current "PR + advisory CI" policy; making it required needs the owner's OK. - Blocks: nothing in R1 (task 202 ships advisory).
- [ ] **U-14 Scope of contentious proceedings (55 legacy rules) and domain names (59 legacy rules)** — in or out of the R1 US pack? - Blocks: FR-11 coverage targets and FR-12 scope.

---

*AI-optimized specification. Original design: design.md*
