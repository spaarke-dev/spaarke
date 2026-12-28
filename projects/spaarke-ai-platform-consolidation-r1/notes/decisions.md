# Decisions: spaarke-ai-platform-consolidation-r1

> Full decision log. `CLAUDE.md` §3 keeps the one-line binding outcome and links here. Superseded entries stay, marked with the date.

## engine
**2026-12-04, owner**: "yes approve option (b) for the engine; proceed as per recommendations". A playbook is a coded workflow whose steps are Actions; durable work runs on a runner taken from intake's. Rationale: `design.md` §5.

## coordination
**2026-12-04, owner**: fold copilot-platform-coordination into this project ("Yes, confirmed"); "Go, keep standing OK": a PR that changes only the register and coordination notes merges when CI is green; anything else needs a go per PR. Design §10.

## d7
**2026-12-04, owner** ("Yes, consolidation", relayed): this project builds the D7 checks 1–4; content stays with its owners. D7-1 merged 2026-12-06 (PR #3851, `55819dfa64`).

## durable-host
- **2026-12-06, owner (first answer)**: "Azure Durable Tasks will be in the rules engine project but it has not been spec'ed yet." *Superseded the same day in part (no BFF kernel) by the refinement below.*
- **2026-12-06, owner (refinement)**: two hosts, one contract. The BFF keeps multi-step work where it is most efficient; Durable Task takes high-volume and complex work. Conditions: one contract, one run record and status API, a written routing rule, BFF runner features frozen at the contract, no third host. Design §5.6.
- **2026-12-06, spec interview**: routing by shape (sequential, no fan-out, no durable timers, under a volume cap; waits of any length); runner extraction in r1 with intake-r1 after its Phase 1, scheduled runs first.
- **2026-12-23, owner**: "Durable Task service has been discussed--where does this live and where does it stand? let's get this project defined and ensure coordinated with the rules-engine-r1 project". The 2026-12-06 assignment of the host to the rules engine no longer holds: the owner chose a Container Apps Job for that project's heavy work the same day (its `notes/volume-sizing.md` §3). Draft definition: `projects/spaarke-durable-workflow-host-r1/design.md`; the owner has not approved building it.
- **2026-12-23, owner** ("Its own project"): the Durable Task host belongs to its own project, `spaarke-durable-workflow-host-r1`, not the rules engine project. Not approved: the spike, any Azure resource, or building the host.
- **2026-12-23, owner** ("Bulk Document review"): the host's first workflow is bulk document review. This also covers registering the project (issue #4582) and writing the dev trial plan (`projects/spaarke-durable-workflow-host-r1/notes/spike-plan.md`), as put to the owner with the question. Not approved: running the trial, any Azure resource, any deploy, or building the host.
- **2026-12-23, owner** ("Yes proceed"): Step A of the trial may run (made-up data, no Azure resource, no AI spend, trial branch only). Done the same day, all checks passed: `projects/spaarke-durable-workflow-host-r1/notes/step-a-results.md`. Not approved: Step B, any Azure resource, any deploy, or building the host.

## agent-architecture
**2026-12-23, owner** (this session):
- The shared runner (063): "yes let's get this completed ... otherwise proceed to get this done". A go for the work. It does not waive intake's or uac-r2's agreed conditions, or deploy approvals.
- Long drafting: "yes let's update this so it is consistent". The server produces the first complete draft; Word and Cowork refine it. Replaces the 2026-11-25 rule (OD-4 of specialist-legal-agents-r1).
- One agent: "if we are using copilot as primarily the orchestrator then we shouldn't need more than one agent because the multi agent aspects of the process are going to be in our server/environment, correct?" Recorded as direction for one Spaarke agent in one plugin; replaces "one agent per practice area" (D-A12). Final: the owner approved the platform model text on 2026-12-23 ("Approve, open PR"). The approval covers the architecture text only, not building the Durable Task host, its ownership, or any deploy.
- Patents is "our second specialty" and follows the same pattern. Prior art: recommendation in `notes/patent-prior-art-integration.md`.
- Binding text: `docs/architecture/SPAARKE-AI-PLATFORM-MODEL.md` §0 and §6.1.

## merge-rule
**2026-12-23, owner** ("yes, the merge rule applies here too", confirming here the rule given in the uac-r2 session): this project merges its own PRs without a go per PR when all of these hold. Replaces the per-PR go of 2026-12-04.
- Checks are green AND the test job logs show no "Failed!" (the full unit test job can be green with failures).
- A failing test that still matters is fixed in the same PR; a test whose subject is gone is deleted in the same PR with a line of reason. A load time-out counts as passed only when its class passes alone.
- PRs that touch access, roles or BFF authorization also need uac-r2's agreement on that exact head.
- Not covered: deploys, dev changes, roles, settings. Auto-merge stays off.

## spec-interview
**2026-12-06, owner**: #3650 routes via chat dispatch; run rows readable by admins plus anyone who can open the document or matter a System run worked on; spec defaults 1–8 accepted.
- *Withdrawn 2026-12-07*: default 1 (failure categories `invalid-configuration`/`transient`/`internal`). #3615 had already shipped `configuration`/`transient`/`access`/`input`/`unknown`; renaming would change mcp-r2's tool contract for no gain. Found in pipeline discovery.

## task-010
**2026-12-08, owner**: "Wire it via chat". Task 010 wires the Console picker click as a chat turn through `ConversationPane`'s `pendingOutboundMessage` seam (posted to `/messages`); the dormant leg is kept, not deleted. Context: no server code emits `playbook_options` today (found 2026-12-07), so the picker has no live trigger until something emits candidates; adding an emitter is not in 010's scope.

## task-051
**2026-12-12, owner**: "Close 051, go to 052". The record-lookup pair (#3664 "Find records") is not converged. The Assistant has no record lookup of its own: it finds matters, projects and invoices through the generic `dataverse.search_data` (Dataverse Search API v2 as the user, any search-enabled table, keyword, top 25) or structurally through `dataverse.read_query`. Copilot's `spaarke_find_records` uses the records index (`RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync` → `IRecordSearchService`, hybrid keyword + vector, matters/projects/invoices only). These are two search engines, not two copies of one component (unlike 050, where both paths read one index), so "same ids in the same order" cannot hold and the generic tool keeps Dataverse Search. The FR-08 baseline had no entry for the handler. Rejected alternative: route `search_data` queries scoped only to matters/projects/invoices through the shared method after task 044 fills dev's records index.

## task-052
**2026-12-12, owner**: "Close 052 too". The briefing pair (#3664 "Briefing") is not converged. The Assistant's `spaarke.daily_briefing_overview` (`DailyBriefingOverviewHandler` → `BriefingService.GetBriefingAsync`) answers portfolio questions: active matters, spend and budget, utilization, matters at risk, overdue events, the top-priority matter and a short narrative. Copilot's `spaarke_get_briefing` (`DailyBriefingEndpoints.RenderForCallerAsync` → `DailyBriefingCompositeService`) is an activity digest: a TL;DR plus per-channel narrative bullets with item ids over the collector's channels, with no spend, budget or at-risk figures. Different questions, so both stay; metrics are not added to the composite (POML trigger 1). The FR-08 baseline had no entry for the handler. Rejected alternative: give the Assistant the digest as a second tool through `RenderForCallerAsync` (new capability, not convergence). Of the three #3664 pairs, only document search (050) was a duplicate.

## reuse
- **2026-12-07, owner**: run arguments extend the run-start parameters and `sprk_inputcontextjson` (declared per workflow, versioned, references only); "on behalf of" is a separate server-set column; intake maps its request into it ("Yes, adopt it").
- **2026-12-07, owner**: index retry through `RagIndexingJobHandler` plus an `IScheduledJob` sweep like `DeletedDocumentIndexSweepJob`; `ScheduledRagIndexingService` not extended.
- **2026-12-08, mcp-r2 (recorded by task 062)**: the "on behalf of" column is `sprk_onbehalfofuser`, display "On Behalf Of User", a lookup to `systemuser`, RequiredLevel none, modelled on `sprk_triggeredby`. Not `sprk_onbehalfof` (reads like the platform's `createdonbehalfby` / `modifiedonbehalfby`). Not one of the specialist's six columns.
