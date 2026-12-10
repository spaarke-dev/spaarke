# Spaarke AI Platform Consolidation R1: design

> **Status**: Owner-reviewed 2026-12-04. Engine (b) approved, and the owner said "proceed as per recommendations" (§12). Durable host decided 2026-12-06: two hosts, one contract (§5.6). Spec: [`spec.md`](spec.md) (2026-12-07).
> **Branch**: `work/spaarke-ai-platform-consolidation-r1` (off origin/master `7ef5d4f70d`) · **Worktree**: `C:\code_files\spaarke-wt-spaarke-ai-platform-consolidation-r1`
> **Portfolio**: Epic #421 · label `spaarke-ai-platform-consolidation-r1` (issues also carry `ai-platform-consolidation`)
> **Binding constraints**: root `CLAUDE.md` §10 (BFF hygiene) and §11 (component justification); `.claude/constraints/bff-extensions.md`; `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` (PR #3665, pending owner approval).
> **Code wins**: every claim below cites origin/master `7ef5d4f70d` unless it says otherwise. Paths are relative to `src/server/api/Sprk.Bff.Api/` unless they start with another root.

```xml
<hot-path-declaration>
  <bff-api>YES: Services/Ai/** (PlaybookOrchestrationService and node executors, DetachedPlaybookRunner, PlaybookRunRecordStore, AppOnlyAnalysisService, RagService, VisualizationService, Narrators/**), Services/Jobs/RecordSyncJob.cs, Services/RecordMatching/**, Services/Workspace/BriefingService.cs, Api/Ai/PlaybookRunEndpoints.cs, Api/Ai/ChatEndpoints.cs (dead playbook-dispatch remnants), Api/DocumentOperationsEndpoints.cs, Infrastructure/DI/AnalysisServicesModule.cs and JobProcessingModule.cs. Engine work (§5) also touches Services/Intake/** after intake-pipeline-r1 agrees. Api/Mcp/** only for #3615, after mcp-r2 agrees.</bff-api>
  <spaarke-ai>YES: src/solutions/SpaarkeAi/src/components/conversation/usePlaybookOptions.ts and its test (#3650), plus SprkChat types. Narrow.</spaarke-ai>
  <ci-workflows>NO for the two ratchet guards: they are ArchTests in tests/Spaarke.ArchTests, which the existing test workflows already run. TO DECIDE IN THE SPEC for the D7 checks (Phase 2b): D7-1 and D7-4 can be tests the existing workflows run, but D7-2 (intake's engine image built from src/accelerators) may need a workflow or Dockerfile change, which would make this YES.</ci-workflows>
  <skill-directives>YES: .claude/constraints/copilot-tenant.md (register paths and the coordination session, §10.2). No .claude/skills edits. PR #3213 also edits .claude/adr, .claude/patterns/CAPABILITY-INDEX.md and .claude/FAILURE-MODES.md.</skill-directives>
  <root-CLAUDE-md>NO</root-CLAUDE-md>
</hot-path-declaration>
```

Also touched, outside the hot-path surfaces: `src/client/shared/Spaarke.UI.Components/src/hooks/useDocumentActions.ts` (#3651), `docs/guides/**` and `docs/architecture/**` (#3662, PR #3213), `scripts/seed-data/**` (#3661), `tests/Spaarke.ArchTests/**`.

## Summary for the owner

- **Engine (your question). Decided 2026-12-04: (b), approved.** Recommended **(b), intake's stage runner, generalised**, with one refinement: its durable step list becomes the coded workflow's own shape. Spaarke then has one multi-step model ("a playbook is a coded workflow whose steps are Actions") that runs either in request (chat, briefing) or durably (intake, specialist agents' automated door, scheduled work). It is the only runtime that already survives restarts, claims runs across instances and waits for an engine job or an approval. The node engine meets one of the seven needs in §5.1, and extending it would keep the data-declared control flow you rejected. Two corrections to the review: profile on upload no longer uses the node engine by default, and email analysis has no live caller (§4).
- **Durable host. Decided 2026-12-06: two hosts, one contract** (§5.6). Intake's BFF runner, generalised only to the contract, runs light durable work (sequential steps, no fan-out, no durable timers, under a volume cap; waits of any length). Azure Durable Task, owned by the rules engine project, runs the rest. One run record, one status API, a written routing rule, no third host.
- **Order.** User-visible defects first (#3650, #3651, #3655, #3658, #3615, #3662), then the two ratchets, the run record, D6, the convergence pairs, and the engine last, after your decision (§6).
- **Second role** (§10): cross-project AI coordination. You confirmed the fold-in of copilot-platform-coordination here on 2026-12-04. The registers move into `coordination/` in one PR that also re-points the R4 package guard. Then this session tells the six AI sessions.
- **Decisions** (§12): the engine, the fold-in, #3654 and the durable host are decided. Still open: approval of PR #3665.

## 1. Why this project

On 2026-12-04 the owner reviewed a four-part code review of the Spaarke AI components and set the platform rules now drafted in `SPAARKE-AI-PLATFORM-MODEL.md`. The main rule is one platform with several orchestrators: Copilot, the Spaarke engine (intake and specialist agents) and the Assistant (Console, mainly Compose). Below the orchestrator line there must be one set of components.

The review found the shared layer below that line split and partly broken. None of the existing projects owns that layer, so the owner chose a separate project for it (`ai-platform-plan-2026-12-04.md` §4, Wave B). This is that project.

It does not take over anyone's product work:

| Project | Keeps | What this project needs from it |
|---|---|---|
| spaarkeai-mcp-bff-api-r2 (mcp-r2) | The MCP host, the one Spaarke plugin, tool descriptions and routing | Told **before** any change to `spaarke_run_playbook` arguments or `sprk_playbookrun` columns; agrees the #3615 tool change |
| spaarke-intake-pipeline-r1 (intake-r1) | The NDA harness (D1), the doors, FR-21 (D4), its `sprk_playbookrun` row (D3) | Agrees any change to `Services/Intake/**` that the engine decision (§5) needs. Owns the content behind D7 checks 1 and 4 (the NDA standard, the `agreement-edit-plan` prompt) and agrees D7-2 (its engine image build) |
| specialist-legal-agents-r1 | Profiles, positions and agents | Nothing in Wave B; it builds on this project's seams in Wave C. Owns the positions schema that D7-3 checks against (its Phase 1) |
| spaarke-legal-ai-accelerator-r1 | Cowork and Word packaging | Nothing in Wave B. It is the sanctioned standalone edition (decision D7, §2.2), not a convergence target; this project tracks its five single-sourced items and builds the checks for items 1–4 (Phase 2b). Owns the content behind D7 checks 2 and 4 (the engines, the skill review text) |

## 2. Scope

### 2.1 In scope

**A. The 15 `ai-platform-consolidation` issues and #3615.** User-visible ones first (owner direction):

| # | Defect | User sees | Phase |
|---|---|---|---|
| #3650 | Console playbook picker POSTs to the removed `/api/ai/playbook-dispatch/execute` | "the dispatcher endpoint is still being wired up" after picking a playbook | 1 |
| #3651 | "Send to Index" only re-profiles, and is a silent no-op for 7 days after a profile | The document is not indexed and nothing says so | 1 |
| #3655 | Two writers of the records index use different field names | Admin re-sync writes rows that record search can't match | 1 |
| #3658 | REST cancel can never find a run (Scoped engine, instance run map); `IPlaybookRunAi` has no cancel | Cancel does nothing | 1 |
| #3615 | A failed run gives no failure category; `sprk_errorcode` is written but never read back | Copilot offers a retry for a config fault | 1 |
| #3662 | Deployment guide §7.12, wiring guide and the canonical AI doc lag the code | Operators deploy the retired per-customer agent | 1 |
| #3663 (guard part) | ArchTest ratchet: no new caller of the node engine | — | 2 |
| #3664 (guard part) | ArchTest ratchet: MCP tools and Assistant handlers call facades only | — | 2 |
| D7-1 (**done**: PR #3851 merged 2026-12-06 as `55819dfa64`, empty baseline; started early on the owner's go 2026-12-06: blocking ArchTest `D7SharedNdaStandardGuardTests`; it found drift on master, the skills' `baseline-mutual.md` 0.1.0 against the pin v1.2 on 3 topics, held as a shrink-only baseline that accelerator #3839 clears. RC1 order agreed by accelerator-r1 and intake-r1, 2026-12-06: step 2 declares `standard:` on v1.2 and must not reference v1.3 anywhere; step 3 moves the BFF pin and the key to v1.3 in one commit; step 4 deletes v1.2) | The NDA standard exists twice: the BFF's embedded `Standards/spaarke-nda-mutual-v1.2.md` (read by `PinnedNdaStandard`, used by intake's review) and the accelerator's copy under `src/accelerators`. Check: one source file, and the build fails if the two differ | The standalone and connected editions review against different standards. **Mostly exists already** (acclerator-r1 finding, verified on master 2026-12-04): the BFF embeds a copy of `src/accelerators/practices/nda/positions/` (`Sprk.Bff.Api.csproj:272-281`), and `AgreementEditPlanPinnedStandardContractTests` (`tests/integration/contract/Catalog/AgreementEditPlanActionContractTests.cs:361`) fails on drift of the standard text, `edit-plan.schema.json` (with a must-fire control) and the 24 topic ids against `topics.yaml`. Work left: confirm that test runs in a blocking CI tier, add a must-fire control for the standard-text comparison if it lacks one, and record "Enforced by". **Gap (2026-12-06, accelerator RC1):** the test reads the accelerator file `Spaarke NDA – Mutual v1.2.md` by name, so when v1.3 lands next to v1.2 the editions differ and nothing fails. D7-1 must compare the pin with the accelerator's *shipped* baseline, wherever that is declared, not with a named file. The accelerator's content PR adds one declaration of the shipped standard (`src/accelerators/practices/nda/accelerator.yaml`); D7-1 compares the pin's content and version with the file it names. Steps 2 and 3 merge back to back meanwhile. The server is mutual-only for R1 (owner, 2026-12-06), so the Receiving and Disclosing baselines are a recorded difference between the editions | 2b |
| D7-2 (no issue yet) | Intake's engine image must be built from `src/accelerators`, the one source of the deterministic engines. Check: the build fails if the image's engines are not that source | Redlines differ between editions | 2b |
| D7-3 (no issue yet) | The accelerator profile file must validate against the server positions schema and topic ids, the upgrade path. **Waits on the positions schema** from specialist Phase 1 (Wave C step 1) | A user's profile cannot be imported into Spaarke | 2b, after the schema |
| D7-4 (no issue yet) | Drift check between the accelerator skill's review text and the `agreement-edit-plan` Action prompt | The two editions apply different review rules. **Real drift today** (acclerator-r1 finding, verified on master 2026-12-04): the skill's fallback rule (#3536: a clause already at the playbook's Fallback gets no edit unless the approach is Aggressive) is missing from `infra/dataverse/actions/agreement-edit-plan.action.json`, whose task edits toward Preferred. Intake was told and the owner approved the fix (content: intake-r1). **Second gap** (acclerator-r1, PR #3694 merged `1792b1b18a`): the skills now apply the profile's `## House positions` (`<topic id>: <position>`). A house position replaces the playbook's Preferred on its topic, and the fallback rule does not apply there (`core/shared-references/standards-protocol.md`, "House positions"). The server prompt has no equivalent yet. D7-3 compares that profile format with specialist's Phase 1 schema. **Status 2026-12-06:** intake's v1.3 re-pin (PR #3857) brings RC1's word-for-word, `n/a`, no-disclaimer and "If missing" rules into the plan and replan prompts. The #3536 fallback rule and house positions are still absent there. D7-4 open items, tracked separately: (a) a server-side plan check mirroring `--check-plan` (word-for-word enforced by prompt only today): #3858, intake, next round; (b) the #3536 fallback rule: an open owner decision on intake's list (C2), because it changes the prompt's edit target; (c) house positions: they need a per-customer positions store the server lacks, so intake r2 scope, put to the owner with C2. The other shared rules match in substance but are worded independently, and nothing ties the texts together. The check needs a single rule list both texts are generated from or tested against; a free-text diff would not work | 2b |
| #3660 | System and scheduled runs write no `sprk_playbookrun` row (D3 depends on the shared writer) | No trace of most AI work | 3 |
| #3652 | Every app-only profile leaves an empty `sprk_analysis` row | Empty analysis rows on every document | 3 |
| #3653 | Dead code: `AnalyzeEmailAsync`, `AnalyzeDocumentFromStreamAsync`, `AttachmentClassificationJobHandler` with no producer | — (goes out with #3652, same files; no hygiene-only PR) | 3 |
| #3654 | `AutoEnqueueAi` and `AutoIndexToRag` are never read | Turning them off has no effect | 3 |
| #3656 | Records index never fills organizations or people; `RecordSync` off by default (D6) | Organization and person filters can never match | 4 |
| #3657 | Post-upload indexing failures are swallowed; catch-up job off by default (D6). Builds on intake PR #3846, merged 2026-12-06 as `d39eb8b0d4` (`IRelocatedFileIndexing.IndexBffUploadedDocumentAsync`: the BFF upload follow-up indexes through the facade) | A document can stay out of search indefinitely | 4 |
| #3664 (pairs) | Document search, record lookup and briefing reach different components per surface. Not a pair: the accelerator's skill-side NDA review is the sanctioned standalone edition (D7, §2.2) | Different answers in Copilot and the Console | 5 |
| #3659 | Runs are not validated at start; validator disagrees with the runtime | A misconfigured playbook fails mid-run | 6 |
| #3661 | Two playbook seed sets disagree and reuse PB ids | Feeds the node-engine inventory | 6 |
| #3663 (retirement) | Move the node engine's callers, then delete it | — | 6, after the §5 decision |

**B. Decision D6** (owner named this project as the owner):
- a server-side caller seam for similar documents (`...AsCallerAsync`, mirroring document search), so a server capability (NDA review, intake precedent) can call it;
- party and counterparty data on the files index;
- the records index filled (organizations, people), with `RecordSync` on (#3656, #3657).

**C. The engine question** (§5): which runtime is *the* Spaarke engine for automated, multi-step work. Evaluation and recommendation here; the owner decides; no caller moves before that.

**D. PR #3213** (ADR-039 amendment, "playbooks are used; only the node-graph engine is frozen"). Open since 2026-11-26; now conflicts with master in `.claude/FAILURE-MODES.md` and `.claude/patterns/CAPABILITY-INDEX.md` only (`git merge-tree`, 2026-12-04). Rebase it, and merge it together with PR #3665 once the owner approves #3665.

### 2.2 Out of scope

| Item | Owner |
|---|---|
| NDA review convergence (D1) and the one NDA standard (D2); positions as overrides. The Console and intake converge (D1). The accelerator's Cowork skills (`spaarke-nda-review`, `spaarke-nda-library-review`, `spaarke-legal-hold-review`, draft PR #2528) also review inside the skill and call no Spaarke service, but they are **not** a convergence target (next row) | intake-r1, specialist-legal-agents-r1 |
| **Decision D7, the standalone edition** (owner, "Yes, sanction it", 2026-12-04, given in the specialist-legal-agents-r1 session; text in platform model §5.1, PR #3665 commit `ca14c5af89`). The Legal AI Accelerator is a sanctioned standalone edition: accelerator-r1 in all four tiers: an individual's base and advanced tiers (zip plus instructions, Cowork licence), a team without IT (shared Agent Builder agents) and a team with IT (packaged agents an admin deploys). None uses a Spaarke server, and the review runs inside the skill. Widened by the owner, "Yes, all tiers", 2026-12-04, relayed by acclerator-r1; §5.1 commit `b8d35d3b55`. Uploads to the dev tenant still follow R1–R8 and accelerator-claude-r2's v1 kit. It is not a duplicate to converge and not a thin client. Firm floors are not enforced in it. That describes the edition; its outputs carry no disclaimer, only the accelerator's existing provenance line naming the playbook applied (amended by the owner 2026-12-04, as relayed by acclerator-r1; §5.1 commit `64914bb264`). An optional connected mode may follow. It must single-source five things with the connected edition: (1) the NDA standard, D2 Mutual v1.2; (2) the deterministic engines in `src/accelerators`, from which intake's engine job is built; (3) the positions schema and topic ids, the upgrade path; (4) the review rules: skill text and the `agreement-edit-plan` prompt from one source, or a drift check fails; (5) the package rules, `check-copilot-packages.py` on every build. **This project tracks the five in the coordination map** and reports drift. Item 5 is already enforced (#3592). **This project builds the checks for items 1–4** (owner, "Yes, consolidation", 2026-12-04, given in the specialist-legal-agents-r1 session and relayed; §2.1 rows D7-1 to D7-4, Phase 2b). The content stays with its owners | accelerator-r1, accelerator-claude-r2, intake-r1, specialist-legal-agents-r1 |
| Intake's own `sprk_playbookrun` row (D3) and the FR-21 Copilot tool (D4) | intake-r1 (this project supplies the System-run writer it uses) |
| D5 app-only retrieval for email-triggered work (ADR-028 review first) | intake-r1. This project's similar-documents seam is caller-only; the app-only variant waits for that review |
| The `ContextBinder` vs empty-envelope split (#3664 row "Context") | Whoever next changes each facade; `AgreementAi.cs` belongs to D1. Tracked, not scheduled here |
| Plugin skills, tool descriptions, routing evals | mcp-r2 |
| Cross-project AI coordination | Not taken unless the owner says so (§10) |

## 3. What "done" looks like

1. Every in-scope issue is closed by a merged PR, with the user-visible six first.
2. Both ratchets fail the build on a new violation, with today's violations as the baseline list.
3. Every AI run kind, including System and scheduled runs, writes a `sprk_playbookrun` row, and a status read returns the failure category.
4. A server capability can ask "similar documents to this one" as the caller, and filter documents and records by party.
5. Each convergence pair runs on one component, proven by a parity test before the switch.
6. The owner has decided the engine question, and the chosen engine has its first caller moved behind a parity test. The full node-engine retirement may continue into an r2.

## 4. The three runtimes on master today

The owner asked which runtime is *the* Spaarke engine for automated, multi-step work (intake, specialist agents, scheduled work). Three candidates exist. The table is from reading origin/master `7ef5d4f70d`; the citations were checked in this session. Nothing was run.

| Property | (a) Node engine | (b) Intake stage runner | (c) Coded workflows |
|---|---|---|---|
| Where | `Services/Ai/PlaybookOrchestrationService.cs` (3,092 lines) + `Services/Ai/Nodes/*` (~12.3k lines) | `Services/Intake/IntakeRunJobHandler.cs` (1,023), `IntakeRunStore.cs` (1,510), `Harnesses/IIntakeHarness.cs` | `Services/Ai/ICodedWorkflow.cs` (124); run in process by chat dispatch, the briefing composite, and `DetachedPlaybookRunner` (1,341) |
| Steps defined as | `sprk_playbooknode` rows; order, dependencies and branches in data (`NodeService.cs:88`, `ExecutionGraph.cs:44`) | A C# list of named steps per harness (`NdaIntakeHarness.cs:217-226`); orchestrator stages fixed in code | One C# class, ordinary control flow (`MatterSummaryWorkflow.cs:190-286`) |
| Run state between steps | None. In-memory map, Scoped (`PlaybookOrchestrationService.cs:61-63`, `AnalysisServicesModule.cs:1401`) | Stored on `sprk_processingjob` after every step; a stored step never runs again (`IIntakeHarness.cs` remarks; `IntakeRunJobHandler.cs:430-436`) | None. Singleton in-memory map in the detached runner |
| Process restart mid-run | Run lost | Run resumes from stored state | Run lost |
| Several instances | No claim | Claimed by row version, `If-Match`, 15-min lease with heartbeat (`IntakeRunStore.cs:634-666`) | No claim |
| Waits | None | External job (`Dispatched` → `Awaiting`, `IntakeRunJobHandler.cs:439-452`) and human approval (Signal, re-enqueue on decision) | None mid-run; chat has a confirmation gate before a run starts |
| AI call | `AiCompletionNodeExecutor.cs:387` calls `IOpenAiClient` directly; not `ActionRunner` (ADR-043 gap) | Through facades (`IAgreementAi` → `IActionRunner`, `AgreementAi.cs:412`) | `MatterSummaryWorkflow` through `IActionRunner`; `DailyBriefingNarrator.cs:322` calls `IOpenAiClient` directly |
| Arguments | `Parameters` allow-list + document ids | None: job payload is `{requestId, runId}`; inputs come from the request record | `ArgumentsJson` exists, but the detached runner passes `"{}"` (`DetachedPlaybookRunner.cs:628`) |
| Cancel | Broken across requests (#3658) | None in flight; a rejected approval ends a run Cancelled | None (`IPlaybookRunAi` has no cancel) |
| Run record (`sprk_playbookrun`) | Person runs only (`PlaybookOrchestrationService.cs:735`); System runs none (#3660) | None; `sprk_processingjob` type 7 (D3 adds the row) | Detached runs only (Kind = Coded) |
| Time and retry | No cap of its own; 429 retry ×3 | 5 Service Bus deliveries, then held and dead-lettered; engine timeout 30 min | 50-min cap and 3 runs per caller, detached only; no retry |
| Runs with no signed-in user | Yes (`ExecuteAppOnlyAsync`, `PlaybookOrchestrationService.cs:185`) | Yes; its normal mode | Detached runs need the caller's token |
| Generic? | Yes, but in the shape OQ-2 rejected | No: one harness (NDA); stages and the request record (`sprk_servicerequest`) are intake's | Yes: any registered class |
| Tests (attributes) | ~380 engine + executor tests | ~450 across ~35 files | ~70 runner and workflow tests, plus ~70 briefing |

**Who calls the node engine today** (corrects the review where marked):

| Caller | Started by | Note |
|---|---|---|
| `Api/Ai/PlaybookRunEndpoints.cs:197` | Person | REST run and the broken cancel |
| `Api/Ai/AnalysisEndpoints.cs:604`; `AnalysisOrchestrationService.cs:274` | Person | The engine and the legacy orchestrator call each other |
| `PublicContracts/WorkspacePrefillAi.cs:40` | Person | Matter and project pre-fill; 45-s cap at the caller |
| `Insights/InsightsOrchestrator.cs:474`, `:698` | Person, System | The pipelines OQ-2 left on the engine |
| `PlaybookSchedulerJob.cs:523` | System | Scheduled runs |
| `DetachedPlaybookRunner.cs:980` | Person (Copilot) | `spaarke_run_playbook` |
| `AppOnlyAnalysisService.cs:921` | System | **Correction:** the default "Document Profile" playbook already runs on `ActionRunner` and skips the engine (`AppOnlyAnalysisService.cs:641-650`). The engine branch runs only for a non-default playbook name, which no producer is known to send. This caller is mostly dead fallback, not the riskiest move |
| Email analysis | — | **Correction:** `AnalyzeEmailAsync` (`:1394`) has no production caller (#3653). It is not a live engine caller |

## 5. The engine question: evaluation and recommendation

### 5.1 What an automated, multi-step Spaarke process needs

The NDA intake flow (classify, edit plan, redline engine, attorney approval, return), a specialist agent acting for an attorney, and a scheduled job all need:

1. **Durable steps**: an AI step runs once and its result survives a restart, a redeploy or a second instance.
2. **Waits**: for an external engine job and for a person's approval, for hours or days.
3. **Control flow in code, prompts in data**: OQ-2 (canonical doc §4.2.1) and the ADR-039 amendment.
4. **AI only through Actions** (ADR-039 closed catalogues; ADR-043 one input model).
5. **Explicit inputs**, including "on behalf of" for automated runs (platform model §5).
6. **Cancel**, and **one run record** (`sprk_playbookrun`, D3).
7. **No signed-in user required.**

### 5.2 How each candidate scores

| Need | (a) Node engine | (b) Stage runner | (c) Coded workflows |
|---|---|---|---|
| 1 Durable steps | ✗ | ✓ | ✗ |
| 2 Waits | ✗ | ✓ (both kinds, in production code) | ✗ |
| 3 Code control flow | ✗ (rejected shape) | ✓ | ✓ |
| 4 Actions only | ✗ (direct `IOpenAiClient`) | ✓ | Partly (the narrator is direct) |
| 5 Explicit inputs | Partly (allow-list) | ✗ (needs arguments) | Partly (field exists, unused) |
| 6 Cancel, run record | ✗, Person only | ✗, ✗ (D3 pending) | ✗, detached only |
| 7 No user | ✓ | ✓ | Partly |

**(a) The node engine, extended: not recommended.** It meets one of seven needs. Extending it means adding durability, waits, a claim, the Action path and cancel to a runtime whose central idea, control flow declared in `sprk_playbooknode` rows, the owner rejected in July (OQ-2) and again on 2026-12-04 ("orchestration declared in data did not work"). That would be a rebuild that keeps the rejected part.

**(c) Coded workflows alone: right authoring model, wrong runtime.** Control flow in C#, prompts in Action rows, is exactly what OQ-2 and the ADR-039 amendment ask for. But `ICodedWorkflow` is one `ExecuteAsync` call run in process: no step boundary, no stored state, no waits, a 50-minute cap. Making it durable means building what (b) already has.

**(b) The stage runner, generalised: recommended, with one refinement.** It is the only runtime that already meets the hard needs (1, 2, 7) in production code with ~450 tests, and its step model already follows OQ-2: steps are a C# list, AI steps go through facades to `ActionRunner`. I checked the earlier reviewer's lean against the code and agree with it. The refinement: **don't make "harness" a second authoring concept beside the coded workflow.** Make the durable step list the coded workflow's own shape, so that Spaarke has one multi-step model ("a playbook is a coded workflow whose steps are Actions") and two ways to run it:

| Run mode | Used for | Runtime |
|---|---|---|
| **In request** | Interactive, short: chat dispatch, briefing, pre-fill | Today's in-process path (as now) |
| **Durable** | Automated or long: intake, specialist agents' automated door, scheduled work, long Copilot runs | The stage runner kernel, generalised |

### 5.3 What "generalised" means

Extract the request-agnostic kernel from `IntakeRunJobHandler` and `IntakeRunStore`: the run row and claim, per-step stored results, `Awaiting` for external jobs and approvals, re-enqueue, timeout and redrive. Leave intake's own stages (Receive, Store, Classify, Route, Return) as intake code on top of it. Then add what (b) lacks:
- typed run **arguments**, including an explicit "on behalf of" user (input to D5's ADR-028 review, not a bypass of it);
- **cancel**;
- the **`sprk_playbookrun`** row per run, and a node-run row per step, through the one writer (`PlaybookRunRecordStore`). This is D3, done once for every durable run rather than by intake alone.

No new Dataverse table: `sprk_processingjob` stays the job state (claim, stage, stored results), and `sprk_playbookrun` is the one run record. ADR-039 needs a Path-B amendment to say this (§9).

### 5.4 Consequences for the node-engine callers (after the owner decides)

| Caller | Moves to | Order |
|---|---|---|
| `AppOnlyAnalysisService` engine branch | Deleted with #3652/#3653, after a dev check that no Binding routes profile to another playbook name | First: it is mostly dead |
| `WorkspacePrefillAi` | Prompted Action, in request (the facade already calls `ActionRunner` at `:69`) | Early |
| REST run and analysis endpoints, legacy orchestrator | Binding runs, in request | Middle |
| `spaarke_run_playbook` | Binding runs with arguments; durable when long. **mcp-r2 told first** | Middle |
| `PlaybookSchedulerJob` | Durable runner | After the kernel exists |
| Insights pipelines | Durable or in request per pipeline; agree with the Insights owner | Last |

Each move: an inventory of the playbooks that caller runs (#3661 seed and dev rows), a parity test on recorded inputs, a per-caller switch, then deletion. Nothing moves before the owner decides.

### 5.5 Costs and risks of the recommendation

- **Intake coupling.** Generalising code intake is actively shipping (Phase 1 close, FR-21 next) risks blocking it. Do the extraction **with** intake-r1, after its Phase 1 closes, and keep intake's ~450 tests green as the parity suite. The NDA harness then becomes the first durable coded workflow.
- **Latency.** A durable step costs a Service Bus hop and a Dataverse write. That is fine for automated work and wrong for chat, which is why in-request mode stays.
- **Step results on the row.** Results are references, not content (ADR-015); large or many steps need staging, as the NDA harness already does.
- **Effort.** The kernel extraction plus arguments, cancel and the run record is likely the largest piece of r1. If time runs short, r1 delivers the kernel and the first two caller moves, and r2 finishes the retirement.

### 5.6 Where the durable runs execute: BFF runner or Durable Task (decided 2026-12-06)

> **Owner, 2026-12-06 (first answer; the refinement below supersedes the "no BFF kernel" part):** "Azure Durable Tasks will be in the rules engine project but it has not been spec'ed yet." So the durable host is **Azure Durable Task, owned by the rules engine project**, not a hand-rolled runner in the BFF. This project does not build a generalised BFF kernel (Phase 6 extraction is dropped). It writes the host-neutral durable-workflow contract (steps, inputs, waits, cancel, run record) from `IIntakeHarness`, keeps intake's runner as it is, and moves the node-engine callers that need durability only once the rules engine's Durable Task host exists. Callers that need no durability move in Phase 6 as planned. The spike in item 4 below becomes a joint task with the rules engine project once it is spec'd.
>
> **Owner, 2026-12-06 (refinement): two hosts, one contract.** The owner agreed that the BFF keeps running multi-step work where it is the most efficient place, and that the Durable Task service takes the high-volume and complex work. Concretely:
> - **In request** (chat, briefing, pre-fill): the BFF, as today, with no durability.
> - **Light durable** (sequential steps, few of them, short waits, low to moderate volume): intake's BFF runner, sanctioned as a host rather than a stopgap.
> - **Heavy durable** (fan-out and fan-in, waits of hours or days, many runs waiting at once, durable timers, high volume): Azure Durable Task, owned by the rules engine project. It orchestrates outside the BFF, but the AI steps still execute in the BFF as Service Bus jobs ("Durable orchestrates, the BFF executes", below), because the facades, `ActionRunner`, Dataverse and SPE access live there. What leaves the BFF is the run state, the scheduling, the waits and timers, and the fan-out bookkeeping.
>
> Conditions, so that two hosts do not become two engines (the spec carries them as requirements, and an ADR-052 amendment carries the routing rule):
> 1. **One contract.** Steps, inputs including "on behalf of", waits, cancel and results are defined once, host-neutral, from `IIntakeHarness`. Each workflow declares its host. Moving it is configuration plus a parity test, not a rewrite.
> 2. **One run record and one status API.** Both hosts write `sprk_playbookrun` through `PlaybookRunRecordStore`, with the same failure categories and the same cancel. Callers cannot tell which host ran a workflow.
> 3. **A written routing rule** for which host a workflow uses; thresholds are set in the spec.
> 4. **The BFF runner's features are frozen** at the contract: arguments, cancel and the run record, and nothing beyond. No fan-out, timers or new kinds of wait; work that needs them goes to Durable Task.
> 5. **No third host.** A shrink-only ArchTest, like the node-engine ratchet, stops new ad-hoc runners.
>
> **Spec interview, 2026-12-06.** The routing rule is **by shape**: a workflow runs on the BFF runner if its steps run one after another, with no fan-out and no durable timers, under a volume cap set from a dev measurement. Waits of any length are allowed, because a waiting run costs only a stored row, so intake's attorney-approval wait stays on the BFF runner. Anything else goes to Durable Task. The owner also chose to do the runner extraction in r1 (with intake-r1, after its Phase 1), with scheduled runs as its first non-intake user.
>
> The text below is the reasoning as written on 2026-12-04.

Found while preparing the spec. ADR-052 signal F5 ("multi-step durable orchestration: waits, human gates, fan-out/fan-in") points to **Durable Task** in its own host (§7). A hand-rolled Service Bus state machine in the BFF is allowed only with a written reason. §5 did not weigh Durable Task. The owner then raised three facts:
- a planned **task rules engine** project will likely use the Azure Durable Task Scheduler;
- AI analysis loads may grow;
- **Redis** is already in place.

**What (b) decided is the model, not the host.** Control flow is in code, the steps are Actions, inputs are explicit (including "on behalf of"), there are waits, and there is one run record. The contract for that comes from intake's `IIntakeHarness`. That decision stands under either host.

| Factor | BFF runner (intake's, generalised) | Durable Task Scheduler, own host |
|---|---|---|
| Already built | Yes: intake, ~450 tests, live on dev | No: a new worker deployable, a task hub per customer stamp (ADR-052 amendment), pipeline, identity, monitoring |
| Shared with the rules engine | No: a second durable host. The platform model (PR #3665) allows that, since sequencing, state and waits belong to the orchestrator and only the layer below must be one set; the cost is two places to run and debug (corrected 2026-12-06) | Yes, if the rules engine adopts it: one orchestration host for Spaarke |
| Volume | Every step writes `sprk_processingjob` under the app identity; at high volume Dataverse service-protection limits bite first. Strictly sequential: no fan-out | State in the scheduler's own store; fan-out/fan-in, durable timers and replay built in; workers scale on their own |
| Redis's part | Can take the claim, heartbeat, cancel flag and idempotency off Dataverse (it is already the scheduled-job lease, `Infrastructure/Scheduling/RedisScheduledJobLease.cs:30`). That narrows the volume gap. It is not a store for state that waits for days (eviction, persistence tier), so step results and waits stay in Dataverse or blob | Not needed for orchestration state; still the BFF cache |
| AI code location | In the BFF (facades, `ActionRunner`, Dataverse, SPE) | A Durable worker cannot reference `Sprk.Bff.Api` (signal B2). The workable pattern: **Durable orchestrates, the BFF executes**. Each activity is a Service Bus job to an existing BFF `IJobHandler`, and its result returns as an external event. The cost is one more hop and two places to debug |
| Identity | App-only, in process | App-only across hosts. No user token leaves a request (ADR-052) |

**Which loads need it.** The highest-volume AI work today, profile on upload, is one Action per document, queued per document. It needs no orchestrator: Service Bus and job handlers scale out. Durable Task pays off for **multi-step work at volume**: analysing a data room of hundreds of documents and then aggregating (fan-out/fan-in), many runs waiting at once on approvals or engine jobs, and long timers.

**Recommendation.** Keep (b) as the model and decide the host **with** the rules engine, leaning to Durable Task if that project commits to it:
1. Do not build a generalised hand-rolled kernel yet. Write the durable-workflow contract host-neutral: steps, inputs, waits, cancel, run record. Take it from `IIntakeHarness`.
2. Intake keeps its runner unchanged; it is shipping.
3. Agree one orchestration host with the rules-engine project.
4. Run a short spike: the same NDA-shaped workflow on Durable Task Scheduler with BFF-executed activities, against intake's runner with Redis claims. Measure Dataverse writes per run, throughput at about 1,000 runs, per-step latency, and the cost and operations per stamp.
5. Decide the host from the spike. If it is Durable, intake's runner moves onto it later behind the same contract, with its tests as the parity suite.

Phases 1–5 and the caller moves that need no durability (profile fallback removal, pre-fill, REST endpoints) are not affected. Only the Phase 6 kernel waits for this.

**If the owner prefers (c)**: durability has to be built into the coded-workflow runner, and intake keeps a separate runtime, so two multi-step runtimes remain. **If (a)**: §5.2 applies, and OQ-2 would need reopening.

## 6. Sequencing

User-visible fixes first. Nothing is switched off before its replacement is proven. Each phase is a set of small PRs, not one large one.

| Phase | Work | Gate before it starts | Who else |
|---|---|---|---|
| **0. Design** | This document; owner review; engine decision (§5); `/design-to-spec`; `/project-pipeline` | — | — |
| **0b. Docs pair** | Rebase PR #3213 onto master (two conflicted files), re-run `Test-InstructionPaths.ps1`, merge together with PR #3665 | Owner approves PR #3665 | mcp-r2 reviewed #3213 already (`33c16b849d`) |
| **1. User-visible defects** | #3650 Console picker; #3651 Send to Index; #3655 one records-index writer and re-sync; #3658 cancel; #3615 failure category; #3662 docs | Design approved | #3615 changes the `spaarke_get_playbook_run` output: agree with mcp-r2 first |
| **2. Ratchets** | ArchTest: no new node-engine caller (#3663); MCP tools and Assistant handlers call facades only (#3664). Baseline = today's violations, listed by name, so the lists can only shrink | Phase 1 PRs open (no file overlap) | Tell mcp-r2 and intake-r1 the guards exist before merge, so their branches don't go red by surprise |
| **2b. D7 shared-source checks** | D7-1 one NDA standard file, build fails on difference; D7-2 intake's engine image built from `src/accelerators`; D7-4 skill-text vs `agreement-edit-plan` drift check; D7-3 profile file validates against the server positions schema. Each check ships with must-fire and must-not-fire controls (root `CLAUDE.md`, enforcement ladder) and, if it finds existing drift, a baseline. This project builds the checks; the content stays with its owners: intake-r1 (1, 4), accelerator-r1 (2, 4), specialist-legal-agents-r1 (3) | Independent of Phases 1–2. D7-3 waits on the positions schema (specialist Phase 1, Wave C step 1) | Each content owner agrees the check before merge, so their branches don't go red by surprise. D7-2 touches intake's image build: agree with intake-r1 |
| **3. Run record** | #3660 System and scheduled runs write `sprk_playbookrun`; #3652 empty analysis row; #3653 dead code out in the same PR (same files); #3654 honour or delete the two settings | Phase 1 #3615 merged (the read path) | Tell mcp-r2 if any `sprk_playbookrun` column changes. intake-r1 then uses the writer for D3. **specialist Phase 1 also depends on it**: D-A7 (owner, "Yes, server-side", 2026-12-04, relayed; specialist `phase0/G1-decision.md`, `3d87e8731e`) puts the specialist NDA review on the server, extending intake's `IAgreementAi`, and requires its runs to write `sprk_playbookrun` through `PlaybookRunRecordStore`. Its other shared-layer needs (a server-issued review id as provenance, an outcome per position including missing clauses, the ratchet as an escalate-only input to `RiskTierResolver`) are intake's and specialist's |
| **4. D6** | Similar-documents `...AsCallerAsync` seam; party data on the files index; records index fills organizations and people; one indexing retry path; `RecordSync` and the catch-up job on in dev (#3656, #3657) | #3655 merged (one writer) | Turning settings on in dev: through the uac-r2 session, owner's go per SHA |
| **5. Convergence pairs** | Document search, record lookup, briefing (#3664): parity test first, then switch the Assistant handler, then delete the duplicate. | Phase 2 guard in place | mcp-r2 (Copilot side is already on the target component for all three) |
| **6. The engine** | Per §5.6 (decided 2026-12-06): write the host-neutral durable-workflow contract from `IIntakeHarness`; extract intake's runner core behind it with arguments, cancel and the run record, and nothing beyond the contract; the routing rule and the no-third-host guard; scheduled runs as the first non-intake user. Then move node-engine callers one by one behind parity tests, in the §5.4 order (the profile fallback first, the Insights pipelines last); callers that need fan-out, timers or high volume wait for the rules engine project's Durable Task host. #3659 and #3661 go with the moves they affect | Owner decisions (done); Phase 3 done; intake-r1's Phase 1 closed | intake-r1 for any `Services/Intake/**` change; mcp-r2 before `spaarke_run_playbook` moves |

Phases 1, 2 and 4 touch different files and can run in parallel. Phase 6 may outlast r1; if so, r1 closes after the first two caller moves and an r2 carries the rest.

## 7. Placement justification (`.claude/constraints/bff-extensions.md`, binding)

This project mostly **modifies and deletes** existing BFF code. All of it stays in the BFF:

| Component | Latency / BFF state? | Same-request audit or session state? | Streaming annotation? | ADR-052 outside the BFF? | Placement |
|---|---|---|---|---|---|
| Defect fixes (Phase 1, 3) | Existing routes | Yes (run record) | No | No: fixes in place | BFF, where the code already is |
| ArchTest ratchets | n/a | n/a | n/a | n/a | `tests/Spaarke.ArchTests`; not shipped |
| Similar-documents caller seam | Yes, called inside a request as the caller | No | No | No | BFF, beside `SearchDocumentsAsCallerAsync` |
| Party data on the files index | Written at index time | No | No | Indexing already runs as BFF jobs (ADR-004); no F-signal | BFF, existing indexing job |
| Records index fill | Background, scheduled | No | No | `RecordSyncJob` is an ADR-036 scheduled job today; no F-signal outweighs moving it | BFF, existing job |
| Engine generalisation (§5) | Background | Run state | No | Steps that need a long CPU job already go to a Container Apps Job (intake's redline engines); the orchestrator stays in the BFF | BFF, with ADR-052 checked again per step type |

**Size impact**: net zero or smaller. No new packages are planned; the node engine retirement and the dead code removal shrink the publish. Each BFF task still measures the delta against a fresh master build (§10 bullet 4).

**Boundary preservation**: new code follows the `PublicContracts` facade pattern (no new CRUD→AI dependency), feature-module DI (ADR-010), and endpoint-filter authorization (ADR-008). The Phase 2 ratchet makes the facade rule a build failure for MCP tools and Assistant handlers.

## 8. Component justification (root `CLAUDE.md` §11)

Only new surface is listed. Fixes inside existing members need none.

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `IPlaybookRunAi.CancelAsCallerAsync` (#3658) | The REST cancel route and the engine's instance run map | Extend the existing facade and the Singleton `DetachedPlaybookRunner`, which already holds live runs; no new service | A user or Copilot cannot stop a 50-minute run, and it holds one of the caller's three run slots |
| Failure category on the run read (#3615) | `sprk_errorcode`, already written (`DetachedPlaybookRunner.cs:821`) | Extend `PlaybookRunRecordStore`'s read and the run status contract; no new column | Copilot keeps offering retries for config faults |
| Similar-documents caller seam (D6) | `VisualizationService` and its endpoint filter, which do the row checks privately | Extend: lift the endpoint's row check into an `...AsCallerAsync` method on the existing filter, as search did | NDA review and intake cannot find precedent; the check would be copied |
| Party fields on the files index (D6) | `sprk_extractorganization`, `sprk_extractpeople` on the document (profile output) | Extend the existing index schema and indexing job with those values; no new store | No counterparty filter for precedent search (D6) |
| Records index organizations and people (#3656) | `RecordSyncJob` "TODO: expand lookup joins" (`RecordSyncJob.cs:886`) | Extend the existing job | Organization and person filters keep returning nothing |
| Two ArchTests | `ADR013_AiBoundaryTests.cs`, which bans `IOpenAiClient` outside `Services.Ai` | Add guards in the same project; the existing test covers a different boundary (CRUD → AI internals) | The node engine keeps gaining callers; MCP and Assistant keep bypassing facades |
| Durable run mode for coded workflows (§5.3): the kernel taken from intake's runner, plus run arguments and cancel | `IntakeRunJobHandler` and `IntakeRunStore` (durable, claimed, waits); `ICodedWorkflow` (authoring); `PlaybookRunRecordStore` (run record); `sprk_processingjob` (job state) | Extend, don't add: the runner core moves out of intake code behind the host-neutral contract and is reused; no new table, store or runtime; its features are frozen at the contract (§5.6). Durable Task in the rules engine project's own host is the second host for the rest. Owner decisions made 2026-12-04 and 2026-12-06 | Intake stays the only durable runtime, so the specialist agents' automated door and scheduled work keep running on the node engine (no waits, lost on restart, no run record), or each builds its own |

## 9. ADR tensions (`CLAUDE.md` §6.5)

| ADR | Tension | Path |
|---|---|---|
| ADR-039 amendment 2026-11-25 (PR #3213) | It says a multi-step playbook is "a `coded` workflow", and "MUST NOT introduce a second AI-run store". Intake already runs a second multi-step runtime with its own state on `sprk_processingjob`, and D3 keeps it | **B** (engine decided 2026-12-04, host 2026-12-06): amend ADR-039 to name the two durable hosts of coded workflows, the BFF runner for light durable work and Durable Task in its own host for the rest, with `sprk_processingjob` as the BFF runner's job state and `sprk_playbookrun` as the one run record. It goes in with the first runner PR. The routing rule goes into ADR-052 (Path B) |
| ADR-043 (one input model for completions) | `AiCompletionNodeExecutor` calls `IOpenAiClient` itself | **A**: resolved by retiring the node engine; no amendment |
| ADR-013 (`invoke(bindingId, args)`) | Binding runs take no arguments (`ArgumentsJson = "{}"`) | **A**: arguments are added under §5; no amendment |
| ADR-028 | An app-only similar-documents path for email-triggered work (D5) | Out of scope here; intake-r1's review |

## 10. Second role: cross-project AI coordination

> **Decision (relayed).** The owner approved folding copilot-platform-coordination into this project ("Yes, fold it in") in the specialist-legal-agents-r1 session on 2026-12-04. The fold covers the tenant inventory, the registration rules R1–R8, the R4 rows that must exist before any upload, and the coordination map. The owner **confirmed it in this session the same day**. The role starts once the handover note `projects/copilot-platform-coordination/notes/handover-2026-12-04.md` has merged and the move PR (§10.2) has merged. The recommendation below (capability map only) is superseded. The options analysis is kept for the record.

### 10.1 What this project takes on

| Register | Today (`projects/copilot-platform-coordination/notes/`) | After the move (`projects/spaarke-ai-platform-consolidation-r1/coordination/`) |
|---|---|---|
| Tenant inventory (the R4 register) | `tenant-inventory.md` | `coordination/tenant-inventory.md` |
| Registration rules R1–R8 | `copilot-registration-rules.md` | `coordination/copilot-registration-rules.md` |
| Removal runbook | `removal-runbook.md` | `coordination/removal-runbook.md` |
| Coordination map | `coordination-map.md` (stale since 2026-11-23) | `coordination/coordination-map.md`, rewritten as the cross-project AI ownership map (platform model §1 layers, D1–D6, the "tell X before Y" rules) |
| Supporting notes | `copilot-structure.md`, `dataverse-access-paths.md`, `word-edition-microsoft-alignment.md` | Same names under `coordination/` |
| Gotchas and standing directives | `projects/copilot-platform-coordination/CLAUDE.md` | `coordination/README.md` (this project's `CLAUDE.md` once the pipeline creates it) |

Standing rules that carry over unchanged:
- the owner does every admin-center, Developer Portal and Copilot Studio action;
- a row goes into the inventory before its upload (R4);
- a removed artifact's row moves to "Removed", never deleted;
- peer messages are not owner approval.

The 2026-12-03 standing OK ("a register-only PR may merge when CI is green") was given to the old project. It applies here only if the owner re-confirms it.

### 10.2 How the registers move (move, don't delete)

One PR, on its own short branch off master (`work/ai-coordination-move`), so it doesn't wait for this project's design:
1. Start only after the handover PR has merged, so the move carries its last rows.
2. `git mv` each file in the table above. History follows the files.
3. In the same PR, re-point everything that reads the old paths. `git grep` on master finds these:
   - `scripts/quality/check-copilot-packages.py:40` (`DEFAULT_REGISTER`) and its test, `scripts/quality/tests/test_check_copilot_packages.py:16`. **This is the R4 guard: if it isn't moved with the file, every plugin build fails its register check.** All three callers read the register through `DEFAULT_REGISTER` and pass no path of their own: CI Tier 2 (`.github/workflows/ci-tier2-advisory.yml:652`), the Spaarke plugin build (`src/solutions/CopilotPlugins/spaarke/scripts/build-plugin.mjs:19`) and the accelerator build (`src/accelerators/build/build_accelerator.py:204`). So one constant and its test re-point every check.
   - `.claude/constraints/copilot-tenant.md` (paths, and "send the register row to the copilot-platform-coordination session" → this project's session);
   - `docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md:117`, `docs/guides/HOW-TO-ADD-AN-MCP-TOOL.md:106`;
   - `src/accelerators/build/build_accelerator.py:330` (message text only; tell accelerator-r1).
   
   Other projects' historical notes keep the old paths. They are records, not instructions.
4. Leave `projects/copilot-platform-coordination/README.md` as a stub: "moved to `projects/spaarke-ai-platform-consolidation-r1/coordination/` on <date>", with the PR link. Archiving the old project (`.archived` marker, Issue #3006 closed) is that session's step, via `/devops-project-archive`. Its folder is not deleted.
5. Run the guard's tests (`scripts/quality/tests/test_check_copilot_packages.py`) and `Test-InstructionPaths.ps1`. Then run the plugin build's guard call with `--package` on the current C3 package, to show the moved register still passes. This PR changes a guard and a constraint, so it needs the owner's go.

**Alternative the handover suggests: leave the register where it is.** Then only the "send the row to" wording in `copilot-tenant.md` changes, and no guard is touched. It costs less, but the live register would sit in an archived project's folder, which the next reader will take for history. Recommendation: move it, as the owner asked. The guard re-points through one constant, and its tests and a `--package` run prove the move in the same PR.

The `.claude/constraints/` edit turns this project's skill-directives hot-path column to **YES** (block above and `projects/INDEX.md`).

### 10.3 Becoming the coordination point

The copilot-platform-coordination session handed over on 2026-12-04 (handover note, PR #3669) and is being archived. So this session is the coordination point now, before the move. Until the move PR merges, R4 rows and removal reports come to this session and are recorded in the register **at its current path**.

Two messages go to each AI session: mcp-r2, intake-pipeline-r1, accelerator-r1 (`acclerator-r1`), specialist-legal-agents-r1, uac-r2 and provisioning-r1.
1. **Once PR #3669 has merged**: this session is the coordination point. R4 rows and reports come here; the register path is unchanged for now. Also the "tell before you change" rules this project holds.
2. **When the move PR merges**: the new register path.

### 10.5 What the handover leaves open (from `handover-2026-12-04.md`)

The register wins where this summary differs.

| Kind | Items |
|---|---|
| Reports owed to this session | specialist: PAT-cw install and removal, G1c2 upload times, removals at task 031, T1 closing at the next dev BFF master deploy; accelerator: WP-7 outcome and P1b removal, rows before WP-8, WP-9, WP-10, AD-1; provisioning-r1: a row before any dev upload; intake-r1: a row before its first tenant artifact (FR-21) |
| Notices this session owes | intake-pipeline-r1 and specialist-legal-agents-r1: when the #3660 `PlaybookRunRecordStore` System-run writer merges (intake's D3 row and specialist's D-A7 Phase 1 both use it). mcp-r2: before any `spaarke_run_playbook` argument or `sprk_playbookrun` column change. Content owners (intake-r1, accelerator-r1, specialist): before each D7 check merges |
| Owner actions pending | Delete D6/D7; decide D5 (recommend delete); C3 install-scope screenshot (R7); confirm the X1 and X3 removals; D2–D4 sharing (break R7 until replaced); accelerator app-id scheme (AD-1). Closed 2026-12-04 by decision D7: the accelerator's skills are not thin clients, and accelerator-claude-r2's v1 kit is part of the sanctioned standalone edition; accelerator-claude-r2 stays a separate project (owner, "Keep it separate", 2026-12-04, relayed by specialist-legal-agents-r1) |
| Owner decisions pending | Dataverse access-path rules 1–4 (`dataverse-access-paths.md`); Word edition follow-ups (specialist D-A13, WP-10 routing with Microsoft's Legal plugin) |
| Map corrections | Handover §6. Applied when the map is rewritten as the AI ownership map after the move |

### 10.4 Options analysis (2026-12-04, before the owner's decision)

**Today.** `projects/copilot-platform-coordination/` (Issue #3006, branch `work/copilot-platform-coordination`) owns the dev-tenant Copilot inventory, the registration rules R1–R8 (approved 2026-11-30, enforced by `.claude/constraints/copilot-tenant.md`), the removal runbook, and a coordination map of who owns which Copilot artifact. Its inventory is current (last PR 2026-12-03). Its coordination map was last updated 2026-11-23. It predates the platform model, mcp-r2's single plugin, intake's doors and the D1–D6 decisions.

**The option.** This project would also hold the cross-project AI map below and above the orchestrator line:
- which project owns each capability, orchestrator and surface (platform model §1);
- the D1–D6 and platform-rule register;
- the "tell X before you change Y" rules (mcp-r2's two, intake's harness);
- the tenant inventory and rules R1–R8, moved from copilot-platform-coordination, which would then archive.

**For it.** The consolidation work already reads every AI project's code and needs the map to sequence its PRs. A single owner stops the map going stale again.

**Against it.** Tenant inventory work is owner-driven admin (uploads, removals) and has nothing to do with BFF refactoring. It would pull this session into frequent small coordination PRs and slow the defect fixes. The two halves can be split: this project takes the AI capability map, and copilot-platform-coordination keeps the tenant inventory.

**Recommendation (superseded by the owner's decision above).** Take the capability map only, and leave the tenant inventory where it was unless that session is archived. It is being archived, so the split no longer applies.

## 11. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| Moving a node-engine caller changes output (pre-fill, scheduled runs, Copilot runs) | Wrong or missing results | Parity test per caller on recorded inputs; a switch per caller; the old path kept until dev parity is shown. The profile engine branch is removed only after a dev check that no Binding routes profile to a non-default playbook |
| Ratchets break peers' open branches | mcp-r2 or intake PRs go red on merge | Baseline lists today's violations by name; tell both projects before merge |
| `sprk_playbookrun` writes for System runs add Dataverse load (one row per profile) | Throttling under bulk upload | Fail-safe upserts already (review 03 §7); measure on dev with a bulk upload before enabling; a per-kind switch |
| Re-sync of the records index after #3655 | Search gaps during the re-sync | Re-sync into the same schema; run in dev first; no prod action from this project |
| `RecordSync` and catch-up switched on | Cost and load on search and Dataverse | Dev first, through uac-r2 with the owner's go; record the observed run time |
| Engine generalisation collides with intake's Phase 1/2 | Merge pain in `Services/Intake/**`, or intake blocked | No `Services/Intake/**` change without intake-r1's agreement; extract shared parts behind interfaces intake already uses |
| Peer projects change the same files (`AnalysisServicesModule.cs`, `DetachedPlaybookRunner.cs`) | Conflicts | `projects/INDEX.md` row; small PRs; check `/conflict-check` before each PR |
| Docs drift again | The next review finds the same lag | #3662 fixes the three docs; each phase updates the canonical doc in the same PR |

## 12. Decisions for the owner

| # | Decision | Outcome (2026-12-04) |
|---|---|---|
| 1 | **The engine** (§5) | **Approved: (b), intake's stage runner, generalised**, as the durable run mode for coded workflows, with the §5.2 refinement (owner: "yes approve option (b) for the engine; proceed as per recommendations"). Carried out per §5.3–§5.5 as narrowed by row 5: the extraction covers the contract's features only and is done together with intake-pipeline-r1 after its Phase 1 closes; callers move in the §5.4 order, each behind a parity test; the ADR-039 Path-B amendment (§9) goes in with the first runner PR |
| 2 | **Coordination** (§10) | Fold-in confirmed; go for the move PR (#3670); the register-only standing OK carries over |
| 3 | **#3654** | Per the recommendation ("proceed as per recommendations"): delete `AutoEnqueueAi` and `AutoIndexToRag` and their deployment settings, **unless** a customer stamp sets either to false today. Checked in Phase 3, before the PR |
| 5 | **Durable host** (§5.6) | **Decided 2026-12-06: two hosts, one contract.** Intake's BFF runner for light durable work, its features frozen at the contract; Azure Durable Task, in the rules engine project (not spec'd yet), for heavy durable work. One run record, one status API, a written routing rule (by shape, waits of any length on the BFF runner), no third host. The runner extraction is in r1, scheduled runs first (spec interview, 2026-12-06) |
| 4 | **PR #3665** | **Still open**: approve it so PR #3213 can be rebased and merged with it |

## Sources

- `projects/specialist-legal-agents-r1/notes/ai-component-assessment-2026-12-04/` 01–04 and `synopsis.html`; `notes/ai-platform-plan-2026-12-04.md`; `notes/decisions.md` rows dated 2026-12-04 (all on branch `work/specialist-legal-agents-r1`).
- `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` (branch `docs/ai-platform-model`, PR #3665).
- `docs/architecture/SPAARKE-AI-ARCHITECTURE-AND-COMPONENT-DESIGN.md` §4.2, §4.2.1 (origin/master).
- PR #3213 (branch `docs/playbook-architecture`): ADR-039 amendment 2026-11-25.
- `projects/spaarke-intake-pipeline-r1/spec.md` FR-08, FR-09, FR-21 (branch `work/spaarke-intake-pipeline-r1`).
- Issues #3615, #3650–#3664.
