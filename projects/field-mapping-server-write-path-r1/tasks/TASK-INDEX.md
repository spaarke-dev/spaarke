# TASK-INDEX — field-mapping-server-write-path-r1

> **Generated**: 2026-10-19 by `/project-pipeline` · 43 tasks · Source: [spec.md](../spec.md) · [plan.md](../plan.md)
> Execute every task via `task-execute` (root CLAUDE.md §4). Status: 🔲 not started · 🔄 in progress · ✅ done · ⛔ blocked

## Phase 1 — W1 Canonical engine and configuration

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 001 | [Promote canonical mapping engine](001-promote-canonical-mapping-engine.poml) | FR-01 | sonnet / high | FULL | W1-A | — | ✅ |
| 002 | [Fill-only applier + pair/protected target guard](002-fill-only-applier-and-target-guard.poml) | FR-02, FR-05e | sonnet / high | FULL | W1-B | 001 | ✅ |
| 003 | [Mapping-source resolver + Read-as-caller probe](003-mapping-source-resolver-and-read-probe.poml) | FR-03, FR-04 | opus / high | FULL | W1-B | 001 | ✅ |
| 004 | [Config cleanup: mode column, dormant columns, seeder #1318](004-config-cleanup-mode-column-dormant-seeder.poml) | FR-05a-c | sonnet / high | FULL | W1-B | 001 | ✅ |
| 005 | [`sprk_syncmode` read + migration script](005-syncmode-read-and-migration-script.poml) | FR-05d | sonnet / high | FULL | W1-C | 001 | ✅ |
| 006 | [Remove OOB businessunit→sprk_matter map](006-remove-oob-businessunit-matter-entitymap.poml) | FR-05f | sonnet / medium | STANDARD | W1-C | — | ✅ |

## Phase 2 — W2 Unified `RecordCreationService`

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 010 | [W2 coordination gate (UAC-r2, ontology-r1)](010-w2-coordination-gate.poml) | NFR-08 | sonnet / medium | MINIMAL | W2-gate | — | ✅ |
| 011 | [Extract `CallerWriteAuthorization` (pure move)](011-extract-caller-write-authorization.poml) | FR-08 | opus / xhigh | FULL | none | 010 | ✅ |
| 012 | [Per-table rules registry](012-per-table-rules-registry.poml) | FR-11 | opus / high | FULL | W2-A | 010 | ✅ |
| 013 | [Service Create mode: principals, pipeline, refusals](013-record-creation-service-create-pipeline.poml) | FR-06, FR-07, FR-12 | opus / xhigh | FULL | none | 011, 012 | ✅ |
| 014 | [Mapping step + merged-payload authorization](014-mapping-step-and-merged-payload-authz.poml) | FR-06, FR-08 | opus / xhigh | FULL | none | 002, 003, 013 | ✅ |
| 015 | [Record-first owner + search-index default](015-record-first-owner-and-search-index.poml) | FR-09, FR-10 | opus / high | FULL | none | 014 | ✅ |
| 016 | [Repair mode](016-repair-mode.poml) | FR-14 | opus / high | FULL | none | 015 | ✅ |
| 017 | [Re-point route, chat and decision callers](017-repoint-route-chat-decision-callers.poml) | FR-13 | opus / high | FULL | none | 016 | ✅ |
| 018 | [Office quick-create adapter; delete Office service](018-office-quick-create-adapter.poml) | FR-13, FR-12 | opus / high | FULL | none | 016 | ✅ |
| 039 | [Server-owned search index (#2399)](039-server-owned-search-index.poml) | FR-38 | sonnet / high | FULL | none | 017 | ✅ |
| 019 | [W2 deploy, live checks, adversarial review](019-w2-deploy-and-adversarial-review.poml) | NFR-01, NFR-05 | sonnet / high | FULL | none | 017, 018, 039 | ✅ |
| 041 | [Index routing follows the content type (#2502)](041-content-type-index-routing.poml) | FR-40 (FR-10, FR-38) | opus / high | FULL | none | 019, 039 | ✅ (#2541, 249809ce0b) |
| 042a | [#2483 window characterization (tests only; lands alone)](042a-stamp-before-owner-characterization.poml) | FR-41 | sonnet / high | STANDARD | none | none | ✅ (#2521) |
| 042b | [Derive the stamp before the owner (#2483, DI-009)](042b-stamp-before-owner-fix.poml) | FR-41 | opus / high | FULL | none | 042a, 019 | ✅ (#2562, 0d4aa87ee0) |
| 042c | [Signal / DR core record: caller AppendTo + core first in the owner question (#2561, DI-019)](042c-core-record-owner-and-appendto.poml) | FR-41 | opus / high | FULL | none | 042b | ✅ [done] PR #2569 merged 2026-11-05 (D-204 refusal) |
| 043 | [A Document is a field-mapping source (owner 2026-11-04)](043-document-as-mapping-source.poml) | FR-03, FR-04, FR-19 | opus / high | FULL | none | 031 | ✅ [done] merged into the work branch 2026-11-05 (18361d7dcc) |
| 044 | [Core pair written whole, only by the server and the ledger writers: field security (owner 2026-11-04)](044-core-pair-server-only-field-security.poml) | FR-41 | opus / high | FULL | none | 042c; dev import gated on the owner's go in UAC-r2's session | ✅ [done] master via #2617 (cc11294300, 2026-11-07); dev deploy in UAC-r2's batch  |
| 045 | [Regarding pair always complete and propagated: inventory + design first (owner 2026-11-04)](045-regarding-pair-complete-and-propagated.poml) | FR-23, FR-41 | opus / high | FULL | none | 042c, 044; part B after owner approval | 🔄 design approved (Q1–Q12). 045a, 045b and 045c are on master. 045d closed on the work branch (0af492ed1c; fixture 24bfd4a8e3; closed 2026-11-13); 045e closed on the work branch (1c59df2ffc, 2026-11-13); 045f closed on the work branch (40c5e85d48, 2026-11-13) ([pair agrees with core](045e-invoice-family-pair-agrees-with-core.poml), owner 2026-11-13, #2772) |
| 045d | [Invoice-family rows re-derive their five resolver fields on a generic create and on a core-lookup move (Q8 (a))](045d-invoice-family-rederive.poml) | FR-23, FR-41 | opus / high | FULL | none | 045a, 045b, 045c | ✅ [done] merged into the work branch 2026-11-13 (0af492ed1c; fixture 24bfd4a8e3; UAC-r2 PASS, ebilling-r1 PASS) |
| 045e | [Invoice family: a regarding pair that disagrees with the core lookup is refused (#2772)](045e-invoice-family-pair-agrees-with-core.poml) | FR-23, FR-41 | opus / high | FULL | none | 045d | ✅ [done] merged into the work branch 2026-11-13 (1c59df2ffc; task/fm-045e 14a98aadb9; ebilling-r1 PASS, UAC-r2 PASS) |
| 045f | [The regarding record URL names the row's own regarding record on every pair table; readers open only a same-origin record URL](045f-regarding-record-url-canonical-on-every-pair-table.poml) | FR-23, FR-41 | opus / high | FULL | 045f | 045e | ✅ [done] merged into the work branch 2026-11-13 (server 40c5e85d48, client baf8a069dd; UAC-r2 PASS, ebilling-r1 PASS); deploy part B bundles before or with this BFF |
| 045g | [Invoice family: a filed invoice is never moved; children name their invoice's core record; a line's invoice is not cleared (EB-D-231, #2794)](045g-invoice-family-never-moved-children-match-invoice.poml) | FR-23, FR-41 | opus / high | FULL | none | 045e, 045f | ✅ [done] merged into the work branch 2026-11-13 (442ee6d0b3; ebilling-r1 PASS, UAC-r2 PASS); own PR to master |
| 046 | [Feature permission matrix, proposed role changes (UAC-r2), role guard (owner 2026-11-04)](046-feature-permission-matrix-and-role-guard.poml) | FR-08, FR-26 | opus / high | FULL | none | 031, 042c | ✅ [done] merged into the work branch 2026-11-05 (0b0edfbe35); role changes in 046b |
| 046b | [Owner's role rulings on 046's gaps: role files + apply script; writer-only rule at role level; standalone add-ons checked alone (owner 2026-11-05)](046b-role-changes-apply-script-and-standalone-add-ons.poml) | FR-08, FR-26 | opus / high | FULL | none | 046; live apply by UAC-r2 under the owner's go | ✅ [done] master via #2592 (c5aa7ab6cd, 2026-11-06); additions and R1 applied on dev |
| 046c | [Basic User is read-only on Spaarke tables: role file, -Remove, guard (owner 2026-11-06)](046c-basic-user-read-only-on-spaarke-tables.poml) | FR-08, FR-26 | opus / high | FULL | none | 046b; live removal by UAC-r2 under the owner's go | ✅ repo side on master via #2610 (fb5738b60d); applied on dev 2026-11-07 (owner go in fm session; G17 03:33:12Z, R3 80 removals 03:36:46Z, both -Verify PASS; UAC-r2 2 h watch to 05:40Z); was: dev apply (G17, then -Remove -Gap R3) waits for the owner's go |
| 048 | [Signal, Decision Record and Budget Revision changed only by their writers: generic update tools refuse them (owner 2026-11-04, D-204 extended)](048-writer-only-tables-refused-by-generic-updates.poml) | FR-41 | opus / high | FULL | none | 042c | ✅ [done] PR #2570 merged 2026-11-05 (0f53e053bf) |
| 049 | [Create path within NFR-02: concurrent caller checks, assigned-access grant after the response (owner 2026-11-05)](049-create-path-latency-nfr02.poml) | NFR-02 | opus / high | FULL | none | 021, 042c | ✅ [done] master via #2599 (20669df6a9, 2026-11-06); dev deploy via UAC-r2 |
| 049b | [Create path: when the maker is the root's Assigned To, grant only the maker inline and queue the other subjects (UAC-r2 ruling 2026-11-06)](049b-create-path-maker-only-inline-grant.poml) | NFR-02 | opus / high | FULL | none | 049 | ✅ [done] master via #2619 (d53d67f604, 2026-11-07); dev deploy in the next window |
| 049c | [Create path within NFR-02, round 2: cut the pre-create steps (owner 2026-11-07)](049c-create-path-speed-up.poml) | NFR-02 | opus / high | FULL | none | 049, 049b | ✅ [done] master via #2624 (23567b2f93, 2026-11-07); verify-suites PASS (Arch 1998, BFF 7097/0); publish +5,534 B (39.26 MB); UAC-r2 approved; dev deploy next window, then the live re-measure (owner go) |

## Phase 3 — W3 Product creators onto the service

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 020 | [Child-records route: Matter, Project, `mappingSource`](020-child-records-route-matter-project.poml) | FR-15 | opus / high | FULL | none | 019 | ✅ (#2551, aef86b89f7) |
| 021 | [Matter wizard (reference) + latency before/after](021-matter-wizard-migration.poml) | FR-16, NFR-02 | sonnet / high | FULL | W3-wizards | 020, 041 | 🔄 code done and merged into the work branch 2026-11-08 (deafbd328c; `task/fm-021` ffd2336afc). NFR-02 re-measure r3 +1288 ms; owner: the verdict is taken in UAT. Left: next PR to master, then UAC-r2 deploys the wizard (owner go) and the live check |
| 022 | [Project wizard (incl. secure Project)](022-project-wizard-migration.poml) | FR-16, FR-15 | opus / high | FULL | W3-wizards | 021, 041 | ✅ on the work branch (merge 10655f4dfe, `task/fm-022-6` 152ba139c9; rounds 1–6, two adversarial passes, UAC-r2 OK 2026-11-09). Not yet on master. K4 → DI-024 #2648 |
| 022b | [Mapping from a Restricted source; document access permission set in the create](022b-restricted-mapping-source.poml) | FR-16, FR-08 | opus / high | FULL | W3-wizards | 022 round 2 | ✅ on the work branch (merge 88ef973e52, `task/fm-022b` 908e22e8c1; two Opus adversarial passes; UAC-r2 approved 2026-11-12, including the read-only `SecureRootInheritance` floor). on master via #2768 (d8b53ec0c3). Repair and push → 022c |
| 022c | [Restricted source rule for Repair and the field-mapping push (#2738)](022c-restricted-source-repair-and-push.poml) | FR-16, FR-08 | opus / high | FULL | W3-wizards | 022b | ✅ on the work branch (merge 74556c46df, `task/fm-022c` c16fd78e03; Opus pass + Sonnet re-check; UAC-r2 PASS 2026-11-12). Also: access columns are never mapping targets (UAC-r2 ruling). on master via #2768 (d8b53ec0c3) |
| 023 | [Event wizard](023-event-wizard-migration.poml) | FR-16 | sonnet / high | FULL | W3-wizards | 022, 041 | 🔄 code merged on the work branch (merge 323f37b799, `task/fm-023` 749696effd; Opus pass, fix round 1). On master via #2875 (merge 3df5ee9e3f, 2026-11-17); `sprk_createeventwizard` live on dev from it (UAC-r2, 14:24Z; rollback bundle kept). Live check PASS 2026-11-23 (two events; notes/task-023-notes.md). Left: the owner's dark-mode look (Spaarke theme set to dark). DI-031 #2874 |
| 024 | [To Do wizard](024-todo-wizard-migration.poml) | FR-16 | sonnet / high | FULL | W3-wizards | 023, 041 | 🔄 code merged on the work branch 2026-11-23 (869c6cf494; task/fm-024 fca6adcf22); review + gates pass. On master via #3031 (57a68b06c5) and the Assignee fix #3041 (2566d561e0, 2026-11-24); `sprk_createtodowizard` live on dev from 2566d561e0. Live check PASS 2026-11-24 (notes/task-024-notes.md). Left: the owner's dark-mode look (Spaarke theme set to dark). DI-039 #3039 |
| 025 | [Invoice wizard](025-invoice-wizard-migration.poml) | FR-16 | sonnet / high | FULL | W3-wizards | 024, 041 | 🚫 [cancelled] superseded (owner 2026-11-24): ebilling-r1 052 moved the wizard to internal submission, so no client mapping or create remains; invoice mapping is 032b's step in `InvoiceSubmissionPersister`, and the wizard live check moves to 032b-3 |
| 026 | [Work Assignment wizard](026-work-assignment-wizard-migration.poml) | FR-16 | sonnet / high | FULL | W3-wizards | 025, 041 | 🔄 code merged on the work branch 2026-11-24 (task/fm-026 9b60222577); review + gates pass. On master via #3049 (dc33f14d35). Deployed to dev (d0453e583a); live check 2026-11-24 PASS except a pre-existing follow-on event regarding gap, fixed via #3067 (68c2a4c968), redeployed to dev 17:46Z; re-check PASS 18:07Z. Left: owner dark-mode look |
| 027 | [Report Card wizard (fill-only regression)](027-report-card-wizard-migration.poml) | FR-16, FR-02 | sonnet / high | FULL | W3-wizards | 026, 041 | 🔄 code merged on the work branch 2026-11-24 (33459cfbdb; task/fm-027 b29bb1f5f5); review + gates pass. On master via #3072 (3c1018c97f); live check 2026-11-24 FAIL (nothing mapped: no `mappingSource` sent), fixed via #3083 (e70ff38894), redeployed to dev 01:23Z; re-check 2026-11-25 PASS 02:45Z. Left: owner dark-mode look |
| 028 | [Analysis wizard + email mapping at send](028-analysis-wizard-and-email-send-mapping.poml) | FR-16, FR-17 | sonnet / xhigh | FULL | W3-wizards | 027, 041 | 🔄 Built, reviewed and fixed on the work branch (b9e426ff78); gates green; publish +4,160 bytes, no CVE. Left: PR, BFF + code-page deploy, temporary dev profiles, live check (each on the owner's go) |
| 029 | [Document Upload + Summarize Files wizards](029-document-upload-and-summarize-wizards.poml) | FR-16 | sonnet / high | FULL | W3-wizards | 028, 041 | ✅ |
| 030 | [Office To Do + document save](030-office-todo-and-document-save.poml) | FR-18 | opus / high | FULL | W3-server | 019 | ✅ 030a #2610; 030b on master via #2629 (57748ebf6d, 2026-11-08) |
| 031 | [Typed routes: events, analysis create](031-typed-routes-events-analysis.poml) | FR-19 | sonnet / high | FULL | W3-server | 019 | ✅ [done] PR #2564 merged 2026-11-04; live on dev 909754869f |
| 032 | [Invoice extraction](032-invoice-extraction.poml) | FR-20 | sonnet / high | FULL | W3-server | 019 | 🔄 design final (`task/fm-032b-design` 9083f5df93; owner, UAC-r2 and ebilling-r1 approved; O1 inline, U7 accepted). Split 032b-1 (fm branch: shared gates, invoice out of the access registry, display copies never pushed) → done on `task/fm-032b-1`, adversarial review running; then 032b-2/032b-3 on the current `work/ebilling-r1` tip |
| 033 | [System creators: generation, playbook, Signal, Decision](033-system-creators-generation-playbook-signal-decision.poml) | FR-21 | opus / high | FULL | W3-server | 019 | 🚫 [cancelled] dropped (owner 2026-11-07): named exceptions under the W3 direction; the Repair metadata-reader wiring moves to 052 |
| 034 | [System creators: inbound ingestion](034-system-creators-inbound-ingestion.poml) | FR-21 | opus / high | FULL | W3-server | 019 | ✅ on master via #2629 (57748ebf6d). Owner: no field mapping on inbound system rows in R1 (DI-022 #2633) |
| 035 | [Delete client mapping engine + guard](035-delete-client-mapping-engine.poml) | FR-22 | sonnet / high | FULL | none | 029 | ✅ |
| 036 | [W3 server paths deploy + live check](036-w3-server-paths-deploy-and-live-check.poml) | FR-18–FR-21 | sonnet / high | FULL | none | 030–034 | 🔲 |
| 037 | [Work Assignment Assigned To default (#2354)](037-work-assignment-assignedto-default.poml) | FR-36 | opus / high | FULL | W7-A | none (UAC-r2 diff review) | ✅ [done] #2370 |
| 038 | [WA wizard: optional Assigned To picker](038-wa-wizard-assignedto-field.poml) | FR-37 | sonnet / high | FULL | none | 037 | ✅ [done] #2376 |

## Phase 4 — W4 `/push`

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 040 | [Push on the canonical engine + preview / Assigned To / pair edges](040-push-on-canonical-engine.poml) | FR-23, FR-34, FR-35 (actions) | sonnet / xhigh | FULL | W4 | 001, 005, 019, 070, 071; UAC 195 | ✅ [done] master via #2617 (cc11294300, 2026-11-07); dev deploy in UAC-r2's batch (+ live UI checks a-d after the client pieces) |

## Phase 5 — W5 Records created outside the product

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 050 | [Resolve W5 open questions (marker, quick-create flags)](050-resolve-w5-open-questions.poml) | spec UQ 1–2 | sonnet / high | STANDARD | W5-A | 019 | ✅ |
| 051 | [Native UI: ribbon New, quick create off, Assign hidden](051-native-ui-redirect-quickcreate-assign.poml) | FR-24 | sonnet / high | FULL | W5-B | 050, 029 | ✅ |
| 052 | [Repair pass `IScheduledJob` + on-demand trigger](052-repair-pass-scheduled-job.poml) | FR-25 | opus / xhigh | FULL | W5-B | 016, 050 (033 dropped; its Repair metadata-reader wiring is in scope here) | 🔄 split into 052a–e. 052a is on master via #2629, 052b via #2790, 052c and 052d via #2898; 052e (cascade design) approved 2026-11-18; 052f merged to the work branch 2026-11-18; 052g merged to the work branch 2026-11-19 (UAC-r2 PASS). The pass stays off (go-live unset). Owner: exclude task and account; contacts go to the `ExternalAccess:CustomerBusinessUnitId` default team (fail closed), also for the chat contact create. 052b job waits on 032b-1 (shared gates); then 052c trigger, 052d report, 052e cascade design |
| 052b | [Scheduled repair pass job, contact owner rule, chat contact create](052b-repair-job.poml) | FR-25, FR-09 | opus / high | FULL | W5-B | 052a | ✅ on master via #2790 (merge 4f9e77e9c0, 2026-11-13; work-branch merge b18d4fc394; UAC-r2 PASS); in the dev BFF builds since, off (go-live unset) |
| 052c | [Repair pass on-demand admin trigger: one table, one bounded window](052c-repair-on-demand-trigger.poml) | FR-25, NFR-01 | opus / high | FULL | W5-B | 052b | ✅ on master via #2898 (merge a3ff45b853, 2026-11-18; work-branch merge cb86030700; Opus + Sonnet passes, fix round 1, re-check: no F1/F2); dev BFF deploy is UAC-r2's on the owner's word; go-live unset |
| 052d | [Repair pass report: core-pair findings, rows the pass cannot finish](052d-repair-pass-report.poml) | FR-25, FR-41 (044(d)) | opus / high | FULL | W5-B | 052b, 052c, 044 | ✅ on master via #2898 (merge a3ff45b853, 2026-11-18; work-branch merge 53d8d08242; Opus pass + live read-only audit check, fix round 1, Sonnet re-check: no F1/F2); dev BFF deploy is UAC-r2's on the owner's word; go-live unset; audit query to be run read-only on dev before enabling |
| 052e | [Repair pass family cascade: design (cross-BU re-own, Assign cascades)](052e-repair-family-cascade-design.poml) | FR-25 (amended 2026-11-02) | opus / high | FULL | W5-B | 052b, 052c, 052d, 016, W7 | ✅ design approved 2026-11-18 (owner Q1–Q8 yes; Q2 yes = event and analysis notes move, contact notes stay out; UAC-r2 U1–U4 answered; Opus pass + Sonnet re-check applied; FR-25 amended). No code, no live write |
| 052f | [Repair pass: Assign-cascade allow-list and per-row child check](052f-repair-assign-cascade-allow-list.poml) | FR-25 (amended 2026-11-18) | opus / high | FULL | W5-B | 052e | ✅ merged to the work branch 2026-11-18 (c80ae18907; task/fm-052f b695480cf9 + 42b02a7756 + 0e005619b0). Opus adversarial review: Q2 premise corrected (Cascade All), owner chose owner's-notes check + read-depth code check; Sonnet re-check clean after F2 tests; UAC-r2 PASS. Not on master |
| 052g | [Repair pass: cross-unit re-own and the isolated-row guard](052g-repair-cross-unit-reown.poml) | FR-25 (amended 2026-11-18), FR-09 | opus / high | FULL | W5-B | 052e, 052f | ✅ merged to the work branch 2026-11-19 (b5d32ba139); UAC-r2 PASS; not on master |
| 053 | [W5 deploy + live 5-row import check](053-w5-deploy-and-live-import-check.poml) | FR-24, FR-25 | sonnet / high | FULL | none | 051, 052 | 🔲 |
| 054 | [Direct 1:1 messages: owner team, BFF-only thread flags, existing-row move](054-direct-message-owner-team.poml) | FR-26 (owner ruling 2026-11-08) | opus / high | FULL | none | 060, 045b; UAC-r2 share side | 🔄 Code complete and on master via #2733 (d878e78a90, 2026-11-12): 054a piece 1 = UAC-r2 198 (master); pieces 2 and 2b on master; 054b, 054c, piece 3 (3a 2a20f937e1, 3b 83234dbfa3, 3c 642723dd90) merged to the work branch, all UAC-r2 approved. Open: the live steps (054b Apply/Verify, Direct setup, 054c Stamp/Move), each on the owner's go |
| 055 | [Direct messaging UI: New direct message + Messages view (no record)](055-direct-messaging-ui-and-messages-view.poml) | W6b, #2922 (owner 2026-11-20) | sonnet / high | FULL | none | 054; #2916 deployed for the live check | ✅ Done 2026-11-23. On master via #2984 (889b0ea94d); dev BFF a48398746d and web resources from 738648c7fb. AC1–AC4 by contract, seam and RTL tests; AC5 live PASS on dev, confirmed by UAC-r2 (notes/task-055-notes.md) |
| 056 | [Private messages in a record's thread: sender and recipient only (design with UAC-r2, then build)](056-private-messages-in-record-thread.poml) | W6b, #2923 (owner 2026-11-20) | opus / high | FULL | none | 054, 055; UAC-r2 design review | ✅ Done 2026-11-23. Never-filed rule (owner 2026-11-22); UAC-r2 approved the design and the diff (2967cd5bd8); on master via #2984; dev schema, field security and count 0; live check PASS, confirmed by UAC-r2 (design note §6). Cosmetic follow-up DI-038 / #3023 |

## Phase 6 — W6 Standard, guards, docs, retirement

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 060 | [Ownership matrix + exception assessment](060-ownership-matrix-and-exception-assessment.poml) | FR-26 | opus / high | STANDARD | W6 | 033, 034 | ✅ 2026-11-08 on the work branch (merge 99e3e4a260; `task/fm-060` bc4e904f28): §5.2 matrix with 25 rows; outbox and gate record kept; DI-023 #2636 filed. A role-depth observation went to UAC-r2 privately |
| 061 | [Census and client guards](061-census-and-client-guards.poml) | FR-27 | sonnet / high | FULL | W6 | 035, 036 | 🔲 |
| 062 | [Docs rewrite + root CLAUDE.md + CHANGELOG (main session)](062-docs-rewrite-and-root-claude-md.poml) | FR-28 | sonnet / high | MINIMAL | none | 040, 053, 060 | 🔲 |
| 063 | [Dead code + issue hygiene](063-dead-code-and-issue-hygiene.poml) | FR-28 | sonnet / medium | STANDARD | W6 | 035 | ✅ 2026-11-26: adapter + dead event builder deleted; issues updated (#1318 closed, #3245 filed); DI-045..047 |
| 064 | [Copy ordinary mapped values regardless of caller rights (owner 4b/4c)](064-copy-mapped-values-regardless-of-caller-rights.poml) | FR-08 amendment (owner 2026-10-27, reconfirmed 2026-11-26) | opus / high | FULL | W6 | none (UAC-r2 diff review) | ✅ |
| 065 | [Copy a mapped value from the filing parent even when its source column is field-secured (owner 2026-11-26)](065-copy-field-secured-source-values.poml) | FR-08 amendment (owner 2026-11-26) | opus / high | FULL | W6 | UAC-r2 diff review | ✅ |
| 066 | [Remove the "Add KPI Assessment" subgrid button (051 OQ-5)](066-remove-add-kpi-assessment-button.poml) | 051 OQ-5 (owner 2026-11-26) | sonnet / high | STANDARD | W6 | owner go for the dev import | ✅ |
| 067 | [Copy the filing parent's mapped values whatever the caller can read on its columns; Repair copies field-secured values (owner 2026-11-27)](067-lift-caller-mask-for-filing-parent.poml) | FR-08 amendment (owner 2026-11-27) | opus / high | FULL | W6 | UAC-r2 diff review (C1–C7) | ✅ 2026-11-28 on the work branch (9331c486da): notes/task-067-notes.md; PR to master pending |
| 068 | [The push refuses typed-writer target columns (DI-053, #3326)](068-push-refuses-typed-writer-targets.poml) | FR-08 (owner 2026-11-28) | opus / high | FULL | W6 | 067; UAC-r2 approved | ✅ 2026-11-28 on `task/fm-068` (50c8c68c52); own PR after 067 |
| 069 | [Report regarding pairs that name a deleted record (report-only job; #3396)](069-dangling-regarding-pair-report-job.poml) | #3396 (owner 2026-11-30) | opus / high | FULL | W6 | UAC-r2 access review before merge | ✅ |
| 077 | [External event create writes the ADR-024 regarding fields (#2686)](077-external-event-create-writes-resolver-fields.poml) | #2686 (owner 2026-12-03, from spa-r4) | opus / high | FULL | W6 | UAC-r2 access review before merge | ✅ |
| 078 | [External to-do and event creates refuse on a failed root-name read (#1409)](078-external-create-root-name-read-fails-loud.poml) | #1409 (owner 2026-12-03) | sonnet / high | FULL | W6 | 077; UAC-r2 access review before merge | 🔲 |

## Phase 7 — W7 Record family service and Family tool (spec amendment 2026-10-27; design.md §12)

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 070 | [RecordFamilyEdges registry + guards](070-record-family-edge-registry.poml) | FR-29 | opus / high | FULL | W7-A | none (UAC 194 merged) | ✅ [done] #2367 |
| 071 | [RecordFamilyReader (OBO walk)](071-record-family-reader.poml) | FR-30 | opus / xhigh | FULL | W7-B | 070; UAC 194b | ✅ [done] #2442 |
| 072 | [GET /records/{table}/{id}/family](072-record-family-endpoint.poml) | FR-31 | sonnet / high | FULL | W7-B | 071 | ✅ [done] #2459 |
| 073 | [RecordFamilyModal (shared UI)](073-record-family-modal.poml) | FR-32 | sonnet / high | FULL | W7-A | none | ✅ [done] #2366 |
| 074 | [TrackingFieldTrio Family tool](074-trackingfieldtrio-family-tool.poml) | FR-33 | sonnet / high | FULL | W7-C | 073 | ✅ [done] #2383 |
| 075 | [Push Updates ribbon opens the Family view](075-push-ribbon-opens-family-view.poml) | FR-35 | sonnet / high | FULL | W7-C | 073 (build); merges with 040 | ✅ [done] master via #2617 (cc11294300, 2026-11-07); dev deploy in UAC-r2's batch (+ live UI checks a-d after the client pieces) |
| 076 | [W7 deploy + live Family check](076-w7-deploy-and-live-check.poml) | FR-29–FR-33, FR-35 | sonnet / high | FULL | none | 072, 074, 038 | 🔄 (a)(b)(d) PASS; (c) failed on a missing profile → fixed as 076c (merged into the work branch: reasonCode `field_mapping_profile_missing`, zero-rule preview answered as a preview). Re-run (c) after UAC-r2 deploys 076c |

## Wrap-up

| ID | Task | FRs | Tier / effort | Rigor | Group | Deps | Status |
|---|---|---|---|---|---|---|---|
| 090 | [Project wrap-up (test diet, lessons, sync)](090-project-wrap-up.poml) | — | sonnet / medium | MINIMAL | none | 061, 062, 063, 076, 037, 038 | 🔲 |

## Parallel Execution Groups

| Group | Tasks | Prerequisite | Notes |
|---|---|---|---|
| W1-A ∥ W1-C ∥ W2-gate | 001, 006, 010 | none | Start here. 006 and 010 have no code dependency on 001 |
| W1-B | 002, 003, 004 | 001 | Separate files under `Services/Dataverse/FieldMapping/` + seeder |
| W1-C | 005 | 001 | `Spaarke.Dataverse` read path + script; live run needs owner OK |
| W2-A | 012 (∥ 011 only if 011 does not touch the same file) | 010 | 011 is `parallel-safe=false` (hot `OwnedChildWrite.cs`) |
| W2 core (sequential) | 013 → 014 → 015 → 016 → {017, 018} → 019 | 011, 012 (+002, 003 for 014) | One core file; no parallelism |
| W3-server | 030, 031, 032, 033, 034 | 019 | Separate callers; run `/conflict-check` for ontology/UAC files |
| W2 follow-ups | 041; 042a → 042b → 042c | 019 (+039 for 041) | 041 and 042b both edit `RecordCreationService*.cs`: not parallel; whichever lands second rebases and reconciles design §15.5. 042a (tests only) may run beside 041 and lands alone |
| W2 follow-ups (2026-11-04) | 043; 042c → 044 → 045; 046 | 031 (043, 046), 042c (044, 046) | 044 and 045 both edit `CallerWriteAuthorization.cs`: sequential. 046 writes no `src/` file and may run beside any of them. 045 stops after its inventory for the owner |
| W3-wizards (sequential) | 020 → 021 → … → 029 | 019, 041 | FR-16: one wizard at a time, live-verified. 041 first: W3 cannot verify "the wizard sends no index" against a server that still copies the BU value |
| W4 | 040 | 001, 005, 019 | Parallel with Phase 3 |
| W5-A | 050 | 019 | Read-only investigation |
| W5-B | 051, 052 | 050 (+029 for 051, 016 for 052) | Ribbon vs BFF job: disjoint files |
| W6 | 060, 061, 063 | see deps | 062 (main session; `.claude/` writes) after 040/053/060 |
| W7-A | 037, 070, 073 | none | Disjoint files: create defaults (BFF) / family registry (BFF) / shared modal (client). Startable now |
| W7-B (sequential) | 071 → 072 | 070 + UAC 194b | Reader then endpoint |
| W7-C | 074, 075 | 073 | PCF vs ribbon + code page: disjoint |
| W7 deploy | 076 | 072, 074, 075 | BFF via R3 batch with the owner's go |

## Critical Path

010 → 011 → 013 → 014 → 015 → 016 → 017 → 019 → {020, 041} → 021 → … → 029 → 035 → 061 → 090 (≈ 23 tasks deep).

## High-Risk Items

- **011, 013, 014, 015** — security boundary (caller authorization, owner). FULL rigor, Opus, adversarial review at 019.
- **017** — hot files shared with UAC-r2 (PR #2110) and ontology-r1 cores.
- **052** — writes to existing rows; forward-only and idempotency are hard requirements; adversarial review.
- **021** — reference wizard migration + NFR-02 latency gate (+500 ms p95 escalation).

## Goal-Eligibility (task-create Step 3.85)

No wave is goal-eligible:
- **W1-B** includes 003, a security probe.
- **W2** is security-critical and sequential.
- **W3-wizards** deploy and are live-verified one at a time.
- **W3-server** changes ownership on live create paths.
- **W5/W6** involve deploys, live writes or `.claude/` edits.

Run every task with a normal per-task "continue".
