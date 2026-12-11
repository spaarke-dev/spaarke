# Task 021 notes

## Decision and scope change (owner, 2026-12-08, via the main session)

The empty-baseline census (`021-facades-only-census.md`) showed the literal rule ("any non-facade `Services.Ai.*` dependency") gives 567 raw / 153 allow-listed pairs: the handlers ARE the AI layer's tool implementations, and the POML's own escalation trigger (baseline over about 30) fired. The owner chose the recommended **deny-list** rule. **The literal "facades only" rule was dropped.** The guard now:

- keeps the scope (every `Sprk.Bff.Api.Api.Mcp.*` type, every `IToolHandler` / `IStreamingAnalysisToolHandler` implementer, nested and compiler-generated types attributed to the outermost type);
- fails when a scope type depends (base type, interface, field, signature, local, type argument, IL call site, `typeof`/cast) on a type in `Denied`, a component that has a facade counterpart. Today one component: `IRagService` with its companion types `RagSearchOptions`, `RagSearchResponse`, `RagSearchResult`, `ReadableRagSearch`. A component is one violation per consumer, however many of its types the consumer uses;
- does NOT forbid ordinary AI-layer plumbing (`IOpenAiClient`, prompt rendering, Foundry, Memory, ...); the must-not-fire control `HandlerUsingNonDeniedAiInternal` pins that;
- has no allow-list (the framework types are not denied, so nothing to allow).

Tasks 051 and 052 add the components they find duplicated to `Denied` (and a `Components` reason), baselining any handler still on it, in their own change.

## Baseline (4 entries; each reason names task 050)

`DocumentSearchHandler`, `KnowledgeRetrievalHandler`, `RecallSessionFileHandler`, `Tools.DocumentClassifierHandler`, each `-> IRagService`. MCP tools: 0 violations (mcp-r2's branch cannot go red).

Finding for 051/052: the two briefing handlers (`DailyBriefingOverviewHandler`, `GridOverviewHandler`) depend on no briefing component, only the static `Handlers.Dataverse.DataverseRecordCitations`, so the briefing duplicate is not visible to a dependency guard. The briefing component types must be named by 052 once it finds where the Assistant's duplicate path lives. The `Dataverse*` handlers' dependencies (`Context.*`, `Handlers.Dataverse.*`) likewise name no record-lookup component; 051 names it.

## Notice for mcp-r2 and intake-r1 (NOT sent; the main session sends it)

> **Subject: new blocking ArchTest, FR-08 (consolidation-r1 task 021): MCP tools and Assistant handlers must not depend on `IRagService` directly**
>
> `tests/Spaarke.ArchTests/McpAndAssistantFacadesOnlyRatchetTests.cs` lands with the consolidation-r1 PR. It fails the build when a type under `Sprk.Bff.Api.Api.Mcp.*` or any `IToolHandler` depends on a denied AI-internal component. Today the only denied component is the document-search retriever (`IRagService` and its search option/result types). The baseline is the four Assistant handlers that use it today (`DocumentSearchHandler`, `KnowledgeRetrievalHandler`, `RecallSessionFileHandler`, `DocumentClassifierHandler`); tasks 050 to 052 shrink it. **Your MCP tools are clean today: 0 violations.** For mcp-r2: a new MCP tool that takes `IRagService` (or its search types) fails; reach document search through the facade, or ask us to add the facade member. For intake-r1: no `Services/Intake/**` type is in scope unless it is an `IToolHandler`; none is today. Components 051 and 052 add to the deny-list will be announced the same way. Reply if either branch turns red or you need a facade member first.

No reply is recorded yet (nothing has been sent).

## Seeding proof

2026-12-08, in-repo build. Real baseline (4 entries): the 14 facts of the guard passed. Removed the `DocumentSearchHandler -> IRagService` baseline entry: the drift fact failed with `NEW VIOLATION: Sprk.Bff.Api.Services.Ai.Handlers.DocumentSearchHandler -> IRagService` (13 of 14 passed; the controls still green). Restored the entry (file identical to the pre-seed copy). A first seeding attempt did not change the file (a string-replace mismatch), so its green run proved nothing and is not counted.

## Test results

- Guard alone: 14 facts, 14 passed (3 must-fire arms for constructor / field type argument / call-site-only, the companion-type-reports-the-component-once arm, NEW VIOLATION, stale baseline and weak reasons; 5 must-not-fire arms incl. a handler using `IOpenAiClient`/`IScopeResolverService`, which the deny-list does not forbid).
- Full `dotnet test tests/Spaarke.ArchTests`, in-repo, no `--artifacts-path`: **3139 passed, 0 failed** (13 m 22 s). An earlier full run (3138 passed, 1 failed) used a stale seeded build because the restored file kept an old timestamp and MSBuild skipped recompiling it; the guard was the only failure and the rerun after touching the file is the one that counts.
- Not run: nothing sent to mcp-r2 or intake-r1 (the main session sends the notice above); POML status and TASK-INDEX are the main session's.

## Class check (Step 9.5 rule 6)

Pattern: "scope rule written from the ADR text without a census". Prevention: run the empty-baseline census before fixing a baseline rule (done here, the census is the artifact). No other instance searched; outside this task's files.

rework: none task 021
