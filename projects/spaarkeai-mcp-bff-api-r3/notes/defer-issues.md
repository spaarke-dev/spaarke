# Deferred work and found issues — spaarkeai-mcp-bff-api-r3

Each row has a GitHub issue (label `spaarkeai-mcp-bff-api-r3`). State checked against GitHub on 2026-12-30.

## Open

| Date | Issue | What | Where it gets resolved |
|---|---|---|---|
| 2026-12-13 | [#4250](https://github.com/spaarke-dev/spaarke/issues/4250) | `DecideRouteRecordAsync` reports a failed check as not found | uac-r2 |
| 2026-12-13 | [#4251](https://github.com/spaarke-dev/spaarke/issues/4251) | A refused oversized MCP request still writes one framework Error line | Next change to the MCP route |
| 2026-12-13 | [#4258](https://github.com/spaarke-dev/spaarke/issues/4258) | `CreateEventWizard.tsx` falls back to the global fetch; not reachable with real hosts | Shared-wizard owners |
| 2026-12-13 | [#4270](https://github.com/spaarke-dev/spaarke/issues/4270) | OBO upload routes and request telemetry still carry the file path | Owner decision |
| 2026-12-13 | [#4273](https://github.com/spaarke-dev/spaarke/issues/4273) | `CreateMatterWizard` code page passes an unknown `uploadService` prop | Code-page owners |
| 2026-12-13 | [#4274](https://github.com/spaarke-dev/spaarke/issues/4274) | `CreateProjectWizard`'s own hand-off file fetch drops .eml | Shared-wizard owners |
| 2026-12-13 | [#4275](https://github.com/spaarke-dev/spaarke/issues/4275) | No option to hide the Secure Project toggle; the widget refuses it at Create | Shared-wizard owners |
| 2026-12-24 | [#4586](https://github.com/spaarke-dev/spaarke/issues/4586) | Redis size for drafts, to decide before any environment beyond DEV | Owner; the present size stays until then |
| 2026-12-24 | [#4624](https://github.com/spaarke-dev/spaarke/issues/4624) | Usability findings on the create form and update card | Next change to these windows |
| 2026-12-24 | [#4633](https://github.com/spaarke-dev/spaarke/issues/4633) | Title lookup can miss a second match stored with extra spaces | Next change to the record lookup |
| 2026-12-28 | [#4849](https://github.com/spaarke-dev/spaarke/issues/4849) | Console Assistant shows raw markdown when a reply lists sources | Console owners |
| 2026-12-29 | [#4867](https://github.com/spaarke-dev/spaarke/issues/4867) | Summarize Files: the last step says "click Finish", the button is "Done" | Shared-wizard owners |
| 2026-12-29 | [#4883](https://github.com/spaarke-dev/spaarke/issues/4883) | Copilot opened the decisions list by itself after a slow create; seen once | Watch |
| 2026-12-30 | [#4961](https://github.com/spaarke-dev/spaarke/issues/4961) | Create form gave up when several windows used up the user's 60 calls a minute | CLOSED 2026-12-31: PR 5055, proven on DEV build 120 with eight windows (40 refused calls, all eight forms filled) |
| 2026-12-31 | [#5051](https://github.com/spaarke-dev/spaarke/issues/5051) | Playbooks with an AI analysis step always fail from Copilot: the run never loads the document | Playbook run owners |
| 2026-12-31 | [#5054](https://github.com/spaarke-dev/spaarke/issues/5054) | Create wizards write record values to the browser console | Shared-wizard owners |

## Closed

| Issue | What |
|---|---|
| [#4242](https://github.com/spaarke-dev/spaarke/issues/4242) | MCP memory with large requests; limit in PR 5025 |
| [#4249](https://github.com/spaarke-dev/spaarke/issues/4249) | Upload logs named files |
| [#4252](https://github.com/spaarke-dev/spaarke/issues/4252) | Test that timed out under load |
| [#4272](https://github.com/spaarke-dev/spaarke/issues/4272) | Pre-fill overwrote edits; PR 4797 |
| [#4588](https://github.com/spaarke-dev/spaarke/issues/4588) | Failed project-matter link not reported in full; PR 4797 |
| [#4621](https://github.com/spaarke-dev/spaarke/issues/4621) | Tools asked again after "Allow once" |
| [#4812](https://github.com/spaarke-dev/spaarke/issues/4812) | AI marks lost after Back and Next |
| [#4850](https://github.com/spaarke-dev/spaarke/issues/4850) | Copilot called a saved change unsaved |
| [#4851](https://github.com/spaarke-dev/spaarke/issues/4851) | Focus stayed on the footer button after Next |
