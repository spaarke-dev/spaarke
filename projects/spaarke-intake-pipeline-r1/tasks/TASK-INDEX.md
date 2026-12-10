# Task Index — spaarke-intake-pipeline-r1

> **Created**: 2026-11-25 by `/project-pipeline` (task-create) · **Tasks**: 33 · **Spec**: `../spec.md` · **Plan**: `../plan.md`
> Status lives in two places (this table and each POML `<status>`). After any status write run `pwsh scripts/check-task-status-drift.ps1`.

## Tasks

| ID | Title | Phase | Status | Dependencies | Parallel | Tier / effort |
|----|-------|-------|--------|--------------|----------|---------------|
| 001 | Engine container image + ADR-004 A2 consumer entrypoint + golden-fixture test (FR-01) | 0 | ✅ (613df25c60; CI on #3253: image build, in-image golden parity, Trivy gate green) | 007, 002, ext #3163 | P0-B | opus / high |
| 002 | Bicep: Container Apps env + engine Job (KEDA, UAMI, RBAC), staging container + 7-day lifecycle, engine queue (FR-01) | 0 | ✅ [done] | none | P0-A | sonnet / high |
| 003 | CI: engine image build → Trivy → ACR push (FR-01) | 0 | ✅ [done] | none | P0-A | sonnet / high |
| 004 | App-only agreement classify + edit-plan Action behind IAgreementAi facade (FR-02) | 0 | ✅ live on gpt-5-reasoning 48/48 edits; Action/Binding seeding in 008; filed #3238 | 005, ext #3163 | P0-A2 | sonnet / high |
| 005 | Cleanup PR part 1: §10.1 items 1b, 2, 4, 5a (+ regression test), 6 (FR-03) | 0 | ✅ [done] | none | P0-A | sonnet / high |
| 006 | Cleanup PR part 2: item 7 threaded reply (createReply) + item 8 docs (FR-03) | 0 | ✅ [done] | 005 | P0-A2 | sonnet / high |
| 007 | Review and merge ADR-004 Amendment A2 (FR-04) — **main session only** (`.claude/`) | 0 | ✅ [done] | none | SERIAL | opus / high |
| 008 | Phase 0 dev deploy + engine-hosting spike report (latency, golden, Clean-copy finding) | 0 | 🔄 engine spike done on dev (b4f59264c1); BFF deploy + Binding seed + CI image swap after master merge | 001–006 | P0-C | sonnet / high |
| 009 | Engine changes in `src/accelerators`: skip-and-report mode, reproducible .docx, closed reason codes (FR-01g, FR-09f): verify the accelerator's PR #3237, fix gaps | 0 | ✅ (#3237 merged as 244171569a; `notes/009-engine-changes.md`) | #3237 merged | P0-B | opus / high |
| 010 | `sprk_servicerequest` intake columns (FR-05) | 1 | ✅ live on dev (a689958ce8); names agreed with ontology-r1 | none (coordinate ontology first) | P1-A | sonnet / high |
| 011 | `sprk_processingjob` run extension + `sprk_backgroundjob` description (FR-06) | 1 | ✅ [done] | none | P1-A | sonnet / high |
| 012 | `requestType` on RoutingContext + intake harness registry (FR-08) | 1 | ✅ [done] | 005 | P1-A | opus / high |
| 013 | Orchestrator IJobHandler: stages, resume, atomic claim, terminal-last, kill switches (FR-07) | 1 | ✅ (22d2ff128d + Task 182 entry; dev ownership live; ArchTests 2845/2845; follow-up #3310) | 004, 010, 011, 012 | P1-B | opus / high |
| 014 | Engine dispatch + completion: blob staging, ids-only dispatch, completion handler, timeout | 1 | ✅ [done] | 013, 001, 002 | P1-C | sonnet / xhigh |
| 015 | NDA harness: outputs + clause table, check_outputs, version stamp, prior markup preserved (FR-09; built as 015a, skip mode only) | 1 | ✅ [done] as 015a (merged 9795b6cc60; notes/015-nda-harness.md; column script not run on dev) | 014, 004, 008 | P1-E | opus / high |
| 015b | FR-09f "B backup": one AI rewrite of each refused edit, one repair engine pass, internal-redline comment for still-refused edits, refused list on the approval item (owner split 2026-12-01) | 1 | ✅ [done] (merged 17cfb77e58; notes/015b-nda-refused-edit-repair.md; replan Action not seeded on dev) | 015 | P1-E2 | opus / high |
| 016 | Manual-triage path (FR-10; Decide-lane Signal + non-resolving `complete-triage`; review + re-check, ontology-r1 + uac-r2 OK; notes `notes/016-triage.md`) | 1 | ✅ [done] | 013 | P1-D | sonnet / high |
| 017 | Approval on the Decide lane: intake Signal, claim, approve-intake / reject-intake, review Decision Record (FR-11; rewritten 2026-11-28; second-cycle defect #3340 before the doors) | 1 | ✅ [done] | 013, 010, 014 | P1-C | opus / high |
| 018 | Reusable "Record Decisions" dialog over any model-driven form (thin ribbon navigateTo → code page → shared RecordDecisionsPanel + embedded DecisionWizard), first on `sprk_servicerequest` (FR-11; rewritten 2026-11-30 after an ADR-006 conflict; modal guidance from the theme/record-modal session; ontology-r1 reviews) | 1 | 🔄 built + reviewed (`1ab325587f`; ontology-r1 PASS, theme/record-modal approved); open: dev import + ui-tests (owner OK, deploy order in 029 step 6) | 017, 019, 025 | P1-D (after 025) | sonnet / high |
| 019 | Console decides intake items in the shared Decision wizard: no-dismissal path, triage left-open note, Claim in the wizard AND on the Worklist row, intake work type (FR-11; revised 2026-11-30, no separate card; must land before either intake policy is enabled) | 1 | ✅ [done] | 017, 016 | P1-D | sonnet / high |
| 020 | Stage status on every step + opt-in status emails (FR-12) | 1 | ✅ [done] (merged 0f5fe458a7; notes/020-status-emails.md) | 013, 010, 006 | P1-E | sonnet / high |
| 021 | Front Door door: request + run on submit, Front Door return (FR-13) | 1 | ✅ [done] (PR #3610 merged 2e39d49cab 2026-12-03; uac-r2 PASS; not yet on dev; notes/021-front-door-door.md) | 013, 010 | P1-F | opus / high |
| 022 | Console "Submit as a request" + POST /api/intake/requests (FR-14) | 1 | ✅ [done] 0635145c92 (Console door ships off; uac-r2 accepted) | 013, 010 | P1-G | sonnet / high |
| 023 | Run admin endpoints + DLQ re-drive (FR-15, §10.1 item 3; 2 review passes, notes `notes/023-run-admin.md`) | 1 | ✅ [done] | 013, 011 | P1-D | sonnet / high |
| 024 | Run status API, internal + external (FR-16) | 1 | ✅ [done] (merged; notes/024-run-status-api.md; PR needs uac-r2 access read + #2393) | 013 | P1-E | opus / high |
| 025 | Claim as a server-described capability of Decide-lane Work Items: row `claim`, plan `prerequisites`, `POST /api/v1/signals/{signalId}/claim` with a per-core-table handler; retires the intake claim route and 019's client Claim seams (FR-11; owner 2026-11-30; uac-r2 pins + ontology-r1 conditions in `notes/claim-capability-design.md`) | 1 | ✅ [done] | 017, 019 | P1-D (after 019) | opus / high |
| 029 | Phase 1 dev deploy + end-to-end (owner OK per live action) | 1 | 🔲 [open] | 010–024 | P1-H | opus / high |
| 040 | Intake mailbox: intake flag + default type, any sender, per-sender cap (FR-17) | 2 | 🔲 [open] | 029 | P2-A | opus / high |
| 041 | Job B "Submit as request" proposal, suggest-only (FR-18) | 2 | 🔲 [open] | 029, 040 | P2-B | opus / high |
| 042 | Invoice-classification producer at intake mailboxes, enqueue-only (FR-19, #1920; redesigned 2026-12-10) | 2 | 🔲 [blocked: ebilling-r1 job on master, after eBilling UAT] | 012, 040, ext |  P2-C | sonnet / high |
| 043 | Email return: threaded reply from the shared legal mailbox (FR-20) | 2 | 🔲 [open] | 029, 006, 040 | P2-B | sonnet / high |
| 044 | MCP submit + request-status tools (FR-21) | 2 | 🔲 [open] | 029 | P2-A | sonnet / high |
| 049 | Phase 2 dev deploy + E2E | 2 | 🔲 [open] | 040–044 | P2-D | opus / high |
| 050 | Invoice harness — **HARD GATE: eBilling UAT sign-off** (FR-22) | 3 | 🔲 [open] | 029, ext UAT | P3-A | opus / high |
| 051 | Phase 3 regression (eBilling suite + E2E unchanged) + dev deploy | 3 | 🔲 [open] | 050 | P3-B | sonnet / high |
| 090 | Project wrap-up (code-review, adr-check incl. ADR-049 scope, repo-cleanup, lessons, test-diet, archive) | END | 🔲 [open] | all | END | opus / high |

## Critical Path

`005 → 004 (+ #3163) → 013 → 014 → 015 → 029 → 040 → 041/043 → 049`, with `007 → 001 → 014` joining at 014, and `008` gating 015 (the Clean-copy finding).

External gates:
- **PR #3163** (engines on master) blocks 001 and 004.
- **Ontology coordination** blocks 010 (spec Unresolved Q3).
- **eBilling UAT sign-off** (ebilling-r1 task 163) blocks 050.

## High-Risk Items

| Task | Risk | Mitigation |
|---|---|---|
| 001 / 014 | First Container Apps resource; engine runs up to 10 min exceed the 5-min maximum Service Bus lock | Wrapper uses pinned Azure SDKs with `AutoLockRenewer` and explicit dead-letter (decided 2026-11-25); CVE gate in 003; spike in 008 |
| 015 | Prior-markup preservation; Clean copy unresolved (spec Unresolved Q1) | Settled by the 008 spike with the accelerator; escalation trigger |
| 017 / 024 / 021 | Authorization (fail-closed approve, requester-scoped status, external door) | Opus tier; auth/contract integration tests |
| 040 | "Anyone" senders at intake mailboxes | Per-sender cap, kill switch, triage |
| 050 | Edits under the frozen `Services/Finance/Submission/` | Hard gate: owner confirms UAT sign-off first |

## Parallel Execution Plan

At most 6 agents per wave. Run the build check between waves.

**Phase 0**
- Wave 0-1 (parallel, 3 agents): 002, 003, 005. 007 runs in the **main session** alongside (it touches `.claude/`). — goal-eligible: NO (mixed infra/CI/cleanup; the cleanup includes deletions needing judgment)
- Wave 0-2 (parallel, 2 agents): 004, 006. Prereq: 005; 004 also needs #3163. — goal-eligible: NO (2-task wave)
- Wave 0-3 (1 agent): 001. Prereq: 007 merged, 002, #3163. — goal-eligible: NO (single task)
- Wave 0-4 (1 agent): 008. Prereq: 001–006. — goal-eligible: NO (deploy; live actions need owner OK)

**Phase 1**
- Wave 1-1 (parallel, 3 agents): 010, 011, 012. Prereq: 005 for 012; ontology coordination for 010. — goal-eligible: NO (Dataverse schema on dev needs owner OK)
- Wave 1-2 (1 agent): 013. Prereq: 004, 010–012. — goal-eligible: NO (single task, architectural)
- Wave 1-3 (parallel, 2 agents): 014, 017. Prereq: 013 (+001, 002 for 014). They touch different shared files. — goal-eligible: NO (auth). 2026-11-28: 014 done; 017 stopped at its escalation trigger and was rewritten for the Decide lane (now after 014, runs alone). 017 done 2026-11-28 (two review passes); the commit-route 403/500 question and the Work Item owner vs claim team question are open with ontology-r1 / uac-r2.
- Wave 1-4 (parallel, 4 agents): 016, 023, 018, 019. Prereq: 013, 017. — goal-eligible: NO (023 admin authorization; 018/019 need UI verification)
- Wave 1-5 (parallel, 3 agents): 015, 020, 024. Prereq: 014, 008 (015); 006 (020). — goal-eligible: NO (auth in 024, judgment in 015)
- Wave 1-6 (1 agent): 021. Prereq: 013, 010. Serial: shares the intake DI module with 020/022. — goal-eligible: NO (single task)
- Wave 1-7 (1 agent): 022. Prereq: 021 done (shared files). — goal-eligible: NO (single task)
- Wave 1-8 (1 agent): 029. Prereq: 010–024. — goal-eligible: NO (deploy)

**Phase 2**
- Wave 2-1 (parallel, 2 agents): 040, 044. Prereq: 029. — goal-eligible: NO (2-task wave)
- Wave 2-2 (parallel, 2 agents): 041, 043. Prereq: 040. — goal-eligible: NO (2-task wave)
- Wave 2-3 (1 agent): 042. Prereq: 040 (shares `IncomingCommunicationProcessor.cs`). — goal-eligible: NO (single task)
- Wave 2-4 (1 agent): 049. Prereq: 040–044. — goal-eligible: NO (deploy)

**Phase 3** (after eBilling UAT sign-off)
- Wave 3-1: 050 → Wave 3-2: 051. — goal-eligible: NO (hard gate; deploy)

**Wrap-up**: 090 last. — goal-eligible: NO (single task)

## Parallel Execution Groups

Tasks in the same group can run simultaneously once prerequisites are met.

| Group | Tasks | Prerequisite | Files Touched | Safe to Parallelize |
|-------|-------|--------------|---------------|---------------------|
| P0-A | 002, 003, 005 | none | Bicep / workflow / BFF cleanup files | ✅ Yes |
| SERIAL | 007 | none | `.claude/adr`, `.claude/constraints`, `docs/adr` | ❌ Main session only |
| P0-A2 | 004, 006 | 005 | ConsumerTypes + facade / CommunicationService | ✅ Yes (disjoint) |
| P0-B | 001 | 007, 002, #3163 | `src/server/services/Sprk.Intake.EngineJob/` | — single |
| P0-C | 008 | 001–006 | deploy + spike report | — single |
| P1-A | 010, 011, 012 | (005 for 012) | different entities / routing | ✅ Yes |
| P1-B | 013 | 004, 010–012 | orchestrator | — single |
| P1-C | 014, 017 | 013 | JobProcessingModule vs EndpointMappingExtensions | ✅ Yes as a pair |
| P1-D | 016, 018, 019, 023 | 013, 017 | JobProcessingModule / ribbon / Console / EndpointMappingExtensions | ✅ Yes as a set |
| P1-E | 015, 020, 024 | 014, 008, 006 | harness / intake DI / EndpointMappingExtensions | ✅ Yes as a set |
| P1-F | 021 | 013, 010 | intake DI module, ExternalIntakeEndpoints | ❌ Serial (intake DI) |
| P1-G | 022 | 021 | EndpointMappingExtensions, intake DI, Console | ❌ Serial |
| P1-H | 029 | 010–024 | deploy | — single |
| P2-A | 040, 044 | 029 | IncomingCommunicationProcessor / Api/Mcp | ✅ Yes |
| P2-B | 041, 043 | 040 | proposal service / intake DI | ✅ Yes (check `<relevant-files>` at dispatch) |
| P2-C | 042 | 040 | IncomingCommunicationProcessor | ❌ Serial |
| P2-D | 049 | 040–044 | deploy | — single |
| P3-A / P3-B | 050 → 051 | 029 + UAT | Finance harness / deploy | ❌ Serial |
| END | 090 | all | project docs | — single |

**How to execute a group:**
1. Confirm all prerequisites are complete.
2. Invoke the Agent tool with one task-execute sub-agent per task, all in ONE message, each launched with model = the task's `<model-tier>`.
3. Wait for all of them to finish before starting the next group.

Shared files that serialize work: `JobProcessingModule.cs` (014, 016), `EndpointMappingExtensions.cs` (017, 022, 023, 024), the intake DI module (020, 021, 022, 040, 043), and `IncomingCommunicationProcessor.cs` (040, 042).
