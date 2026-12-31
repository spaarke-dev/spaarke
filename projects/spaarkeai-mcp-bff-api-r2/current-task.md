# Current Task State: spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-30
> **History**: `notes/handoff-history/current-task-until-2026-12-30.md`. This file is state only.

## Quick Recovery

| Field | Value |
|---|---|
| Task | #5051: playbooks with an AI analysis node always failed from Copilot and REST execute. Owner: "Yes fix it first" (before the project close) |
| Status | in progress: code, notes and guard entry written; one new test still failing |
| Next action | Find why `DetachedRun_AiAnalysisPlaybook_ReadsTheDocumentAndCompletes` fails (the run reads Failed), fix, then the steps below |

## Steps left
1. New tests green: `tests/integration/regression/Ai/Issue5051_PlaybookRunLoadsItsDocumentTests.cs` (compiled into `tests/unit/Sprk.Bff.Api.Tests`; 19 of 20 passed). Until the success case passes, the unreadable-document cases may pass for the wrong reason.
2. Affected suites in `Sprk.Bff.Api.Tests` (Playbook*, DetachedPlaybook*, RunPlaybook*, Analysis*, Issue3615), then ArchTests (one local run at a time on this PC).
3. One adversarial review (two for auth), adr-check, format, publish-size delta against fresh master, no new HIGH CVE.
4. Merge origin/master, commit, push, PR (`Fixes #5051`), uac-r2 review of the head (document access), Router green, merge, tell the owner and the release coordinator.
5. Dev check after the build: run "Document Summary" (`47686eb1-9916-f111-8343-7c1e520aa4df`) on one .docx from Copilot.
6. Then ask the owner again to confirm the close; `/devops-project-archive`.

## Decisions
D-5051-run-document in `notes/decisions.md`. Related defect filed: #5064 (other analysis paths analyse the "could not be read" sentence).

## Uncommitted files
`PlaybookDocumentNeed.cs` (new), `AnalysisDocumentLoader.cs`, `IPlaybookOrchestrationService.cs`, `PlaybookOrchestrationService.cs`, `PlaybookRunContext.cs`, `PlaybookFailureCategories.cs`, `DetachedPlaybookRunner.cs`, `PlaybookRunEndpoints.cs`, `PlaybookAuthorizationFilter.cs`, `RunPlaybookTool.cs`, `ExternalDocumentNarrowingGuardTests.cs`, the new test file, project notes.

## Open owner questions
- None now. The close confirmation comes after #5051 is live on dev.
