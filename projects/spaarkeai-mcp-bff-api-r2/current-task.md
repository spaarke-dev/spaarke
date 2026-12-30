# Current Task State: spaarkeai-mcp-bff-api-r2

> **Last Updated**: 2026-12-30 (task 090, verification)
> **History**: `notes/handoff-history/current-task-until-2026-12-30.md` (verbatim). This file is state only.

## Quick Recovery

| Field | Value |
|---|---|
| Task | 090, `tasks/090-wrapup-project-close.poml` (owner go 2026-12-30: "Start the wrap-up") |
| Status | in-progress |
| Rigor | STANDARD, with the Step 9.5 quality gates |
| Branch | `work/spaarkeai-mcp-bff-api-r2`; all work committed locally, not pushed |
| Next action | PR open: merge when CI is clean; then dev deploy request, email card check, owner confirms close |

## Done

- Reviews (BFF, widgets, ADR), every finding fixed or filed; test diet applied (`notes/test-diet-report.md`).
- Code changed: `SendEmailTool` (`filingIncomplete` when the copy or the attachments were not saved), the email widget and shared handlers, `GetPortfolioTool` (logs the type only), `GetMatterFinanceTool` (alert text on one line), two comments.
- Docs, CAPABILITY-INDEX rows 82 to 84, README, plan, lessons, project CLAUDE.md, defer-issues, TASK-INDEX tokens.
- Issues filed: #5011, #5012, #5013, #5014. Closed: #3178, #3235, #3320.

## Left

- [ ] Suites: BFF tests (they include contract, auth, regression, data-mutation), conformance, ArchTests (wait for other sessions' run), email widget and UI.Components tests and builds.
- [ ] Publish-size delta against master; no new HIGH CVE (no package changed).
- [x] Scoped re-review of the fix diff (one Sonnet agent).
- [ ] Ask uac-r2 to look only if a caller path changed (none did: no authorization code is touched).
- [ ] Push, PR (with the test-diet result), bind it, merge when green.
- [x] TASK-INDEX 090 and POML completed (merged only if CI is clean). `/devops-project-sync` still to run.
- [ ] Dev deploy: ask the release coordinator (`local_3e41986c-c4c9-45e5-8384-395a824ad1c3`), then check the email card once on dev.
- [ ] Ask the owner to confirm close; only then `/devops-project-archive`.

## Open owner questions

None now. At the end: confirm close, so the project can be archived.
