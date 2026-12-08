# Task 021 notes

**Status: STOPPED at the POML escalation trigger (root CLAUDE.md §6). Not complete. POML status and TASK-INDEX are untouched.**

## What happened

- Wrote the guard (IL + signature dependency scan over `Api.Mcp.*` types and every `IToolHandler`, reusing `IlCallScan`; allow-list and baseline as data; drift, reason, allow-list-used and non-vacuous facts; must-fire arms for constructor parameter, field type argument, call-site-only `GetRequiredService<T>`, stale baseline and weak reason; must-not-fire arms for a facade-only handler, a facade-only MCP type, an out-of-scope type and a baselined pair). Draft kept at `notes/drafts/021-McpAndAssistantFacadesOnlyRatchetTests.cs.draft` (not under `tests/`, so it cannot turn peers' ArchTests runs red).
- First run with an empty baseline (isolated `--artifacts-path`): 13 facts, 11 passed. The two failures were the expected ones: the drift fact (the census) and the facade-only must-not-fire (the draft allow-list held only `IToolHandler`). Every control that proves the detector passed.
- The census is in `notes/021-facades-only-census.md`: 567 raw pairs, 153 after the 18 framework types, 116 after exempting a handler's sibling DTOs, 89 at namespace grain. MCP tools have 0. Trigger: baseline far above ~30, and a literal allow-list would need whole `Services.Ai` sub-namespaces.

## Open question for the owner

Which rule? Options and a recommendation (deny-list of components with a facade counterpart, starting at `IRagService` and its search result types) are in the census. Also found: the briefing handlers (`DailyBriefingOverviewHandler`, `GridOverviewHandler`) depend on no briefing component, only the static `DataverseRecordCitations`, so the briefing pair (task 052) is invisible to a dependency guard.

## Not done (blocked on the decision)

- Seeding proof (step 4), the notice to mcp-r2 and intake-r1 (step 5, no reply recorded), the full ArchTests run (step 6), POML status and TASK-INDEX (main session).
- No coordination reply exists; nothing was sent.

## Class check (Step 9.5 rule 6)

Pattern: "scope rule written from the ADR text without a census". Prevention: run the empty-baseline census before fixing a baseline rule. No other instance searched; not in scope.

rework: none task 021
