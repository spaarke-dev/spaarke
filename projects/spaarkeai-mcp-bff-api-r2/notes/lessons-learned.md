# Lessons learned: spaarkeai-mcp-bff-api-r2

> Written at project close, 2026-12-30.

## Copilot behaviour

1. **State facts in a tool result; do not give instructions.** For #4894, a result note that told the model what to do made Copilot refuse to answer in 4 of 4 chats. One factual sentence ("any results this run saved are displayed to the user in the card directly above this reply") fixed that. Copilot still sometimes adds that the output was not in the API response.
2. **Tests cannot show how Copilot reads a text.** Two of the three fixes for #4894 passed every test and failed in Copilot. Check a wording change in Copilot on dev before calling it done, and run a control prompt beside it.
3. **Copilot prefers its own Microsoft 365 tools** for daily briefing, file search, email and tasks unless the prompt says "Spaarke". A tool description cannot change that. Tell users to say "in Spaarke".
4. **Two tools that both claim a topic take calls from each other.** `spaarke_get_briefing` took "what is overdue" from `spaarke_list_tasks` until each description named the other tool under "Not for".
5. **Turn other connectors off when you measure routing.** The Microsoft Dataverse connector and another project's spike tools took many of the first run's calls.

## Engineering

6. **Read App Insights with sampling in mind.** Missing tool calls looked like a defect until dev was set to record every request (#3752).
7. **A run whose results are never saved can still look healthy.** Playbook runs reported Completed while the save failed (#3757). Check the stored value, not only the state.
8. **The start of a long-running tool also needs a time limit.** About 45 Dataverse reads in sequence make the first start after an idle period take about 6.6 s (#3716).
9. **Get-then-set is not a lock.** The same mistake was in three places (#3231, #3532). Use `ITenantCache.TrySetIfAbsentAsync`.
10. **A tool description is part of the contract.** A frozen-descriptor test caught an unplanned change to one. Keep those tests.

## Process

11. **Merge master often.** Several projects added tools to the same area, and most merge failures were pinned tool lists and shared test hosts.
12. **Keep `current-task.md` as state.** It grew to 23 KB of history before the close and had to be archived.
