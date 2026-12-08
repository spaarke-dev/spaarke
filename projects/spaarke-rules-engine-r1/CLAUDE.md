# Spaarke Rules Engine R1 — project operating manual

> Read with `current-task.md` (current state). Repo-wide rules are in root `CLAUDE.md`; this file holds only what is specific to this project. Guidance: `.claude/skills/project-setup/references/claudemd-template.md`.

## 1. Scope and status

R1 delivers a deterministic, versioned and explainable rules engine, applied first to US IP docketing. It covers design **Phases 0–2 only** (owner, 2026-12-07):
- **Phase 0**: spikes and sizing (FR-40);
- **Phase 1**: the pure core `Spaarke.Rules`, the US draft pack in `content/docketing/`, release bundles, the gated executor, sweeps, recalculation, impact preview, docket build, admin controls, provenance, the timeline, USPTO ODP and TSDR auto docketing (yellow), and read-only MCP tools;
- **Phase 2**: email and document auto docketing with the AI signal interpreter.

**Out of scope**:
- organization rules and `UpdateRecordFamily` (R2);
- AI rule authoring, law-change monitoring and `CalendarEntry` (Phase 4);
- counsel or catch-up gates and bundle signing;
- firm-authenticated feeds and any green feed;
- the IP record model (`spaarke-ip-module-r1`) and record import (`spaarke-data-onboarding-r1`);
- plugins of any kind.

Status: see `tasks/TASK-INDEX.md` and `current-task.md`. Spec: `spec.md`. Design: `design.md` (v0.5.2). Plan: `plan.md`. Task briefs: `notes/task-briefs.md`.

## 2. Binding rules for this project

- `src/server/shared/Spaarke.Rules` references no Dataverse, HTTP, clock or `Sprk.Bff.Api`. Time is an input; identical inputs give byte-identical plans (spec MUST, NFR-01). Enforced by the purity guard of task 100.
- AI never computes a date, chooses rules, plans outcomes or detects misses, and never creates a green Action in R1 (spec MUST NOT, FR-33, NFR-01).
- Every Dataverse write goes through the BFF write path, bulk included. The validate-then-bulk-write entry applies the same invariants. No plugins, plugin-backed Custom APIs, low-code plugins or Power Automate flows (ADR-002, FR-25).
- Queued work is an `IJobHandler`: ids-only payload, deterministic key, atomic claim, JobOutcome events and CorrelationId (ADR-004, NFR-06). Sweeps are `IScheduledJob` registered with `AddScheduledJob<T>`, one dispatch per schedule under the lease, with heartbeats and per-unit claims (ADR-036).
- Executor intents take an **atomic claim** keyed (source Action, rule key, version, intent id). Never use the check-then-set `IIdempotencyService` (FR-17).
- A recalculation over a person-edited or accepted Task writes a **held change**, never an overwrite. Manual values win and this cannot be turned off (FR-17, FR-26).
- Every engine-created event carries rule key, rule version, release and content hash; an engine write without them fails. The user due-date route keeps refusing `sprk_finalduedate` (FR-14, ontology D-27/D-63 Path A).
- AI goes through a PublicContracts facade and a catalog JPS Action with its Binding, behind an ADR-018 flag with an ADR-032 Null-Object. No document bytes, extracted text or email bodies in Service Bus payloads, logs or errors (ADR-013, ADR-015, NFR-08, NFR-09).
- Every new endpoint: endpoint-filter authorization, `.RequireAuthorization()` on the group, and ProblemDetails with a stable `errorCode`. Docketing admin endpoints use the policy-store admin marker (ADR-008, ADR-019, NFR-12).
- Write the outbox row before any SignalR ping (ADR-047). External email is draft only (D-DK-08).
- MCP tools are read-only. No writes through MCP (FR-38).
- No second regarding mechanism and no second rule store (spec MUST NOT).
- Rules never read labels or subject text, and never a Task's status. Triggers are Action type codes (FR-06, FR-08).
- **BFF tasks**:
  - state the Placement Justification in the PR, citing `.claude/constraints/bff-extensions.md`;
  - measure the publish-size delta against a fresh master build (≥ +5 MB justify; 60 MB total hard stop);
  - add no new HIGH CVE;
  - run `/conflict-check` before the PR (root CLAUDE.md §10). NodaTime is the only new runtime package expected (NFR-11).
- **Per-area files.** Task 210 creates `Infrastructure/DI/RulesModule.cs` and `Api/Rules/RulesEndpoints.cs` with one stub per area. Every later task edits only its own `RulesModule.{Area}.cs` / `Rules{Area}Endpoints.cs`, so parallel tasks never share a file.
- Tests follow ADR-038 KEEP paths (`docs/adr/ADR-038-testing-strategy.md`, `tests/CLAUDE.md`). Core tests live in `tests/unit/Spaarke.Rules.Tests/` (spec; precedent `Spaarke.Scheduling.Tests`, see §6).
- Deferred work and newly found issues: `/project-defer-issue-tracking` writes `notes/defer-issues.md` AND a GitHub issue — never one without the other.

ADR tensions approved for this project (root CLAUDE.md §6.5; spec "ADR Tensions"):
- **ADR-052 — Path C.** Deadlines and reminders are rows plus sweeps, not Durable timers. Written reason: design §11.2.
- **Root CLAUDE.md §11 / reuse governance (new shared project) — Path C.** `src/server/shared/Spaarke.Rules` is justified by its second consumer: content CI and the content CLI, plus any separate build host, which must not reference `Sprk.Bff.Api`. If that does not hold at implementation, keep the core inside the BFF. Spec ADR Tensions row 2.
- **Ontology D-27 / D-63 — Path A.** Only the rule-created Task path may write `sprk_finalduedate`; the user route keeps refusing it. Ontology owner agreement is recorded in `notes/policy-store-fit.md` (task 009). Spec ADR Tensions row 3.
- **ADR-002 / write-path architecture — Path B** (decided 2026-12-07 with onboarding). This is the validate-then-bulk-write entry in `Spaarke.Dataverse`: an entry point, never a bypass (D-DK-22). The WP-7 amendment (with WP-1 and WP-3) was drafted by `spaarke-data-onboarding-r1` task 010 in `docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md` §7, both ADR-002 files and `technology-checks.md`, with the `EngineRun` principal. It **must merge before or with FR-25's write code** (task 416). Spec ADR Tensions row 4.
- **Policy-store ownership (`spaarke-ontology-platform-r1`) — Path C.** Additive columns, options, scope and domain-conditional required columns under their review, plus a reader-isolation test (task 302). Spec ADR Tensions row 5.
- **ADR-015 — Path C.** Ids-only messages, no content in queues or logs, tenant model deployments, no provider retention. Spec ADR Tensions row 6.
- **ADR-001 — Path C.** The Power Platform USPTO connector is not used; BFF pollers instead. Spec ADR Tensions row 7.

## 3. Owner directives and standing decisions

- 2026-12-07 — **No counsel gates.** Build fast for dev and demo; content ships as labelled migrated drafts; golden tests still gate the engine.
- 2026-12-07 — **Rule content lives in this repo** under `content/docketing/` (schema and rules change in one PR).
- 2026-12-07 — **USPTO public APIs first** (ODP + TSDR) with one-click review. The authenticated feed is R2.
- 2026-12-07 — **R1 = design Phases 0–2.**
- 2026-12-07 — **Keep all Phase 0 spikes** (FR-40), including the volume test with the Helios multipliers and the Excel reconciliation when the report arrives.
- 2026-12-07 — **Migrated and Helios content is DRAFT until verified, never labelled verified.** Helios engine output is never an expected result.
- 2026-12-07 — D-DK-01…D-DK-30 as written in design §17; assumptions A1–A8 accepted.
- 2026-12-08 — **U-01: reuse the existing seams.** Use `DecisionCommitService` + `DecisionActionCatalog` (Decision Record via `DecisionRecordWriter`) for `decision` closes, and `IActionSeam` + `IEventsCapability` for Auto, Confirm and Draft intents. No new commit service.
- 2026-12-08 — **U-16: IP fact contract 1.2.0 adopted.** Renewal instruction facts (§1.12) and the `IpRenewalCompletion` raise (§2.4). The completion-Action claim is keyed (right, completion Action type code, period).
- Standing: run autonomously except for real issues or dependencies. Every live DEV change is its own deploy-tagged task (or a final step) and needs owner OK before executing.

## 4. Coordination

- **`spaarke-ip-module-r1`** (worktree `C:\code_files\spaarke-wt-spaarke-ip-module-r1`). It owns the record shape, relationships and integrity; we own dates and the decision to create records. The fact contract is `projects/spaarke-ip-module-r1/notes/ip-fact-contract-v1.md` **1.2.0**; the IP session edits it, and both agree before a change merges. Integration points:
  - `GET /api/ip/rights/{id}/facts` (their 061);
  - `IIpRulesEngineGateway` + no-engine default + stub engine (062), which we implement in 405;
  - `POST /api/ip/engine/renewals` (W3, 063), the only path for `CycleSchedule` renewal output;
  - pay/abandon decision closure (064);
  - family wizard preview and commit (036/037), which `CreateFamilyMembers` composes;
  - purpose key (034, U-08), office-mail rung (033) and Console IP section (041).
  - Their open questions OQ-1 (transport), OQ-2 (engine caller identity: security, escalate), OQ-3 (`dates.expiry` writer), OQ-4 (creating-Action codes), OQ-6, OQ-8 and OQ-9 (stage codes in static analysis) are tracked in `notes/ip-contract-alignment.md` (task 011). Until their tables exist, core and content run on fact fixtures (A8).
- **`spaarke-data-onboarding-r1`** (worktree `C:\code_files\spaarke-wt-spaarke-data-onboarding-r1`). It owns old-docket import and the crosswalk, plus the shared bulk entry in `Spaarke.Dataverse`:
  - `IBulkRecordWriter` (014), `IRecordInvariantRegistry` (015), `MigrationGuard` (016);
  - the WP-7 amendment (010);
  - `ImportBatchSignalContract` on queue `onboarding-batch-signals` (063);
  - `DocketCrosswalkSnapshot` with `ClassifyForReconciliation` (056).

  Contract: `notes/invariant-registry-contract.md` rev. 2. What we owe them:
  - the `EngineRun(identityObjectId, runKind {DocketBuild|Recalculation|ReleaseApply}, runId, releaseId, contentHash, approverSystemUserId, onboardingBatchId?, cutoverDate?)` principal;
  - `sprk_source` **Engine = 5**, owned by our schema task 300 (never reuse 4 = Migration);
  - engine-shaped `sprk_event` rows for the §2.5 parity corpus (task 417);
  - a second single-path pass for Tasks under secure matters or assets (row 6).

  Their 071 contract test waits for our docket-build consumer (415).
- **`spaarke-ontology-platform-r1`**: owns `Services/Signals/**`, the policy store and terminology. It must agree to the Docketing domain, scope Official, record-time columns, domain-conditional required columns and D-27/D-63 (U-06, task 009) before tasks 302, 303 and 305 merge.
- **`spaarke-intake-pipeline-r1`**: no change to `Services/Intake/**` except the new docketing harness (511) until its Phase 1 closes.
- **Hot-path sharers**: `/conflict-check` before every BFF, SpaarkeAi and CI PR.
  - Communication: intake-pipeline; open PR #3907 edits `Services/Communication/CommunicationService.cs`, so coordinate 505.
  - `Api/Mcp/**`: spaarkeai-mcp-bff-api-r1/r2.
  - `Spaarke.Dataverse` write path: unified-access-control-r2 and field-mapping-server-write-path-r1.
- **`spaarke-ai-platform-consolidation-r1`**: the shared durable run mode is not in code yet. Task 401 uses the `sprk_processingjob` run-record pattern (`Services/Intake/IntakeRunStore.cs`) and escalates if the consolidated mode lands first.

## 5. Environment and live actions

- **Owner OK before every live change**: schema deploy, solution import, release import, BFF deploy, code-page or SpaarkeAi deploy, Key Vault secrets, JPS Action/Binding rows, feature flags, Copilot tenant changes, Data CLI pushes, perf-environment loads. Each is its own `deploy`-tagged task (700–707, 710–711), or the final step of 015 and 016, with an escalation trigger.
- **DEV BFF deploys** are requested from the **uac-r2 gate session** via `/bff-deploy`, never run directly.
- **Key Vault**: read `.claude/constraints/provisioning.md` "KV credential lifecycle" and ADR-028 before creating any secret (USPTO ODP and TSDR keys, task 704). The owner enters secret values.
- **Copilot tenant**: any change to the Spaarke MCP connector or package follows `.claude/constraints/copilot-tenant.md` R1–R8 (register row before upload; the owner makes admin-portal changes), task 706.
- **Perf environment**: the owner provides a dev Dataverse environment sized for M2–M9 (A7). Results are a floor.
- **Data**: synthetic data only in dev and CI (A6). Raw legacy data stays outside the repo at `C:\code_files\spaarke-rules-legacy-data\legacy-json\`; only generated draft rule JSON and reports go into the repo.

## 6. Gotchas — do not re-learn

- 2026-12-08 — Legacy offsets: build them from `tblOutcomes`, the only complete source. `CalcCode` is a hand-typed mirror (caret `days^months^years`), parsed only as a cross-check that reports disagreements.
- 2026-12-08 — Legacy "Close Task" outcome type has **no rows**. Closure is an Update Task on another task found by label (186 rules). Closure groups are inferred and every inferred group runs in `confirm` mode until reviewed; `firstCompletes` is authored new.
- 2026-12-08 — **Helios engine output is not an oracle** (wrong comparison operators, swallowed errors). Use Helios fixtures for inputs and task names only.
- 2026-12-08 — `hip_holiday` has **no dates** (452 names and one flag). Calendars come only from office publications. `hip_country` is patent annuity draft seed for 75 of 269 jurisdictions (2022) only.
- 2026-12-08 — **Two `RuleDomains` lists exist.** The BFF list is `src/server/api/Sprk.Bff.Api/Services/Signals/RuleDomain.cs`; the control-plane port is `src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs` (#2300, "keep the two in step"). `notes/discovery-2026-12-08.md` wrongly says the second does not exist; code wins. There is one `RuleDomain` enum, and Docketing (100000002) is only a reserved comment today.
- 2026-12-08 — ADR-038 has no concise copy. Load `docs/adr/ADR-038-testing-strategy.md`, never `.claude/adr/ADR-038*`.
- 2026-12-08 — `tests/unit/Spaarke.Rules.Tests/` is not one of the ADR-038 KEEP paths. It follows the spec and the `Spaarke.Scheduling.Tests` precedent. An owner decision on a Path A exception is pending; test-diet must not delete it as a path violation until then.
- 2026-12-08 — Test files under `tests/unit/domain/**` compile into `Sprk.Bff.Api.Tests.csproj`. Never put `Spaarke.Rules` or migration-tool tests there.
- 2026-12-08 — DEV BFF deploys go through the uac-r2 gate session (`/bff-deploy`), never `az webapp deploy` or `Deploy-BffApi.ps1` directly.
- 2026-12-08 — **Never open** any file named `tblAppToken*`, `tblUserInfo*` or `Sessions*` in the legacy data. The `_dss_tracking` variants are present in `legacy-json\`, so skip those too. Never copy Helios files that hold credentials (six locations, Helios review §6.6).
- 2026-12-08 — Never use `python -` heredocs or unbounded poll loops (they leak and spin). Write scripts to files and run them with bounded time.
- 2026-12-08 — `sprk_EventSet` exists in the solution (`src/dataverse/solutions/SpaarkeMaster/Entities/sprk_EventSet/`). Task 010 decides whether it serves as the block id.
- 2026-12-08 — `IBulkRecordWriter`, `MigrationGuard` and the invariant registry are not on master yet (onboarding branch). Grep master for them before 416 or 417 starts; absent → the task stays blocked.

## 7. Key documents

- `spec.md` · `design.md` · `plan.md` · `tasks/TASK-INDEX.md` · `notes/task-briefs.md` · `notes/decisions.md` · `notes/defer-issues.md`
- Phase 0 notes (FR-40): `notes/schema-v1.md`, `notes/migration-spike.md`, `notes/schema-fit-todo-rules.md`, `notes/policy-store-fit.md`, `notes/block-id-decision.md`, `notes/field-write-inventory.md`, `notes/ip-contract-alignment.md`, `notes/extraction-probe.md`, `notes/volume-sizing.md`, `notes/nodatime-net10.md`
- Reviews and research: `notes/review-legacy-rules-2026-12.md`, `notes/review-helios-docketing-2026-12.md`, `notes/research-rules-ai-ipdata-2026-12.md`, `notes/reuse-scan.md`, `notes/discovery-2026-12-08.md`
- Applicable ADRs: 001, 002, 003, 004, 007, 008, 009, 010, 012, 013, 014, 015, 016, 017, 018, 019, 021, 024, 028, 029, 032, 036, 038 (docs/adr only), 039, 040, 041, 043, 044, 045, 047, 048, 050, 052
- Related projects: `spaarke-ip-module-r1`, `spaarke-data-onboarding-r1`, `spaarke-ontology-platform-r1`, `spaarke-intake-pipeline-r1`, `spaarke-ai-platform-consolidation-r1`, `spaarke-connect-integration-module-r1`, `field-mapping-server-write-path-r1`, `unified-access-control-r2` (deploy gate)
