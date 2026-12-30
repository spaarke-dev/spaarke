# Current Task State: spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-30 (task 090 in progress)
> **History**: `notes/handoff-history/current-task-until-2026-12-30.md` (verbatim). This file is state only.

## Quick Recovery

| Field | Value |
|---|---|
| Task | 090, `tasks/090-wrapup-project-close.poml` (owner go 2026-12-30: "Start the wrap-up") |
| Status | in-progress |
| Rigor | STANDARD, with the Step 9.5 quality gates |
| Branch | `work/spaarkeai-mcp-bff-api-r2`; master merged in at 2b5ef1ca2d (local, not pushed) |
| Next action | Finish the documents (steps 4 to 7), then act on the three review reports |

## Steps

- [ ] 1. Final code review and ADR check. Three agents launched 2026-12-30: BFF review `aa959eb8344d3f25d`, widget review and ADR check `a725bff06bab9cd8d`, test diet `a9b0cae3362a94777` (writes `notes/test-diet-report.md`, deletes nothing). Fix every F-class finding with a test.
- [ ] 2. Apply the test-diet classification; check each proposed delete by hand first.
- [x] 3. Project folder cleanup (`notes/debug`, `drafts`, `handoffs`, `spikes` are empty).
- [x] 4. `docs/architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md`: table of this project's 20 tools, the 4 widgets, long-running and durable runs. mcp-r3 may edit the same file (#4242).
- [x] 5. Follow-ups without an issue: D-024-1, D-024-2, D-034-7, BriefingService (only `GET /api/workspace/briefing` uses it; no client calls that route). D-021-1 was fixed in 13c7770195.
- [x] 6. CAPABILITY-INDEX: 3 rows from task 040 (next number 82). Main session only.
- [x] 7. README (Complete, criteria), plan.md, `notes/lessons-learned.md`, `notes/defer-issues.md` against GitHub, project CLAUDE.md.
- [x] 8. TASK-INDEX: rows 032 and 040 lack the `[done]` token; then 090.
- [ ] 9. Build, suites, ArchTests (one run at a time on this PC), push, one PR to master, merge when clean.
- [ ] 10. `/devops-project-archive` only after the owner confirms close.

## Facts for the close

- #4894 closed 2026-12-30. The owner accepted that Copilot still says the output was not in the API response; it points to the card and no longer refuses.
- #4242 load figures from mcp-r3 (build 112, four 30 MB creates at once): create call 2.9 to 3.7 s; pre-fill 36.5 to 39.3 s, a queued job; `/healthz` 0.4 s; no 5xx; private bytes 815 to 3,057 MB. mcp-r3 is adding a large-request limit to the MCP route.
- Dev runs build 114 (cd08965c20). Copilot plugin 1.4.0 is live in the dev tenant.
- Only the release coordinator session deploys. The owner makes every admin-portal change.

## Open owner questions

None now. At the end: confirm close, so the project can be archived.

## Review findings to fix (2026-12-30)

1. F1: a sent email whose archive failed is shown as filed. Carry `ArchivalWarning` / `AttachmentRecordWarning` from `SendAsync` through `SendEmailTool` (`SentBody`, `RetryEntry`), `createMcpEmailComposeHandlers.ts` and the email widget. Tool test and widget test.
2. F4: log the exception type only: `GetPortfolioTool` (done), `EventsCapability`, `PlaybookEndpoints` list. File one issue for the older shared code (briefing, finance and playbook filters, #3221).
3. F2: `GetMatterFinanceTool.MessageOf` through `McpText.SingleLine`, with a test.
4. F2: stale comments in `GetAnalysisTool.cs:40-46` and `McpLongRunning.cs:42-43`; note on #3233.
5. F4 docs: `sdap-bff-api-patterns.md:43` and the CopilotAgent parts of `SPAARKE-AUTH-ARCHITECTURE.md`.
6. Test diet (`notes/test-diet-report.md`): delete 2 to 3 methods, move 3 files, decide #3320.
