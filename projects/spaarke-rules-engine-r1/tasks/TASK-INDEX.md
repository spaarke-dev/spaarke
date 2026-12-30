# Task Index — spaarke-rules-engine-r1

> Generated 2026-12-08 by project-pipeline Step 3 (task-create decomposition). Status cells carry a bracketed ASCII token (task-create Step 5). After any status write, run `pwsh scripts/check-task-status-drift.ps1`.
> Spec: `../spec.md` · Plan: `../plan.md` · Project manual: `../CLAUDE.md` · Briefs (one section per task): `../notes/task-briefs.md`

Numbering:
- 001–018: Phase 0 spikes (FR-40);
- 100s: A core `Spaarke.Rules`;
- 200s: B content, migration and release;
- 300s: C data and schema;
- 400s: D execution;
- 500s: E intake;
- 600s: F surfaces;
- 700s: deploy and verify;
- 090: wrap-up.

The Phase column follows spec scope. The date library and calendars (100, 103, 104, 204) are spec Phase 0 items even though they sit in workstream ranges.

## Tasks

| ID | Title | Phase | Status | Dependencies | Group | P-safe | Tier / effort | Rigor | Tags | FRs | Gate |
|----|-------|-------|--------|--------------|-------|--------|---------------|-------|------|-----|------|
| 001 | Rule schema v1 draft (rules, catalog, signal map, calendars, parameters) | 0 | ✅ [done] | none | W01a | true | opus / high | STANDARD | migration, testing | FR-01, FR-04–07, FR-40 | startable |
| 002 | Date edge-case golden corpus (38 + extensions) | 0 | ✅ [done] | none | W01a | true | opus / high | STANDARD | testing, unit-test | FR-02, FR-40 | startable |
| 003 | Migration spike steps 0–3: freeze, normalise, classify, vocabulary | 0 | ✅ [done] | none | W01a | true | sonnet / xhigh | FULL | migration, backend | FR-11, FR-40 | startable |
| 004 | Migration spike steps 4–7: US blocks, cycles, US signal map, EP/PCT slice | 0 | ✅ [done] | 001, 003 | W02b | true | opus / high | FULL | migration, backend | FR-11, FR-05, FR-29, FR-40 | startable after deps |
| 005 | Migration spike steps 8–10: gap decisions, coverage, regression, note | 0 | ✅ [done] | 002, 004 | W03c | true | opus / high | STANDARD | migration | FR-11, FR-40 | owner accepts schema gap decisions (schema v1 gate) |
| 006 | Migration spike step 11: Excel report reconciliation | 0 | 🔲 [open] | 003 | blocked | true | sonnet / high | STANDARD | migration | FR-11 | **blocked**: owner supplies Excel report (U-10) |
| 007 | NodaTime on .NET 10 check | 0 | ✅ [done] | none | W01a | true | sonnet / high | STANDARD | backend, config | FR-02, NFR-11 | startable |
| 008 | Todo-rules schema fit check | 0 | ✅ [done] | 001 | W02b | true | sonnet / high | MINIMAL | backend | FR-40 | startable after 001 |
| 009 | Policy-store fit and ontology agreement | 0 | ✅ [done] | 001 | W02b | true | opus / high | STANDARD | dataverse | FR-13–15, FR-40 | ontology owner sign-off (U-06) |
| 010 | Block-id decision and field-write inventory | 0 | ✅ [done] | none | W01a | true | sonnet / high | MINIMAL | dataverse, fields | FR-05, FR-17, FR-40 | startable; owner picks trust order (U-05) |
| 011 | IP fact fixtures (contract 1.2.0) and alignment note | 0 | ✅ [done] | none | W01a | true | sonnet / high | STANDARD | testing | FR-03, FR-04, FR-40 | startable |
| 012 | Labelled synthetic notice corpus | 0 | ✅ [done] | none | W01a | true | sonnet / high | STANDARD | testing, ai | FR-29, FR-32, FR-33 | startable |
| 013 | Extraction probe (D-DK-17) | 0 | ✅ [done] | 012 | W02b | true | opus / high | STANDARD | ai, azure-openai, document-intelligence | FR-32, FR-40 | CU arm needs owner-approved resource |
| 014 | Volume workload model with Helios multipliers | 0 | ✅ [done] | none | W01a | true | sonnet / high | MINIMAL | backend | FR-40, NFR-03 | startable |
| 015 | Synthetic IP portfolio with planted old-docket discrepancies (SPAARKE-DATA-CLI) | 0 | ✅ [done] | 014 | gated | true | sonnet / high | FULL | testing | FR-25, FR-40 | merged 2026-12-23 on the owner's go: spaarke-dev/spaarke-data-cli#1 and spaarke-dev/spaarke-data-cli#2 |
| 016 | Volume measurements M2, M3, M6, M8 | 0 | ✅ [done] | 015 | gated | false | sonnet / high | STANDARD | dataverse, testing | FR-40, NFR-03 | owner perf environment (A7); onboarding 003/004 results. M2, M3, M6 and M8 (Standard only) measured on DEV 2026-12-22; owner accepted them as provisional 2026-12-23 (notes/volume-sizing.md). Delivery log settled as a standard table by owner ruling 2026-12-22 (notes/task-306-reminder-table.md); staging table type open |
| 017 | Volume measurements M1, M4, M5, M7 and D-DK-19 decision | 0 | ✅ [done] | 016, 107, 109, 203 | gated | false | opus / high | STANDARD | backend, testing | FR-24, FR-25, FR-40 | measured on DEV 2026-12-22, provisional; D-DK-19 decided by the owner 2026-12-23: a separate Container Apps Job (notes/volume-sizing.md section 3) |
| 018 | M9 interactive latency and write identity (U-04) | 0 | 🔲 [open] | 017, 406, 408, 707 | W15 | false | sonnet / high | STANDARD | bff-api, testing | FR-16, FR-40, NFR-02 | owner perf env + DEV deployed |
| 100 | `Spaarke.Rules` and test project scaffold with purity guard | 0 | ✅ [done] | none | W01b | true | sonnet / high | FULL | backend, unit-test | NFR-01 (FR-01–09 host) | startable |
| 101 | Rule-body model, canonical JSON and content hash | 1 | ✅ [done] | 001, 100 | W02a | true | sonnet / xhigh | FULL | backend, unit-test | FR-01 | startable after deps |
| 102 | Action/Task type catalog, signal-map entry and parameter models | 1 | ✅ [done] | 001, 100 | W02a | true | sonnet / high | FULL | backend, unit-test | FR-06, FR-07, FR-29 | startable after deps |
| 103 | Date library: periods, anchors, operators, computed/rolled pair | 0 | ✅ [done] | 002, 100 | W02a | true | opus / high | FULL | backend, unit-test | FR-02 | startable after deps |
| 104 | Calendars, roll and notification fictions | 0 | ✅ [done] | 103 | W03a | true | opus / high | FULL | backend, unit-test | FR-02 | startable after 103 |
| 105 | Validator | 1 | ✅ [done] | 101, 102 | W03a | true | sonnet / high | FULL | backend, unit-test | FR-01 | startable after deps |
| 106 | Plan model and derivation trace | 1 | ✅ [done] | 101 | W03a | true | sonnet / high | FULL | backend, unit-test | FR-03, FR-09 | startable after 101 |
| 107 | Evaluator core, `DeadlineFamily` and task blocks | 1 | ✅ [done] | 011, 104, 105, 106 | W04a | true | opus / high | FULL | backend, unit-test | FR-03–05 | startable after deps |
| 108 | `Watch`, `FieldDerivation`, `Notice`, milestones and completion Actions | 1 | ✅ [done] | 107 | W05a | true | opus / high | FULL | backend, unit-test | FR-04, FR-07 | U-15 facts on fixtures |
| 109 | `CycleSchedule` | 1 | ✅ [done] | 107 | W05a | true | opus / high | FULL | backend, unit-test | FR-04, FR-07 | startable after 107 |
| 110 | Static analysis I: structural, code and reference checks | 1 | ✅ [done] | 102, 105 | W04a | true | sonnet / xhigh | FULL | backend, unit-test | FR-06, FR-08 | startable after deps |
| 111 | Static analysis II: overlap, gap, cycles, field-write conflicts | 1 | ✅ [done] | 105, 107 | W05a | true | opus / high | FULL | backend, unit-test | FR-08 | startable after deps |
| 112 | Explanation renderer | 1 | ✅ [done] | 101, 106 | W04a | true | sonnet / high | FULL | backend, unit-test | FR-09 | startable after deps |
| 113 | Property, metamorphic and mutation test suites | 1 | ✅ [done] | 107, 109 | W06a | true | opus / high | FULL | testing, unit-test | FR-03, NFR-10 | startable after deps |
| 114 | Projected timeline and possible next steps (pure) | 1 | ✅ [done] | 108, 109 | W06a | true | sonnet / xhigh | FULL | backend, unit-test | FR-20, FR-37 | startable after deps |
| 115 | Signal-map resolver (pure) | 1 | ✅ [done] | 102 | W03a | true | sonnet / high | FULL | backend, unit-test | FR-29 | startable after 102 |
| 200 | Content layout and `Spaarke.Rules.Cli` (validate, analyze, golden) | 1 | ✅ [done] | 105, 107 | W05b | true | sonnet / high | FULL | backend, ci-cd | FR-10 | startable after deps |
| 201 | Release bundle builder (deterministic, manifest, hash) | 1 | ✅ [done] | 200 | W06a | true | sonnet / high | FULL | backend, unit-test | FR-10, FR-13 | startable after 200 |
| 202 | Content CI workflow | 1 | ✅ [done] | 113, 201 | W07a | true | sonnet / high | FULL | ci-cd, testing | FR-10, NFR-10 | `/conflict-check` (ci-workflows hot path) |
| 203 | Migration tool: all jurisdictions and taxonomy mapping | 1 | ✅ [done] | 005, 101, 102 | W04b | true | opus / high | FULL | migration, backend | FR-06, FR-11, FR-12 | U-14 scope for coverage targets |
| 204 | Office calendars USPTO, EPO, WIPO (content) | 0 | ✅ [done] | 104 | W04b | true | sonnet / high | STANDARD | testing | FR-02 | startable after 104 |
| 205 | US pack: patent prosecution, Paris and PCT routes | 1 | ✅ [done] | 107, 108, 203, 204 | W06b | true | opus / high | FULL | migration, testing | FR-05, FR-12 | U-14 |
| 206 | US pack: patent maintenance fees, term and entity size | 1 | ✅ [done] | 109, 203, 204 | W06b | true | opus / high | FULL | migration, testing | FR-04, FR-12 | startable after deps |
| 207 | US pack: trademarks and Madrid into the US | 1 | ✅ [done] | 108, 109, 203, 204 | W06b | true | opus / high | FULL | migration, testing | FR-07, FR-12 | IP OQ-3 (expiry writer) noted |
| 208 | US pack: designs and Hague into the US | 1 | ✅ [done] | 107, 203, 204 | W05c | true | opus / high | FULL | migration, testing | FR-12 | startable after deps |
| 209 | US signal map and catalog curation with fixtures | 1 | ✅ [done] | 012, 115, 205, 207, 208 | W07b | true | sonnet / xhigh | FULL | migration, testing | FR-06, FR-29 | startable after deps |
| 210 | Release import, rule store adapter, compiled index (+ module/endpoint skeleton) | 1 | ✅ [done] | 107, 201, 302 | W07a | true | sonnet / xhigh | FULL | bff-api, dataverse, di | FR-13 | `/conflict-check`; Placement Justification |
| 211 | Differential test against historical US dockets | 1 | 🔲 [open] | 205 | blocked | true | sonnet / high | STANDARD | testing | FR-12 | **blocked**: historical dockets (U-13) |
| 212 | First US draft release bundle (2027.Q1-draft) | 1 | ✅ [done] | 110, 111, 202, 205, 206, 207, 208, 209 | W08b | true | sonnet / high | STANDARD | testing, ci-cd | FR-10, FR-12 | startable after deps |
| 213 | Full migrated rule set release (2027.Q1-full-draft), run with a warning | 1 | ✅ [done] | 212 | W08b | true | opus / high | FULL | testing, content, rules | FR-10, FR-12, FR-13 | owner direction 2026-12-09 |
| 300 | `sprk_event` columns script (stamps, block, intake, outcome, source Engine = 5) | 1 | ✅ [done] | 010 | W02c | true | sonnet / high | STANDARD | dataverse, fields | FR-14 | script only; live apply in 700 |
| 301 | `sprk_eventtype_ref` codes, completion outcomes and catalog sync | 1 | ✅ [done] | 102, 210, 300 | W08a | true | sonnet / high | FULL | dataverse, bff-api | FR-06, FR-15 | startable after deps |
| 302 | Policy-store extensions: Docketing domain, Official scope, release columns, reader isolation | 1 | ✅ [done] | 009 | W03b | true | opus / high | FULL | dataverse, bff-api | FR-13, FR-15 | ontology sign-off (U-06) |
| 303 | `sprk_rulesimulation` and docketing settings rows | 1 | ✅ [done] | 009 | W03b | true | sonnet / high | STANDARD | dataverse | FR-15, FR-24, FR-26 | ontology sign-off (U-06) |
| 304 | Provisioning seeders include Docketing | 1 | ✅ [done] | 302 | W04c | true | sonnet / high | FULL | backend, config | FR-15 | startable after 302 |
| 305 | Engine write invariants on `sprk_event` | 1 | ✅ [done] | 300 | W03b | true | opus / high | FULL | bff-api, dataverse | FR-14 | D-27/D-63 Path A agreed in 009 |
| 306 | Reminder override, snooze and delivery-log table | 1 | ✅ [done] script + Pester + doc (`sprk_docketreminder`, standard table, unique key on task, offset, due date, recipient key); not live (task 700 applies, owner's go); notes/task-306-reminder-table.md | 016 | gated | true | sonnet / high | STANDARD | dataverse | FR-22 | M8 settled by owner ruling 2026-12-22 (standard) |
| 400 | Fact resolver (IP read-model adapter + fixture reader) | 1 | ✅ [done] | 011, 107 | W05b | true | sonnet / high | FULL | bff-api | FR-03, FR-18 | live reader waits for IP 061 |
| 401 | Evaluation job and run record | 1 | ✅ [done] | 106, 210, 400 | W08a | true | sonnet / high | FULL | bff-api, job | FR-17 | startable after deps |
| 402 | Executor core: intent loop, atomic claims, gates, partial state, compensation | 1 | ✅ [done] | 401 | W09 | true | opus / high | FULL | bff-api, job | FR-17, NFR-06 | startable after 401 |
| 403 | Event outcomes, task blocks, completion Actions, undo | 1 | ✅ [done] | 300, 305, 402 | W10a | true | opus / high | FULL | bff-api | FR-05, FR-07, FR-18 | startable after deps |
| 404 | `UpdateField` allow-list, trust order and held changes | 1 | ✅ [done] | 010, 402 | W10a | true | opus / high | FULL | bff-api | FR-17, FR-18 | owner trust order (U-05) |
| 405 | IP integration (split 2026-12-21 into 405a-d, notes/task-405-split.md) | 1 | 🔲 [open] | 109, 403 | gated | true | opus / high | FULL | bff-api | FR-04, FR-07, FR-18 | superseded by 405a-405d; branch from work/spaarke-ip-module-r1 |
| 405a | Renewal periods to IP: RaiseRenewal outcome handler (W3) | 1 | ✅ [done] | 109, 403, 412-ip | gated | false | opus / high | FULL | bff-api | FR-04, FR-18 | done e14733c86a (uac-r2 AGREE); on IP lineage, not on master |
| 405b | Renewal completion: ClosureService period and W5 outcome; IpRenewalCompletion intake | 1 | 🔲 [open] | 405a | gated | true | opus / high | FULL | bff-api | FR-04, FR-07 | startable; parallel with 405c |
| 405c | Planner follows renewal scope and do-not-renew; closed record Task | 1 | 🔲 [open] | 405a | gated | true | opus / high | FULL | bff-api | FR-04 | startable; parallel with 405b; must land before IP merges to master |
| 405e | Task reconcile on a renewal decision change | 1 | 🔲 [open] | 405b, 405c | gated | true | opus / high | FULL | bff-api | FR-04 | after 405b and 405c; design note D2/D3; POML not written yet; MUST create the period's open due and grace Tasks when a person's Abandon becomes Pay or Hold, with a test (uac-r2: gates Rules:IpRenewals:Enabled); owns the decision-record exemption from 405n's second-Task guard and its tests: a trusted decision record, one set of Tasks per record |
| 405d | Reinstatement re-planning (ASSET.REINSTATEMENT.RECORDED) | 1 | 🔄 [in progress] | 405e | gated | true | opus / high | FULL | bff-api | FR-04 | after 405e; slices 1 and 2 of 9 built (notes/task-405d-reinstated-rights.md); plans the first period above the reinstatement's limit that could still be paid on the day of the reinstatement, and never recreates a Task of a period at or below the limit; the reinstatement record states whether the lapsed fee was paid; with a test (uac-r2: gates Rules:IpRenewals:Enabled) |
| 405f | StandingDecision on RaiseRenewalIntent; planner reads belowFromPeriod (contract 1.6.0; IP asks E-1, E-2, E-5) | 1 | 🔲 [open] | 405c | gated | true | opus / high | FULL | bff-api | FR-04 | after 405c and IP 064c-1; lands in one window with IP 064c-4; POML not written yet; uac-r2 2026-12-22: use the serviceStartDate of the level that covers the period, never the top level's for a lower one (IP adds it to every level inside belowFromPeriod); goes live together with IP's 064c-1, both before the renewal switch; one shared test table with IP (levels, from-periods, service start dates, expected answer per period) |
| 405g | Re-plan a right when its renewal facts change (IP asks E-3, E-4; BaseDateChanged) | 1 | 🔲 [open] | 405e, 405f | gated | true | opus / high | FULL | bff-api | FR-04, FR-17 | after 405e and 405f; design note to uac-r2 first; MUST cover a corrected grant or registration date as well as the filing date, and re-evaluate a run skipped while the right was Closed (405j); POML not written yet |
| 405h | Engine Task seal: one field-secured value over the key and the stamps that never change; `Verified` recomputes it | 1 | 🔲 [open] | 405b, 405c | gated | false | opus / high | FULL | bff-api, security, dataverse | FR-14, FR-17 | shape agreed by uac-r2 2026-12-22 with conditions; two passes on slices 2 to 4; POML being rewritten; the column is a live step on the owner's go; required before the renewal switch |
| 405i | Refuse a rule that sets paidOtherChannelBeforeServiceStart, at save, publish, import and planning | 1 | 🔲 [open] | 405c | gated | true | sonnet / high | FULL | bff-api, security | FR-04 | after 405c; must be live before Rules:IpRenewals:Enabled goes on (uac-r2 2026-12-22) |
| 405j | One classified table of every input that can skip a renewal period, drop a Task or record an outcome; guard test | 1 | 🔄 [review] | 405a | gated | true | opus / high | FULL | bff-api, security, testing | FR-04 | 36d7ecde53 on branch t405j, NOT pushed (the full table is in the session notes), with uac-r2; uac-r2 wants the table before 405c's head; replaces rows 6 to 6e of the switch-on list || accepted by uac-r2 2026-12-22; land the split version from a fresh branch |
| 405k | Daily renewal check 1: planning and comparison as pure code, reason codes for the silent outcomes, content pair test | 1 | 🔄 [in progress] | 405c | gated | false | opus / high | FULL | bff-api | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; one pass; required before the renewal switch |
| 405l | Daily renewal check 2: the table and the report-only job (the dry run works from here) | 1 | 🔲 [open] | 405k | gated | false | opus / high | FULL | bff-api, dataverse | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; one pass; creating the table is a live step on the owner's go; batched fact reads are IP's (#4260) |
| 405m | Daily renewal check 3: finding Tasks that open and clear, and the "check has not finished" Task | 1 | 🔲 [open] | 405l | gated | false | opus / high | FULL | bff-api | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; one pass; the Daily Briefing must be proven with a real-matching test and one DEV check before this is accepted |
| 405n | Daily renewal check 4: executor guards for a second Task of the same right, type and period, and a lease per right | 1 | 🔲 [open] | 405c, 405k | gated | false | opus / high | FULL | bff-api, security | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; two passes; on every renewal plan; not at the same time as 405e |
| 405o | Daily renewal check 5: starting evaluations, new attempts, rate limit, catch-up and its finish | 1 | 🔲 [open] | 405l, 405m, 405n, 405b | gated | false | opus / high | FULL | bff-api, security | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; two passes;  |
| 405p | Daily renewal check 6: a person confirms renewal Tasks closed before switch-on; the refused-close finding | 1 | 🔲 [open] | 405o, 408b-1, 405h | gated | false | opus / high | FULL | bff-api, security | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; two passes; the closing screen must exist |
| 405q | Daily renewal check 7: the milestone Action for a first fee (#4454) | 1 | 🔲 [open] | 405o | gated | false | opus / high | FULL | bff-api, security | FR-04, FR-17 | uac-r2 agreed the shape 2026-12-22; two passes; with IP: its writer, and the typed change for grant and registration dates |
| 405r | A checked step to correct an engine Action's base date: verify the seal, write date, provenance and seal together, then recalculate | 1 | 🔲 [open] | 405h | gated | false | opus / high | FULL | bff-api, security | FR-17 | required before the renewal switch (uac-r2 2026-12-22: no other route exists); waits for the owner's decision on corrections; short shape to uac-r2 first; two passes; the closure record and the corrected date must never disagree without a trace |
| 406 | `CreateFamilyMembers` and `CreateRecord` via IP family wizard | 1 | 🔲 [open] | 405 | gated | true | opus / high | FULL | bff-api | FR-18 | build on the rules branch against IEngineRunConfirmation (IP branch 0eaf24e3ad); map 061 linksPending → rules.facts.links_pending and read unavailableFacts; constant caller-scoped caveat; commit re-reads background facts (uac-r2 2026-12-13) |
| 407 | `Notify` and `Email`-draft outcomes | 1 | ✅ [done] | 402 | W10a | true | sonnet / high | FULL | bff-api | FR-18 | rulings settled (notes/task-407-design-escalation.md); 421 map merged — was: 🔄 407a (Notify) ✅ merged into the rules branch (uac-r2 accepted pass 2 at 322e9da6d1; pre-deploy: #4168 role -Verify per environment; follow-ups #4264, #4265); 407b (email draft) next |
| 408 | Interactive preview and commit endpoints | 1 | ✅ [done] | 400, 403 | W11a | true | sonnet / xhigh | FULL | bff-api, endpoints | FR-16 | startable after deps |
| 408b | Action-to-right lock on sprk_event (part A; part B is 408b-1 and 408b-2) | 1 | ✅ [done] merged (uac-r2 accepted 3fc66ddf3b) | 408 | W11d | true | opus / high | FULL | bff-api, auth, dataverse, testing | 408 review F1; uac-r2 (2026-12-11) | split by uac-r2 2026-12-22 |
| 408b-1 | Close and confirm answer from the row's own engine right, cross-checked with its source Action | 1 | ✅ [done] merged into the IP module branch as PR #4523, 307d38130c | 409c, 405b | W11d | true | opus / high | FULL | bff-api, auth, testing | uac-r2 rulings 2026-12-22 | no deploy without the owner's go |
| 408b-2 | Interactive commit from the server's own right | 1 | 🔲 [open] **blocked**: owner decision on Q2; uac-r2 wants a short shape before code | 408b-1 | gated | true | opus / high | FULL | bff-api, auth, testing | FR-16; uac-r2 rulings 2026-12-22 | stays off; not a switch-on condition |
| 409 | Closure endpoints: quick, bulk quick, confirm | 1 | ✅ [done] | 401, 403 | W11b | true | sonnet / xhigh | FULL | bff-api, endpoints | FR-19, FR-23 | startable after deps — was: 🔲 [open] 409a (quick + bulk close) ✅ merged into the rules branch, incl. the K3 follow-up (Task origin, block plan, lone-member close with close mode/class; uac-r2 accepted 5c66134a4a); 409b (confirm route + confirmer record for 406) ✅ merged into the rules branch (uac-r2 access review complete at 62b98cdd18; owner 2026-12-12: confirm-mode members stay quick-closable until 408 interactive commit works); next: confirm re-runs DecideAssigneesAsync for blank slots only after 421 merges (scoped check) |
| 409c | Close checks the caller's Read/Write on the source Action before recording the completion Action | 1 | ✅ [done] merged as PR #4437, 16f9b560a2 | 409 | W11d | true | opus / high | FULL | bff-api, auth, testing | RightSourceWiringGuardTests precondition (uac-r2 2026-12-13) | unblocks 408b part B |
| 410 | Decision closures on the Decide lane (PCT national phase, pay-or-abandon) | 1 | 🔲 [open] | 405, 406, 409 | gated | true | opus / high | FULL | bff-api | FR-19, FR-23 | **blocked**: IP 064; ownership split with IP (see brief) |
| 411p | Office time zone column `sprk_officetimezone` (schema, writer-only, engine stamp, fail-closed reader) | 1 | ✅ [done] | 300, 305, 403 | W11b | true | sonnet / high | FULL | dataverse, fields, bff-api | FR-21, NFR-05 | owner approved 2026-12-14 — was: 🔄 [review] schema script + Pester, writer-only + guard tests, `ReadOfficeTimeZone`, and the engine stamp at create (roll calendar, else the plan's one zone; held items too; resume reads its release by id) done; awaiting uac-r2 review; schema not applied (DEV apply on the owner's go; notes/task-411p-office-timezone.md) |
| 411 | Miss sweep | 1 | ✅ [done] | 403 | W11b | true | sonnet / high | FULL | bff-api, job | FR-21 | **blocked**: needs 409a merged, 407a Notify, 421 map, sprk_officetimezone column (notes/task-411-design-decisions.md) |
| 412 | Reminder dispatch sweep | 1 | ✅ [done] | 306, 402, 418 | W11b | true | sonnet / xhigh | FULL | bff-api, job | FR-22 | 306 done; owner rulings 2026-12-22: digest reminders use the existing Daily Briefing list; a snooze is per person. Ships off; before switch-on: #4472, #4477, task 700. notes/task-412-design-decisions.md |
| 412b | IP action entry point `IpActionEntry` (IP raises an Action; enqueues the evaluate job) — built first under the number 412; renumbered 2026-12-22 | 1 | ✅ [done] | 401, 403 | W11b | true | opus / high | FULL | bff-api, auth | FR-04, FR-18 | PR #4387 (352e4e860d); notes/task-412b-ip-action-entry.md |
| 413 | Recalculation change sets, rollback and anchor-date recalculation | 1 | ✅ [done] | 403, 404 | W11b | true | opus / high | FULL | bff-api, job | FR-04, FR-17, FR-24 | startable after deps — was: ✅ merged into the rules branch: 413a-1, 413a-2, 413a-2b, 413a-3, 413a-4 (413a-4 uac-r2 pass 2 accepted c7cd41444b, merged 8125f9ec1c; full gates at 97de940450 2026-12-13). Master only after SpaarkeMaster 1.3.9.0 is imported on every H7c stamp |
| 413e | A checked, audited step puts the earlier release back in force together with a rollback (#4469) | 1 | 🔲 [open] | 413 | gated | false | opus / high | FULL | bff-api, job | FR-24 | nothing can trigger a rollback today (guarded); required before 413b lets anyone roll back a release, and 413b's preview and result say what will and will not be restored; not a renewal-switch condition; shape to uac-r2 first |
| 414 | Impact preview job | 1 | 🔲 [open] | 017, 303, 413 | W12a | true | opus / high | FULL | bff-api, job | FR-24 | 414a (PR 4535) and 414b (PR 4555, ccb136968f) merged, nothing deployed (2026-12-24); 414f design agreed (notes/task-414f-restricted-preview-design.md); uac-r2 agrees with the shape; the owner approved the job, its identity, the store and the write cap (2026-12-23) and added 414f, a preview per restricted family, before go-live (notes/rules-job-replan.md); **blocked** from 414c on: a live IP fact source on master |
| 415 | Docket build I: batch consumer and as-of-cutover evaluation | 1 | 🔲 [open] | 017, 109, 400, 402 | gated | true | opus / high | FULL | bff-api, job | FR-25 | **blocked**: 414c (notes/rules-job-replan.md); onboarding 040 + 056 + 063 on master |
| 416 | Docket build II: reconciliation diff and bulk apply | 1 | 🔲 [open] | 415, 417 | gated | true | opus / high | FULL | bff-api, job, dataverse | FR-23, FR-25 | **blocked**: WP-7 merged (U-07); onboarding 014/015/016 on master; #4471 solved; 405n on master; see notes/rules-job-replan.md |
| 417 | Bulk-entry contribution: `EngineRun` principal, parity corpus rows, MigrationGuard kind | 1 | 🔲 [open] | 300, 305 | gated | true | sonnet / xhigh | FULL | bff-api, dataverse, testing | FR-25 | **blocked**: onboarding 015 + 016 on master |
| 418 | Administrator settings service and admin endpoints | 1 | ✅ [done] | 303, 402 | W10b | true | opus / high | FULL | bff-api, endpoints, auth | FR-26, NFR-12 | startable after deps — was: ✅ merged into the rules branch (uac-r2 accepted f9ed9bb1e0; Docketing administrator Organization depth (a)-(c) and K-4 go with task 700) |
| 419 | Provenance and reporting-by-version endpoints | 1 | ✅ [done] | 112, 403 | W11a | true | sonnet / high | FULL | bff-api, endpoints | FR-27 | startable after deps |
| 420 | Timeline endpoint (projected on read) | 1 | ✅ [done] | 114, 400, 418 | W11a | true | sonnet / high | FULL | bff-api, endpoints | FR-20, FR-37 | startable after deps — was: ✅ merged into the rules branch (uac-r2 accepted pass 2 at 5b164ab536); family route 503 until an IP family source exists |
| 421 | Rule-defined Event task assignment (Assigned To / 1 / 2 from role fields) | 1 | ✅ [done] | 404, 418 | W11c | false | opus / high | FULL | bff-api, settings, testing | owner 2026-12-10 | done — was: ✅ merged into the rules branch (054a066b3b; uac-r2 access review complete at a805525208; post-EXPO gates re-run 2026-12-12). K3 follow-up (confirm fills blank assignee slots) uac-r2 accepted 72533f44f2, merged 97de940450 |
| 422 | Held field change accept endpoint (uac-r2 K1) | 1 | ✅ [done] | 404 | W11d | true | opus / high | FULL | bff-api, auth, endpoints, testing | uac-r2 K1 (2026-12-11) | uac-r2 accepted (2 passes); route unmapped until the K1 token/HMAC (413c) |
| 500 | Candidate Action contract, confirmation gate and dispositions | 1 | ✅ [done] | 115, 401 | W09 | true | sonnet / xhigh | FULL | bff-api | FR-28, FR-29 | startable after deps — was: ✅ core merged into the rules branch (500b holds the Dataverse adapters) |
| 500b | Candidate Dataverse adapters (payload column, catalog entry, create kind, store, recorder, resumer) | 2 | 🔲 [open] | 500 | W12a | true | opus / high | FULL | bff-api, auth, dataverse, job, testing | 500 decisions (2026-12-11) | part 1 merged (column, catalog, writer-only); create kind + store wait for the IP lineage (with 408b part B) |
| 501 | Review-queue backend and labelled examples | 1 | 🔲 [open] | 408, 500 | W12a | true | sonnet / xhigh | FULL | bff-api, endpoints | FR-33, FR-36 | startable after deps |
| 502 | USPTO ODP poller | 1 | 🔲 [open] | 209, 500 | W10c | true | sonnet / high | FULL | bff-api, job | FR-30 | poll schedule waits for U-12 |
| 503 | TSDR poller | 1 | 🔲 [open] | 502 | W11c | true | sonnet / high | FULL | bff-api, job | FR-30 | poll schedule waits for U-12 |
| 504 | Reconciliation sweep against office status | 1 | 🔲 [open] | 411, 503 | W12a | true | sonnet / high | FULL | bff-api, job | FR-30 | startable after deps |
| 505 | Office-notice detector and asset match | 2 | ✅ [done] | 209, 500 | gated | true | sonnet / xhigh | FULL | bff-api | FR-31 | **blocked**: IP 033 merged; PR #3907 settled |
| 506 | Field extraction service | 2 | ✅ [done] | 013, 210 | W08c | true | opus / high | FULL | bff-api, ai, document-intelligence | FR-32 | D-DK-17 recorded (U-02) |
| 507 | `DOCKET-INTERPRET` JPS Action and Binding definitions | 2 | ✅ [done] | 013, 209 | W08c | true | sonnet / high | STANDARD | ai, azure-openai | FR-33 | rows deployed in 710 |
| 508 | AI signal interpreter facade and deterministic checks | 2 | 🔲 [open] | 114, 500, 506, 507 | W10d | true | opus / high | FULL | bff-api, ai | FR-33 | startable after deps |
| 509 | Interpreter calibration and eval gate | 2 | 🔲 [open] | 012, 508 | W11c | true | opus / high | STANDARD | ai, testing | FR-32, FR-33, NFR-08 | thresholds per U-11 |
| 510 | Dual-path verification | 2 | ✅ [done] | 107, 500 | W10c | true | sonnet / high | FULL | bff-api | FR-34 | startable after deps |
| 511 | Docketing intake harness | 2 | 🔲 [open] | 409, 500 | W12a | true | sonnet / high | FULL | bff-api | FR-35 | intake-pipeline-r1 (harness only) |
| 512 | Top-10 jurisdiction signal-map coverage (draft content) | 2 | ✅ [done] | 203, 209 | W08b | true | sonnet / xhigh | STANDARD | migration, testing | FR-29 | startable after deps |
| 513 | Intake coverage and KPI reporting | 2 | 🔲 [open] | 501, 509 | W13b | true | sonnet / high | FULL | bff-api, endpoints | FR-29, FR-33 | startable after deps |
| 600 | Console docket review queue and three-part review card | 1 | 🔲 [open] | 501 | W13a | true | sonnet / high | FULL | frontend, react, fluent-ui | FR-36 | `/conflict-check` (SpaarkeAi) |
| 601 | Right and family timeline with provenance panel | 1 | ✅ [done] | 419, 420 | W12b | true | sonnet / high | FULL | frontend, react, fluent-ui | FR-12, FR-27, FR-37 | host placement with IP 041 |
| 602 | Closing UI: quick, bulk and confirm | 1 | ✅ [done] | 409 | W12b | false (shares `Spaarke.UI.Components/src/index.ts` with 601; run after 601) | sonnet / high | FULL | frontend, react, fluent-ui | FR-19 | startable after 409 |
| 603 | Decision wizard flows (PCT national phase, pay-or-abandon) | 1 | 🔲 [open] | 406, 410 | W14 | true | sonnet / xhigh | FULL | frontend, react, fluent-ui | FR-19 | IP 043 overlap resolved 2026-12-13: the engine owns the Decide-lane wizard UI (ownership-split §1-2); waits on 406, 410 |
| 604 | MCP read-only rules tools | 1 | ✅ [done] | 210, 408, 419 | W12c | true | sonnet / high | FULL | bff-api, endpoints | FR-38 | startable after deps |
| 605 | MCP simulate tool and date echo check | 1 | 🔲 [open] | 414, 418, 604 | W13b | true | opus / high | FULL | bff-api, auth | FR-38 | echo-check placement (spec gap) |
| 606 | Rules browser code page | 1 | ✅ [done] | 112, 210, 419 | W12b | true | sonnet / high | FULL | frontend, react, fluent-ui | FR-39 | startable after deps |
| 607 | Docketing administration code page | 1 | 🔲 [open] | 414, 418 | W13a | true | sonnet / high | FULL | frontend, react, fluent-ui | FR-26, FR-39 | startable after deps |
| 608 | Docket build review and apply UI | 1 | 🔲 [open] | 416, 607 | W14 | true | sonnet / high | FULL | frontend, react, fluent-ui | FR-25, FR-39 | startable after deps |
| 700 | Deploy Phase 1 schema and seeders to DEV | 1 | 🔲 [open] | 300, 301, 302, 303, 304, 306 | W09b | false | sonnet / high | STANDARD | deploy, dataverse, solution | FR-14, FR-15 | **owner OK** (live DEV change). With `sprk_docketreminder`, land its `restricted-content-owner-role.json` and `SecureBuRoleDepthAssertion` entries and their tests (uac-r2, 2026-12-22); hide Assign in its exported ribbon and remove `"live": false` from its `native-create-surfaces.json` entry. The order is in the POML's reminder-table constraint. The rows are owned by the restricted-content owner team, conditions with 412 (uac-r2 2026-12-22) |
| 701 | Deploy Phase 1 BFF spine to DEV (uac-r2 gate) | 1 | 🔲 [open] | 700, 306, 210, 301, 302, 305, 400–404, 407–409, 411–413, 418–420, 500–504, 604, 606 | W13c | false | sonnet / high | STANDARD | deploy, azure, bff-api | FR-13, FR-16–24, FR-26–30 | **owner OK**; request via uac-r2 gate session |
| 702 | Import the first US draft release into DEV | 1 | 🔲 [open] | 212, 701 | W14 | false | sonnet / high | STANDARD | deploy, dataverse | FR-12, FR-13 | **owner OK** (live DEV change) |
| 703 | Deploy Phase 1 client surfaces (Console + code pages) | 1 | 🔲 [open] | 600, 601, 602, 603, 606, 607, 608, 707 | W15 | false | sonnet / high | STANDARD | deploy, frontend | FR-19, FR-36, FR-37, FR-39 | **owner OK** (live DEV change) |
| 704 | USPTO credentials in Key Vault and poller enablement | 1 | 🔲 [open] | 502, 503, 701 | W14 | false | sonnet / high | STANDARD | deploy, azure, config | FR-30 | **owner** enters keys; U-12 terms |
| 705 | Phase 1 DEV verification and demo | 1 | 🔲 [open] | 018, 702, 703, 704, 707 | W16 | false | sonnet / high | STANDARD | integration-test, e2e-test | FR-16–27, FR-30 | owner runs the demo |
| 706 | Expose the rules MCP tools in the Copilot connector | 1 | 🔲 [open] | 604, 605, 707 | W15 | false | sonnet / high | STANDARD | deploy | FR-38 | **owner**: copilot-tenant R1–R8 |
| 707 | Deploy Phase 1 BFF drop 2 (IP integration, decisions, preview, build, simulate) | 1 | 🔲 [open] | 701, 405, 406, 410, 414, 415, 416, 417, 605 | W14 | false | sonnet / high | STANDARD | deploy, azure, bff-api | FR-18, FR-19, FR-24, FR-25, FR-38 | **owner OK**; uac-r2 gate |
| 710 | Deploy Phase 2 to DEV (JPS rows, flags, extraction resource, BFF, Console) | 2 | 🔲 [open] | 505–513, 705 | W17 | false | sonnet / high | STANDARD | deploy, azure, ai | FR-31–36 | **owner OK**; CU resource if chosen |
| 711 | Phase 2 DEV verification | 2 | 🔲 [open] | 710 | W18 | false | sonnet / high | STANDARD | integration-test, e2e-test | FR-28–36 | owner runs the demo |
| 090 | Project wrap-up (code-review, adr-check, `/test-diet`, docs, archive) | wrap-up | 🔲 [open] | all | W19 | false | opus / high | STANDARD | testing, deploy | — | all tasks done |

**Total: 109 tasks**:

| Phase | Count | Tasks |
|---|---|---|
| 0 | 22 | 001–018, 100, 103, 104, 204 |
| 1 | 75 | |
| 2 | 11 | 505–513, 710, 711 |
| Wrap-up | 1 | 090 |

**By workstream**:

| Workstream | Count | IDs |
|---|---|---|
| G — Phase 0 spikes | 18 | 001–018 |
| A — core | 16 | 100–115 |
| B — content | 13 | 200–212 |
| C — data | 7 | 300–306 |
| D — execution | 21 | 400–420 |
| E — intake | 14 | 500–513 |
| F — surfaces | 9 | 600–608 |
| Deploy and verify | 10 | 700–707, 710, 711 |
| Wrap-up | 1 | 090 |

**Rigor**: FULL 75 · STANDARD 31 · MINIMAL 3 (008, 010, 014). Tests-touching and `deletion`-tagged tasks run code-review + adr-check regardless (root CLAUDE.md §8).

**Tier**: opus 41 · sonnet 68 (sonnet xhigh: 003, 101, 110, 114, 209, 210, 408, 409, 412, 417, 500, 501, 505, 512, 603).

## Critical path

```
100 → 103 → 104 → 107 → 200 → 201 → 210 → 401 → 402 → 403 → 405 → 406 → 410 → 603 → 703 → 705 → 710 → 711 → 090
```

- External gates on the path:
  - 210 needs 302 (ontology sign-off, U-06);
  - 405 needs IP 062 and 063;
  - 406 needs IP 034, 036 and 037;
  - 410 needs IP 064.
- **Content chain**: 003 → 004 → 005 → 203 → 205/207/208 → 209 → 212 → 702.
- **Volume chain**: 014 → 015 → 016 → 017 (D-DK-19) → 414/415 → 416. It waits on onboarding 002, 003, 004, 014, 015, 016, 056, 063 and the WP-7 merge.

## High-risk items

| Task(s) | Risk | Mitigation in the brief |
|---|---|---|
| 103, 104, 107, 109, 113 | A date or rule-evaluation defect produces a wrong legal date | Opus; edge-case corpus (002) as the contract; property and mutation suites; engine, date-library and calendar versions stamped |
| 004, 203, 205–208 | Inferred closure groups close a live deadline; migrated content is mistaken for verified | Inferred closures in `confirm` mode until reviewed; assurance tier `migrated-draft` on every artifact; never labelled verified |
| 302, 305 | Policy-store coupling breaks Signals or Billing; `sprk_finalduedate` route opened by mistake | Reader-isolation test with seeding proof; user-route refusal test kept green; ontology sign-off before merge |
| 402, 403, 404, 413 | Executor duplicates or overwrites | Atomic claims (no `IIdempotencyService`); held changes; partial-state recording; seeding proofs on claim and held-change guards |
| 405, 406, 410 | IP module seam late or shaped differently | Gated on IP merges; escalate on contract drift; fixture-based tests until then |
| 415, 416, 417 | Bulk path without the WP-7 amendment; secure-record leakage | Hard gate on the WP-7 merge; row-6 second pass through the single path; EngineRun principal only |
| 418, 605 | Admin and simulate authorization | Opus; policy-store admin marker; 401/403 negatives in `tests/integration/auth/Rules/` |
| 505 | PR #3907 collides on `CommunicationService.cs` | Detector registered in `CommunicationModule.cs` only; `/conflict-check`; rebase after #3907 |
| 506, 508, 509 | AI misclassification or leakage | Never green; quote verification; post-checks force red; ids-only logs; Null-Object kill switch; eval ratchet |
| 017 | Build host outside the BFF needed | Owner approved a separate Container Apps Job 2026-12-23 (D-DK-19) |
| 210 | Module and endpoint skeleton becomes a merge hotspot | Created once, with one stub per area; later tasks edit only their area file |

## Parallel Execution Plan

Waves follow the dependency DAG. A task whose gate is external ("gated" or "blocked") joins the first wave after its gate opens. Concurrency is capped by `.claude/settings.json`; if the cap is lower than a wave, split it in the order listed.

```
Wave 1  — W01a (8): 001, 002, 003, 007, 010, 011, 012, 014 · W01b (1): 100      — prereq: none
Wave 2  — W02a (3): 101, 102, 103 · W02b (4): 004, 008, 009, 013 · W02c (1): 300  — prereq: Wave 1
          gated: 015 (onboarding 002)
Wave 3  — W03a (4): 104, 105, 106, 115 · W03b (3): 302, 303, 305 · W03c (1): 005
          gated: 016 (owner perf env)
Wave 4  — W04a (3): 107, 110, 112 · W04b (2): 203, 204 · W04c (1): 304
          gated: 417 (onboarding 015/016), 306 (after 016)
Wave 5  — W05a (3): 108, 109, 111 · W05b (2): 200, 400 · W05c (1): 208
Wave 6  — W06a (3): 113, 114, 201 · W06b (3): 205, 206, 207
          gated: 017 (after 016 + onboarding 014)
Wave 7  — W07a (2): 202, 210 · W07b (1): 209                    blocked: 211 (U-13)
Wave 8  — W08a (2): 401, 301 · W08b (2): 212, 512 · W08c (2): 506, 507
Wave 9  — W09 (2): 402, 500 · W09b (1): 700 (deploy)
Wave 10 — W10a (3): 403, 404, 407 · W10b (1): 418 · W10c (2): 502, 510 · W10d (1): 508
          gated: 415 (414c + onboarding 040/056/063), 505 (IP 033, PR #3907)
Wave 11 — W11a (3): 408, 419, 420 · W11b (4): 409, 411, 412, 413 · W11c (2): 503, 509
          gated: 405 (IP 062/063), 416 (WP-7 + onboarding 014–016)
Wave 12 — W12a (4): 414, 501, 504, 511 · W12b (3): 601, 602, 606 · W12c (1): 604
          gated: 406 (IP 034/036/037)
Wave 13 — W13a (2): 600, 607 · W13b (2): 605, 513 · W13c (1): 701 (deploy)
          gated: 410 (IP 064)
Wave 14 — 603, 608, 702 (deploy), 704 (deploy), 707 (deploy)
Wave 15 — 703 (deploy), 706 (deploy), 018
Wave 16 — 705
Wave 17 — 710 (deploy)
Wave 18 — 711
Wave 19 — 090 (wrap-up)
blocked (owner): 006 (U-10), 211 (U-13)
```

## Parallel Execution Groups

Tasks in the same group can run at the same time once their prerequisites are met.

| Group | Tasks | Prerequisite | Files touched | Safe to parallelize | Goal-eligible |
|-------|-------|--------------|---------------|---------------------|---------------|
| W01a | 001, 002, 003, 007, 010, 011, 012, 014 | none | Separate files: `content/docketing/schema/` (001), `content/docketing/golden/date-edge-cases/` (002), `src/server/tools/Spaarke.Rules.Migration/` + `content/docketing/migration/reports/` (003), and one note each. Only 001 writes `content/docketing/README.md`; 003 does not touch `Spaarke.sln` | ✅ Yes | NO (exploratory spikes; no single machine end state) |
| W01b | 100 | none | `src/server/shared/Spaarke.Rules/`, `tests/unit/Spaarke.Rules.Tests/`, `Spaarke.sln`, `tests/Spaarke.ArchTests/` (one new file) | ✅ Yes | NO (single task) |
| W02a | 101, 102, 103 | 001, 100 (+002 for 103) | `Spaarke.Rules/Model/Rule*` + `Canonical/` (101), `Model/Catalog*` + `Model/SignalMap*` + `Model/Parameters*` (102), `Dates/` (103); test subfolders match | ✅ Yes | **YES** |
| W02b | 004, 008, 009, 013 | 001 / 003 / 012 | Migration tool `Assemble/` + `content/docketing/drafts/spike/` (004); one note each (008, 009, 013) + `tests/eval/docketing-extraction/` (013) | ✅ Yes | NO (analysis; owner and ontology inputs) |
| W02c | 300 | 010 | `scripts/rules/Deploy-RulesEventSchema.ps1`, `docs/data-model/sprk_event-related-tables.md` | ✅ Yes | NO (single task) |
| W03a | 104, 105, 106, 115 | W02a | `Calendars/` (104), `Validation/` (105), `Plans/` (106), `SignalMap/` (115) | ✅ Yes | **YES** |
| W03b | 302, 303, 305 | 009 / 300 | Separate scripts; 302 `Services/Signals/RuleDomain.cs` + `PolicyRuleDomains.cs` + `docs/data-model/sprk_ruleset.md`; 303 new table doc; 305 the events write path (`Services/Events/`) | ✅ Yes | NO (ontology sign-off; write-path invariants) |
| W03c | 005 | 002, 004 | Migration tool `Reports/`, `notes/migration-spike.md` | ✅ Yes | NO (owner schema acceptance) |
| W04a | 107, 110, 112 | W03a, 011 | `Evaluation/` (107), `Analysis/Structural*` (110), `Explanation/` (112) | ✅ Yes | NO (107 is high-judgment evaluator work) |
| W04b | 203, 204 | 005 / 104 | Migration tool `Taxonomy/` + `content/docketing/drafts/` (203); `content/docketing/calendars/` (204) | ✅ Yes | NO (2 tasks; content judgment) |
| W04c | 304 | 302 | Control plane `Handlers/AppConfigSeed/` | ✅ Yes | NO (single task) |
| W05a | 108, 109, 111 | 107 | `Evaluation/RuleTypes/{Watch,FieldDerivation,Notice}*` (108), `Evaluation/RuleTypes/CycleSchedule*` (109), `Analysis/Overlap*` + `Cycles*` (111) | ✅ Yes | NO (opus judgment) |
| W05b | 200, 400 | 105, 107 / 011 | `src/server/tools/Spaarke.Rules.Cli/` (200); `Services/Rules/Facts/` (400) | ✅ Yes | NO (2 tasks) |
| W05c | 208 | 107, 203, 204 | `content/docketing/rules/US/DES/`, `catalog/US-DES.json` | ✅ Yes | NO (content) |
| W06a | 113, 114, 201 | 107, 109 / 108 / 200 | `tests/unit/Spaarke.Rules.Tests/Properties/` + `Mutation/` (113), `Timeline/` (114), CLI `Bundle/` (201) | ✅ Yes | **YES** |
| W06b | 205, 206, 207 | 203, 204, core rule types | `content/docketing/rules/US/PAT/` + `catalog/US-PAT.json` (205), `rules/US/PAT-MAINT/` + `catalog/US-PAT-MAINT.json` (206), `rules/US/TM/` + `catalog/US-TM.json` (207) | ✅ Yes | NO (legal content judgment) |
| W07a | 202, 210 | 113, 201 / 107, 201, 302 | `.github/workflows/rules-content-ci.yml` (202); `Services/Rules/Store/`, `Infrastructure/DI/RulesModule*.cs`, `Api/Rules/RulesEndpoints.cs`, `Program.cs` one line (210) | ✅ Yes | NO (2 tasks; CI hot path) |
| W07b | 209 | 205, 207, 208 | `content/docketing/signal-map/US-*.json`, `tests/fixtures/docketing/signals/` | ✅ Yes | NO (single task) |
| W08a | 401, 301 | 210, 400 / 102, 210, 300 | `RulesModule.Evaluation.cs` + `Services/Rules/Evaluation/` (401); `RulesModule.Catalog.cs` + `Services/Rules/Catalog/` + `scripts/rules/Deploy-RulesEventTypeSchema.ps1` (301) | ✅ Yes | NO (2 tasks; mixed) |
| W08b | 212, 512 | content tasks | `content/docketing/releases/` (212); `content/docketing/signal-map/{EP,WO,CN,…}*.json` (512) | ✅ Yes | NO (content) |
| W08c | 506, 507 | 013, 210 / 013, 209 | `Services/Ai/PublicContracts/IDocketExtractionAi*` + `Services/Rules/Intake/Extraction/` + `RulesModule.Extraction.cs` (506); `DOCKET-INTERPRET` JPS definitions at the JPS guide's path (507) | ✅ Yes | NO (AI) |
| W09 | 402, 500 | 401 / 115, 401 | `RulesModule.Executor.cs` + `Services/Rules/Execution/Core/` (402); `RulesModule.Intake.cs` + `Services/Rules/Intake/Gate/` (500) | ✅ Yes | NO (executor judgment) |
| W09b | 700 | 300–304 | DEV environment | ❌ No (live change) | NO (deploy) |
| W10a | 403, 404, 407 | 402 | `Execution/Outcomes/Events*` + `RulesModule.EventOutcomes.cs` (403); `Outcomes/Fields*` + `RulesModule.FieldOutcomes.cs` (404); `Outcomes/Notify*` + `RulesModule.NotifyOutcomes.cs` (407) | ✅ Yes | NO (opus executor work) |
| W10b | 418 | 303, 402 | `Services/Rules/Admin/`, `RulesAdminEndpoints.cs`, `RulesModule.Admin.cs` | ✅ Yes | NO (auth) |
| W10c | 502, 510 | 209, 500 / 107, 500 | `Services/Rules/Connectors/` + `RulesModule.Connectors.cs` (502); `Services/Rules/Intake/DualPath/` + `RulesModule.DualPath.cs` (510) | ✅ Yes | NO (external API) |
| W10d | 508 | 506, 507, 500 | `Services/Ai/PublicContracts/DocketSignalInterpreter*`, `RulesModule.Interpreter.cs` | ✅ Yes | NO (AI) |
| W11a | 408, 419, 420 | 403 / 112 / 114, 418 | `RulesInteractiveEndpoints.cs` (408), `RulesProvenanceEndpoints.cs` (419), `RulesTimelineEndpoints.cs` (420), each with its own service folder and module area | ✅ Yes | **YES** |
| W11b | 409, 411, 412, 413 | 403 / 306, 418 / 404 | `RulesClosureEndpoints.cs` (409); `Sweeps/Miss*` (411); `Sweeps/Reminder*` (412); `Recalculation/` (413); each its own module area | ✅ Yes | NO (413 opus; Decision Record writes) |
| W11c | 503, 509 | 502 / 508 | `Connectors/Tsdr/` (503); `tests/eval/docketing-interpreter/` + calibration content (509) | ✅ Yes | NO (2 tasks; AI) |
| W12a | 414, 501, 504, 511 | various | `ImpactPreview/` (414), `Intake/ReviewQueue/` + endpoints (501), `Sweeps/Reconciliation*` (504), `Services/Intake/Harnesses/Docketing/` (511) | ✅ Yes | NO (414 opus; mixed) |
| W12b | 601, 602, 606 | 419, 420 / 409 / 112, 210, 419 | `Spaarke.AI.Widgets/.../DocketTimelineWidget*` + registration (601); `Spaarke.UI.Components/.../DocketClosing/` (602); `src/solutions/RulesBrowser/` (606) | ✅ Yes | NO (frontend visual judgment) |
| W12c | 604 | 210, 408, 419 | `Api/Mcp/LegalOperations/Rules/` | ✅ Yes | NO (single task) |
| W13a | 600, 607 | 501 / 414, 418 | `Spaarke.AI.Widgets/.../DocketReviewQueueWidget*` + registration (600; after 601 in W12); `src/solutions/DocketingAdmin/` (607) | ✅ Yes | NO (frontend) |
| W13b | 605, 513 | 604, 414, 418 / 501, 509 | `Api/Mcp/LegalOperations/Rules/SimulateRuleChangeTool.cs` + echo check (605); `Services/Rules/Intake/Metrics/` (513) | ✅ Yes | NO (auth) |
| W13c | 701 | Phase 1 BFF spine | DEV | ❌ No (live) | NO (deploy) |

Waves 14–19 hold UI, deploy and verification tasks. They run serially or as listed, and none is goal-eligible: each is deploy-tagged, owner-gated, frontend-judgment or a single task.

### Goal conditions for eligible groups

```
W02a — goal-eligible: YES
  goal-condition: "All of the following hold in this session: (1) Every task in Wave 2 group W02a (101, 102, 103) shows its acceptance criteria passing via transcript output — `dotnet test tests/unit/Spaarke.Rules.Tests` exits 0 and `dotnet build src/server/shared/Spaarke.Rules` exits 0 with 0 warnings; (2) each task's Step 9.5 gates (code-review + adr-check) have been RUN and their full findings surfaced in the transcript; (3) git status shows only the group's expected file changes under src/server/shared/Spaarke.Rules/, tests/unit/Spaarke.Rules.Tests/ and projects/spaarke-rules-engine-r1/. OR: a BLOCKED.md exists under projects/spaarke-rules-engine-r1/ documenting a root-CLAUDE.md §6 escalation, shown in transcript. Stop after 18 turns if neither state is reached."

W03a — goal-eligible: YES
  goal-condition: "All of the following hold in this session: (1) Every task in group W03a (104, 105, 106, 115) shows its acceptance criteria passing via transcript output — `dotnet test tests/unit/Spaarke.Rules.Tests` exits 0, including every case under content/docketing/golden/date-edge-cases/ that 104 claims; (2) each task's Step 9.5 gates (code-review + adr-check) have been RUN and their full findings surfaced in the transcript; (3) git status shows only the group's expected file changes. OR: a BLOCKED.md exists under projects/spaarke-rules-engine-r1/ documenting a root-CLAUDE.md §6 escalation, shown in transcript. Stop after 24 turns if neither state is reached."

W06a — goal-eligible: YES
  goal-condition: "All of the following hold in this session: (1) Every task in group W06a (113, 114, 201) shows its acceptance criteria passing via transcript output — `dotnet test tests/unit/Spaarke.Rules.Tests` exits 0, and `dotnet run --project src/server/tools/Spaarke.Rules.Cli -- build-bundle` run twice prints the same content hash; (2) each task's Step 9.5 gates (code-review + adr-check) have been RUN and their full findings surfaced in the transcript; (3) git status shows only the group's expected file changes. OR: a BLOCKED.md exists under projects/spaarke-rules-engine-r1/ documenting a root-CLAUDE.md §6 escalation, shown in transcript. Stop after 18 turns if neither state is reached."

W11a — goal-eligible: YES
  goal-condition: "All of the following hold in this session: (1) Every task in group W11a (408, 419, 420) shows its acceptance criteria passing via transcript output — `dotnet build src/server/api/Sprk.Bff.Api/` exits 0 and `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter FullyQualifiedName~Rules` exits 0; (2) each task's Step 9.5 gates (code-review + adr-check) have been RUN and their full findings surfaced in the transcript, and each task's notes record the publish-size delta (≤ 60 MB total); (3) git status shows only the group's expected file changes. OR: a BLOCKED.md exists under projects/spaarke-rules-engine-r1/ documenting a root-CLAUDE.md §6 escalation, shown in transcript. Stop after 18 turns if neither state is reached."
```

## Open questions → blocked tasks

| Question | What it decides | Blocks | Decided by |
|---|---|---|---|
| U-02 D-DK-17 extraction engine | Content Understanding vs JPS structured outputs | 506, 508, 509 acceptance numbers; CU resource in 710 | Task 013 (owner approves any CU resource) |
| U-03 D-DK-19 build host | **Decided 2026-12-23**: a separate Container Apps Job, outside the BFF | 414, 415, 416 (re-plan for the host); 707 | Owner, task 017 |
| U-04 Write identity for interactive writes | Interference design, throttling budget split | 408 identity choice (escalation trigger), 415/416 throttling | Tasks 016/017 (M5) and 018 (M9) |
| U-05 D-DK-12 field-write trust order | Allow-list and trust order details | 404 (and 413 held-change rules) | Task 010 proposes; owner decides |
| U-06 Ontology agreements | Official scope, record-time columns, domain-conditional required columns, D-27/D-63 | 302, 303, 305 merge; 210 (Official scope) | Task 009 + ontology owner |
| U-07 Write-path agreement (settled Path B; WP-7 approval pending) | Bulk entry for engine runs | 416 (hard gate on WP-7 merge), 417 | onboarding 010 + field-mapping-r1 review + owner |
| U-08 Field Mapping purpose key | Profile selection per purpose | 406 | IP module task 034 |
| U-09 Block id | `sprk_EventSet` vs block-id column | 300 (block columns), 403 | Task 010 |
| U-10 Excel rules report | Reconciliation step 11 | 006 only | Owner supplies the report |
| U-11 Interpreter minimum sample and thresholds | FR-33 acceptance numbers | 509 | Task 013 proposes; 509 calibrates |
| U-12 USPTO ODP/TSDR terms and rate limits | Poll schedule | 502, 503 (schedule config), 704 | Owner / USPTO terms review |
| U-13 Historical dockets | FR-12 differential test | 211 only | Owner or a design partner |
| U-14 Contentious proceedings (55) and domain names (59) in the US pack? | FR-11 coverage targets, FR-12 scope | 203 (coverage targets), 205, 207 | Owner |
| U-15 IP fact contract asks (milestones, null semantics, legacy-review facts) | FR-04 milestone/anchor acceptance, FR-03 null semantics | 108, 413 (live acceptance; fixtures meanwhile), 400 | IP module session + owner |
| IP OQ-1 transport / OQ-2 engine caller identity / OQ-3 `dates.expiry` writer / OQ-4 creating-Action codes / OQ-6 monitor-only / OQ-8 renewal undo state / OQ-9 stage codes in static analysis | Seam shape and security | 405 (OQ-1, OQ-2, OQ-3, OQ-6, OQ-8), 205/207 (OQ-3, OQ-4), 110 (OQ-9) | IP module session; OQ-2 needs owner (security) |

## FR coverage check

| FR | Tasks |
|---|---|
| FR-01 | 001, 101, 105 |
| FR-02 | 002, 007, 103, 104, 204 |
| FR-03 | 011, 106, 107, 113, 400 |
| FR-04 | 001, 107, 108, 109, 206, 405, 413 |
| FR-05 | 004, 010, 107, 205, 403 |
| FR-06 | 102, 110, 203, 209, 301 |
| FR-07 | 102, 108, 109, 207, 403, 405 |
| FR-08 | 110, 111 |
| FR-09 | 106, 112 |
| FR-10 | 200, 201, 202, 212 |
| FR-11 | 003, 004, 005, 006, 203 |
| FR-12 | 203, 205, 206, 207, 208, 211, 212, 601 |
| FR-13 | 009, 201, 210, 302, 702 |
| FR-14 | 300, 305 |
| FR-15 | 009, 301, 302, 303, 304, 700 |
| FR-16 | 018, 408 |
| FR-17 | 010, 401, 402, 404, 413 |
| FR-18 | 400, 403, 404, 405, 406, 407 |
| FR-19 | 409, 410, 602, 603 |
| FR-20 | 114, 420 |
| FR-21 | 411 |
| FR-22 | 306, 412 |
| FR-23 | 409, 410, 416 |
| FR-24 | 017, 303, 413, 414 |
| FR-25 | 015, 017, 415, 416, 417, 608 |
| FR-26 | 303, 418, 607 |
| FR-27 | 419, 601 |
| FR-28 | 500 |
| FR-29 | 012, 102, 115, 209, 500, 512, 513 |
| FR-30 | 502, 503, 504, 704 |
| FR-31 | 505 |
| FR-32 | 012, 013, 506, 509 |
| FR-33 | 012, 501, 507, 508, 509, 513 |
| FR-34 | 510 |
| FR-35 | 511 |
| FR-36 | 501, 600 |
| FR-37 | 114, 420, 601 |
| FR-38 | 604, 605, 706 |
| FR-39 | 606, 607, 608 |
| FR-40 | 001–018 |

**Unmapped FRs: none.** NFRs: NFR-01 (100, 113), NFR-02 (018, 408), NFR-03 (014–017), NFR-04 (017, 416), NFR-05 (104, 411), NFR-06 (402, 415), NFR-07 (403, 419), NFR-08 (506, 509), NFR-09 (506, 508), NFR-10 (113, 202), NFR-11 (007, every BFF task), NFR-12 (418, 605), NFR-13 (600–608).
